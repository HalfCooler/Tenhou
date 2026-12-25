using System;
using System.Collections.Generic;
using System.Globalization;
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
using Tenhou.Server.Rules.Guobiao;
using Tenhou.Server.Rules.Riichi;
using Tenhou.Server.Rules.Sichuan;


namespace Tenhou.Server.Tests;

internal static class A01AuthChecks
{
    public static async Task Run()
    {
        await WindowsGuestAndRegisteredLogin();
        await WindowsAuthPositiveAndNegative();
        await WindowsInvalidDuplicateAndNickname();
        await WindowsGpidIsNotOwnership();
        await WindowsUnauthenticatedCommandsRejected();
        await WebGuestAndRegisteredLoginWithoutAuth();
        await WebRawPxrZByeAndAuthRejected();
        await WebInvalidDuplicateAndGpid();
        await LocalIssuanceIsNotOfficialRegistration();
        await SamePublicNameDifferentIds();
        await LegacyPlatformHandshakeStillPresent();
        await NativeTidHeloUsesOriginWindowsHandshake();
        Console.WriteLine("A01AuthChecks passed");
    }

    private static async Task WindowsGuestAndRegisteredLogin()
    {
        await using Harness host = await Harness.Start();
        host.Platform.AllowOriginWindowsHelo = true;
        string issued = host.Platform.IssueLocalId("同名甲", "M");
        await host.Listen();
        await using OriginTcp guest = new();
        await guest.Connect(host.Port);
        await guest.Send("<Z />");
        await guest.Until("Z");
        await guest.Send("<HELO name=\"NoName\" sx=\"M\" tid=\"w0\" />");
        WireMessage hello = await guest.Until("HELO");
        Check(hello.Get("uname") != "TENHOU-PLATFORM", "Windows guest still received platform HELO");
        Check(hello.Get("uname") == "NoName", "Windows guest uname");
        Check(!hello.Attributes.ContainsKey("auth"), "Windows guest HELO must not invent official AUTH");
        Check(hello.Attributes.ContainsKey("PF4") && hello.Attributes.ContainsKey("PF3"), "Windows guest missing lifetime fields");
        await guest.Send("<PXR V=\"9\" />");
        await guest.Until("RANKING");

        await using OriginTcp registered = new();
        await registered.Connect(host.Port);
        await registered.Send(Wire.Encode("HELO", ("name", issued), ("sx", "F"), ("tid", "w0")));
        WireMessage registeredHello = await registered.Until("HELO");
        Check(registeredHello.Get("uname") == issued, "Windows registered uname must be the login id");
        Check(registeredHello.Attributes.ContainsKey("auth"), "Local Windows registered HELO omitted compatibility auth");
        await registered.Send(Wire.Encode("AUTH", ("val", AuthResponse(registeredHello.Get("auth")))));
        await registered.Send("<PXR V=\"9\" />");
        await registered.Until("RANKING");
        Console.WriteLine("PASS A01 Windows guest and registered origin login");
    }

    private static async Task WindowsAuthPositiveAndNegative()
    {
        await using Harness host = await Harness.Start();
        host.Platform.AllowOriginWindowsHelo = true;
        string issued = host.Platform.IssueLocalId("auth-user", "M");
        await host.Listen();

        await using (OriginTcp ok = new())
        {
            await ok.Connect(host.Port);
            await ok.Send(Wire.Encode("HELO", ("name", issued), ("sx", "M"), ("tid", "w0")));
            WireMessage hello = await ok.Until("HELO");
            await ok.Send(Wire.Encode("AUTH", ("val", AuthResponse(hello.Get("auth")))));
            await ok.Send("<PXR V=\"1\" />");
            await ok.Until("RANKING");
        }

        await using (OriginTcp bad = new())
        {
            await bad.Connect(host.Port);
            await bad.Send(Wire.Encode("HELO", ("name", issued), ("sx", "M"), ("tid", "w0")));
            WireMessage hello = await bad.Until("HELO");
            Check(hello.Attributes.ContainsKey("auth"), "AUTH negative case missing challenge");
            await bad.Send("<AUTH val=\"00000000-deadbeef\" />");
            WireMessage err = await bad.Until("ERR");
            Check(err.Get("code").Length > 0, "Wrong AUTH did not fail");
            await bad.Send("<JOIN t=\"0,81\" />");
            await bad.ExpectClosedOrErr();
        }

        await using (OriginTcp missing = new())
        {
            await missing.Connect(host.Port);
            await missing.Send(Wire.Encode("HELO", ("name", issued), ("sx", "M"), ("tid", "w0")));
            await missing.Until("HELO");
            await missing.Send("<PXR V=\"9\" />");
            WireMessage err = await missing.Until("ERR");
            Check(err.Get("code").Length > 0, "PXR before required AUTH was accepted");
        }
        Console.WriteLine("PASS A01 Windows AUTH positive and negative");
    }

    private static async Task WindowsInvalidDuplicateAndNickname()
    {
        await using Harness host = await Harness.Start();
        host.Platform.AllowOriginWindowsHelo = true;
        string issued = host.Platform.IssueLocalId("公开昵称", "M");
        await host.Listen();

        await using (OriginTcp invalid = new())
        {
            await invalid.Connect(host.Port);
            await invalid.Send("<HELO name=\"ID00000000-00000000\" sx=\"M\" tid=\"w0\" />");
            WireMessage err = await invalid.Until("ERR");
            Check(err.Get("code").Length > 0, "Invalid Windows ID accepted");
        }

        await using OriginTcp first = new();
        await first.Connect(host.Port);
        await first.Send(Wire.Encode("HELO", ("name", issued), ("sx", "M"), ("tid", "w0")));
        WireMessage hello = await first.Until("HELO");
        await first.Send(Wire.Encode("AUTH", ("val", AuthResponse(hello.Get("auth")))));
        await first.Send("<PXR V=\"9\" />");
        await first.Until("RANKING");

        await using (OriginTcp duplicate = new())
        {
            await duplicate.Connect(host.Port);
            await duplicate.Send(Wire.Encode("HELO", ("name", issued), ("sx", "M"), ("tid", "w0")));
            WireMessage err = await duplicate.Until("ERR");
            Check(err.Get("code").Length > 0, "Duplicate Windows login accepted");
        }

        await using (OriginTcp nickname = new())
        {
            await nickname.Connect(host.Port);
            await nickname.Send("<HELO name=\"公开昵称\" sx=\"M\" tid=\"w0\" />");
            WireMessage err = await nickname.Until("ERR");
            Check(err.Get("code").Length > 0, "Nickname was accepted as Windows login subject");
        }
        Console.WriteLine("PASS A01 Windows invalid, duplicate and nickname rejection");
    }

    private static async Task WindowsGpidIsNotOwnership()
    {
        await using Harness host = await Harness.Start();
        host.Platform.AllowOriginWindowsHelo = true;
        string owner = host.Platform.IssueLocalId("owner", "M");
        string other = host.Platform.IssueLocalId("other", "F");
        await host.Listen();
        await using OriginTcp first = new();
        await first.Connect(host.Port);
        await first.Send(Wire.Encode("HELO", ("name", owner), ("sx", "M"), ("tid", "w0")));
        WireMessage hello = await first.Until("HELO");
        await first.Send(Wire.Encode("AUTH", ("val", AuthResponse(hello.Get("auth")))));
        await first.Send("<PXR V=\"9\" />");
        await first.Until("RANKING");

        await using OriginTcp second = new();
        await second.Connect(host.Port);
        await second.Send(Wire.Encode("HELO", ("name", other), ("gpid", "foreign-gpid-not-owner"), ("sx", "F"), ("tid", "w0")));
        WireMessage otherHello = await second.Until("HELO");
        Check(otherHello.Get("uname") == other, "gpid rebound the connection to another account");
        Check(otherHello.Get("uname") != owner, "gpid was treated as ownership proof");
        await second.Send(Wire.Encode("AUTH", ("val", AuthResponse(otherHello.Get("auth")))));
        await second.Send("<PXR V=\"9\" />");
        await second.Until("RANKING");
        Console.WriteLine("PASS A01 Windows gpid is not ownership");
    }

    private static async Task WindowsUnauthenticatedCommandsRejected()
    {
        await using Harness host = await Harness.Start();
        await host.Listen();
        await using OriginTcp client = new();
        await client.Connect(host.Port);
        await client.Send("<PXR V=\"9\" />");
        WireMessage pxr = await client.Until("ERR");
        Check(pxr.Get("code").Length > 0, "Unauthenticated PXR accepted");

        await using OriginTcp join = new();
        await join.Connect(host.Port);
        await join.Send("<JOIN t=\"0,81\" />");
        WireMessage joinErr = await join.Until("ERR");
        Check(joinErr.Get("code").Length > 0, "Unauthenticated JOIN accepted");
        Console.WriteLine("PASS A01 Windows unauthenticated commands rejected");
    }

    private static async Task WebGuestAndRegisteredLoginWithoutAuth()
    {
        await using Harness host = await Harness.Start();
        string issued = host.Platform.IssueLocalId("web-user", "M");
        await host.Listen();
        using (OriginWeb guest = new(host.WebPort))
        {
            await guest.Connect();
            await guest.SendJson("HELO", ("name", "NoName"), ("sx", "M"));
            WireMessage hello = await guest.Until("HELO");
            Check(hello.Get("uname") != "TENHOU-PLATFORM", "Web guest still received platform HELO");
            Check(hello.Get("uname") == "NoName", "Web guest uname");
            Check(!hello.Attributes.ContainsKey("auth"), "Web HELO must not require AUTH");
            Check(guest.Seen.All(m => m.Tag != "AUTH"), "Web login emitted AUTH");
        }

        using (OriginWeb registered = new(host.WebPort))
        {
            await registered.Connect();
            await registered.SendJson("HELO", ("name", issued), ("sx", "M"));
            WireMessage hello = await registered.Until("HELO");
            Check(hello.Get("uname") == issued, "Web registered uname");
            Check(!hello.Attributes.ContainsKey("auth"), "Web registered HELO must not copy Windows AUTH");
            await registered.SendXml("<PXR V=\"9\"/>");
            await registered.Until("RANKING");
        }
        Console.WriteLine("PASS A01 Web guest and registered login without AUTH");
    }

    private static async Task WebRawPxrZByeAndAuthRejected()
    {
        await using Harness host = await Harness.Start();
        await host.Listen();
        using OriginWeb client = new(host.WebPort);
        await client.Connect();
        await client.SendXml("<Z/>");
        await client.Until("Z");
        await client.SendJson("HELO", ("name", "NoName"), ("sx", "M"));
        await client.Until("HELO");
        await client.SendXml("<PXR v=\"9\"/>");
        await client.Until("RANKING");
        await client.SendXml("<Z/>");
        await client.Until("Z");
        await client.SendXml("<AUTH val=\"should-not-apply\"/>");
        WireMessage err = await client.Until("ERR");
        Check(err.Get("code").Length > 0, "Web AUTH was accepted");
        Console.WriteLine("PASS A01 Web raw PXR/Z and AUTH rejection");

        using OriginWeb bye = new(host.WebPort);
        await bye.Connect();
        await bye.SendJson("HELO", ("name", "NoName"), ("sx", "M"));
        await bye.Until("HELO");
        await bye.SendXml("<BYE/>");
        await bye.ExpectClosedOrErr();
        Console.WriteLine("PASS A01 Web raw BYE reached origin handler");
    }

    private static async Task WebInvalidDuplicateAndGpid()
    {
        await using Harness host = await Harness.Start();
        string issued = host.Platform.IssueLocalId("web-dup", "M");
        await host.Listen();
        using (OriginWeb invalid = new(host.WebPort))
        {
            await invalid.Connect();
            await invalid.SendJson("HELO", ("name", "ID00000000-00000000"), ("sx", "M"));
            WireMessage err = await invalid.Until("ERR");
            Check(err.Get("code").Length > 0, "Invalid Web ID accepted");
        }

        using OriginWeb first = new(host.WebPort);
        await first.Connect();
        await first.SendJson("HELO", ("name", issued), ("sx", "M"));
        await first.Until("HELO");

        using (OriginWeb duplicate = new(host.WebPort))
        {
            await duplicate.Connect();
            await duplicate.SendJson("HELO", ("name", issued), ("sx", "M"));
            WireMessage err = await duplicate.Until("ERR");
            Check(err.Get("code").Length > 0, "Duplicate Web login accepted");
        }

        using (OriginWeb gpid = new(host.WebPort))
        {
            await gpid.Connect();
            await gpid.SendJson("HELO", ("name", "NoName"), ("sx", "M"), ("gpid", issued));
            WireMessage hello = await gpid.Until("HELO");
            Check(hello.Get("uname") == "NoName", "Web gpid replaced guest identity");
        }
        Console.WriteLine("PASS A01 Web invalid, duplicate and gpid isolation");
    }

    private static async Task LocalIssuanceIsNotOfficialRegistration()
    {
        await using Harness host = await Harness.Start();
        host.Platform.AllowOriginWindowsHelo = true;
        string issued = host.Platform.IssueLocalId("issued", "M");
        await host.Listen();
        Check(IsWebLoginId(issued), "Issued id is not accepted by Web 1141 form");
        Check(IsWindowsLoginId(issued), "Issued id is not accepted by Windows form");
        Check(host.Store.FindByLoginId(issued) is not null, "Issued id was not stored");
        Check(host.Store.FindByPublicName("issued").Count == 1, "Public name lookup lost the issued player");
        await using OriginTcp client = new();
        await client.Connect(host.Port);
        await client.Send(Wire.Encode("HELO", ("name", issued), ("sx", "M"), ("tid", "w0")));
        WireMessage hello = await client.Until("HELO");
        Check(hello.Get("uname") == issued, "Locally issued id could not log in");
        Console.WriteLine("PASS A01 local ID issuance can log in; official registration remains unverified");
    }

    private static async Task SamePublicNameDifferentIds()
    {
        await using Harness host = await Harness.Start();
        host.Platform.AllowOriginWindowsHelo = true;
        string firstId = host.Platform.IssueLocalId("相同显示名", "M");
        string secondId = host.Platform.IssueLocalId("相同显示名", "F");
        await host.Listen();
        Check(firstId != secondId, "Issuance reused a login id");
        Check(host.Store.FindByPublicName("相同显示名").Count == 2, "Same public name collapsed to one player");

        await using OriginTcp first = new();
        await first.Connect(host.Port);
        await first.Send(Wire.Encode("HELO", ("name", firstId), ("sx", "M"), ("tid", "w0")));
        WireMessage hello1 = await first.Until("HELO");
        await first.Send(Wire.Encode("AUTH", ("val", AuthResponse(hello1.Get("auth")))));
        await first.Until("LN");

        await using OriginTcp second = new();
        await second.Connect(host.Port);
        await second.Send(Wire.Encode("HELO", ("name", secondId), ("sx", "F"), ("tid", "w0")));
        WireMessage hello2 = await second.Until("HELO");
        Check(hello2.Get("uname") == secondId && hello1.Get("uname") == firstId, "Same public name mixed login subjects");
        await second.Send(Wire.Encode("AUTH", ("val", AuthResponse(hello2.Get("auth")))));
        await second.Until("LN");
        Console.WriteLine("PASS A01 same public name keeps distinct login ids");
    }

    private static async Task LegacyPlatformHandshakeStillPresent()
    {
        await using Harness host = await Harness.Start();
        await host.Listen();
        await using OriginTcp client = new();
        await client.Connect(host.Port);
        await client.Send("<HELO name=\"NoName\" sx=\"M\" />");
        WireMessage hello = await client.Until("HELO");
        Check(hello.Get("uname") == "TENHOU-PLATFORM" && hello.Get("version") == "1", "Legacy platform HELO was removed");
        await client.Send("<CAPS version=\"1\" token=\"\" sx=\"M\" presentation=\"0\" />");
        WireMessage session = await client.Until("SESSION");
        Check(session.Get("token").Length == 64, "Legacy CAPS/SESSION path missing");
        Console.WriteLine("PASS A01 legacy platform handshake remains until I01");
    }

    private static async Task NativeTidHeloUsesOriginWindowsHandshake()
    {
        await using Harness host = await Harness.Start();
        await host.Listen();
        await using OriginTcp client = new();
        await client.Connect(host.Port);
        await client.Send("<HELO name=\"NoName\" sx=\"M\" tid=\"w0\" />");
        WireMessage hello = await client.Until("HELO");
        Check(hello.Get("uname") == "NoName",
            "Production TCP tid=w0 HELO must use origin Windows login");
        Check(hello.Get("uname") != "TENHOU-PLATFORM",
            "Production TCP tid=w0 HELO still returned platform handshake");
        Check(!hello.Attributes.ContainsKey("auth"), "Windows guest HELO must not invent official AUTH");
        Check(hello.Attributes.ContainsKey("PF4") && hello.Attributes.ContainsKey("PF3"),
            "Origin Windows guest HELO missing lifetime fields");
        await client.Send("<PXR V=\"9\" />");
        await client.Until("RANKING");
        Console.WriteLine("PASS A01/A02 production native tid=w0 client uses origin Windows handshake");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static bool IsWindowsLoginId(string id) =>
        id.Length == 19 && id.StartsWith("ID", StringComparison.Ordinal) && id[10] == '-'
        && id[2..10].All(char.IsAsciiLetterOrDigit) && id[11..].All(char.IsAsciiLetterOrDigit);

    private static bool IsWebLoginId(string id) =>
        id.Length == 19 && id.StartsWith("ID", StringComparison.Ordinal) && id[10] == '-'
        && id[2..10].All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')
        && id[11..].All(char.IsAsciiLetterOrDigit) && !id.StartsWith("ID00000000", StringComparison.Ordinal);

    private static readonly uint[] AuthTable =
    [
        4129170786u, 3225465664u, 643717713u, 3921069994u,
        3593408605u, 38016083u, 2763975236u, 3634488961u, 3889429448u, 568446438u, 3275163606u, 4107603335u
    ];

    internal static string AuthResponse(string challenge)
    {
        if (challenge.Length != 17 || challenge[8] != '-') return challenge;
        int index = (int)(uint.Parse("2" + challenge.Substring(2, 6), CultureInfo.InvariantCulture) % (60u - challenge[7]));
        uint value = Convert.ToUInt32(challenge[9..], 16) ^ AuthTable[index];
        return challenge[..9] + value.ToString("x8", CultureInfo.InvariantCulture);
    }

    private sealed class Harness : IAsyncDisposable
    {
        public required string Directory;
        public required int Port;
        public required int WebPort;
        public required SqliteStore Store;
        public required Platform Platform;
        public required CancellationTokenSource Stop;
        public Task Host = Task.CompletedTask;
        public Task Web = Task.CompletedTask;

        public static Task<Harness> Start()
        {
            string directory = Path.Combine(Path.GetTempPath(), "tenhou-a01-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start();
            int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
            TcpListener webReserve = new(IPAddress.Loopback, 0); webReserve.Start();
            int webPort = ((IPEndPoint)webReserve.LocalEndpoint).Port; webReserve.Stop();
            ServerSettings settings = new()
            {
                Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0,
                WebUrl = "http://127.0.0.1:" + webPort, HttpEnabled = true, WebSocketEnabled = true, TcpEnabled = true
            };
            RuleRegistry rules = new(); rules.Register(new RiichiRuleSet()); rules.Register(new SichuanRuleSet()); rules.Register(new GuobiaoRuleSet());
            PresentationRegistry presentations = new(); presentations.Register("riichi-v1", v => new RiichiPresentation(v));
            presentations.Register("mahjong-v1", v => new VariantPresentation(v));
            SqliteStore store = RuntimeStore.Open(directory);
            Platform platform = new(settings, store, rules, presentations);
            return Task.FromResult(new Harness
            {
                Directory = directory, Port = port, WebPort = webPort, Store = store, Platform = platform,
                Settings = settings, Stop = new CancellationTokenSource(), Host = Task.CompletedTask, Web = Task.CompletedTask
            });
        }

        public ServerSettings Settings { get; init; } = null!;

        public async Task Listen()
        {
            TcpHost tcp = new(Settings, Platform);
            Host = tcp.RunAsync(Stop.Token);
            Web = Tenhou.Server.Web.ResourceHost.RunAsync(tcp, Settings.WebUrl!, true, true, Stop.Token);
            await Task.Delay(150);
        }

        public async ValueTask DisposeAsync()
        {
            await Stop.CancelAsync();
            try { await Task.WhenAll(Host, Web); } catch (OperationCanceledException) { }
            Store.Dispose();
            Stop.Dispose();
        }
    }

    private sealed class OriginTcp : IAsyncDisposable
    {
        private readonly TcpClient tcp = new();
        private readonly Queue<WireMessage> pending = [];
        private readonly List<byte> partial = [];
        public List<WireMessage> Seen { get; } = [];
        public async Task Connect(int port) => await tcp.ConnectAsync(IPAddress.Loopback, port);
        public async Task Send(string text) => await tcp.GetStream().WriteAsync(Encoding.UTF8.GetBytes(text + '\0'));
        public async Task<WireMessage> Until(string tag)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
            while (true)
            {
                if (pending.TryDequeue(out WireMessage? item))
                {
                    Seen.Add(item);
                    if (item.Tag == tag) return item;
                    continue;
                }
                byte[] buffer = new byte[8192];
                int count = await tcp.GetStream().ReadAsync(buffer, timeout.Token);
                if (count == 0) throw new Exception("Connection closed while awaiting " + tag);
                for (int i = 0; i < count; ++i)
                    if (buffer[i] == 0) { pending.Enqueue(Wire.Parse(Encoding.UTF8.GetString(partial.ToArray()))); partial.Clear(); }
                    else partial.Add(buffer[i]);
            }
        }
        public async Task ExpectClosedOrErr()
        {
            try
            {
                WireMessage message = await Until("ERR");
                Check(message.Tag == "ERR", "Expected rejection");
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or SocketException
                || error.Message.Contains("Connection closed", StringComparison.Ordinal))
            {
            }
        }
        public ValueTask DisposeAsync() { tcp.Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class OriginWeb : IDisposable
    {
        private readonly ClientWebSocket socket = new();
        private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(8));
        private readonly int webPort;
        public List<WireMessage> Seen { get; } = [];
        public OriginWeb(int webPort) => this.webPort = webPort;
        public async Task Connect()
        {
            socket.Options.SetRequestHeader("Origin", "http://127.0.0.1:" + webPort);
            await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + webPort + "/4/game"), deadline.Token);
        }
        public async Task SendJson(string tag, params (string Key, object Value)[] values)
        {
            Dictionary<string, string> attrs = values.ToDictionary(v => v.Key, v => Convert.ToString(v.Value, CultureInfo.InvariantCulture) ?? "");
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
                if (frame.MessageType == WebSocketMessageType.Close) throw new Exception("WebSocket closed while awaiting " + tag);
                WireMessage message = Wire.ParseFlatJson(Encoding.UTF8.GetString(buffer, 0, size));
                Seen.Add(message);
                if (message.Tag == tag) return message;
            }
        }
        public async Task ExpectClosedOrErr()
        {
            try { await Until("ERR"); }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException or IOException
                || error.Message.Contains("closed", StringComparison.OrdinalIgnoreCase))
            {
            }
        }
        public void Dispose()
        {
            socket.Dispose();
            deadline.Dispose();
        }
    }
}
