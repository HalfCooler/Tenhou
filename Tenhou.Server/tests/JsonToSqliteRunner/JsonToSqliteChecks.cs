using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Migration;

namespace Tenhou.Server.Tests;

public static class JsonToSqliteChecks
{
    private static int passed;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static int Run()
    {
        passed = 0;
        PreviewReportsCountsConflictsAndLogs();
        ImportSwitchableFixtureReconciles();
        RepeatImportIsIdempotent();
        AbortLeavesSourceAndNoDatabase();
        CorruptInputIsRejected();
        NonAsciiAndSameNamePlayers();
        UnfinishedTablesAreClassified();
        RealSamplesArePreviewedFromCopies();
        ExistingDatabaseIsNotOverwritten();
        RollbackDrillRestoresCopy();
        Console.WriteLine("JsonToSqliteChecks passed: " + passed);
        return passed;
    }

    private static void PreviewReportsCountsConflictsAndLogs()
    {
        string root = NewRoot("preview");
        string source = Path.Combine(root, "source");
        WriteSwitchableFixture(source);
        Dictionary<string, string> before = HashTree(source);
        PreviewReport preview = MigrationEngine.Preview(source, Path.Combine(root, "work"));
        Check(preview.AccountCount == 2 && preview.SessionCount == 3, "Preview counts accounts and sessions");
        Check(preview.PaifuCount == 1 && preview.ArchiveTableCount == 1, "Preview counts archive and paifu");
        Check(preview.EventLineCount >= 1, "Preview reads events.jsonl");
        Check(preview.EventsConclusion.Contains("不能重建牌局", StringComparison.Ordinal), "Preview must not treat logs as match reconstruction");
        Check(preview.KeyConflicts.Count == 0 && preview.LostReferences.Count == 0, "Switchable fixture must be clean");
        Check(preview.SwitchAllowed, "Switchable fixture should allow switch");
        Check(HashesEqual(before, HashTree(source)), "Preview mutated source files");
        Pass("preview reports counts, conflicts, credentials and logs");
    }

    private static void ImportSwitchableFixtureReconciles()
    {
        string root = NewRoot("import");
        string source = Path.Combine(root, "source");
        WriteSwitchableFixture(source);
        Dictionary<string, string> before = HashTree(source);
        ImportResult imported = MigrationEngine.Import(source, Path.Combine(root, "work"), Path.Combine(root, "output"));
        Check(imported.SwitchAllowed && !imported.Repeated, "First import should succeed");
        Check(imported.Reconciliation.All(line => line.StartsWith("ok:", StringComparison.Ordinal)), "Reconciliation failed");
        Check(HashesEqual(before, HashTree(source)), "Import mutated source files");
        using SqliteStore store = SqliteStore.Open(imported.DatabasePath);
        Check(store.FindByLoginId("alice_one")?.PublicName == "同名", "Non-ASCII same name missing");
        Check(store.FindByPublicName("同名").Count == 2, "Same public name must remain two players");
        Check(store.FindByLoginId("alice_one")?.Played == 1 && store.FindByLoginId("bob_two")?.Played == 1, "Played counts");
        Check(store.GetStats(store.FindByLoginId("alice_one")!.PlayerId, "riichi/3")?.Games == 1, "Sanma stats");
        TableRow? table = store.GetTable("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Check(table?.TableKind == "ranked" && table.Settled, "Settled ranked table");
        Check(store.GetPaifu(table!.TableId)?.RelativePath == "games/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.xml", "Paifu index");
        Check(store.ListSeats(table.TableId).Count == 3, "Seat count");
        Pass("import reconciles hashes, stats, paifu and seats");
    }

    private static void RepeatImportIsIdempotent()
    {
        string root = NewRoot("repeat");
        string source = Path.Combine(root, "source");
        WriteSwitchableFixture(source);
        string output = Path.Combine(root, "output");
        ImportResult first = MigrationEngine.Import(source, Path.Combine(root, "work1"), output);
        string hash = HashFile(first.DatabasePath);
        ImportResult second = MigrationEngine.Import(source, Path.Combine(root, "work2"), output);
        Check(second.Repeated, "Second import must be recognized as repeat");
        Check(HashFile(second.DatabasePath) == hash, "Repeat import rewrote the database");
        Check(second.Reconciliation.All(line => line.StartsWith("ok:", StringComparison.Ordinal)), "Repeat reconciliation failed");
        Pass("repeat import is idempotent");
    }

    private static void AbortLeavesSourceAndNoDatabase()
    {
        string root = NewRoot("abort");
        string source = Path.Combine(root, "source");
        WriteSwitchableFixture(source);
        Dictionary<string, string> before = HashTree(source);
        string output = Path.Combine(root, "output");
        bool threw = false;
        try { MigrationEngine.Import(source, Path.Combine(root, "work"), output, "players"); }
        catch (InvalidOperationException) { threw = true; }
        Check(threw, "Abort injection did not throw");
        Check(!File.Exists(Path.Combine(output, "tenhou.sqlite")), "Aborted import left a database");
        Check(HashesEqual(before, HashTree(source)), "Abort mutated source files");
        ImportResult retry = MigrationEngine.Import(source, Path.Combine(root, "work-retry"), output);
        Check(retry.SwitchAllowed && File.Exists(retry.DatabasePath), "Retry after abort failed");
        Pass("half abort leaves source intact and retry succeeds");
    }

    private static void CorruptInputIsRejected()
    {
        string root = NewRoot("corrupt");
        string source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "state.json"), "{broken");
        File.WriteAllText(Path.Combine(source, "events.jsonl"), "{\"time\":\"2026-12-24T00:00:00Z\",\"category\":\"ready\",\"count\":0}\n");
        Dictionary<string, string> before = HashTree(source);
        PreviewReport preview = MigrationEngine.Preview(source, Path.Combine(root, "work"));
        Check(!preview.SwitchAllowed && preview.SwitchBlockers.Any(b => b.StartsWith("corrupt:", StringComparison.Ordinal)),
            "Corrupt preview must block switch");
        bool threw = false;
        try { MigrationEngine.Import(source, Path.Combine(root, "work-import"), Path.Combine(root, "output")); }
        catch (InvalidDataException) { threw = true; }
        Check(threw, "Corrupt import must fail");
        Check(!File.Exists(Path.Combine(root, "output", "tenhou.sqlite")), "Corrupt import wrote a database");
        Check(HashesEqual(before, HashTree(source)), "Corrupt handling mutated source");
        Pass("corrupt input is rejected");
    }

    private static void NonAsciiAndSameNamePlayers()
    {
        string root = NewRoot("names");
        string source = Path.Combine(root, "source");
        WriteSwitchableFixture(source);
        ImportResult imported = MigrationEngine.Import(source, Path.Combine(root, "work"), Path.Combine(root, "output"));
        using SqliteStore store = SqliteStore.Open(imported.DatabasePath);
        IReadOnlyList<PlayerRow> named = store.FindByPublicName("同名");
        Check(named.Count == 2, "Same-name registered players collapsed");
        Check(store.FindByLoginId("alice_one")?.PlayerId != store.FindByLoginId("bob_two")?.PlayerId, "Same-name players share id");
        IdentityRow? guest = store.GetIdentity("guest", "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc");
        Check(guest is not null && store.GetPlayer(guest.PlayerId)?.PublicName == "玩家甲", "Non-ASCII guest name lost");
        Pass("non-ASCII names and same-name players");
    }

    private static void UnfinishedTablesAreClassified()
    {
        string root = NewRoot("unfinished");
        string ranked = Path.Combine(root, "ranked");
        WriteUnfinishedRankedFixture(ranked);
        PreviewReport rankedPreview = MigrationEngine.Preview(ranked, Path.Combine(root, "work-ranked"));
        Check(rankedPreview.UnsupportedActiveTables.Count == 0, "Restorable L0000 table marked unsupported");
        Check(rankedPreview.TableClassifications.Any(c => c.Contains("ranked active", StringComparison.Ordinal)), "Ranked unfinished table misclassified");
        ImportResult rankedImport = MigrationEngine.Import(ranked, Path.Combine(root, "work-ranked-import"), Path.Combine(root, "out-ranked"));
        using (SqliteStore store = SqliteStore.Open(rankedImport.DatabasePath))
        {
            Check(store.ListUnsettledTables().Count == 1, "Unfinished ranked table missing");
            IReadOnlyList<SeatRow> seats = store.ListSeats("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
            Check(seats.Count == 3 && seats.All(s => s.OccupantKind == "human"), "Unfinished ranked seats");
            RecoveryLinkRow? recovery = store.GetRecoveryByHash("11" + new string('a', 62));
            Check(recovery?.TableId == "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" && recovery.Seat == 0, "Recovery seat 0");
        }

        string practice = Path.Combine(root, "practice");
        WriteUnfinishedPracticeFixture(practice);
        PreviewReport practicePreview = MigrationEngine.Preview(practice, Path.Combine(root, "work-practice"));
        Check(practicePreview.UnsupportedActiveTables.Count == 1, "Practice table not listed as unsupported");
        Check(!practicePreview.SwitchAllowed, "Unfinished practice table must block switch");
        Check(practicePreview.TableClassifications.Any(c => c.Contains("practice active", StringComparison.Ordinal)),
            "Practice table forced into another kind");
        ImportResult practiceImport = MigrationEngine.Import(practice, Path.Combine(root, "work-practice-import"), Path.Combine(root, "out-practice"));
        Check(!practiceImport.SwitchAllowed, "Practice import must not allow switch");
        using (SqliteStore store = SqliteStore.Open(practiceImport.DatabasePath))
        {
            TableRow? table = store.GetTable("dddddddddddddddddddddddddddddddd");
            Check(table?.TableKind == "practice" && table.Ranked == false, "Practice table classified as ranked");
            Check(store.ListSeats(table!.TableId).Count(s => s.OccupantKind == "bot") == 2, "Practice bots missing");
        }

        string rooms = Path.Combine(root, "rooms");
        WriteFriendRoomFixture(rooms);
        PreviewReport roomPreview = MigrationEngine.Preview(rooms, Path.Combine(root, "work-rooms"));
        Check(roomPreview.RoomCount == 1 && !roomPreview.SwitchAllowed, "Leftover friend room must block switch");
        Check(roomPreview.TableClassifications.Any(c => c.Contains("legacy_room", StringComparison.Ordinal)), "Friend room not classified");
        Pass("unfinished ranked, practice and friend-room tables");
    }

    private static void RealSamplesArePreviewedFromCopies()
    {
        string repo = FindRepo();
        string root = NewRoot("real");
        string[] samples =
        [
            Path.Combine(repo, ".local-tests", "b03", "data"),
            Path.Combine(repo, ".local-tests", "b03-integrator", "data"),
            Path.Combine(repo, "build", "Tenhou.Server", "data")
        ];
        int found = 0;
        foreach (string sample in samples)
        {
            if (!File.Exists(Path.Combine(sample, "state.json"))) continue;
            found++;
            Dictionary<string, string> before = HashTree(sample);
            string copy = Path.Combine(root, "copy-" + found);
            CopyTree(sample, copy);
            PreviewReport preview = MigrationEngine.Preview(copy, Path.Combine(root, "work-" + found));
            Check(preview.EventLineCount > 0, "Real sample events missing: " + sample);
            Check(preview.EventsConclusion.Contains("不能重建牌局", StringComparison.Ordinal), "Real sample log conclusion");
            Check(HashesEqual(before, HashTree(sample)), "Preview touched real sample " + sample);
            if (preview.RoomCount > 0)
                Check(!preview.SwitchAllowed, "Leftover rooms in real sample must block switch");
            if (preview.LiveTableCount > 0)
                Check(preview.UnsupportedActiveTables.Count > 0 || preview.SwitchAllowed,
                    "Live tables must be classified");
            ImportResult imported = MigrationEngine.Import(copy, Path.Combine(root, "import-work-" + found), Path.Combine(root, "out-" + found));
            Check(HashesEqual(before, HashTree(sample)), "Import touched real sample " + sample);
            Check(File.Exists(imported.DatabasePath), "Real sample import produced no database");
            if (!preview.SwitchAllowed) Check(!imported.SwitchAllowed, "Blocked sample imported as switchable");
        }
        Check(found >= 1, "No real state.json sample was found");
        Pass("real samples previewed and imported from copies");
    }

    private static void ExistingDatabaseIsNotOverwritten()
    {
        string root = NewRoot("no-overwrite");
        string source = Path.Combine(root, "source");
        WriteSwitchableFixture(source);
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(output);
        string existing = Path.Combine(output, "tenhou.sqlite");
        File.WriteAllText(existing, "user-database");
        string before = HashFile(existing);
        bool threw = false;
        try { MigrationEngine.Import(source, Path.Combine(root, "work"), output); }
        catch (InvalidOperationException) { threw = true; }
        Check(threw, "Existing database was not refused");
        Check(HashFile(existing) == before && File.ReadAllText(existing) == "user-database", "Existing database was overwritten");
        Pass("existing database is not overwritten");
    }

    private static void RollbackDrillRestoresCopy()
    {
        string root = NewRoot("rollback");
        string source = Path.Combine(root, "source");
        WriteSwitchableFixture(source);
        Dictionary<string, string> before = HashTree(source);
        RollbackResult rollback = MigrationEngine.RollbackDrill(source, Path.Combine(root, "work"));
        Check(rollback.SourceUnchanged && rollback.CopyRestored, "Rollback drill did not restore the copy");
        Check(HashesEqual(before, HashTree(source)), "Rollback drill mutated source");
        Check(!Directory.Exists(rollback.ImportOutput), "Rollback left imported output");
        Pass("rollback drill on a copy");
    }

    private static void WriteSwitchableFixture(string directory)
    {
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(Path.Combine(directory, "games"));
        string salt = new string('a', 64);
        string hash = new string('b', 64);
        var state = new
        {
            version = 1,
            accounts = new object[]
            {
                Account("alice_one", "同名", salt, hash, 1, 1),
                Account("bob_two", "同名", salt, hash, 1, 1)
            },
            sessions = new object[]
            {
                Session("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "同名", "11" + new string('1', 62), "alice_one", "", 0),
                Session("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "同名", "22" + new string('2', 62), "bob_two", "", 0),
                Session("cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc", "玩家甲", "33" + new string('3', 62), "", "", 0)
            },
            rooms = Array.Empty<object>(),
            tables = Array.Empty<object>()
        };
        File.WriteAllText(Path.Combine(directory, "state.json"), JsonSerializer.Serialize(state, Json));
        File.WriteAllText(Path.Combine(directory, "events.jsonl"),
            "{\"time\":\"2026-12-24T00:00:00Z\",\"category\":\"ready\",\"count\":0}\n{\"time\":\"2026-12-24T00:01:00Z\",\"category\":\"table_complete\",\"count\":3}\n");
        var archive = Table("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true, true, "L0000", 9,
            ["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
             "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
             "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"]);
        File.WriteAllText(Path.Combine(directory, "game-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.json"), JsonSerializer.Serialize(archive, Json));
        File.WriteAllText(Path.Combine(directory, "games", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.xml"),
            "<mjloggm ver=\"2.3\">\n<UN n0=\"%E5%90%8C%E5%90%8D\" n1=\"%E5%90%8C%E5%90%8D\" n2=\"%E7%8E%A9%E5%AE%B6%E7%94%B2\" n3=\"\" />\n<AGARI owari=\"350,10.0,250,0.0,150,-10.0,0,0\" />\n</mjloggm>\n");
    }

    private static void WriteUnfinishedRankedFixture(string directory)
    {
        Directory.CreateDirectory(directory);
        var tokens = new[]
        {
            "1111111111111111111111111111111111111111111111111111111111111111",
            "2222222222222222222222222222222222222222222222222222222222222222",
            "3333333333333333333333333333333333333333333333333333333333333333"
        };
        var state = new
        {
            version = 1,
            accounts = Array.Empty<object>(),
            sessions = new object[]
            {
                Session(tokens[0], "东", "11" + new string('a', 62), "", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", 0),
                Session(tokens[1], "南", "22" + new string('b', 62), "", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", 0),
                Session(tokens[2], "西", "33" + new string('c', 62), "", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", 0)
            },
            rooms = Array.Empty<object>(),
            tables = new object[]
            {
                Table("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", false, true, "L0000", 9, tokens)
            }
        };
        File.WriteAllText(Path.Combine(directory, "state.json"), JsonSerializer.Serialize(state, Json));
        File.WriteAllText(Path.Combine(directory, "events.jsonl"), "{\"time\":\"2026-12-24T00:00:00Z\",\"category\":\"table_created\",\"count\":3}\n");
    }

    private static void WriteUnfinishedPracticeFixture(string directory)
    {
        Directory.CreateDirectory(directory);
        string token = "4444444444444444444444444444444444444444444444444444444444444444";
        var state = new
        {
            version = 1,
            accounts = Array.Empty<object>(),
            sessions = new object[]
            {
                Session(token, "NoName", "44" + new string('d', 62), "", "dddddddddddddddddddddddddddddddd", 0)
            },
            rooms = Array.Empty<object>(),
            tables = new object[]
            {
                Table("dddddddddddddddddddddddddddddddd", false, false, "", 0, [token])
            }
        };
        File.WriteAllText(Path.Combine(directory, "state.json"), JsonSerializer.Serialize(state, Json));
    }

    private static void WriteFriendRoomFixture(string directory)
    {
        Directory.CreateDirectory(directory);
        string token = "5555555555555555555555555555555555555555555555555555555555555555";
        var state = new
        {
            version = 1,
            accounts = Array.Empty<object>(),
            sessions = new object[]
            {
                Session(token, "房主", "55" + new string('e', 62), "", "", 6135)
            },
            rooms = new object[]
            {
                new { fullTable = true, number = 6135, owner = token, rule = "riichi", options = new Dictionary<string, string> { ["match_type"] = "standard3" }, revision = 1 }
            },
            tables = Array.Empty<object>()
        };
        File.WriteAllText(Path.Combine(directory, "state.json"), JsonSerializer.Serialize(state, Json));
    }

    private static object Account(string id, string nickname, string salt, string hash, int played, int games) => new
    {
        id, nickname, salt, passwordHash = hash, played, membershipUntil = (string?)null,
        ranks = new object[]
        {
            new { level = 0, points = 0, games = 0, rating = 1500.0, places = new[] { 0, 0, 0, 0 } },
            new { level = 1, points = 10, games, rating = 1510.0, places = new[] { 1, 0, 0, 0 } }
        }
    };

    private static object Session(string token, string guestName, string resume, string account, string table, int room) => new
    {
        token, guestName, resumeTokenHash = resume, practicePanel = false, account, gender = "M", table, room,
        originLobby = "L0000", contestEntries = new Dictionary<string, string>(), lastRequest = 0, requestText = "", requestReply = ""
    };

    private static object Table(string id, bool settled, bool ranked, string originLobby, int reservationType, string[] humans) => new
    {
        ruleVersion = 1, id, rule = "riichi",
        options = new Dictionary<string, string> { ["rule"] = "riichi", ["match_type"] = "standard3", ["length"] = "east" },
        humans,
        commands = new object[] { new { kind = "start", seat = 0, action = (object?)null, wall = new[] { 1, 2, 3, 4 } } },
        stage = "play", structuredRiichi = false, ranked, originLobby, reservationType, settled,
        reserve = new[] { 20000, 20000, 20000, 20000 }, remaining = new[] { -1, -1, -1, -1 }, elapsed = new[] { 0, 0, 0, 0 },
        voteRevision = 0, voteUntil = 0, votes = new[] { -1, -1, -1, -1 }
    };

    private static string NewRoot(string label)
    {
        string directory = Path.Combine(FindRepo(), ".local-tests", "d02-" + label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string FindRepo()
    {
        string? current = Directory.GetCurrentDirectory();
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current, "REGRESSION_PLAN.md"))) return current;
            current = Directory.GetParent(current)?.FullName;
        }
        current = AppContext.BaseDirectory;
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current, "REGRESSION_PLAN.md"))) return current;
            current = Directory.GetParent(current)?.FullName;
        }
        throw new InvalidOperationException("Repository root not found");
    }

    private static Dictionary<string, string> HashTree(string directory)
    {
        Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path) is "server.lock") continue;
            hashes[Path.GetRelativePath(directory, path).Replace('\\', '/')] = HashFile(path);
        }
        return hashes;
    }

    private static string HashFile(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool HashesEqual(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count) return false;
        foreach ((string key, string value) in left)
            if (!right.TryGetValue(key, out string? other) || value != other) return false;
        return true;
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        foreach (string path in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path) is "server.lock") continue;
            string target = Path.Combine(destination, Path.GetRelativePath(source, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using FileStream output = new(target, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Pass(string name)
    {
        ++passed;
        Console.WriteLine("PASS " + name);
    }
}
