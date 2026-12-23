using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Zonix.Audio;

/// <summary>A device that was just looked up. Whoever asked for it must dispose <see cref="Device"/>.</summary>
/// <param name="IsDefault">The device Windows uses for normal sound.</param>
/// <param name="IsCallDefault">The device Windows uses for calls. Often the same one.</param>
public sealed record FoundDevice(MMDevice Device, string Id, bool IsDefault, bool IsCallDefault);

/// <summary>Finds speakers and microphones, and tells when they come, go, or stop being the default.</summary>
public interface IAudioDeviceService : IDisposable
{
    /// <summary>Raised on a Windows thread. Only set a flag in the handler, and return at once.</summary>
    event Action? Changed;

    /// <summary>All connected devices of one kind. Call it from a background thread.</summary>
    IReadOnlyList<FoundDevice> Find(DataFlow flow);

    /// <summary>Start clean at the next search, for example after the Windows Audio service was restarted.</summary>
    void Reset();
}

/// <summary>The only place in Zonix that searches for audio devices. The mixer and MicZone share it.</summary>
public sealed class AudioDeviceService : IAudioDeviceService
{
    private readonly Lock _lock = new();
    private MMDeviceEnumerator? _enumerator;
    private DeviceEvents? _events; // Kept here so it stays alive while Windows calls it.
    private bool _wasReset;

    public event Action? Changed;

    public IReadOnlyList<FoundDevice> Find(DataFlow flow)
    {
        List<FoundDevice> found = [];
        bool isBack;
        lock (_lock)
        {
            Connect();
            var defaultId = GetDefaultId(flow, Role.Multimedia);
            var callDefaultId = GetDefaultId(flow, Role.Communications);

            var endpoints = _enumerator!.EnumerateAudioEndPoints(flow, DeviceState.Active);
            for (var i = 0; i < endpoints.Count; i++)
            {
                try
                {
                    var device = endpoints[i];
                    var id = device.ID;
                    found.Add(new FoundDevice(device, id, id == defaultId, id == callDefaultId));
                }
                catch (Exception ex)
                {
                    // A device can vanish while we look at it. Leave it out; the others still work.
                    Trace.TraceWarning($"Skipped an audio device: {ex.Message}");
                }
            }

            isBack = _wasReset;
            _wasReset = false;
        }

        // Nobody was told about changes between the reset and now, so let everyone look again.
        if (isBack)
            Changed?.Invoke();
        return found;
    }

    public void Reset()
    {
        lock (_lock)
        {
            Disconnect();
            _wasReset = true;
        }
    }

    public void Dispose()
    {
        lock (_lock)
            Disconnect();
    }

    private void Connect()
    {
        if (_enumerator is not null)
            return;

        var enumerator = new MMDeviceEnumerator();
        var events = new DeviceEvents(() => Changed?.Invoke());
        enumerator.RegisterEndpointNotificationCallback(events);
        _enumerator = enumerator;
        _events = events;
    }

    private string? GetDefaultId(DataFlow flow, Role role)
    {
        if (!_enumerator!.HasDefaultAudioEndpoint(flow, role))
            return null;

        using var device = _enumerator.GetDefaultAudioEndpoint(flow, role);
        return device.ID;
    }

    private void Disconnect()
    {
        try
        {
            if (_events is not null)
                _enumerator?.UnregisterEndpointNotificationCallback(_events);
            _enumerator?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Audio cleanup: {ex.Message}"); // Windows audio is already gone.
        }

        _events = null;
        _enumerator = null;
    }

    private sealed class DeviceEvents(Action changed) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => changed();
        public void OnDeviceAdded(string deviceId) => changed();
        public void OnDeviceRemoved(string deviceId) => changed();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => changed();
        public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
    }
}

/// <summary>What Windows says about a device.</summary>
public static class DeviceInfo
{
    /// <summary>Which part of Windows found the device, such as USB or BTHENUM.</summary>
    private static readonly PropertyKey Enumerator = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);

    /// <summary>Windows calls it "Speakers (Realtek(R) Audio)". This gives the two parts separately.</summary>
    public static (string Name, string HardwareName) GetNames(MMDevice device)
    {
        var hardwareName = device.DeviceFriendlyName;
        var fullName = device.FriendlyName;
        var suffix = $" ({hardwareName})";
        return (fullName.EndsWith(suffix, StringComparison.Ordinal) ? fullName[..^suffix.Length] : fullName, hardwareName);
    }

    public static bool IsBluetooth(MMDevice device)
    {
        try
        {
            return device.Properties.Contains(Enumerator)
                && device.Properties[Enumerator].Value is string name
                && name.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not read how a device is connected: {ex.Message}");
            return false;
        }
    }
}
