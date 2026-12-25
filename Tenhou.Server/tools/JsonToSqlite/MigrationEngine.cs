using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using Microsoft.Data.Sqlite;
using Tenhou.Server.Application;
using Tenhou.Server.Infrastructure;

namespace Tenhou.Server.Migration;

public sealed class PreviewReport
{
    public required string SourceDirectory { get; init; }
    public required string CopyDirectory { get; init; }
    public int AccountCount { get; init; }
    public int SessionCount { get; init; }
    public int RoomCount { get; init; }
    public int LiveTableCount { get; init; }
    public int ArchiveTableCount { get; init; }
    public int PaifuCount { get; init; }
    public int EventLineCount { get; init; }
    public required IReadOnlyList<string> EventCategories { get; init; }
    public required string EventsConclusion { get; init; }
    public required IReadOnlyList<string> KeyConflicts { get; init; }
    public required IReadOnlyList<string> LostReferences { get; init; }
    public required IReadOnlyList<string> CredentialActions { get; init; }
    public required IReadOnlyList<string> UnsupportedActiveTables { get; init; }
    public required IReadOnlyList<string> TableClassifications { get; init; }
    public required IReadOnlyList<string> SwitchBlockers { get; init; }
    public required IReadOnlyList<string> OperatorSteps { get; init; }
    public bool SwitchAllowed { get; init; }
    public required IReadOnlyDictionary<string, string> SourceHashes { get; init; }
}

public sealed class ImportResult
{
    public required PreviewReport Preview { get; init; }
    public required string OutputDirectory { get; init; }
    public required string DatabasePath { get; init; }
    public bool Repeated { get; init; }
    public bool SwitchAllowed { get; init; }
    public required IReadOnlyList<string> Reconciliation { get; init; }
}

public sealed class RollbackResult
{
    public required string OriginalCopy { get; init; }
    public required string ImportOutput { get; init; }
    public required IReadOnlyDictionary<string, string> HashesBefore { get; init; }
    public required IReadOnlyDictionary<string, string> HashesAfterRollback { get; init; }
    public bool SourceUnchanged { get; init; }
    public bool CopyRestored { get; init; }
}

public static class MigrationEngine
{
    public const int ExitSwitchAllowed = 0;
    public const int ExitFailed = 1;
    public const int ExitSwitchBlocked = 2;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static readonly JsonSerializerOptions ReportJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private static readonly Regex Owari = new("owari=\"([^\"]+)\"", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static int RunCli(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  preview --source DIR --work DIR");
            Console.WriteLine("  import --source DIR --work DIR --output DIR [--fail-after STAGE]");
            Console.WriteLine("  rollback-drill --source DIR --work DIR");
            Console.WriteLine("Input is copied read-only. Output must be a new directory. Existing databases are never overwritten.");
            return args.Length == 0 ? ExitFailed : ExitSwitchAllowed;
        }

        string command = args[0];
        Dictionary<string, string> options = ParseOptions(args.Skip(1).ToArray());
        string source = Require(options, "source");
        string work = Require(options, "work");
        if (command == "preview")
        {
            PreviewReport preview = Preview(source, work);
            WriteReport(Path.Combine(work, "preview.json"), preview);
            PrintPreview(preview);
            return preview.SwitchAllowed ? ExitSwitchAllowed : ExitSwitchBlocked;
        }
        if (command == "import")
        {
            string output = Require(options, "output");
            options.TryGetValue("fail-after", out string? failAfter);
            ImportResult imported = Import(source, work, output, failAfter);
            WriteReport(Path.Combine(work, "import.json"), imported);
            PrintPreview(imported.Preview);
            Console.WriteLine("repeated=" + imported.Repeated);
            Console.WriteLine("database=" + imported.DatabasePath);
            foreach (string line in imported.Reconciliation) Console.WriteLine(line);
            return imported.SwitchAllowed ? ExitSwitchAllowed : ExitSwitchBlocked;
        }
        if (command == "rollback-drill")
        {
            RollbackResult rollback = RollbackDrill(source, work);
            WriteReport(Path.Combine(work, "rollback.json"), rollback);
            Console.WriteLine("sourceUnchanged=" + rollback.SourceUnchanged);
            Console.WriteLine("copyRestored=" + rollback.CopyRestored);
            return rollback.SourceUnchanged && rollback.CopyRestored ? ExitSwitchAllowed : ExitFailed;
        }
        throw new ArgumentException("Unknown command: " + command);
    }

    public static PreviewReport Preview(string sourceDirectory, string workDirectory)
    {
        string source = PrepareSource(sourceDirectory);
        string work = PrepareWork(workDirectory);
        Dictionary<string, string> before = HashTree(source);
        string copy = Path.Combine(work, "source-copy");
        CopyTree(source, copy);
        Dictionary<string, string> after = HashTree(source);
        EnsureSameHashes(before, after, "Source files changed while copying");
        Snapshot snapshot = ReadSnapshot(copy);
        PreviewReport report = Analyze(source, copy, snapshot, before);
        EnsureSameHashes(before, HashTree(source), "Source files changed during preview");
        return report;
    }

    public static ImportResult Import(string sourceDirectory, string workDirectory, string outputDirectory, string? failAfter = null)
    {
        string source = PrepareSource(sourceDirectory);
        string work = PrepareWork(workDirectory);
        string output = Path.GetFullPath(outputDirectory);
        GuardOutput(source, work, output);

        Dictionary<string, string> before = HashTree(source);
        PreviewReport preview = Preview(source, work);
        string databasePath = Path.Combine(output, "tenhou.sqlite");
        string manifestPath = Path.Combine(output, "import-manifest.json");

        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        {
            if (!File.Exists(manifestPath) || !File.Exists(databasePath))
                throw new InvalidOperationException("Refusing to overwrite an existing output directory");
            ImportManifest existing = JsonSerializer.Deserialize<ImportManifest>(File.ReadAllText(manifestPath), ReportJson)
                ?? throw new InvalidDataException("Empty import manifest");
            if (!HashesEqual(existing.SourceHashes, before))
                throw new InvalidOperationException("Existing import output belongs to a different source snapshot; refusing to overwrite");
            List<string> repeated = Reconcile(preview, ReadSnapshot(preview.CopyDirectory), databasePath, output);
            EnsureSameHashes(before, HashTree(source), "Source files changed during repeated import");
            return new ImportResult
            {
                Preview = preview,
                OutputDirectory = output,
                DatabasePath = databasePath,
                Repeated = true,
                SwitchAllowed = preview.SwitchAllowed && repeated.All(line => line.StartsWith("ok:", StringComparison.Ordinal)),
                Reconciliation = repeated
            };
        }

        if (preview.LostReferences.Count > 0 || preview.KeyConflicts.Count > 0
            || preview.SwitchBlockers.Any(item => item.StartsWith("corrupt:", StringComparison.Ordinal)))
            throw new InvalidDataException("Import refused: " + string.Join("; ", preview.KeyConflicts.Concat(preview.LostReferences).Concat(preview.SwitchBlockers)));

        bool createdOutput = !Directory.Exists(output);
        Directory.CreateDirectory(output);
        try
        {
            Snapshot snapshot = ReadSnapshot(preview.CopyDirectory);
            WriteDatabase(snapshot, preview, databasePath, output, failAfter);
            List<string> reconciliation = Reconcile(preview, snapshot, databasePath, output);
            if (reconciliation.Any(line => line.StartsWith("fail:", StringComparison.Ordinal)))
                throw new InvalidDataException("Reconciliation failed: " + string.Join("; ", reconciliation.Where(line => line.StartsWith("fail:", StringComparison.Ordinal))));
            ImportManifest manifest = new()
            {
                SourceHashes = before,
                SwitchAllowed = preview.SwitchAllowed,
                ImportedAtMs = SqliteStore.NowMs()
            };
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, ReportJson));
            File.WriteAllText(Path.Combine(output, "preview.json"), JsonSerializer.Serialize(preview, ReportJson));
            EnsureSameHashes(before, HashTree(source), "Source files changed during import");
            return new ImportResult
            {
                Preview = preview,
                OutputDirectory = output,
                DatabasePath = databasePath,
                Repeated = false,
                SwitchAllowed = preview.SwitchAllowed,
                Reconciliation = reconciliation
            };
        }
        catch
        {
            ReleaseSqlite();
            TryDelete(databasePath);
            TryDelete(databasePath + ".lock");
            TryDelete(databasePath + "-wal");
            TryDelete(databasePath + "-shm");
            if (createdOutput && Directory.Exists(output))
            {
                try { Directory.Delete(output, true); } catch (IOException) { }
            }
            throw;
        }
    }

    public static RollbackResult RollbackDrill(string sourceDirectory, string workDirectory)
    {
        string source = PrepareSource(sourceDirectory);
        string work = PrepareWork(workDirectory);
        Dictionary<string, string> before = HashTree(source);
        string originalCopy = Path.Combine(work, "rollback-original");
        CopyTree(source, originalCopy);
        string importOutput = Path.Combine(work, "rollback-output");
        try { Import(originalCopy, Path.Combine(work, "rollback-import-work"), importOutput); }
        catch (InvalidDataException)
        {
            // Corrupt or conflicting copies still participate in the rollback drill:
            // the original directory must remain intact even when import refuses.
        }
        if (Directory.Exists(importOutput)) Directory.Delete(importOutput, true);
        Dictionary<string, string> afterCopy = HashTree(originalCopy);
        Dictionary<string, string> afterSource = HashTree(source);
        return new RollbackResult
        {
            OriginalCopy = originalCopy,
            ImportOutput = importOutput,
            HashesBefore = before,
            HashesAfterRollback = afterCopy,
            SourceUnchanged = HashesEqual(before, afterSource),
            CopyRestored = HashesEqual(HashTree(originalCopy), afterCopy) && HashesEqual(before, afterCopy)
        };
    }

    private static void WriteDatabase(Snapshot snapshot, PreviewReport preview, string databasePath, string output, string? failAfter)
    {
        Dictionary<string, string> playerByLogin = new(StringComparer.Ordinal);
        Dictionary<string, string> playerByToken = new(StringComparer.Ordinal);
        Dictionary<string, string> sessionByPlayer = new(StringComparer.Ordinal);
        Dictionary<string, Session> sessions = snapshot.State.Sessions.ToDictionary(s => s.Token, StringComparer.Ordinal);

        try
        {
        using SqliteStore store = SqliteStore.Open(databasePath);
        store.InTransaction(tx =>
        {
            foreach (Account account in snapshot.State.Accounts)
            {
                Session? session = snapshot.State.Sessions.FirstOrDefault(s => s.Account == account.Id);
                string gender = session?.Gender is "F" ? "F" : "M";
                long? membership = account.MembershipUntil?.ToUnixTimeMilliseconds();
                string playerId = tx.InsertRegisteredPlayer(account.Id, account.Nickname, gender, account.Salt, account.PasswordHash, 210000, membership);
                playerByLogin[account.Id] = playerId;
                tx.UpsertStats(StatsRow(playerId, "riichi/4", account.Ranks[0], 1));
                tx.UpsertStats(StatsRow(playerId, "riichi/3", account.Ranks[1], 1));
            }
            if (failAfter == "players") throw new InvalidOperationException("Injected abort after players");

            foreach (Session session in snapshot.State.Sessions)
            {
                string playerId;
                if (session.Account.Length > 0)
                {
                    playerId = playerByLogin[session.Account];
                }
                else
                {
                    playerId = tx.InsertGuestPlayer(session.GuestName, session.Gender is "F" ? "F" : "M", session.Token);
                }
                playerByToken[session.Token] = playerId;
                string sessionId = tx.InsertSession(playerId, string.IsNullOrEmpty(session.OriginLobby) ? "L0000" : session.OriginLobby, session.Token);
                sessionByPlayer[playerId] = sessionId;
            }
            if (failAfter == "sessions") throw new InvalidOperationException("Injected abort after sessions");

            foreach (ImportedTable table in snapshot.Tables)
            {
                int playerCount = PlayerCount(table.Record);
                tx.InsertTable(new TableRow
                {
                    TableId = table.Record.Id,
                    Rule = table.Record.Rule,
                    RuleVersion = table.Record.RuleVersion,
                    OptionsJson = JsonSerializer.Serialize(table.Record.Options, ReportJson),
                    Stage = table.Record.Settled ? "complete" : table.Record.Stage,
                    Ranked = table.Record.Ranked,
                    OriginLobby = table.Record.OriginLobby,
                    ReservationType = table.Record.ReservationType,
                    TableKind = table.Kind,
                    PlayerCount = playerCount,
                    Settled = false
                });
                for (int seat = 0; seat < playerCount; ++seat)
                {
                    if (seat < table.Record.Humans.Count)
                    {
                        string token = table.Record.Humans[seat];
                        Session session = sessions[token];
                        string display = session.Account.Length > 0
                            ? snapshot.State.Accounts.First(a => a.Id == session.Account).Nickname
                            : session.GuestName;
                        tx.InsertSeat(new SeatRow
                        {
                            TableId = table.Record.Id, Seat = seat, PlayerId = playerByToken[token],
                            OccupantKind = "human", DisplayName = display
                        });
                    }
                    else
                    {
                        tx.InsertSeat(new SeatRow
                        {
                            TableId = table.Record.Id, Seat = seat, PlayerId = null,
                            OccupantKind = "bot", DisplayName = "人机" + (seat + 1)
                        });
                    }
                }
                for (int seq = 0; seq < table.Record.Commands.Count; ++seq)
                {
                    MatchCommand command = table.Record.Commands[seq];
                    tx.AppendEvent(new TableEventRow
                    {
                        TableId = table.Record.Id,
                        Seq = seq,
                        Kind = command.Kind,
                        Seat = command.Kind == "action" ? command.Seat : null,
                        ActionKind = command.Action?.Kind,
                        ActionTilesJson = command.Action is null ? null : JsonSerializer.Serialize(command.Action.Tiles, ReportJson),
                        WallJson = command.Wall is null ? null : JsonSerializer.Serialize(command.Wall, ReportJson)
                    });
                }
                tx.UpsertCheckpoint(new CheckpointRow
                {
                    TableId = table.Record.Id,
                    CommandSeq = table.Record.Commands.Count - 1,
                    Stage = table.Record.Settled ? "complete" : table.Record.Stage,
                    RemainingJson = JsonSerializer.Serialize(table.Record.Remaining, ReportJson),
                    ElapsedJson = JsonSerializer.Serialize(table.Record.Elapsed, ReportJson),
                    ReserveJson = JsonSerializer.Serialize(table.Record.Reserve, ReportJson)
                });
            }
            if (failAfter == "tables") throw new InvalidOperationException("Injected abort after tables");

            foreach (Session session in snapshot.State.Sessions)
            {
                if (session.ResumeTokenHash.Length == 0) continue;
                string playerId = playerByToken[session.Token];
                string? tableId = null;
                int? seat = null;
                if (session.Table.Length > 0)
                {
                    ImportedTable? live = snapshot.Tables.FirstOrDefault(t => t.Record.Id == session.Table && !t.Record.Settled);
                    if (live is not null)
                    {
                        int index = live.Record.Humans.IndexOf(session.Token);
                        if (index >= 0) { tableId = live.Record.Id; seat = index; }
                    }
                }
                tx.BindRecovery(playerId, sessionByPlayer[playerId], session.ResumeTokenHash, tableId, seat, null);
            }

            foreach (ImportedTable table in snapshot.Tables.Where(t => t.Record.Settled))
            {
                PaifuFile paifu = snapshot.Paifu[table.Record.Id];
                string relative = "games/" + table.Record.Id + paifu.Extension;
                string destination = Path.Combine(output, "games", table.Record.Id + paifu.Extension);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(paifu.Path, destination, overwrite: false);
                int[] scores = paifu.Scores;
                int[] places = Places(scores, PlayerCount(table.Record));
                List<ResultRow> results = [];
                for (int seat = 0; seat < PlayerCount(table.Record); ++seat)
                {
                    string? playerId = seat < table.Record.Humans.Count ? playerByToken[table.Record.Humans[seat]] : null;
                    results.Add(new ResultRow
                    {
                        TableId = table.Record.Id, Seat = seat, PlayerId = playerId,
                        Place = places[seat], Score = scores[seat]
                    });
                }
                List<PlayerStatsRow> stats = [];
                foreach (Account account in snapshot.State.Accounts)
                {
                    string playerId = playerByLogin[account.Id];
                    stats.Add(tx.GetStats(playerId, "riichi/4") ?? StatsRow(playerId, "riichi/4", account.Ranks[0], 1));
                    stats.Add(tx.GetStats(playerId, "riichi/3") ?? StatsRow(playerId, "riichi/3", account.Ranks[1], 1));
                }
                tx.CommitSettlement(table.Record.Id, results, stats, new PaifuIndexRow
                {
                    TableId = table.Record.Id,
                    Format = paifu.Extension == ".json" ? "json" : "xml",
                    RelativePath = relative,
                    Sha256 = paifu.Sha256,
                    ByteLength = paifu.ByteLength
                });
            }
        });
        }
        finally { ReleaseSqlite(); }
        _ = preview;
    }

    private static void ReleaseSqlite()
    {
        SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SqliteConnection.ClearAllPools();
    }

    private static List<string> Reconcile(PreviewReport preview, Snapshot snapshot, string databasePath, string output)
    {
        List<string> lines = [];
        using SqliteStore store = SqliteStore.Open(databasePath);
        StoreSnapshot counts = store.Snapshot();
        int expectedPlayers = snapshot.State.Accounts.Count + snapshot.State.Sessions.Count(s => s.Account.Length == 0);
        Check(lines, counts.RowCounts["players"] == expectedPlayers, "players " + counts.RowCounts["players"] + "/" + expectedPlayers);
        Check(lines, counts.RowCounts["tables"] == snapshot.Tables.Count, "tables " + counts.RowCounts["tables"] + "/" + snapshot.Tables.Count);

        foreach (Account account in snapshot.State.Accounts)
        {
            PlayerRow? player = store.FindByLoginId(account.Id);
            if (player is null) { lines.Add("fail: missing login " + account.Id); continue; }
            Check(lines, player.PublicName == account.Nickname, "name " + account.Id);
            Check(lines, player.Played == account.Played, "played " + account.Id + " " + player.Played + "/" + account.Played);
            CredentialRow? credential = store.GetCredential(player.PlayerId);
            Check(lines, credential is not null && credential.SaltHex == account.Salt && credential.HashHex == account.PasswordHash
                && credential.Iterations == 210000, "credential " + account.Id);
            PlayerStatsRow? four = store.GetStats(player.PlayerId, "riichi/4");
            PlayerStatsRow? three = store.GetStats(player.PlayerId, "riichi/3");
            Check(lines, StatsMatch(four, account.Ranks[0]) && StatsMatch(three, account.Ranks[1]), "stats " + account.Id);
        }

        foreach (Session session in snapshot.State.Sessions)
        {
            PlayerRow? player = session.Account.Length > 0
                ? store.FindByLoginId(session.Account)
                : store.GetIdentity("guest", session.Token) is IdentityRow identity ? store.GetPlayer(identity.PlayerId) : null;
            if (player is null) { lines.Add("fail: missing session player"); continue; }
            SessionRow? stored = store.GetSessionByPlayer(player.PlayerId);
            Check(lines, stored?.SourceToken == session.Token, "source_token");
            if (session.ResumeTokenHash.Length > 0)
            {
                RecoveryLinkRow? recovery = store.GetRecoveryByHash(session.ResumeTokenHash);
                Check(lines, recovery is not null && recovery.PlayerId == player.PlayerId, "recovery hash");
                if (session.Table.Length > 0)
                {
                    ImportedTable? live = snapshot.Tables.FirstOrDefault(t => t.Record.Id == session.Table && !t.Record.Settled);
                    if (live is not null)
                    {
                        int seat = live.Record.Humans.IndexOf(session.Token);
                        Check(lines, recovery?.TableId == session.Table && recovery.Seat == seat, "recovery seat " + session.Table);
                        IReadOnlyList<SeatRow> seats = store.ListSeats(session.Table);
                        Check(lines, seat >= 0 && seats.Any(s => s.Seat == seat && s.PlayerId == player.PlayerId), "seat bind " + session.Table);
                    }
                }
            }
        }

        foreach (ImportedTable table in snapshot.Tables)
        {
            TableRow? stored = store.GetTable(table.Record.Id);
            Check(lines, stored is not null && stored.TableKind == table.Kind, "kind " + table.Record.Id + " " + table.Kind);
            Check(lines, stored is not null && stored.Ranked == table.Record.Ranked, "ranked flag " + table.Record.Id);
            Check(lines, store.ListEvents(table.Record.Id).Count == table.Record.Commands.Count, "events " + table.Record.Id);
            if (table.Record.Settled)
            {
                PaifuIndexRow? paifu = store.GetPaifu(table.Record.Id);
                PaifuFile source = snapshot.Paifu[table.Record.Id];
                string copied = Path.Combine(output, paifu?.RelativePath ?? "");
                Check(lines, paifu is not null && paifu.Sha256 == source.Sha256 && File.Exists(copied)
                    && HashFile(copied) == source.Sha256, "paifu " + table.Record.Id);
                Check(lines, stored?.Settled == true && store.ListResults(table.Record.Id).Count == PlayerCount(table.Record),
                    "results " + table.Record.Id);
            }
        }

        foreach (string conflict in preview.KeyConflicts) lines.Add("fail: leftover conflict " + conflict);
        SqliteConnection.ClearAllPools();
        return lines;
    }

    private static PreviewReport Analyze(string source, string copy, Snapshot snapshot, Dictionary<string, string> hashes)
    {
        List<string> conflicts = [];
        List<string> lost = [];
        List<string> credentials = [];
        List<string> unsupported = [];
        List<string> classifications = [];
        List<string> blockers = [];
        List<string> steps = [];

        if (snapshot.CorruptReason is string corrupt)
        {
            blockers.Add("corrupt: " + corrupt);
            steps.Add("保留原目录，修复或替换损坏的 state.json 后再预演。不要覆盖现有库。");
            return Finish(source, copy, snapshot, hashes, conflicts, lost, credentials, unsupported, classifications, blockers, steps);
        }

        HashSet<string> loginIds = new(StringComparer.Ordinal);
        foreach (Account account in snapshot.State.Accounts)
        {
            if (!loginIds.Add(account.Id)) conflicts.Add("duplicate login id " + account.Id);
            if (account.Ranks.Length != 2) lost.Add("account ranks missing for " + account.Id);
            if (EquivalentCredential(account)) credentials.Add("equivalent: login " + account.Id + " pbkdf2-sha256/210000");
            else
            {
                credentials.Add("reissue: login " + account.Id + " salt/hash cannot be copied equivalently");
                blockers.Add("credential: login " + account.Id + " requires reissue");
                steps.Add("为登录 " + account.Id + " 重新发证后再切换；旧哈希无法验证时不得假装迁移成功。");
            }
        }

        HashSet<string> tokens = new(StringComparer.Ordinal);
        HashSet<string> resume = new(StringComparer.Ordinal);
        Dictionary<string, int> sessionsPerAccount = new(StringComparer.Ordinal);
        foreach (Session session in snapshot.State.Sessions)
        {
            if (!tokens.Add(session.Token)) conflicts.Add("duplicate session token");
            if (session.ResumeTokenHash.Length > 0 && !resume.Add(session.ResumeTokenHash))
                conflicts.Add("duplicate resume token hash");
            if (session.Account.Length > 0)
            {
                if (!loginIds.Contains(session.Account)) lost.Add("session references missing account " + session.Account);
                sessionsPerAccount[session.Account] = sessionsPerAccount.GetValueOrDefault(session.Account) + 1;
            }
            if (session.Table.Length > 0 && snapshot.Tables.All(t => t.Record.Id != session.Table)
                && snapshot.State.Tables.All(t => t.Id != session.Table))
                lost.Add("session table missing " + session.Table);
            if (session.Room != 0 && snapshot.State.Rooms.All(r => r.Number != session.Room))
                lost.Add("session room missing " + session.Room);
            if (session.ResumeTokenHash.Length == 0)
            {
                credentials.Add("reissue: session recovery hash missing");
                blockers.Add("credential: empty resume hash");
            }
            else credentials.Add("equivalent: resume hash kept for source token");
        }
        foreach ((string account, int count) in sessionsPerAccount)
            if (count > 1) conflicts.Add("account " + account + " has " + count + " sessions");

        foreach (Room room in snapshot.State.Rooms)
        {
            if (!tokens.Contains(room.Owner)) lost.Add("room owner missing " + room.Number);
            blockers.Add("legacy_room: room " + room.Number + " remains");
            classifications.Add("room " + room.Number + " -> retired legacy_room, not imported as ranked");
            steps.Add("解散或归档好友房 " + room.Number + "，或保留原目录等待处理。不得把好友房标成段位局。");
        }

        Dictionary<string, Session> sessions = snapshot.State.Sessions.GroupBy(s => s.Token).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (ImportedTable table in snapshot.Tables)
        {
            classifications.Add(table.Record.Id + " -> " + table.Kind + (table.Record.Settled ? " settled" : " active")
                + " rankedFlag=" + table.Record.Ranked);
            foreach (string token in table.Record.Humans)
            {
                if (!sessions.ContainsKey(token)) lost.Add("table " + table.Record.Id + " missing human session");
            }
            if (table.Record.Settled)
            {
                if (!snapshot.Paifu.ContainsKey(table.Record.Id))
                {
                    lost.Add("settled table " + table.Record.Id + " missing paifu");
                    blockers.Add("paifu: settled table " + table.Record.Id + " has no replay file");
                    steps.Add("补齐牌谱 games/" + table.Record.Id + " 后再导入。日志 events.jsonl 不能重建牌谱。");
                }
                else if (snapshot.Paifu[table.Record.Id].Scores.Length == 0)
                {
                    blockers.Add("paifu: settled table " + table.Record.Id + " has no final scores");
                    steps.Add("牌谱缺少终局分数，无法对账 results。保留原目录。");
                }
            }
            else
            {
                bool restorable = table.Record.Humans.Count > 0 && table.Record.Humans.All(sessions.ContainsKey)
                    && table.Record.Commands.Count > 0;
                if (table.Kind != "ranked" || !table.Record.Ranked || table.Record.OriginLobby != "L0000")
                {
                    unsupported.Add(table.Record.Id + " kind=" + table.Kind + " stage=" + table.Record.Stage);
                    blockers.Add("active_table: " + table.Record.Id + " is " + table.Kind + ", not an L0000 ranked table");
                    steps.Add("未完成的" + KindLabel(table.Kind) + " " + table.Record.Id + " 须先结清，或保留原目录。不得标成段位局。");
                }
                else if (!restorable)
                {
                    unsupported.Add(table.Record.Id + " unrestorable ranked table");
                    blockers.Add("active_table: " + table.Record.Id + " cannot restore seats or commands");
                    steps.Add("段位桌 " + table.Record.Id + " 缺少座位或命令，切换前结清或保留原库。");
                }
            }
        }

        foreach (string lostRef in lost) blockers.Add("lost_ref: " + lostRef);
        foreach (string conflict in conflicts) blockers.Add("conflict: " + conflict);

        if (snapshot.EventLines.Count > 0)
        {
            // Runtime log only.
        }

        steps.Add("切换前停写旧 JsonStore，保留原目录备份。回滚时恢复该备份，不覆盖用户现有数据库。");
        return Finish(source, copy, snapshot, hashes, conflicts, lost, credentials, unsupported, classifications, blockers, steps);
    }

    private static PreviewReport Finish(string source, string copy, Snapshot snapshot, Dictionary<string, string> hashes,
        List<string> conflicts, List<string> lost, List<string> credentials, List<string> unsupported,
        List<string> classifications, List<string> blockers, List<string> steps)
    {
        List<string> categories = snapshot.EventLines
            .Select(line => line.Category)
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        return new PreviewReport
        {
            SourceDirectory = source,
            CopyDirectory = copy,
            AccountCount = snapshot.State.Accounts.Count,
            SessionCount = snapshot.State.Sessions.Count,
            RoomCount = snapshot.State.Rooms.Count,
            LiveTableCount = snapshot.State.Tables.Count,
            ArchiveTableCount = snapshot.Tables.Count(t => snapshot.State.Tables.All(live => live.Id != t.Record.Id)),
            PaifuCount = snapshot.Paifu.Count,
            EventLineCount = snapshot.EventLines.Count,
            EventCategories = categories,
            EventsConclusion = "events.jsonl 只有 time/category/count，没有桌号、座位、牌山或命令，不能重建牌局。",
            KeyConflicts = conflicts,
            LostReferences = lost,
            CredentialActions = credentials.Distinct(StringComparer.Ordinal).ToList(),
            UnsupportedActiveTables = unsupported,
            TableClassifications = classifications,
            SwitchBlockers = blockers.Distinct(StringComparer.Ordinal).ToList(),
            OperatorSteps = steps.Distinct(StringComparer.Ordinal).ToList(),
            SwitchAllowed = blockers.Count == 0 && snapshot.CorruptReason is null,
            SourceHashes = hashes
        };
    }

    private static Snapshot ReadSnapshot(string directory)
    {
        Snapshot snapshot = new() { Directory = directory };
        string statePath = Path.Combine(directory, "state.json");
        if (!File.Exists(statePath))
        {
            snapshot.CorruptReason = "missing state.json";
            return snapshot;
        }
        try
        {
            snapshot.State = JsonSerializer.Deserialize<ServerState>(ReadShared(statePath), Json)
                ?? throw new InvalidDataException("Empty state");
            if (snapshot.State.Version != 1) throw new InvalidDataException("Unsupported state version");
        }
        catch (Exception error)
        {
            snapshot.CorruptReason = error.GetType().Name + ": " + error.Message;
            snapshot.State = new ServerState();
            return snapshot;
        }

        string eventsPath = Path.Combine(directory, "events.jsonl");
        if (File.Exists(eventsPath))
        {
            foreach (string line in ReadShared(eventsPath).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    EventLine? parsed = JsonSerializer.Deserialize<EventLine>(line, ReportJson);
                    snapshot.EventLines.Add(parsed ?? new EventLine());
                }
                catch (JsonException)
                {
                    snapshot.EventLines.Add(new EventLine { Category = "unreadable" });
                }
            }
        }

        Dictionary<string, TableRecord> archives = new(StringComparer.Ordinal);
        foreach (string path in Directory.GetFiles(directory, "game-*.json"))
        {
            try
            {
                TableRecord? record = JsonSerializer.Deserialize<TableRecord>(ReadShared(path), Json);
                if (record is null || record.Id.Length == 0) continue;
                archives[record.Id] = record;
            }
            catch (Exception error)
            {
                snapshot.CorruptReason ??= "archive " + Path.GetFileName(path) + " " + error.Message;
            }
        }

        Dictionary<string, TableRecord> live = snapshot.State.Tables.ToDictionary(t => t.Id, StringComparer.Ordinal);
        HashSet<string> ids = new(live.Keys, StringComparer.Ordinal);
        foreach (string id in archives.Keys) ids.Add(id);
        foreach (string id in ids)
        {
            TableRecord record = live.TryGetValue(id, out TableRecord? current) ? current : archives[id];
            if (live.ContainsKey(id) && archives.TryGetValue(id, out TableRecord? archived)
                && archived.Commands.Count > record.Commands.Count)
                record = archived;
            snapshot.Tables.Add(new ImportedTable { Record = record, Kind = Classify(record, snapshot.State) });
        }

        string games = Path.Combine(directory, "games");
        if (Directory.Exists(games))
        {
            foreach (string path in Directory.GetFiles(games))
            {
                string id = Path.GetFileNameWithoutExtension(path);
                string extension = Path.GetExtension(path);
                if (extension is not (".xml" or ".json")) continue;
                byte[] bytes = ReadSharedBytes(path);
                snapshot.Paifu[id] = new PaifuFile
                {
                    Path = path,
                    Extension = extension,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    ByteLength = bytes.LongLength,
                    Scores = ReadScores(bytes, extension)
                };
            }
        }
        return snapshot;
    }

    private static string Classify(TableRecord record, ServerState state)
    {
        if (record.OriginLobby.Length == 9 && record.OriginLobby[0] == 'C' && record.OriginLobby.Skip(1).All(char.IsAsciiDigit))
            return "contest";
        if (record.Rule.StartsWith("sichuan", StringComparison.Ordinal) || record.Rule == "guobiao")
            return "variant";
        if (record.OriginLobby == "L0000")
            return "ranked";
        if (record.OriginLobby.Length > 0)
            return "contest";
        bool roomSeat = record.Humans.Any(token => state.Sessions.Any(s => s.Token == token && s.Room != 0));
        if (roomSeat || record.Ranked)
            return "legacy_room";
        int players = PlayerCount(record);
        return record.Humans.Count < players ? "practice" : "legacy_room";
    }

    private static int PlayerCount(TableRecord record)
    {
        if (record.Rule.StartsWith("sichuan", StringComparison.Ordinal) || record.Rule == "guobiao") return 4;
        return record.Options.GetValueOrDefault("match_type") == "standard3" ? 3 : 4;
    }

    private static int[] ReadScores(byte[] bytes, string extension)
    {
        string text = Encoding.UTF8.GetString(bytes);
        if (extension == ".json")
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                if (document.RootElement.TryGetProperty("scores", out JsonElement scores) && scores.ValueKind == JsonValueKind.Array)
                    return scores.EnumerateArray().Select(v => v.GetInt32()).ToArray();
            }
            catch (JsonException) { return []; }
            return [];
        }
        MatchCollection matches = Owari.Matches(text);
        if (matches.Count == 0) return [];
        string[] fields = matches[^1].Groups[1].Value.Split(',');
        List<int> values = [];
        for (int i = 0; i + 1 < fields.Length; i += 2)
        {
            if (!double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double score)) return [];
            values.Add((int)Math.Round(score * 100));
        }
        return values.ToArray();
    }

    private static int[] Places(int[] scores, int playerCount)
    {
        int[] places = new int[playerCount];
        int[] order = Enumerable.Range(0, playerCount).OrderByDescending(s => s < scores.Length ? scores[s] : 0).ThenBy(s => s).ToArray();
        for (int place = 0; place < order.Length; ++place) places[order[place]] = place;
        return places;
    }

    private static bool EquivalentCredential(Account account) =>
        IsHex(account.Salt, 64) && IsHex(account.PasswordHash, 64);

    private static bool IsHex(string value, int length) =>
        value.Length == length && value.All(char.IsAsciiHexDigit);

    private static PlayerStatsRow StatsRow(string playerId, string category, Rank rank, int ruleVersion) => new()
    {
        PlayerId = playerId, Category = category, RuleVersion = ruleVersion,
        Level = rank.Level, Points = rank.Points, Games = rank.Games, Rating = rank.Rating,
        Places = rank.Places.Length == 4 ? rank.Places : [0, 0, 0, 0]
    };

    private static bool StatsMatch(PlayerStatsRow? row, Rank rank) =>
        row is not null && row.Level == rank.Level && row.Points == rank.Points && row.Games == rank.Games
        && Math.Abs(row.Rating - rank.Rating) < 0.0001 && row.Places.SequenceEqual(rank.Places.Length == 4 ? rank.Places : [0, 0, 0, 0]);

    private static void Check(List<string> lines, bool ok, string label) =>
        lines.Add((ok ? "ok: " : "fail: ") + label);

    private static string KindLabel(string kind) => kind switch
    {
        "legacy_room" => "好友房",
        "practice" => "练习/旧公共桌",
        "contest" => "竞赛/特殊桌",
        "variant" => "变体桌",
        _ => kind
    };

    private static string PrepareSource(string sourceDirectory)
    {
        string source = Path.GetFullPath(sourceDirectory);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("Source directory not found");
        return source;
    }

    private static string PrepareWork(string workDirectory)
    {
        string work = Path.GetFullPath(workDirectory);
        Directory.CreateDirectory(work);
        return work;
    }

    private static void GuardOutput(string source, string work, string output)
    {
        if (IsSameOrChild(output, source) || IsSameOrChild(source, output))
            throw new InvalidOperationException("Output directory must not overlap the source directory");
        string defaultData = Path.GetFullPath(Path.Combine("Tenhou.Server", "data"));
        string buildData = Path.GetFullPath(Path.Combine("build", "Tenhou.Server", "data"));
        if (string.Equals(output, defaultData, StringComparison.OrdinalIgnoreCase)
            || string.Equals(output, buildData, StringComparison.OrdinalIgnoreCase)
            || IsSameOrChild(output, defaultData) || IsSameOrChild(output, buildData))
            throw new InvalidOperationException("Refusing to write a user or build data directory");
        _ = work;
    }

    private static bool IsSameOrChild(string path, string parent)
    {
        string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string root = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> HashTree(string directory)
    {
        Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory)) return hashes;
        foreach (string path in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(path);
            if (name is "server.lock" || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            string relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            hashes[relative] = HashFile(path);
        }
        return hashes;
    }

    private static string HashFile(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void CopyTree(string source, string destination)
    {
        if (Directory.Exists(destination)) Directory.Delete(destination, true);
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        foreach (string path in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(path);
            if (name is "server.lock") continue;
            string target = Path.Combine(destination, Path.GetRelativePath(source, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, ReadSharedBytes(path));
        }
    }

    private static string ReadShared(string path) => Encoding.UTF8.GetString(ReadSharedBytes(path));

    private static byte[] ReadSharedBytes(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using MemoryStream memory = new();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static void EnsureSameHashes(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after, string message)
    {
        if (!HashesEqual(before, after)) throw new InvalidOperationException(message);
    }

    private static bool HashesEqual(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count) return false;
        foreach ((string key, string value) in left)
            if (!right.TryGetValue(key, out string? other) || !string.Equals(value, other, StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; ++i)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                throw new ArgumentException("Expected --name value");
            options[args[i][2..]] = args[++i];
        }
        return options;
    }

    private static string Require(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out string? value) && value.Length > 0 ? value : throw new ArgumentException("Missing --" + name);

    private static void WriteReport(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, ReportJson));

    private static void PrintPreview(PreviewReport preview)
    {
        Console.WriteLine("accounts=" + preview.AccountCount);
        Console.WriteLine("sessions=" + preview.SessionCount);
        Console.WriteLine("rooms=" + preview.RoomCount);
        Console.WriteLine("liveTables=" + preview.LiveTableCount);
        Console.WriteLine("archiveTables=" + preview.ArchiveTableCount);
        Console.WriteLine("paifu=" + preview.PaifuCount);
        Console.WriteLine("eventLines=" + preview.EventLineCount);
        Console.WriteLine("events=" + preview.EventsConclusion);
        Console.WriteLine("conflicts=" + preview.KeyConflicts.Count);
        Console.WriteLine("lostReferences=" + preview.LostReferences.Count);
        Console.WriteLine("unsupportedActive=" + preview.UnsupportedActiveTables.Count);
        Console.WriteLine("switchAllowed=" + preview.SwitchAllowed);
        foreach (string item in preview.TableClassifications) Console.WriteLine("class " + item);
        foreach (string item in preview.CredentialActions) Console.WriteLine("credential " + Redact(item));
        foreach (string item in preview.SwitchBlockers) Console.WriteLine("blocker " + item);
        foreach (string item in preview.OperatorSteps) Console.WriteLine("step " + item);
    }

    private static string Redact(string text) => text;

    private static void TryDelete(string path)
    {
        for (int attempt = 0; attempt < 8; ++attempt)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ReleaseSqlite();
                System.Threading.Thread.Sleep(20 << attempt);
            }
        }
    }

    private static void TryDeleteTree(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }

    private sealed class Snapshot
    {
        public string Directory { get; set; } = "";
        public ServerState State { get; set; } = new();
        public string? CorruptReason { get; set; }
        public List<ImportedTable> Tables { get; } = [];
        public Dictionary<string, PaifuFile> Paifu { get; } = new(StringComparer.Ordinal);
        public List<EventLine> EventLines { get; } = [];
    }

    private sealed class ImportedTable
    {
        public required TableRecord Record { get; init; }
        public required string Kind { get; init; }
    }

    private sealed class PaifuFile
    {
        public required string Path { get; init; }
        public required string Extension { get; init; }
        public required string Sha256 { get; init; }
        public long ByteLength { get; init; }
        public required int[] Scores { get; init; }
    }

    private sealed class EventLine
    {
        public string Category { get; set; } = "";
        public int Count { get; set; }
    }

    private sealed class ImportManifest
    {
        public IReadOnlyDictionary<string, string> SourceHashes { get; set; } = new Dictionary<string, string>();
        public bool SwitchAllowed { get; set; }
        public long ImportedAtMs { get; set; }
    }
}
