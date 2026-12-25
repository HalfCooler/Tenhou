using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Application;

public sealed partial class Platform
{
    private readonly Dictionary<string, string> gpidByToken = [];
    private readonly HashSet<string> originRecoveryPending = [];

    private string IssueOriginGpid(string token)
    {
        if (gpidByToken.TryGetValue(token, out string? existing) && existing.Length > 0) return existing;
        string gpid = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)) + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        gpidByToken[token] = gpid;
        sessions[token].ResumeTokenHash = HashResumeToken(gpid);
        return gpid;
    }

    private void RememberOriginGpid(string token, string gpid)
    {
        if (gpid.Length == 0) return;
        gpidByToken[token] = gpid;
        sessions[token].ResumeTokenHash = HashResumeToken(gpid);
    }

    private Session? SessionByGpid(string gpid)
    {
        if (gpid.Length == 0) return null;
        if (gpidByToken.FirstOrDefault(pair => pair.Value == gpid).Key is string live && sessions.ContainsKey(live))
            return sessions[live];
        string hash = HashResumeToken(gpid);
        return sessions.Values.FirstOrDefault(session => session.ResumeTokenHash == hash);
    }

    private bool OriginTableLive(Session session, out Table? table)
    {
        table = null;
        if (session.Table.Length == 0) return false;
        if (!tables.TryGetValue(session.Table, out table))
        {
            session.Table = "";
            return false;
        }
        if (table.Match.IsComplete)
        {
            string id = session.Table;
            session.Table = "";
            table = null;
            if (sessions.Values.All(item => item.Table != id)) ReleaseOriginTable(id);
            return false;
        }
        return true;
    }

    private bool TryBeginOriginRestore(Peer peer, Session session, string gpid)
    {
        Session? hinted = SessionByGpid(gpid);
        if (hinted is not null && hinted.Token != session.Token)
        {
            // Foreign gpid never switches identity or seat. The login subject decides ownership.
        }
        else if (gpid.Length > 0 && hinted is not null && hinted.Token == session.Token)
            RememberOriginGpid(session.Token, gpid);

        if (!OriginTableLive(session, out Table? table) || table is null) return false;
        if (table.Record.Humans.IndexOf(session.Token) < 0) return false;

        if (presence[session.Token].Peer is Peer previous && previous != peer)
        {
            previous.Token = "";
            previous.Complete();
            presence[session.Token].Peer = null;
        }
        AttachOriginSession(peer, session);
        originHands[peer.Id] = new OriginHand { Bound = true, Web = peer.Browser };
        string issued = gpid.Length > 0 && (hinted is null || hinted.Token == session.Token)
            ? gpid
            : IssueOriginGpid(session.Token);
        RememberOriginGpid(session.Token, issued);
        Identity(table, session.Token);
        originRecoveryPending.Add(session.Token);
        Save();
        return true;
    }

    private bool CompleteOriginRestoreGok(Session session)
    {
        if (!originRecoveryPending.Remove(session.Token)) return false;
        if (!OriginTableLive(session, out Table? table) || table is null) return true;
        RestoreAfterGok(table, session.Token);
        foreach (string token in table.Record.Humans)
        {
            if (token == session.Token || presence[token].Peer is not null) continue;
            int seat = table.Record.Humans.IndexOf(token);
            int viewer = table.Record.Humans.IndexOf(session.Token);
            Send(session.Token, Wire.Encode("BYE", ("who", (seat - viewer + 4) % 4)));
        }
        Resume(table);
        return true;
    }

    private void SendRiichiRestore(Table table, string token)
    {
        int seat = table.Record.Humans.IndexOf(token);
        if (table.Match is not RiichiMatch riichi || riichi.BuildRoundSnapshot() is not RiichiRoundSnapshot snapshot)
            return;

        List<MatchEvent> tails = RiichiRestoreProjection.Tails(riichi, seat);
        bool omitPending = tails.Count > 0 && tails[0].Payload is TileDrawnEvent or TileDiscardedEvent;
        WireMessage reinit = Wire.BuildReinit(riichi, seat, riichi.Options.OpenHands, omitPending);
        if (tails.Count > 0 && tails[0].Payload is RiichiDeclaredEvent declared && declared.Seat == seat
            && snapshot.Seats[seat].DrawnTileId >= 0)
        {
            int drawn = snapshot.Seats[seat].DrawnTileId;
            List<int> hai = reinit.Get("hai").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToList();
            if (hai.Remove(drawn))
            {
                reinit.Attributes["hai"] = string.Join(',', hai);
                tails.Insert(0, riichi.Events.Last(item => item.Payload is TileDrawnEvent drawnEvent && drawnEvent.Seat == seat));
            }
            StripPendingRiichiMarker(reinit, 0);
        }
        Send(token, Wire.Encode(reinit));
        foreach (MatchEvent tail in tails)
            Send(token, ProjectEvent(table, tail, seat));
        if (tails.Count == 0 && (riichi.HandEnded || riichi.IsComplete))
        {
            foreach (MatchEvent ended in Wire.CurrentRoundEvents(riichi).Where(item =>
                item.Payload is WinningHandSettledEvent or DrawSettledEvent or MatchEndedEvent))
                Send(token, ProjectEvent(table, ended, seat));
        }
    }

    private static void StripPendingRiichiMarker(WireMessage reinit, int localSeat)
    {
        string key = "kawa" + localSeat;
        if (!reinit.Attributes.TryGetValue(key, out string? kawa) || kawa.Length == 0) return;
        string[] tiles = kawa.Split(',');
        if (tiles.Length > 0 && tiles[^1] == "255")
            reinit.Attributes[key] = string.Join(',', tiles.Take(tiles.Length - 1));
        if (reinit.Attributes[key].Length == 0) reinit.Attributes.Remove(key);
    }
}
