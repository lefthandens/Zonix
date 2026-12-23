using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Zonix.Browser;
using Zonix.Services;

namespace Zonix.Tests;

/// <summary>Uses real connections on this PC. The tests in one class run one after another, so they can share ports.</summary>
public sealed class BrowserLinkTests : IDisposable
{
    private const string GoodOrigin = "chrome-extension://" + BrowserLink.ExtensionId;

    private readonly TempFolder _folder = new();
    private readonly SettingsStore _settings;
    private readonly BrowserLink _link;
    private readonly int _port;
    private readonly CancellationToken _timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    public BrowserLinkTests()
    {
        // Zonix itself may be running on the first port.
        _port = BrowserLink.Ports.First(IsFree);
        _settings = new SettingsStore(_folder.FullName);
        _link = new BrowserLink(_settings);
        _link.Start();
    }

    public void Dispose()
    {
        _link.Dispose();
        _settings.Dispose();
        _folder.Dispose();
    }

    private static bool IsFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private async Task<ClientWebSocket> ConnectAsync(string? origin)
    {
        var socket = new ClientWebSocket();
        if (origin is not null)
            socket.Options.SetRequestHeader("Origin", origin);
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/"), _timeout);
        return socket;
    }

    private Task SendAsync(WebSocket socket, object message) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, _timeout);

    private async Task<string> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[4096];
        var part = await socket.ReceiveAsync(buffer, _timeout);
        return Encoding.UTF8.GetString(buffer, 0, part.Count);
    }

    private async Task<ClientWebSocket> PairAsync()
    {
        var socket = await ConnectAsync(GoodOrigin);
        await SendAsync(socket, new { type = "hello", token = _link.PairingCode, instance = "test" });
        Assert.Contains("welcome", await ReceiveAsync(socket));
        return socket;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example")]
    [InlineData("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("null")]
    public async Task Only_our_extension_may_connect(string? origin) =>
        await Assert.ThrowsAsync<WebSocketException>(() => ConnectAsync(origin));

    [Theory]
    [InlineData("""{"type":"hello","token":"wrong"}""")]
    [InlineData("""{"type":"hello"}""")]
    [InlineData("""{"type":"tabs","tabs":[]}""")]
    [InlineData("not json")]
    public async Task A_wrong_pairing_code_is_denied(string message)
    {
        using var socket = await ConnectAsync(GoodOrigin);
        await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, _timeout);
        Assert.Contains("denied", await ReceiveAsync(socket));
        Assert.False(_link.IsConnected);
    }

    [Fact]
    public async Task Tabs_arrive_and_changes_are_sent_back()
    {
        var received = new TaskCompletionSource<IReadOnlyList<TabSnapshot>>();
        _link.TabsChanged += tabs => received.TrySetResult(tabs);
        using var socket = await PairAsync();
        Assert.True(_link.IsConnected);

        await SendAsync(socket, new
        {
            type = "tabs",
            tabs = new object[]
            {
                new { id = 7, title = "Song", site = "youtube.com", volume = 900, muted = true, wanted = "Speakers", needsClick = true },
                new { title = "No ID" },
                "nonsense",
            },
        });
        var tab = Assert.Single(await received.Task.WaitAsync(_timeout));
        Assert.Equal(new TabSnapshot("test/7", "Song", "youtube.com", null, 100, true, "Speakers", null, true, null), tab);

        _link.Move(tab.Key, "Headset (USB)");
        Assert.Equal("""{"type":"change","id":7,"device":"Headset (USB)"}""", await ReceiveAsync(socket));
        _link.Move(tab.Key, null);
        Assert.Equal("""{"type":"change","id":7,"device":null}""", await ReceiveAsync(socket));
    }

    [Fact]
    public async Task A_new_pairing_code_disconnects_the_browser()
    {
        using var socket = await PairAsync();
        var oldCode = _link.PairingCode;
        _link.ReplacePairingCode();
        Assert.NotEqual(oldCode, _link.PairingCode);

        while (_link.IsConnected)
            await Task.Delay(20, _timeout);
    }

    [Fact]
    public void The_extension_id_matches_the_key_in_its_manifest()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "chrome-extension", "manifest.json");
        using var manifest = JsonDocument.Parse(System.IO.File.ReadAllText(path));
        var hash = SHA256.HashData(Convert.FromBase64String(manifest.RootElement.GetProperty("key").GetString()!));
        var id = string.Concat(hash.Take(16).Select(b => $"{(char)('a' + (b >> 4))}{(char)('a' + (b & 15))}"));
        Assert.Equal(BrowserLink.ExtensionId, id);
    }
}
