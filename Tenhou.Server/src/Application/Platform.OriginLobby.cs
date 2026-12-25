using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Application;

public sealed partial class Platform
{
    private const string OriginRankedLobby = "L0000";
    private const string OriginRankedWireLobby = "0";
    private const int TierBits = 0xA0;
    private sealed record RankedRule(int Slot, int Tier, RiichiOptions Options);
    private static readonly Dictionary<int, RankedRule> OriginTypes = CreateOriginTypes();
    private readonly Dictionary<string, ContestSettings> contests;
    private readonly TimeProvider originClock;
    private readonly Dictionary<string, FifoScheduler> originFifos = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> originFifoTableIds = new(StringComparer.Ordinal);
    private readonly List<Table> originPendingGo = [];
    private readonly List<string> originFixtureIds = [];
    private long nextLobbyCounts;
    private bool originMatching;
    private bool originMatchPending;
    private bool originDeferGo;
    private bool originStorageFault;
    private bool originRecovering;
    private int originFixtureTables;

    private static Dictionary<int, RankedRule> CreateOriginTypes()
    {
        (int Type, int Slot, int Stride)[] slots =
        [
            (0x7, 3, 16), (0xF, 7, 16), (0x1, 0, 16), (0x9, 4, 16),
            (0x41, 8, 16), (0x49, 12, 16),
            (0x11, 64, 2), (0x19, 65, 2), (0x51, 72, 2), (0x59, 73, 2)
        ];
        int[] tiers = [0, 0x80, 0x20, 0xA0];
        Dictionary<int, RankedRule> result = [];
        for (int tier = 0; tier < tiers.Length; ++tier)
        foreach (var (type, slot, stride) in slots)
        {
            bool three = (type & 0x10) != 0;
            result.Add(type | tiers[tier], new RankedRule(slot + tier * stride, tier, new RiichiOptions
            {
                MatchType = three ? "standard3" : "standard4",
                Length = (type & 8) != 0 ? "south" : "east",
                Time = (type & 0x40) != 0 ? "3+5" : "5+20",
                Fast = (type & 0x40) != 0,
                OpenTanyao = (type & 4) == 0,
                RedCount = (type & 2) != 0 ? 0 : three ? 2 : 3,
                Starting = three ? 35000 : 25000,
                Target = three ? 40000 : 30000
            }));
        }
        return result;
    }

    // Origin clients speak decimal lobby numbers. Internal L0000 stays on sessions and tables.
    private static string OriginWireLobby(string lobby) =>
        lobby == OriginRankedLobby ? OriginRankedWireLobby : lobby;
    private static bool IsContest(string id) => id.Length == 9 && id[0] == 'C' && id.Skip(1).All(char.IsAsciiDigit);
    // Load still recognizes historical contest/private lobby ids so offline data definitions remain readable.
    private static bool IsOriginLobby(string id) => IsContest(id) || id == OriginRankedLobby ||
        (id.Length == 5 && id[0] == 'L' && id[1] != '0' && id.Skip(1).All(char.IsAsciiDigit));
    private static int MembershipDays(Account? account, DateTimeOffset now) =>
        account?.MembershipUntil is DateTimeOffset until ? (int)Math.Max(0, Math.Ceiling((until - now).TotalDays)) : 0;
    private Account? LobbyAccount(Session session) => accounts.GetValueOrDefault(session.Account);
    private static bool IsRegistered(Session session, ContestSettings contest) => contest.JoinFee == 0 ||
        (session.ContestEntries.TryGetValue(contest.Id, out DateTimeOffset startsAt) && startsAt == contest.StartsAt);
    private static bool ContestBlocked(ContestSettings contest, Account? account, DateTimeOffset now) =>
        (contest.PremiumOnly && MembershipDays(account, now) == 0) || (contest.JoinFee > 0 && account is null);

    private string ReservationRejection(Session session, int type, DateTimeOffset now)
    {
        if (!OriginTypes.TryGetValue(type, out RankedRule? rule)) return "UNSUPPORTED_TYPE";
        string lobby = session.OriginLobby;
        Account? account = LobbyAccount(session);
        if (IsContest(lobby))
        {
            if (!contests.TryGetValue(lobby, out ContestSettings? contest) || now >= contest.EndsAt) return "CLOSED";
            if (contest.Type != type) return "UNSUPPORTED_TYPE";
            if (ContestBlocked(contest, account, now)) return "INELIGIBLE";
            if (!IsRegistered(session, contest)) return "REGISTER_FIRST";
            return now < contest.StartsAt ? "BEFORE_START" : "";
        }
        if (lobby != OriginRankedLobby) return "UNSUPPORTED_LOBBY";
        if (account is null) return "ACCOUNT_REQUIRED";
        Rank rank = account.Ranks[rule.Options.Players == 3 ? 1 : 0];
        bool special = rank.Level >= 13 && rank.Rating >= 1800;
        bool phoenix = rank.Level >= 16 && rank.Rating >= 2000;
        bool eligible = rule.Tier switch
        {
            0 => !special,
            1 => (rank.Level >= 9 || MembershipDays(account, now) >= 60) && !phoenix,
            2 => special,
            3 => phoenix,
            _ => false
        };
        return eligible ? "" : "INELIGIBLE";
    }

    private void OriginSnapshot(Session session, string rid)
    {
        Presence current = presence[session.Token];
        Send(session.Token, Wire.Encode("CHAT", ("lobby", session.OriginLobby), ("epoch", current.LobbyEpoch), ("rid", rid),
            ("seated", session.Table.Length == 0 ? 0 : 1)));
        SendContest(session);
        SendReservations(session);
        SendLobbyCounts(session.OriginLobby, [session]);
        Profile(session);
    }

    private void SendContest(Session session)
    {
        if (!contests.TryGetValue(session.OriginLobby, out ContestSettings? contest)) return;
        bool blocked = ContestBlocked(contest, LobbyAccount(session), originClock.GetUtcNow());
        Send(session.Token, Wire.Encode("CS", ("lobby", contest.Id), ("epoch", presence[session.Token].LobbyEpoch),
            ("title", contest.Title), ("players", OriginTypes[contest.Type].Options.Players), ("rule", contest.Type),
            ("premiumonly", contest.PremiumOnly ? 1 : 0), ("joinfee", contest.JoinFee),
            ("registered", IsRegistered(session, contest) ? 1 : 0), ("blocked", blocked ? 1 : 0),
            ("start", contest.StartsAt.ToUnixTimeSeconds()), ("end", contest.EndsAt.ToUnixTimeSeconds()),
            ("now", originClock.GetUtcNow().ToUnixTimeSeconds())));
    }

    private void SendReservations(Session session, string rid = "", string code = "")
    {
        Presence current = presence[session.Token];
        Send(session.Token, Wire.Encode("RESERVATIONS", ("lobby", session.OriginLobby), ("epoch", current.LobbyEpoch),
            ("types", string.Join(',', current.Reservations.Keys.Order())), ("rid", rid), ("code", code)));
    }

    private bool OriginCommand(Session session, WireMessage message)
    {
        string tag = message.Tag;
        if (tag is not ("CHAT" or "CS" or "JOIN" or "CSREG" or "LOBBY"))
            return false;
        // Identity/GO is already enqueued if the final seat won the race with cancellation.
        if (session.Table.Length > 0) return true;
        Presence current = presence[session.Token];
        string rid = OptionalRid(message);
        if (tag != "JOIN")
        {
            RejectOriginRequest(session, rid, "UNSUPPORTED_COMMAND");
            return true;
        }
        originDeferGo = true;
        string code = "";
        if (message.Attributes.ContainsKey("lobby") && message.Get("lobby") != session.OriginLobby)
            code = "STALE_LOBBY";
        else if (message.Attributes.ContainsKey("epoch") &&
            (!int.TryParse(message.Get("epoch"), NumberStyles.None, CultureInfo.InvariantCulture, out int epoch) || epoch != current.LobbyEpoch))
            code = "STALE_LOBBY";
        else if (!message.Attributes.ContainsKey("type") && !message.Attributes.ContainsKey("t"))
            CancelAllOriginFifo(session);
        else if (!TryReadOriginJoin(message, out int type, out code))
        { }
        else
        {
            code = ReservationRejection(session, type, originClock.GetUtcNow());
            if (code.Length == 0) code = JoinOriginFifo(session, type);
        }
        SendReservations(session, rid, code);
        if (code.Length > 0) SendJoinRejection(session, code);
        MatchmakeOrigin();
        originDeferGo = false;
        FlushOriginGo();
        SendLobbyCounts(session.OriginLobby, OriginVisitors().Where(s => s.OriginLobby == session.OriginLobby));
        return true;
    }

    private static string OptionalRid(WireMessage message) =>
        message.Attributes.ContainsKey("rid") && int.TryParse(message.Get("rid"), NumberStyles.None, CultureInfo.InvariantCulture, out int rid) && rid >= 1
            ? rid.ToString(CultureInfo.InvariantCulture) : "";

    private static bool TryReadOriginJoin(WireMessage message, out int type, out string code)
    {
        type = 0;
        code = "";
        if (!message.Attributes.ContainsKey("t"))
        {
            code = "UNSUPPORTED_TYPE";
            return false;
        }
        string[] fields = message.Get("t").Split(',');
        if (fields.Length != 2 ||
            !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out int lobby) ||
            !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out type))
        {
            code = "UNSUPPORTED_TYPE";
            return false;
        }
        if (lobby != 0)
        {
            code = "STALE_LOBBY";
            return false;
        }
        return true;
    }

    private void RejectOriginRequest(Session session, string rid, string code)
    {
        SendReservations(session, rid, code);
        SendJoinRejection(session, code);
    }

    private void SendJoinRejection(Session session, string code)
    {
        if (presence[session.Token].Peer is not Peer peer || !peer.Browser) return;
        Send(session.Token, Wire.Encode("ERR", ("code", "400"), ("text", code)));
    }

    private string RegisterContest(Session session)
    {
        DateTimeOffset now = originClock.GetUtcNow();
        if (!contests.TryGetValue(session.OriginLobby, out ContestSettings? contest) || now >= contest.EndsAt) return "CLOSED";
        if (ContestBlocked(contest, LobbyAccount(session), now)) return "INELIGIBLE";
        if (!IsRegistered(session, contest))
        {
            foreach (string id in session.ContestEntries.Keys.Where(id => !contests.ContainsKey(id)).ToArray())
                session.ContestEntries.Remove(id);
            session.ContestEntries[contest.Id] = contest.StartsAt;
            Save();
        }
        SendContest(session);
        return "";
    }

    private IEnumerable<Session> OriginVisitors() => connections.Values
        .Where(peer => peer.Token.Length > 0 && presence[peer.Token].Origin)
        .Select(peer => sessions[peer.Token]).Where(s => s.Table.Length == 0);

    private string PruneReservations(Session session, DateTimeOffset now)
    {
        string rejection = "";
        var reservations = presence[session.Token].Reservations;
        foreach (int type in reservations.Keys.ToArray())
        {
            string code = ReservationRejection(session, type, now);
            if (code.Length == 0) continue;
            CancelOriginFifo(session, type);
            rejection = code;
        }
        SyncOriginReservations(session);
        return rejection;
    }

    private void MatchmakeOrigin()
    {
        if (originMatching)
        {
            originMatchPending = true;
            return;
        }
        originMatching = true;
        try
        {
            do
            {
                originMatchPending = false;
                DateTimeOffset now = originClock.GetUtcNow();
                foreach (Session session in OriginVisitors().ToArray())
                {
                    string code = PruneReservations(session, now);
                    if (code.Length == 0) continue;
                    SendContest(session);
                    SendReservations(session, code: code);
                }
                SyncOriginCapacity();
                if (!originStorageFault)
                {
                    foreach (FifoScheduler fifo in originFifos.Values)
                        if (fifo.StorageFault) fifo.RecoverStorage();
                }
                MapOriginFifoTables();
            } while (originMatchPending && !originStorageFault);
        }
        finally
        {
            originMatching = false;
        }
    }

    private void TickOrigin()
    {
        DateTimeOffset now = originClock.GetUtcNow();
        bool eligibilityChanged = OriginVisitors().Any(session =>
            presence[session.Token].Reservations.Keys.Any(type => ReservationRejection(session, type, now).Length > 0));
        if (eligibilityChanged) MatchmakeOrigin();
        if (Now < nextLobbyCounts) return;
        nextLobbyCounts = Now + 1000;
        foreach (var room in OriginVisitors().GroupBy(s => s.OriginLobby))
            SendLobbyCounts(room.Key, room);
    }

    private void SendLobbyCounts(string lobby, IEnumerable<Session> recipients)
    {
        int[] n = new int[4], j = new int[113], g = new int[113];
        foreach (Session visitor in OriginVisitors().Where(s => s.OriginLobby == lobby))
        {
            ++n[0];
            var requests = presence[visitor.Token].Reservations;
            if (requests.Count > 0) ++n[2];
            foreach (int type in requests.Keys) ++j[OriginTypes[type].Slot];
        }
        foreach (Table table in tables.Values.Where(t => t.Record.OriginLobby == lobby && !t.Match.IsComplete))
        {
            ++g[OriginTypes[table.Record.ReservationType].Slot];
            n[0] += table.Record.Humans.Count(t => presence[t].Peer is not null);
        }
        string totals = string.Join(',', n), waiting = string.Join(',', j), games = string.Join(',', g);
        foreach (Session session in recipients)
            Send(session.Token, Wire.Encode("LN", ("lobby", OriginWireLobby(lobby)), ("epoch", presence[session.Token].LobbyEpoch),
                ("n", totals), ("j", waiting), ("g", games)));
    }

    private void InitOriginFifo()
    {
        EnsureOriginFifo(OriginRankedLobby);
        foreach (Session session in sessions.Values)
        {
            session.OriginLobby = OriginRankedLobby;
            session.PracticePanel = false;
            session.Room = 0;
            if (!presence.TryGetValue(session.Token, out Presence? current)) continue;
            current.Origin = true;
            AdmitOriginFifo(session);
        }
        foreach (Table table in tables.Values.Where(t => t.Record.OriginLobby.Length > 0))
            BindLoadedOriginTable(table);
        SyncOriginCapacity();
    }

    private FifoScheduler EnsureOriginFifo(string lobby)
    {
        if (originFifos.TryGetValue(lobby, out FifoScheduler? existing)) return existing;
        FifoScheduler fifo = new(settings.MaxTables);
        if (lobby == OriginRankedLobby)
        {
            foreach ((int type, RankedRule rule) in OriginTypes)
                fifo.RegisterType(new FifoTypeSpec(type, rule.Options.Players, rule.Slot));
        }
        fifo.SetCommitHandler(candidate => CommitOriginCandidate(lobby, candidate));
        originFifos.Add(lobby, fifo);
        return fifo;
    }

    private void AdmitOriginFifo(Session session)
    {
        Presence current = presence[session.Token];
        FifoScheduler fifo = EnsureOriginFifo(session.OriginLobby);
        bool eligible = session.Account.Length > 0;
        fifo.Admit(session.Token, current.Generation, eligible, session.Table.Length == 0);
        SyncOriginReservations(session);
    }

    private void NewLoginOriginFifo(Session session)
    {
        Presence current = presence[session.Token];
        foreach (FifoScheduler other in originFifos.Values) other.NewLogin(session.Token, current.Generation, session.Account.Length > 0);
        AdmitOriginFifo(session);
        FifoScheduler fifo = EnsureOriginFifo(session.OriginLobby);
        fifo.NewLogin(session.Token, current.Generation, session.Account.Length > 0);
        fifo.SetInLobby(session.Token, session.Table.Length == 0);
        current.Reservations.Clear();
        SyncOriginReservations(session);
    }

    private void ResumeOriginFifo(Session session)
    {
        Presence current = presence[session.Token];
        AdmitOriginFifo(session);
        FifoScheduler fifo = EnsureOriginFifo(session.OriginLobby);
        fifo.Resume(session.Token, current.Generation);
        MapOriginFifoTables();
        SyncOriginReservations(session);
        MatchmakeOrigin();
    }

    private void DisconnectOriginFifo(Session session, long generation)
    {
        if (!originFifos.TryGetValue(session.OriginLobby, out FifoScheduler? fifo)) return;
        fifo.Disconnect(session.Token, generation);
        SyncOriginReservations(session);
        MatchmakeOrigin();
    }

    private string JoinOriginFifo(Session session, int type)
    {
        Presence current = presence[session.Token];
        FifoScheduler fifo = EnsureOriginFifo(session.OriginLobby);
        fifo.Admit(session.Token, current.Generation, session.Account.Length > 0, true);
        fifo.SetTypeEligible(session.Token, type, true);
        FreezeOriginCapacity();
        FifoEventResult joined = fifo.Join(session.Token, type, current.Generation);
        MapOriginFifoTables();
        SyncOriginReservations(session);
        return joined.Accepted || joined.Duplicate ? "" : joined.Code;
    }

    private void FreezeOriginCapacity()
    {
        foreach (FifoScheduler fifo in originFifos.Values)
            if (fifo.MaxTables != fifo.OccupiedTables) fifo.SetCapacity(fifo.OccupiedTables);
    }

    private void CancelAllOriginFifo(Session session)
    {
        if (originFifos.TryGetValue(session.OriginLobby, out FifoScheduler? fifo))
            fifo.CancelAll(session.Token);
        currentReservationsClear(session);
        SyncOriginReservations(session);
    }

    private void CancelOriginFifo(Session session, int type)
    {
        if (originFifos.TryGetValue(session.OriginLobby, out FifoScheduler? fifo))
            fifo.Cancel(session.Token, type);
        SyncOriginReservations(session);
    }

    private void currentReservationsClear(Session session) => presence[session.Token].Reservations.Clear();

    private void SyncOriginReservations(Session session)
    {
        Presence current = presence[session.Token];
        current.Reservations.Clear();
        if (!originFifos.TryGetValue(session.OriginLobby, out FifoScheduler? fifo)) return;
        foreach (int type in OriginTypes.Keys)
        {
            if (fifo.TryGetSequence(session.Token, type, out long sequence))
                current.Reservations[type] = sequence;
        }
    }

    private int OriginOccupiedCapacity() => tables.Count + originFixtureTables;

    private void SyncOriginCapacity()
    {
        int remaining = Math.Max(0, settings.MaxTables - OriginOccupiedCapacity());
        foreach (FifoScheduler fifo in originFifos.Values)
        {
            int next = fifo.OccupiedTables + remaining;
            if (fifo.MaxTables != next) fifo.SetCapacity(next);
        }
    }

    private FifoCommitOutcome CommitOriginCandidate(string lobby, FifoCandidate candidate)
    {
        _ = lobby;
        if (OriginOccupiedCapacity() >= settings.MaxTables)
            throw new InvalidOperationException("Origin commit exceeded table capacity");
        if (!OriginTypes.TryGetValue(candidate.Type, out RankedRule? rule) || candidate.PlayerIds.Count != rule.Options.Players)
            throw new InvalidOperationException("Origin commit candidate is invalid");
        Session[] seats = candidate.PlayerIds.Select(id => sessions[id]).ToArray();
        if (seats.Any(s => s.Table.Length > 0 || presence[s.Token].Peer is null || s.OriginLobby != lobby))
            throw new InvalidOperationException("Origin commit candidate is no longer eligible");
        Table table = CreateTable(new TableRecord
        {
            Id = Guid.NewGuid().ToString("N"), Rule = "riichi", RuleVersion = rules.Get("riichi").Descriptor.Version,
            Options = rule.Options.ToSettings(), Humans = seats.Select(s => s.Token).ToList(),
            Ranked = lobby == OriginRankedLobby, OriginLobby = lobby, ReservationType = candidate.Type
        });
        try
        {
            CommitTable(table, notify: !originDeferGo);
            if (originDeferGo) originPendingGo.Add(table);
            return FifoCommitOutcome.Succeeded;
        }
        catch (Exception)
        {
            if (store.GetTable(table.Record.Id) is not null)
            {
                if (!tables.ContainsKey(table.Record.Id)) BindCommittedOriginTable(table);
                return FifoCommitOutcome.Succeeded;
            }
            originStorageFault = true;
            return FifoCommitOutcome.FailedUncommitted;
        }
    }

    private void MapOriginFifoTables()
    {
        foreach ((string lobby, FifoScheduler fifo) in originFifos)
        {
            foreach (FifoTableView view in fifo.Snapshot().Tables.Where(t => !t.Fixture))
            {
                Table? table = tables.Values.FirstOrDefault(t => t.Record.OriginLobby == lobby && t.Record.Humans.SequenceEqual(view.PlayerIds));
                if (table is not null) originFifoTableIds[table.Record.Id] = view.Id;
            }
        }
    }

    private void MoveOriginFifoLobby(Session session, string previousLobby)
    {
        Presence current = presence[session.Token];
        if (originFifos.TryGetValue(previousLobby, out FifoScheduler? previous))
            previous.SetInLobby(session.Token, false);
        AdmitOriginFifo(session);
        EnsureOriginFifo(session.OriginLobby).SetInLobby(session.Token, session.Table.Length == 0);
        current.Reservations.Clear();
    }

    private void BindCommittedOriginTable(Table table)
    {
        foreach (string token in table.Record.Humans)
        {
            sessions[token].Table = table.Record.Id;
            Presence current = presence[token];
            current.Queued = false; current.Exited = false; current.Reservations.Clear();
        }
        tables.Add(table.Record.Id, table);
    }

    private void BindLoadedOriginTable(Table table)
    {
        FifoScheduler fifo = EnsureOriginFifo(table.Record.OriginLobby);
        foreach (string token in table.Record.Humans)
        {
            if (!sessions.ContainsKey(token)) continue;
            fifo.Admit(token, presence[token].Generation, true, false);
        }
    }

    private void FlushOriginGo()
    {
        foreach (Table table in originPendingGo.ToArray())
        {
            if (!tables.ContainsKey(table.Record.Id)) continue;
            foreach (string token in table.Record.Humans) Identity(table, token);
        }
        originPendingGo.Clear();
    }

    private void RecoverOriginStorage()
    {
        if (originRecovering) return;
        originRecovering = true;
        try
        {
            originStorageFault = false;
            foreach (FifoScheduler fifo in originFifos.Values)
                if (fifo.StorageFault) fifo.RecoverStorage();
            MatchmakeOrigin();
            FlushOriginGo();
        }
        finally { originRecovering = false; }
    }

    private void LeaveCompletedTable(Session session)
    {
        string id = session.Table;
        session.Table = "";
        if (originFifos.TryGetValue(session.OriginLobby, out FifoScheduler? fifo))
            fifo.LeaveSeat(session.Token);
        if (sessions.Values.All(other => other.Table != id)) ReleaseOriginTable(id);
    }

    internal void ReleaseOriginTable(string tableId)
    {
        if (!tables.TryGetValue(tableId, out Table? table)) return;
        foreach (string token in table.Record.Humans)
        {
            if (!sessions.TryGetValue(token, out Session? session)) continue;
            if (session.Table == tableId) session.Table = "";
        }
        tables.Remove(tableId);
        if (table.Record.OriginLobby.Length > 0 && originFifos.TryGetValue(table.Record.OriginLobby, out FifoScheduler? fifo)
            && originFifoTableIds.Remove(tableId, out string? fifoId))
            fifo.ReleaseTable(fifoId);
        SyncOriginCapacity();
        MatchmakeOrigin();
        FlushOriginGo();
    }

    internal IReadOnlyList<string> TestOriginQueue(int type, string lobby = OriginRankedLobby) =>
        originFifos.TryGetValue(lobby, out FifoScheduler? fifo) ? fifo.QueuePlayers(type) : [];

    internal IReadOnlyList<long> TestOriginSequences(int type, string lobby = OriginRankedLobby) =>
        originFifos.TryGetValue(lobby, out FifoScheduler? fifo) ? fifo.QueueSequences(type) : [];

    internal int TestOriginGoCount { get; private set; }

    internal void TestOccupyOriginCapacity(int count)
    {
        for (int i = 0; i < count; ++i)
        {
            originFixtureTables++;
            originFixtureIds.Add("fixture-" + originFixtureTables.ToString(CultureInfo.InvariantCulture));
        }
        SyncOriginCapacity();
    }

    internal void TestReleaseOriginCapacity(int count)
    {
        int released = Math.Min(count, originFixtureTables);
        originFixtureTables -= released;
        if (released > 0) originFixtureIds.RemoveRange(originFixtureIds.Count - released, released);
        SyncOriginCapacity();
        MatchmakeOrigin();
        FlushOriginGo();
    }

    internal void TestRecoverOriginStorage()
    {
        StoreFault = null;
        RecoverOriginStorage();
    }

    internal void TestResumeOrigin(Peer peer, string token)
    {
        Session session = sessions[token];
        Presence current = presence[token];
        if (current.Peer is not null) throw new ArgumentException("该账号已在其他窗口登录");
        ++current.Generation;
        peer.Token = token; peer.Login = session.Account;
        current.Peer = peer; current.Origin = true; current.Exited = false;
        ResumeOriginFifo(session);
        Save();
    }

    internal void TestSetAccountRank(string login, int category, int level, double rating)
    {
        Account account = accounts[login];
        account.Ranks[category].Level = level;
        account.Ranks[category].Rating = rating;
        foreach (Session session in sessions.Values.Where(s => s.Account == login))
        {
            PruneReservations(session, originClock.GetUtcNow());
            SendReservations(session);
        }
        MatchmakeOrigin();
        FlushOriginGo();
    }
}
