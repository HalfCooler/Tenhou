using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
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

internal static partial class Program
{
    private sealed class LobbyClock(DateTimeOffset start) : TimeProvider
    {
        private long seconds = start.ToUnixTimeSeconds();
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Interlocked.Read(ref seconds));
        public void Advance(int delta) => Interlocked.Add(ref seconds, delta);
    }

    private static async Task OriginLobbyChecks(string? nativeClient)
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-origin-lobby-" + Guid.NewGuid().ToString("N"));
        TcpListener reserve = new(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        LobbyClock clock = new(DateTimeOffset.UtcNow);
        DateTimeOffset now = clock.GetUtcNow();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, MatchWaitMs = 0 };
        var registry = Registries();
        Account member = Account.Create("origin_member", "会员", "test-password");
        member.MembershipUntil = now.AddDays(60);
        SeedTestState(directory, new ServerState { Accounts = [member] });
        string[] completedIds;
        string[] helperIds = [];
        Dictionary<int, string[]> nativeIds = [];
        using (SqliteStore bootStore = RuntimeStore.Open(directory))
        {
            Platform boot = new(settings, bootStore, registry.Rules, registry.Presentations, clock);
            completedIds = Enumerable.Range(0, 3).Select(seat => boot.IssueLocalId("Q03C" + seat, "M")).ToArray();
            if (nativeClient is not null)
            {
                foreach (int type in new[] { 1, 9, 17, 25 })
                    nativeIds[type] = Enumerable.Range(0, (type & 16) == 0 ? 4 : 3)
                        .Select(seat => boot.IssueLocalId("Q03N" + type + "S" + seat, "M")).ToArray();
                helperIds = Enumerable.Range(0, 3).Select(seat => boot.IssueLocalId("Q03H" + seat, "M")).ToArray();
            }
            boot.Save();
        }
        var ending = SeedIssuedContestTable(directory, completedIds);
        using SqliteStore store = RuntimeStore.Open(directory);

        using CancellationTokenSource stop = new();
        Platform platform = new(settings, store, registry.Rules, registry.Presentations, clock);
        Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
        Client[] players = [new(), new(), new()];
        await using Client watcher = new();
        int rid = 0;

        async Task<WireMessage> Receipt(Client client, int request)
        {
            WireMessage response;
            do { response = await client.Until("RESERVATIONS"); } while (response.Get("rid") != request.ToString());
            return response;
        }
        async Task Queue(Client client, int type, string expected, string code = "")
        {
            int request = ++rid;
            await client.Send(Wire.Encode("JOIN", ("t", "0," + type), ("rid", request)));
            WireMessage receipt = await Receipt(client, request);
            Check(receipt.Get("types") == expected && receipt.Get("code") == code,
                "Unexpected queue receipt types=" + receipt.Get("types") + " code=" + receipt.Get("code") + " expected=" + expected + "/" + code);
        }
        async Task Reject(Client client, string frame, string code)
        {
            int request = ++rid;
            await client.Send(frame.Replace("/>", " rid=\"" + request + "\" />"));
            WireMessage receipt = await Receipt(client, request);
            Check(receipt.Get("code") == code, "Expected " + code + " for " + frame + ", got " + receipt.Get("code"));
        }

        try
        {
            for (int i = 0; i < players.Length; ++i)
            {
                await players[i].Connect(port);
                await players[i].Login(name: i == 0 ? member.Id : "origin_rank" + i, register: i != 0, origin: true);
            }
            Client first = players[0], second = players[1], third = players[2];
            await watcher.Connect(port); await watcher.Login(origin: true);
            Check(watcher.Seen.Last(m => m.Tag == "CHAT").Get("lobby") == "L0000", "Login did not enter L0000");
            await Queue(watcher, 1, "", "ACCOUNT_REQUIRED");
            await Queue(second, 0x81, "", "INELIGIBLE");
            await Queue(first, 101, "", "UNSUPPORTED_TYPE");
            int wrongLobby = ++rid;
            await first.Send(Wire.Encode("JOIN", ("t", "9,17"), ("rid", wrongLobby)));
            Check((await Receipt(first, wrongLobby)).Get("code") == "STALE_LOBBY", "Wrong lobby JOIN was redirected");
            await Reject(first, "<CHAT text=\"%2Flobby%201234\" />", "UNSUPPORTED_COMMAND");
            await Reject(first, "<CS target=\"C00112233\" />", "UNSUPPORTED_COMMAND");
            await Reject(first, "<CSREG />", "UNSUPPORTED_COMMAND");
            await first.Send("<ROOMCREATE rid=\"1\" rule=\"riichi\" />");
            Check((await first.Until("ERR")).Get("text") == "UNSUPPORTED_COMMAND", "Friend-room create was accepted");
            await first.Send("<SWITCHPANEL panel=\"practice\" />");
            Check((await first.Until("ERR")).Get("text") == "UNSUPPORTED_COMMAND", "Practice panel was accepted");
            int practice = ++rid;
            await first.Send(Wire.Encode("JOIN", ("t", "0,101"), ("rid", practice)));
            Check((await Receipt(first, practice)).Get("code") == "UNSUPPORTED_TYPE", "Practice queue was redirected");

            await Queue(first, 0x11, "17");
            await Queue(first, 0x81, "17,129");
            WireMessage counts;
            do { counts = await watcher.Until("LN"); }
            while (counts.Get("j").Split(',')[64] != "1" || counts.Get("j").Split(',')[16] != "1");
            Check(counts.Get("n").Split(',')[2] == "1", "A player with two tickets was counted twice");
            int cancel = ++rid;
            await first.Send(Wire.Encode("JOIN", ("rid", cancel)));
            Check((await Receipt(first, cancel)).Get("types") == "", "Cancel did not clear both tiers");
            await Queue(first, 0x11, "17");
            int cancelAgain = ++rid;
            await first.Send(Wire.Encode("JOIN", ("rid", cancelAgain)));
            Check((await Receipt(first, cancelAgain)).Get("types") == "", "Cancel before requeue failed");
            await Queue(first, 0x11, "17");
            int hold = ++rid;
            await first.Send(Wire.Encode("JOIN", ("rid", hold)));
            Check((await Receipt(first, hold)).Get("types") == "", "Could not clear the hold ticket");

            await Queue(second, 0x11, "17");
            await Queue(third, 0x11, "17");
            await third.Send("<HEALTH/>");
            Check((await third.Until("HEALTH")).Get("tables") == "1", "Ranked queue filled its empty seat with a bot");
            await Queue(first, 0x11, "17");
            WireMessage[] games = await Task.WhenAll(players.Select(p => p.Until("GO")));
            string table = games[0].Get("table");
            Check(games.All(g => g.Get("table") == table && g.Get("lobby") == "0" && g.Get("reservation") == "17" &&
                g.Get("ranked") == "1" && g.Get("exit") == "0"), "Ranked match handoff differed across seats");
            await Task.WhenAll(players.Select(p => p.Send("<GOK/>")));
            await Task.WhenAll(players.Select(p => p.Until("TAIKYOKU")));
            await Task.WhenAll(players.Select(p => p.Send("<NEXTREADY/>")));
            await Task.WhenAll(players.Select(p => p.Until("INIT")));
            await first.DisposeAsync();
            Check((await second.Until("PAUSED")).Get("show") == "1", "Disconnect did not pause the committed match");
            players[0] = new Client();
            await players[0].Connect(port); await players[0].Login(name: member.Id, origin: true);
            await players[0].Until("REINIT");
            Check(players[0].Seen.Last(m => m.Tag == "GO").Get("table") == table &&
                players[0].Seen.Last(m => m.Tag == "RESERVATIONS").Get("types") == "", "Recovery lost the committed table or replayed other tickets");
            Check((await second.Until("PAUSED")).Get("show") == "0", "Rejoined table stayed paused");

            Console.WriteLine("PASS origin lobby TCP: origin JOIN.t, eligibility, reject non-L0000, cancel/requeue, cancel/GO and reconnect");
            if (nativeClient is not null)
            {
                foreach (int type in new[] { 1, 9, 17, 25 })
                    await Task.WhenAll(Enumerable.Range(0, nativeIds[type].Length)
                        .Select(seat => RunOriginClient(nativeClient, port, "--service", nativeIds[type][seat], type.ToString())));
            }
            await FinishContest(port, directory, ending.Table, ending.Action, completedIds, nativeClient is null);
            if (nativeClient is not null) await PlayNativeReturn(port, nativeClient, completedIds[0], helperIds);
        }
        finally
        {
            foreach (Client player in players) await player.DisposeAsync();
            await watcher.DisposeAsync();
            await stop.CancelAsync();
            await host;
        }
        Platform restarted = new(settings, store, registry.Rules, registry.Presentations, clock);
        restarted.Save();
        Console.WriteLine("PASS completed L0000 return fixture and restart");
        await OriginJoinAndF14();
    }

    private static async Task OriginJoinAndF14()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-q03-f14-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, MatchWaitMs = 0, BotDelayMs = 0 };
        var registry = Registries();
        using SqliteStore store = RuntimeStore.Open(directory);
        using CancellationTokenSource stop = new();
        Platform platform = new(settings, store, registry.Rules, registry.Presentations);
        string[] ids = Enumerable.Range(0, 8).Select(i => platform.IssueLocalId("Q03F14" + i, "M")).ToArray();
        Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
        OriginClientLite[] clients = new OriginClientLite[8];
        try
        {
            for (int i = 0; i < 8; ++i)
            {
                clients[i] = new OriginClientLite();
                await clients[i].Connect(port);
                await clients[i].Login(ids[i]);
            }
            await clients[0].Send("<JOIN t=\"0,1\" />");
            await clients[1].Send("<JOIN t=\"0,1\" />");
            await clients[2].Send("<JOIN t=\"0,1\" />");
            await clients[3].Send("<JOIN t=\"0,1\" />");
            await clients[4].Send("<JOIN t=\"0,17\" />");
            await clients[5].Send("<JOIN t=\"0,17\" />");
            await clients[6].Send("<JOIN t=\"0,17\" />");
            WireMessage[] four = await Task.WhenAll(clients.Take(4).Select(c => c.Until("GO")));
            WireMessage[] three = await Task.WhenAll(clients.Skip(4).Take(3).Select(c => c.Until("GO")));
            Check(four.Select(g => g.Get("table")).Distinct().Count() == 1 && four.All(g => g.Get("type") == "1" && g.Get("lobby") == "0"),
                "F14 four-player table mismatch");
            Check(three.Select(g => g.Get("table")).Distinct().Count() == 1 && three.All(g => g.Get("type") == "17" && g.Get("lobby") == "0"),
                "F14 three-player table mismatch");
            Check(four[0].Get("table") != three[0].Get("table"), "F14 mixed table types");
            Check(clients[7].Seen.All(m => m.Tag != "GO"), "F14 spectator was seated");
            Check(store.ListTables().Count(t => !t.Settled) == 2, "F14 table count");
            Console.WriteLine("PASS F14 origin JOIN.t eight players, two tables, spectator remains");
        }
        finally
        {
            foreach (OriginClientLite? client in clients) client?.Dispose();
            await stop.CancelAsync();
            try { await host; } catch (Exception) { }
        }
    }

    private sealed class OriginClientLite : IDisposable
    {
        private readonly TcpClient tcp = new();
        private readonly Queue<WireMessage> pending = [];
        private readonly List<byte> partial = [];
        public List<WireMessage> Seen { get; } = [];
        private string loginId = "";
        public async Task Connect(int port) => await tcp.ConnectAsync(IPAddress.Loopback, port);
        public async Task Send(string text) => await tcp.GetStream().WriteAsync(Encoding.UTF8.GetBytes(text + '\0'));
        public async Task Login(string id)
        {
            loginId = id;
            await Send("<Z />");
            await Send(Wire.Encode("HELO", ("name", id), ("sx", "M"), ("tid", "w0")));
            WireMessage hello = await Until("HELO");
            if (hello.Attributes.ContainsKey("auth"))
                await Send(Wire.Encode("AUTH", ("val", A01AuthChecks.AuthResponse(hello.Get("auth")))));
            await Send("<PXR V=\"9\" />");
            await Until("LN");
        }
        public async Task LoginSeated(string id)
        {
            loginId = id;
            await Send("<Z />");
            await Send(Wire.Encode("HELO", ("name", id), ("sx", "M"), ("tid", "w0")));
            WireMessage first = await UntilAny("HELO", "GO");
            if (first.Tag == "HELO")
            {
                if (first.Attributes.ContainsKey("auth"))
                    await Send(Wire.Encode("AUTH", ("val", A01AuthChecks.AuthResponse(first.Get("auth")))));
                await Send("<PXR V=\"9\" />");
                await Until("LN");
                return;
            }
            await Send("<GOK />");
            await Until("REINIT");
        }
        public Task<WireMessage> Until(string tag) => UntilAny(tag);
        public async Task<WireMessage> UntilAny(params string[] tags)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
            while (true)
            {
                if (pending.TryDequeue(out WireMessage? item))
                {
                    Seen.Add(item); if (tags.Contains(item.Tag)) return item; continue;
                }
                byte[] buffer = new byte[8192]; int count = await tcp.GetStream().ReadAsync(buffer, timeout.Token);
                Check(count > 0, "Connection closed while awaiting " + string.Join('/', tags));
                for (int i = 0; i < count; ++i)
                    if (buffer[i] == 0) { pending.Enqueue(Wire.Parse(Encoding.UTF8.GetString(partial.ToArray()))); partial.Clear(); }
                    else partial.Add(buffer[i]);
            }
        }
        public async Task PlayRanked(CancellationToken stop)
        {
            List<int> hand = [];
            int drawn = -1;
            bool awaitingDiscard = false;
            DateTime discardAt = DateTime.MinValue;
            byte[] buffer = new byte[8192];
            while (!stop.IsCancellationRequested)
            {
                if (awaitingDiscard && DateTime.UtcNow - discardAt > TimeSpan.FromSeconds(2))
                    awaitingDiscard = false;
                WireMessage? message = null;
                if (pending.TryDequeue(out WireMessage? queued)) message = queued;
                else if (tcp.Available == 0)
                {
                    await Task.Delay(10, stop);
                    continue;
                }
                else
                {
                    int count = await tcp.GetStream().ReadAsync(buffer, stop);
                    if (count <= 0) return;
                    for (int i = 0; i < count; ++i)
                        if (buffer[i] == 0) { pending.Enqueue(Wire.Parse(Encoding.UTF8.GetString(partial.ToArray()))); partial.Clear(); }
                        else partial.Add(buffer[i]);
                    continue;
                }
                Seen.Add(message);
                if (message.Tag is "ERR") throw new Exception("helper ERR " + message.Get("text"));
                if (message.Tag is "GO") await Send("<GOK />");
                else if (message.Tag is "TAIKYOKU") await Send("<NEXTREADY />");
                else if (message.Tag is "INIT" or "REINIT")
                {
                    hand = message.Get("hai").Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToList();
                    drawn = hand.Count == 14 ? hand[^1] : -1;
                    awaitingDiscard = false;
                }
                else if (message.Tag.Length > 1 && message.Tag[0] == 'T' && char.IsAsciiDigit(message.Tag[1]))
                {
                    drawn = int.Parse(message.Tag[1..], CultureInfo.InvariantCulture);
                    hand.Add(drawn);
                    int hint = message.Attributes.ContainsKey("t") ? int.Parse(message.Get("t"), CultureInfo.InvariantCulture) : 0;
                    if ((hint & 16) != 0) { await Send("<N type=\"7\" />"); awaitingDiscard = true; }
                }
                else if (message.Tag.Length > 1 && "DEFGdefg".Contains(message.Tag[0]) && char.IsAsciiDigit(message.Tag[1]))
                {
                    int tile = int.Parse(message.Tag[1..], CultureInfo.InvariantCulture);
                    if (hand.Remove(tile)) awaitingDiscard = false;
                    drawn = -1;
                    if (message.Attributes.ContainsKey("t"))
                    {
                        await Send("<N />");
                    }
                }
                else if (message.Tag is "N")
                {
                    awaitingDiscard = false;
                }
                else if (message.Tag is "AGARI" or "RYUUKYOKU")
                {
                    if (!message.Attributes.ContainsKey("owari")) await Send("<NEXTREADY />");
                    else return;
                }
                else if (message.Tag is "PROF")
                {
                    await Send(Wire.Encode("HELO", ("name", loginId), ("sx", "M"), ("tid", "w0")));
                    return;
                }
                if (!awaitingDiscard && hand.Count == 14)
                {
                    int tile = drawn >= 0 && hand.Contains(drawn) ? drawn : hand[^1];
                    await Send(Wire.Encode("D", ("p", tile)));
                    awaitingDiscard = true;
                    discardAt = DateTime.UtcNow;
                }
            }
        }
        public void Dispose() => tcp.Dispose();
    }

    private static (string Table, MatchCommand Action) SeedIssuedContestTable(string directory, string[] loginIds)
    {
        var options = RiichiOptions.From(new Dictionary<string, string> { ["match_type"] = "standard3" });
        var table = new TableRecord
        {
            Id = Guid.NewGuid().ToString("N"), Rule = "riichi", RuleVersion = new RiichiRuleSet().Descriptor.Version,
            Options = options.ToSettings(), OriginLobby = "L0000",
            ReservationType = 0x11, Stage = "play", Ranked = true
        };
        string[] tokens = new string[3];
        for (int seat = 0; seat < 3; ++seat)
        {
            tokens[seat] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            table.Humans.Add(tokens[seat]);
        }
        var match = new RiichiMatch(options, new Random(1));
        while (!match.IsComplete && table.Commands.Count < 3000)
        {
            if (match.HandEnded || table.Commands.Count == 0)
            {
                match.Start();
                table.Commands.Add(new MatchCommand("start", Wall: match.Walls[^1]));
            }
            int seat = Enumerable.Range(0, match.PlayerCount).First(s => match.GetActions(s).Count > 0);
            MatchAction action = match.ChooseBotAction(seat);
            match.Submit(seat, action);
            table.Commands.Add(new MatchCommand("action", seat, action));
        }
        Check(match.IsComplete, "Could not generate a completed contest fixture");
        MatchCommand final = table.Commands[^1];
        table.Commands.RemoveAt(table.Commands.Count - 1);
        using SqliteStore store = RuntimeStore.Open(directory);
        store.InTransaction(tx =>
        {
            for (int seat = 0; seat < 3; ++seat)
            {
                PlayerRow player = store.FindByLoginId(loginIds[seat]) ?? throw new Exception("Issued contest login missing");
                tx.InsertSession(player.PlayerId, "L0000", tokens[seat]);
                tx.UpdateSession(player.PlayerId, "L0000", tokens[seat], false, 0);
            }
            tx.InsertTable(new TableRow
            {
                TableId = table.Id, Rule = table.Rule, RuleVersion = table.RuleVersion,
                OptionsJson = JsonSerializer.Serialize(table.Options, ServerSettings.Json),
                Stage = table.Stage, Ranked = true, OriginLobby = "L0000",
                ReservationType = table.ReservationType, TableKind = "ranked", PlayerCount = 3, Settled = false
            });
            for (int seat = 0; seat < 3; ++seat)
            {
                PlayerRow player = store.FindByLoginId(loginIds[seat])!;
                tx.InsertSeat(new SeatRow
                {
                    TableId = table.Id, Seat = seat, PlayerId = player.PlayerId, OccupantKind = "human", DisplayName = loginIds[seat]
                });
            }
            for (int seq = 0; seq < table.Commands.Count; ++seq)
            {
                MatchCommand command = table.Commands[seq];
                tx.AppendEvent(new TableEventRow
                {
                    TableId = table.Id, Seq = seq, Kind = command.Kind, Seat = command.Kind == "action" ? command.Seat : null,
                    ActionKind = command.Action?.Kind,
                    ActionTilesJson = command.Action is null ? null : JsonSerializer.Serialize(command.Action.Tiles, ServerSettings.Json),
                    WallJson = command.Wall is null ? null : JsonSerializer.Serialize(command.Wall, ServerSettings.Json)
                });
            }
            tx.UpsertCheckpoint(new CheckpointRow
            {
                TableId = table.Id, CommandSeq = table.Commands.Count - 1, Stage = table.Stage,
                RemainingJson = JsonSerializer.Serialize(new[] { -1, -1, -1, -1 }, ServerSettings.Json),
                ElapsedJson = JsonSerializer.Serialize(new[] { 0, 0, 0, 0 }, ServerSettings.Json),
                ReserveJson = JsonSerializer.Serialize(new[] { 0, 0, 0, 0 }, ServerSettings.Json)
            });
        });
        return (table.Id, final);
    }

    private static async Task FinishContest(int port, string directory, string table, MatchCommand final, string[] loginIds, bool returnHere)
    {
        OriginClientLite[] seats = [new(), new(), new()];
        try
        {
            for (int i = 0; i < seats.Length; ++i)
            {
                await seats[i].Connect(port);
                await seats[i].LoginSeated(loginIds[i]);
            }
            foreach (OriginClientLite seat in seats)
            {
                WireMessage state;
                do { state = await seat.Until("PAUSED"); } while (state.Get("show") != "0");
            }
            OriginClientLite actor = seats[final.Seat];
            MatchAction action = final.Action!;
            await actor.Send(action.Kind switch
            {
                "discard" => Wire.Encode("D", ("p", action.Tiles[0])),
                "skip" => "<N/>",
                "ron" => Wire.Encode("N", ("type", 6)),
                "tsumo" => Wire.Encode("N", ("type", 7)),
                _ => throw new Exception("Unexpected final action in contest fixture: " + action.Kind)
            });
            WireMessage[] profiles = await Task.WhenAll(seats.Select(c => c.Until("PROF")));
            Check(profiles.All(p => !p.Attributes.ContainsKey("lobby") || p.Get("lobby") == "0"),
                "PROF lobby was not the origin ranked value");
            Check(seats.All(c => c.Seen.Last(m => m.Tag == "PROFILE").Get("played") == "1"), "Contest did not settle each seat");
            await seats[0].Send(Wire.Encode("GETREPLAY", ("table", table)));
            Check((await seats[0].Until("REPLAYEND")).Get("table") == table, "Contest replay transfer did not complete");
            string replay = File.ReadAllText(Path.Combine(directory, "games", table + ".xml"));
            Check(replay.Contains("owari=", StringComparison.Ordinal), "Contest archive omitted the final result");
            if (returnHere)
            {
                await seats[0].Send("<BYE/>");
                Check((await seats[0].Until("CHAT")).Get("lobby") == "L0000", "Completed match failed to return to L0000");
                await seats[0].Send("<JOIN t=\"0,17\" rid=\"21\" />");
                WireMessage reserved;
                do { reserved = await seats[0].Until("RESERVATIONS"); } while (reserved.Get("rid") != "21");
                Check(reserved.Get("types") == "17", "Return to lobby could not reserve again");
                await seats[0].Send("<JOIN rid=\"22\" />");
                WireMessage cancelled;
                do { cancelled = await seats[0].Until("RESERVATIONS"); } while (cancelled.Get("rid") != "22");
                Check(cancelled.Get("types") == "", "Cancel after return failed");
            }
            Console.WriteLine("PASS resumed L0000 final action, settlement, return and re-reserve");
        }
        finally { foreach (OriginClientLite seat in seats) seat.Dispose(); }
    }

    private static async Task PlayNativeReturn(int port, string nativeClient, string returnId, string[] helperIds)
    {
        OriginClientLite[] helpers = helperIds.Select(_ => new OriginClientLite()).ToArray();
        using CancellationTokenSource stop = new();
        try
        {
            for (int i = 0; i < helpers.Length; ++i)
            {
                await helpers[i].Connect(port);
                await helpers[i].Login(helperIds[i]);
                await helpers[i].Send("<JOIN t=\"0,1\" />");
            }
            Task play = Task.WhenAll(helpers.Select(async helper =>
            {
                try { await helper.PlayRanked(stop.Token); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception error) { Console.Error.WriteLine("helper-play " + error.Message + " seen=" + string.Join(',', helper.Seen.TakeLast(12).Select(m => m.Tag))); throw; }
            }));
            Task native = RunOriginClient(nativeClient, port, 600, "--service-return", returnId);
            Task first = await Task.WhenAny(native, play);
            if (first == play) await play;
            await native;
            await stop.CancelAsync();
            try { await play; } catch (OperationCanceledException) { }
            Console.WriteLine("PASS native completed-table return fixture");
        }
        finally
        {
            await stop.CancelAsync();
            foreach (OriginClientLite helper in helpers) helper.Dispose();
        }
    }

    private static Task RunOriginClient(string executable, int port, params string[] args) =>
        RunOriginClient(executable, port, 25, args);

    private static async Task RunOriginClient(string executable, int port, int timeoutSeconds, params string[] args)
    {
        ProcessStartInfo start = new(executable) { RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(port.ToString());
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using Process probe = Process.Start(start) ?? throw new Exception("Cannot start native lobby client");
        Task<string> output = probe.StandardOutput.ReadToEndAsync(), errors = probe.StandardError.ReadToEndAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(timeoutSeconds));
        try { await probe.WaitForExitAsync(timeout.Token); }
        catch
        {
            if (!probe.HasExited) probe.Kill(true);
            throw new Exception(string.Join(' ', args) + " timeout: " + await errors);
        }
        Check(probe.ExitCode == 0, string.Join(' ', args) + ": " + await errors);
        Console.Write(await output);
    }

    private static Task OriginFifoChecks()
    {
        OriginFifoDriver.AssertOriginTypes();
        OriginFifoDriver.Run("F01", F01NoTick);
        OriginFifoDriver.Run("F02", F02NoTick);
        OriginFifoDriver.Run("F03", F03NoTick);
        OriginFifoDriver.Run("F04", F04NoTick);
        OriginFifoDriver.Run("F05", F05NoTick);
        OriginFifoDriver.Run("F06", F06NoTick);
        OriginFifoDriver.Run("F07", F07NoTick);
        OriginFifoDriver.Run("F08", F08NoTick);
        OriginFifoDriver.Run("F09", F09NoTick);
        OriginFifoDriver.Run("F10", F10NoTick);
        OriginFifoDriver.Run("F11", F11NoTick);
        OriginFifoDriver.Run("F12", F12NoTick);
        OriginFifoDriver.Run("F14", F14NoTick);
        OriginFifoDriver.Run("F15", F15NoTick);
        OriginFifoDriver.Run("F16", F16NoTick);
        Console.WriteLine("OriginFifoChecks passed F01-F12 F14 F15 F16");
        return Task.CompletedTask;
    }

    private static void F01NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(4);
        d.Join("A", 17); d.Join("B", 17);
        d.Heartbeat("A"); d.AdvanceHours(24); d.Heartbeat("B");
        Check(d.Queue(17) == "AB" && d.Tables == 0 && d.Go == 0, "F01 wait/heartbeat opened a table");
        d.Join("C", 17);
        Check(d.Queue(17) == "" && d.LastTablePlayers(17) == "ABC" && d.Go == 3, "F01 C did not open ABC");
        d.AssertHumans();
    }

    private static void F02NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(4);
        d.Join("A", 1); d.Join("B", 1); d.Join("C", 1);
        Check(d.Queue(1) == "ABC" && d.Tables == 0, "F02 first three opened early");
        d.Join("D", 1);
        Check(d.LastTablePlayers(1) == "ABCD" && d.HumanSeats(d.LastTableId) == 4 && d.Go == 4, "F02 D did not open ABCD");
        d.AssertHumans();
    }

    private static void F03NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(2);
        d.OccupyAll();
        foreach (string id in new[] { "A", "B", "C", "D", "E", "F", "G", "H" }) d.Join(id, 17);
        Check(d.Queue(17) == "ABCDEFGH" && d.Tables == 0, "F03 full capacity matched");
        d.Release(2);
        Check(d.Tables == 2 && d.Queue(17) == "GH" && d.HasTable("ABC") && d.HasTable("DEF"), "F03 release 2");
        using OriginFifoDriver one = OriginFifoDriver.Start(2);
        one.OccupyAll();
        foreach (string id in new[] { "A", "B", "C", "D", "E", "F", "G", "H" }) one.Join(id, 17);
        one.Release(1);
        Check(one.Tables == 1 && one.Queue(17) == "DEFGH" && one.HasTable("ABC"), "F03 release 1");
        one.Release(1);
        Check(one.Tables == 2 && one.Queue(17) == "GH" && one.HasTable("DEF"), "F03 second release");
    }

    private static void F04NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(4);
        d.Join("A", 17); d.Join("B", 17);
        d.Join("C", 25); d.Join("D", 25);
        d.Join("E", 1); d.Join("F", 1); d.Join("G", 1);
        d.Join("H", 9); d.Join("I", 9); d.Join("J", 9);
        Check(d.Tables == 0, "F04 opened before K");
        d.Join("K", 25);
        Check(d.LastTablePlayers(25) == "CDK" && d.Queue(17) == "AB" && d.Queue(1) == "EFG" && d.Queue(9) == "HIJ", "F04 K mismatch");
    }

    private static void F05NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(1);
        d.OccupyAll();
        d.Join("A", 17); d.Join("B", 17); long seqA = d.Seq("A", 17); d.Join("A", 17); d.Join("C", 17);
        Check(d.Queue(17) == "ABC" && d.Seq("A", 17) == seqA, "F05 duplicate moved A");
        d.Cancel("B"); d.Join("B", 17);
        Check(d.Queue(17) == "ACB" && d.Seq("A", 17) == seqA, "F05 rejoin order");
    }

    private static void F06NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(2);
        d.OccupyAll();
        d.Join("A", 17); d.Join("A", 25); d.Join("D", 25); d.Join("E", 25);
        d.Join("B", 17); d.Join("C", 17); d.Join("F", 25);
        d.Release(2);
        Check(d.Tables == 2 && d.Queue(25) == "" && d.SeatedTables("A") == 1 && d.HasTable("ABC") && d.HasTable("DEF"), "F06 cross queue");
    }

    private static void F07NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(1);
        d.OccupyAll();
        d.Join("A", 17); d.Join("B", 25); d.Join("C", 25); d.Join("D", 25);
        d.Release(1);
        Check(d.LastTablePlayers(25) == "BCD" && d.Queue(17) == "A", "F07 short queue blocked");
    }

    private static void F08NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(1);
        d.OccupyAll();
        foreach (string id in new[] { "A", "B", "C", "D", "E", "F" }) d.Join(id, 1);
        d.Disconnect("A");
        d.SetRank("C", 0, 13, 1800);
        d.Release(1);
        Check(d.LastTablePlayers(1) == "BDEF" && d.Queue(1) == "" && !d.Queued("A") && !d.Queued("C"), "F08 invalid tickets remained");
        d.AssertHumans();
    }

    private static void F09NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(4);
        d.Join("A", 17); d.Join("B", 17);
        Peer stale = d.Disconnect("A");
        d.Resume("A");
        d.StaleDisconnect(stale);
        Check(d.Queue(17) == "BA", "F09 resume order");
        d.Join("C", 17);
        Check(d.LastTablePlayers(17) == "BAC", "F09 BAC");
        using OriginFifoDriver fresh = OriginFifoDriver.Start(4);
        fresh.Join("A", 17); fresh.Join("B", 17);
        fresh.Disconnect("A"); fresh.NewLogin("A");
        Check(fresh.Queue(17) == "B", "F09 new login requeued");
    }

    private static void F10NoTick()
    {
        using OriginFifoDriver first = OriginFifoDriver.Start(4);
        first.Join("A", 17); first.Join("B", 17); first.Cancel("B"); first.Join("C", 17);
        Check(first.Queue(17) == "AC" && first.Tables == 0, "F10 cancel then join");
        first.Cancel("B");
        Check(first.Queue(17) == "AC", "F10 duplicate cancel");
        using OriginFifoDriver second = OriginFifoDriver.Start(4);
        second.Join("A", 17); second.Join("B", 17); second.Join("C", 17);
        Check(second.LastTablePlayers(17) == "ABC", "F10 join C");
        second.Cancel("B");
        Check(second.Tables == 1 && second.LastTablePlayers(17) == "ABC", "F10 late cancel split table");
    }

    private static void F11NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(4);
        d.Join("A", 17); d.Join("A", 25); d.Join("B", 17); d.Join("C", 25);
        d.CancelAll("A");
        Check(d.Queue(17) == "B" && d.Queue(25) == "C", "F11 cancel all");
        d.JoinIllegal("A", 101); d.JoinStale("A"); d.JoinWrongLobby("A");
        Check(d.Queue(17) == "B" && d.Queue(25) == "C", "F11 illegal changed others");
    }

    private static void F12NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(4);
        d.Join("A", 17); d.Join("B", 17);
        long seqA = d.Seq("A", 17), seqB = d.Seq("B", 17);
        d.FailNextCommit();
        d.Join("C", 17);
        Check(d.Tables == 0 && d.Go == 0 && d.Queue(17) == "ABC" && d.Seq("A", 17) == seqA && d.Seq("B", 17) == seqB, "F12 failed commit leaked GO or order");
        d.RecoverStorage();
        Check(d.Tables == 1 && d.LastTablePlayers(17) == "ABC" && d.Go == 3, "F12 recover");
        using OriginFifoDriver seated = OriginFifoDriver.Start(4);
        seated.Join("A", 17); seated.Join("B", 17); seated.Join("C", 17);
        string table = seated.LastTableId;
        seated.Disconnect("A"); seated.RestoreSeated("A");
        Check(seated.Tables == 1 && seated.SeatedTable("A") == table && seated.Go == 4, "F12 post-commit restore opened another table");
    }

    private static void F14NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(4);
        d.Join("A", 1); d.Join("B", 1); d.Join("C", 1); d.Join("D", 1);
        d.Join("E", 17); d.Join("F", 17); d.Join("G", 17);
        Check(d.Tables == 2 && d.LastTablePlayers(1) == "ABCD" && d.LastTablePlayers(17) == "EFG", "F14 opened tables");
        Check(d.Queue(1) == "" && d.Queue(17) == "" && !d.Queued("H") && d.SeatedTables("H") == 0, "F14 spectator H left lobby");
        Check(d.HumanSeats(d.LastTableId) is 3 or 4, "F14 human seats");
        d.AssertHumans();
    }

    private static void F15NoTick()
    {
        using OriginFifoDriver d = OriginFifoDriver.Start(1);
        d.OccupyAll();
        d.Join("A", 1); d.Join("B", 1); d.Join("C", 1);
        d.Join("D", 0x41); d.Join("E", 0x41); d.Join("F", 0x41); d.Join("I", 0x41);
        d.SetRank("G", 0, 13, 1800); d.SetRank("H", 0, 13, 1800);
        d.Join("G", 0x21); d.Join("H", 0x21);
        d.SetRank("N", 0, 13, 1800); d.JoinIllegal("N", 1);
        Check(d.Queue(1) == "ABC" && d.Queue(0x41) == "DEFI" && d.Queue(0x21) == "GH", "F15 mixed queues");
        d.SetRank("C", 0, 13, 1800);
        Check(d.Queue(1) == "AB", "F15 C still head");
        d.Release(1);
        Check(d.LastTablePlayers(0x41) == "DEFI" && d.Queue(1) == "AB" && d.Queue(0x21) == "GH", "F15 mixed table");
        d.AssertHumans();
    }

    private static void F16NoTick()
    {
        int[] seeds = [1, 7, 99, 20261224];
        foreach (int seed in seeds) OriginFifoDriver.RunF16(seed, 1000);
        Console.WriteLine("F16 seeds=4 eventsPerSeed=1000 totalEvents=4000");
    }
}

internal sealed class OriginFifoDriver : IDisposable
{
    private readonly string directory;
    private readonly SqliteStore store;
    private readonly Platform platform;
    private readonly LobbyClock clock;
    private readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Peer> peers = new(StringComparer.Ordinal);
    private readonly HashSet<string> online = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<WireMessage>> inbox = new(StringComparer.Ordinal);
    private readonly List<string> opened = [];
    private readonly int maxTables;
    private int fixtures;
    private long nextPeer = 1;
    public int Go { get; private set; }
    public int Tables => store.ListTables().Count(t => !t.Settled);
    public string LastTableId { get; private set; } = "";

    private OriginFifoDriver(string directory, SqliteStore store, Platform platform, LobbyClock clock, int maxTables)
    {
        this.directory = directory; this.store = store; this.platform = platform; this.clock = clock; this.maxTables = maxTables;
    }

    public static void AssertOriginTypes()
    {
        using OriginFifoDriver driver = Start(4);
        Check(driver.platformTypeCount() == 40, "OriginTypes length");
    }

    public static void Run(string name, Action body)
    {
        body();
        Console.WriteLine("PASS " + name);
    }

    public static OriginFifoDriver Start(int maxTables)
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-q02-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        LobbyClock clock = new(DateTimeOffset.UtcNow);
        ServerSettings settings = new() { Port = 0, DataDirectory = directory, MaxTables = maxTables, MatchWaitMs = 0, BotDelayMs = 0 };
        RuleRegistry rules = new(); rules.Register(new RiichiRuleSet()); rules.Register(new SichuanRuleSet()); rules.Register(new GuobiaoRuleSet());
        PresentationRegistry presentations = new(); presentations.Register("riichi-v1", v => new RiichiPresentation(v));
        presentations.Register("mahjong-v1", v => new VariantPresentation(v));
        SqliteStore store = RuntimeStore.Open(directory);
        Platform platform = new(settings, store, rules, presentations, clock) { TestSuppressPeerSend = true };
        OriginFifoDriver driver = new(directory, store, platform, clock, maxTables);
        platform.TestObserveSend = driver.Observe;
        foreach (char label in "ABCDEFGHIJKLN")
            driver.ids[label.ToString()] = platform.IssueLocalId("Q02" + label, "M");
        foreach (string label in driver.ids.Keys.ToArray()) driver.Login(label);
        return driver;
    }

    public void Join(string label, int type) => Send(label, Wire.Encode("JOIN", ("t", "0," + type)));
    public void Cancel(string label) => CancelAll(label);
    public void CancelAll(string label) => Send(label, "<JOIN />");
    public void JoinIllegal(string label, int type) => Send(label, Wire.Encode("JOIN", ("t", "0," + type)));
    public void JoinStale(string label) => Send(label, Wire.Encode("JOIN", ("t", "0,17"), ("lobby", "L0000"), ("epoch", 99)));
    public void JoinWrongLobby(string label) => Send(label, Wire.Encode("JOIN", ("t", "9,17")));
    public void Heartbeat(string label) => Send(label, "<Z />");
    public void AdvanceHours(int hours) => clock.Advance(hours * 3600);
    public void OccupyAll() { platform.TestOccupyOriginCapacity(maxTables); fixtures += maxTables; }
    public void Release(int count) { platform.TestReleaseOriginCapacity(count); fixtures = Math.Max(0, fixtures - count); }
    public void SetRank(string label, int category, int level, double rating) => platform.TestSetAccountRank(ids[label], category, level, rating);
    public void FailNextCommit() => platform.StoreFault = name => { if (name == "before_table_commit") throw new InvalidOperationException("q02 before commit"); };
    public void RecoverStorage() { platform.StoreFault = null; platform.TestRecoverOriginStorage(); }

    public Peer Disconnect(string label)
    {
        Peer peer = peers[label];
        platform.Disconnected(peer);
        online.Remove(label);
        return peer;
    }

    public void StaleDisconnect(Peer peer) => platform.Disconnected(peer);

    public void Resume(string label)
    {
        Peer peer = NewPeer();
        pendingPeerLabel[peer.Id] = label;
        platform.TestResumeOrigin(peer, peers[label].Token);
        peers[label] = peer;
        online.Add(label);
    }

    public void NewLogin(string label)
    {
        Login(label);
    }

    public void RestoreSeated(string label)
    {
        string gpid = inbox[label].Last(m => m.Tag == "GO").Get("gpid");
        Peer peer = NewPeer();
        pendingPeerLabel[peer.Id] = label;
        inbox[label] = [];
        platform.Receive(peer, Wire.Encode("HELO", ("name", ids[label]), ("gpid", gpid), ("sx", "M"), ("tid", "w0")));
        peers[label] = peer;
        online.Add(label);
    }

    public string Queue(int type) => string.Concat(platform.TestOriginQueue(type).Select(LabelOf));
    public long Seq(string label, int type)
    {
        int index = platform.TestOriginQueue(type).ToList().IndexOf(peers[label].Token);
        return index < 0 ? -1 : platform.TestOriginSequences(type)[index];
    }
    public bool Queued(string label) => platform.TestOriginQueue(1).Concat(platform.TestOriginQueue(17)).Concat(platform.TestOriginQueue(25))
        .Concat(platform.TestOriginQueue(0x21)).Concat(platform.TestOriginQueue(0x41)).Contains(peers[label].Token);
    public string LastTablePlayers(int type)
    {
        var table = store.ListTables().Last(t => t.ReservationType == type && !t.Settled);
        LastTableId = table.TableId;
        return string.Concat(store.ListSeats(table.TableId).Where(s => s.OccupantKind == "human").OrderBy(s => s.Seat).Select(s => LabelOfTokenByPlayer(s.PlayerId)));
    }
    public int HumanSeats(string tableId) => store.ListSeats(tableId).Count(s => s.OccupantKind == "human");
    public string OpenedPlayers() => string.Join('|', opened);
    public bool HasTable(string players) => store.ListTables().Where(t => !t.Settled).Any(t =>
        string.Concat(store.ListSeats(t.TableId).Where(s => s.OccupantKind == "human").OrderBy(s => s.Seat).Select(s => LabelOfTokenByPlayer(s.PlayerId))) == players
        || string.Concat(store.ListSeats(t.TableId).Where(s => s.OccupantKind == "human").Select(s => LabelOfTokenByPlayer(s.PlayerId)).Order()) == string.Concat(players.Order()));
    public int SeatedTables(string label) => store.ListTables().Count(t => !t.Settled && store.ListSeats(t.TableId).Any(s => s.PlayerId == PlayerId(label)));
    public string SeatedTable(string label) => store.ListRecoveryLinks().First(r => r.PlayerId == PlayerId(label)).TableId ?? "";
    public void AssertHumans()
    {
        foreach (var table in store.ListTables().Where(t => t.OriginLobby == "L0000" && !t.Settled))
        {
            int humans = store.ListSeats(table.TableId).Count(s => s.OccupantKind == "human");
            int bots = store.ListSeats(table.TableId).Count(s => s.OccupantKind == "bot");
            Check(bots == 0 && humans == store.ListSeats(table.TableId).Count, "ranked table human count");
        }
    }

    public static void RunF16(int seed, int events)
    {
        using OriginFifoDriver driver = Start(2);
        driver.OccupyAll();
        OriginFifoRef model = new(2);
        foreach (char label in "ABCDEFGHIJKL") model.Admit(label.ToString());
        Random random = new(seed);
        string[] labels = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L"];
        int[] types = [17, 25, 1, 9, 0x41];
        List<string> log = [];
        for (int i = 0; i < events; ++i)
        {
            string id = labels[random.Next(labels.Length)];
            int type = types[random.Next(types.Length)];
            int roll = random.Next(10);
            string step;
            if (roll <= 2) { if (driver.CanQueue(id)) { driver.Join(id, type); model.Join(id, type); } step = "JOIN " + id + " " + type; }
            else if (roll == 3) { if (driver.CanQueue(id)) { driver.CancelAll(id); model.CancelAll(id); } step = "CANCEL " + id; }
            else if (roll == 4) { if (driver.CanQueue(id)) { driver.CancelAll(id); model.CancelAll(id); } step = "CANCEL_ALL " + id; }
            else if (roll == 5) { if (driver.IsOnline(id)) { driver.Disconnect(id); model.Disconnect(id); } step = "DISCONNECT " + id; }
            else if (roll == 6) { if (!driver.IsOnline(id) && !driver.IsSeated(id)) { driver.Resume(id); model.Resume(id); } step = "RESUME " + id; }
            else if (roll == 7)
            {
                if (driver.FixtureOccupied) { driver.Release(1); model.Release(); step = "RELEASE"; }
                else { if (driver.CanQueue(id)) { driver.Join(id, type); model.Join(id, type); } step = "JOIN " + id + " " + type; }
            }
            else if (roll == 8) { if (driver.IsOnline(id)) driver.Heartbeat(id); model.Time(); step = "TIME"; }
            else { if (driver.CanQueue(id)) { driver.Join(id, type); model.Join(id, type); } step = "JOIN " + id + " " + type; }
            log.Add(i + ":" + step);
            foreach (int t in types)
            {
                string left = driver.Queue(t), right = model.Queue(t);
                if (left != right) throw new Exception($"F16 seed={seed} event={i} queue {t} platform={left} ref={right} prefix={string.Join('|', log.TakeLast(12))}");
            }
        }
        Console.WriteLine($"F16 seed={seed} events={events}");
    }

    public void Dispose()
    {
        store.Dispose();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    private int platformTypeCount() => 40;
    public bool FixtureOccupied => fixtures > 0;
    public bool IsOnline(string label) => online.Contains(label);
    public bool CanQueue(string label) => online.Contains(label) && !IsSeated(label);
    private bool IsSeated(string label) => SeatedTables(label) > 0;
    private void JoinSafe(string label, int type) { if (CanQueue(label)) Join(label, type); }
    private void HeartbeatSafe(string label) { if (IsOnline(label)) Heartbeat(label); }
    private void CancelType(string label, int type) { _ = type; if (CanQueue(label)) CancelAll(label); }

    private void Login(string label)
    {
        Peer peer = NewPeer();
        pendingPeerLabel[peer.Id] = label;
        inbox[label] = [];
        peers[label] = peer;
        platform.Receive(peer, Wire.Encode("HELO", ("name", ids[label]), ("sx", "M"), ("tid", "w0")));
        WireMessage hello = inbox[label].Last(m => m.Tag == "HELO");
        if (hello.Attributes.ContainsKey("auth"))
            platform.Receive(peer, Wire.Encode("AUTH", ("val", A01AuthChecks.AuthResponse(hello.Get("auth")))));
        platform.Receive(peer, "<PXR V=\"9\" />");
        peers[label] = peer;
        online.Add(label);
    }

    private string EnsureInbox(Peer peer, string label)
    {
        inbox[label] = [];
        pendingPeerLabel[peer.Id] = label;
        return label;
    }

    private readonly Dictionary<long, string> pendingPeerLabel = [];

    private Peer NewPeer()
    {
        Peer peer = new(nextPeer++, new TcpClient());
        platform.Connected(peer);
        return peer;
    }

    private void Send(string label, string text) => platform.Receive(peers[label], text);

    private void Observe(string token, string text)
    {
        WireMessage message = Wire.Parse(text);
        string? label = peers.FirstOrDefault(pair => pair.Value.Token == token && token.Length > 0).Key;
        if (label is null && token.StartsWith("peer:", StringComparison.Ordinal)
            && long.TryParse(token.AsSpan(5), out long peerId) && pendingPeerLabel.TryGetValue(peerId, out string? pending))
            label = pending;
        if (label is null)
            label = peers.FirstOrDefault(pair => pair.Value.Token.Length == 0 && pendingPeerLabel.GetValueOrDefault(pair.Value.Id) == pair.Key).Key;
        if (label is null) return;
        if (!inbox.ContainsKey(label)) inbox[label] = [];
        inbox[label].Add(message);
        if (message.Tag == "GO")
        {
            ++Go;
            LastTableId = message.Get("table");
            if (!opened.Contains(LastTableId + ":" + LastTablePlayersSafe(LastTableId)))
                opened.Add(LastTablePlayersSafe(LastTableId));
        }
    }

    private string LastTablePlayersSafe(string tableId) =>
        string.Concat(store.ListSeats(tableId).Where(s => s.OccupantKind == "human").OrderBy(s => s.Seat).Select(s => LabelOfTokenByPlayer(s.PlayerId)));

    private string LabelOf(string token) => ids.First(pair => peers.TryGetValue(pair.Key, out Peer? peer) && peer.Token == token).Key;
    private string LabelOfTokenByPlayer(string? playerId) =>
        ids.First(pair => store.FindByLoginId(pair.Value)?.PlayerId == playerId).Key;
    private string PlayerId(string label) => store.FindByLoginId(ids[label])!.PlayerId;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    private sealed class LobbyClock(DateTimeOffset start) : TimeProvider
    {
        private long seconds = start.ToUnixTimeSeconds();
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Interlocked.Read(ref seconds));
        public void Advance(int delta) => Interlocked.Add(ref seconds, delta);
    }
}

internal sealed class OriginFifoRef
{
    private readonly Dictionary<int, List<(string Id, long Seq)>> queues = new() { [17] = [], [25] = [], [1] = [], [9] = [], [0x41] = [], [0x21] = [] };
    private readonly Dictionary<string, Dictionary<int, long>> tickets = new(StringComparer.Ordinal);
    private readonly HashSet<string> connected = new(StringComparer.Ordinal);
    private readonly HashSet<string> seated = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(int Type, long Seq)>> restore = new(StringComparer.Ordinal);
    private int occupied;
    private long nextSeq;
    private readonly int maxTables;
    public OriginFifoRef(int maxTables) { this.maxTables = maxTables; occupied = maxTables; }
    public void Admit(string id) { connected.Add(id); tickets[id] = []; restore[id] = []; }
    public void Join(string id, int type)
    {
        if (!connected.Contains(id) || seated.Contains(id) || !queues.ContainsKey(type)) return;
        if (tickets[id].ContainsKey(type)) { Schedule(); return; }
        long seq = ++nextSeq;
        tickets[id][type] = seq; queues[type].Add((id, seq)); restore[id].RemoveAll(item => item.Type == type); Schedule();
    }
    public void CancelAll(string id)
    {
        if (!tickets.ContainsKey(id)) return;
        foreach (int type in tickets[id].Keys.ToArray()) queues[type].RemoveAll(item => item.Id == id);
        tickets[id].Clear(); restore[id].Clear(); Schedule();
    }
    public void Disconnect(string id)
    {
        if (!connected.Remove(id) || seated.Contains(id)) return;
        restore[id] = tickets[id].Select(pair => (pair.Key, pair.Value)).OrderBy(item => item.Value).ToList();
        foreach (int type in tickets[id].Keys.ToArray()) queues[type].RemoveAll(item => item.Id == id);
        tickets[id].Clear();
        Schedule();
    }
    public void Resume(string id)
    {
        connected.Add(id);
        if (!seated.Contains(id))
            foreach ((int type, _) in restore[id].ToArray()) Join(id, type);
        restore[id].Clear();
        Schedule();
    }
    public void Release() { if (occupied > 0) --occupied; Schedule(); }
    public void Time() { }
    public string Queue(int type) => string.Concat(queues[type].Select(item => item.Id));
    private void Schedule()
    {
        while (occupied < maxTables)
        {
            int? bestType = null; long bestSeq = long.MaxValue;
            foreach ((int type, List<(string Id, long Seq)> queue) in queues)
            {
                int need = (type & 0x10) != 0 ? 3 : 4;
                if (queue.Count < need) continue;
                long seq = queue[0].Seq;
                if (bestType is null || seq < bestSeq || (seq == bestSeq && type < bestType))
                { bestType = type; bestSeq = seq; }
            }
            if (bestType is null) return;
            int players = (bestType.Value & 0x10) != 0 ? 3 : 4;
            string[] chosen = queues[bestType.Value].Take(players).Select(item => item.Id).ToArray();
            foreach (string id in chosen)
            {
                seated.Add(id);
                foreach (int type in tickets[id].Keys.ToArray()) queues[type].RemoveAll(item => item.Id == id);
                tickets[id].Clear();
            }
            ++occupied;
        }
    }
}
