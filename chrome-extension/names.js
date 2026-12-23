// Chrome and Windows use different IDs for the same device, so devices are matched by name.
// This file is shared by the offscreen page and the script that runs inside websites.

globalThis.ZonixNames = {
  // Chrome adds "(Bluetooth)" or a USB code like "(046d:0a4d)" to the name Windows shows.
  clean(label) {
    return label
      .replace(/ \([0-9a-f]{4}:[0-9a-f]{4}\)$/i, "")
      .replace(/ \(Bluetooth\)$/i, "")
      .trim();
  },

  // Returns { id } or { problem }. No name means System Default.
  // Chrome turns null into undefined when it passes values to a page, so check for both.
  async find(name) {
    if (name == null) return { id: "" };

    const outputs = (await navigator.mediaDevices.enumerateDevices())
      .filter((d) => d.kind === "audiooutput" && d.deviceId !== "default" && d.deviceId !== "communications");

    // Without microphone permission, Chrome hides the names.
    if (!outputs.some((d) => d.label)) return { problem: "names" };

    const matches = outputs.filter((d) => this.clean(d.label) === name);
    if (matches.length === 1) return { id: matches[0].deviceId };
    return { problem: matches.length === 0 ? "missing" : "duplicate" };
  },
};
