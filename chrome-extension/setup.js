const element = (id) => document.getElementById(id);
const ALL_SITES = { origins: ["*://*/*"] };

const CONNECTION = {
  connected: "Connected to Zonix.",
  offline: "Looking for Zonix. Make sure it is running on this PC.",
  denied: "Zonix did not accept this code. In Zonix, click “Connect Chrome” again.",
  unpaired: "",
};

function mark(step, isDone) {
  element(step).classList.toggle("done", isDone);
}

async function showConnection() {
  const { state } = await chrome.runtime.sendMessage({ target: "worker", type: "status" });
  element("connection").textContent = CONNECTION[state];
  element("connection").className = state === "denied" ? "warning" : "";
  mark("step-connect", state === "connected");
}

async function showSites() {
  const isAllowed = await chrome.permissions.contains(ALL_SITES);
  mark("step-sites", isAllowed);
  element("sites").disabled = isAllowed;
  element("sites").textContent = isAllowed ? "Websites allowed" : "Allow websites";
}

async function showDevices() {
  const names = (await navigator.mediaDevices.enumerateDevices())
    .filter((d) => d.kind === "audiooutput" && d.label && d.deviceId !== "default" && d.deviceId !== "communications")
    .map((d) => ZonixNames.clean(d.label));
  mark("step-names", names.length > 0);
  element("names").disabled = names.length > 0;
  element("names").textContent = names.length > 0 ? "Device names allowed" : "Allow device names";
  element("devices").className = "";
  element("devices").textContent = names.length > 0 ? `Found: ${names.join(", ")}` : "";
}

async function connect(token) {
  // Clear it first, so entering the same code again also reconnects.
  await chrome.storage.local.remove("token");
  await chrome.storage.local.set({ token });
  element("connection").textContent = "Connecting…";
};

element("pair").onsubmit = async (event) => {
  event.preventDefault();
  const token = element("token").value.trim();
  if (!token) return;
  element("token").value = "";
  await connect(token);
};

element("sites").onclick = async () => {
  await chrome.permissions.request(ALL_SITES);
  await showSites();
};

element("names").onclick = async () => {
  try {
    const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    for (const track of stream.getTracks()) track.stop(); // Only the permission was needed.
    await showDevices();
  } catch (error) {
    element("devices").className = "warning";
    element("devices").textContent =
      error.name === "NotFoundError"
        ? "Chrome can only do this when a microphone is connected. Connect one, such as a headset, and try again."
        : "Chrome did not allow it. Choose the icon to the left of the address bar, allow the microphone, and try again.";
  }
};

// The "Connect Chrome" button in Zonix opens this page with the code in the address. Take it out of sight at once.
const code = new URLSearchParams(location.hash.slice(1)).get("code");
if (code) {
  history.replaceState(null, "", location.pathname);
  connect(code);
}

showConnection();
showSites();
showDevices();
setInterval(showConnection, 1000);
