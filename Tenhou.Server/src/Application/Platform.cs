using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules;

namespace Tenhou.Server.Application;

// All methods run on the host's single consumer. Network tasks only enqueue.
public sealed partial class Platform
{
    private sealed class Presence
    {
        public Peer? Peer;
        public bool Queued, Presentation, Exited;
        public bool Origin;
        public int LobbyEpoch;
        public long Generation = 1;
        public Dictionary<int, long> Reservations { get; } = [];
    }
    private sealed class Table
    {
        public required TableRecord Record;
        public required IMatch Match;
        public required IMatchPresentation Presentation;
        public HashSet<string> Ready = [];
        public int Cursor;
        public bool Paused;
        public long PausedAt, Due, NextEvent;
        public long[] Deadlines = new long[4], Started = new long[4];
        public string[] Offers = ["", "", "", ""];
        public string[] WindowOffers = ["", "", "", ""];
        public int[] Windows = new int[4], Declared = [-1, -1, -1, -1];
        public bool[] ReachAnnounced = new bool[4];
    }
    private readonly ServerSettings settings;
    private readonly SqliteStore store;
    private readonly string dataDirectory;
    private readonly RuleRegistry rules;
    private readonly PresentationRegistry presentations;
    private readonly Dictionary<int, QueueDefinition> queues;
    private readonly Dictionary<long, Peer> connections = [];
    private readonly Dictionary<string, Session> sessions = [];
    private readonly Dictionary<string, Presence> presence = [];
    private readonly Dictionary<string, Account> accounts = [];
    private readonly Dictionary<int, Room> rooms = [];
    private readonly Dictionary<string, Table> tables = [];
    private readonly Dictionary<string, string> playerByToken = [];
    private readonly Dictionary<string, string> sessionByToken = [];
    private readonly Dictionary<long, OriginHand> originHands = [];
    private sealed class OriginHand
    {
        public bool Bound, AwaitAuth, Web;
        public string Challenge = "", ResumeToken = "";
    }
    private long checkpoint;
    internal Action<string>? StoreFault { get; set; }
    internal int[]? TestForcedWall { get; set; }
    internal Action<string, string>? TestObserveSend { get; set; }
    internal bool TestSuppressPeerSend { get; set; }
    private static long Now => Environment.TickCount64;
    private static string Token() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
    public Platform(ServerSettings settings, SqliteStore store, RuleRegistry rules, PresentationRegistry presentations,
        TimeProvider? originClock = null)
    {
        this.settings = settings; this.store = store; this.rules = rules; this.presentations = presentations;
        this.originClock = originClock ?? TimeProvider.System;
        dataDirectory = Path.GetDirectoryName(store.DatabasePath) ?? throw new InvalidDataException("Database path must include a directory");
        queues = settings.Queues.Select(q => new QueueDefinition(q.Id, q.Name, q.Rule, new Dictionary<string, string>(rules.Get(q.Rule).Normalize(q.Options))))
            .ToDictionary(q => q.Id);
        if (queues.Count > 64 || queues.Keys.Any(k => k <= 0)) throw new InvalidDataException("Invalid queue catalog");
        contests = settings.Contests.ToDictionary(c => c.Id, StringComparer.Ordinal);
        if (contests.Count > 64 || contests.Values.Any(c => !IsContest(c.Id) || string.IsNullOrWhiteSpace(c.Title)
            || c.Title.Length > 80 || c.Title.Any(char.IsControl) || !OriginTypes.ContainsKey(c.Type)
            || (c.Type & TierBits) != 0 || c.EndsAt <= c.StartsAt || c.JoinFee is < 0 or > 1000000))
            throw new InvalidDataException("Invalid contest configuration");
        Load(); checkpoint = Now;
        InitOriginFifo();
    }
    private Table CreateTable(TableRecord record)
    {
        IRuleSet rule = rules.Get(record.Rule);
        return new Table { Record = record, Match = rule.Create(record.Options, new Random()),
            Presentation = presentations.Create(rule.Descriptor, record.Options), Due = Now + 10000 };
    }
    private void Load()
    {
        IReadOnlyList<PlayerRow> players = store.ListPlayers();
        IReadOnlyList<SessionRow> storedSessions = store.ListSessions();
        IReadOnlyList<TableRow> storedTables = store.ListTables();
        if (players.Count > 10000 || storedSessions.Count > 10000 || storedTables.Count(t => !t.Settled) > settings.MaxTables)
            throw new InvalidDataException("Unsupported/oversized state");
        Dictionary<string, IdentityRow> loginByPlayer = store.ListIdentities().Where(i => i.Kind == "login")
            .ToDictionary(i => i.PlayerId, StringComparer.Ordinal);
        Dictionary<string, IdentityRow> guestByPlayer = store.ListIdentities().Where(i => i.Kind == "guest")
            .ToDictionary(i => i.PlayerId, StringComparer.Ordinal);
        Dictionary<string, RecoveryLinkRow> recoveryByPlayer = store.ListRecoveryLinks()
            .ToDictionary(r => r.PlayerId, StringComparer.Ordinal);
        Dictionary<string, string> tokenByPlayer = [];
        foreach (PlayerRow player in players)
        {
            SessionRow? stored = storedSessions.FirstOrDefault(s => s.PlayerId == player.PlayerId);
            if (stored is not null)
            {
                string token = stored.SourceToken ?? "";
                if (token.Length != 64 || token.Any(c => !char.IsAsciiHexDigit(c)))
                    throw new InvalidDataException("Invalid session");
                tokenByPlayer[player.PlayerId] = token;
                playerByToken[token] = player.PlayerId;
                sessionByToken[token] = stored.SessionId;
            }
            else if (player.Kind != "registered") throw new InvalidDataException("Invalid session");
            if (player.Kind == "registered")
            {
                if (!loginByPlayer.TryGetValue(player.PlayerId, out IdentityRow? login)) throw new InvalidDataException("Invalid account");
                CredentialRow credential = store.GetCredential(player.PlayerId) ?? throw new InvalidDataException("Invalid account");
                Account account = new()
                {
                    Id = login.Value, Nickname = player.PublicName, Salt = credential.SaltHex, PasswordHash = credential.HashHex,
                    Played = player.Played,
                    MembershipUntil = player.MembershipUntilMs is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null,
                    Ranks = [RankFrom(store.GetStats(player.PlayerId, "riichi/4")), RankFrom(store.GetStats(player.PlayerId, "riichi/3"))]
                };
                if ((!IsOriginLoginId(account.Id) && Account.NormalizeId(account.Id) != account.Id) || account.Ranks.Any(r => r.Level is < 0 or > 18))
                    throw new InvalidDataException("Invalid account");
                accounts.Add(account.Id, account);
            }
            else if (!guestByPlayer.ContainsKey(player.PlayerId)) throw new InvalidDataException("Invalid session");
        }
        Dictionary<string, ContestEntryRow[]> contestsByPlayer = store.ListContestEntries()
            .GroupBy(e => e.PlayerId).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        foreach (SessionRow stored in storedSessions)
        {
            PlayerRow player = store.GetPlayer(stored.PlayerId) ?? throw new InvalidDataException("Invalid session");
            string token = stored.SourceToken ?? throw new InvalidDataException("Invalid session");
            recoveryByPlayer.TryGetValue(stored.PlayerId, out RecoveryLinkRow? recovery);
            Session session = new()
            {
                Token = token,
                GuestName = player.Kind == "guest" ? player.PublicName : "NoName",
                ResumeTokenHash = recovery?.TokenHash ?? "",
                PracticePanel = stored.PracticePanel,
                Account = player.Kind == "registered" ? loginByPlayer[player.PlayerId].Value : "",
                Gender = player.Gender,
                Table = recovery?.TableId ?? "",
                Room = stored.Room,
                OriginLobby = stored.OriginLobby
            };
            if (contestsByPlayer.TryGetValue(player.PlayerId, out ContestEntryRow[]? entries))
                foreach (ContestEntryRow entry in entries)
                    session.ContestEntries[entry.ContestId] = DateTimeOffset.FromUnixTimeMilliseconds(entry.StartsAtMs);
            if (session.Token.Length != 64 || session.Token.Any(c => !char.IsAsciiHexDigit(c))
                || !IsOriginLobby(session.OriginLobby) || (session.Account.Length > 0 && !accounts.ContainsKey(session.Account)))
                throw new InvalidDataException("Invalid session");
            sessions.Add(session.Token, session); presence.Add(session.Token, new Presence());
        }
        foreach (RoomRow stored in store.ListRooms())
        {
            if (!tokenByPlayer.TryGetValue(stored.OwnerPlayerId, out string? owner) || !sessions.ContainsKey(owner))
                throw new InvalidDataException("Invalid room");
            Dictionary<string, string> options = JsonSerializer.Deserialize<Dictionary<string, string>>(stored.OptionsJson, ServerSettings.Json)
                ?? throw new InvalidDataException("Invalid room");
            rooms.Add(stored.Number, new Room
            {
                FullTable = stored.FullTable, Number = stored.Number, Owner = owner, Rule = stored.Rule,
                Options = new Dictionary<string, string>(rules.Get(stored.Rule).Normalize(options)), Revision = stored.Revision
            });
        }
        HashSet<string> occupied = sessions.Values.Where(s => s.Table.Length > 0).Select(s => s.Table).ToHashSet(StringComparer.Ordinal);
        foreach (TableRow stored in storedTables)
        {
            if (stored.Settled && !occupied.Contains(stored.TableId)) continue;
            TableRecord record = ReadTableRecord(stored, tokenByPlayer);
            if (record.RuleVersion != rules.Get(record.Rule).Descriptor.Version) throw new InvalidDataException("Unsupported rule version");
            if (record.Id.Length != 32 || record.Id.Any(c => !char.IsAsciiHexDigit(c)) || record.Commands.Count > 100000
                || record.Stage is not ("gok" or "intro" or "prepare" or "deal" or "play" or "next" or "complete")
                || record.Humans.Count == 0 || record.Humans.Distinct().Count() != record.Humans.Count
                || (record.OriginLobby.Length > 0 && (!IsOriginLobby(record.OriginLobby) || !OriginTypes.ContainsKey(record.ReservationType)))
                || record.Remaining.Length != 4 || record.Elapsed.Length != 4 || record.Reserve.Length != 4 || record.Votes.Length != 4)
                throw new InvalidDataException("Invalid table");
            Table table = CreateTable(record);
            if (record.Humans.Count > table.Match.PlayerCount ||
                (record.OriginLobby.Length > 0 && record.Humans.Count != table.Match.PlayerCount))
                throw new InvalidDataException("Invalid seat count");
            foreach (MatchCommand command in record.Commands) Replay(table.Match, command);
            table.Match.Validate(); table.Cursor = table.Match.Events.Count; table.Paused = !table.Match.IsComplete; table.PausedAt = Now;
            if (record.Stage == "deal") record.Stage = "play";
            if (table.Match.IsComplete) record.Stage = "complete";
            if (record.Stage is "play" or "next" or "complete") table.Due = 0;
            for (int s = 0; s < 4; ++s)
                if (record.Remaining[s] >= 0)
                { table.Deadlines[s] = table.PausedAt + record.Remaining[s]; table.Started[s] = table.PausedAt; table.Offers[s] = Offer(table, s); }
            tables.Add(record.Id, table);
            foreach (string token in record.Humans)
            {
                if (!sessions.TryGetValue(token, out Session? session)) throw new InvalidDataException("Invalid seat/session reference");
                if (session.Table.Length == 0) session.Table = record.Id;
                if (session.Table != record.Id && !table.Match.IsComplete)
                    throw new InvalidDataException("Invalid seat/session reference");
            }
        }
        foreach (Session session in sessions.Values)
        {
            if ((session.Room != 0 && !rooms.ContainsKey(session.Room)) || (session.Table.Length > 0
                && (!tables.TryGetValue(session.Table, out Table? table) || !table.Record.Humans.Contains(session.Token))))
                throw new InvalidDataException("Broken session reference");
        }
    }
    private TableRecord ReadTableRecord(TableRow stored, Dictionary<string, string> tokenByPlayer)
    {
        Dictionary<string, string> options = JsonSerializer.Deserialize<Dictionary<string, string>>(stored.OptionsJson, ServerSettings.Json)
            ?? throw new InvalidDataException("Invalid table");
        CheckpointRow? checkpointRow = store.GetCheckpoint(stored.TableId);
        int[] remaining = checkpointRow is null ? [-1, -1, -1, -1]
            : JsonSerializer.Deserialize<int[]>(checkpointRow.RemainingJson, ServerSettings.Json) ?? [-1, -1, -1, -1];
        int[] elapsed = checkpointRow is null ? [0, 0, 0, 0]
            : JsonSerializer.Deserialize<int[]>(checkpointRow.ElapsedJson, ServerSettings.Json) ?? [0, 0, 0, 0];
        int[] reserve = checkpointRow is null ? [0, 0, 0, 0]
            : JsonSerializer.Deserialize<int[]>(checkpointRow.ReserveJson, ServerSettings.Json) ?? [0, 0, 0, 0];
        List<string> humans = [];
        foreach (SeatRow seat in store.ListSeats(stored.TableId))
        {
            if (seat.OccupantKind != "human" || seat.PlayerId is null) continue;
            if (!tokenByPlayer.TryGetValue(seat.PlayerId, out string? token)) throw new InvalidDataException("Invalid seat/session reference");
            humans.Add(token);
        }
        List<MatchCommand> commands = [];
        foreach (TableEventRow row in store.ListEvents(stored.TableId))
        {
            int[]? wall = row.WallJson is null ? null : JsonSerializer.Deserialize<int[]>(row.WallJson, ServerSettings.Json);
            MatchAction? action = row.ActionKind is null ? null
                : new MatchAction(row.ActionKind, row.ActionTilesJson is null ? [] : JsonSerializer.Deserialize<int[]>(row.ActionTilesJson, ServerSettings.Json) ?? []);
            commands.Add(new MatchCommand(row.Kind, row.Seat ?? 0, action, wall));
        }
        return new TableRecord
        {
            RuleVersion = stored.RuleVersion, Id = stored.TableId, Rule = stored.Rule, Options = options, Humans = humans,
            Commands = commands, Stage = checkpointRow?.Stage ?? stored.Stage, Ranked = stored.Ranked, OriginLobby = stored.OriginLobby,
            ReservationType = stored.ReservationType, Settled = stored.Settled, Reserve = reserve, Remaining = remaining, Elapsed = elapsed
        };
    }
    private static Rank RankFrom(PlayerStatsRow? stats)
    {
        if (stats is null) return new Rank();
        return new Rank { Level = stats.Level, Points = stats.Points, Games = stats.Games, Rating = stats.Rating, Places = [.. stats.Places] };
    }
    private static void Replay(IMatch match, MatchCommand command)
    {
        if (command.Kind == "start" && command.Wall is not null) match.Start(command.Wall);
        else if (command.Kind == "action" && command.Action is not null) match.Submit(command.Seat, command.Action);
        else throw new InvalidDataException("Invalid match command");
    }
    public void Save()
    {
        foreach (Table table in tables.Values)
        {
            long now = table.Paused ? table.PausedAt : Now;
            for (int s = 0; s < 4; ++s)
            {
                table.Record.Remaining[s] = table.Deadlines[s] == 0 ? -1 : (int)Math.Max(0, table.Deadlines[s] - now);
                // Runtime elapsed is kept separate to avoid counting it repeatedly at checkpoints.
            }
        }
        StoreFault?.Invoke("before_save_commit");
        store.InTransaction(tx => PersistRuntime(tx));
        StoreFault?.Invoke("after_save_commit");
        if (originStorageFault)
        {
            originStorageFault = false;
            RecoverOriginStorage();
        }
    }
    private void PersistRuntime(SqliteStore tx)
    {
        foreach (Account account in accounts.Values)
        {
            Session? session = sessions.Values.FirstOrDefault(s => s.Account == account.Id);
            string gender = session?.Gender is "F" ? "F" : "M";
            long? membership = account.MembershipUntil?.ToUnixTimeMilliseconds();
            if (store.FindByLoginId(account.Id) is not PlayerRow existing)
            {
                string playerId = tx.InsertRegisteredPlayer(account.Id, account.Nickname, gender, account.Salt, account.PasswordHash, 210000, membership);
                tx.UpdatePlayer(playerId, account.Nickname, gender, account.Played, membership);
                if (session is not null) playerByToken[session.Token] = playerId;
            }
            else
            {
                tx.UpdatePlayer(existing.PlayerId, account.Nickname, gender, account.Played, membership);
                if (session is not null) playerByToken[session.Token] = existing.PlayerId;
            }
            string persistedId = store.FindByLoginId(account.Id)!.PlayerId;
            tx.UpsertStats(StatsRow(persistedId, "riichi/4", account.Ranks[0]));
            tx.UpsertStats(StatsRow(persistedId, "riichi/3", account.Ranks[1]));
        }
        foreach (Session session in sessions.Values)
        {
            PlayerRow? player = session.Account.Length > 0 ? store.FindByLoginId(session.Account)
                : store.GetIdentity("guest", session.Token) is IdentityRow guest ? store.GetPlayer(guest.PlayerId) : null;
            if (player is null)
            {
                string created = tx.InsertGuestPlayer(session.GuestName, session.Gender is "F" ? "F" : "M", session.Token);
                player = store.GetPlayer(created);
            }
            else if (session.Account.Length == 0)
                tx.UpdatePlayer(player.PlayerId, session.GuestName, session.Gender is "F" ? "F" : "M", player.Played, player.MembershipUntilMs);
            playerByToken[session.Token] = player!.PlayerId;
            SessionRow? stored = store.GetSessionByPlayer(player.PlayerId);
            if (stored is null)
            {
                string sessionId = tx.InsertSession(player.PlayerId, session.OriginLobby, session.Token);
                sessionByToken[session.Token] = sessionId;
            }
            else sessionByToken[session.Token] = stored.SessionId;
            tx.UpdateSession(player.PlayerId, session.OriginLobby, session.Token, session.PracticePanel, session.Room);
            tx.ReplaceContestEntries(player.PlayerId, session.ContestEntries.Select(entry => new ContestEntryRow
            {
                PlayerId = player.PlayerId, ContestId = entry.Key, StartsAtMs = entry.Value.ToUnixTimeMilliseconds()
            }).ToArray());
            if (session.ResumeTokenHash.Length == 0) tx.ClearRecovery(player.PlayerId);
            else
            {
                int? seat = null;
                string? tableId = null;
                if (session.Table.Length > 0 && tables.TryGetValue(session.Table, out Table? seated))
                {
                    int index = seated.Record.Humans.IndexOf(session.Token);
                    if (index >= 0) { tableId = session.Table; seat = index; }
                }
                tx.UpsertRecovery(player.PlayerId, sessionByToken[session.Token], session.ResumeTokenHash, tableId, seat, null);
            }
        }
        HashSet<int> liveRooms = [];
        foreach (Room room in rooms.Values)
        {
            liveRooms.Add(room.Number);
            tx.UpsertRoom(new RoomRow
            {
                Number = room.Number, OwnerPlayerId = playerByToken[room.Owner], FullTable = room.FullTable,
                Rule = room.Rule, OptionsJson = JsonSerializer.Serialize(room.Options, ServerSettings.Json), Revision = room.Revision
            });
        }
        foreach (RoomRow stored in store.ListRooms())
            if (!liveRooms.Contains(stored.Number)) tx.DeleteRoom(stored.Number);
        HashSet<string> liveTables = [.. tables.Keys];
        foreach (Table table in tables.Values) PersistTable(tx, table);
        foreach (TableRow stored in store.ListTables())
            if (!stored.Settled && !liveTables.Contains(stored.TableId)) tx.DeleteUnsettledTable(stored.TableId);
    }
    private void PersistTable(SqliteStore tx, Table table)
    {
        TableRecord record = table.Record;
        int[] elapsed = Enumerable.Range(0, 4).Select(s => record.Elapsed[s] + (table.Started[s] == 0 ? 0 : (int)((table.Paused ? table.PausedAt : Now) - table.Started[s]))).ToArray();
        if (store.GetTable(record.Id) is null)
        {
            tx.InsertTable(new TableRow
            {
                TableId = record.Id, Rule = record.Rule, RuleVersion = record.RuleVersion,
                OptionsJson = JsonSerializer.Serialize(record.Options, ServerSettings.Json),
                Stage = record.Stage, Ranked = record.Ranked, OriginLobby = record.OriginLobby,
                ReservationType = record.ReservationType, TableKind = TableKind(record, table.Match.PlayerCount),
                PlayerCount = table.Match.PlayerCount, Settled = false
            });
            for (int seat = 0; seat < table.Match.PlayerCount; ++seat)
            {
                if (seat < record.Humans.Count)
                {
                    string token = record.Humans[seat];
                    tx.InsertSeat(new SeatRow
                    {
                        TableId = record.Id, Seat = seat, PlayerId = playerByToken[token],
                        OccupantKind = "human", DisplayName = Name(token)
                    });
                }
                else tx.InsertSeat(new SeatRow
                {
                    TableId = record.Id, Seat = seat, PlayerId = null, OccupantKind = "bot", DisplayName = "人机" + (seat + 1)
                });
            }
        }
        int storedEvents = store.ListEvents(record.Id).Count;
        for (int seq = storedEvents; seq < record.Commands.Count; ++seq)
        {
            MatchCommand command = record.Commands[seq];
            tx.AppendEvent(new TableEventRow
            {
                TableId = record.Id, Seq = seq, Kind = command.Kind,
                Seat = command.Kind == "action" ? command.Seat : null,
                ActionKind = command.Action?.Kind,
                ActionTilesJson = command.Action is null ? null : JsonSerializer.Serialize(command.Action.Tiles, ServerSettings.Json),
                WallJson = command.Wall is null ? null : JsonSerializer.Serialize(command.Wall, ServerSettings.Json)
            });
        }
        tx.UpsertCheckpoint(new CheckpointRow
        {
            TableId = record.Id, CommandSeq = record.Commands.Count - 1, Stage = record.Stage,
            RemainingJson = JsonSerializer.Serialize(record.Remaining, ServerSettings.Json),
            ElapsedJson = JsonSerializer.Serialize(elapsed, ServerSettings.Json),
            ReserveJson = JsonSerializer.Serialize(record.Reserve, ServerSettings.Json)
        });
        foreach (string token in record.Humans)
        {
            if (!playerByToken.TryGetValue(token, out string? playerId)) continue;
            int seat = record.Humans.IndexOf(token);
            if (store.GetRecoveryByPlayer(playerId) is not null) tx.BindRecoveryTable(playerId, record.Id, seat);
        }
    }
    private static string TableKind(TableRecord record, int players) =>
        record.OriginLobby == "L0000" ? "ranked"
        : record.OriginLobby.Length > 0 ? "contest"
        : record.Rule is "sichuan-bloodbattle" or "guobiao" ? "variant"
        : record.Humans.Count < players ? "practice" : "legacy_room";
    private static PlayerStatsRow StatsRow(string playerId, string category, Rank rank) => new()
    {
        PlayerId = playerId, Category = category, RuleVersion = 1, Level = rank.Level, Points = rank.Points,
        Games = rank.Games, Rating = rank.Rating, Places = [.. rank.Places]
    };
    public void Connected(Peer peer) { connections.Add(peer.Id, peer); }
    public void Disconnected(Peer peer)
    {
        connections.Remove(peer.Id);
        originHands.Remove(peer.Id);
        if (peer.Token.Length == 0 || !presence.TryGetValue(peer.Token, out Presence? current) || current.Peer != peer) return;
        current.Peer = null; current.Queued = false;
        Session session = sessions[peer.Token];
        if (session.Table.Length > 0 && tables.TryGetValue(session.Table, out Table? table) && !table.Match.IsComplete) Pause(table);
        if (current.Origin) DisconnectOriginFifo(session, current.Generation);
        Save();
    }
    private static readonly HashSet<string> BrowserBlockedTags = new(StringComparer.Ordinal)
    {
        "RESERVATIONS", "PROFILE", "CLOCK", "READYACK", "PAUSED", "PANEL", "SESSION",
        "CATALOGBEGIN", "CATALOGEND", "RULE", "RULEFIELD", "RULECHOICE", "QUEUEDEF",
        "ROOM", "QUEUED", "QUEUEREJECT", "ACCEPT", "REJECT", "EXITVOTE", "TABLEEND",
        "TABLEERROR", "RESTORE", "RESTORED", "PREPARE", "START", "REPLAYBEGIN",
        "REPLAYCHUNK", "REPLAYEND", "REPLAYERROR", "LOGGEDOUT", "RESUMEREJECTED"
    };
    private void Send(string token, string text)
    {
        TestObserveSend?.Invoke(token, text);
        if (TestSuppressPeerSend) return;
        Peer? peer = presence[token].Peer;
        if (peer is null) return;
        if (peer.Browser && BrowserBlockedTags.Contains(Wire.Parse(text).Tag)) return;
        peer.Send(text);
    }
    private void SendPeer(Peer peer, string text)
    {
        TestObserveSend?.Invoke(peer.Token.Length > 0 ? peer.Token : "peer:" + peer.Id, text);
        if (!TestSuppressPeerSend) peer.Send(text);
    }
    private void Broadcast(Table table, string text) { foreach (string token in table.Record.Humans) Send(token, text); }
    public void Receive(Peer peer, string raw)
    {
        if (!connections.ContainsKey(peer.Id)) return;
        try
        {
            WireMessage message = Wire.ParseIncoming(raw, peer.Browser);
            if (message.Tag == "RESUME" && peer.Token.Length == 0)
            {
                if (peer.Hello) throw new ArgumentException("Already authenticated");
                peer.Hello = true;
                ResumePlatformSession(peer, message);
                return;
            }
            if (message.Tag == "HEALTH")
            {
                peer.Send(Wire.Encode("HEALTH", ("version", "1"), ("ready", "1"), ("connections", connections.Count),
                    ("sessions", sessions.Count), ("rooms", rooms.Count), ("tables", tables.Count))); return;
            }
            if (message.Tag == "Z") { peer.Send(Wire.Encode("Z")); return; }
            if (message.Tag == "HELO" && peer.Hello && peer.Token.Length > 0 && originHands.ContainsKey(peer.Id))
            {
                OriginRelogin(peer, message);
                return;
            }
            if (message.Tag == "HELO" && !peer.Hello && peer.Token.Length == 0)
            {
                if (IsOriginHelo(peer, message)) { OriginHelo(peer, message); return; }
                peer.Login = message.Get("name") == "NoName" ? "NoName" : Account.NormalizeId(message.Get("name"));
                peer.Hello = true; peer.Send(Wire.Encode("HELO", ("uname", "TENHOU-PLATFORM"), ("version", "1"), ("caps", "catalog,rooms,queue,recovery,presentation,origin-lobby"))); return;
            }
            if (message.Tag == "AUTH") { OriginAuth(peer, message); return; }
            if (message.Tag == "CAPS" && peer.Hello && peer.Token.Length == 0) { Authenticate(peer, message); return; }
            if (message.Tag == "CAPS" && originHands.TryGetValue(peer.Id, out OriginHand? capsHand) && capsHand.Bound)
            { OriginCapsCompat(peer, message, capsHand); return; }
            if (originHands.TryGetValue(peer.Id, out OriginHand? pending) && pending.AwaitAuth)
                throw new ArgumentException("AUTH required");
            if (message.Tag == "PXR") { OriginProfile(peer, message); return; }
            if (peer.Token.Length == 0) throw new ArgumentException("Authentication required");
            if (presence.TryGetValue(peer.Token, out Presence? live) && live.Peer != peer)
                throw new ArgumentException("Stale connection");
            Session session = sessions[peer.Token];
            if (message.Tag == "CATALOG")
            {
                peer.Send(Wire.Encode("ERR", ("code", "400"), ("text", "UNSUPPORTED_COMMAND")));
                return;
            }
            Command(session, message, raw);
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or FormatException
            or XmlException or JsonException or OverflowException)
        {
            peer.Send(Wire.Encode("ERR", ("code", "400"), ("text", error.Message)));
            // Invalid input cannot leave a connected seat with speculative state.
            Disconnected(peer); peer.Complete();
        }
    }
    public string IssueLocalId(string publicName, string gender)
    {
        if (gender is not ("M" or "F")) throw new ArgumentException("Invalid gender");
        if (string.IsNullOrWhiteSpace(publicName) || Encoding.UTF8.GetByteCount(publicName) > 48 || publicName.Any(char.IsControl))
            throw new ArgumentException("Invalid public name");
        if (accounts.Count >= 10000) throw new ArgumentException("账号容量已满");
        string loginId = NewOriginLoginId();
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        string saltHex = Convert.ToHexString(salt);
        string hashHex = Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(secret, salt, 210000, HashAlgorithmName.SHA256, 32));
        store.InTransaction(tx => tx.InsertRegisteredPlayer(loginId, publicName, gender, saltHex, hashHex));
        accounts.Add(loginId, new Account { Id = loginId, Nickname = publicName, Salt = saltHex, PasswordHash = hashHex });
        return loginId;
    }

    private string NewOriginLoginId()
    {
        const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        for (int attempt = 0; attempt < 32; ++attempt)
        {
            string head = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
            if (head == "00000000") continue;
            char[] tail = new char[8];
            byte[] bytes = RandomNumberGenerator.GetBytes(8);
            for (int i = 0; i < 8; ++i) tail[i] = alphabet[bytes[i] % alphabet.Length];
            string id = "ID" + head + "-" + new string(tail);
            if (store.FindByLoginId(id) is null && !accounts.ContainsKey(id)) return id;
        }
        throw new InvalidOperationException("Unable to issue login id");
    }

    // A02: production TCP tid=w0 uses origin Windows HELO/AUTH/PXR.
    // Legacy TENHOU-PLATFORM remains only for HELO without tid=w0 until I01.
    // AllowOriginWindowsHelo is retained so A01 isolated tests still compile; production no longer gates on it.
    internal bool AllowOriginWindowsHelo { get; set; } = true;
    private bool IsOriginHelo(Peer peer, WireMessage message) =>
        peer.Browser || message.Get("tid") == "w0";

    internal static bool IsOriginLoginId(string id) =>
        id.Length == 19 && id.StartsWith("ID", StringComparison.Ordinal) && id[10] == '-'
        && id.Skip(2).Take(8).All(char.IsAsciiLetterOrDigit) && id.Skip(11).All(char.IsAsciiLetterOrDigit);

    private static bool IsWebLoginId(string id) =>
        IsOriginLoginId(id) && id.Skip(2).Take(8).All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')
        && !id.StartsWith("ID00000000", StringComparison.Ordinal);

    private void OriginHelo(Peer peer, WireMessage message)
    {
        peer.Hello = true;
        string name = message.Get("name");
        string gender = message.Get("sx") == "F" ? "F" : "M";
        // gpid is a resume hint only. Ownership is decided by the login id or guest admission.
        string gpid = message.Get("gpid");
        bool guest = name == "NoName";
        if (!guest)
        {
            bool accepted = peer.Browser ? IsWebLoginId(name) : IsOriginLoginId(name);
            if (!accepted || store.FindByLoginId(name) is null || !accounts.ContainsKey(name))
                throw new ArgumentException("Invalid login id");
        }
        string token;
        if (guest)
        {
            if (sessions.Count >= 10000) throw new ArgumentException("会话容量已满");
            token = Token();
            sessions.Add(token, new Session { Token = token, GuestName = "NoName", Gender = gender });
            presence.Add(token, new Presence());
        }
        else
        {
            token = sessions.Values.FirstOrDefault(s => s.Account == name)?.Token ?? "";
            if (token.Length == 0)
            {
                if (sessions.Count >= 10000) throw new ArgumentException("会话容量已满");
                token = Token();
                sessions.Add(token, new Session { Token = token, Account = name, Gender = gender });
                presence.Add(token, new Presence());
            }
            else if (presence[token].Peer is not null && !OriginTableLive(sessions[token], out _))
                throw new ArgumentException("该账号已在其他窗口登录");
            sessions[token].Gender = gender;
        }
        if (!guest && TryBeginOriginRestore(peer, sessions[token], gpid)) return;
        if (!guest && presence[token].Peer is not null) throw new ArgumentException("该账号已在其他窗口登录");
        string resumeToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        if (sessions[token].ResumeTokenHash.Length == 0)
            sessions[token].ResumeTokenHash = HashResumeToken(resumeToken);
        OriginHand hand = new() { Bound = true, Web = peer.Browser, ResumeToken = resumeToken };
        originHands[peer.Id] = hand;
        AttachOriginSession(peer, sessions[token]);
        Dictionary<string, string> hello = OriginHelloFields(sessions[token]);
        if (!peer.Browser && !guest)
        {
            hand.Challenge = NewAuthChallenge();
            hand.AwaitAuth = true;
            hello["auth"] = hand.Challenge;
        }
        SendPeer(peer, Wire.Encode("HELO", hello));
        if (!hand.AwaitAuth) SendLobbyCounts(OriginRankedLobby, [sessions[token]]);
    }

    private void OriginRelogin(Peer peer, WireMessage message)
    {
        Session session = sessions[peer.Token];
        if (session.Account.Length > 0 && message.Get("name") != session.Account)
            throw new ArgumentException("Invalid login id");
        if (session.Table.Length > 0)
        {
            if (!tables.TryGetValue(session.Table, out Table? table) || !table.Match.IsComplete)
                throw new ArgumentException("Match is still attached");
            string id = session.Table;
            session.Table = "";
            if (originFifos.TryGetValue(session.OriginLobby, out FifoScheduler? fifo)) fifo.LeaveSeat(session.Token);
            if (sessions.Values.All(item => item.Table != id)) ReleaseOriginTable(id);
        }
        AdmitOriginFifo(session);
        EnsureOriginFifo(session.OriginLobby).SetInLobby(session.Token, session.Table.Length == 0);
        OriginHand hand = originHands[peer.Id];
        hand.AwaitAuth = false;
        Dictionary<string, string> hello = OriginHelloFields(session);
        SendPeer(peer, Wire.Encode("HELO", hello));
        SendLobbyCounts(OriginRankedLobby, [session]);
        Save();
    }

    private void AttachOriginSession(Peer peer, Session session)
    {
        Presence current = presence[session.Token];
        if (current.Peer is not null && current.Peer != peer) throw new ArgumentException("该账号已在其他窗口登录");
        current.Origin = true; current.LobbyEpoch = 1; current.Reservations.Clear();
        session.OriginLobby = OriginRankedLobby; session.PracticePanel = false; session.Room = 0;
        ++current.Generation;
        peer.Token = session.Token; peer.Login = session.Account.Length == 0 ? "NoName" : session.Account;
        current.Peer = peer; current.Presentation = peer.Presentation; current.Exited = false;
        NewLoginOriginFifo(session);
        Save();
    }

    private Dictionary<string, string> OriginHelloFields(Session session)
    {
        string uname = session.Account.Length == 0 ? session.GuestName : session.Account;
        string pf = "0,0,1500,0,0,0,0,0,0,0,0,0,0,0";
        if (session.Account.Length > 0 && accounts.TryGetValue(session.Account, out Account? account))
        {
            Rank four = account.Ranks[0], three = account.Ranks[1];
            pf = four.Level + "," + four.Points + "," + four.Rating.ToString(CultureInfo.InvariantCulture) + ",0,0,0,0,0,"
                + four.Games + ",0,0,0,0,0";
            string pf3 = three.Level + "," + three.Points + "," + three.Rating.ToString(CultureInfo.InvariantCulture) + ",0,0,0,0,0,"
                + three.Games + ",0,0,0,0,0";
            return new Dictionary<string, string>
            {
                ["uname"] = uname, ["PF4"] = pf, ["PF3"] = pf3,
                ["expire"] = account.MembershipUntil?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "",
                ["expiredays"] = MembershipDays(account, originClock.GetUtcNow()).ToString(CultureInfo.InvariantCulture),
                ["opt"] = "0"
            };
        }
        return new Dictionary<string, string>
        {
            ["uname"] = uname, ["PF4"] = pf, ["PF3"] = pf, ["expire"] = "", ["expiredays"] = "0", ["opt"] = "0"
        };
    }

    private void OriginAuth(Peer peer, WireMessage message)
    {
        if (!originHands.TryGetValue(peer.Id, out OriginHand? hand) || hand.Web || !hand.AwaitAuth)
            throw new ArgumentException("AUTH not expected");
        string expected = AuthResponse(hand.Challenge);
        string actual = message.Get("val");
        if (actual.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected)))
            throw new ArgumentException("AUTH rejected");
        hand.AwaitAuth = false;
        SendLobbyCounts(OriginRankedLobby, [sessions[peer.Token]]);
    }

    private void OriginProfile(Peer peer, WireMessage message)
    {
        if (peer.Token.Length == 0 || !originHands.ContainsKey(peer.Id))
            throw new ArgumentException("Authentication required");
        if (originHands[peer.Id].AwaitAuth) throw new ArgumentException("AUTH required");
        _ = message.Attributes.ContainsKey("V") ? message.Get("V") : message.Get("v");
        peer.Send(Wire.Encode("RANKING", ("v2", "0,0,0,0,0,,0,0,0,0,0,0,0,0,0")));
    }

    private void OriginCapsCompat(Peer peer, WireMessage message, OriginHand hand)
    {
        if (hand.AwaitAuth) throw new ArgumentException("AUTH required");
        Session session = sessions[peer.Token];
        Presence current = presence[session.Token];
        current.Origin = true;
        session.OriginLobby = OriginRankedLobby; session.PracticePanel = false; session.Room = 0;
        peer.Send(Wire.Encode("SESSION", ("token", session.Token), ("rid", session.LastRequest),
            ("resume_token", hand.ResumeToken), ("panel", "ranked"),
            ("seated", session.Table.Length == 0 ? "0" : "1")));
        Lobby(session);
    }

    private static string NewAuthChallenge()
    {
        byte[] prefix = RandomNumberGenerator.GetBytes(8);
        char[] digits = new char[8];
        for (int i = 0; i < 8; ++i) digits[i] = (char)('0' + prefix[i] % 10);
        return new string(digits) + "-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
    }

    private static readonly uint[] AuthTable =
    [
        4129170786u, 3225465664u, 643717713u, 3921069994u,
        3593408605u, 38016083u, 2763975236u, 3634488961u, 3889429448u, 568446438u, 3275163606u, 4107603335u
    ];

    internal static string AuthResponse(string challenge)
    {
        if (challenge.Length != 17 || challenge[8] != '-') return challenge;
        uint index = uint.Parse("2" + challenge.Substring(2, 6), CultureInfo.InvariantCulture) % (60u - challenge[7]);
        uint value = Convert.ToUInt32(challenge[9..], 16) ^ AuthTable[index];
        return challenge[..9] + value.ToString("x8", CultureInfo.InvariantCulture);
    }

    private void Authenticate(Peer peer, WireMessage message)
    {
        if (message.Get("version") != "1") throw new ArgumentException("Protocol version mismatch");
        string token = message.Get("token"); bool register = message.Get("register") == "1";
        if (peer.Login != "NoName")
        {
            if (register)
            {
                if (accounts.ContainsKey(peer.Login)) throw new ArgumentException("账号已存在");
                if (accounts.Count >= 10000) throw new ArgumentException("账号容量已满");
                // Account creation follows admission checks so a rejected login cannot reserve an id.
                if (sessions.Count >= 10000) throw new ArgumentException("会话容量已满");
                accounts.Add(peer.Login, Account.Create(peer.Login, message.Get("nickname"), message.Get("password")));
            }
            else if (!accounts.TryGetValue(peer.Login, out Account? account) || !account.Verify(message.Get("password")))
                throw new ArgumentException("账号或密码错误");
            token = sessions.Values.FirstOrDefault(s => s.Account == peer.Login)?.Token ?? "";
        }
        else if (register) throw new ArgumentException("NoName不能注册为账号");
        else if (token.Length > 0 && (!sessions.TryGetValue(token, out Session? guest) || guest.Account.Length > 0))
            // A cached guest token is only a recovery hint. A reset server or a
            // previous account login must not prevent one-click NoName admission.
            token = "";
        if (token.Length == 0)
        {
            if (sessions.Count >= 10000) throw new ArgumentException("会话容量已满");
            token = Token(); sessions.Add(token, new Session { Token = token, Account = peer.Login == "NoName" ? "" : peer.Login,
                Gender = message.Get("sx") == "F" ? "F" : "M" }); presence.Add(token, new Presence());
        }
        var session = sessions[token];
        if (presence[token].Peer is not null) throw new ArgumentException("该账号已在其他窗口登录");
        string resumeToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        session.ResumeTokenHash = HashResumeToken(resumeToken);
        AttachSession(peer, session, true, message.Get("presentation") == "1",
            message.Get("resume") == "1", resumeToken);
    }

    private static string HashResumeToken(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    private void ResumePlatformSession(Peer peer, WireMessage message)
    {
        string token = message.Get("token", message.Get("resume_token"));
        Session? session = null;
        if (token.Length == 64 && token.All(c => char.IsAsciiHexDigitLower(c)))
        {
            string hash = HashResumeToken(token);
            session = sessions.Values.FirstOrDefault(s => s.ResumeTokenHash == hash);
        }
        if (session is null || presence[session.Token].Peer is not null)
        {
            peer.Send(Wire.Encode("RESUMEREJECTED", ("reason", session is null ? "InvalidCredential" : "SessionInUse")));
            return;
        }
        AttachSession(peer, session, true, message.Get("presentation") == "1", true, token);
    }

    private void AttachSession(Peer peer, Session session, bool origin, bool presentation, bool resume, string resumeToken)
    {
        string token = session.Token;
        Presence current = presence[token];
        if (current.Peer is not null) throw new ArgumentException("该账号已在其他窗口登录");
        _ = origin;
        session.PracticePanel = false; session.Room = 0; session.OriginLobby = OriginRankedLobby;
        current.Origin = true; current.LobbyEpoch = 1;
        ++current.Generation;
        if (resume && session.Table.Length == 0)
            ResumeOriginFifo(session);
        else
            NewLoginOriginFifo(session);
        peer.Token = token; peer.Presentation = presentation;
        current.Peer = peer; current.Presentation = peer.Presentation; current.Exited = false;
        Save();
        Send(token, Wire.Encode("SESSION", ("token", token), ("rid", session.LastRequest),
            ("resume_token", resumeToken), ("panel", "ranked"),
            ("seated", session.Table.Length == 0 ? "0" : "1")));
        Lobby(session);
        if (sessions[token].Table.Length > 0)
        { Table table = tables[sessions[token].Table]; Restore(table, token); Resume(table); }
    }
    private void Catalog(Peer peer)
    {
        peer.Send(Wire.Encode("CATALOGBEGIN", ("version", "1")));
        foreach (IRuleSet rule in rules.Rules)
        {
            RuleDescriptor descriptor = rule.Descriptor;
            peer.Send(Wire.Encode("RULE", ("id", descriptor.Id), ("name", descriptor.Name), ("presentation", descriptor.Presentation), ("version", descriptor.Version)));
            foreach (RuleSetting field in descriptor.Settings)
            {
                peer.Send(Wire.Encode("RULEFIELD", ("rule", descriptor.Id), ("key", field.Key), ("label", field.Label),
                    ("default", field.Default), ("min", field.Minimum?.ToString(CultureInfo.InvariantCulture) ?? ""),
                    ("max", field.Maximum?.ToString(CultureInfo.InvariantCulture) ?? ""), ("step", field.Step)));
                foreach (SettingChoice choice in field.Choices)
                    peer.Send(Wire.Encode("RULECHOICE", ("rule", descriptor.Id), ("key", field.Key), ("value", choice.Value), ("label", choice.Label)));
            }
        }
        foreach (QueueDefinition queue in queues.Values)
        {
            IMatchPresentation presentation = presentations.Create(rules.Get(queue.Rule).Descriptor, queue.Options);
            peer.Send(Wire.Encode("QUEUEDEF", ("id", queue.Id), ("name", queue.Name), ("rule", queue.Rule), ("type", presentation.DisplayFlags)));
        }
        peer.Send(Wire.Encode("CATALOGEND"));
    }
    private void Profile(Session session)
    {
        Dictionary<string, string> attrs = new() { ["account"] = session.Account, ["nickname"] = Name(session.Token) };
        if (session.Account.Length > 0)
        {
            Account account = accounts[session.Account]; attrs["played"] = account.Played.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < 2; ++i)
            {
                string n = i == 0 ? "4" : "3"; Rank rank = account.Ranks[i];
                attrs["grade" + n] = rank.Name; attrs["points" + n] = rank.Points.ToString(CultureInfo.InvariantCulture);
                attrs["target" + n] = rank.Target.ToString(CultureInfo.InvariantCulture); attrs["games" + n] = rank.Games.ToString(CultureInfo.InvariantCulture);
                attrs["rating" + n] = rank.Rating.ToString(CultureInfo.InvariantCulture);
                if (presence[session.Token].Origin)
                {
                    attrs["dan" + n] = rank.Level.ToString(CultureInfo.InvariantCulture);
                    attrs["places" + n] = string.Join(',', rank.Places);
                }
            }
            if (presence[session.Token].Origin)
            {
                attrs["expiredays"] = MembershipDays(account, originClock.GetUtcNow()).ToString(CultureInfo.InvariantCulture);
                attrs["expire"] = account.MembershipUntil?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "";
            }
        }
        Send(session.Token, Wire.Encode("PROFILE", attrs));
    }
    private string Name(string token) => sessions[token].Account.Length == 0 ? sessions[token].GuestName : accounts[sessions[token].Account].Nickname;
    private void Lobby(Session session, string rid = "")
    {
        OriginSnapshot(session, rid);
    }
    private void RoomSnapshot(Session session, string rid = "")
    {
        Room room = rooms[session.Room]; Dictionary<string, string> attrs = new(room.Options)
        {
            ["rule"] = room.Rule, ["room"] = room.Number.ToString(CultureInfo.InvariantCulture), ["revision"] = room.Revision.ToString(CultureInfo.InvariantCulture),
            ["owner"] = room.Owner == session.Token ? "1" : "0", ["rid"] = rid,
            ["type"] = presentations.Create(rules.Get(room.Rule).Descriptor, room.Options).DisplayFlags.ToString(CultureInfo.InvariantCulture)
        };
        var members = sessions.Values.Where(s => s.Room == room.Number).ToArray();
        attrs["members"] = members.Length.ToString(CultureInfo.InvariantCulture);
        attrs["ready"] = members.Count(s => presence[s.Token].Queued).ToString(CultureInfo.InvariantCulture);
        attrs["queued"] = presence[session.Token].Queued ? "1" : "0";
        attrs["full_table"] = room.FullTable ? "1" : "0";
        if (room.Options.TryGetValue("match_type", out string? matchType)) attrs["match_type"] = matchType;
        if (room.Options.TryGetValue("length", out string? length)) attrs["length"] = length;
        Send(session.Token, Wire.Encode("ROOM", attrs));
    }
}
