using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Tenhou.Server.Infrastructure;

// Single-process SQLite store. Callers supply an explicit database path.
// This type never opens JsonStore directories or user data unless asked.
public sealed class SqliteStore : IDisposable
{
    private readonly SqliteConnection connection;
    private readonly FileStream owner;
    private SqliteTransaction? current;
    private bool disposed;

    public string DatabasePath { get; }
    public int SchemaVersion { get; private set; }

    private SqliteStore(string databasePath, SqliteConnection connection, FileStream owner, int schemaVersion)
    {
        DatabasePath = databasePath;
        this.connection = connection;
        this.owner = owner;
        SchemaVersion = schemaVersion;
    }

    public static SqliteStore Open(string databasePath) => Open(databasePath, SqliteSchema.Migrations);

    public static SqliteStore Open(string databasePath, IReadOnlyList<SqliteMigration> migrations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (migrations.Count == 0) throw new ArgumentException("At least one migration is required");
        string fullPath = Path.GetFullPath(databasePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory)) throw new ArgumentException("Database path must include a directory");
        Directory.CreateDirectory(directory);

        FileStream owner = new(fullPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        bool created = !File.Exists(fullPath);
        string backupPath = fullPath + ".pre-upgrade";
        try
        {
            int existingVersion = created ? 0 : ReadVersionUnlocked(fullPath);
            int targetVersion = migrations[^1].Version;
            if (existingVersion > targetVersion)
                throw new InvalidDataException("Database schema is newer than this server");
            if (existingVersion > 0 && existingVersion < targetVersion)
            {
                CheckpointAndCopy(fullPath, backupPath);
            }

            SqliteConnection connection = OpenConnection(fullPath);
            try
            {
                ApplyPragmas(connection);
                int version = existingVersion;
                if (version < targetVersion)
                {
                    try { version = ApplyMigrations(connection, migrations, version); }
                    catch
                    {
                        connection.Dispose();
                        RestoreBackup(fullPath, backupPath, created);
                        throw;
                    }
                }
                else version = ReadVersion(connection);

                if (File.Exists(backupPath)) File.Delete(backupPath);
                return new SqliteStore(fullPath, connection, owner, version);
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    public void InTransaction(Action<SqliteStore> work) => InTransaction<object?>(store => { work(store); return null; });

    public T InTransaction<T>(Func<SqliteStore, T> work)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (current is not null) throw new InvalidOperationException("Nested transactions are not supported");
        current = connection.BeginTransaction();
        try
        {
            T result = work(this);
            current.Commit();
            return result;
        }
        catch
        {
            try { current.Rollback(); } catch (SqliteException) { }
            throw;
        }
        finally
        {
            current.Dispose();
            current = null;
        }
    }

    public StoreSnapshot Snapshot()
    {
        List<string> tables = [];
        using (SqliteCommand command = CreateCommand("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name"))
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read()) tables.Add(reader.GetString(0));
        Dictionary<string, long> counts = new(StringComparer.Ordinal);
        foreach (string table in tables)
        {
            using SqliteCommand command = CreateCommand("SELECT COUNT(*) FROM \"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"");
            counts[table] = (long)(command.ExecuteScalar() ?? 0L);
        }
        return new StoreSnapshot { SchemaVersion = SchemaVersion, Tables = tables, RowCounts = counts };
    }

    public PlayerRow? GetPlayer(string playerId)
    {
        using SqliteCommand command = CreateCommand("SELECT player_id, kind, public_name, gender, played, membership_until_ms, created_at_ms, updated_at_ms FROM players WHERE player_id = $id");
        command.Parameters.AddWithValue("$id", playerId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadPlayer(reader) : null;
    }

    public PlayerRow? FindByLoginId(string loginId)
    {
        using SqliteCommand command = CreateCommand("""
            SELECT p.player_id, p.kind, p.public_name, p.gender, p.played, p.membership_until_ms, p.created_at_ms, p.updated_at_ms
            FROM identities i JOIN players p ON p.player_id = i.player_id
            WHERE i.kind = 'login' AND i.value = $value
            """);
        command.Parameters.AddWithValue("$value", loginId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadPlayer(reader) : null;
    }

    public IReadOnlyList<PlayerRow> FindByPublicName(string publicName)
    {
        List<PlayerRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT player_id, kind, public_name, gender, played, membership_until_ms, created_at_ms, updated_at_ms FROM players WHERE public_name = $name ORDER BY player_id");
        command.Parameters.AddWithValue("$name", publicName);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(ReadPlayer(reader));
        return rows;
    }

    public IdentityRow? GetIdentity(string kind, string value)
    {
        using SqliteCommand command = CreateCommand("SELECT identity_id, player_id, kind, value FROM identities WHERE kind = $kind AND value = $value");
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$value", value);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new IdentityRow
        {
            IdentityId = reader.GetString(0), PlayerId = reader.GetString(1),
            Kind = reader.GetString(2), Value = reader.GetString(3)
        };
    }

    public CredentialRow? GetCredential(string playerId)
    {
        using SqliteCommand command = CreateCommand("SELECT player_id, algorithm, salt_hex, hash_hex, iterations FROM credentials WHERE player_id = $id");
        command.Parameters.AddWithValue("$id", playerId);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new CredentialRow
        {
            PlayerId = reader.GetString(0), Algorithm = reader.GetString(1), SaltHex = reader.GetString(2),
            HashHex = reader.GetString(3), Iterations = reader.GetInt32(4)
        };
    }

    public SessionRow? GetSessionByPlayer(string playerId)
    {
        using SqliteCommand command = CreateCommand("SELECT session_id, player_id, origin_lobby, source_token, practice_panel, room FROM sessions WHERE player_id = $id");
        command.Parameters.AddWithValue("$id", playerId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadSession(reader) : null;
    }

    public SessionRow? GetSessionBySourceToken(string sourceToken)
    {
        using SqliteCommand command = CreateCommand("SELECT session_id, player_id, origin_lobby, source_token, practice_panel, room FROM sessions WHERE source_token = $token");
        command.Parameters.AddWithValue("$token", sourceToken);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadSession(reader) : null;
    }

    public RecoveryLinkRow? GetRecoveryByHash(string tokenHash)
    {
        using SqliteCommand command = CreateCommand("SELECT recovery_id, player_id, session_id, token_hash, table_id, seat, expires_at_ms FROM recovery_links WHERE token_hash = $hash");
        command.Parameters.AddWithValue("$hash", tokenHash);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new RecoveryLinkRow
        {
            RecoveryId = reader.GetString(0), PlayerId = reader.GetString(1), SessionId = reader.GetString(2),
            TokenHash = reader.GetString(3), TableId = reader.IsDBNull(4) ? null : reader.GetString(4),
            Seat = reader.IsDBNull(5) ? null : reader.GetInt32(5),
            ExpiresAtMs = reader.IsDBNull(6) ? null : reader.GetInt64(6)
        };
    }

    public PlayerStatsRow? GetStats(string playerId, string category)
    {
        using SqliteCommand command = CreateCommand("SELECT player_id, category, rule_version, level, points, games, rating, place0, place1, place2, place3 FROM player_stats WHERE player_id = $id AND category = $category");
        command.Parameters.AddWithValue("$id", playerId);
        command.Parameters.AddWithValue("$category", category);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new PlayerStatsRow
        {
            PlayerId = reader.GetString(0), Category = reader.GetString(1), RuleVersion = reader.GetInt32(2),
            Level = reader.GetInt32(3), Points = reader.GetInt32(4), Games = reader.GetInt32(5), Rating = reader.GetDouble(6),
            Places = [reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10)]
        };
    }

    public TableRow? GetTable(string tableId)
    {
        using SqliteCommand command = CreateCommand("SELECT table_id, rule, rule_version, options_json, stage, ranked, origin_lobby, reservation_type, table_kind, player_count, settled FROM tables WHERE table_id = $id");
        command.Parameters.AddWithValue("$id", tableId);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return ReadTable(reader);
    }

    public IReadOnlyList<TableRow> ListUnsettledTables()
    {
        List<TableRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT table_id, rule, rule_version, options_json, stage, ranked, origin_lobby, reservation_type, table_kind, player_count, settled FROM tables WHERE settled = 0 ORDER BY table_id");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(ReadTable(reader));
        return rows;
    }

    public IReadOnlyList<SeatRow> ListSeats(string tableId)
    {
        List<SeatRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT table_id, seat, player_id, occupant_kind, display_name FROM seats WHERE table_id = $id ORDER BY seat");
        command.Parameters.AddWithValue("$id", tableId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new SeatRow
            {
                TableId = reader.GetString(0), Seat = reader.GetInt32(1),
                PlayerId = reader.IsDBNull(2) ? null : reader.GetString(2),
                OccupantKind = reader.GetString(3), DisplayName = reader.GetString(4)
            });
        }
        return rows;
    }

    public IReadOnlyList<TableEventRow> ListEvents(string tableId)
    {
        List<TableEventRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT table_id, seq, kind, seat, action_kind, action_tiles_json, wall_json FROM table_events WHERE table_id = $id ORDER BY seq");
        command.Parameters.AddWithValue("$id", tableId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new TableEventRow
            {
                TableId = reader.GetString(0), Seq = reader.GetInt32(1), Kind = reader.GetString(2),
                Seat = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                ActionKind = reader.IsDBNull(4) ? null : reader.GetString(4),
                ActionTilesJson = reader.IsDBNull(5) ? null : reader.GetString(5),
                WallJson = reader.IsDBNull(6) ? null : reader.GetString(6)
            });
        }
        return rows;
    }

    public CheckpointRow? GetCheckpoint(string tableId)
    {
        using SqliteCommand command = CreateCommand("SELECT table_id, command_seq, stage, remaining_json, elapsed_json, reserve_json FROM checkpoints WHERE table_id = $id");
        command.Parameters.AddWithValue("$id", tableId);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new CheckpointRow
        {
            TableId = reader.GetString(0), CommandSeq = reader.GetInt32(1), Stage = reader.GetString(2),
            RemainingJson = reader.GetString(3), ElapsedJson = reader.GetString(4), ReserveJson = reader.GetString(5)
        };
    }

    public IReadOnlyList<ResultRow> ListResults(string tableId)
    {
        List<ResultRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT table_id, seat, player_id, place, score FROM results WHERE table_id = $id ORDER BY seat");
        command.Parameters.AddWithValue("$id", tableId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ResultRow
            {
                TableId = reader.GetString(0), Seat = reader.GetInt32(1),
                PlayerId = reader.IsDBNull(2) ? null : reader.GetString(2),
                Place = reader.GetInt32(3), Score = reader.GetInt32(4)
            });
        }
        return rows;
    }

    public PaifuIndexRow? GetPaifu(string tableId)
    {
        using SqliteCommand command = CreateCommand("SELECT table_id, format, relative_path, sha256, byte_length FROM paifu_index WHERE table_id = $id");
        command.Parameters.AddWithValue("$id", tableId);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new PaifuIndexRow
        {
            TableId = reader.GetString(0), Format = reader.GetString(1), RelativePath = reader.GetString(2),
            Sha256 = reader.IsDBNull(3) ? null : reader.GetString(3),
            ByteLength = reader.IsDBNull(4) ? null : reader.GetInt64(4)
        };
    }

    public string InsertRegisteredPlayer(string loginId, string publicName, string gender, string saltHex, string hashHex,
        int iterations = 210000, long? membershipUntilMs = null)
    {
        RequireTransaction();
        string playerId = NewId();
        long now = NowMs();
        Execute("INSERT INTO players(player_id, kind, public_name, gender, played, membership_until_ms, created_at_ms, updated_at_ms) VALUES ($id, 'registered', $name, $gender, 0, $member, $now, $now)",
            ("$id", playerId), ("$name", publicName), ("$gender", gender), ("$member", membershipUntilMs), ("$now", now));
        Execute("INSERT INTO identities(identity_id, player_id, kind, value, created_at_ms) VALUES ($iid, $pid, 'login', $value, $now)",
            ("$iid", NewId()), ("$pid", playerId), ("$value", loginId), ("$now", now));
        Execute("INSERT INTO credentials(player_id, algorithm, salt_hex, hash_hex, iterations, updated_at_ms) VALUES ($pid, 'pbkdf2-sha256', $salt, $hash, $iter, $now)",
            ("$pid", playerId), ("$salt", saltHex), ("$hash", hashHex), ("$iter", iterations), ("$now", now));
        return playerId;
    }

    public string InsertGuestPlayer(string publicName, string gender, string guestKey)
    {
        RequireTransaction();
        string playerId = NewId();
        long now = NowMs();
        Execute("INSERT INTO players(player_id, kind, public_name, gender, played, membership_until_ms, created_at_ms, updated_at_ms) VALUES ($id, 'guest', $name, $gender, 0, NULL, $now, $now)",
            ("$id", playerId), ("$name", publicName), ("$gender", gender), ("$now", now));
        Execute("INSERT INTO identities(identity_id, player_id, kind, value, created_at_ms) VALUES ($iid, $pid, 'guest', $value, $now)",
            ("$iid", NewId()), ("$pid", playerId), ("$value", guestKey), ("$now", now));
        return playerId;
    }

    public string InsertSession(string playerId, string originLobby, string? sourceToken = null)
    {
        RequireTransaction();
        string sessionId = NewId();
        Execute("INSERT INTO sessions(session_id, player_id, origin_lobby, source_token, created_at_ms) VALUES ($id, $pid, $lobby, $token, $now)",
            ("$id", sessionId), ("$pid", playerId), ("$lobby", originLobby), ("$token", sourceToken), ("$now", NowMs()));
        return sessionId;
    }

    public void UpsertStats(PlayerStatsRow stats)
    {
        RequireTransaction();
        if (stats.Places.Length != 4) throw new ArgumentException("Places must have four entries");
        Execute("""
            INSERT INTO player_stats(player_id, category, rule_version, level, points, games, rating, place0, place1, place2, place3)
            VALUES ($pid, $category, $rule, $level, $points, $games, $rating, $p0, $p1, $p2, $p3)
            ON CONFLICT(player_id, category) DO UPDATE SET
                rule_version = excluded.rule_version, level = excluded.level, points = excluded.points,
                games = excluded.games, rating = excluded.rating, place0 = excluded.place0, place1 = excluded.place1,
                place2 = excluded.place2, place3 = excluded.place3
            """,
            ("$pid", stats.PlayerId), ("$category", stats.Category), ("$rule", stats.RuleVersion),
            ("$level", stats.Level), ("$points", stats.Points), ("$games", stats.Games), ("$rating", stats.Rating),
            ("$p0", stats.Places[0]), ("$p1", stats.Places[1]), ("$p2", stats.Places[2]), ("$p3", stats.Places[3]));
    }

    public void InsertTable(TableRow table)
    {
        RequireTransaction();
        long now = NowMs();
        Execute("""
            INSERT INTO tables(table_id, rule, rule_version, options_json, stage, ranked, origin_lobby, reservation_type, table_kind, player_count, settled, created_at_ms, updated_at_ms)
            VALUES ($id, $rule, $version, $options, $stage, $ranked, $lobby, $type, $kind, $count, $settled, $now, $now)
            """,
            ("$id", table.TableId), ("$rule", table.Rule), ("$version", table.RuleVersion), ("$options", table.OptionsJson),
            ("$stage", table.Stage), ("$ranked", table.Ranked ? 1 : 0), ("$lobby", table.OriginLobby),
            ("$type", table.ReservationType), ("$kind", table.TableKind), ("$count", table.PlayerCount),
            ("$settled", table.Settled ? 1 : 0), ("$now", now));
    }

    public void InsertSeat(SeatRow seat)
    {
        RequireTransaction();
        Execute("INSERT INTO seats(table_id, seat, player_id, occupant_kind, display_name) VALUES ($table, $seat, $player, $kind, $name)",
            ("$table", seat.TableId), ("$seat", seat.Seat), ("$player", seat.PlayerId), ("$kind", seat.OccupantKind), ("$name", seat.DisplayName));
    }

    public string BindRecovery(string playerId, string sessionId, string tokenHash, string? tableId, int? seat, long? expiresAtMs)
    {
        RequireTransaction();
        string recoveryId = NewId();
        Execute("""
            INSERT INTO recovery_links(recovery_id, player_id, session_id, token_hash, table_id, seat, created_at_ms, expires_at_ms)
            VALUES ($id, $pid, $sid, $hash, $table, $seat, $now, $expires)
            """,
            ("$id", recoveryId), ("$pid", playerId), ("$sid", sessionId), ("$hash", tokenHash),
            ("$table", tableId), ("$seat", seat), ("$now", NowMs()), ("$expires", expiresAtMs));
        return recoveryId;
    }

    public void AppendEvent(TableEventRow row)
    {
        RequireTransaction();
        Execute("""
            INSERT INTO table_events(table_id, seq, kind, seat, action_kind, action_tiles_json, wall_json, created_at_ms)
            VALUES ($table, $seq, $kind, $seat, $action, $tiles, $wall, $now)
            """,
            ("$table", row.TableId), ("$seq", row.Seq), ("$kind", row.Kind), ("$seat", row.Seat),
            ("$action", row.ActionKind), ("$tiles", row.ActionTilesJson), ("$wall", row.WallJson), ("$now", NowMs()));
    }

    public void UpsertCheckpoint(CheckpointRow checkpoint)
    {
        RequireTransaction();
        Execute("""
            INSERT INTO checkpoints(table_id, command_seq, stage, remaining_json, elapsed_json, reserve_json, updated_at_ms)
            VALUES ($table, $seq, $stage, $remaining, $elapsed, $reserve, $now)
            ON CONFLICT(table_id) DO UPDATE SET
                command_seq = excluded.command_seq, stage = excluded.stage, remaining_json = excluded.remaining_json,
                elapsed_json = excluded.elapsed_json, reserve_json = excluded.reserve_json, updated_at_ms = excluded.updated_at_ms
            """,
            ("$table", checkpoint.TableId), ("$seq", checkpoint.CommandSeq), ("$stage", checkpoint.Stage),
            ("$remaining", checkpoint.RemainingJson), ("$elapsed", checkpoint.ElapsedJson),
            ("$reserve", checkpoint.ReserveJson), ("$now", NowMs()));
        Execute("UPDATE tables SET stage = $stage, updated_at_ms = $now WHERE table_id = $table",
            ("$stage", checkpoint.Stage), ("$now", NowMs()), ("$table", checkpoint.TableId));
    }

    // Results, classified stats, played counts, paifu index and the settled flag
    // commit together. Repeating the same table settlement is a no-op.
    public void CommitSettlement(string tableId, IReadOnlyList<ResultRow> results, IReadOnlyList<PlayerStatsRow> stats,
        PaifuIndexRow paifu)
    {
        RequireTransaction();
        TableRow table = GetTable(tableId) ?? throw new InvalidDataException("Unknown table");
        IReadOnlyList<ResultRow> existing = ListResults(tableId);
        if (table.Settled)
        {
            if (!SameResults(existing, results)) throw new InvalidDataException("Conflicting settlement for table " + tableId);
            return;
        }
        if (existing.Count > 0) throw new InvalidDataException("Partial settlement rows exist for table " + tableId);
        long now = NowMs();
        foreach (ResultRow result in results)
        {
            if (result.TableId != tableId) throw new ArgumentException("Result table mismatch");
            Execute("INSERT INTO results(table_id, seat, player_id, place, score, settled_at_ms) VALUES ($table, $seat, $player, $place, $score, $now)",
                ("$table", tableId), ("$seat", result.Seat), ("$player", result.PlayerId),
                ("$place", result.Place), ("$score", result.Score), ("$now", now));
            if (result.PlayerId is string playerId)
                Execute("UPDATE players SET played = played + 1, updated_at_ms = $now WHERE player_id = $id",
                    ("$now", now), ("$id", playerId));
        }
        foreach (PlayerStatsRow row in stats) UpsertStats(row);
        Execute("INSERT INTO paifu_index(table_id, format, relative_path, sha256, byte_length, created_at_ms) VALUES ($table, $format, $path, $sha, $bytes, $now)",
            ("$table", tableId), ("$format", paifu.Format), ("$path", paifu.RelativePath),
            ("$sha", paifu.Sha256), ("$bytes", paifu.ByteLength), ("$now", now));
        Execute("UPDATE tables SET settled = 1, stage = 'complete', updated_at_ms = $now WHERE table_id = $table",
            ("$now", now), ("$table", tableId));
    }

    public IReadOnlyList<PlayerRow> ListPlayers()
    {
        List<PlayerRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT player_id, kind, public_name, gender, played, membership_until_ms, created_at_ms, updated_at_ms FROM players ORDER BY player_id");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(ReadPlayer(reader));
        return rows;
    }

    public IReadOnlyList<IdentityRow> ListIdentities()
    {
        List<IdentityRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT identity_id, player_id, kind, value FROM identities ORDER BY identity_id");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new IdentityRow
            {
                IdentityId = reader.GetString(0), PlayerId = reader.GetString(1),
                Kind = reader.GetString(2), Value = reader.GetString(3)
            });
        }
        return rows;
    }

    public IReadOnlyList<SessionRow> ListSessions()
    {
        List<SessionRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT session_id, player_id, origin_lobby, source_token, practice_panel, room FROM sessions ORDER BY session_id");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(ReadSession(reader));
        return rows;
    }

    public IReadOnlyList<RecoveryLinkRow> ListRecoveryLinks()
    {
        List<RecoveryLinkRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT recovery_id, player_id, session_id, token_hash, table_id, seat, expires_at_ms FROM recovery_links ORDER BY recovery_id");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new RecoveryLinkRow
            {
                RecoveryId = reader.GetString(0), PlayerId = reader.GetString(1), SessionId = reader.GetString(2),
                TokenHash = reader.GetString(3), TableId = reader.IsDBNull(4) ? null : reader.GetString(4),
                Seat = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                ExpiresAtMs = reader.IsDBNull(6) ? null : reader.GetInt64(6)
            });
        }
        return rows;
    }

    public RecoveryLinkRow? GetRecoveryByPlayer(string playerId)
    {
        using SqliteCommand command = CreateCommand("SELECT recovery_id, player_id, session_id, token_hash, table_id, seat, expires_at_ms FROM recovery_links WHERE player_id = $id");
        command.Parameters.AddWithValue("$id", playerId);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new RecoveryLinkRow
        {
            RecoveryId = reader.GetString(0), PlayerId = reader.GetString(1), SessionId = reader.GetString(2),
            TokenHash = reader.GetString(3), TableId = reader.IsDBNull(4) ? null : reader.GetString(4),
            Seat = reader.IsDBNull(5) ? null : reader.GetInt32(5),
            ExpiresAtMs = reader.IsDBNull(6) ? null : reader.GetInt64(6)
        };
    }

    public IReadOnlyList<TableRow> ListTables()
    {
        List<TableRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT table_id, rule, rule_version, options_json, stage, ranked, origin_lobby, reservation_type, table_kind, player_count, settled FROM tables ORDER BY table_id");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(ReadTable(reader));
        return rows;
    }

    public IReadOnlyList<RoomRow> ListRooms()
    {
        List<RoomRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT number, owner_player_id, full_table, rule, options_json, revision FROM rooms ORDER BY number");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new RoomRow
            {
                Number = reader.GetInt32(0), OwnerPlayerId = reader.GetString(1), FullTable = reader.GetInt32(2) != 0,
                Rule = reader.GetString(3), OptionsJson = reader.GetString(4), Revision = reader.GetInt32(5)
            });
        }
        return rows;
    }

    public IReadOnlyList<ContestEntryRow> ListContestEntries()
    {
        List<ContestEntryRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT player_id, contest_id, starts_at_ms FROM contest_entries ORDER BY player_id, contest_id");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ContestEntryRow
            {
                PlayerId = reader.GetString(0), ContestId = reader.GetString(1), StartsAtMs = reader.GetInt64(2)
            });
        }
        return rows;
    }

    public IReadOnlyList<PlayerStatsRow> ListStats(string playerId)
    {
        List<PlayerStatsRow> rows = [];
        using SqliteCommand command = CreateCommand("SELECT player_id, category, rule_version, level, points, games, rating, place0, place1, place2, place3 FROM player_stats WHERE player_id = $id ORDER BY category");
        command.Parameters.AddWithValue("$id", playerId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new PlayerStatsRow
            {
                PlayerId = reader.GetString(0), Category = reader.GetString(1), RuleVersion = reader.GetInt32(2),
                Level = reader.GetInt32(3), Points = reader.GetInt32(4), Games = reader.GetInt32(5), Rating = reader.GetDouble(6),
                Places = [reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10)]
            });
        }
        return rows;
    }

    public void UpdatePlayer(string playerId, string publicName, string gender, int played, long? membershipUntilMs)
    {
        RequireTransaction();
        Execute("UPDATE players SET public_name = $name, gender = $gender, played = $played, membership_until_ms = $member, updated_at_ms = $now WHERE player_id = $id",
            ("$name", publicName), ("$gender", gender), ("$played", played), ("$member", membershipUntilMs),
            ("$now", NowMs()), ("$id", playerId));
    }

    public void UpdateSession(string playerId, string originLobby, string? sourceToken, bool practicePanel, int room)
    {
        RequireTransaction();
        Execute("UPDATE sessions SET origin_lobby = $lobby, source_token = $token, practice_panel = $panel, room = $room WHERE player_id = $id",
            ("$lobby", originLobby), ("$token", sourceToken), ("$panel", practicePanel ? 1 : 0), ("$room", room), ("$id", playerId));
    }

    public void UpsertRecovery(string playerId, string sessionId, string tokenHash, string? tableId, int? seat, long? expiresAtMs)
    {
        RequireTransaction();
        RecoveryLinkRow? existing = GetRecoveryByPlayer(playerId);
        if (existing is null)
        {
            BindRecovery(playerId, sessionId, tokenHash, tableId, seat, expiresAtMs);
            return;
        }
        Execute("""
            UPDATE recovery_links SET session_id = $sid, token_hash = $hash, table_id = $table, seat = $seat, expires_at_ms = $expires
            WHERE player_id = $pid
            """,
            ("$sid", sessionId), ("$hash", tokenHash), ("$table", tableId), ("$seat", seat),
            ("$expires", expiresAtMs), ("$pid", playerId));
    }

    public void ClearRecovery(string playerId)
    {
        RequireTransaction();
        Execute("DELETE FROM recovery_links WHERE player_id = $id", ("$id", playerId));
    }

    public void BindRecoveryTable(string playerId, string? tableId, int? seat)
    {
        RequireTransaction();
        Execute("UPDATE recovery_links SET table_id = $table, seat = $seat WHERE player_id = $id",
            ("$table", tableId), ("$seat", seat), ("$id", playerId));
    }

    public void UpsertRoom(RoomRow room)
    {
        RequireTransaction();
        Execute("""
            INSERT INTO rooms(number, owner_player_id, full_table, rule, options_json, revision)
            VALUES ($number, $owner, $full, $rule, $options, $revision)
            ON CONFLICT(number) DO UPDATE SET
                owner_player_id = excluded.owner_player_id, full_table = excluded.full_table,
                rule = excluded.rule, options_json = excluded.options_json, revision = excluded.revision
            """,
            ("$number", room.Number), ("$owner", room.OwnerPlayerId), ("$full", room.FullTable ? 1 : 0),
            ("$rule", room.Rule), ("$options", room.OptionsJson), ("$revision", room.Revision));
    }

    public void DeleteRoom(int number)
    {
        RequireTransaction();
        Execute("DELETE FROM rooms WHERE number = $number", ("$number", number));
    }

    public void ReplaceContestEntries(string playerId, IReadOnlyList<ContestEntryRow> entries)
    {
        RequireTransaction();
        Execute("DELETE FROM contest_entries WHERE player_id = $id", ("$id", playerId));
        foreach (ContestEntryRow entry in entries)
        {
            if (entry.PlayerId != playerId) throw new ArgumentException("Contest entry player mismatch");
            Execute("INSERT INTO contest_entries(player_id, contest_id, starts_at_ms) VALUES ($pid, $contest, $start)",
                ("$pid", playerId), ("$contest", entry.ContestId), ("$start", entry.StartsAtMs));
        }
    }

    public void UpdateTableStage(string tableId, string stage)
    {
        RequireTransaction();
        Execute("UPDATE tables SET stage = $stage, updated_at_ms = $now WHERE table_id = $table",
            ("$stage", stage), ("$now", NowMs()), ("$table", tableId));
    }

    public void DeleteUnsettledTable(string tableId)
    {
        RequireTransaction();
        TableRow? table = GetTable(tableId);
        if (table is null) return;
        if (table.Settled) throw new InvalidOperationException("Settled tables are retained");
        Execute("UPDATE recovery_links SET table_id = NULL, seat = NULL WHERE table_id = $id", ("$id", tableId));
        Execute("DELETE FROM checkpoints WHERE table_id = $id", ("$id", tableId));
        Execute("DELETE FROM table_events WHERE table_id = $id", ("$id", tableId));
        Execute("DELETE FROM seats WHERE table_id = $id", ("$id", tableId));
        Execute("DELETE FROM tables WHERE table_id = $id", ("$id", tableId));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        current?.Dispose();
        connection.Dispose();
        owner.Dispose();
    }

    private void RequireTransaction()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (current is null) throw new InvalidOperationException("Write requires InTransaction");
    }

    private SqliteCommand CreateCommand(string sql)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = current;
        command.CommandText = sql;
        return command;
    }

    private void Execute(string sql, params (string Name, object? Value)[] args)
    {
        using SqliteCommand command = CreateCommand(sql);
        foreach ((string name, object? value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static SqliteConnection OpenConnection(string path)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void ApplyPragmas(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
        command.ExecuteNonQuery();
    }

    private static int ApplyMigrations(SqliteConnection connection, IReadOnlyList<SqliteMigration> migrations, int fromVersion)
    {
        using SqliteTransaction transaction = connection.BeginTransaction();
        int version = fromVersion;
        foreach (SqliteMigration migration in migrations)
        {
            if (migration.Version <= version) continue;
            if (migration.Version != version + 1)
                throw new InvalidDataException("Migration versions must be contiguous");
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = migration.Sql;
                command.ExecuteNonQuery();
            }
            long now = NowMs();
            if (version == 0)
            {
                using SqliteCommand insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO schema_info(id, schema_version, created_at_ms, updated_at_ms) VALUES (1, $version, $now, $now)";
                insert.Parameters.AddWithValue("$version", migration.Version);
                insert.Parameters.AddWithValue("$now", now);
                insert.ExecuteNonQuery();
            }
            else
            {
                using SqliteCommand update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = "UPDATE schema_info SET schema_version = $version, updated_at_ms = $now WHERE id = 1";
                update.Parameters.AddWithValue("$version", migration.Version);
                update.Parameters.AddWithValue("$now", now);
                update.ExecuteNonQuery();
            }
            using (SqliteCommand record = connection.CreateCommand())
            {
                record.Transaction = transaction;
                record.CommandText = "INSERT INTO schema_migrations(version, name, applied_at_ms) VALUES ($version, $name, $now)";
                record.Parameters.AddWithValue("$version", migration.Version);
                record.Parameters.AddWithValue("$name", migration.Name);
                record.Parameters.AddWithValue("$now", now);
                record.ExecuteNonQuery();
            }
            using (SqliteCommand userVersion = connection.CreateCommand())
            {
                userVersion.Transaction = transaction;
                userVersion.CommandText = "PRAGMA user_version = " + migration.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
                userVersion.ExecuteNonQuery();
            }
            version = migration.Version;
        }
        transaction.Commit();
        return version;
    }

    private static int ReadVersionUnlocked(string path)
    {
        using SqliteConnection connection = OpenConnection(path);
        ApplyPragmas(connection);
        return ReadVersion(connection);
    }

    private static int ReadVersion(SqliteConnection connection)
    {
        using SqliteCommand exists = connection.CreateCommand();
        exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_info'";
        long tables = (long)(exists.ExecuteScalar() ?? 0L);
        if (tables == 0) return 0;
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT schema_version FROM schema_info WHERE id = 1";
        object? value = command.ExecuteScalar();
        if (value is null or DBNull) throw new InvalidDataException("schema_info is empty");
        return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void CheckpointAndCopy(string databasePath, string backupPath)
    {
        using (SqliteConnection connection = OpenConnection(databasePath))
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            command.ExecuteNonQuery();
        }
        File.Copy(databasePath, backupPath, true);
        string wal = databasePath + "-wal";
        string shm = databasePath + "-shm";
        if (File.Exists(wal)) File.Copy(wal, backupPath + "-wal", true);
        if (File.Exists(shm)) File.Copy(shm, backupPath + "-shm", true);
    }

    private static void RestoreBackup(string databasePath, string backupPath, bool created)
    {
        if (created)
        {
            TryDelete(databasePath);
            TryDelete(databasePath + "-wal");
            TryDelete(databasePath + "-shm");
            return;
        }
        if (!File.Exists(backupPath)) return;
        TryDelete(databasePath + "-wal");
        TryDelete(databasePath + "-shm");
        File.Copy(backupPath, databasePath, true);
        if (File.Exists(backupPath + "-wal")) File.Copy(backupPath + "-wal", databasePath + "-wal", true);
        if (File.Exists(backupPath + "-shm")) File.Copy(backupPath + "-shm", databasePath + "-shm", true);
        TryDelete(backupPath);
        TryDelete(backupPath + "-wal");
        TryDelete(backupPath + "-shm");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static PlayerRow ReadPlayer(SqliteDataReader reader) => new()
    {
        PlayerId = reader.GetString(0), Kind = reader.GetString(1), PublicName = reader.GetString(2),
        Gender = reader.GetString(3), Played = reader.GetInt32(4),
        MembershipUntilMs = reader.IsDBNull(5) ? null : reader.GetInt64(5),
        CreatedAtMs = reader.GetInt64(6), UpdatedAtMs = reader.GetInt64(7)
    };

    private static SessionRow ReadSession(SqliteDataReader reader) => new()
    {
        SessionId = reader.GetString(0), PlayerId = reader.GetString(1), OriginLobby = reader.GetString(2),
        SourceToken = reader.IsDBNull(3) ? null : reader.GetString(3),
        PracticePanel = reader.GetInt32(4) != 0, Room = reader.GetInt32(5)
    };

    private static TableRow ReadTable(SqliteDataReader reader) => new()
    {
        TableId = reader.GetString(0), Rule = reader.GetString(1), RuleVersion = reader.GetInt32(2),
        OptionsJson = reader.GetString(3), Stage = reader.GetString(4), Ranked = reader.GetInt32(5) != 0,
        OriginLobby = reader.GetString(6), ReservationType = reader.GetInt32(7), TableKind = reader.GetString(8),
        PlayerCount = reader.GetInt32(9), Settled = reader.GetInt32(10) != 0
    };

    private static bool SameResults(IReadOnlyList<ResultRow> left, IReadOnlyList<ResultRow> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; ++i)
        {
            if (left[i].Seat != right[i].Seat || left[i].Place != right[i].Place || left[i].Score != right[i].Score
                || left[i].PlayerId != right[i].PlayerId) return false;
        }
        return true;
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
