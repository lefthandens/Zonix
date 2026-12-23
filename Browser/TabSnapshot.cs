namespace Zonix.Browser;

/// <summary>One browser tab that plays sound.</summary>
/// <param name="Key">Identifies the tab for as long as the browser runs.</param>
/// <param name="Site">For example "youtube.com". Empty when the browser hides it.</param>
/// <param name="Icon">The website's icon as a PNG in Base64, or null.</param>
/// <param name="Volume">0 to 100.</param>
/// <param name="WantedDevice">The device Zonix asked for. Null means System Default.</param>
/// <param name="Device">The device it really plays on. Null means System Default.</param>
/// <param name="NeedsClick">True when the browser waits for a click on the extension before the tab can change.</param>
/// <param name="Problem">"names", "missing", "duplicate" or null.</param>
public sealed record TabSnapshot(
    string Key,
    string Title,
    string Site,
    string? Icon,
    int Volume,
    bool IsMuted,
    string? WantedDevice,
    string? Device,
    bool NeedsClick,
    string? Problem);

/// <summary>Changes tabs in the browser. Devices are given by their Windows name, because browsers use other IDs.</summary>
public interface IBrowserTabs
{
    void SetVolume(string tabKey, int volume);

    void SetMute(string tabKey, bool isMuted);

    /// <param name="deviceName">Null means System Default.</param>
    void Move(string tabKey, string? deviceName);
}
