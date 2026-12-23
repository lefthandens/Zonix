const element = (id) => document.getElementById(id);

const CONNECTION = {
  unpaired: ["Connect to Zonix", "In Zonix, choose “Chrome tabs” and click “Connect Chrome”."],
  denied: ["Wrong pairing code", "In Zonix, choose “Chrome tabs” and click “Connect Chrome” again."],
  offline: ["Zonix isn't running", "Start Zonix on this PC. Chrome connects by itself within 30 seconds."],
};

const PROBLEMS = {
  names: "Chrome hides your device names. Open setup and allow them in step 3.",
  missing: "Chrome can't find that device, so this tab plays on System Default.",
  duplicate: "Two devices have the same name, so Zonix can't tell them apart. Rename one in Windows sound settings.",
};

let tabId;

async function ask(type) {
  show(await chrome.runtime.sendMessage({ target: "worker", type, tabId }));
}

function show(status) {
  const isConnected = status.state === "connected";
  let [heading, text] = CONNECTION[status.state] ?? [];
  if (isConnected && status.captured) {
    heading = "Zonix controls this tab";
    text = `It plays on ${status.device ?? "System Default"}. Choose its device and volume in Zonix.`;
  } else if (isConnected) {
    heading = "This tab is ready";
    text = "Click below, then choose this tab's device in Zonix. You do this once for each tab.";
  }

  element("heading").textContent = heading;
  element("text").textContent = text;
  element("problem").textContent = status.error ? `Chrome said: ${status.error}` : (PROBLEMS[status.problem] ?? "");
  element("problem").hidden = !element("problem").textContent;
  element("capture").hidden = !isConnected || status.captured;
  element("release").hidden = !status.captured;
}

element("capture").onclick = () => ask("capture");
element("release").onclick = () => ask("release");
element("setup").onclick = () => chrome.tabs.create({ url: "setup.html" });

(async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  tabId = tab.id;
  const status = await chrome.runtime.sendMessage({ target: "worker", type: "status", tabId });
  // Zonix is already waiting for this click, so go ahead.
  if (status.needsClick && !status.captured) await ask("capture");
  else show(status);
})();
