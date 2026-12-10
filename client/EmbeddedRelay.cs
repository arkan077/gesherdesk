using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GesherDesk;

/// <summary>
/// A relay server built into the app, the same protocol as relay/server.js.
/// Lets one computer on a home or office network act as the server for the others,
/// with nothing else to install. Over the internet a public relay is still needed.
/// </summary>
sealed class EmbeddedRelay : IDisposable
{
    public const int DefaultPort = 8080;
    const int MaxMessage = 16 * 1024 * 1024;

    sealed class Peer
    {
        public required WebSocket Ws;
        public readonly SemaphoreSlim SendLock = new(1, 1);
        public string? Role, Id;
        public Peer? Partner, Pending, PendingHost;
    }

    readonly object _gate = new();
    readonly Dictionary<string, Peer> _hosts = new();
    readonly Dictionary<string, string> _owners;   // id -> sha256(token)
    readonly CancellationTokenSource _cts = new();
    TcpListener? _listener;

    static string OwnersFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GesherDesk", "relay-ids.json");

    public int Port { get; }

    public EmbeddedRelay(int port = DefaultPort)
    {
        Port = port;
        try { _owners = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(OwnersFile)) ?? new(); }
        catch { _owners = new(); }
    }

    /// <summary>Starts listening. Throws if the port is taken.</summary>
    public void Start()
    {
        _listener = new TcpListener(IPAddress.Any, Port);
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    /// <summary>The address other computers on this network should use.</summary>
    public string LanUrl => $"ws://{LanAddress() ?? "localhost"}:{Port}";

    static string? LanAddress()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var props = nic.GetIPProperties();
            if (props.GatewayAddresses.Count == 0) continue;
            foreach (var a in props.UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) return a.Address.ToString();
        }
        return null;
    }

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(() => HandleClient(client));
        }
    }

    async Task HandleClient(TcpClient client)
    {
        using var tcp = client;
        client.NoDelay = true;
        var stream = client.GetStream();
        WebSocket ws;
        try
        {
            if (!await Handshake(stream)) return;
            ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(20) });
        }
        catch { return; }

        var peer = new Peer { Ws = ws };
        var buffer = new byte[64 * 1024];
        using var msg = new MemoryStream();
        try
        {
            while (ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
            {
                var r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (msg.Length + r.Count > MaxMessage) break;
                msg.Write(buffer, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var data = msg.ToArray();
                msg.SetLength(0);
                await OnMessage(peer, data, r.MessageType == WebSocketMessageType.Binary);
            }
        }
        catch { }
        Cleanup(peer);
        try { ws.Abort(); } catch { }
    }

    static async Task<bool> Handshake(NetworkStream stream)
    {
        var buf = new byte[8192];
        int len = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            if (len == buf.Length) return false;
            int n = await stream.ReadAsync(buf.AsMemory(len), timeout.Token);
            if (n == 0) return false;
            len += n;
            if (Encoding.ASCII.GetString(buf, 0, len).Contains("\r\n\r\n")) break;
        }
        var request = Encoding.ASCII.GetString(buf, 0, len);
        string? key = null;
        foreach (var line in request.Split("\r\n"))
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                key = line[(line.IndexOf(':') + 1)..].Trim();
        if (key == null) return false;

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                       $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        return true;
    }

    static async Task Send(Peer p, byte[] data, WebSocketMessageType type, bool dropIfBusy = false)
    {
        if (dropIfBusy) { if (!p.SendLock.Wait(0)) return; }
        else await p.SendLock.WaitAsync();
        try
        {
            if (p.Ws.State == WebSocketState.Open)
                await p.Ws.SendAsync(new ArraySegment<byte>(data), type, true, CancellationToken.None);
        }
        catch { }
        finally { p.SendLock.Release(); }
    }

    static Task SendJson(Peer? p, object o) =>
        p == null ? Task.CompletedTask : Send(p, JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text);

    static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    async Task OnMessage(Peer p, byte[] data, bool binary)
    {
        Peer? partner;
        lock (_gate) partner = p.Partner;

        // Paired: forward.
        if (partner != null)
        {
            if (binary)
            {
                if (p.Role == "host") await Send(partner, data, WebSocketMessageType.Binary, dropIfBusy: true);
                return;
            }
            JsonElement m0;
            try { using var d = JsonDocument.Parse(data); m0 = d.RootElement.Clone(); } catch { return; }
            if (m0.Str("type") == "ping") return;
            if (m0.Str("type") == "end") { await Unpair(p, notifySelf: true); return; }
            await Send(partner, data, WebSocketMessageType.Text);
            return;
        }
        if (binary) return;

        JsonElement m;
        try { using var d = JsonDocument.Parse(data); m = d.RootElement.Clone(); } catch { return; }

        switch (m.Str("type"))
        {
            case "register":
            {
                string id, token;
                lock (_gate)
                {
                    if (p.Role != null) return;
                    var reqId = m.Str("id");
                    var reqToken = m.Str("token");
                    bool owned = reqId is { Length: 9 } && reqToken != null && _owners.TryGetValue(reqId, out var h) && h == Sha(reqToken);
                    if (owned && !_hosts.ContainsKey(reqId!)) { id = reqId!; token = reqToken!; }
                    else
                    {
                        do id = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000).ToString();
                        while (_owners.ContainsKey(id) || _hosts.ContainsKey(id));
                        token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
                        _owners[id] = Sha(token);
                        SaveOwners();
                    }
                    p.Role = "host";
                    p.Id = id;
                    _hosts[id] = p;
                }
                await SendJson(p, new { type = "registered", id, token });
                break;
            }

            case "connect":
            {
                Peer? host;
                string? error = null;
                lock (_gate)
                {
                    if (p.Role is not (null or "controller")) return;
                    p.Role = "controller";
                    var id = new string((m.Str("id") ?? "").Where(char.IsDigit).ToArray());
                    if (!_hosts.TryGetValue(id, out host)) error = "not_found";
                    else if (host.Partner != null || host.Pending != null) error = "busy";
                    else { host.Pending = p; p.PendingHost = host; }
                }
                if (error != null) { await SendJson(p, new { type = "error", code = error }); return; }
                var name = m.Str("name") ?? "unknown";
                await SendJson(host, new { type = "request", password = m.Str("password") ?? "", name = name.Length > 64 ? name[..64] : name });
                break;
            }

            case "accept":
            {
                Peer? c;
                lock (_gate)
                {
                    if (p.Role != "host") return;
                    c = p.Pending;
                    if (c != null) { p.Pending = null; c.PendingHost = null; p.Partner = c; c.Partner = p; }
                }
                if (c == null) await SendJson(p, new { type = "ended" });
                else await SendJson(c, new { type = "accepted" });
                break;
            }

            case "reject":
            {
                Peer? c;
                lock (_gate)
                {
                    if (p.Role != "host") return;
                    c = p.Pending;
                    p.Pending = null;
                    if (c != null) c.PendingHost = null;
                }
                await SendJson(c, new { type = "rejected", reason = m.Str("reason") ?? "declined" });
                break;
            }
        }
    }

    async Task Unpair(Peer p, bool notifySelf)
    {
        Peer? partner;
        lock (_gate)
        {
            partner = p.Partner;
            p.Partner = null;
            if (partner != null) partner.Partner = null;
        }
        if (partner != null) await SendJson(partner, new { type = "ended" });
        if (notifySelf) await SendJson(p, new { type = "ended" });
    }

    void Cleanup(Peer p)
    {
        Peer? waitingController = null;
        lock (_gate)
        {
            if (p.Role == "host" && p.Id != null && _hosts.TryGetValue(p.Id, out var h) && h == p) _hosts.Remove(p.Id);
            if (p.Pending != null) { waitingController = p.Pending; p.Pending.PendingHost = null; p.Pending = null; }
            if (p.PendingHost != null) { if (p.PendingHost.Pending == p) p.PendingHost.Pending = null; p.PendingHost = null; }
        }
        if (waitingController != null) _ = SendJson(waitingController, new { type = "rejected", reason = "host_offline" });
        _ = Unpair(p, notifySelf: false);
    }

    void SaveOwners()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OwnersFile)!);
            File.WriteAllText(OwnersFile, JsonSerializer.Serialize(_owners));
        }
        catch { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
    }
}
