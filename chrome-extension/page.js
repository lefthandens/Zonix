// Runs inside a website, only after Zonix asks to change that tab.
// It sets the device and volume of normal <audio> and <video> elements, and nothing else.

if (!globalThis.zonixPage) {
  const known = new Set();
  let wanted = {}; // { device, volume }. Either may be missing.

  async function change(element) {
    if (wanted.volume != null) element.volume = wanted.volume / 100;

    const target = await ZonixNames.find(wanted.device);
    if (target.problem) return false;
    try {
      if (element.sinkId !== target.id) await element.setSinkId(target.id);
      return true;
    } catch {
      return false; // This website may not choose devices.
    }
  }

  // Players often create a new element for the next video or an ad.
  document.addEventListener(
    "play",
    (event) => {
      if (!(event.target instanceof HTMLMediaElement)) return;
      known.add(event.target);
      change(event.target);
    },
    true,
  );

  globalThis.zonixPage = {
    async apply(settings) {
      wanted = settings;
      for (const element of document.querySelectorAll("audio, video")) known.add(element);

      const result = { changed: 0, playing: 0, failed: 0 };
      for (const element of known) {
        if (!element.isConnected && element.paused) {
          known.delete(element);
          continue;
        }
        if (await change(element)) {
          result.changed++;
          if (!element.paused && !element.muted) result.playing++;
        } else {
          result.failed++;
        }
      }
      return result;
    },
  };
}
