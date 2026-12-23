using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Zonix.Services;

namespace Zonix.Browser;

/// <summary>Talks to the Zonix extension: receives its list of tabs and sends it changes.</summary>
public sealed class BrowserLink : IBrowserTabs, IDisposable
{
    /// <summary>Follows from the "key" in the extension's manifest.json, so it is the same on every PC.</summary>
    public const string ExtensionId = "mkaaciapofemghkfkinejcngciloljlj";

    /// <summary>The extension tries the same ports.</summary>
    public static readonly int[] Ports = [47831, 47832, 47833];

    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private const int MaxTabs = 200;
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The extension reconnects by itself. Keep its cards this long, so they don't flicker.</summary>
    private static readonly TimeSpan KeepTabsAfterDisconnect = TimeSpan.FromSeconds(5);

    private readonly SettingsStore _settings;
    private readonly LocalWebSocketServer _server;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Connection> _connections = []; // One for each browser or browser profile.
    private readonly Dictionary<string, IReadOnlyList<TabSnapshot>> _tabs = [];
    private readonly Dictionary<string, IReadOnlyDictionary<string, float>> _levels = [];
    private volatile IReadOnlyDictionary<string, float> _allLevels = new Dictionary<string, float>();

    public BrowserLink(SettingsStore settings)
    {
        _settings = settings;
        _server = new LocalWebSocketServer($"chrome-extension://{ExtensionId}", ServeAsync);
        if (string.IsNullOrWhiteSpace(settings.Current.BrowserPairingCode))
            CreatePairingCode();
    }

    /// <summary>Raised on a background thread.</summary>
    public event Action<IReadOnlyList<TabSnapshot>>? TabsChanged;

    /// <summary>Raised on a background thread when a browser connects or disconnects.</summary>
    public event Action? ConnectionChanged;

    public string PairingCode => _settings.Current.BrowserPairingCode;

    public bool IsConnected
    {
        get
        {
            lock (_lock)
                return _connections.Count > 0;
        }
    }

    /// <summary>False when other programs use all of our ports.</summary>
    public bool IsListening { get; private set; }

    /// <summary>The live sound level of each captured tab. Safe to read from any thread.</summary>
    public IReadOnlyDictionary<string, float> Levels => _allLevels;

    public void Start() => IsListening = _server.Start(Ports) is not null;

    /// <summary>Makes a new code and disconnects every browser that used the old one.</summary>
    public void ReplacePairingCode()
    {
        CreatePairingCode();
        lock (_lock)
        {
            foreach (var connection in _connections.Values)
                connection.Outbox.Writer.TryComplete();
        }
    }

    public void SetVolume(string tabKey, int volume) => Send(tabKey, id => new { type = "change", id, volume });

    public void SetMute(string tabKey, bool isMuted) => Send(tabKey, id => new { type = "change", id, muted = isMuted });

    public void Move(string tabKey, string? deviceName) => Send(tabKey, id => new { type = "change", id, device = deviceName });

    public void Dispose() => _server.Dispose();

    private void CreatePairingCode()
    {
        _settings.Current.BrowserPairingCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _settings.Save();
    }

    private void Send(string tabKey, Func<int, object> createMessage)
    {
        var separator = tabKey.LastIndexOf('/');
        lock (_lock)
        {
            if (_connections.TryGetValue(tabKey[..separator], out var connection))
                connection.Outbox.Writer.TryWrite(JsonSerializer.Serialize(createMessage(int.Parse(tabKey[(separator + 1)..]))));
        }
    }

    // ---- One connection ----

    private sealed record Connection(string Instance, Channel<string> Outbox);

    private async Task ServeAsync(WebSocket socket, CancellationToken stop)
    {
        using var hello = await ReceiveHelloAsync(socket, stop).ConfigureAwait(false);
        if (hello is null || !HasRightCode(hello.RootElement))
        {
            await SendAsync(socket, """{"type":"denied"}""", stop).ConfigureAwait(false);
            await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Wrong pairing code", stop).ConfigureAwait(false);
            return;
        }

        var instance = Limit(GetText(hello.RootElement, "instance"), 64) ?? "";
        var connection = new Connection(instance, Channel.CreateUnbounded<string>());
        connection.Outbox.Writer.TryWrite("""{"type":"welcome"}""");
        lock (_lock)
        {
            if (_connections.Remove(instance, out var old))
                old.Outbox.Writer.TryComplete(); // The same browser reconnected.
            _connections[instance] = connection;
        }

        ConnectionChanged?.Invoke();
        try
        {
            // Whichever ends first ends the connection.
            using var ending = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var sending = SendAllAsync(socket, connection, ending.Token);
            var receiving = ReceiveAllAsync(socket, connection, ending.Token);
            await Task.WhenAny(sending, receiving).ConfigureAwait(false);
            ending.Cancel();
            await Task.WhenAll(sending, receiving).ConfigureAwait(false);
        }
        finally
        {
            Disconnected(connection);
        }
    }

    private static async Task<JsonDocument?> ReceiveHelloAsync(WebSocket socket, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(HelloTimeout);
        return await ReceiveAsync(socket, 1024, timeout.Token).ConfigureAwait(false);
    }

    private bool HasRightCode(JsonElement hello) =>
        GetText(hello, "type") == "hello"
        && GetText(hello, "token") is { } token
        && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(token.ToUpperInvariant()), Encoding.UTF8.GetBytes(PairingCode));

    private void Disconnected(Connection connection)
    {
        lock (_lock)
        {
            if (_connections.GetValueOrDefault(connection.Instance) != connection)
                return; // Already replaced by a newer connection.

            _connections.Remove(connection.Instance);
            _levels.Remove(connection.Instance);
            MergeLevels();
        }

        ConnectionChanged?.Invoke();
        _ = Task.Delay(KeepTabsAfterDisconnect).ContinueWith(_ =>
        {
            lock (_lock)
            {
                if (_connections.ContainsKey(connection.Instance) || !_tabs.Remove(connection.Instance))
                    return;
            }

            PublishTabs();
        }, TaskScheduler.Default);
    }

    private static async Task SendAllAsync(WebSocket socket, Connection connection, CancellationToken stop)
    {
        await foreach (var message in connection.Outbox.Reader.ReadAllAsync(stop).ConfigureAwait(false))
            await SendAsync(socket, message, stop).ConfigureAwait(false);
    }

    private static Task SendAsync(WebSocket socket, string message, CancellationToken stop) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, stop);

    private async Task ReceiveAllAsync(WebSocket socket, Connection connection, CancellationToken stop)
    {
        while (await ReceiveAsync(socket, MaxMessageBytes, stop).ConfigureAwait(false) is { } message)
        {
            using (message)
            {
                switch (GetText(message.RootElement, "type"))
                {
                    case "tabs":
                        var tabs = ReadTabs(connection.Instance, message.RootElement);
                        lock (_lock)
                            _tabs[connection.Instance] = tabs;
                        PublishTabs();
                        break;
                    case "levels":
                        var levels = ReadLevels(connection.Instance, message.RootElement);
                        lock (_lock)
                        {
                            _levels[connection.Instance] = levels;
                            MergeLevels();
                        }

                        break;
                }
            }
        }
    }

    /// <summary>Returns null when the connection closes or sends something that isn't a sensible message.</summary>
    private static async Task<JsonDocument?> ReceiveAsync(WebSocket socket, int maxBytes, CancellationToken stop)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, stop).ConfigureAwait(false);
            if (part.MessageType != WebSocketMessageType.Text || message.Length + part.Count > maxBytes)
                return null;

            message.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage)
                continue;

            try
            {
                var document = JsonDocument.Parse(message.ToArray());
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    return document;

                document.Dispose();
            }
            catch (JsonException ex)
            {
                Trace.TraceWarning($"Unreadable message from the browser: {ex.Message}");
            }

            return null;
        }
    }

    // ---- Reading messages. Nothing from outside is trusted to have the right shape. ----

    private static List<TabSnapshot> ReadTabs(string instance, JsonElement message)
    {
        var tabs = new List<TabSnapshot>();
        if (!message.TryGetProperty("tabs", out var list) || list.ValueKind != JsonValueKind.Array)
            return tabs;

        foreach (var tab in list.EnumerateArray().Take(MaxTabs))
        {
            if (tab.ValueKind != JsonValueKind.Object || GetNumber(tab, "id") is not { } id)
                continue;

            tabs.Add(new TabSnapshot(
                $"{instance}/{id}",
                Limit(GetText(tab, "title"), 200) ?? "",
                Limit(GetText(tab, "site"), 253) ?? "",
                GetText(tab, "icon") is { Length: <= 64 * 1024 } icon ? icon : null,
                Math.Clamp(GetNumber(tab, "volume") ?? 100, 0, 100),
                IsTrue(tab, "muted"),
                Limit(GetText(tab, "wanted"), 300),
                Limit(GetText(tab, "device"), 300),
                IsTrue(tab, "needsClick"),
                Limit(GetText(tab, "problem"), 20)));
        }

        return tabs.DistinctBy(tab => tab.Key).ToList();
    }

    private static Dictionary<string, float> ReadLevels(string instance, JsonElement message)
    {
        var levels = new Dictionary<string, float>();
        if (message.TryGetProperty("levels", out var list) && list.ValueKind == JsonValueKind.Object)
        {
            foreach (var level in list.EnumerateObject().Take(MaxTabs))
            {
                if (level.Value.ValueKind == JsonValueKind.Number && level.Value.TryGetSingle(out var value))
                    levels[$"{instance}/{level.Name}"] = Math.Clamp(value, 0f, 1f);
            }
        }

        return levels;
    }

    private static string? GetText(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? GetNumber(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool IsTrue(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Limit(string? text, int length) => text?.Length > length ? text[..length] : text;

    // ---- Combining browsers ----

    private void PublishTabs()
    {
        List<TabSnapshot> all;
        lock (_lock)
            all = _tabs.Values.SelectMany(tabs => tabs).ToList();
        TabsChanged?.Invoke(all);
    }

    /// <summary>Call while holding the lock.</summary>
    private void MergeLevels() =>
        _allLevels = _levels.Values.SelectMany(levels => levels).ToDictionary(level => level.Key, level => level.Value);
}
