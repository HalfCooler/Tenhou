using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tenhou.Server.Application;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;

namespace Tenhou.Server.Tests;

internal static partial class Program
{
    private sealed class PlatformClient : IDisposable
    {
        private readonly TcpClient tcp = new();
        private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(12));

        public async Task Connect(int port) => await tcp.ConnectAsync(IPAddress.Loopback, port, deadline.Token);

        public async Task Send(string type, object data, bool split = false)
        {
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { version = 2, type, data });
            byte[] frame = new byte[4 + body.Length];
            BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
            body.CopyTo(frame.AsSpan(4));
            NetworkStream stream = tcp.GetStream();
            if (split) await stream.WriteAsync(frame.AsMemory(0, 2), deadline.Token);
            await stream.WriteAsync(frame.AsMemory(split ? 2 : 0), deadline.Token);
        }

        public List<(string Type, JsonElement Data)> Seen { get; } = [];

        public async Task<(string Type, JsonElement Data)> Next()
        {
            NetworkStream stream = tcp.GetStream();
            byte[] header = new byte[4];
            await stream.ReadExactlyAsync(header, deadline.Token);
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            Check(length is > 0 and <= 65536, "Invalid JSON response length");
            byte[] payload = new byte[length];
            await stream.ReadExactlyAsync(payload, deadline.Token);
            using JsonDocument doc = JsonDocument.Parse(payload);
            string actual = doc.RootElement.GetProperty("type").GetString() ?? "";
            JsonElement data = doc.RootElement.GetProperty("data").Clone();
            if (actual == "RequestError") throw new InvalidOperationException(data.GetRawText());
            Seen.Add((actual, data));
            return (actual, data);
        }

        public async Task<JsonElement> Until(string type)
        {
            while (true)
            {
                (string actual, JsonElement data) = await Next();
                if (actual == type) return data;
            }
        }

        public void Dispose()
        {
            tcp.Dispose();
            deadline.Dispose();
        }
    }

    private static async Task PlatformJsonChecks()
    {
        TcpListener reserve = new(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-platform-json-" + Guid.NewGuid().ToString("N"));
        var settings = new ServerSettings { Port = port, DataDirectory = directory };
        var registry = Registries();
        string token;
        async Task Run(Func<Task> test)
        {
            using JsonStore store = new(directory);
            using CancellationTokenSource stop = new();
            Task server = new TcpHost(settings, new Platform(settings, store, registry.Rules, registry.Presentations)).RunAsync(stop.Token);
            try { await test(); }
            finally { await stop.CancelAsync(); await server; }
        }

        token = "";
        await Run(async () =>
        {
            using PlatformClient client = new();
            await client.Connect(port);
            await client.Send("RegisterAccount", new { account = "platform_session", nickname = "JSON", password = "fixture-password" }, true);
            var session = await client.Until("SessionEstablished");
            token = session.GetProperty("resume_token").GetString() ?? "";
            Check(token.Length == 64 && session.GetProperty("panel").GetString() == "ranked", "Initial JSON session");
            await client.Until("LobbyEntered");
            await client.Send("EnterLobby", new { lobby = "L0000", epoch = "1", rid = "1", room_number = "1234" });
            Check((await client.Until("LobbyEntered")).GetProperty("lobby").GetString() == "L1234", "Enter private lobby");
            await client.Send("SwitchLobbyPanel", new { panel = "practice" });
            await client.Until("LobbyPanelChanged");
            await client.Until("CatalogCompleted");
            using PlatformClient concurrent = new();
            await concurrent.Connect(port);
            await concurrent.Send("ResumeSession", new { resume_token = token });
            Check((await concurrent.Until("SessionResumeRejected")).GetProperty("reason").GetString() == "SessionInUse",
                "Existing connection was displaced");
        });
        Check(!File.ReadAllText(Path.Combine(directory, "state.json")).Contains(token, StringComparison.Ordinal),
            "Resume credential persisted without hashing");

        await Run(async () =>
        {
            using PlatformClient client = new();
            await client.Connect(port);
            await client.Send("ResumeSession", new { resume_token = token, account = "wrong_account", panel = "ranked" });
            JsonElement session = await client.Until("SessionEstablished");
            Check(session.GetProperty("panel").GetString() == "practice", "Resume used client lobby preference");
            await client.Until("CatalogCompleted");
            await client.Send("Logout", new { });
            await client.Until("LoggedOut");
            using PlatformClient revoked = new();
            await revoked.Connect(port);
            await revoked.Send("ResumeSession", new { resume_token = token });
            Check((await revoked.Until("SessionResumeRejected")).GetProperty("reason").GetString() == "InvalidCredential",
                "Logout left a reusable credential");
        });
        Console.WriteLine("PASS JSON framing, authenticated resume after service restart, panel persistence and logout");
        await StructuredRiichiJsonChecks();
    }

    private static async Task StructuredRiichiJsonChecks()
    {
        TcpListener reserve = new(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-structured-riichi-" + Guid.NewGuid().ToString("N"));
        var settings = new ServerSettings { Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0 };
        settings.Queues[0].Options["length"] = "single";
        settings.Queues[2].Options["length"] = "single";
        var registry = Registries();

        static void AssertNoLegacyEvents(IEnumerable<(string Type, JsonElement Data)> seen, int viewer)
        {
            string[] forbidden = ["PrepareMatchPresentation", "MatchPresentationReady", "RiichiMatchAssigned",
                "RiichiRoundStarted", "RiichiMeldResolved", "LegacyMatchEvent", "MatchRestoreStarted", "MatchRestored"];
            foreach ((string type, JsonElement data) in seen)
            {
                Check(!forbidden.Contains(type), "Legacy riichi frame leaked on modern JSON wire: " + type);
                if (type == "TileDrawn")
                {
                    int seat = data.GetProperty("seat").GetInt32();
                    bool hasTile = data.TryGetProperty("tile_id", out JsonElement tileProp) && tileProp.ValueKind != JsonValueKind.Null;
                    Check(seat == viewer ? hasTile : !hasTile, "TileDrawn visibility violation for seat " + seat);
                }
            }
        }

        static async Task SubmitPreferredAction(PlatformClient client, JsonElement window)
        {
            string matchId = window.GetProperty("match_id").GetString() ?? "";
            int windowId = window.GetProperty("window_id").GetInt32();
            JsonElement actions = window.GetProperty("actions");
            JsonElement chosen = actions[0];
            int bestRank = 99;
            foreach (JsonElement opt in actions.EnumerateArray())
            {
                string kind = opt.GetProperty("kind").GetString() ?? "";
                int rank = kind is "tsumo" or "ron" ? 0 : kind == "nuki" ? 1 : kind == "riichi" ? 2 : kind == "skip" ? 3 : kind == "discard" ? 4 : 5;
                if (rank < bestRank) { bestRank = rank; chosen = opt; }
            }
            string chosenKind = chosen.GetProperty("kind").GetString() ?? "";
            int[] tiles = chosen.GetProperty("tile_ids").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            switch (chosenKind)
            {
                case "discard": await client.Send("DiscardTile", new { match_id = matchId, window_id = windowId, tile_id = tiles[0] }); break;
                case "riichi": await client.Send("DeclareRiichi", new { match_id = matchId, window_id = windowId, tile_id = tiles[0] }); break;
                case "tsumo": await client.Send("ClaimTsumo", new { match_id = matchId, window_id = windowId }); break;
                case "ron": await client.Send("ClaimRon", new { match_id = matchId, window_id = windowId }); break;
                case "nuki": await client.Send("ExtractNorth", new { match_id = matchId, window_id = windowId, tile_id = tiles[0] }); break;
                case "skip": await client.Send("PassCall", new { match_id = matchId, window_id = windowId }); break;
                case "draw": await client.Send("AbortForNineTerminals", new { match_id = matchId, window_id = windowId }); break;
                case "pon": await client.Send("CallPon", new { match_id = matchId, window_id = windowId, hand_tile_ids = tiles }); break;
                case "chi": await client.Send("CallChi", new { match_id = matchId, window_id = windowId, hand_tile_ids = tiles }); break;
                case "open_kan": await client.Send("DeclareOpenKan", new { match_id = matchId, window_id = windowId }); break;
                case "closed_kan": await client.Send("DeclareConcealedKan", new { match_id = matchId, window_id = windowId, tile_ids = tiles }); break;
                case "added_kan": await client.Send("DeclareAddedKan", new { match_id = matchId, window_id = windowId, tile_id = tiles[0] }); break;
                default: throw new InvalidOperationException("Unhandled action kind: " + chosenKind);
            }
        }

        async Task RunServer(Func<Task> body)
        {
            using JsonStore store = new(directory);
            using CancellationTokenSource stop = new();
            Task host = new TcpHost(settings, new Platform(settings, store, registry.Rules, registry.Presentations)).RunAsync(stop.Token);
            try { await body(); }
            finally { await stop.CancelAsync(); await host; }
        }

        string resumeToken = "";
        string activeMatchId = "";
        await RunServer(async () =>
        {
            using PlatformClient client = new();
            await client.Connect(port);
            await client.Send("RegisterAccount", new { account = "structured_p1", nickname = "P1", password = "fixture-password", presentation = "0" });
            JsonElement session = await client.Until("SessionEstablished");
            resumeToken = session.GetProperty("resume_token").GetString() ?? "";
            await client.Until("LobbyEntered");
            await client.Send("SwitchLobbyPanel", new { panel = "practice" });
            await client.Until("LobbyPanelChanged");
            await client.Until("CatalogCompleted");

            // 1. Full 3-player match: entry -> intro -> deal -> play -> settlement -> return to lobby.
            await client.Send("StartPractice", new { queue_id = "103" });
            JsonElement assigned3 = await client.Until("MatchAssigned");
            string match3 = assigned3.GetProperty("match_id").GetString() ?? "";
            Check(assigned3.GetProperty("player_count").GetInt32() == 3 && assigned3.GetProperty("seat_mask").GetInt32() == 7,
                "3-player MatchAssigned metadata mismatch");
            await client.Send("AcknowledgeMatchAssignment", new { match_id = match3 });
            JsonElement players3 = await client.Until("MatchPlayers");
            Check(!players3.GetProperty("players")[3].GetProperty("present").GetBoolean(), "3-player absent seat must be marked present=false");
            JsonElement intro3 = await client.Until("MatchIntroStarted");
            Check(intro3.GetProperty("dealer").GetInt32() == 0, "Initial dealer must be seat 0");
            await client.Send("AcknowledgeMatchIntro", new { match_id = match3 });
            await client.Until("RoundStarted");
            int actions3 = 0;
            bool ended3 = false;
            while (!ended3)
            {
                (string type, JsonElement data) = await client.Next();
                if (type == "ActionWindowOpened") { await SubmitPreferredAction(client, data); ++actions3; }
                else if (type is "WinningHandSettled" or "DrawSettled")
                {
                    if (!data.TryGetProperty("final_standings", out JsonElement fs) || fs.ValueKind == JsonValueKind.Null)
                        await client.Send("RequestNextRound", new { match_id = match3 });
                }
                else if (type == "MatchEnded") ended3 = true;
            }
            Check(actions3 > 0, "3-player match finished with no actions");
            await client.Send("AcknowledgeMatchResult", new { match_id = match3 });
            await client.Until("PracticeLobbySnapshot");
            AssertNoLegacyEvents(client.Seen, 0);
            Console.WriteLine($"PASS structured 3-player JSON match end-to-end ({actions3} actions)");

            // 2. Start 4-player match and disconnect during intro stage.
            client.Seen.Clear();
            await client.Send("StartPractice", new { queue_id = "101" });
            JsonElement assigned4 = await client.Until("MatchAssigned");
            activeMatchId = assigned4.GetProperty("match_id").GetString() ?? "";
            Check(assigned4.GetProperty("player_count").GetInt32() == 4 && assigned4.GetProperty("seat_mask").GetInt32() == 15,
                "4-player MatchAssigned metadata mismatch");
            await client.Send("AcknowledgeMatchAssignment", new { match_id = activeMatchId });
            await client.Until("MatchIntroStarted");
        });

        // Reconnect after restart during intro -> complete intro -> play one discard -> disconnect -> restart!
        await RunServer(async () =>
        {
            using PlatformClient client = new();
            await client.Connect(port);
            await client.Send("ResumeSession", new { resume_token = resumeToken, presentation = "0" });
            JsonElement session = await client.Until("SessionEstablished");
            Check(session.GetProperty("seated").GetString() == "1", "Expected seated=1 on intro resume");
            JsonElement snap = await client.Until("MatchSnapshot");
            Check(snap.GetProperty("stage").GetString() == "intro" && snap.GetProperty("match_id").GetString() == activeMatchId,
                "Expected MatchSnapshot at intro stage");
            await client.Send("AcknowledgeMatchIntro", new { match_id = activeMatchId });
            await client.Until("RoundStarted");
            JsonElement window = await client.Until("ActionWindowOpened");
            await SubmitPreferredAction(client, window);
            await client.Until("TileDiscarded");
            AssertNoLegacyEvents(client.Seen, 0);
        });

        // Reconnect after restart mid-hand -> verify snapshot privacy -> finish match -> disconnect at complete!
        await RunServer(async () =>
        {
            using PlatformClient client = new();
            await client.Connect(port);
            await client.Send("ResumeSession", new { resume_token = resumeToken, presentation = "0" });
            await client.Until("SessionEstablished");
            JsonElement snap = await client.Until("MatchSnapshot");
            Check(snap.GetProperty("stage").GetString() == "play", "Expected MatchSnapshot at play stage");
            JsonElement seats = snap.GetProperty("round").GetProperty("seats");
            Check(seats[0].GetProperty("hand_tile_ids").GetArrayLength() >= 13 &&
                  seats[1].GetProperty("hand_tile_ids").GetArrayLength() == 0 &&
                  seats[1].GetProperty("hidden_count").GetInt32() >= 13,
                "MatchSnapshot privacy projection mismatch");
            Check(seats[0].GetProperty("discards").GetArrayLength() >= 1, "Restored discard missing from MatchSnapshot");
            if (snap.TryGetProperty("action_window", out JsonElement win) && win.ValueKind == JsonValueKind.Object)
                await SubmitPreferredAction(client, win);
            bool ended = false;
            try
            {
                while (!ended)
                {
                    (string type, JsonElement data) = await client.Next();
                    if (type == "ActionWindowOpened") await SubmitPreferredAction(client, data);
                    else if (type is "WinningHandSettled" or "DrawSettled")
                    {
                        if (!data.TryGetProperty("final_standings", out JsonElement fs) || fs.ValueKind == JsonValueKind.Null)
                            await client.Send("RequestNextRound", new { match_id = activeMatchId });
                    }
                    else if (type == "MatchEnded") ended = true;
                }
            }
            catch (Exception ex)
            {
                throw new Exception("Last seen: " + string.Join(", ", client.Seen.TakeLast(8).Select(x => x.Type)), ex);
            }
            AssertNoLegacyEvents(client.Seen, 0);
        });

        // Reconnect at complete stage -> verify MatchSnapshot(stage="complete") -> AcknowledgeMatchResult -> return to lobby!
        await RunServer(async () =>
        {
            using PlatformClient client = new();
            await client.Connect(port);
            await client.Send("ResumeSession", new { resume_token = resumeToken, presentation = "0" });
            await client.Until("SessionEstablished");
            JsonElement snap = await client.Until("MatchSnapshot");
            Check(snap.GetProperty("stage").GetString() == "complete" &&
                  snap.GetProperty("round").GetProperty("complete").GetBoolean(),
                "Expected MatchSnapshot at complete stage");
            await client.Send("AcknowledgeMatchResult", new { match_id = activeMatchId });
            await client.Until("PracticeLobbySnapshot");
            AssertNoLegacyEvents(client.Seen, 0);
        });
        Console.WriteLine("PASS structured 4-player JSON match, restart reconnect across intro/play/complete, privacy & return");
    }
}
