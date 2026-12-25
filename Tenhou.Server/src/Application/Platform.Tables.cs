using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Application;

public sealed partial class Platform
{
    // Allow for client setup, ten visible seconds, and the ready reply.
    private const int PrepareTimeoutMs = 15000;

    private static string Offer(Table table, int seat) => string.Join(';', table.Match.GetActions(seat).Select(a => a.Kind + ":" + string.Join(',', a.Tiles)));
    private static int BaseTime(Table table) => int.Parse(table.Record.Options.GetValueOrDefault("time", "5+20").Split('+')[0], CultureInfo.InvariantCulture) * 1000;
    private static int ReserveTime(Table table) => int.Parse(table.Record.Options.GetValueOrDefault("time", "5+20").Split('+')[1], CultureInfo.InvariantCulture) * 1000;
    private void CommitTable(Table table, bool notify = true)
    {
        StoreFault?.Invoke("before_table_commit");
        store.InTransaction(tx =>
        {
            PersistRuntime(tx);
            PersistTable(tx, table);
            foreach (string token in table.Record.Humans)
            {
                if (!playerByToken.TryGetValue(token, out string? playerId)) continue;
                int seat = table.Record.Humans.IndexOf(token);
                if (tx.GetRecoveryByPlayer(playerId) is not null) tx.BindRecoveryTable(playerId, table.Record.Id, seat);
            }
        });
        StoreFault?.Invoke("after_table_commit");
        foreach (string token in table.Record.Humans)
        {
            sessions[token].Table = table.Record.Id;
            Presence current = presence[token];
            current.Queued = false; current.Exited = false; current.Reservations.Clear();
        }
        tables.Add(table.Record.Id, table);
        if (notify) foreach (string token in table.Record.Humans) Identity(table, token);
        Save();
    }
    private string[] Names(Table table) => Enumerable.Range(0, 4).Select(s => s >= table.Match.PlayerCount ? ""
        : s < table.Record.Humans.Count ? SeatName(table, table.Record.Humans[s]) : "人机" + (s + 1)).ToArray();
    private string SeatName(Table table, string token)
    {
        Session session = sessions[token];
        // Origin UN names follow the login subject, matching HELO uname and the native probe.
        if (table.Record.OriginLobby.Length > 0 && session.Account.Length > 0) return session.Account;
        return Name(token);
    }
    private void SendPlayers(Table table, string token)
    {
        int viewer = table.Record.Humans.IndexOf(token);
        string[] names = Names(table);
        Dictionary<string, string> attributes = [];
        for (int j = 0; j < 4; ++j) attributes["n" + j] = Uri.EscapeDataString(names[(j + viewer) % 4]);
        attributes["sx"] = string.Join(',', Enumerable.Range(0, 4).Select(j => (j + viewer) % 4 < table.Record.Humans.Count
            ? sessions[table.Record.Humans[(j + viewer) % 4]].Gender : "C"));
        int category = table.Match.PlayerCount == 3 ? 1 : 0;
        Rank GetRank(int j)
        {
            int s = (j + viewer) % 4;
            return s < table.Record.Humans.Count && sessions[table.Record.Humans[s]].Account.Length > 0
                ? accounts[sessions[table.Record.Humans[s]].Account].Ranks[category] : new Rank();
        }
        attributes["dan"] = string.Join(',', Enumerable.Range(0, 4).Select(j => GetRank(j).Level));
        attributes["rate"] = string.Join(',', Enumerable.Range(0, 4).Select(j => GetRank(j).Rating.ToString(CultureInfo.InvariantCulture)));
        Send(token, Wire.Encode("UN", attributes));
    }
    private void Identity(Table table, string token)
    {
        int viewer = table.Record.Humans.IndexOf(token);
        string[] names = Names(table);
        if (table.Presentation.GameTag != "VGO")
        {
            Dictionary<string, string> assigned = table.Presentation.GameInfo;
            assigned["table"] = table.Record.Id; assigned["ranked"] = table.Record.Ranked ? "1" : "0"; assigned["exit"] = table.Record.Ranked ? "0" : "1";
            if (table.Record.OriginLobby.Length > 0)
            {
                assigned["lobby"] = OriginWireLobby(table.Record.OriginLobby);
                assigned["reservation"] = table.Record.ReservationType.ToString(CultureInfo.InvariantCulture);
                assigned["gpid"] = IssueOriginGpid(token);
            }
            Send(token, Wire.Encode(table.Presentation.GameTag, assigned));
            if (table.Record.OriginLobby.Length > 0) ++TestOriginGoCount;
            return;
        }
        SendPlayers(table, token);
        Dictionary<string, string> go = table.Presentation.GameInfo;
        go["table"] = table.Record.Id; go["ranked"] = table.Record.Ranked ? "1" : "0"; go["exit"] = table.Record.Ranked ? "0" : "1";
        if (table.Record.OriginLobby.Length > 0)
        {
            go["lobby"] = OriginWireLobby(table.Record.OriginLobby);
            go["reservation"] = table.Record.ReservationType.ToString(CultureInfo.InvariantCulture);
        }
        if (table.Presentation.GameTag == "VGO")
        {
            go["seat"] = viewer.ToString(CultureInfo.InvariantCulture);
            for (int s = 0; s < 4; ++s) go["n" + s] = names[s];
        }
        Send(token, Wire.Encode(table.Presentation.GameTag, go));
    }
    private void BeginIntro(Table table)
    {
        table.Ready.Clear();
        table.Record.Stage = "intro";
        table.Due = Now + PrepareTimeoutMs;
        Save();
        for (int s = 0; s < table.Record.Humans.Count; ++s)
        {
            string token = table.Record.Humans[s];
            SendPlayers(table, token);
            Send(token, Wire.Encode("TAIKYOKU", ("oya", (0 - s + 4) % 4)));
        }
    }
    private void Start(Table table)
    {
        table.Ready.Clear(); table.Deadlines = new long[4]; table.Started = new long[4];
        table.Record.Elapsed = new int[4]; table.Offers = ["", "", "", ""]; table.Declared = [-1, -1, -1, -1];
        table.Record.Reserve = Enumerable.Repeat(ReserveTime(table), 4).ToArray();
        table.Match.Start(TestForcedWall); TestForcedWall = null;
        table.Record.Commands.Add(new MatchCommand("start", Wall: table.Match.Walls[^1]));
        bool presentation = table.Presentation.GameTag == "VGO" && table.Presentation.SupportsAnimation
            && table.Record.Humans.Any(t => presence[t].Presentation);
        table.Record.Stage = presentation ? "prepare" : "play"; table.Due = presentation ? Now + PrepareTimeoutMs : 0;
        Save();
        if (presentation) foreach (string token in table.Record.Humans.Where(t => presence[t].Presentation)) Send(token, Wire.Encode("PREPARE"));
        Flush(table, presentation);
    }
    private void Apply(Table table, int seat, MatchAction action)
    {
        if (table.Record.Commands.Count >= 100000) throw new InvalidOperationException("Command capacity reached");
        table.Match.Submit(seat, action); table.Record.Commands.Add(new MatchCommand("action", seat, action));
        table.Offers[seat] = ""; table.Deadlines[seat] = table.Started[seat] = 0; table.Record.Elapsed[seat] = 0; table.Declared[seat] = -1;
    }
    private void Flush(Table table, bool opening = false)
    {
        RefreshWindows(table);
        if (table.Match.IsComplete && !table.Record.Settled) Settle(table);
        bool paced = table.Presentation.SupportsAnimation && table.Record.Humans.Any(t => presence[t].Presentation);
        while (table.Cursor < table.Match.Events.Count)
        {
            MatchEvent e = table.Match.Events[table.Cursor];
            bool movement = e.Kind is "MATCHVIEW" or "N" or "MeldResolved" or "TileDrawn" or "TileDiscarded"
                || (e.Kind.Length > 1 && char.IsAsciiDigit(e.Kind[1]) && "TUVWDEFGtuvwdefg".Contains(e.Kind[0], StringComparison.Ordinal));
            if (paced && movement && Now < table.NextEvent) return;
            ++table.Cursor;
            if (e.Payload is RiichiDeclaredEvent declared && declared.Seat < table.ReachAnnounced.Length
                && table.ReachAnnounced[declared.Seat])
            {
                table.ReachAnnounced[declared.Seat] = false;
            }
            else
            for (int s = 0; s < table.Record.Humans.Count; ++s)
            {
                string token = table.Record.Humans[s];
                Send(token, ProjectEvent(table, e, s));
            }
            if (paced && movement) {
                string cue = e.Kind == "MATCHVIEW" ? e.Data.GetValueOrDefault("events", "").Split(';').LastOrDefault()?.Split(':').ElementAtOrDefault(1) ?? "" : "";
                table.NextEvent = Now + (cue is "ron" or "tsumo" ? 2000 : e.Kind is "N" or "MeldResolved" || cue.Contains("kan", StringComparison.Ordinal) ? 400 : 280);
            }
            if (opening && e.Kind is "INIT" or "RoundStarted") break;
        }
        if (table.Match.IsComplete && table.Cursor == table.Match.Events.Count && table.Record.Stage != "complete")
        {
            table.Record.Stage = "complete";
            Save();
        }
        if (table.Presentation.GameTag != "VGO")
        {
            for (int s = 0; s < table.Record.Humans.Count; ++s)
            {
                string offer = Offer(table, s);
                if (offer.Length == 0)
                {
                    table.Windows[s] = 0;
                    table.WindowOffers[s] = "";
                    continue;
                }
                bool changed = table.Windows[s] == 0 || table.WindowOffers[s] != offer;
                table.Windows[s] = table.Match.Events.Count;
                table.WindowOffers[s] = offer;
            }
        }
    }

    private string ProjectEvent(Table table, MatchEvent e, int viewer)
    {
        string xml = table.Presentation.Project(e, viewer, table.Presentation.GameTag == "VGO" ? table.Windows[viewer] : table.Match.Events.Count);
        if (table.Match is not RiichiMatch) return xml;
        WireMessage message = Wire.Parse(xml);
        int cursor = -1;
        for (int i = 0; i < table.Match.Events.Count; ++i)
            if (ReferenceEquals(table.Match.Events[i], e)) { cursor = i + 1; break; }
        if (cursor > 0 && cursor < table.Match.Events.Count && table.Match.Events[cursor].Payload is WinningHandSettledEvent)
            message.Attributes.Remove("owari");
        return Wire.Encode(message);
    }
    private static void RefreshWindows(Table table)
    {
        if (table.Presentation.GameTag != "VGO") return;
        for (int s = 0; s < table.Record.Humans.Count; ++s)
        {
            string offer = Offer(table, s);
            if (offer.Length == 0) table.Windows[s] = 0;
            else if (offer != table.WindowOffers[s] || table.Windows[s] == 0) table.Windows[s] = table.Match.Events.Count;
            table.WindowOffers[s] = offer;
        }
    }
    private void SendPauseState(Table table, string token)
    {
        int viewer = table.Record.Humans.IndexOf(token), offline = 0;
        for (int seat = 0; seat < table.Record.Humans.Count; ++seat)
            if (presence[table.Record.Humans[seat]].Peer is null)
                offline |= 1 << ((seat - viewer + 4) % 4);
        Send(token, Wire.Encode("PAUSED", ("show", table.Paused ? "1" : "0"), ("offline", offline)));
    }
    private void Pause(Table table)
    {
        if (!table.Paused) { table.Paused = true; table.PausedAt = Now; }
        foreach (string token in table.Record.Humans) SendPauseState(table, token);
    }
    private void Resume(Table table)
    {
        if (!table.Paused) return;
        if (table.Record.VoteUntil > 0 || table.Record.Humans.Any(t => presence[t].Peer is null))
        {
            foreach (string token in table.Record.Humans) SendPauseState(table, token);
            return;
        }
        long now = Now, delay = now - table.PausedAt;
        if (table.Due != 0) table.Due += delay;
        if (table.NextEvent != 0) table.NextEvent += delay;
        for (int s = 0; s < 4; ++s)
        {
            if (table.Deadlines[s] != 0) table.Deadlines[s] += delay;
            if (table.Started[s] != 0) table.Started[s] += delay;
        }
        if (table.Record.Stage == "gok") table.Due = now + 10000;
        if (table.Record.Stage is "intro" or "prepare") table.Due = now + PrepareTimeoutMs;
        table.Paused = false;
        foreach (string token in table.Record.Humans) SendPauseState(table, token);
        foreach (string token in table.Record.Humans) Clock(table, token); Save();
    }
    private void Clock(Table table, string token)
    {
        int seat = table.Record.Humans.IndexOf(token);
        if (table.Paused || table.Deadlines[seat] == 0 || table.Match.GetActions(seat).Count == 0) return;
        if (presence[token].Peer is Peer peer && peer.Browser) return;
        Send(token, Wire.Encode("CLOCK", ("ms", Math.Max(0, table.Deadlines[seat] - Now)),
            ("base_ms", Math.Max(0, BaseTime(table) - table.Record.Elapsed[seat] - (Now - table.Started[seat])))));
    }
    private void Restore(Table table, string token, bool handshake = true)
    {
        if (handshake) Identity(table, token);
        RestoreAfterGok(table, token);
    }
    private void RestoreAfterGok(Table table, string token)
    {
        int seat = table.Record.Humans.IndexOf(token);
        RefreshWindows(table);
        if (table.Presentation.GameTag == "VGO")
        {
            Send(token, Wire.Encode("RESTORE"));
            int begin = 0;
            for (int i = 0; i < table.Cursor; ++i) if (table.Match.Events[i].Kind is "MATCHVIEW") begin = i;
            for (int i = begin; i < table.Cursor; ++i)
                Send(token, table.Presentation.Project(table.Match.Events[i], seat, table.Windows[seat]));
            Send(token, Wire.Encode("RESTORED"));
        }
        else
        {
            SendPlayers(table, token);
            if (table.Record.Stage is "gok" or "intro")
            {
                Send(token, Wire.Encode("TAIKYOKU", ("oya", (0 - seat + 4) % 4)));
            }
            else if (table.Match is RiichiMatch riichi)
            {
                string scores = string.Join(',', Enumerable.Range(0, 4).SelectMany(i => new[] { riichi.Scores[(i + seat) % 4] / 100, 0 }));
                Send(token, Wire.Encode("SAIKAI",
                    ("oya", (riichi.Dealer - seat + 4) % 4),
                    ("ba", riichi.Honba + "," + riichi.Sticks),
                    ("sc", scores)));
                if (riichi.BuildRoundSnapshot() is not null) SendRiichiRestore(table, token);
            }
            table.Windows[seat] = table.Match.GetActions(seat).Count == 0 ? 0 : table.Match.Events.Count;
        }
        if (table.Paused) SendPauseState(table, token);
        else if (table.Record.OriginLobby.Length == 0) Clock(table, token);
        if (table.Record.VoteUntil > 0) ExitSnapshot(table, token);
    }
    private void Settle(Table table)
    {
        if (table.Record.Settled || store.GetTable(table.Record.Id)?.Settled == true)
        {
            table.Record.Settled = true;
            return;
        }
        int[] seats = Enumerable.Range(0, table.Match.PlayerCount).OrderByDescending(s => table.Match.Scores[s]).ToArray();
        int category = table.Match.PlayerCount == 3 ? 1 : 0;
        double average = table.Record.Ranked ? table.Record.Humans.Average(t => accounts[sessions[t].Account].Ranks[category].Rating) : 1500;
        Dictionary<string, Rank[]> pendingRanks = [];
        Dictionary<string, int> pendingPlayed = [];
        for (int s = 0; s < table.Record.Humans.Count; ++s)
        {
            Session session = sessions[table.Record.Humans[s]]; if (session.Account.Length == 0) continue;
            Account account = accounts[session.Account];
            Rank[] ranks = [CloneRank(account.Ranks[0]), CloneRank(account.Ranks[1])];
            if (table.Record.Ranked) ranks[category].Update(Array.IndexOf(seats, s), table.Match.PlayerCount,
                table.Record.Options.GetValueOrDefault("length") == "south", average);
            pendingRanks[account.Id] = ranks;
            pendingPlayed[account.Id] = account.Played + 1;
        }
        string extension = table.Presentation.ReplayExtension;
        string relative = "games/" + table.Record.Id + "." + extension;
        string paifuPath = Path.Combine(dataDirectory, "games", table.Record.Id + "." + extension);
        RuntimeStore.WriteAtomic(paifuPath, table.Presentation.Replay(table.Match, Names(table)));
        List<ResultRow> results = [];
        for (int s = 0; s < table.Match.PlayerCount; ++s)
        {
            string? playerId = s < table.Record.Humans.Count && playerByToken.TryGetValue(table.Record.Humans[s], out string? id) ? id : null;
            results.Add(new ResultRow
            {
                TableId = table.Record.Id, Seat = s, PlayerId = playerId,
                Place = Array.IndexOf(seats, s), Score = table.Match.Scores[s]
            });
        }
        List<PlayerStatsRow> stats = [];
        foreach ((string login, Rank[] ranks) in pendingRanks)
        {
            string playerId = store.FindByLoginId(login)!.PlayerId;
            stats.Add(StatsRow(playerId, "riichi/4", ranks[0]));
            stats.Add(StatsRow(playerId, "riichi/3", ranks[1]));
        }
        StoreFault?.Invoke("before_settle_commit");
        store.InTransaction(tx =>
        {
            PersistRuntime(tx);
            PersistTable(tx, table);
            tx.CommitSettlement(table.Record.Id, results, stats, new PaifuIndexRow
            {
                TableId = table.Record.Id, Format = extension == "json" ? "json" : "xml", RelativePath = relative,
                Sha256 = RuntimeStore.Sha256File(paifuPath), ByteLength = new FileInfo(paifuPath).Length
            });
        });
        StoreFault?.Invoke("after_settle_commit");
        foreach ((string login, Rank[] ranks) in pendingRanks)
        {
            accounts[login].Ranks = ranks;
            accounts[login].Played = pendingPlayed[login];
        }
        table.Record.Settled = true;
        table.Record.Stage = "complete";
        foreach (string token in table.Record.Humans)
        {
            if (presence[token].Peer is Peer peer && peer.Browser) continue;
            Profile(sessions[token]);
        }
    }
    private static Rank CloneRank(Rank rank) => new()
    {
        Level = rank.Level, Points = rank.Points, Games = rank.Games, Rating = rank.Rating, Places = [.. rank.Places]
    };
    public void Tick()
    {
        TransferReplays();
        foreach (Table table in tables.Values.ToArray())
        {
            if (table.Record.VoteUntil > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= table.Record.VoteUntil) ResolveExit(table);
            if (!tables.ContainsKey(table.Record.Id) || table.Paused || table.Record.Stage == "complete") continue;
            TickTable(table);
        }
        TickOrigin();
        if (Now - checkpoint >= 1000) { if (tables.Count > 0) Save(); checkpoint = Now; }
    }
    private void TickTable(Table table)
    {
        TableRecord r = table.Record; long now = Now;
        if (r.Stage == "gok")
        {
            if (r.Humans.All(table.Ready.Contains))
            {
                if (table.Match is RiichiMatch) BeginIntro(table);
                else Start(table);
            }
            else if (now >= table.Due) { Pause(table); Broadcast(table, Wire.Encode("TABLEERROR", ("code", "READY_TIMEOUT"))); }
            return;
        }
        if (r.Stage == "intro")
        {
            if (r.Humans.All(table.Ready.Contains)) Start(table);
            else if (now >= table.Due) { Pause(table); Broadcast(table, Wire.Encode("TABLEERROR", ("code", "READY_TIMEOUT"))); }
            return;
        }
        if (r.Stage == "prepare")
        {
            if (r.Humans.Where(t => presence[t].Presentation).All(table.Ready.Contains))
            { r.Stage = "deal"; table.Due = now + 3200; Save(); Broadcast(table, Wire.Encode("START")); }
            else if (now >= table.Due) { Pause(table); Broadcast(table, Wire.Encode("TABLEERROR", ("code", "READY_TIMEOUT"))); }
            return;
        }
        if (r.Stage == "deal") { if (now < table.Due) return; r.Stage = "play"; table.Due = 0; }
        if (r.Stage == "next")
        {
            if (r.Humans.All(table.Ready.Contains)) Start(table);
            return;
        }
        Flush(table); if (table.Cursor < table.Match.Events.Count) return;
        if (table.Match.IsComplete) { r.Stage = "complete"; Save(); return; }
        if (table.Match.HandEnded) { r.Stage = "next"; table.Ready.Clear(); Save(); return; }
        for (int s = 0; s < r.Humans.Count; ++s)
        {
            IReadOnlyList<MatchAction> actions = table.Match.GetActions(s); string offer = Offer(table, s);
            if (offer.Length == 0) { table.Offers[s] = ""; table.Deadlines[s] = table.Started[s] = 0; r.Elapsed[s] = 0; continue; }
            if (table.Offers[s] != offer)
            {
                table.Offers[s] = offer; table.Started[s] = now; r.Elapsed[s] = 0; table.Deadlines[s] = now + BaseTime(table) + r.Reserve[s];
                Save(); Clock(table, r.Humans[s]);
            }
            if (now >= table.Deadlines[s])
            {
                MatchAction fallback = actions.FirstOrDefault(a => a.Kind == "skip") ?? actions.FirstOrDefault(a => a.Kind == "discard") ?? actions[0];
                r.Reserve[s] = 0; Apply(table, s, fallback); Save(); Flush(table); return;
            }
        }
        for (int s = r.Humans.Count; s < table.Match.PlayerCount; ++s)
        {
            if (table.Match.GetActions(s).Count == 0) continue;
            if (table.Due == 0) { table.Due = now + Math.Max(table.Presentation.SupportsAnimation && r.Humans.Any(t => presence[t].Presentation) ? 900 : 0, settings.BotDelayMs); return; }
            if (now < table.Due) return;
            Apply(table, s, table.Match.ChooseBotAction(s)); table.Due = 0; Save(); Flush(table); return;
        }
    }
}
