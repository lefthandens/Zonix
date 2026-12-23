// The extension's background script: talks to Zonix, and carries out what Zonix asks.

importScripts("names.js");

const PORTS = [47831, 47832, 47833]; // Zonix uses the first one that is free.
const KEEP_AFTER_SILENCE = 30_000;
const ALL_SITES = { origins: ["*://*/*"] };

// tab id -> { device, volume, captured, needsClick, problem, pageChanged, site, lastAudible, icon, iconUrl }
// device is what Zonix wants. A null device means System Default, a null volume means "never changed".
let records = {};
let instance = "";

const ready = (async () => {
  const saved = await chrome.storage.session.get(["records", "instance"]);
  instance = saved.instance ?? crypto.randomUUID();
  records = saved.records ?? {};
  await chrome.storage.session.set({ instance });

  // Chrome may have restarted this script. Ask the sound page what is really being captured.
  const captured = (await hasOffscreen()) ? await askOffscreen({ type: "list" }) : [];
  for (const [id, record] of Object.entries(records)) record.captured = captured.includes(Number(id));
})();

// ---- One change at a time, so quick changes can't overtake each other ----

let queue = ready;
function enqueue(work) {
  queue = queue.then(work).catch((error) => console.warn("Zonix:", error));
  return queue;
}

// ---- The invisible sound page ----

async function hasOffscreen() {
  return (await chrome.runtime.getContexts({ contextTypes: ["OFFSCREEN_DOCUMENT"] })).length > 0;
}

async function askOffscreen(message) {
  if (!(await hasOffscreen())) {
    await chrome.offscreen.createDocument({
      url: "offscreen.html",
      reasons: ["USER_MEDIA"],
      justification: "Plays the sound of tabs you chose on the device you chose.",
    });
  }
  return chrome.runtime.sendMessage({ target: "offscreen", ...message });
}

// ---- Changing tabs ----

function getRecord(id) {
  return (records[id] ??= {
    device: null, volume: null, captured: false, needsClick: false, problem: null,
    pageChanged: false, site: null, lastAudible: 0, icon: null, iconUrl: null,
  });
}

async function applyChange(id, change) {
  const tab = await chrome.tabs.get(id).catch(() => null);
  if (!tab) return;

  const record = getRecord(id);
  if ("muted" in change) await chrome.tabs.update(id, { muted: change.muted });
  if ("device" in change) record.device = change.device;
  if ("volume" in change) record.volume = change.volume;
  await applyRecord(id);
}

async function applyRecord(id) {
  const record = getRecord(id);
  const tab = await chrome.tabs.get(id).catch(() => null);
  if (!tab) return;

  record.problem = null;
  if (record.captured) {
    const answer = await askOffscreen({
      type: "change", id, device: record.device, volume: record.volume ?? 100, muted: tab.mutedInfo?.muted ?? false,
    });
    record.problem = answer?.problem ?? null;
    record.needsClick = false;
  } else {
    const isUnchanged = record.device === null && record.volume === null && !record.pageChanged;
    record.needsClick = !isUnchanged && !(await applyToPage(tab, record));
  }
  await showBadge(id, record);
}

// First choice: change the page's own players. Returns false when that is not possible.
async function applyToPage(tab, { device, volume }) {
  const record = getRecord(tab.id);
  try {
    const target = { tabId: tab.id, allFrames: true };
    await chrome.scripting.executeScript({ target, files: ["names.js", "page.js"] });
    const frames = await chrome.scripting.executeScript({
      target,
      args: [{ device, volume }],
      func: (settings) => globalThis.zonixPage.apply(settings),
    });
    record.pageChanged = true;

    const total = { changed: 0, playing: 0, failed: 0 };
    for (const { result } of frames) {
      for (const key of Object.keys(total)) total[key] += result?.[key] ?? 0;
    }
    if (device === null && (volume === null || volume === 100)) return true;

    // If the tab is making sound but no player is, the sound comes from somewhere we can't reach.
    return total.failed === 0 && (tab.audible ? total.playing > 0 : total.changed > 0);
  } catch {
    return false; // No permission for this website.
  }
}

// Second choice: capture the tab. Chrome only allows this after you click the extension on that tab.
async function capture(id) {
  const record = getRecord(id);
  if (record.captured) return;

  if (record.pageChanged) {
    // Undo the page's own change first, or the volume would be lowered twice.
    await applyToPage(await chrome.tabs.get(id), { device: null, volume: 100 });
    record.pageChanged = false;
  }

  await askOffscreen({ type: "list" }); // Makes sure the page exists: the next ID expires within seconds.
  const streamId = await chrome.tabCapture.getMediaStreamId({ targetTabId: id });
  const tab = await chrome.tabs.get(id);
  const answer = await askOffscreen({
    type: "start", id, streamId, device: record.device, volume: record.volume ?? 100, muted: tab.mutedInfo?.muted ?? false,
  });
  if (!answer?.ok) throw new Error(answer?.error ?? "Chrome did not start the capture.");

  record.captured = true;
  record.needsClick = false;
  record.problem = answer.problem;
  await showBadge(id, record);
}

async function release(id) {
  const record = getRecord(id);
  await askOffscreen({ type: "stop", id });
  Object.assign(record, { captured: false, device: null, volume: null, needsClick: false, problem: null });
  await showBadge(id, record);
  await closeOffscreenIfUnused();
}

async function closeOffscreenIfUnused() {
  if ((await hasOffscreen()) && (await askOffscreen({ type: "list" })).length === 0) await chrome.offscreen.closeDocument();
}

async function showBadge(tabId, { needsClick }) {
  try {
    await chrome.action.setBadgeBackgroundColor({ tabId, color: "#C22A7A" });
    await chrome.action.setBadgeText({ tabId, text: needsClick ? "!" : "" });
    await chrome.action.setTitle({ tabId, title: needsClick ? "Click to let Zonix move this tab" : "Zonix" });
  } catch {
    // The tab was closed.
  }
}

// ---- Telling Zonix about tabs ----

function getSite(url) {
  try {
    const { protocol, hostname } = new URL(url);
    return protocol.startsWith("http") ? hostname.replace(/^www\./, "") : null;
  } catch {
    return null; // Chrome hides the address of websites the extension may not see.
  }
}

async function getIcon(url) {
  if (!url) return null;
  try {
    const response = await fetch(url, { credentials: "omit" });
    const picture = await createImageBitmap(await response.blob());
    const canvas = new OffscreenCanvas(64, 64);
    canvas.getContext("2d").drawImage(picture, 0, 0, 64, 64);
    const bytes = new Uint8Array(await (await canvas.convertToBlob({ type: "image/png" })).arrayBuffer());
    let text = "";
    for (const byte of bytes) text += String.fromCharCode(byte);
    return btoa(text);
  } catch {
    return null; // Zonix shows a general icon.
  }
}

async function sendTabs() {
  const now = Date.now();
  const list = [];
  const open = await chrome.tabs.query({});

  for (const tab of open) {
    if (!tab.audible && !records[tab.id]) continue;

    const record = getRecord(tab.id);
    if (tab.audible) record.lastAudible = now;

    const site = getSite(tab.url);
    if (site !== record.site) {
      // A different website has its own rule. A captured tab keeps playing where it is until then.
      if (record.site !== null && !record.captured) {
        Object.assign(record, { device: null, volume: null, needsClick: false, problem: null, pageChanged: false });
        await showBadge(tab.id, record);
      }
      record.site = site;
    }

    if (tab.favIconUrl !== record.iconUrl) {
      record.iconUrl = tab.favIconUrl;
      record.icon = await getIcon(tab.favIconUrl);
    }

    const isMuted = tab.mutedInfo?.muted ?? false;
    if (tab.audible || record.captured || isMuted || now - record.lastAudible < KEEP_AFTER_SILENCE) {
      list.push({
        id: tab.id,
        title: tab.title ?? "",
        site: site ?? "",
        icon: record.icon,
        muted: isMuted,
        volume: record.volume ?? 100,
        wanted: record.device,
        device: record.needsClick || record.problem ? null : record.device,
        needsClick: record.needsClick,
        problem: record.problem,
      });
    }
  }

  const openIds = new Set(open.map((tab) => String(tab.id)));
  for (const id of Object.keys(records)) if (!openIds.has(id)) delete records[id];

  await chrome.storage.session.set({ records });
  send({ type: "tabs", tabs: list });
}

let sendTimer = null;
function sendTabsSoon() {
  connect();
  if (sendTimer !== null) return;
  sendTimer = setTimeout(() => {
    sendTimer = null;
    enqueue(sendTabs);
  }, 120);
}

chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.mutedInfo && records[id]?.captured) enqueue(() => applyRecord(id));
  // A newly loaded page has new players.
  if (change.status === "complete" && records[id] && !records[id].captured) enqueue(() => applyRecord(id));
  if ("audible" in change || change.mutedInfo || change.status || change.title || change.favIconUrl) sendTabsSoon();
  if (change.audible === false) setTimeout(sendTabsSoon, KEEP_AFTER_SILENCE + 500);
});
chrome.tabs.onRemoved.addListener(sendTabsSoon);

// ---- The connection to Zonix ----

let socket = null;
let state = "offline"; // offline, unpaired, denied or connected
let portIndex = 0;
let retryDelay = 1000;
let retryTimer = null;
let wasDenied = false; // By any port in this round. Another Windows account may run its own Zonix.
let pingTimer = null;

async function connect() {
  await ready;
  if (socket || retryTimer !== null) return;

  const { token } = await chrome.storage.local.get("token");
  if (socket || retryTimer !== null) return; // Another call was faster.
  if (!token) {
    state = "unpaired";
    return;
  }

  const current = (socket = new WebSocket(`ws://127.0.0.1:${PORTS[portIndex]}/`));
  current.onopen = () => current.send(JSON.stringify({ type: "hello", token, instance }));
  current.onmessage = (event) => onMessage(JSON.parse(event.data));
  current.onclose = () => {
    if (socket !== current) return;
    socket = null;
    clearInterval(pingTimer);

    let delay = 200; // Try all ports quickly, then wait longer each round.
    if (state === "connected") {
      state = "offline";
    } else {
      portIndex = (portIndex + 1) % PORTS.length;
      if (portIndex === 0) {
        state = wasDenied ? "denied" : "offline";
        wasDenied = false;
        delay = retryDelay;
        retryDelay = Math.min(retryDelay * 2, 20_000);
      }
    }
    retryTimer = setTimeout(() => {
      retryTimer = null;
      connect();
    }, delay);
  };
}

function send(message) {
  if (state === "connected" && socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
}

function onMessage(message) {
  switch (message.type) {
    case "welcome":
      state = "connected";
      retryDelay = 1000;
      // Regular messages also stop Chrome from putting this script to sleep.
      pingTimer = setInterval(() => send({ type: "ping" }), 20_000);
      sendTabsSoon();
      break;
    case "denied":
      wasDenied = true;
      state = "denied"; // Say so now, but keep trying the other ports.
      break;
    case "change": {
      const { id, ...change } = message;
      delete change.type;
      enqueue(() => applyChange(id, change)).then(sendTabsSoon);
      break;
    }
  }
}

// If Chrome put this script to sleep, this wakes it up to look for Zonix again.
chrome.alarms.create("reconnect", { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(connect);

chrome.storage.local.onChanged.addListener((changes) => {
  if (!changes.token) return;
  state = "offline";
  portIndex = 0;
  retryDelay = 1000;
  wasDenied = false;
  clearTimeout(retryTimer);
  retryTimer = null;
  const old = socket;
  socket = null;
  clearInterval(pingTimer);
  old?.close();
  connect();
});

// ---- Messages from the popup, the setup page and the sound page ----

async function describe(tabId) {
  const record = records[tabId];
  return {
    state,
    captured: record?.captured ?? false,
    needsClick: record?.needsClick ?? false,
    problem: record?.problem ?? null,
    device: record?.device ?? null,
    hasSites: await chrome.permissions.contains(ALL_SITES),
  };
}

chrome.runtime.onMessage.addListener((message, sender, reply) => {
  if (message.target !== "worker" || sender.id !== chrome.runtime.id) return;

  switch (message.type) {
    case "levels":
      send({ type: "levels", levels: message.levels });
      return;
    case "ended":
      enqueue(async () => {
        if (records[message.id]) records[message.id].captured = false;
        await closeOffscreenIfUnused();
      }).then(sendTabsSoon);
      return;
    case "status":
      connect();
      ready.then(() => describe(message.tabId)).then(reply);
      return true;
    case "capture":
    case "release": {
      let error = null;
      enqueue(async () => {
        try {
          await (message.type === "capture" ? capture : release)(message.tabId);
        } catch (problem) {
          error = problem.message;
        }
      })
        .then(() => describe(message.tabId))
        .then((status) => reply({ ...status, error }));
      sendTabsSoon();
      return true;
    }
  }
});

chrome.runtime.onInstalled.addListener(({ reason }) => {
  if (reason === "install") chrome.tabs.create({ url: "setup.html" });
});
chrome.runtime.onStartup.addListener(connect);
chrome.permissions.onAdded.addListener(sendTabsSoon);
connect();
