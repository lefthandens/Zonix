using System.IO;
using Zonix.Audio;
using Zonix.Browser;

namespace Zonix.Tests;

/// <summary>Stands in for Windows audio and writes down every request.</summary>
internal sealed class FakeMixer : IAudioMixerService
{
    private readonly List<string> _requests = [];

#pragma warning disable CS0067 // The rules never listen to these.
    public event Action<MixerSnapshot>? SnapshotChanged;
    public event Action<RoutingFailure>? RoutingFailed;
#pragma warning restore CS0067

    public IReadOnlyDictionary<AppOnDevice, float> Levels { get; } = new Dictionary<AppOnDevice, float>();
    public bool MetersEnabled { get; set; }

    public void Start() { }
    public void SetVolume(AppOnDevice app, float volume) => _requests.Add($"volume {app.AppKey} {volume * 100:0}");
    public void SetMute(AppOnDevice app, bool isMuted) => _requests.Add($"mute {app.AppKey} {isMuted}");
    public void SetAllMuted(bool isMuted) => _requests.Add($"mute all {isMuted}");
    public void MoveApp(AppOnDevice app, string? deviceId) => _requests.Add($"move {app.AppKey} {deviceId ?? "default"}");
    public void Dispose() { }

    /// <summary>Returns the requests made since the last call.</summary>
    public string[] Take()
    {
        var taken = _requests.ToArray();
        _requests.Clear();
        return taken;
    }
}

/// <summary>Stands in for the browser and writes down every request.</summary>
internal sealed class FakeBrowser : IBrowserTabs
{
    private readonly List<string> _requests = [];

    public void SetVolume(string tabKey, int volume) => _requests.Add($"volume {tabKey} {volume}");
    public void SetMute(string tabKey, bool isMuted) => _requests.Add($"mute {tabKey} {isMuted}");
    public void Move(string tabKey, string? deviceName) => _requests.Add($"move {tabKey} {deviceName ?? "default"}");

    public string[] Take()
    {
        var taken = _requests.ToArray();
        _requests.Clear();
        return taken;
    }
}

/// <summary>A folder for one test's settings, removed afterwards.</summary>
internal sealed class TempFolder : IDisposable
{
    public string FullName { get; } = Directory.CreateTempSubdirectory("zonix-tests-").FullName;

    public string SettingsFile => Path.Combine(FullName, "settings.json");

    public void Dispose() => Directory.Delete(FullName, recursive: true);
}
