using Zonix.Audio;
using Zonix.Browser;
using Zonix.Services;

namespace Zonix.Profiles;

/// <summary>
/// Remembers what you change, and applies it again when an app opens, a device returns or you switch profile.
/// Every change you make in Zonix goes through here. Use it from one thread only.
/// </summary>
public sealed class ProfileService(IAudioMixerService mixer, IBrowserTabs browser, SettingsStore settings)
{
    public const int MaxNameLength = 24;

    /// <summary>Apps whose rule was applied since they opened, and whether their chosen device was connected then.</summary>
    private readonly Dictionary<string, bool> _applied = [];

    /// <summary>The same for browser tabs, with the website each tab showed at that time.</summary>
    private readonly Dictionary<string, (string Site, bool IsConnected)> _appliedTabs = [];

    private MixerSnapshot _snapshot = new([], null);
    private IReadOnlyList<TabSnapshot> _tabs = [];

    /// <summary>Raised when profiles are added, renamed, removed or switched, or when their rules change.</summary>
    public event Action? Changed;

    public IReadOnlyList<Profile> Profiles => settings.Current.Profiles;

    public Profile Active => settings.Current.Active;

    // ---- Changes made by the user ----

    public void SetVolume(AppOnDevice app, string appName, int volume)
    {
        Remember(app.AppKey, appName, rule => rule with { Volume = volume });
        mixer.SetVolume(app, volume / 100f);
    }

    public void SetMute(AppOnDevice app, string appName, bool isMuted)
    {
        Remember(app.AppKey, appName, rule => rule with { IsMuted = isMuted });
        mixer.SetMute(app, isMuted);
    }

    public void MoveApp(AppOnDevice app, string appName, RuleDevice device)
    {
        Remember(app.AppKey, appName, rule => rule with { Device = device });
        _applied[app.AppKey] = true;
        mixer.MoveApp(app, device.Id);
    }

    // Tabs come and go, so their choices are remembered for the website.

    public static string GetSiteKey(string site) => $"site:{site}";

    public void SetTabVolume(TabSnapshot tab, int volume)
    {
        RememberSite(tab, rule => rule with { Volume = volume });
        browser.SetVolume(tab.Key, volume);
    }

    public void SetTabMute(TabSnapshot tab, bool isMuted)
    {
        RememberSite(tab, rule => rule with { IsMuted = isMuted });
        browser.SetMute(tab.Key, isMuted);
    }

    public void MoveTab(TabSnapshot tab, RuleDevice device)
    {
        RememberSite(tab, rule => rule with { Device = device });
        _appliedTabs[tab.Key] = (tab.Site, true);
        browser.Move(tab.Key, device.Id is null ? null : device.Name);
    }

    private void RememberSite(TabSnapshot tab, Func<AppRule, AppRule> change)
    {
        if (tab.Site.Length > 0)
            Remember(GetSiteKey(tab.Site), tab.Site, change);
    }

    /// <summary>Windows refused this move, so don't try it again every time the app opens.</summary>
    public void ForgetFailedMove(string appKey, string? deviceId)
    {
        if (Active.Rules.TryGetValue(appKey, out var rule) && rule.Device is { } device && device.Id == deviceId)
        {
            Active.Rules[appKey] = rule with { Device = null };
            SaveAndNotify();
        }
    }

    private void Remember(string appKey, string appName, Func<AppRule, AppRule> change)
    {
        // Windows remembers its own system sounds, separately for each device.
        if (appKey == AppIdentity.SystemSounds.Key)
            return;

        var rule = Active.Rules.GetValueOrDefault(appKey) ?? new AppRule();
        Active.Rules[appKey] = change(rule with { AppName = appName });
        SaveAndNotify();
    }

    // ---- Applying rules ----

    /// <summary>Call for every change in apps or devices.</summary>
    public void Update(MixerSnapshot snapshot)
    {
        _snapshot = snapshot;

        var running = snapshot.Zones
            .SelectMany(zone => zone.Apps, (zone, app) => (zone.DeviceId, App: app))
            .Where(entry => !entry.App.IsSystemSounds)
            .GroupBy(entry => entry.App.Key)
            .ToDictionary(group => group.Key, group => group.ToList());

        // Forget closed apps, so their rule is applied again the next time they open.
        foreach (var closed in _applied.Keys.Where(key => !running.ContainsKey(key)).ToList())
            _applied.Remove(closed);

        foreach (var (key, places) in running)
        {
            var rule = Active.Rules.GetValueOrDefault(key);
            var deviceId = FindDevice(rule?.Device);
            var isConnected = rule?.Device?.Id is null || deviceId is not null;

            var justOpened = !_applied.TryGetValue(key, out var wasConnected);
            if (!justOpened && wasConnected == isConnected)
                continue;

            _applied[key] = isConnected;
            if (rule is null)
                continue;

            if (justOpened)
                ApplyVolume(rule, key, places);

            // When the chosen device is missing, deviceId is null here, which means System Default.
            if (rule.Device is not null && places[0].App.RoutedDeviceId != deviceId)
                mixer.MoveApp(new AppOnDevice(places[0].DeviceId, key), deviceId);
        }

        UpdateTabs(_tabs); // A device may have come or gone.
    }

    /// <summary>Call for every change in browser tabs. Works like <see cref="Update"/>, but per website.</summary>
    public void UpdateTabs(IReadOnlyList<TabSnapshot> tabs)
    {
        _tabs = tabs;
        if (_snapshot.Zones.Count == 0)
            return; // The devices are not known yet.

        var open = tabs.Select(tab => tab.Key).ToHashSet();
        foreach (var closed in _appliedTabs.Keys.Where(key => !open.Contains(key)).ToList())
            _appliedTabs.Remove(closed);

        foreach (var tab in tabs)
        {
            var rule = tab.Site.Length > 0 ? Active.Rules.GetValueOrDefault(GetSiteKey(tab.Site)) : null;
            var deviceId = FindDevice(rule?.Device);
            var isConnected = rule?.Device?.Id is null || deviceId is not null;

            var isNew = !_appliedTabs.TryGetValue(tab.Key, out var applied) || applied.Site != tab.Site;
            if (!isNew && applied.IsConnected == isConnected)
                continue;

            _appliedTabs[tab.Key] = (tab.Site, isConnected);
            if (rule is null)
                continue;

            if (isNew && rule.Volume is { } volume && volume != tab.Volume)
                browser.SetVolume(tab.Key, volume);
            if (isNew && rule.IsMuted is { } isMuted && isMuted != tab.IsMuted)
                browser.SetMute(tab.Key, isMuted);

            var deviceName = _snapshot.Zones.FirstOrDefault(zone => zone.DeviceId == deviceId)?.FullName;
            if (rule.Device is not null && tab.WantedDevice != deviceName)
                browser.Move(tab.Key, deviceName);
        }
    }

    private void ApplyVolume(AppRule rule, string key, List<(string DeviceId, AppSnapshot App)> places)
    {
        foreach (var (deviceId, app) in places)
        {
            var target = new AppOnDevice(deviceId, key);
            if (rule.Volume is { } volume && volume != (int)Math.Round(app.Volume * 100))
                mixer.SetVolume(target, volume / 100f);
            if (rule.IsMuted is { } isMuted && isMuted != app.IsMuted)
                mixer.SetMute(target, isMuted);
        }
    }

    /// <summary>The name of the disconnected device this app will go back to, or null.</summary>
    public string? GetAwaitedDevice(string appKey) =>
        Active.Rules.GetValueOrDefault(appKey)?.Device is { Id: not null } device && FindDevice(device) is null
            ? device.Name
            : null;

    /// <summary>The ID of the device if it is connected. Looks at the ID first, then the name.</summary>
    private string? FindDevice(RuleDevice? device)
    {
        if (device?.Id is null)
            return null;

        if (_snapshot.Zones.Any(zone => zone.DeviceId == device.Id))
            return device.Id;

        var sameName = _snapshot.Zones.Where(zone => zone.FullName == device.Name).ToList();
        return sameName.Count == 1 ? sameName[0].DeviceId : null;
    }

    // ---- Managing profiles ----

    public void Switch(Profile profile)
    {
        if (profile == Active)
            return;

        settings.Current.ActiveProfile = profile.Name;
        ApplyEverything();
        SaveAndNotify();
    }

    /// <summary>Makes a copy of the active profile and switches to it, so nothing changes until you change it.</summary>
    public Profile Add()
    {
        var name = "New profile";
        for (var number = 2; !IsNameFree(name, null); number++)
            name = $"New profile {number}";

        var profile = new Profile { Name = name, Rules = new(Active.Rules), Mic = Active.Mic, SoundCollection = Active.SoundCollection };
        settings.Current.Profiles.Add(profile);
        settings.Current.ActiveProfile = name;
        SaveAndNotify();
        return profile;
    }

    /// <summary>Returns what is wrong with the name, or null when it was changed.</summary>
    public string? Rename(Profile profile, string name)
    {
        name = name.Trim();
        if (name == profile.Name)
            return null;
        if (name.Length == 0)
            return "Type a name for this profile.";
        if (name.Length > MaxNameLength)
            return $"Use {MaxNameLength} characters or fewer.";
        if (!IsNameFree(name, profile))
            return "Another profile already has this name.";

        if (profile == Active)
            settings.Current.ActiveProfile = name;
        profile.Name = name;
        SaveAndNotify();
        return null;
    }

    /// <summary>The last profile can't be deleted.</summary>
    public void Delete(Profile profile)
    {
        if (Profiles.Count == 1)
            return;

        var wasActive = profile == Active;
        settings.Current.Profiles.Remove(profile);
        if (wasActive)
        {
            settings.Current.ActiveProfile = Profiles[0].Name;
            ApplyEverything();
        }

        SaveAndNotify();
    }

    /// <summary>Stops remembering an app in the active profile. The app keeps its current device and volume.</summary>
    public void Forget(string appKey)
    {
        if (Active.Rules.Remove(appKey))
            SaveAndNotify();
    }

    private bool IsNameFree(string name, Profile? except) =>
        !Profiles.Any(p => p != except && p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));

    private void ApplyEverything()
    {
        _applied.Clear();
        _appliedTabs.Clear();
        Update(_snapshot);
    }

    private void SaveAndNotify()
    {
        settings.Save();
        Changed?.Invoke();
    }
}
