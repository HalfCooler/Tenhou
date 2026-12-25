using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tenhou.Server.Application;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Tests;

internal static partial class Program
{
    private sealed class XmlClient : IAsyncDisposable
    {
        private readonly TcpClient tcp = new();
        private readonly Queue<WireMessage> pending = [];
        private readonly List<byte> partial = [];
        public List<WireMessage> Seen { get; } = [];
        public async Task Connect(int port) => await tcp.ConnectAsync(IPAddress.Loopback, port);
        public async Task Send(string text) => await tcp.GetStream().WriteAsync(Encoding.UTF8.GetBytes(text + '\0'));
        public async Task Send(WireMessage message) => await Send(Wire.Encode(message));
        public Task<WireMessage> Until(string tag) => UntilAny(tag);
        public async Task<WireMessage> UntilAny(string? tag = null)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(45));
            while (true)
            {
                if (pending.TryDequeue(out WireMessage? item))
                {
                    Seen.Add(item);
                    if (item.Tag == "ERR") throw new InvalidOperationException(item.Get("text"));
                    if (tag is null || item.Tag == tag) return item;
                    continue;
                }
                byte[] buffer = new byte[8192];
                int count = await tcp.GetStream().ReadAsync(buffer, timeout.Token);
                Check(count > 0, "Connection closed while awaiting " + tag);
                for (int i = 0; i < count; ++i)
                    if (buffer[i] == 0) { pending.Enqueue(Wire.Parse(Encoding.UTF8.GetString(partial.ToArray()))); partial.Clear(); }
                    else partial.Add(buffer[i]);
            }
        }
        public async Task Login(string name = "NoName", bool register = false, bool origin = false)
        {
            await Send(Wire.Encode("HELO", ("name", name), ("sx", "M")));
            await Until("HELO");
            await Send(Wire.Encode("CAPS", ("version", "1"), ("sx", "M"), ("password", "fixture-password"),
                ("nickname", "协议玩家"), ("register", register ? "1" : "0"), ("lobby", origin ? "origin" : ""),
                ("presentation", "0")));
            await Until("SESSION");
            if (origin) await Until("CHAT");
            else { await Until("CATALOGEND"); await Until("CS"); }
        }
        public ValueTask DisposeAsync() { tcp.Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class BrowserClient : IDisposable
    {
        private readonly ClientWebSocket socket = new();
        private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(12));
        public List<WireMessage> Seen { get; } = [];
        private readonly int webPort;
        public BrowserClient(int webPort) => this.webPort = webPort;
        public async Task Connect()
        {
            socket.Options.SetRequestHeader("Origin", "http://127.0.0.1:" + webPort);
            await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + webPort + "/4/game"), deadline.Token);
        }
        public async Task Send(string tag, params (string Key, object Value)[] values)
        {
            Dictionary<string, string> attrs = values.ToDictionary(v => v.Key, v => Convert.ToString(v.Value) ?? "");
            string json = Wire.EncodeFlatJson(new WireMessage(tag, attrs));
            await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, deadline.Token);
        }
        public async Task SendXml(string xml) =>
            await socket.SendAsync(Encoding.UTF8.GetBytes(xml), WebSocketMessageType.Text, true, deadline.Token);
        public async Task<WireMessage> Until(string tag)
        {
            byte[] buffer = new byte[65536];
            while (true)
            {
                int size = 0;
                ValueWebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(buffer.AsMemory(size), deadline.Token);
                    size += frame.Count;
                } while (!frame.EndOfMessage);
                WireMessage message = Wire.ParseFlatJson(Encoding.UTF8.GetString(buffer, 0, size));
                Seen.Add(message);
                if (message.Tag == "ERR") throw new InvalidOperationException(message.Get("text"));
                if (message.Tag == tag) return message;
            }
        }
        public void Dispose()
        {
            socket.Dispose();
            deadline.Dispose();
        }
    }

    private static async Task ReadyMatch(XmlClient client)
    {
        await client.Until("GO");
        await client.Send("<GOK/>");
        await client.Until("TAIKYOKU");
        await client.Send("<NEXTREADY/>");
        await client.Until("INIT");
    }

    private static async Task PlayXmlHand(XmlClient client)
    {
        int actions = 0;
        while (true)
        {
            WireMessage message = await NextGame(client);
            if (message.Tag is "AGARI" or "RYUUKYOKU")
            {
                if (!message.Attributes.ContainsKey("owari")) await client.Send("<NEXTREADY/>");
                else return;
                continue;
            }
            if (message.Tag == "PROF") return;
            if (!message.Attributes.TryGetValue("t", out string? hintText) || hintText == "0")
            {
                if (message.Tag.Length > 1 && message.Tag[0] == 'T' && char.IsAsciiDigit(message.Tag[1]))
                    await client.Send(Wire.Encode("D", ("p", message.Tag[1..])));
                continue;
            }
            int hint = int.Parse(hintText);
            if ((hint & 16) != 0) await client.Send(Wire.Encode("N", ("type", 7)));
            else if ((hint & 8) != 0) await client.Send(Wire.Encode("N", ("type", 6)));
            else if (message.Tag.Length > 1 && message.Tag[0] == 'T' && char.IsAsciiDigit(message.Tag[1]))
                await client.Send(Wire.Encode("D", ("p", message.Tag[1..])));
            else await client.Send("<N/>");
            Check(++actions < 400, "XML match exceeded action budget");
        }
    }

    private static async Task<WireMessage> NextGame(XmlClient client)
    {
        while (true)
        {
            WireMessage message = await client.UntilAny();
            if (message.Tag is "CLOCK" or "READYACK" or "PAUSED" or "UN" or "GO" or "TAIKYOKU" or "SAIKAI" or "REACH" or "DORA" or "N")
                continue;
            if (message.Tag.Length > 0 && "TUVWDEFGtuvwdefg".Contains(message.Tag[0])
                && (message.Tag.Length == 1 || char.IsAsciiDigit(message.Tag[1]))) return message;
            if (message.Tag is "AGARI" or "RYUUKYOKU" or "PROF" or "INIT" or "REINIT") return message;
        }
    }

    private static async Task PlatformProtocolChecks()
    {
        TcpListener reserve = new(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        TcpListener webReserve = new(IPAddress.Loopback, 0);
        webReserve.Start();
        int webPort = ((IPEndPoint)webReserve.LocalEndpoint).Port;
        webReserve.Stop();
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-platform-xml-" + Guid.NewGuid().ToString("N"));
        var settings = new ServerSettings
        {
            Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0,
            WebUrl = "http://127.0.0.1:" + webPort, HttpEnabled = true, WebSocketEnabled = true, TcpEnabled = true
        };
        settings.Queues[0].Options["length"] = "single";
        settings.Queues[2].Options["length"] = "single";
        var registry = Registries();

        async Task Run(Func<Task> test)
        {
            using SqliteStore store = RuntimeStore.Open(directory);
            using CancellationTokenSource stop = new();
            Platform platform = new(settings, store, registry.Rules, registry.Presentations);
            TcpHost host = new(settings, platform);
            Task tcp = host.RunAsync(stop.Token);
            Task web = Tenhou.Server.Web.ResourceHost.RunAsync(host, settings.WebUrl!, true, true, stop.Token);
            try { await test(); }
            finally { await stop.CancelAsync(); try { await Task.WhenAll(tcp, web); } catch (OperationCanceledException) { } }
        }

        string resume = "";
        await Run(async () =>
        {
            await using XmlClient client = new();
            await client.Connect(port);
            await client.Login("platform_session", register: true, origin: true);
            WireMessage session = client.Seen.First(m => m.Tag == "SESSION");
            resume = session.Get("resume_token");
            Check(resume.Length == 64 && session.Get("panel") == "ranked", "Initial XML session");
            await client.Send(Wire.Encode("CHAT", ("text", "%2Flobby%201234"), ("lobby", "L0000"), ("epoch", 1), ("rid", 1)));
            Check((await client.Until("CHAT")).Get("lobby") == "L1234", "Enter private lobby");
            await client.Send(Wire.Encode("SWITCHPANEL", ("panel", "practice")));
            await client.Until("PANEL");
            await client.Until("CATALOGEND");
            await using XmlClient concurrent = new();
            await concurrent.Connect(port);
            await concurrent.Send(Wire.Encode("RESUME", ("token", resume)));
            Check((await concurrent.Until("RESUMEREJECTED")).Get("reason") == "SessionInUse", "Existing connection was displaced");
        });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        string persisted = ReadStoreText(RuntimeStore.DatabasePath(directory)) + ReadStoreText(RuntimeStore.DatabasePath(directory) + "-wal");
        Check(!persisted.Contains(resume, StringComparison.Ordinal), "Resume credential persisted without hashing");

        await Run(async () =>
        {
            await using XmlClient client = new();
            await client.Connect(port);
            await client.Send(Wire.Encode("RESUME", ("token", resume), ("presentation", "0")));
            WireMessage session = await client.Until("SESSION");
            Check(session.Get("panel") == "practice", "Resume used stored lobby preference");
            await client.Until("CATALOGEND");
            await client.Send("<LOGOUT/>");
            await client.Until("LOGGEDOUT");
            await using XmlClient revoked = new();
            await revoked.Connect(port);
            await revoked.Send(Wire.Encode("RESUME", ("token", resume)));
            Check((await revoked.Until("RESUMEREJECTED")).Get("reason") == "InvalidCredential", "Logout left a reusable credential");
        });
        Console.WriteLine("PASS XML resume, panel persistence and logout");

        await Run(async () =>
        {
            using BrowserClient browser = new(webPort);
            await browser.Connect();
            await browser.SendXml("<Z/>");
            await browser.Until("Z");
            await browser.Send("HELO", ("name", "NoName"), ("sx", "M"));
            await browser.Until("HELO");
            await browser.Send("CAPS", ("version", "1"), ("sx", "M"), ("presentation", "0"));
            WireMessage session = await browser.Until("SESSION");
            Check(session.Get("resume_token").Length == 64, "Browser SESSION missing resume token");
            await browser.Until("CATALOGEND");
            await browser.Send("SETNAME", ("name", "网页玩家"));
            await browser.Send("ROOMCREATE", ("rid", 1), ("rule", "riichi"), ("match_type", "standard4"),
                ("length", "east"), ("full_table", "1"));
            WireMessage room = await browser.Until("ROOM");
            Check(room.Get("full_table") == "1" && room.Get("members") == "1", "Friend room snapshot missing lobby fields");
            await browser.Send("ROOMREAD");
            await browser.Until("ROOM");
        });
        Console.WriteLine("PASS WebSocket flat JSON lobby, heartbeat and friend room");

        await Run(async () =>
        {
            await using XmlClient client = new();
            await client.Connect(port);
            await client.Login();
            await client.Send("<JOIN t=\"0,103\"/>");
            await ReadyMatch(client);
            await PlayXmlHand(client);
            await client.Until("PROF");
            await client.Send("<BYE/>");
            Console.WriteLine("PASS XML 3-player riichi match");

            await client.Send("<JOIN t=\"0,101\"/>");
            await ReadyMatch(client);
            WireMessage init = client.Seen.Last(m => m.Tag == "INIT");
            Check(init.Get("hai").Split(',').Length == 13, "INIT local hand");
        });

        string resumePlay = "";
        string tableId = "";
        await Run(async () =>
        {
            await using XmlClient client = new();
            await client.Connect(port);
            await client.Login("resume_play", register: true);
            resumePlay = client.Seen.First(m => m.Tag == "SESSION").Get("resume_token");
            await client.Send("<JOIN t=\"0,101\"/>");
            await ReadyMatch(client);
            tableId = client.Seen.Last(m => m.Tag == "GO").Get("table");
            WireMessage draw;
            while (true)
            {
                draw = await client.UntilAny();
                if (draw.Tag.Length > 1 && draw.Tag[0] == 'T' && char.IsAsciiDigit(draw.Tag[1])) break;
                if (draw.Attributes.ContainsKey("t")) await client.Send("<N/>");
            }
            await client.Send(Wire.Encode("D", ("p", draw.Tag[1..])));
            WireMessage discarded;
            do { discarded = await client.UntilAny(); }
            while (discarded.Tag != "D" + draw.Tag[1..]);
            Check(discarded.Tag == "D" + draw.Tag[1..], "Actor discard echo must stay uppercase");
        });

        await Run(async () =>
        {
            await using XmlClient client = new();
            await client.Connect(port);
            await client.Send(Wire.Encode("RESUME", ("token", resumePlay)));
            Check((await client.Until("SESSION")).Get("seated") == "1", "Expected seated resume");
            await client.Until("GO");
            WireMessage reinit = await client.Until("REINIT");
            Check(reinit.Get("hai").Split(',').Length is 13 or 14, "REINIT hand size");
            Check(!reinit.Attributes.ContainsKey("hai1") && !reinit.Attributes.ContainsKey("hai2"), "REINIT leaked opponent hands");
            Check(client.Seen.Last(m => m.Tag == "GO").Get("table") == tableId, "Restored a different table");
            await PlayXmlHand(client);
            await client.Until("PROF");
            await client.Send("<BYE/>");
        });
        Console.WriteLine("PASS XML 4-player match, REINIT reconnect, privacy and return");
    }

    private static string ReadStoreText(string path)
    {
        if (!File.Exists(path)) return "";
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd();
    }
}
