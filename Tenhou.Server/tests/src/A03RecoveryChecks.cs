using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tenhou.Server.Application;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Guobiao;
using Tenhou.Server.Rules.Riichi;
using Tenhou.Server.Rules.Sichuan;

namespace Tenhou.Server.Tests;

internal static class A03RecoveryChecks
{
    public static async Task Run()
    {
        await UnseatedReservationReturnsToLobby();
        await SeatedRestoreKeepsBoardAndPrivacy();
        await CrossPlayerGpidDoesNotStealSeat();
        await StaleAndCompletedReturnToLobby();
        await RestoreWindowsAndContinue();
        await RestartRestoresOriginSeat();
        await LateConnectionCannotAct();
        Console.WriteLine("A03RecoveryChecks passed");
    }

    private static async Task UnseatedReservationReturnsToLobby()
    {
        await using Harness host = await Harness.Start();
        string[] ids = host.Issue(2);
        await host.Listen();
        OriginClient[] clients = await OriginClient.LoginAll(host.Port, ids);
        await clients[0].JoinRanked(1);
        clients[0].Dispose();
        using OriginClient again = await OriginClient.Login(host.Port, ids[0], gpid: "DEADBEEF-00000001");
        Check(again.Seen.Any(m => m.Tag == "HELO"), "Unseated reservation restore skipped ordinary HELO");
        Check(again.Seen.All(m => m.Tag != "GO"), "Unseated reservation restored a table");
        foreach (OriginClient client in clients.Skip(1)) client.Dispose();
        Pass("unseated reservation returns to lobby");
    }

    private static async Task SeatedRestoreKeepsBoardAndPrivacy()
    {
        await using Harness host = await Harness.Start();
        string[] ids = host.Issue(4);
        host.Platform.TestForcedWall = DiscardWall();
        await host.Listen();
        OriginClient[] seats = await SeatTable(host.Port, ids, 1);
        await seats[0].DiscardDrawn();
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        BoardSnapshot before = BoardSnapshot.Capture(seats[0]);
        string gpid = seats[0].Gpid;
        seats[0].Dispose();
        await Task.Delay(80);
        using OriginClient restored = await OriginClient.Login(host.Port, ids[0], gpid);
        Check(restored.Seen.Any(m => m.Tag == "GO"), "Valid gpid did not restore with GO");
        Check(restored.Seen.All(m => m.Tag != "HELO" || m.Get("uname").Length == 0), "Valid gpid sent ordinary HELO");
        await restored.Send("<GOK />");
        WireMessage reinit = await restored.Until("REINIT");
        Check(!reinit.Attributes.ContainsKey("hai1") && !reinit.Attributes.ContainsKey("open1"), "REINIT leaked opponent hand");
        await restored.UntilIdle();
        BoardSnapshot after = BoardSnapshot.Capture(restored, reinit);
        before.AssertSame(after, "seated restore");
        Check(before.Scores.SequenceEqual(after.Scores), "seated restore scores changed");
        Check(restored.Seen.Count(m => m.Tag == "REINIT") == 1, "Restore replayed extra REINIT");
        AssertCountdown(restored, "seated restore");
        foreach (OriginClient seat in seats.Skip(1)) seat.Dispose();
        Pass("seated restore keeps board and privacy");
    }

    private static async Task CrossPlayerGpidDoesNotStealSeat()
    {
        await using Harness host = await Harness.Start();
        string[] ids = host.Issue(5);
        await host.Listen();
        OriginClient[] seats = await SeatTable(host.Port, ids.Take(4).ToArray(), 1);
        string stolen = seats[0].Gpid;
        seats[1].Dispose();
        using OriginClient thief = await OriginClient.Login(host.Port, ids[4], stolen);
        Check(thief.Seen.Any(m => m.Tag == "HELO" && m.Get("uname") == ids[4]), "Cross-player gpid changed login identity");
        Check(thief.Seen.All(m => m.Tag != "GO"), "Cross-player gpid restored another seat");
        foreach (OriginClient seat in seats.Where((_, i) => i != 1)) seat.Dispose();
        Pass("cross-player gpid rejected");
    }

    private static async Task StaleAndCompletedReturnToLobby()
    {
        await using Harness host = await Harness.Start();
        string[] ids = host.Issue(4);
        await host.Listen();
        using OriginClient stale = await OriginClient.Login(host.Port, ids[0], "00000000-00000000");
        Check(stale.Seen.Any(m => m.Tag == "HELO"), "Stale gpid did not fall back to ordinary HELO");
        Check(stale.Seen.All(m => m.Tag != "GO"), "Stale gpid restored a table");
        stale.Dispose();
        Pass("stale recovery identifier returns to lobby");

        ids = host.Issue(4);
        host.Platform.TestForcedWall = YakumanRonWall();
        OriginClient[] seats = await SeatTable(host.Port, ids, 1);
        string liveGpid = seats[0].Gpid;
        await seats[0].Discard(Tile(0, 1));
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Check(seats[1].CanRon, "Yakuman ron window missing on fixed wall");
        await seats[1].Send("<N type=\"6\" />");
        foreach (OriginClient seat in seats) await seat.Until("PROF");
        Check(host.Store.ListTables().Any(t => t.Settled), "Completed table was not settled");
        int settled = host.Store.ListTables().Count(t => t.Settled);
        // A pass already in flight can arrive after the winning response.
        await seats[2].Send("<N/>");
        await seats[2].Send("<Z/>");
        await seats[2].Until("Z");
        seats[0].Dispose();
        try
        {
            using OriginClient done = await OriginClient.Login(host.Port, ids[0], liveGpid);
            Check(done.Seen.Any(m => m.Tag == "HELO"), "Completed table gpid did not return to lobby");
            Check(done.Seen.All(m => m.Tag != "GO"), "Completed table was restored as live");
            Check(host.Store.ListTables().Count(t => t.Settled) == settled, "Post-settlement restore wrote settlement again");
            await done.Send(Wire.Encode("JOIN", ("t", "0,1"), ("rid", 95)));
            WireMessage receipt;
            do { receipt = await done.Until("RESERVATIONS"); } while (receipt.Get("rid") != "95");
            Check(receipt.Get("types") == "1" && receipt.Get("code") == "", "First returner could not requeue");
            foreach (OriginClient seat in seats.Skip(1))
            {
                await seat.Send("<BYE />");
                await seat.Until("CHAT");
                await seat.JoinRanked(1);
            }
            string previous = seats[0].Seen.Last(m => m.Tag == "GO").Get("table");
            WireMessage[] second = await Task.WhenAll(seats.Skip(1).Prepend(done).Select(s => s.Until("GO")));
            Check(second.All(m => m.Get("table") != previous && m.Get("table") == second[0].Get("table")),
                "Returned players did not enter a common new table");
            Pass("completed table gpid returns to lobby and requeues before remaining seats leave");
        }
        finally { foreach (OriginClient seat in seats) seat.Dispose(); }
    }

    private static async Task RestoreWindowsAndContinue()
    {
        await using Harness host = await Harness.Start();
        string[] ids = host.Issue(4);
        host.Platform.TestForcedWall = DiscardWall();
        await host.Listen();
        OriginClient[] seats = await SeatTable(host.Port, ids, 1);
        Check(seats[0].Hand.Count == 14, "Before-discard window missing dealer draw");
        await RestoreSeat(seats, ids, 0, "before discard");
        Check(seats[0].Hand.Count == 14, "Before-discard restore lost the pending draw");
        await seats[0].DiscardDrawn();
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Pass("before discard restore continued");
        await RestoreSeat(seats, ids, 0, "after discard");
        await seats[1].DiscardDrawn();
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Pass("after discard restore continued");
        foreach (OriginClient seat in seats) seat.Dispose();

        ids = host.Issue(4);
        host.Platform.TestForcedWall = RiichiWall();
        seats = await SeatTable(host.Port, ids, 1);
        Check(seats[0].CanRiichi, "Fixed riichi wall did not offer riichi");
        await seats[0].Send("<REACH />");
        await seats[0].Until("REACH");
        int sticks = seats[0].Sticks;
        int score = seats[0].Scores[0];
        await RestoreSeat(seats, ids, 0, "REACH before D");
        Check(seats[0].Sticks == sticks && seats[0].Scores[0] == score, "REACH restore deducted sticks early");
        Check(seats[0].Hand.Count == 14, "REACH restore lost the pending discard hand");
        await seats[0].DiscardDrawn();
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Check(seats[0].Sticks == sticks + 1, "REACH discard after restore did not place the stick");
        Pass("REACH before D restore continued");
        foreach (OriginClient seat in seats) seat.Dispose();

        ids = host.Issue(4);
        host.Platform.TestForcedWall = PonWall();
        seats = await SeatTable(host.Port, ids, 1);
        await seats[0].Discard(Tile(4, 0));
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Check(seats[1].CanCall, "Fixed pon wall did not open a call window");
        await RestoreSeat(seats, ids, 1, "call window");
        Check(seats[1].CanCall, "Call window restore lost pon offer");
        await seats[1].Send("<N />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Pass("call window restore continued");
        foreach (OriginClient seat in seats) seat.Dispose();

        ids = host.Issue(3);
        host.Platform.TestForcedWall = NukiWall();
        seats = await SeatTable(host.Port, ids, 0x11);
        Check(seats[0].CanNuki, "Fixed nuki wall did not offer nuki");
        await seats[0].Send("<N type=\"10\" />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Check(seats[1].CanRon, "Fixed nuki wall did not open a nuki ron window");
        await RestoreSeat(seats, ids, 1, "nuki window");
        Check(seats[1].CanRon, "Nuki restore lost ron offer");
        await seats[1].Send("<N />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Pass("nuki window restore continued");
        foreach (OriginClient seat in seats) seat.Dispose();

        ids = host.Issue(4);
        host.Platform.TestForcedWall = ChankanWall();
        seats = await SeatTable(host.Port, ids, 1);
        await seats[0].Discard(Tile(4, 0));
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Check(seats[1].CanCall, "Chankan setup missed the pon window");
        foreach (OriginClient seat in seats.Where((s, i) => i != 1 && (s.CanCall || s.CanRon)))
            await seat.Send("<N />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        int[] pon = seats[1].Hand.Where(t => t / 4 == 4).Take(2).ToArray();
        Check(pon.Length == 2, "Chankan setup missing pon tiles");
        await seats[1].Send(Wire.Encode("N", ("type", 1), ("hai0", pon[0]), ("hai1", pon[1])));
        try { await seats[1].Until("N"); }
        catch (Exception error) { throw new Exception("Chankan pon failed hint=" + seats[1].Hint + " pon=" + string.Join(',', pon) + " " + error.Message + " seen=" + string.Join(',', seats[1].Seen.TakeLast(12).Select(m => m.Tag + (m.Attributes.ContainsKey("t") ? ":t" + m.Get("t") : "")))); }
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        await seats[1].Discard(Tile(0, 0));
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        foreach (OriginClient seat in seats.Where(s => s.CanCall || s.CanRon)) await seat.Send("<N />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        await seats[2].DiscardDrawn();
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        foreach (OriginClient seat in seats.Where(s => s.CanCall || s.CanRon)) await seat.Send("<N />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        DateTime waitDraw = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < waitDraw && seats[3].Drawn != Tile(3, 0))
        {
            try { await seats[3].UntilAny(TimeSpan.FromMilliseconds(40)); }
            catch (OperationCanceledException) { }
        }
        Check(seats[3].Drawn == Tile(3, 0), "Chankan waiter missed the tenpai draw");
        Check(seats[3].CanRiichi, "Chankan waiter could not declare riichi");
        await seats[3].Send("<REACH />");
        await seats[3].Until("REACH");
        await seats[3].Discard(Tile(26, 0));
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        foreach (OriginClient seat in seats.Where(s => s.CanCall || s.CanRon)) await seat.Send("<N />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        await seats[0].DiscardDrawn();
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Check(seats[1].CanKan, "Fixed chankan wall did not offer added kan");
        await seats[1].Send(Wire.Encode("N", ("type", 5), ("hai", Tile(4, 3))));
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Check(seats[3].CanRon, "Fixed chankan wall did not open a chankan window");
        await RestoreSeat(seats, ids, 3, "chankan window");
        Check(seats[3].CanRon, "Chankan restore lost ron offer");
        await seats[3].Send("<N />");
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        Pass("chankan window restore continued");
        foreach (OriginClient seat in seats) seat.Dispose();
        Pass("restore windows executed riichi, call, nuki and chankan");
    }

    private static async Task RestartRestoresOriginSeat()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tenhou-a03-restart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        ServerSettings settings = new() { Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0 };
        RuleRegistry rules = new(); rules.Register(new RiichiRuleSet()); rules.Register(new SichuanRuleSet()); rules.Register(new GuobiaoRuleSet());
        PresentationRegistry presentations = new(); presentations.Register("riichi-v1", v => new RiichiPresentation(v));
        presentations.Register("mahjong-v1", v => new VariantPresentation(v));
        string[] ids;
        string gpid;
        string tableId;
        using (SqliteStore store = RuntimeStore.Open(directory))
        using (CancellationTokenSource stop = new())
        {
            Platform platform = new(settings, store, rules, presentations);
            ids = Enumerable.Range(0, 4).Select(i => platform.IssueLocalId("A03R" + i, "M")).ToArray();
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            await Task.Delay(150);
            OriginClient[] seats = await SeatTable(port, ids, 1);
            await DriveUntil(seats, client => client.Hand.Count == 14);
            gpid = seats[0].Gpid;
            tableId = store.ListTables()[0].TableId;
            foreach (OriginClient seat in seats) seat.Dispose();
            await stop.CancelAsync();
            try { await host; } catch (OperationCanceledException) { }
        }
        using (SqliteStore store = RuntimeStore.Open(directory))
        using (CancellationTokenSource stop = new())
        {
            Platform platform = new(settings, store, rules, presentations);
            Task host = new TcpHost(settings, platform).RunAsync(stop.Token);
            await Task.Delay(150);
            using OriginClient restored = await OriginClient.Login(port, ids[0], gpid);
            Check(restored.Seen.Any(m => m.Tag == "GO"), "Restart restore did not send GO");
            await restored.Send("<GOK />");
            WireMessage reinit = await restored.Until("REINIT");
            Check(reinit.Get("hai").Split(',').Length is 13 or 14, "Restart REINIT hand");
            Check(store.ListTables().Any(t => t.TableId == tableId && !t.Settled), "Restart lost the live table");
            await stop.CancelAsync();
            try { await host; } catch (OperationCanceledException) { }
        }
        Pass("server restart restores origin seat");
    }

    private static async Task LateConnectionCannotAct()
    {
        await using Harness host = await Harness.Start();
        string[] ids = host.Issue(4);
        await host.Listen();
        OriginClient[] seats = await SeatTable(host.Port, ids, 1);
        await DriveUntil(seats, client => client.Hand.Count == 14);
        string gpid = seats[0].Gpid;
        OriginClient late = seats[0];
        seats[0] = await OriginClient.Login(host.Port, ids[0], gpid);
        await seats[0].Send("<GOK />");
        await seats[0].Until("REINIT");
        bool rejected = false;
        try
        {
            await late.Send("<D p=\"0\" />");
            WireMessage reply = await late.UntilAny(TimeSpan.FromSeconds(2));
            rejected = reply.Tag == "ERR";
        }
        catch (Exception) { rejected = true; }
        Check(rejected, "Late connection still acted after restore");
        late.Dispose();
        foreach (OriginClient seat in seats) seat.Dispose();
        Pass("late connection cannot act after restore");
    }

    private static async Task RestoreSeat(OriginClient[] seats, string[] ids, int seat, string label)
    {
        string gpid = seats[seat].Gpid;
        int port = seats.First(s => s != seats[seat]).Port;
        BoardSnapshot before = BoardSnapshot.Capture(seats[seat]);
        seats[seat].Dispose();
        await Task.Delay(80);
        seats[seat] = await OriginClient.Login(port, ids[seat], gpid);
        Check(seats[seat].Seen.Any(m => m.Tag == "GO"), label + " restore missing GO");
        await seats[seat].Send("<GOK />");
        WireMessage reinit;
        try { reinit = await seats[seat].Until("REINIT"); }
        catch (Exception error) { throw new Exception(label + " " + error.Message + " seen=" + string.Join(',', seats[seat].Seen.Select(m => m.Tag + (m.Tag == "ERR" ? ":" + m.Get("text") : "")))); }
        Check(!reinit.Attributes.Keys.Any(k => k.StartsWith("hai", StringComparison.Ordinal) && k != "hai"),
            label + " leaked another hand");
        await seats[seat].UntilIdle();
        BoardSnapshot after = BoardSnapshot.Capture(seats[seat], reinit);
        before.AssertSame(after, label);
        AssertCountdown(seats[seat], label);
    }

    private static void AssertCountdown(OriginClient client, string label)
    {
        WireMessage? clock = client.Seen.LastOrDefault(m => m.Tag == "CLOCK");
        if (clock is null) return;
        Check(int.TryParse(clock.Get("ms"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms) && ms >= 0,
            label + " CLOCK ms");
        Check(int.TryParse(clock.Get("base_ms"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bas) && bas >= 0,
            label + " CLOCK base_ms");
    }

    private static int Tile(int kind, int copy = 0) => kind * 4 + copy;

    private static int[] BuildWall(int players, int[][] hands, int[] live)
    {
        int[] tileset = Enumerable.Range(0, 136).Where(t => players != 3 || t / 4 is < 1 or > 7).ToArray();
        HashSet<int> allowed = [.. tileset];
        HashSet<int> used = [];
        int[] wall = new int[tileset.Length];
        int dealt = 13 * players;
        int[] cursor = new int[4];
        for (int i = 0; i < dealt; ++i)
        {
            int seat = i % players;
            Check(hands[seat].Length == 13, "Wall hand length");
            int tile = hands[seat][cursor[seat]++];
            if (!allowed.Contains(tile)) throw new Exception("Tile outside tileset " + tile);
            if (!used.Add(tile)) throw new Exception("Duplicate wall tile " + tile);
            wall[i] = tile;
        }
        for (int i = 0; i < live.Length; ++i)
        {
            if (!allowed.Contains(live[i])) throw new Exception("Live tile outside tileset " + live[i]);
            if (!used.Add(live[i])) throw new Exception("Duplicate live tile " + live[i]);
            wall[dealt + i] = live[i];
        }
        int fill = dealt + live.Length;
        foreach (int tile in tileset)
            if (used.Add(tile)) wall[fill++] = tile;
        if (fill != wall.Length) throw new Exception("Wall fill mismatch");
        return wall;
    }

    private static int[] Junk(int[] avoid, int count, int players = 4)
    {
        HashSet<int> used = [.. avoid];
        HashSet<int> blocked = [.. avoid.Select(t => t / 4)];
        List<int> tiles = [];
        bool Allowed(int kind) => players != 3 || kind is < 1 or > 7;
        for (int kind = 27; kind <= 33 && tiles.Count < count; ++kind)
            for (int copy = 0; copy < 4 && tiles.Count < count; ++copy)
                if (Allowed(kind) && !blocked.Contains(kind) && used.Add(Tile(kind, copy))) tiles.Add(Tile(kind, copy));
        for (int kind = 0; kind < 27 && tiles.Count < count; ++kind)
            for (int copy = 0; copy < 4 && tiles.Count < count; ++copy)
                if (Allowed(kind) && !blocked.Contains(kind) && used.Add(Tile(kind, copy))) tiles.Add(Tile(kind, copy));
        if (tiles.Count != count) throw new Exception("Unable to fill junk hand");
        return [.. tiles];
    }

    private static int[] FillRest(int[] avoid, int count)
    {
        HashSet<int> used = [.. avoid];
        int[] tiles = Enumerable.Range(0, 136).Where(used.Add).Take(count).ToArray();
        if (tiles.Length != count) throw new Exception("Unable to fill remaining tiles");
        return tiles;
    }

    private static int[] DiscardWall()
    {
        int[] dealer = [Tile(0, 0), Tile(1, 0), Tile(2, 0), Tile(9, 0), Tile(10, 0), Tile(11, 0), Tile(18, 0), Tile(19, 0), Tile(20, 0), Tile(27, 0), Tile(28, 0), Tile(29, 0), Tile(31, 0)];
        int[] live = [Tile(32, 0)];
        int[] s1 = Junk([.. dealer, .. live], 13), s2 = Junk([.. dealer, .. s1, .. live], 13), s3 = Junk([.. dealer, .. s1, .. s2, .. live], 13);
        return BuildWall(4, [dealer, s1, s2, s3], live);
    }

    private static int[] RiichiWall()
    {
        int[] dealer = [Tile(0, 0), Tile(1, 0), Tile(2, 0), Tile(3, 0), Tile(4, 0), Tile(5, 0), Tile(6, 0), Tile(7, 0), Tile(8, 0), Tile(9, 0), Tile(10, 0), Tile(11, 0), Tile(18, 0)];
        int[] live = [Tile(19, 0)];
        int[] s1 = Junk([.. dealer, .. live], 13), s2 = Junk([.. dealer, .. s1, .. live], 13), s3 = Junk([.. dealer, .. s1, .. s2, .. live], 13);
        return BuildWall(4, [dealer, s1, s2, s3], live);
    }

    private static int[] PonWall()
    {
        int[] dealer = [Tile(0, 0), Tile(1, 0), Tile(2, 0), Tile(9, 0), Tile(10, 0), Tile(11, 0), Tile(18, 0), Tile(19, 0), Tile(20, 0), Tile(27, 0), Tile(28, 0), Tile(29, 0), Tile(31, 0)];
        int[] seat1 = [Tile(4, 1), Tile(4, 2), .. Junk([Tile(4, 0), Tile(4, 1), Tile(4, 2), .. dealer], 11)];
        int[] live = [Tile(4, 0)];
        int[] seat2 = Junk([.. dealer, .. seat1, .. live], 13);
        int[] seat3 = Junk([.. dealer, .. seat1, .. seat2, .. live], 13);
        return BuildWall(4, [dealer, seat1, seat2, seat3], live);
    }

    private static int[] NukiWall()
    {
        int[] dealer = [Tile(30, 0), Tile(0, 0), Tile(8, 0), Tile(9, 0), Tile(10, 0), Tile(11, 0), Tile(18, 0), Tile(19, 0), Tile(20, 0), Tile(27, 0), Tile(28, 0), Tile(29, 0), Tile(31, 0)];
        int[] seat1 = [Tile(30, 1), Tile(0, 1), Tile(8, 1), Tile(9, 1), Tile(17, 0), Tile(18, 1), Tile(26, 0), Tile(27, 1), Tile(28, 1), Tile(29, 1), Tile(31, 1), Tile(32, 0), Tile(33, 0)];
        int[] live = [Tile(32, 1)];
        int[] seat2 = Junk([.. dealer, .. seat1, .. live], 13, 3);
        return BuildWall(3, [dealer, seat1, seat2, []], live);
    }

    private static int[] ChankanWall()
    {
        int[] waiter = [Tile(9, 0), Tile(10, 0), Tile(11, 0), Tile(12, 0), Tile(13, 0), Tile(14, 0), Tile(15, 0), Tile(16, 0), Tile(17, 0), Tile(2, 0), Tile(22, 0), Tile(22, 1), Tile(26, 0)];
        int[] seat1 = [Tile(4, 1), Tile(4, 2), Tile(0, 0), Tile(1, 0), Tile(27, 0), Tile(28, 0), Tile(29, 0), Tile(31, 0), Tile(32, 0), Tile(33, 0), Tile(20, 0), Tile(21, 0), Tile(18, 0)];
        int[] live = [Tile(4, 0), Tile(23, 0), Tile(3, 0), Tile(31, 1), Tile(4, 3)];
        int[] seat2 = FillRest([.. waiter, .. seat1, .. live], 13);
        int[] dealer = FillRest([.. waiter, .. seat1, .. seat2, .. live], 13);
        return BuildWall(4, [dealer, seat1, seat2, waiter], live);
    }

    internal static int[] YakumanRonWall()
    {
        int[] dealer = Junk([Tile(0, 0), Tile(0, 1), Tile(8, 0), Tile(9, 0), Tile(17, 0), Tile(18, 0), Tile(26, 0), Tile(27, 0), Tile(28, 0), Tile(29, 0), Tile(30, 0), Tile(31, 0), Tile(32, 0), Tile(33, 0)], 13);
        int[] seat1 = [Tile(0, 0), Tile(8, 0), Tile(9, 0), Tile(17, 0), Tile(18, 0), Tile(26, 0), Tile(27, 0), Tile(28, 0), Tile(29, 0), Tile(30, 0), Tile(31, 0), Tile(32, 0), Tile(33, 0)];
        int[] live = [Tile(0, 1)];
        int[] seat2 = Junk([.. dealer, .. seat1, .. live], 13);
        int[] seat3 = Junk([.. dealer, .. seat1, .. seat2, .. live], 13);
        return BuildWall(4, [dealer, seat1, seat2, seat3], live);
    }

    private sealed class BoardSnapshot
    {
        public required int[] Scores;
        public required int Honba;
        public required int Sticks;
        public required int[] Dora;
        public required string[] Rivers;
        public required string[] Melds;
        public required bool[] Riichi;
        public required int Hand;
        public required int Hint;
        public required int Drawn;
        public static BoardSnapshot Capture(OriginClient client, WireMessage? reinit = null)
        {
            reinit ??= client.Seen.LastOrDefault(m => m.Tag is "REINIT" or "INIT");
            Check(reinit is not null, "Board snapshot missing INIT/REINIT");
            string[] seed = reinit!.Get("seed").Split(',');
            int[] scores = reinit.Tag == "REINIT"
                ? reinit.Get("ten").Split(',').Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray()
                : [.. client.Scores];
            Check(scores.Length == 4, "Board snapshot scores");
            return new BoardSnapshot
            {
                Scores = scores,
                Honba = client.Honba,
                Sticks = client.Sticks,
                Dora = seed.Skip(5).Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray(),
                Rivers = Enumerable.Range(0, 4).Select(i => string.Join(',', client.Rivers[i])).ToArray(),
                Melds = Enumerable.Range(0, 4).Select(i => client.Melds[i]).ToArray(),
                Riichi = [.. client.Riichi],
                Hand = client.Hand.Count,
                Hint = client.Hint,
                Drawn = client.Drawn
            };
        }
        public void AssertSame(BoardSnapshot other, string label)
        {
            Check(Scores.Length == 4 && other.Scores.Length == 4 && Scores.SequenceEqual(other.Scores), label + " scores changed");
            Check(Honba == other.Honba && Sticks == other.Sticks, label + " honba/sticks changed");
            Check(Dora.SequenceEqual(other.Dora), label + " dora changed");
            Check(Rivers.SequenceEqual(other.Rivers), label + " rivers changed");
            Check(Melds.SequenceEqual(other.Melds), label + " melds changed");
            Check(Riichi.SequenceEqual(other.Riichi), label + " riichi changed");
            Check(Hand == other.Hand, label + " hand size changed");
            Check(Hint == other.Hint, label + " turn/hint changed");
            Check(Drawn == other.Drawn, label + " drawn tile changed");
        }
    }

    private static async Task<OriginClient[]> SeatTable(int port, string[] ids, int type)
    {
        OriginClient[] seats = await OriginClient.LoginAll(port, ids);
        foreach (OriginClient seat in seats) await seat.JoinRanked(type);
        foreach (OriginClient seat in seats)
        {
            try { await seat.Until("GO"); }
            catch (Exception error) { throw new Exception(error.Message + " seat seen=" + string.Join(',', seat.Seen.Select(m => m.Tag))); }
        }
        foreach (OriginClient seat in seats) await seat.Send("<GOK />");
        foreach (OriginClient seat in seats)
        {
            try { await seat.Until("TAIKYOKU"); }
            catch (Exception error) { throw new Exception("TAIKYOKU " + error.Message + " seen=" + string.Join(',', seat.Seen.Select(m => m.Tag))); }
        }
        foreach (OriginClient seat in seats) await seat.Send("<NEXTREADY />");
        foreach (OriginClient seat in seats)
        {
            try { await seat.Until("INIT"); }
            catch (Exception error) { throw new Exception("INIT " + error.Message + " seen=" + string.Join(',', seat.Seen.Select(m => m.Tag))); }
        }
        foreach (OriginClient seat in seats) await seat.UntilIdle();
        return seats;
    }

    private static async Task DriveUntil(OriginClient[] seats, Func<OriginClient, bool> ready, int steps = 240)
    {
        for (int i = 0; i < steps; ++i)
        {
            if (seats.Any(ready)) return;
            OriginClient? actor = seats.FirstOrDefault(s => s.CanAct);
            if (actor is null)
            {
                foreach (OriginClient seat in seats) await seat.UntilIdle();
                actor = seats.FirstOrDefault(s => s.CanAct);
                if (actor is null) return;
            }
            try { await actor.ActSafe(); }
            catch (Exception error) { throw new Exception(error.Message + " actorHint=" + actor.Hint + " hand=" + actor.Hand.Count + " seen=" + string.Join(',', actor.Seen.TakeLast(8).Select(m => m.Tag))); }
            foreach (OriginClient seat in seats) await seat.UntilIdle();
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Pass(string name) => Console.WriteLine("PASS A03 " + name);

    private sealed class Harness : IAsyncDisposable
    {
        public required string Directory;
        public required int Port;
        public required SqliteStore Store;
        public required Platform Platform;
        public required ServerSettings Settings;
        public required CancellationTokenSource Stop;
        public Task Host = Task.CompletedTask;

        public static Task<Harness> Start()
        {
            string directory = Path.Combine(Path.GetTempPath(), "tenhou-a03-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start();
            int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
            ServerSettings settings = new() { Port = port, DataDirectory = directory, BotDelayMs = 0, MatchWaitMs = 0 };
            RuleRegistry rules = new(); rules.Register(new RiichiRuleSet()); rules.Register(new SichuanRuleSet()); rules.Register(new GuobiaoRuleSet());
            PresentationRegistry presentations = new(); presentations.Register("riichi-v1", v => new RiichiPresentation(v));
            presentations.Register("mahjong-v1", v => new VariantPresentation(v));
            SqliteStore store = RuntimeStore.Open(directory);
            Platform platform = new(settings, store, rules, presentations);
            return Task.FromResult(new Harness
            {
                Directory = directory, Port = port, Store = store, Platform = platform,
                Settings = settings, Stop = new CancellationTokenSource()
            });
        }

        public string[] Issue(int count) =>
            Enumerable.Range(0, count).Select(i => Platform.IssueLocalId("A03P" + i, i % 2 == 0 ? "M" : "F")).ToArray();

        public async Task Listen()
        {
            Host = new TcpHost(Settings, Platform).RunAsync(Stop.Token);
            await Task.Delay(150);
        }

        public async ValueTask DisposeAsync()
        {
            await Stop.CancelAsync();
            try { await Host; } catch (OperationCanceledException) { }
            Store.Dispose();
            Stop.Dispose();
        }
    }

    private sealed class OriginClient : IDisposable
    {
        private readonly TcpClient tcp = new();
        private readonly Queue<WireMessage> pending = [];
        private readonly List<byte> partial = [];
        public int Port { get; private set; }
        public List<WireMessage> Seen { get; } = [];
        public List<int> Hand { get; } = [];
        public List<int>[] Rivers { get; } = [[], [], [], []];
        public string[] Melds { get; } = ["", "", "", ""];
        public bool[] Riichi { get; } = [false, false, false, false];
        public int[] Dora { get; private set; } = [];
        public int[] Scores { get; private set; } = [250, 250, 250, 250];
        public int Honba { get; private set; }
        public int Sticks { get; private set; }
        public int Discards { get; private set; }
        public string LastDiscard { get; private set; } = "";
        public string Gpid { get; private set; } = "";
        public int Hint { get; private set; }
        public bool Ended { get; private set; }
        public bool Complete { get; private set; }
        public bool NextSent { get; set; }
        public bool CanRiichi => (Hint & 32) != 0;
        public bool CanCall => Hand.Count != 14 && (Hint & 7) != 0;
        public bool CanRon => (Hint & 8) != 0;
        public bool CanTsumo => Hand.Count == 14 && (Hint & 16) != 0;
        public bool CanNuki => (Hint & 128) != 0;
        public bool CanKan => (Hint & 2) != 0;
        public int Drawn { get; private set; } = -1;
        public bool CanAct => !Ended && (Hint != 0 || Hand.Count == 14);

        public static async Task<OriginClient[]> LoginAll(int port, string[] ids)
        {
            OriginClient[] clients = new OriginClient[ids.Length];
            for (int i = 0; i < ids.Length; ++i) clients[i] = await Login(port, ids[i]);
            return clients;
        }

        public static async Task<OriginClient> Login(int port, string id, string gpid = "")
        {
            OriginClient client = new() { Port = port };
            await client.tcp.ConnectAsync(IPAddress.Loopback, port);
            await client.Send("<Z />");
            if (gpid.Length > 0)
                await client.Send(Wire.Encode("HELO", ("name", id), ("gpid", gpid), ("sx", "M"), ("tid", "w0")));
            else
                await client.Send(Wire.Encode("HELO", ("name", id), ("sx", "M"), ("tid", "w0")));
            WireMessage first;
            do { first = await client.UntilAny(); } while (first.Tag == "Z");
            if (first.Tag == "GO") return client;
            Check(first.Tag == "HELO", "Expected HELO or recovery GO, got " + first.Tag);
            if (first.Attributes.ContainsKey("auth"))
                await client.Send(Wire.Encode("AUTH", ("val", A01AuthChecks.AuthResponse(first.Get("auth")))));
            await client.Send("<PXR V=\"9\" />");
            await client.Until("LN");
            return client;
        }

        public async Task JoinRanked(int type)
        {
            await Send(Wire.Encode("JOIN", ("t", "0," + type), ("lobby", "L0000"), ("epoch", 1), ("rid", 1)));
            try { await Until("RESERVATIONS"); }
            catch (Exception error)
            {
                throw new Exception(error.Message + " seen=" + string.Join(',', Seen.Select(m => m.Tag + (m.Tag == "ERR" ? ":" + m.Get("text") : m.Tag == "RESERVATIONS" ? ":" + m.Get("code") : ""))));
            }
        }

        public async Task Send(string text) => await tcp.GetStream().WriteAsync(Encoding.UTF8.GetBytes(text + '\0'));

        public async Task<WireMessage> Until(string tag)
        {
            WireMessage message;
            do
            {
                message = await UntilAny();
                if (message.Tag == "ERR") throw new Exception("Server ERR " + message.Get("text") + " while awaiting " + tag);
            } while (message.Tag != tag);
            return message;
        }

        public async Task<WireMessage> UntilAny(TimeSpan? timeout = null)
        {
            using CancellationTokenSource limit = new(timeout ?? TimeSpan.FromSeconds(15));
            while (true)
            {
                if (pending.TryDequeue(out WireMessage? item))
                {
                    Seen.Add(item); Apply(item);
                    if (item.Tag == "ERR") throw new Exception("Server ERR " + item.Get("text"));
                    return item;
                }
                byte[] buffer = new byte[8192];
                int count = await tcp.GetStream().ReadAsync(buffer, limit.Token);
                if (count == 0) throw new Exception("Connection closed");
                for (int i = 0; i < count; ++i)
                    if (buffer[i] == 0) { pending.Enqueue(Wire.Parse(Encoding.UTF8.GetString(partial.ToArray()))); partial.Clear(); }
                    else partial.Add(buffer[i]);
            }
        }

        public async Task Pump()
        {
            while (tcp.Available > 0 || pending.Count > 0)
            {
                try { await UntilAny(TimeSpan.FromMilliseconds(20)); }
                catch (OperationCanceledException) { break; }
            }
        }

        public async Task UntilIdle()
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(30);
            while (DateTime.UtcNow < until)
            {
                if (tcp.Available == 0 && pending.Count == 0)
                {
                    await Task.Delay(5);
                    if (tcp.Available == 0 && pending.Count == 0) return;
                }
                try { await UntilAny(TimeSpan.FromMilliseconds(15)); }
                catch (OperationCanceledException) { return; }
                until = DateTime.UtcNow.AddMilliseconds(20);
            }
        }

        public async Task ActSafe()
        {
            if (CanRon) { await Send("<N type=\"6\" />"); Hint = 0; await UntilIdle(); return; }
            if (CanTsumo) { await Send("<N type=\"7\" />"); Hint = 0; await UntilIdle(); return; }
            if (CanCall) { await Send("<N />"); Hint = 0; await UntilIdle(); return; }
            if (Hand.Count == 14)
            {
                int tile = Drawn >= 0 && Hand.Contains(Drawn) ? Drawn : Hand[^1];
                await Send(Wire.Encode("D", ("p", tile)));
                Hint = 0;
                try
                {
                    DateTime until = DateTime.UtcNow.AddMilliseconds(800);
                    int before = Hand.Count;
                    while (DateTime.UtcNow < until && Hand.Count == before && !Ended)
                    {
                        try { await UntilAny(TimeSpan.FromMilliseconds(40)); }
                        catch (OperationCanceledException) { }
                    }
                    if (Hand.Count == before && !Ended) throw new Exception("Discard was not confirmed seen=" + string.Join(',', Seen.TakeLast(6).Select(m => m.Tag)));
                    await Pump();
                }
                catch (Exception error) { throw new Exception(error.Message + " discard=" + tile + " hand=" + string.Join(',', Hand)); }
                return;
            }
            if (Hint != 0) { await Send("<N />"); Hint = 0; await UntilIdle(); }
        }

        public async Task SendKan()
        {
            int tile = Hand.GroupBy(t => t / 4).First(g => g.Count() == 4).First();
            await Send(Wire.Encode("N", ("type", 4), ("hai", tile)));
        }

        public async Task DiscardDrawn() => await Discard(Drawn >= 0 && Hand.Contains(Drawn) ? Drawn : Hand[^1]);

        public async Task DiscardJunk()
        {
            int tile = Hand.First(t => Drawn < 0 || t != Drawn);
            await Discard(tile);
        }

        public async Task DrawThenDiscard(int draw, int discard)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < until && Drawn != draw)
            {
                try { await UntilAny(TimeSpan.FromMilliseconds(40)); }
                catch (OperationCanceledException) { }
            }
            Check(Drawn == draw, "Expected draw " + draw + " got " + Drawn + " seen=" + string.Join(',', Seen.TakeLast(8).Select(m => m.Tag)));
            await Discard(discard);
        }

        public async Task Discard(int tile)
        {
            await Send(Wire.Encode("D", ("p", tile)));
            DateTime until = DateTime.UtcNow.AddMilliseconds(800);
            int before = Hand.Count;
            while (DateTime.UtcNow < until && Hand.Count == before && !Ended)
            {
                try { await UntilAny(TimeSpan.FromMilliseconds(40)); }
                catch (OperationCanceledException) { }
            }
            if (Hand.Count == before && !Ended) throw new Exception("Discard was not confirmed tile=" + tile + " seen=" + string.Join(',', Seen.TakeLast(8).Select(m => m.Tag)));
            await Pump();
        }

        private void Apply(WireMessage message)
        {
            if (message.Tag == "GO") Gpid = message.Get("gpid");
            if (message.Tag is "INIT" or "REINIT")
            {
                Hand.Clear();
                Hand.AddRange(message.Get("hai").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, CultureInfo.InvariantCulture)));
                string[] seed = message.Get("seed").Split(',');
                if (seed.Length >= 3) { Honba = int.Parse(seed[1], CultureInfo.InvariantCulture); Sticks = int.Parse(seed[2], CultureInfo.InvariantCulture); }
                Scores = message.Get("ten").Split(',').Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                Hint = message.Attributes.ContainsKey("t") ? int.Parse(message.Get("t"), CultureInfo.InvariantCulture) : 0;
                Drawn = Hand.Count == 14 ? Hand[^1] : -1;
                Ended = false;
                NextSent = false;
                Dora = seed.Skip(5).Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                foreach (List<int> river in Rivers) river.Clear();
                Array.Fill(Melds, "");
                Array.Fill(Riichi, false);
                if (message.Tag == "REINIT")
                    for (int i = 0; i < 4; ++i)
                    {
                        if (message.Attributes.ContainsKey("m" + i)) Melds[i] = message.Get("m" + i);
                        if (!message.Attributes.ContainsKey("kawa" + i)) continue;
                        int[] kawa = message.Get("kawa" + i).Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                        if (kawa.Contains(255)) Riichi[i] = true;
                        Rivers[i].AddRange(kawa.Where(v => v < 254));
                    }
            }
            if (message.Tag == "SAIKAI" && message.Attributes.ContainsKey("ba"))
            {
                string[] ba = message.Get("ba").Split(',');
                Honba = int.Parse(ba[0], CultureInfo.InvariantCulture);
                Sticks = int.Parse(ba[1], CultureInfo.InvariantCulture);
            }
            if (message.Tag.Length > 1 && "TUVW".Contains(message.Tag[0]) && char.IsAsciiDigit(message.Tag[1]) && message.Tag[0] == 'T')
            {
                Drawn = int.Parse(message.Tag[1..], CultureInfo.InvariantCulture);
                Hand.Add(Drawn);
                Hint = message.Attributes.ContainsKey("t") ? int.Parse(message.Get("t"), CultureInfo.InvariantCulture) : 0;
            }
            if (message.Tag.Length > 1 && "DEFGdefg".Contains(message.Tag[0]) && message.Tag.Skip(1).All(char.IsAsciiDigit))
            {
                int tile = int.Parse(message.Tag[1..], CultureInfo.InvariantCulture);
                if (message.Tag[0] is 'D' or 'd') { Hand.Remove(tile); Drawn = -1; }
                int riverSeat = "DEFGdefg".IndexOf(message.Tag[0]) % 4;
                Rivers[riverSeat].Add(tile);
                LastDiscard = message.Tag;
                ++Discards;
                Hint = message.Attributes.ContainsKey("t") ? int.Parse(message.Get("t"), CultureInfo.InvariantCulture) : 0;
            }
            if (message.Attributes.ContainsKey("t"))
            {
                Hint = int.Parse(message.Get("t"), CultureInfo.InvariantCulture);
            }
            else             if (message.Tag is "REACH" or "N" or "DORA")
                Hint = Hint;
            if (message.Tag == "REACH" && message.Get("step") == "2" && int.TryParse(message.Get("who"), out int reachWho))
            {
                Riichi[reachWho] = true;
                ++Sticks;
                if (message.Attributes.ContainsKey("ten"))
                    Scores = message.Get("ten").Split(',').Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                else if (reachWho >= 0 && reachWho < Scores.Length)
                    Scores[reachWho] -= 10;
            }
            if (message.Tag == "N" && message.Attributes.ContainsKey("m") && int.TryParse(message.Get("who"), out int meldWho))
            {
                Melds[meldWho] = message.Get("m");
                if (int.TryParse(message.Get("m").Split(',')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int meldCode)
                    && (meldCode & 8) != 0 && (meldCode & 16) == 0 && LastDiscard.Length > 1)
                {
                    int riverSeat = "DEFGdefg".IndexOf(LastDiscard[0]) % 4;
                    if (riverSeat >= 0 && Rivers[riverSeat].Count > 0) Rivers[riverSeat].RemoveAt(Rivers[riverSeat].Count - 1);
                }
            }
            if (message.Tag is "AGARI" or "RYUUKYOKU") { Ended = true; Hint = 0; if (message.Attributes.ContainsKey("owari")) Complete = true; }
            if (message.Tag == "PROF") Complete = true;
        }

        public void Dispose() => tcp.Dispose();
    }
}
