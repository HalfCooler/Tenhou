using System;
using System.Collections.Generic;
using System.Linq;

namespace Tenhou.Server.Application;

public enum FifoCommitOutcome
{
    Succeeded,
    FailedUncommitted,
    Unknown
}

public sealed class FifoTypeSpec
{
    public FifoTypeSpec(int type, int players, int slot)
    {
        if (players is not (3 or 4)) throw new ArgumentOutOfRangeException(nameof(players));
        Type = type;
        Players = players;
        Slot = slot;
    }

    public int Type { get; }
    public int Players { get; }
    public int Slot { get; }
}

public sealed class FifoTicketView
{
    public FifoTicketView(string playerId, int type, long sequence, long sessionGeneration)
    {
        PlayerId = playerId;
        Type = type;
        Sequence = sequence;
        SessionGeneration = sessionGeneration;
    }

    public string PlayerId { get; }
    public int Type { get; }
    public long Sequence { get; }
    public long SessionGeneration { get; }
}

public sealed class FifoCandidate
{
    public FifoCandidate(int type, int players, long headSequence, IReadOnlyList<string> playerIds, IReadOnlyList<long> sequences)
    {
        Type = type;
        Players = players;
        HeadSequence = headSequence;
        PlayerIds = playerIds;
        Sequences = sequences;
    }

    public int Type { get; }
    public int Players { get; }
    public long HeadSequence { get; }
    public IReadOnlyList<string> PlayerIds { get; }
    public IReadOnlyList<long> Sequences { get; }
}

public sealed class FifoTableView
{
    public FifoTableView(string id, int type, IReadOnlyList<string> playerIds, bool fixture)
    {
        Id = id;
        Type = type;
        PlayerIds = playerIds;
        Fixture = fixture;
    }

    public string Id { get; }
    public int Type { get; }
    public IReadOnlyList<string> PlayerIds { get; }
    public bool Fixture { get; }
}

public sealed class FifoSnapshot
{
    public FifoSnapshot(
        IReadOnlyDictionary<int, IReadOnlyList<FifoTicketView>> queues,
        IReadOnlyList<FifoTableView> tables,
        IReadOnlyDictionary<string, IReadOnlyList<int>> reverseIndex,
        int occupiedTables,
        int maxTables,
        long nextSequence,
        int scheduleCount,
        int committedTables,
        bool frozen,
        bool storageFault,
        long virtualTimeMs)
    {
        Queues = queues;
        Tables = tables;
        ReverseIndex = reverseIndex;
        OccupiedTables = occupiedTables;
        MaxTables = maxTables;
        NextSequence = nextSequence;
        ScheduleCount = scheduleCount;
        CommittedTables = committedTables;
        Frozen = frozen;
        StorageFault = storageFault;
        VirtualTimeMs = virtualTimeMs;
    }

    public IReadOnlyDictionary<int, IReadOnlyList<FifoTicketView>> Queues { get; }
    public IReadOnlyList<FifoTableView> Tables { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<int>> ReverseIndex { get; }
    public int OccupiedTables { get; }
    public int MaxTables { get; }
    public long NextSequence { get; }
    public int ScheduleCount { get; }
    public int CommittedTables { get; }
    public bool Frozen { get; }
    public bool StorageFault { get; }
    public long VirtualTimeMs { get; }
}

public sealed class FifoEventResult
{
    public FifoEventResult(
        string eventName,
        bool accepted,
        string code,
        bool duplicate,
        IReadOnlyList<FifoCandidate> candidates,
        IReadOnlyList<FifoTableView> openedTables,
        int scheduleRuns,
        FifoSnapshot after)
    {
        EventName = eventName;
        Accepted = accepted;
        Code = code;
        Duplicate = duplicate;
        Candidates = candidates;
        OpenedTables = openedTables;
        ScheduleRuns = scheduleRuns;
        After = after;
    }

    public string EventName { get; }
    public bool Accepted { get; }
    public string Code { get; }
    public bool Duplicate { get; }
    public IReadOnlyList<FifoCandidate> Candidates { get; }
    public IReadOnlyList<FifoTableView> OpenedTables { get; }
    public int ScheduleRuns { get; }
    public FifoSnapshot After { get; }
}

// Pure in-memory FIFO matcher. Callers supply events, type specs and capacity.
// No network, storage or wall clock is consulted.
public sealed class FifoScheduler
{
    private readonly Dictionary<int, TypeQueue> queues = [];
    private readonly Dictionary<string, PlayerState> players = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TableState> tables = new(StringComparer.Ordinal);
    private readonly List<FifoCandidate> eventCandidates = [];
    private readonly List<FifoTableView> eventOpened = [];
    private Func<FifoCandidate, FifoCommitOutcome> commitHandler = _ => FifoCommitOutcome.Succeeded;
    private int maxTables;
    private long nextSequence;
    private int scheduleCount;
    private int committedTables;
    private int eventScheduleRuns;
    private int fixtureSerial;
    private int tableSerial;
    private long virtualTimeMs;
    private bool scheduling;
    private bool pendingSchedule;
    private bool frozen;
    private bool storageFault;
    private string unknownTableId = "";
    private FifoCandidate? unknownCandidate;

    public FifoScheduler(int maxTables)
    {
        if (maxTables < 0) throw new ArgumentOutOfRangeException(nameof(maxTables));
        this.maxTables = maxTables;
    }

    public int MaxTables => maxTables;
    public int OccupiedTables => tables.Count;
    public int ScheduleCount => scheduleCount;
    public int CommittedTables => committedTables;
    public bool Frozen => frozen;
    public bool StorageFault => storageFault;
    public long VirtualTimeMs => virtualTimeMs;
    public long NextSequence => nextSequence;

    public void SetCommitHandler(Func<FifoCandidate, FifoCommitOutcome>? handler) =>
        commitHandler = handler ?? (_ => FifoCommitOutcome.Succeeded);

    public void RegisterType(FifoTypeSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (queues.ContainsKey(spec.Type)) throw new ArgumentException("Duplicate type " + spec.Type);
        queues.Add(spec.Type, new TypeQueue(spec.Type, spec.Players, spec.Slot));
    }

    public FifoEventResult Admit(string playerId, long sessionGeneration, bool accountEligible = true, bool inLobby = true)
    {
        BeginEvent();
        PlayerState player = GetOrCreate(playerId);
        player.Generation = sessionGeneration;
        player.Connected = true;
        player.InLobby = inLobby;
        player.AccountEligible = accountEligible;
        return Finish("ADMIT", true, "");
    }

    public FifoEventResult Join(string playerId, int type, long sessionGeneration, bool lobbyOk = true, bool epochOk = true)
    {
        BeginEvent();
        if (!lobbyOk || !epochOk) return Finish("JOIN", false, "STALE_LOBBY");
        if (!queues.ContainsKey(type)) return Finish("JOIN", false, "UNSUPPORTED_TYPE");
        if (!players.TryGetValue(playerId, out PlayerState? player) || !player.Connected)
            return Finish("JOIN", false, "NOT_CONNECTED");
        if (player.Generation != sessionGeneration) return Finish("JOIN", false, "STALE_SESSION");
        if (!player.InLobby) return Finish("JOIN", false, "STALE_LOBBY");
        if (player.Seated) return Finish("JOIN", false, "SEATED");
        if (!IsEligible(player, type)) return Finish("JOIN", false, player.AccountEligible ? "INELIGIBLE" : "ACCOUNT_REQUIRED");
        if (player.Tickets.ContainsKey(type))
            return Finish("JOIN", true, "", duplicate: true, schedule: true);
        long sequence = ++nextSequence;
        Enqueue(player, type, sequence);
        player.RestoreIntent.RemoveAll(item => item.Type == type);
        return Finish("JOIN", true, "", schedule: true);
    }

    public FifoEventResult Cancel(string playerId, int type)
    {
        BeginEvent();
        if (players.TryGetValue(playerId, out PlayerState? player))
        {
            RemoveTicket(player, type);
            player.RestoreIntent.RemoveAll(item => item.Type == type);
        }
        return Finish("CANCEL", true, "", schedule: true);
    }

    public FifoEventResult CancelAll(string playerId)
    {
        BeginEvent();
        if (players.TryGetValue(playerId, out PlayerState? player))
        {
            DropAllTickets(player);
            player.RestoreIntent.Clear();
        }
        return Finish("CANCEL_ALL", true, "", schedule: true);
    }

    public FifoEventResult Disconnect(string playerId, long sessionGeneration)
    {
        BeginEvent();
        if (!players.TryGetValue(playerId, out PlayerState? player))
            return Finish("DISCONNECT", true, "");
        if (player.Generation != sessionGeneration)
            return Finish("DISCONNECT", true, "STALE_SESSION");
        player.Connected = false;
        if (!player.Seated)
        {
            player.RestoreIntent.Clear();
            foreach (TicketNode node in player.Tickets.Values.OrderBy(n => n.Sequence))
                player.RestoreIntent.Add((node.Type, node.Sequence));
            DropAllTickets(player);
        }
        return Finish("DISCONNECT", true, "", schedule: true);
    }

    public FifoEventResult Resume(string playerId, long sessionGeneration)
    {
        BeginEvent();
        if (!players.TryGetValue(playerId, out PlayerState? player))
            return Finish("RESUME", false, "UNKNOWN_PLAYER");
        if (player.Generation != sessionGeneration)
            return Finish("RESUME", false, "STALE_SESSION");
        player.Connected = true;
        if (!player.Seated && player.InLobby && player.RestoreIntent.Count > 0)
        {
            foreach ((int type, _) in player.RestoreIntent.OrderBy(item => item.Sequence).ToArray())
            {
                if (!queues.ContainsKey(type) || !IsEligible(player, type) || player.Tickets.ContainsKey(type))
                    continue;
                Enqueue(player, type, ++nextSequence);
            }
            player.RestoreIntent.Clear();
        }
        else player.RestoreIntent.Clear();
        return Finish("RESUME", true, "", schedule: true);
    }

    public FifoEventResult NewLogin(string playerId, long sessionGeneration, bool accountEligible = true)
    {
        BeginEvent();
        PlayerState player = GetOrCreate(playerId);
        player.Generation = sessionGeneration;
        player.Connected = true;
        player.InLobby = true;
        player.AccountEligible = accountEligible;
        if (!player.Seated)
        {
            DropAllTickets(player);
            player.RestoreIntent.Clear();
        }
        return Finish("NEW_LOGIN", true, "", schedule: true);
    }

    public FifoEventResult Exit(string playerId)
    {
        BeginEvent();
        if (players.TryGetValue(playerId, out PlayerState? player) && !player.Seated)
        {
            DropAllTickets(player);
            player.RestoreIntent.Clear();
            player.InLobby = false;
            player.Connected = false;
        }
        return Finish("EXIT", true, "", schedule: true);
    }

    public FifoEventResult SetAccountEligible(string playerId, bool eligible)
    {
        BeginEvent();
        PlayerState player = GetOrCreate(playerId);
        player.AccountEligible = eligible;
        Revalidate(player);
        return Finish("ELIGIBILITY", true, "", schedule: true);
    }

    public FifoEventResult SetTypeEligible(string playerId, int type, bool eligible)
    {
        BeginEvent();
        PlayerState player = GetOrCreate(playerId);
        if (eligible) player.IneligibleTypes.Remove(type);
        else player.IneligibleTypes.Add(type);
        Revalidate(player);
        return Finish("ELIGIBILITY", true, "", schedule: true);
    }

    public FifoEventResult SetInLobby(string playerId, bool inLobby)
    {
        BeginEvent();
        PlayerState player = GetOrCreate(playerId);
        player.InLobby = inLobby;
        if (!inLobby && !player.Seated)
        {
            DropAllTickets(player);
            player.RestoreIntent.Clear();
        }
        return Finish("LOBBY", true, "", schedule: true);
    }

    public FifoEventResult Heartbeat(string playerId)
    {
        BeginEvent();
        _ = playerId;
        return Finish("HEARTBEAT", true, "");
    }

    public FifoEventResult AdvanceTime(long deltaMs)
    {
        BeginEvent();
        if (deltaMs < 0) throw new ArgumentOutOfRangeException(nameof(deltaMs));
        virtualTimeMs += deltaMs;
        return Finish("TIME", true, "");
    }

    public FifoEventResult SetCapacity(int nextMaxTables)
    {
        BeginEvent();
        if (nextMaxTables < 0) throw new ArgumentOutOfRangeException(nameof(nextMaxTables));
        maxTables = nextMaxTables;
        return Finish("CAPACITY", true, "", schedule: true);
    }

    public FifoEventResult OccupyFixtureTables(int count)
    {
        BeginEvent();
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        for (int i = 0; i < count; ++i)
        {
            string id = "fixture-" + (++fixtureSerial).ToString(System.Globalization.CultureInfo.InvariantCulture);
            tables.Add(id, new TableState(id, 0, [], fixture: true));
        }
        return Finish("OCCUPY", true, "", schedule: true);
    }

    public FifoEventResult LeaveSeat(string playerId)
    {
        BeginEvent();
        if (!players.TryGetValue(playerId, out PlayerState? player))
            return Finish("LEAVE", false, "UNKNOWN_PLAYER");
        if (player.Seated && tables.TryGetValue(player.TableId, out TableState? table))
            table.Departed.Add(playerId);
        player.Seated = false;
        player.TableId = "";
        player.InLobby = true;
        return Finish("LEAVE", true, "");
    }

    private void ClearBindings(TableState table)
    {
        foreach (string id in table.PlayerIds)
        {
            if (!players.TryGetValue(id, out PlayerState? player) || player.TableId != table.Id) continue;
            player.Seated = false;
            player.TableId = "";
        }
    }

    public FifoEventResult ReleaseTable(string tableId)
    {
        BeginEvent();
        if (!tables.Remove(tableId, out TableState? table))
            return Finish("RELEASE", false, "UNKNOWN_TABLE");
        if (!table.Fixture) ClearBindings(table);
        return Finish("RELEASE", true, "", schedule: true);
    }

    public FifoEventResult ReleaseAny(int count)
    {
        BeginEvent();
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        string[] ids = tables.Keys.OrderBy(id => id, StringComparer.Ordinal).Take(count).ToArray();
        foreach (string id in ids)
        {
            TableState table = tables[id];
            tables.Remove(id);
            if (table.Fixture) continue;
            ClearBindings(table);
        }
        return Finish("RELEASE", ids.Length == count, ids.Length == count ? "" : "CAPACITY", schedule: true);
    }

    public FifoEventResult RecoverStorage()
    {
        BeginEvent();
        storageFault = false;
        return Finish("RECOVER_STORAGE", true, "", schedule: true);
    }

    public FifoEventResult ResolveUnknown(bool committed)
    {
        BeginEvent();
        if (!frozen || unknownCandidate is null)
            return Finish("RESOLVE", false, "NOT_FROZEN");
        FifoCandidate candidate = unknownCandidate;
        string tableId = unknownTableId;
        frozen = false;
        unknownCandidate = null;
        unknownTableId = "";
        if (committed) SeatCandidate(candidate, tableId);
        return Finish("RESOLVE", true, "", schedule: true);
    }

    public FifoEventResult Restart()
    {
        BeginEvent();
        foreach (PlayerState player in players.Values)
        {
            if (player.Seated) continue;
            DropAllTickets(player);
            player.RestoreIntent.Clear();
        }
        frozen = false;
        storageFault = false;
        unknownCandidate = null;
        unknownTableId = "";
        return Finish("RESTART", true, "", schedule: true);
    }

    public IReadOnlyList<FifoCandidate> PeekCandidates()
    {
        List<FifoCandidate> result = [];
        foreach (TypeQueue queue in queues.Values.OrderBy(q => q.Type))
        {
            FifoCandidate? candidate = PeekQueue(queue);
            if (candidate is not null) result.Add(candidate);
        }
        return result;
    }

    public FifoSnapshot Snapshot()
    {
        Dictionary<int, IReadOnlyList<FifoTicketView>> snapshotQueues = [];
        foreach (TypeQueue queue in queues.Values.OrderBy(q => q.Type))
            snapshotQueues[queue.Type] = queue.Enumerate().Select(View).ToArray();
        Dictionary<string, IReadOnlyList<int>> reverse = new(StringComparer.Ordinal);
        foreach (PlayerState player in players.Values.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            if (player.Tickets.Count == 0) continue;
            reverse[player.Id] = player.Tickets.Keys.Order().ToArray();
        }
        FifoTableView[] tableViews = tables.Values
            .OrderBy(t => t.Id, StringComparer.Ordinal)
            .Select(t => new FifoTableView(t.Id, t.Type, t.PlayerIds, t.Fixture))
            .ToArray();
        return new FifoSnapshot(snapshotQueues, tableViews, reverse, tables.Count, maxTables, nextSequence,
            scheduleCount, committedTables, frozen, storageFault, virtualTimeMs);
    }

    public IReadOnlyList<string> QueuePlayers(int type) =>
        queues.TryGetValue(type, out TypeQueue? queue)
            ? queue.Enumerate().Select(n => n.PlayerId).ToArray()
            : [];

    public IReadOnlyList<long> QueueSequences(int type) =>
        queues.TryGetValue(type, out TypeQueue? queue)
            ? queue.Enumerate().Select(n => n.Sequence).ToArray()
            : [];

    public int SlotTicketCount(int slot) =>
        queues.Values.Where(q => q.Slot == slot).Sum(q => q.Count);

    public bool TryGetSequence(string playerId, int type, out long sequence)
    {
        sequence = 0;
        if (!players.TryGetValue(playerId, out PlayerState? player)) return false;
        if (!player.Tickets.TryGetValue(type, out TicketNode? node)) return false;
        sequence = node.Sequence;
        return true;
    }

    public bool HasRestoreIntent(string playerId) =>
        players.TryGetValue(playerId, out PlayerState? player) && player.RestoreIntent.Count > 0;

    public bool IsSeated(string playerId) =>
        players.TryGetValue(playerId, out PlayerState? player) && player.Seated;

    public string SeatedTable(string playerId) =>
        players.TryGetValue(playerId, out PlayerState? player) ? player.TableId : "";

    public bool CheckInvariants(out string error)
    {
        error = "";
        HashSet<string> seated = new(StringComparer.Ordinal);
        foreach (TableState table in tables.Values)
        {
            if (table.Fixture) continue;
            if (!queues.TryGetValue(table.Type, out TypeQueue? queue) || table.PlayerIds.Count != queue.Players)
            {
                error = "table player count mismatch " + table.Id;
                return false;
            }
            if (table.PlayerIds.Distinct(StringComparer.Ordinal).Count() != table.PlayerIds.Count)
            {
                error = "duplicate seat " + table.Id;
                return false;
            }
            foreach (string playerId in table.PlayerIds)
            {
                if (table.Departed.Contains(playerId)) continue;
                if (!seated.Add(playerId))
                {
                    error = "player seated twice " + playerId;
                    return false;
                }
                if (!players.TryGetValue(playerId, out PlayerState? player) || !player.Seated || player.TableId != table.Id)
                {
                    error = "seat binding mismatch " + playerId;
                    return false;
                }
                if (player.Tickets.Count != 0)
                {
                    error = "seated player still queued " + playerId;
                    return false;
                }
            }
        }

        foreach (TypeQueue queue in queues.Values)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            long previous = 0;
            int counted = 0;
            TicketNode? node = queue.Head;
            TicketNode? last = null;
            while (node is not null)
            {
                ++counted;
                if (node.Type != queue.Type || node.Prev != last || (last is null) != (node == queue.Head))
                {
                    error = "list linkage broken type " + queue.Type;
                    return false;
                }
                if (!seen.Add(node.PlayerId))
                {
                    error = "duplicate ticket type " + queue.Type;
                    return false;
                }
                if (node.Sequence <= previous)
                {
                    error = "queue sequence not increasing type " + queue.Type;
                    return false;
                }
                previous = node.Sequence;
                if (!players.TryGetValue(node.PlayerId, out PlayerState? player)
                    || !player.Tickets.TryGetValue(queue.Type, out TicketNode? indexed)
                    || !ReferenceEquals(indexed, node))
                {
                    error = "reverse index mismatch " + node.PlayerId;
                    return false;
                }
                if (!IsTicketValid(player, node))
                {
                    error = "invalid ticket retained " + node.PlayerId;
                    return false;
                }
                last = node;
                node = node.Next;
            }
            if (counted != queue.Count || last != queue.Tail)
            {
                error = "queue count mismatch type " + queue.Type;
                return false;
            }
        }

        foreach (PlayerState player in players.Values)
        {
            foreach ((int type, TicketNode node) in player.Tickets)
            {
                if (!queues.TryGetValue(type, out TypeQueue? queue) || !queue.Contains(node))
                {
                    error = "orphan reverse index " + player.Id;
                    return false;
                }
            }
            if (player.Seated != seated.Contains(player.Id) || player.Seated != (player.TableId.Length > 0))
            {
                error = "orphan seat " + player.Id;
                return false;
            }
            if (player.Seated && player.Tickets.Count != 0)
            {
                error = "seated reverse index " + player.Id;
                return false;
            }
        }

        if (!frozen && !storageFault && OccupiedTables < maxTables)
        {
            foreach (TypeQueue queue in queues.Values)
            {
                if (PeekQueue(queue) is not null)
                {
                    error = "ready queue left unmatched type " + queue.Type;
                    return false;
                }
            }
        }
        return true;
    }

    private void BeginEvent()
    {
        eventCandidates.Clear();
        eventOpened.Clear();
        eventScheduleRuns = 0;
    }

    private FifoEventResult Finish(string eventName, bool accepted, string code, bool duplicate = false, bool schedule = false)
    {
        if (schedule) Schedule();
        PurgeInvalid();
        return new FifoEventResult(eventName, accepted, code, duplicate, eventCandidates.ToArray(), eventOpened.ToArray(),
            eventScheduleRuns, Snapshot());
    }

    private void Schedule()
    {
        if (frozen || storageFault) return;
        if (scheduling)
        {
            pendingSchedule = true;
            return;
        }
        scheduling = true;
        try
        {
            do
            {
                pendingSchedule = false;
                ++scheduleCount;
                ++eventScheduleRuns;
                while (OccupiedTables < maxTables)
                {
                    PurgeInvalid();
                    FifoCandidate? chosen = SelectCandidate();
                    if (chosen is null) break;
                    eventCandidates.Add(chosen);
                    if (!RevalidateCandidate(chosen) || OccupiedTables >= maxTables)
                        continue;
                    string tableId = "table-" + (++tableSerial).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    FifoCommitOutcome outcome = commitHandler(chosen);
                    if (outcome == FifoCommitOutcome.FailedUncommitted)
                    {
                        storageFault = true;
                        break;
                    }
                    if (outcome == FifoCommitOutcome.Unknown)
                    {
                        frozen = true;
                        unknownCandidate = chosen;
                        unknownTableId = tableId;
                        break;
                    }
                    SeatCandidate(chosen, tableId);
                }
            } while (pendingSchedule && !frozen && !storageFault);
        }
        finally
        {
            scheduling = false;
        }
    }

    private FifoCandidate? SelectCandidate()
    {
        FifoCandidate? best = null;
        foreach (TypeQueue queue in queues.Values)
        {
            FifoCandidate? candidate = PeekQueue(queue);
            if (candidate is null) continue;
            if (best is null
                || candidate.HeadSequence < best.HeadSequence
                || (candidate.HeadSequence == best.HeadSequence && candidate.Type < best.Type))
                best = candidate;
        }
        return best;
    }

    private FifoCandidate? PeekQueue(TypeQueue queue)
    {
        List<string> ids = [];
        List<long> sequences = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        TicketNode? node = queue.Head;
        while (node is not null && ids.Count < queue.Players)
        {
            if (players.TryGetValue(node.PlayerId, out PlayerState? player) && IsTicketValid(player, node) && seen.Add(node.PlayerId))
            {
                ids.Add(node.PlayerId);
                sequences.Add(node.Sequence);
            }
            node = node.Next;
        }
        if (ids.Count < queue.Players) return null;
        return new FifoCandidate(queue.Type, queue.Players, sequences[0], ids, sequences);
    }

    private bool RevalidateCandidate(FifoCandidate candidate)
    {
        if (!queues.TryGetValue(candidate.Type, out TypeQueue? queue) || candidate.PlayerIds.Count != queue.Players)
            return false;
        FifoCandidate? current = PeekQueue(queue);
        if (current is null) return false;
        if (current.HeadSequence != candidate.HeadSequence) return false;
        if (current.PlayerIds.Count != candidate.PlayerIds.Count) return false;
        for (int i = 0; i < current.PlayerIds.Count; ++i)
            if (!string.Equals(current.PlayerIds[i], candidate.PlayerIds[i], StringComparison.Ordinal))
                return false;
        return true;
    }

    private void SeatCandidate(FifoCandidate candidate, string tableId)
    {
        foreach (string playerId in candidate.PlayerIds)
        {
            PlayerState player = players[playerId];
            DropAllTickets(player);
            player.RestoreIntent.Clear();
            player.Seated = true;
            player.TableId = tableId;
        }
        TableState table = new(tableId, candidate.Type, candidate.PlayerIds.ToArray(), fixture: false);
        tables.Add(tableId, table);
        ++committedTables;
        eventOpened.Add(new FifoTableView(table.Id, table.Type, table.PlayerIds, false));
    }

    private void PurgeInvalid()
    {
        foreach (PlayerState player in players.Values)
            Revalidate(player);
    }

    private void Revalidate(PlayerState player)
    {
        foreach (int type in player.Tickets.Keys.ToArray())
        {
            TicketNode node = player.Tickets[type];
            if (!IsTicketValid(player, node))
                RemoveTicket(player, type);
        }
        if (player.Seated || !player.Connected || !player.InLobby)
            player.RestoreIntent.RemoveAll(item => !queues.ContainsKey(item.Type) || !IsEligible(player, item.Type));
    }

    private bool IsTicketValid(PlayerState player, TicketNode node) =>
        player.Connected
        && player.InLobby
        && !player.Seated
        && player.Generation == node.SessionGeneration
        && player.Tickets.TryGetValue(node.Type, out TicketNode? indexed)
        && ReferenceEquals(indexed, node)
        && IsEligible(player, node.Type);

    private bool IsEligible(PlayerState player, int type) =>
        player.AccountEligible && queues.ContainsKey(type) && !player.IneligibleTypes.Contains(type);

    private PlayerState GetOrCreate(string playerId)
    {
        if (string.IsNullOrEmpty(playerId)) throw new ArgumentException("Player id required");
        if (!players.TryGetValue(playerId, out PlayerState? player))
        {
            player = new PlayerState(playerId);
            players.Add(playerId, player);
        }
        return player;
    }

    private void Enqueue(PlayerState player, int type, long sequence)
    {
        TypeQueue queue = queues[type];
        TicketNode node = new(player.Id, type, sequence, player.Generation);
        queue.Append(node);
        player.Tickets.Add(type, node);
    }

    private void DropAllTickets(PlayerState player)
    {
        foreach (int type in player.Tickets.Keys.ToArray())
            RemoveTicket(player, type);
    }

    private void RemoveTicket(PlayerState player, int type)
    {
        if (!player.Tickets.Remove(type, out TicketNode? node)) return;
        queues[type].Remove(node);
    }

    private static FifoTicketView View(TicketNode node) =>
        new(node.PlayerId, node.Type, node.Sequence, node.SessionGeneration);

    private sealed class PlayerState
    {
        public PlayerState(string id) { Id = id; }
        public string Id { get; }
        public long Generation { get; set; } = 1;
        public bool Connected { get; set; }
        public bool InLobby { get; set; } = true;
        public bool Seated { get; set; }
        public string TableId { get; set; } = "";
        public bool AccountEligible { get; set; } = true;
        public HashSet<int> IneligibleTypes { get; } = [];
        public Dictionary<int, TicketNode> Tickets { get; } = [];
        public List<(int Type, long Sequence)> RestoreIntent { get; } = [];
    }

    private sealed class TicketNode
    {
        public TicketNode(string playerId, int type, long sequence, long sessionGeneration)
        {
            PlayerId = playerId;
            Type = type;
            Sequence = sequence;
            SessionGeneration = sessionGeneration;
        }

        public string PlayerId { get; }
        public int Type { get; }
        public long Sequence { get; }
        public long SessionGeneration { get; }
        public TicketNode? Prev { get; set; }
        public TicketNode? Next { get; set; }
    }

    private sealed class TypeQueue
    {
        public TypeQueue(int type, int players, int slot)
        {
            Type = type;
            Players = players;
            Slot = slot;
        }

        public int Type { get; }
        public int Players { get; }
        public int Slot { get; }
        public TicketNode? Head { get; private set; }
        public TicketNode? Tail { get; private set; }
        public int Count { get; private set; }

        public void Append(TicketNode node)
        {
            node.Prev = Tail;
            node.Next = null;
            if (Tail is null) Head = node;
            else Tail.Next = node;
            Tail = node;
            ++Count;
        }

        public void Remove(TicketNode node)
        {
            if (node.Prev is null) Head = node.Next;
            else node.Prev.Next = node.Next;
            if (node.Next is null) Tail = node.Prev;
            else node.Next.Prev = node.Prev;
            node.Prev = null;
            node.Next = null;
            --Count;
        }

        public bool Contains(TicketNode node)
        {
            TicketNode? current = Head;
            while (current is not null)
            {
                if (ReferenceEquals(current, node)) return true;
                current = current.Next;
            }
            return false;
        }

        public IEnumerable<TicketNode> Enumerate()
        {
            TicketNode? node = Head;
            while (node is not null)
            {
                yield return node;
                node = node.Next;
            }
        }
    }

    private sealed class TableState
    {
        public TableState(string id, int type, IReadOnlyList<string> playerIds, bool fixture)
        {
            Id = id;
            Type = type;
            PlayerIds = playerIds;
            Fixture = fixture;
        }

        public string Id { get; }
        public int Type { get; }
        public IReadOnlyList<string> PlayerIds { get; }
        // Keep the original roster for table mapping while tracking early returns independently.
        public HashSet<string> Departed { get; } = new(StringComparer.Ordinal);
        public bool Fixture { get; }
    }
}
