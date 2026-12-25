using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using Tenhou.Server.Rules.Riichi;
using Tenhou.Server.Rules.Sichuan;
using Tenhou.Server.Rules.Guobiao;

namespace Tenhou.Server.Tests;

internal static partial class Program
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Reject(System.Action action, string message)
    {
        try { action(); } catch (ArgumentException) { return; } throw new Exception(message);
    }
    private static void Rules(string? oracle)
    {
        RiichiRuleSet rule = new();
        Check(rule.Descriptor.Settings.Any(s => s.Key == "ancient"), "Ancient rules must belong to riichi");
        Reject(() => rule.Normalize(new Dictionary<string, string> { ["rule"] = "unknown" }), "Unknown rules accepted");
        Reject(() => rule.Normalize(new Dictionary<string, string> { ["red_count"] = "2" }), "Invalid red count accepted");
        HandValue dealer = HandEvaluator.Payments(5, 30, true, false);
        Check(dealer.Main == 12000 && dealer.Level == 1, "Mangan payment");
        HandValue child = HandEvaluator.Payments(3, 40, false, true);
        Check(child.Main == 2600 && child.Additional == 1300, "Tsumo rounding");
        int[] pairs = [0, 1, 8, 9, 36, 37, 44, 45, 72, 73, 80, 81, 124, 125];
        Check(HandEvaluator.Complete(HandEvaluator.Counts(pairs)), "Seven pairs rejected");
        Check(new HandEvaluator().Shanten(HandEvaluator.Counts(pairs)) == -1, "Complete hand shanten");
        HandValue seven = HandEvaluator.Evaluate(pairs, [], 125, new RiichiOptions(), new WinContext { Tsumo = true });
        Check(seven.Fu == 25 && seven.Yaku.Contains(22), "Seven pairs scoring");
        Check(!Wire.Project(new MatchEvent("U123"), 0, false, 2).Contains("123", StringComparison.Ordinal), "Opponent draw leaked");
        Check(Wire.Project(new MatchEvent("U123"), 1, false, 2).Contains("T123", StringComparison.Ordinal), "Own draw hidden");
        for (int players = 3; players <= 4; ++players)
            for (int seed = 0; seed < 6; ++seed)
            {
                Dictionary<string, string> values = new() { ["match_type"] = players == 3 ? "standard3" : "standard4", ["length"] = "single", ["ancient"] = seed % 2 == 0 ? "1" : "0" };
                IMatch match = rule.Create(values, new Random(seed)); IMatch replay = rule.Create(values, new Random(999));
                List<string> script = [Wire.Encode("CONFIG", RiichiOptions.From(values).ToSettings().Where(e => e.Key != "rule").ToDictionary())];
                match.Start(); replay.Start(match.Walls[0]); script.Add(Wire.Encode("START", ("wall", string.Join(',', match.Walls[0]))));
                int commands = 0;
                while (!match.IsComplete)
                {
                    bool acted = false;
                    for (int s = 0; s < players; ++s)
                    {
                        if (match.GetActions(s).Count == 0) continue;
                        MatchAction a = match.ChooseBotAction(s); match.Submit(s, a); replay.Submit(s, a);
                        script.Add(Wire.Encode("ACT", ("seat", s), ("kind", a.Kind), ("tiles", string.Join(',', a.Tiles))));
                        match.Validate(); replay.Validate(); ++commands; acted = true;
                        Check(match.Scores.SequenceEqual(replay.Scores) && match.Phase == replay.Phase, "Replay state diverged");
                        Check(JsonSerializer.Serialize(match.Events) == JsonSerializer.Serialize(replay.Events), "Replay events diverged");
                        break;
                    }
                    Check(acted && commands < 2000, "Game stuck");
                }
                Console.WriteLine($"PASS riichi {players} players seed {seed}: {commands} actions");
                if (oracle is not null) CompareOracle(oracle, script, match);
            }
    }
    private static void CompareOracle(string oracle, List<string> script, IMatch match)
    {
        using Process process = Process.Start(new ProcessStartInfo(oracle) { RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true }) ?? throw new Exception("Cannot start oracle");
        foreach (string line in script) process.StandardInput.WriteLine(line);
        process.StandardInput.Close(); string output = process.StandardOutput.ReadToEnd(); string errors = process.StandardError.ReadToEnd();
        process.WaitForExit(); Check(process.ExitCode == 0, "Native rule oracle failed: " + errors);
        WireMessage[] actual = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => Wire.Parse(s.TrimEnd('\r'))).ToArray();
        Check(actual.Length == match.Events.Count + 1, "Native event count differs");
        static Dictionary<string, string> Normalize(string tag, Dictionary<string, string> input)
        {
            Dictionary<string, string> data = new(input);
            if (tag == "INIT") { string[] seed = data["seed"].Split(','); seed[3] = seed[4] = "0"; data["seed"] = string.Join(',', seed); }
            if (data.TryGetValue("owari", out string? scores)) data["owari"] = string.Join(',', scores.Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture).ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
            return data;
        }
        for (int i = 0; i < match.Events.Count; ++i)
        {
            MatchEvent expected = match.Events[i]; (string tag, Dictionary<string, string> attrs) = Wire.ToLegacyRiichi(expected);
            foreach ((int seat, int hint) in expected.Hints) if (hint != 0) attrs["_h" + seat] = hint.ToString();
            var left = Normalize(tag, attrs).OrderBy(e => e.Key).ToArray();
            var right = Normalize(actual[i].Tag, actual[i].Attributes).OrderBy(e => e.Key).ToArray();
            Check(tag == actual[i].Tag && left.SequenceEqual(right), "Native event differs at " + i + " " + tag
                + "\nC#: " + JsonSerializer.Serialize(left) + "\nC++: " + JsonSerializer.Serialize(right));
        }
        Check(actual[^1].Get("scores") == string.Join(',', match.Scores) && actual[^1].Get("phase") == match.Phase, "Native final state differs");
        Console.WriteLine("PASS native rule differential: " + match.Events.Count + " events");
    }

    internal sealed class Client : IAsyncDisposable
    {
        private readonly TcpClient tcp = new();
        private readonly Queue<WireMessage> pending = [];
        private readonly List<byte> partial = [];
        public List<WireMessage> Seen { get; } = [];
        public async Task Connect(int port) => await tcp.ConnectAsync(IPAddress.Loopback, port);
        public async Task Send(string text)
        { await tcp.GetStream().WriteAsync(Encoding.UTF8.GetBytes(text + '\0')); }
        public async Task<WireMessage> Until(string tag)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
            while (true)
            {
                if (pending.TryDequeue(out WireMessage? item))
                {
                    Seen.Add(item); if (item.Tag == tag) return item; continue;
                }
                byte[] buffer = new byte[8192]; int count = await tcp.GetStream().ReadAsync(buffer, timeout.Token);
                Check(count > 0, "Connection closed while awaiting " + tag);
                for (int i = 0; i < count; ++i)
                    if (buffer[i] == 0) { pending.Enqueue(Wire.Parse(Encoding.UTF8.GetString(partial.ToArray()))); partial.Clear(); }
                    else partial.Add(buffer[i]);
            }
        }
        public async Task Login(string? token = null, string name = "NoName", bool register = false, bool origin = false, bool resume = false)
        {
            // Deliberately split a UTF-8 frame across two writes.
            await Send(Wire.Encode("HELO", ("name", name), ("sx", "M"))); WireMessage hello = await Until("HELO");
            Check(hello.Get("uname") == "TENHOU-PLATFORM" && hello.Get("version") == "1", "Platform handshake");
            await Send(Wire.Encode("CAPS", ("version", "1"), ("token", token ?? ""), ("sx", "M"),
                ("password", "test-password"), ("nickname", "测试玩家"), ("register", register ? "1" : "0"),
                ("lobby", origin ? "origin" : ""), ("resume", resume ? "1" : "0")));
            await Until("SESSION");
            await Until("CHAT");
        }
        public ValueTask DisposeAsync() { tcp.Dispose(); return ValueTask.CompletedTask; }
    }
    private static (RuleRegistry Rules, PresentationRegistry Presentations) Registries()
    {
        RuleRegistry rules = new(); rules.Register(new RiichiRuleSet()); rules.Register(new SichuanRuleSet()); rules.Register(new GuobiaoRuleSet());
        PresentationRegistry presentations = new(); presentations.Register("riichi-v1", v => new RiichiPresentation(v));
        presentations.Register("mahjong-v1", v => new VariantPresentation(v)); return (rules, presentations);
    }
    private static async Task Integration(string? nativeClient)
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-dotnet-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0 };
        settings.Queues[0].Options["length"] = "single";
        settings.Queues[5].Options["hands"] = "4";
        var registry = Registries(); string token;
        using (SqliteStore store = RuntimeStore.Open(directory))
        using (CancellationTokenSource stop = new())
        {
            Platform platform = new(settings, store, registry.Rules, registry.Presentations);
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            // NoName can recover a valid guest, but stale/account tokens are only hints.
            string accountToken;
            await using (Client account = new())
            {
                await account.Connect(port); await account.Login(name: "guest_fallback_owner", register: true);
                accountToken = account.Seen.First(m => m.Tag == "SESSION").Get("token");
            }
            foreach (string cached in new[] { new string('f', 64), accountToken })
            {
                await using Client guest = new(); await guest.Connect(port); await guest.Login(cached);
                string fresh = guest.Seen.First(m => m.Tag == "SESSION").Get("token");
                Check(fresh.Length == 64 && fresh != cached, "NoName did not replace an unusable cached token");
                await guest.Until("PROFILE");
                Check(guest.Seen.Last(m => m.Tag == "PROFILE").Get("account") == "", "NoName inherited an account identity");
            }
            _ = nativeClient;
            await using (Client client = new())
            {
                await client.Connect(port); await client.Login(); token = client.Seen.First(m => m.Tag == "SESSION").Get("token");
                Check(client.Seen.All(m => m.Tag != "QUEUEDEF"), "Retired queue catalog was still published");
                await client.Send("<ROOMCREATE rid=\"1\" rule=\"riichi\" length=\"single\"/>");
                Check((await client.Until("ERR")).Get("text") == "UNSUPPORTED_COMMAND", "Friend-room create was accepted");
                await client.Send("<JOIN t=\"0,101\"/>");
                Check((await client.Until("RESERVATIONS")).Get("code") == "UNSUPPORTED_TYPE", "Practice queue was accepted");
            }
            await stop.CancelAsync(); await host;
        }
        Console.WriteLine("PASS retired catalog, friend rooms and practice queues are rejected");
        _ = token;
        // Keep the temporary fixture available if a later assertion fails.
    }
    private static async Task Multiplayer()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-multiplayer-" + Guid.NewGuid().ToString("N"));
        TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, MatchWaitMs = 10000 };
        var registry = Registries();
        using SqliteStore store = RuntimeStore.Open(directory); using CancellationTokenSource stop = new();
        Platform platform = new(settings, store, registry.Rules, registry.Presentations);
        Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
        Client[] clients = Enumerable.Range(0, 4).Select(_ => new Client()).ToArray();
        try
        {
            for (int i = 0; i < clients.Length; ++i)
            { await clients[i].Connect(port); await clients[i].Login(name: i == 0 ? "test_owner" : "NoName", register: i == 0); }
            await clients[0].Send("<ROOMCREATE rid=\"1\" rule=\"sichuan-bloodbattle\"/>");
            Check((await clients[0].Until("ERR")).Get("text") == "UNSUPPORTED_COMMAND", "Variant friend room was accepted");
            await clients[0].Send("<EXIT />");
            Check((await clients[0].Until("ERR")).Get("text").Length > 0, "Exit vote path was accepted");
            Console.WriteLine("PASS retired friend-room and exit-vote commands are rejected");
        }
        finally
        {
            foreach (Client client in clients) await client.DisposeAsync();
            await stop.CancelAsync(); await host;
        }
    }
    private static async Task Lifecycle()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Tenhou 启停 test " + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string config = Path.Combine(directory, "服务器.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new ServerSettings { Port = 0, DataDirectory = "数据" }, ServerSettings.Json));
        string binary = typeof(Tenhou.Server.Program).Assembly.Location;
        ProcessStartInfo start = new("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(binary); start.ArgumentList.Add("--config"); start.ArgumentList.Add(config);
        using Process server = Process.Start(start) ?? throw new Exception("Cannot start service");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
        try
        {
            string? ready = await server.StandardOutput.ReadLineAsync(timeout.Token);
            Check(ready?.StartsWith("Tenhou platform ready", StringComparison.Ordinal) == true, "Server did not become ready: " + ready);
            ServerSettings settings = ServerSettings.Load(config); await ControlEndpoint.StopAsync(settings);
            await server.WaitForExitAsync(timeout.Token);
            Check(server.ExitCode == 0, "Graceful shutdown failed: " + await server.StandardError.ReadToEndAsync());
            string database = Path.Combine(directory, "数据", "tenhou.sqlite");
            Check(File.Exists(database), "Shutdown did not persist state");
            File.WriteAllText(database, "{broken");
            using Process corrupt = Process.Start(start) ?? throw new Exception("Cannot restart service");
            await corrupt.WaitForExitAsync(timeout.Token);
            Check(corrupt.ExitCode != 0 && File.ReadAllText(database) == "{broken", "Corrupt data silently replaced");
            Console.WriteLine("PASS real process lifecycle, local stop pipe, Unicode paths, corrupt-state refusal");
        }
        finally { if (!server.HasExited) { server.Kill(true); await server.WaitForExitAsync(); } }
    }
    internal static void SeedTestState(string directory, ServerState state)
    {
        Directory.CreateDirectory(directory);
        using SqliteStore store = RuntimeStore.Open(directory);
        Dictionary<string, string> playerByLogin = new(StringComparer.Ordinal);
        Dictionary<string, string> playerByToken = new(StringComparer.Ordinal);
        Dictionary<string, string> sessionByPlayer = new(StringComparer.Ordinal);
        store.InTransaction(tx =>
        {
            foreach (Account account in state.Accounts)
            {
                Session? session = state.Sessions.FirstOrDefault(s => s.Account == account.Id);
                string gender = session?.Gender is "F" ? "F" : "M";
                long? membership = account.MembershipUntil?.ToUnixTimeMilliseconds();
                string playerId = tx.InsertRegisteredPlayer(account.Id, account.Nickname, gender, account.Salt, account.PasswordHash, 210000, membership);
                playerByLogin[account.Id] = playerId;
                tx.UpdatePlayer(playerId, account.Nickname, gender, account.Played, membership);
                tx.UpsertStats(new PlayerStatsRow { PlayerId = playerId, Category = "riichi/4", RuleVersion = 1, Level = account.Ranks[0].Level, Points = account.Ranks[0].Points, Games = account.Ranks[0].Games, Rating = account.Ranks[0].Rating, Places = [.. account.Ranks[0].Places] });
                tx.UpsertStats(new PlayerStatsRow { PlayerId = playerId, Category = "riichi/3", RuleVersion = 1, Level = account.Ranks[1].Level, Points = account.Ranks[1].Points, Games = account.Ranks[1].Games, Rating = account.Ranks[1].Rating, Places = [.. account.Ranks[1].Places] });
            }
            foreach (Session session in state.Sessions)
            {
                string playerId = session.Account.Length > 0 ? playerByLogin[session.Account]
                    : tx.InsertGuestPlayer(session.GuestName, session.Gender is "F" ? "F" : "M", session.Token);
                playerByToken[session.Token] = playerId;
                string sessionId = tx.InsertSession(playerId, string.IsNullOrEmpty(session.OriginLobby) ? "L0000" : session.OriginLobby, session.Token);
                sessionByPlayer[playerId] = sessionId;
                tx.UpdateSession(playerId, string.IsNullOrEmpty(session.OriginLobby) ? "L0000" : session.OriginLobby, session.Token, session.PracticePanel, session.Room);
            }
            foreach (TableRecord table in state.Tables)
            {
                int players = table.Humans.Count;
                tx.InsertTable(new TableRow
                {
                    TableId = table.Id, Rule = table.Rule, RuleVersion = table.RuleVersion,
                    OptionsJson = JsonSerializer.Serialize(table.Options, ServerSettings.Json),
                    Stage = table.Stage, Ranked = table.Ranked, OriginLobby = table.OriginLobby,
                    ReservationType = table.ReservationType, TableKind = table.OriginLobby.Length > 0 ? "contest" : "practice",
                    PlayerCount = players, Settled = false
                });
                for (int seat = 0; seat < players; ++seat)
                {
                    string token = table.Humans[seat];
                    Session session = state.Sessions.First(s => s.Token == token);
                    string display = session.Account.Length > 0 ? state.Accounts.First(a => a.Id == session.Account).Nickname : session.GuestName;
                    tx.InsertSeat(new SeatRow { TableId = table.Id, Seat = seat, PlayerId = playerByToken[token], OccupantKind = "human", DisplayName = display });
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
                    RemainingJson = JsonSerializer.Serialize(table.Remaining, ServerSettings.Json),
                    ElapsedJson = JsonSerializer.Serialize(table.Elapsed, ServerSettings.Json),
                    ReserveJson = JsonSerializer.Serialize(table.Reserve, ServerSettings.Json)
                });
                foreach (string token in table.Humans)
                {
                    Session session = state.Sessions.First(s => s.Token == token);
                    session.Table = table.Id;
                }
            }
            foreach (Session session in state.Sessions)
            {
                if (session.ResumeTokenHash.Length == 0) continue;
                string playerId = playerByToken[session.Token];
                int? seat = null; string? tableId = null;
                if (session.Table.Length > 0)
                {
                    TableRecord? live = state.Tables.FirstOrDefault(t => t.Id == session.Table);
                    int index = live?.Humans.IndexOf(session.Token) ?? -1;
                    if (index >= 0) { tableId = session.Table; seat = index; }
                }
                tx.BindRecovery(playerId, sessionByPlayer[playerId], session.ResumeTokenHash, tableId, seat, null);
            }
        });
    }
    public static async Task<int> Main(string[] args)
    {
        // Lifecycle probes re-enter this assembly in a child process.
        if (args is ["--config", _]) return await Tenhou.Server.Program.Main(args);
        string? oracle = null, nativeClient = null;
        for (int i = 0; i < args.Length; i += 2)
        {
            if (args[i] == "--oracle") oracle = args[i + 1];
            else if (args[i] == "--native-client") nativeClient = args[i + 1];
            else throw new ArgumentException("Unknown test option");
        }
        try
        {
            SqliteStoreChecks.Run();
            if (FifoSchedulerChecks.Run([]) != 0) return 1;
            await D03StoreChecks.Run();
            await A01AuthChecks.Run();
            await A03RecoveryChecks.Run();
            VariantChecks.Scoring();
            VariantChecks.Games();
            Rules(oracle);
            await Integration(nativeClient);
            await OriginLobbyChecks(nativeClient);
            await OriginFifoChecks();
            await Multiplayer();
            await Lifecycle();
            Console.WriteLine("All checks passed.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
