using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Tenhou.Server.Application;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Tests;

internal static class D03StoreChecks
{
    public static async Task Run()
    {
        JsonOnlyDirectoryIsRefused();
        await BeforeCommitLeavesNoTable();
        await AfterCommitBeforeNotifyRecoversOnce();
        await DuplicateSettlementWritesOnce();
        await RestartRestoresWallSeatAndClock();
        Console.WriteLine("D03StoreChecks passed: 5");
    }

    private static void JsonOnlyDirectoryIsRefused()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-d03-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string legacy = Path.Combine(directory, "state.json");
        File.WriteAllText(legacy, "{\"version\":1}");
        try
        {
            using SqliteStore store = RuntimeStore.Open(directory);
            throw new Exception("JSON-only directory opened as SQLite");
        }
        catch (InvalidDataException) { }
        Check(File.ReadAllText(legacy) == "{\"version\":1}", "JSON-only refusal rewrote the legacy snapshot");
        Check(!File.Exists(RuntimeStore.DatabasePath(directory)), "JSON-only refusal created a database");
        Pass("json-only directory refused");
    }

    private static async Task BeforeCommitLeavesNoTable()
    {
        await using Fixture fixture = await Fixture.Start();
        TaskCompletionSource attempted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Platform.StoreFault = name =>
        {
            if (name != "before_table_commit") return;
            attempted.TrySetResult();
            throw new InvalidOperationException("injected before table commit");
        };
        foreach (Program.Client client in fixture.Clients)
            await client.Send("<JOIN t=\"0,17\" />");
        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Clients[0].Send("<Z/>");
        await fixture.Clients[0].Until("Z");
        Check(fixture.Store.ListTables().Count == 0, "Before-commit fault left a table row");
        using SqliteConnection db = new(new SqliteConnectionStringBuilder
        {
            DataSource = RuntimeStore.DatabasePath(fixture.Directory), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        db.Open();
        using SqliteCommand count = db.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM seats";
        Check((long)count.ExecuteScalar()! == 0, "Before-commit fault left seats");
        Check(fixture.Platform.TestOriginGoCount == 0, "GO escaped before commit");
        Pass("before commit leaves no table");
    }

    private static async Task AfterCommitBeforeNotifyRecoversOnce()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-d03-after-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0 };
        var registry = ProgramRegistries();
        string token;
        string tableId;
        using (SqliteStore store = RuntimeStore.Open(directory))
        using (CancellationTokenSource stop = new())
        {
            Platform platform = new(settings, store, registry.Rules, registry.Presentations);
            platform.StoreFault = name =>
            {
                if (name == "after_table_commit") throw new InvalidOperationException("injected after table commit");
            };
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            Program.Client[] clients = [new(), new(), new()];
            try
            {
                for (int i = 0; i < clients.Length; ++i)
                {
                    await clients[i].Connect(port);
                    await clients[i].Login(name: "d03_after" + i, register: true, origin: true);
                }
                token = clients[0].Seen.First(m => m.Tag == "SESSION").Get("token");
                foreach (Program.Client client in clients) await client.Send("<JOIN t=\"0,17\" />");
                await Task.Delay(400);
                Check(store.ListTables().Count == 1, "After-commit fault did not persist the table");
                tableId = store.ListTables()[0].TableId;
                Check(store.ListSeats(tableId).Count(s => s.OccupantKind == "human") == 3, "After-commit fault lost the human seats");
            }
            finally { foreach (Program.Client client in clients) await client.DisposeAsync(); }
            await stop.CancelAsync();
            try { await host; } catch (Exception) { }
        }
        using (SqliteStore store = RuntimeStore.Open(directory))
        using (CancellationTokenSource stop = new())
        {
            Platform platform = new(settings, store, registry.Rules, registry.Presentations);
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            await using Program.Client client = new();
            await client.Connect(port); await client.Login(token, name: "d03_after0", origin: true); await client.Until("GO");
            Check(client.Seen.Last(m => m.Tag == "GO").Get("table") == tableId, "Restart created a different table");
            Check(store.ListTables().Count == 1, "Restart created a ghost table");
            Check(store.ListSeats(tableId).Count(s => s.OccupantKind == "human") == 3, "Restart changed seat occupancy");
            await stop.CancelAsync(); await host;
        }
        Pass("after commit before notify recovers one table");
    }

    private static async Task DuplicateSettlementWritesOnce()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-d03-settle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        ServerState seed = BuildEndingContest();
        TableRecord table = seed.Tables[0];
        MatchCommand final = table.Commands[^1];
        table.Commands.RemoveAt(table.Commands.Count - 1);
        Program.SeedTestState(directory, seed);
        TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0 };
        var registry = ProgramRegistries();
        using SqliteStore store = RuntimeStore.Open(directory);
        using CancellationTokenSource stop = new();
        Platform platform = new(settings, store, registry.Rules, registry.Presentations);
        int settleFaults = 0;
        platform.StoreFault = name =>
        {
            if (name == "after_settle_commit" && settleFaults++ == 0)
                throw new InvalidOperationException("injected after settle commit");
        };
        Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
        Program.Client[] seats = [new(), new(), new()];
        try
        {
            for (int i = 0; i < 3; ++i)
            {
                await seats[i].Connect(port);
                await seats[i].Login(name: "d03_completed" + i, origin: true);
                await seats[i].Until("REINIT");
            }
            foreach (Program.Client seat in seats)
            {
                WireMessage paused;
                do { paused = await seat.Until("PAUSED"); } while (paused.Get("show") != "0");
            }
            MatchAction action = final.Action!;
            await seats[final.Seat].Send(action.Kind switch
            {
                "discard" => Wire.Encode("D", ("p", action.Tiles[0])),
                "skip" => "<N/>",
                "ron" => Wire.Encode("N", ("type", 6)),
                "tsumo" => Wire.Encode("N", ("type", 7)),
                _ => throw new Exception("Unexpected final action: " + action.Kind)
            });
            await Task.Delay(500);
            Check(store.GetTable(table.Id)?.Settled == true, "Settlement commit missing");
            Check(store.ListResults(table.Id).Count == 3, "Settlement results duplicated or missing");
            Check(store.FindByLoginId("d03_completed0")?.Played == 1, "Played incremented more than once");
            platform.StoreFault = null;
            await seats[0].Send("<HEALTH/>");
        }
        finally
        {
            foreach (Program.Client seat in seats) await seat.DisposeAsync();
            await stop.CancelAsync();
            try { await host; } catch (Exception) { }
        }
        Pass("duplicate settlement writes once");
    }

    private static async Task RestartRestoresWallSeatAndClock()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-d03-restart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0 };
        var registry = ProgramRegistries();
        string token; string tableId; string wall; int events;
        using (SqliteStore store = RuntimeStore.Open(directory))
        using (CancellationTokenSource stop = new())
        {
            Platform platform = new(settings, store, registry.Rules, registry.Presentations);
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            Program.Client[] clients = [new(), new(), new()];
            try
            {
                for (int i = 0; i < clients.Length; ++i)
                {
                    await clients[i].Connect(port);
                    await clients[i].Login(name: "d03_restart" + i, register: true, origin: true);
                }
                token = clients[0].Seen.First(m => m.Tag == "SESSION").Get("token");
                foreach (Program.Client client in clients) await client.Send("<JOIN t=\"0,17\" />");
                await Task.WhenAll(clients.Select(c => c.Until("GO")));
                await Task.WhenAll(clients.Select(c => c.Send("<GOK/>")));
                await Task.WhenAll(clients.Select(c => c.Until("TAIKYOKU")));
                await Task.WhenAll(clients.Select(c => c.Send("<NEXTREADY/>")));
                await clients[0].Until("INIT"); await clients[0].Until("CLOCK");
                tableId = store.ListTables()[0].TableId;
                wall = store.ListEvents(tableId).First(e => e.Kind == "start").WallJson ?? "";
                events = store.ListEvents(tableId).Count;
                Check(wall.Length > 0, "Wall missing before restart");
            }
            finally { foreach (Program.Client client in clients) await client.DisposeAsync(); }
            await stop.CancelAsync(); await host;
        }
        using (SqliteStore store = RuntimeStore.Open(directory))
        using (CancellationTokenSource stop = new())
        {
            Platform platform = new(settings, store, registry.Rules, registry.Presentations);
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            Check(store.ListTables().Count == 1 && store.ListTables()[0].TableId == tableId, "Restart lost or duplicated the table");
            Check(store.ListEvents(tableId).Count == events, "Restart changed the command sequence");
            Check(store.ListEvents(tableId).First(e => e.Kind == "start").WallJson == wall, "Restart changed the wall");
            Check(store.ListSeats(tableId).Count(s => s.OccupantKind == "human") == 3, "Restart changed seats");
            CheckpointRow checkpoint = store.GetCheckpoint(tableId) ?? throw new Exception("Checkpoint missing");
            Check(checkpoint.RemainingJson.Length > 0 && checkpoint.Stage is "play" or "deal" or "intro", "Restart lost clock or stage");
            await using Program.Client client = new();
            await client.Connect(port); await client.Login(token, name: "d03_restart0", origin: true); await client.Until("REINIT");
            Check(client.Seen.Last(m => m.Tag == "GO").Get("table") == tableId, "Recovered seat pointed at another table");
            await stop.CancelAsync(); await host;
        }
        Pass("restart restores wall, seat and clock");
    }

    private static ServerState BuildEndingContest()
    {
        var options = RiichiOptions.From(new Dictionary<string, string> { ["match_type"] = "standard3" });
        var table = new TableRecord
        {
            Id = Guid.NewGuid().ToString("N"), Rule = "riichi", Options = options.ToSettings(), OriginLobby = "L0000",
            ReservationType = 0x11, Stage = "play", Ranked = true
        };
        ServerState state = new();
        for (int seat = 0; seat < 3; ++seat)
        {
            string id = "d03_completed" + seat, token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            state.Accounts.Add(Account.Create(id, id, "test-password"));
            state.Sessions.Add(new Session { Token = token, Account = id, Table = table.Id, OriginLobby = "L0000" });
            table.Humans.Add(token);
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
        Check(match.IsComplete, "Could not generate a completed D03 fixture");
        state.Tables.Add(table);
        return state;
    }

    private static (RuleRegistry Rules, PresentationRegistry Presentations) ProgramRegistries()
    {
        RuleRegistry rules = new(); rules.Register(new Tenhou.Server.Rules.Riichi.RiichiRuleSet());
        rules.Register(new Tenhou.Server.Rules.Sichuan.SichuanRuleSet()); rules.Register(new Tenhou.Server.Rules.Guobiao.GuobiaoRuleSet());
        PresentationRegistry presentations = new(); presentations.Register("riichi-v1", v => new RiichiPresentation(v));
        presentations.Register("mahjong-v1", v => new VariantPresentation(v)); return (rules, presentations);
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Pass(string name) => Console.WriteLine("PASS " + name);

    private sealed class Fixture : IAsyncDisposable
    {
        public required string Directory;
        public required SqliteStore Store;
        public required Platform Platform;
        public required Program.Client[] Clients;
        public required CancellationTokenSource Stop;
        public required Task Host;
        public static async Task<Fixture> Start()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tenhou-d03-before-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start(); int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
            ServerSettings settings = new() { Port = port, DataDirectory = dir, BotDelayMs = 0, MatchWaitMs = 0 };
            var registry = ProgramRegistries();
            SqliteStore store = RuntimeStore.Open(dir);
            CancellationTokenSource stop = new();
            Platform platform = new(settings, store, registry.Rules, registry.Presentations);
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            Program.Client[] clients = [new(), new(), new()];
            for (int i = 0; i < clients.Length; ++i)
            {
                await clients[i].Connect(port);
                await clients[i].Login(name: "d03_before" + i, register: true, origin: true);
            }
            return new Fixture { Directory = dir, Store = store, Platform = platform, Clients = clients, Stop = stop, Host = host };
        }
        public async ValueTask DisposeAsync()
        {
            foreach (Program.Client client in Clients) await client.DisposeAsync();
            await Stop.CancelAsync();
            try { await Host; } catch (Exception) { }
            Store.Dispose();
        }
    }
}
