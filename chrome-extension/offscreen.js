// An invisible page that plays captured tabs on the device you chose.
// Sound goes straight from the tab to the device. It is never recorded, saved or sent anywhere.

const captures = new Map(); // tab id -> { stream, context, gain, meter, device, volume, muted }

async function start({ id, streamId, device, volume, muted }) {
  if (captures.has(id)) return change({ id, device, volume, muted });

  const stream = await navigator.mediaDevices.getUserMedia({
    audio: { mandatory: { chromeMediaSource: "tab", chromeMediaSourceId: streamId } },
  });

  const context = new AudioContext({ latencyHint: "interactive" });
  const gain = context.createGain();
  const meter = context.createAnalyser();
  meter.fftSize = 1024;
  context.createMediaStreamSource(stream).connect(gain);
  gain.connect(meter);
  gain.connect(context.destination);

  captures.set(id, { stream, context, gain, meter });
  stream.getAudioTracks()[0].addEventListener("ended", () => {
    stop(id);
    chrome.runtime.sendMessage({ target: "worker", type: "ended", id });
  });

  await context.resume();
  return change({ id, device, volume, muted });
}

async function change({ id, device, volume, muted }) {
  const capture = captures.get(id);
  if (!capture) return { ok: false };

  Object.assign(capture, { device, volume, muted });
  // A short fade avoids a click in the sound.
  capture.gain.gain.setTargetAtTime(muted ? 0 : volume / 100, capture.context.currentTime, 0.015);

  const target = await ZonixNames.find(device);
  try {
    await capture.context.setSinkId(target.id ?? "");
  } catch {
    target.problem ??= "missing";
  }
  return { ok: true, problem: target.problem ?? null };
}

function stop(id) {
  const capture = captures.get(id);
  if (!capture) return;
  captures.delete(id);
  for (const track of capture.stream.getTracks()) track.stop();
  capture.context.close();
}

chrome.runtime.onMessage.addListener((message, sender, reply) => {
  if (message.target !== "offscreen" || sender.id !== chrome.runtime.id) return;

  const work = {
    start: () => start(message),
    change: () => change(message),
    stop: async () => stop(message.id),
    list: async () => [...captures.keys()],
  }[message.type];

  work().then(reply, (error) => reply({ ok: false, error: error.message }));
  return true; // The answer comes later.
});

// When a device is plugged in or removed, choose again by name.
navigator.mediaDevices.addEventListener("devicechange", () => {
  for (const [id, { device, volume, muted }] of captures) change({ id, device, volume, muted });
});

const samples = new Float32Array(1024);
setInterval(() => {
  if (captures.size === 0) return;
  const levels = {};
  for (const [id, { meter }] of captures) {
    meter.getFloatTimeDomainData(samples);
    let peak = 0;
    for (const sample of samples) peak = Math.max(peak, Math.abs(sample));
    levels[id] = Math.min(1, Math.round(peak * 1000) / 1000);
  }
  chrome.runtime.sendMessage({ target: "worker", type: "levels", levels }).catch(() => {});
}, 100);
