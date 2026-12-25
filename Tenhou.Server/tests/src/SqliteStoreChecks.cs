using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Tenhou.Server.Infrastructure;

namespace Tenhou.Server.Tests;

// Independent storage checks. Not registered in Program.cs; run SqliteStoreRunner
// or let the integrator add SqliteStoreChecks.Run() to the shared test entry.
public static class SqliteStoreChecks
{
    private static int passed;

    public static int Run()
    {
        passed = 0;
        EmptyInitAndSecondStart();
        SamePublicNameDifferentIds();
        IllegalReferences();
        DuplicateSeatsAndEvents();
        FailedTransactionRollsBack();
        FailedUpgradeKeepsOldDatabase();
        SettlementIsIdempotentAndAtomic();
        Console.WriteLine("SqliteStoreChecks passed: " + passed);
        return passed;
    }

    private static void EmptyInitAndSecondStart()
    {
        string directory = NewDirectory("empty");
        string path = Path.Combine(directory, "数据", "tenhou.sqlite");
        StoreSnapshot first;
        using (SqliteStore store = SqliteStore.Open(path))
        {
            first = store.Snapshot();
            Check(store.SchemaVersion == SqliteSchema.CurrentVersion, "Empty init schema version");
            Check(first.RowCounts["players"] == 0 && first.RowCounts["tables"] == 0, "Empty init must not invent players or tables");
            Check(first.Tables.Contains("identities") && first.Tables.Contains("recovery_links")
                && first.Tables.Contains("player_stats") && first.Tables.Contains("seats")
                && first.Tables.Contains("table_events") && first.Tables.Contains("checkpoints")
                && first.Tables.Contains("results") && first.Tables.Contains("paifu_index")
                && first.Tables.Contains("schema_info"), "Required tables missing");
        }
        using (SqliteStore store = SqliteStore.Open(path))
        {
            StoreSnapshot second = store.Snapshot();
            Check(second.SchemaVersion == first.SchemaVersion, "Second start changed schema version");
            Check(second.Tables.SequenceEqual(first.Tables), "Second start changed table list");
            foreach (string table in first.Tables)
                Check(second.RowCounts[table] == first.RowCounts[table], "Second start changed row count of " + table);
        }
        Pass("empty database init and second start");
    }

    private static void SamePublicNameDifferentIds()
    {
        using SqliteStore store = OpenTemp("names");
        string first = "", second = "";
        store.InTransaction(tx =>
        {
            first = tx.InsertRegisteredPlayer("player_one", "同名玩家", "M", "aa", "bb");
            second = tx.InsertRegisteredPlayer("player_two", "同名玩家", "F", "cc", "dd");
            tx.InsertGuestPlayer("同名玩家", "M", "guest-key-1");
        });
        IReadOnlyList<PlayerRow> named = store.FindByPublicName("同名玩家");
        Check(named.Count == 3, "Same public name must be allowed for distinct players");
        Check(first != second, "Registered players must receive distinct primary keys");
        Check(store.FindByLoginId("player_one")?.PlayerId == first, "Login id must resolve player one");
        Check(store.FindByLoginId("player_two")?.PlayerId == second, "Login id must resolve player two");
        Check(store.GetCredential(first)?.HashHex == "bb" && store.GetCredential(second)?.HashHex == "dd",
            "Credentials must stay bound to player primary keys");
        Check(store.GetIdentity("login", "player_one")?.PlayerId == first, "Identity lookup used public name");
        Pass("same public name with different ids");
    }

    private static void IllegalReferences()
    {
        using SqliteStore store = OpenTemp("refs");
        string tableId = NewId();
        store.InTransaction(tx =>
        {
            tx.InsertTable(SampleTable(tableId));
        });
        Reject(() => store.InTransaction(tx => tx.InsertSeat(new SeatRow
        {
            TableId = tableId, Seat = 0, PlayerId = NewId(), OccupantKind = "human", DisplayName = "ghost"
        })), "Seat accepted a missing player");
        Reject(() => store.InTransaction(tx => tx.InsertSeat(new SeatRow
        {
            TableId = NewId(), Seat = 0, PlayerId = null, OccupantKind = "bot", DisplayName = "bot"
        })), "Seat accepted a missing table");
        Reject(() => store.InTransaction(tx => tx.AppendEvent(new TableEventRow
        {
            TableId = NewId(), Seq = 0, Kind = "start", WallJson = "[]"
        })), "Event accepted a missing table");
        Check(store.ListSeats(tableId).Count == 0, "Failed illegal seat write left a row");
        Pass("illegal references rejected");
    }

    private static void DuplicateSeatsAndEvents()
    {
        using SqliteStore store = OpenTemp("dup");
        string tableId = NewId();
        string playerA = "", playerB = "";
        store.InTransaction(tx =>
        {
            playerA = tx.InsertRegisteredPlayer("seat_a", "甲", "M", "11", "22");
            playerB = tx.InsertRegisteredPlayer("seat_b", "乙", "F", "33", "44");
            tx.InsertTable(SampleTable(tableId));
            tx.InsertSeat(new SeatRow { TableId = tableId, Seat = 0, PlayerId = playerA, OccupantKind = "human", DisplayName = "甲" });
            tx.AppendEvent(new TableEventRow { TableId = tableId, Seq = 0, Kind = "start", WallJson = "[1,2,3]" });
        });
        Reject(() => store.InTransaction(tx => tx.InsertSeat(new SeatRow
        {
            TableId = tableId, Seat = 0, PlayerId = playerB, OccupantKind = "human", DisplayName = "乙"
        })), "Duplicate seat index accepted");
        Reject(() => store.InTransaction(tx => tx.InsertSeat(new SeatRow
        {
            TableId = tableId, Seat = 1, PlayerId = playerA, OccupantKind = "human", DisplayName = "甲"
        })), "Same player occupied two seats");
        Reject(() => store.InTransaction(tx => tx.AppendEvent(new TableEventRow
        {
            TableId = tableId, Seq = 0, Kind = "action", Seat = 0, ActionKind = "discard", ActionTilesJson = "[1]"
        })), "Duplicate event sequence accepted");
        Check(store.ListSeats(tableId).Count == 1 && store.ListEvents(tableId).Count == 1, "Duplicate writes changed committed rows");
        Pass("duplicate seats, players and event sequences rejected");
    }

    private static void FailedTransactionRollsBack()
    {
        using SqliteStore store = OpenTemp("rollback");
        string kept = "";
        store.InTransaction(tx => kept = tx.InsertRegisteredPlayer("keep_me", "保留", "M", "55", "66"));
        try
        {
            store.InTransaction(tx =>
            {
                tx.InsertRegisteredPlayer("drop_me", "丢弃", "F", "77", "88");
                throw new InvalidOperationException("injected write failure");
            });
            throw new Exception("Failed transaction committed");
        }
        catch (InvalidOperationException ex) when (ex.Message == "injected write failure") { }
        Check(store.FindByLoginId("keep_me")?.PlayerId == kept, "Committed player disappeared");
        Check(store.FindByLoginId("drop_me") is null, "Rolled-back player remained");
        Check(store.FindByPublicName("丢弃").Count == 0, "Rolled-back public name remained");
        Pass("failed transaction rolls back");
    }

    private static void FailedUpgradeKeepsOldDatabase()
    {
        string directory = NewDirectory("upgrade");
        string path = Path.Combine(directory, "tenhou.sqlite");
        string playerId;
        using (SqliteStore store = SqliteStore.Open(path))
        {
            string id = "";
            store.InTransaction(tx => id = tx.InsertRegisteredPlayer("upgrade_user", "升级前", "M", "99", "00"));
            playerId = id;
        }
        byte[] before = ReadDatabaseBytes(path);
        SqliteMigration[] failing =
        [
            .. SqliteSchema.Migrations,
            new SqliteMigration(SqliteSchema.CurrentVersion + 1, "fail_upgrade", "CREATE TABLE upgrade_probe(id INTEGER); INSERT INTO no_such_table(id) VALUES (1);")
        ];
        try
        {
            using SqliteStore store = SqliteStore.Open(path, failing);
            throw new Exception("Failing upgrade opened the database");
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or IOException) { }
        using (SqliteStore store = SqliteStore.Open(path))
        {
            Check(store.SchemaVersion == SqliteSchema.CurrentVersion, "Failed upgrade changed schema version");
            Check(store.GetPlayer(playerId)?.PublicName == "升级前", "Failed upgrade lost player data");
            Check(!store.Snapshot().Tables.Contains("upgrade_probe"), "Failed upgrade left the probe table");
        }
        byte[] after = ReadDatabaseBytes(path);
        Check(before.Length > 0 && after.Length > 0, "Database file missing after failed upgrade");
        Pass("failed schema upgrade keeps the old database");
    }

    private static void SettlementIsIdempotentAndAtomic()
    {
        using SqliteStore store = OpenTemp("settle");
        string tableId = NewId();
        string playerId = "";
        store.InTransaction(tx =>
        {
            playerId = tx.InsertRegisteredPlayer("settle_user", "结算", "M", "ab", "cd");
            tx.InsertTable(SampleTable(tableId));
            tx.InsertSeat(new SeatRow { TableId = tableId, Seat = 0, PlayerId = playerId, OccupantKind = "human", DisplayName = "结算" });
            tx.UpsertCheckpoint(new CheckpointRow
            {
                TableId = tableId, CommandSeq = -1, Stage = "gok",
                RemainingJson = "[-1,-1,-1,-1]", ElapsedJson = "[0,0,0,0]", ReserveJson = "[0,0,0,0]"
            });
        });
        ResultRow[] results = [new ResultRow { TableId = tableId, Seat = 0, PlayerId = playerId, Place = 0, Score = 35000 }];
        PlayerStatsRow[] stats =
        [
            new PlayerStatsRow
            {
                PlayerId = playerId, Category = "riichi/4", RuleVersion = 1, Level = 1, Points = 20, Games = 1, Rating = 1510,
                Places = [1, 0, 0, 0]
            }
        ];
        PaifuIndexRow paifu = new() { TableId = tableId, Format = "xml", RelativePath = "games/" + tableId + ".xml", Sha256 = "abc", ByteLength = 12 };
        store.InTransaction(tx => tx.CommitSettlement(tableId, results, stats, paifu));
        store.InTransaction(tx => tx.CommitSettlement(tableId, results, stats, paifu));
        Check(store.GetTable(tableId)?.Settled == true, "Settlement flag missing");
        Check(store.ListResults(tableId).Count == 1, "Repeated settlement duplicated seat results");
        Check(store.GetPlayer(playerId)?.Played == 1, "Repeated settlement incremented played twice");
        Check(store.GetStats(playerId, "riichi/4")?.Games == 1, "Classified stats missing");
        Check(store.GetPaifu(tableId)?.RelativePath == paifu.RelativePath, "Paifu index missing");
        Reject(() => store.InTransaction(tx => tx.CommitSettlement(tableId,
            [new ResultRow { TableId = tableId, Seat = 0, PlayerId = playerId, Place = 1, Score = 1000 }], stats, paifu)),
            "Conflicting settlement accepted");
        Pass("settlement commits once per table and seat");
    }

    private static SqliteStore OpenTemp(string label) => SqliteStore.Open(Path.Combine(NewDirectory(label), "tenhou.sqlite"));

    private static string NewDirectory(string label)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Tenhou 存储 test " + label + " " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static TableRow SampleTable(string tableId) => new()
    {
        TableId = tableId, Rule = "riichi", RuleVersion = 1, OptionsJson = "{\"match_type\":\"standard4\"}",
        Stage = "gok", Ranked = true, OriginLobby = "L0000", ReservationType = 9, TableKind = "ranked", PlayerCount = 4
    };

    private static byte[] ReadDatabaseBytes(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or InvalidDataException or ArgumentException) { return; }
        throw new Exception(message);
    }

    private static void Pass(string name)
    {
        ++passed;
        Console.WriteLine("PASS " + name);
    }
}
