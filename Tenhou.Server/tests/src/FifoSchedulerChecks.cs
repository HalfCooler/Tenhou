using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Tenhou.Server.Application;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Tests;

public static class FifoSchedulerChecks
{
    public const int X = 17;
    public const int Y = 25;
    public const int Z = 1;
    public const int W = 9;
    public const int FastFourEast = 0x41;
    public const int SpecialFourEast = 0x21;

    private static int passed;
    private static int failed;

    public static int Run(string[] args)
    {
        passed = 0;
        failed = 0;
        string filter = args.Length == 0 ? "ALL" : args[0].ToUpperInvariant();
        try
        {
            AssertOriginTypes();
            RunCase("F01", filter, F01);
            RunCase("F02", filter, F02);
            RunCase("F03", filter, F03);
            RunCase("F04", filter, F04);
            RunCase("F05", filter, F05);
            RunCase("F06", filter, F06);
            RunCase("F07", filter, F07);
            RunCase("F08", filter, F08);
            RunCase("F09", filter, F09);
            RunCase("F10", filter, F10);
            RunCase("F11", filter, F11);
            RunCase("F12", filter, F12);
            RunCase("F15", filter, F15);
            RunCase("F16", filter, F16);
            RunCase("RETURN", filter, ReturnAcrossTables);
        }
        catch (Exception error)
        {
            ++failed;
            Console.WriteLine("FAIL " + error.Message);
            Console.WriteLine(error);
            return 1;
        }
        Console.WriteLine($"FifoSchedulerChecks passed={passed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }

    private static void RunCase(string id, string filter, Action body)
    {
        if (filter is not ("ALL" or "") && filter != id) return;
        body();
        ++passed;
        Console.WriteLine("PASS " + id);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void AssertOriginTypes()
    {
        FieldInfo field = typeof(Platform).GetField("OriginTypes", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new Exception("OriginTypes missing");
        IDictionary table = field.GetValue(null) as IDictionary ?? throw new Exception("OriginTypes is not a dictionary");
        Check(table.Count == 40, "OriginTypes length expected 40, actual " + table.Count);
        Check(OriginPlayers(table, X) == 3, "X=17 must be 3-player");
        Check(OriginPlayers(table, Y) == 3, "Y=25 must be 3-player");
        Check(OriginPlayers(table, Z) == 4, "Z=1 must be 4-player");
        Check(OriginPlayers(table, W) == 4, "W=9 must be 4-player");
        Check(OriginLength(table, X) == "east", "X=17 must be east");
        Check(OriginLength(table, Y) == "south", "Y=25 must be south");
        Check(OriginLength(table, Z) == "east", "Z=1 must be east");
        Check(OriginLength(table, W) == "south", "W=9 must be south");
        Check(OriginPlayers(table, FastFourEast) == 4 && OriginLength(table, FastFourEast) == "east", "0x41 four east");
        Check(OriginPlayers(table, SpecialFourEast) == 4 && OriginLength(table, SpecialFourEast) == "east", "0x21 four east");
        Console.WriteLine("PASS OriginTypes length=40 X=17/3east Y=25/3south Z=1/4east W=9/4south");
        ++passed;
    }

    private static object OriginRule(IDictionary table, int type)
    {
        Check(table.Contains(type), "OriginTypes missing " + type);
        return table[type] ?? throw new Exception("OriginTypes null rule " + type);
    }

    private static int OriginPlayers(IDictionary table, int type)
    {
        object rule = OriginRule(table, type);
        object options = rule.GetType().GetProperty("Options")?.GetValue(rule) as RiichiOptions
            ?? throw new Exception("OriginTypes options missing");
        return ((RiichiOptions)options).Players;
    }

    private static string OriginLength(IDictionary table, int type)
    {
        object rule = OriginRule(table, type);
        object options = rule.GetType().GetProperty("Options")?.GetValue(rule) as RiichiOptions
            ?? throw new Exception("OriginTypes options missing");
        return ((RiichiOptions)options).Length;
    }

    private static int OriginSlot(IDictionary table, int type)
    {
        object rule = OriginRule(table, type);
        object? slot = rule.GetType().GetProperty("Slot")?.GetValue(rule);
        return slot is int value ? value : throw new Exception("OriginTypes slot missing");
    }

    private static IDictionary LoadOriginTypes()
    {
        FieldInfo field = typeof(Platform).GetField("OriginTypes", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new Exception("OriginTypes missing");
        return field.GetValue(null) as IDictionary ?? throw new Exception("OriginTypes is not a dictionary");
    }

    private static FifoScheduler CreateScheduler(int maxTables)
    {
        IDictionary origin = LoadOriginTypes();
        FifoScheduler scheduler = new(maxTables);
        foreach (DictionaryEntry entry in origin)
        {
            int type = (int)entry.Key!;
            scheduler.RegisterType(new FifoTypeSpec(type, OriginPlayers(origin, type), OriginSlot(origin, type)));
        }
        return scheduler;
    }

    private static void Admit(FifoScheduler scheduler, params string[] ids)
    {
        foreach (string id in ids) scheduler.Admit(id, 1);
    }

    private static string QueueText(FifoScheduler scheduler, int type) =>
        string.Join("", scheduler.QueuePlayers(type));

    private static string TablesText(FifoScheduler scheduler) =>
        string.Join(";", scheduler.Snapshot().Tables.Where(t => !t.Fixture).Select(t => t.Type + ":" + string.Join("", t.PlayerIds)));

    private static void Report(string id, FifoScheduler scheduler, FifoEventResult last)
    {
        FifoSnapshot snap = scheduler.Snapshot();
        string candidates = last.Candidates.Count == 0
            ? "-"
            : string.Join("|", last.Candidates.Select(c => c.Type + ":" + string.Join("", c.PlayerIds) + "@" + c.HeadSequence));
        string remain = string.Join(" ", new[] { X, Y, Z, W, FastFourEast, SpecialFourEast }
            .Select(type => type + "=" + QueueText(scheduler, type)));
        Console.WriteLine($"{id} candidates={candidates} remain={remain} opened={last.OpenedTables.Count} scheduleRuns={last.ScheduleRuns} scheduleTotal={snap.ScheduleCount} tables={TablesText(scheduler)} occupied={snap.OccupiedTables}/{snap.MaxTables}");
        Check(scheduler.CheckInvariants(out string error), id + " invariant: " + error);
    }

    private static void ExpectQueue(FifoScheduler scheduler, int type, string players, string label)
    {
        Check(QueueText(scheduler, type) == players, label + " expected " + players + " actual " + QueueText(scheduler, type));
    }

    private static void ExpectNoRealTables(FifoScheduler scheduler, string label) =>
        Check(scheduler.Snapshot().Tables.All(t => t.Fixture), label + " unexpected table " + TablesText(scheduler));

    private static void F01()
    {
        FifoScheduler s = CreateScheduler(4);
        Admit(s, "A", "B", "C");
        FifoEventResult a = s.Join("A", X, 1);
        Report("F01.A", s, a);
        ExpectQueue(s, X, "A", "F01 after A");
        ExpectNoRealTables(s, "F01 after A");
        FifoEventResult b = s.Join("B", X, 1);
        Report("F01.B", s, b);
        ExpectQueue(s, X, "AB", "F01 after B");
        ExpectNoRealTables(s, "F01 after B");
        Check(s.TryGetSequence("A", X, out long seqA), "F01 A sequence missing");
        Check(s.TryGetSequence("B", X, out long seqB), "F01 B sequence missing");
        Check(seqA < seqB, "F01 sequences");
        s.Heartbeat("A");
        s.Heartbeat("B");
        FifoEventResult time = s.AdvanceTime(24L * 60 * 60 * 1000);
        Report("F01.TIME", s, time);
        Check(time.ScheduleRuns == 0, "F01 time must not schedule");
        ExpectQueue(s, X, "AB", "F01 after 24h");
        Check(s.TryGetSequence("A", X, out long seqA2) && seqA2 == seqA, "F01 A clock changed ticket");
        Check(s.TryGetSequence("B", X, out long seqB2) && seqB2 == seqB, "F01 B clock changed ticket");
        ExpectNoRealTables(s, "F01 after 24h");
        FifoEventResult c = s.Join("C", X, 1);
        Report("F01.C", s, c);
        Check(c.OpenedTables.Count == 1, "F01 C must open one table before return");
        Check(string.Join("", c.OpenedTables[0].PlayerIds) == "ABC", "F01 seats ABC");
        Check(c.OpenedTables[0].PlayerIds.Count == 3, "F01 three real seats");
        ExpectQueue(s, X, "", "F01 remaining");
        Check(c.ScheduleRuns >= 1, "F01 C scheduled");
    }

    private static void F02()
    {
        FifoScheduler s = CreateScheduler(4);
        Admit(s, "A", "B", "C", "D");
        s.Join("A", Z, 1); s.Join("B", Z, 1);
        FifoEventResult c = s.Join("C", Z, 1);
        Report("F02.C", s, c);
        ExpectQueue(s, Z, "ABC", "F02 wait");
        ExpectNoRealTables(s, "F02 wait");
        FifoEventResult d = s.Join("D", Z, 1);
        Report("F02.D", s, d);
        Check(d.OpenedTables.Count == 1, "F02 unique table");
        Check(string.Join("", d.OpenedTables[0].PlayerIds) == "ABCD", "F02 ABCD");
        Check(d.OpenedTables[0].PlayerIds.Count == 4, "F02 four real seats");
        ExpectQueue(s, Z, "", "F02 remaining");
    }

    private static void FillThenQueueX(FifoScheduler s, string ids)
    {
        s.OccupyFixtureTables(s.MaxTables);
        foreach (char ch in ids)
        {
            FifoEventResult join = s.Join(ch.ToString(), X, 1);
            Check(join.OpenedTables.Count == 0, "backlog join opened a table while full");
        }
        ExpectQueue(s, X, ids, "backlog " + ids);
    }

    private static void F03()
    {
        FifoScheduler two = CreateScheduler(2);
        Admit(two, "A", "B", "C", "D", "E", "F", "G", "H");
        FillThenQueueX(two, "ABCDEFGH");
        FifoEventResult releaseTwo = two.ReleaseAny(2);
        Report("F03.release2", two, releaseTwo);
        Check(releaseTwo.OpenedTables.Count == 2, "F03 two tables");
        Check(string.Join("", releaseTwo.OpenedTables[0].PlayerIds) == "ABC", "F03 first ABC");
        Check(string.Join("", releaseTwo.OpenedTables[1].PlayerIds) == "DEF", "F03 second DEF");
        ExpectQueue(two, X, "GH", "F03 remain GH");

        FifoScheduler one = CreateScheduler(2);
        Admit(one, "A", "B", "C", "D", "E", "F", "G", "H");
        FillThenQueueX(one, "ABCDEFGH");
        FifoEventResult releaseOne = one.ReleaseAny(1);
        Report("F03.release1", one, releaseOne);
        Check(releaseOne.OpenedTables.Count == 1, "F03 one table");
        Check(string.Join("", releaseOne.OpenedTables[0].PlayerIds) == "ABC", "F03 first ABC only");
        ExpectQueue(one, X, "DEFGH", "F03 remain DEFGH");
        FifoEventResult releaseNext = one.ReleaseAny(1);
        Report("F03.releaseNext", one, releaseNext);
        Check(releaseNext.OpenedTables.Count == 1, "F03 second release opens DEF");
        Check(string.Join("", releaseNext.OpenedTables[0].PlayerIds) == "DEF", "F03 DEF");
        ExpectQueue(one, X, "GH", "F03 remain GH after second release");
    }

    private static void F04()
    {
        FifoScheduler s = CreateScheduler(4);
        Admit(s, "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K");
        s.Join("A", X, 1); s.Join("B", X, 1);
        s.Join("C", Y, 1); s.Join("D", Y, 1);
        s.Join("E", Z, 1); s.Join("F", Z, 1); s.Join("G", Z, 1);
        s.Join("H", W, 1); s.Join("I", W, 1);
        FifoEventResult j = s.Join("J", W, 1);
        Report("F04.wait", s, j);
        ExpectNoRealTables(s, "F04 wait");
        ExpectQueue(s, X, "AB", "F04 X");
        ExpectQueue(s, Y, "CD", "F04 Y");
        ExpectQueue(s, Z, "EFG", "F04 Z");
        ExpectQueue(s, W, "HIJ", "F04 W");
        FifoEventResult k = s.Join("K", Y, 1);
        Report("F04.K", s, k);
        Check(k.OpenedTables.Count == 1, "F04 only Y opens");
        Check(k.OpenedTables[0].Type == Y && string.Join("", k.OpenedTables[0].PlayerIds) == "CDK", "F04 CDK");
        ExpectQueue(s, X, "AB", "F04 X unchanged");
        ExpectQueue(s, Y, "", "F04 Y emptied");
        ExpectQueue(s, Z, "EFG", "F04 Z unchanged");
        ExpectQueue(s, W, "HIJ", "F04 W unchanged");
    }

    private static void F05()
    {
        FifoScheduler s = CreateScheduler(1);
        Admit(s, "A", "B", "C");
        s.OccupyFixtureTables(1);
        s.Join("A", X, 1);
        s.Join("B", X, 1);
        Check(s.TryGetSequence("A", X, out long seqA), "F05 A seq");
        FifoEventResult dup = s.Join("A", X, 1);
        Check(dup.Duplicate, "F05 duplicate JOIN");
        Check(s.TryGetSequence("A", X, out long seqA2) && seqA2 == seqA, "F05 duplicate must keep sequence");
        FifoEventResult c = s.Join("C", X, 1);
        Report("F05.dup", s, c);
        ExpectQueue(s, X, "ABC", "F05 after duplicate");
        Check(s.TryGetSequence("A", X, out long seqA3) && seqA3 == seqA, "F05 A not moved after C");
        s.Cancel("B", X);
        FifoEventResult rejoin = s.Join("B", X, 1);
        Report("F05.rejoin", s, rejoin);
        ExpectQueue(s, X, "ACB", "F05 after rejoin");
        Check(s.TryGetSequence("A", X, out long seqA4) && seqA4 == seqA, "F05 A sequence unchanged after B rejoin");
        Check(s.TryGetSequence("B", X, out long seqB) && seqB > seqA, "F05 B got new sequence");
        Check(s.TryGetSequence("C", X, out long seqC) && seqC < seqB, "F05 C stays ahead of rejoined B");
    }

    private static void F06()
    {
        FifoScheduler s = CreateScheduler(2);
        Admit(s, "A", "B", "C", "D", "E", "F");
        s.OccupyFixtureTables(2);
        s.Join("A", X, 1);
        s.Join("A", Y, 1);
        s.Join("D", Y, 1);
        s.Join("E", Y, 1);
        s.Join("B", X, 1);
        s.Join("C", X, 1);
        FifoEventResult last = s.Join("F", Y, 1);
        Report("F06.queued", s, last);
        ExpectQueue(s, X, "ABC", "F06 X");
        ExpectQueue(s, Y, "ADEF", "F06 Y");
        Check(last.OpenedTables.Count == 0, "F06 full capacity");
        FifoEventResult release = s.ReleaseAny(2);
        Report("F06.release", s, release);
        Check(release.OpenedTables.Count == 2, "F06 two tables");
        Check(release.OpenedTables[0].Type == X && string.Join("", release.OpenedTables[0].PlayerIds) == "ABC", "F06 first X ABC");
        Check(release.OpenedTables[1].Type == Y && string.Join("", release.OpenedTables[1].PlayerIds) == "DEF", "F06 second Y DEF");
        Check(s.IsSeated("A") && s.Snapshot().Tables.Count(t => !t.Fixture && t.PlayerIds.Contains("A")) == 1, "F06 A one table");
        Check(!s.Snapshot().ReverseIndex.ContainsKey("A"), "F06 A no leftover tickets");
        ExpectQueue(s, Y, "", "F06 Y no A leftover");
        ExpectQueue(s, X, "", "F06 X empty");
    }

    private static void F07()
    {
        FifoScheduler s = CreateScheduler(1);
        Admit(s, "A", "B", "C", "D");
        s.OccupyFixtureTables(1);
        s.Join("A", X, 1);
        s.Join("B", Y, 1);
        s.Join("C", Y, 1);
        FifoEventResult d = s.Join("D", Y, 1);
        Report("F07.queued", s, d);
        ExpectQueue(s, X, "A", "F07 X wait");
        ExpectQueue(s, Y, "BCD", "F07 Y ready but full");
        FifoEventResult release = s.ReleaseAny(1);
        Report("F07.release", s, release);
        Check(release.OpenedTables.Count == 1, "F07 one table");
        Check(release.OpenedTables[0].Type == Y && string.Join("", release.OpenedTables[0].PlayerIds) == "BCD", "F07 Y BCD");
        ExpectQueue(s, X, "A", "F07 X still A");
        ExpectQueue(s, Y, "", "F07 Y empty");
    }

    private static void F08()
    {
        FifoScheduler s = CreateScheduler(1);
        Admit(s, "A", "B", "C", "D", "E", "F");
        s.OccupyFixtureTables(1);
        foreach (string id in new[] { "A", "B", "C", "D", "E", "F" }) s.Join(id, Z, 1);
        ExpectQueue(s, Z, "ABCDEF", "F08 queued");
        s.Disconnect("A", 1);
        s.SetTypeEligible("C", Z, false);
        Check(!s.Snapshot().ReverseIndex.ContainsKey("A"), "F08 A reverse index cleared");
        Check(!s.Snapshot().ReverseIndex.ContainsKey("C"), "F08 C reverse index cleared");
        ExpectQueue(s, Z, "BDEF", "F08 remaining valid");
        FifoEventResult release = s.ReleaseAny(1);
        Report("F08.release", s, release);
        Check(release.OpenedTables.Count == 1, "F08 one table");
        Check(string.Join("", release.OpenedTables[0].PlayerIds) == "BDEF", "F08 BDEF");
        Check(!s.IsSeated("A") && !s.IsSeated("C"), "F08 A/C not seated");
        Check(!s.Snapshot().ReverseIndex.ContainsKey("A") && !s.Snapshot().ReverseIndex.ContainsKey("C"), "F08 invalid tickets stay gone");
    }

    private static void F09()
    {
        FifoScheduler s = CreateScheduler(4);
        Admit(s, "A", "B", "C");
        s.Join("A", X, 1);
        s.Join("B", X, 1);
        ExpectQueue(s, X, "AB", "F09 start");
        s.Disconnect("A", 1);
        Check(s.HasRestoreIntent("A"), "F09 restore intent stored");
        ExpectQueue(s, X, "B", "F09 after disconnect A not counted");
        s.Resume("A", 1);
        ExpectQueue(s, X, "BA", "F09 resume to tail");
        FifoEventResult stale = s.Disconnect("A", 0);
        Report("F09.stale", s, stale);
        ExpectQueue(s, X, "BA", "F09 old disconnect ignored");
        FifoEventResult c = s.Join("C", X, 1);
        Report("F09.C", s, c);
        Check(c.OpenedTables.Count == 1 && string.Join("", c.OpenedTables[0].PlayerIds) == "BAC", "F09 BAC");

        FifoScheduler login = CreateScheduler(4);
        Admit(login, "A", "B");
        login.Join("A", X, 1);
        login.Join("B", X, 1);
        login.Disconnect("A", 1);
        login.NewLogin("A", 2);
        ExpectQueue(login, X, "B", "F09 new login does not requeue");
        Check(!login.HasRestoreIntent("A"), "F09 new login clears intent");

        FifoScheduler exit = CreateScheduler(4);
        Admit(exit, "A", "B");
        exit.Join("A", X, 1);
        exit.Join("B", X, 1);
        exit.Disconnect("A", 1);
        exit.Exit("A");
        exit.Resume("A", 1);
        ExpectQueue(exit, X, "B", "F09 explicit exit does not requeue");
    }

    private static void F10()
    {
        FifoScheduler first = CreateScheduler(4);
        Admit(first, "A", "B", "C");
        first.Join("A", X, 1);
        first.Join("B", X, 1);
        first.Cancel("B", X);
        FifoEventResult addC = first.Join("C", X, 1);
        Report("F10.cancelThenJoin", first, addC);
        ExpectQueue(first, X, "AC", "F10 remain AC");
        ExpectNoRealTables(first, "F10 cancel first");
        FifoEventResult dupCancel = first.Cancel("B", X);
        Check(dupCancel.OpenedTables.Count == 0, "F10 duplicate cancel");
        ExpectQueue(first, X, "AC", "F10 duplicate cancel no side effect");

        FifoScheduler second = CreateScheduler(4);
        Admit(second, "A", "B", "C");
        second.Join("A", X, 1);
        second.Join("B", X, 1);
        FifoEventResult joinC = second.Join("C", X, 1);
        Report("F10.joinThenCancel", second, joinC);
        Check(joinC.OpenedTables.Count == 1 && string.Join("", joinC.OpenedTables[0].PlayerIds) == "ABC", "F10 ABC seated");
        FifoEventResult lateCancel = second.Cancel("B", X);
        Report("F10.lateCancel", second, lateCancel);
        Check(second.IsSeated("A") && second.IsSeated("B") && second.IsSeated("C"), "F10 late cancel does not break table");
        Check(second.Snapshot().Tables.Count(t => !t.Fixture) == 1, "F10 table remains");
        second.Cancel("B", X);
        Check(second.Snapshot().Tables.Count(t => !t.Fixture) == 1, "F10 duplicate cancel after seat");
    }

    private static void F11()
    {
        FifoScheduler s = CreateScheduler(4);
        Admit(s, "A", "B", "C");
        s.Join("B", X, 1);
        s.Join("C", Y, 1);
        s.Join("A", X, 1);
        s.Join("A", Y, 1);
        ExpectQueue(s, X, "BA", "F11 X before cancel");
        ExpectQueue(s, Y, "CA", "F11 Y before cancel");
        FifoEventResult cancel = s.CancelAll("A");
        Report("F11.cancelAll", s, cancel);
        ExpectQueue(s, X, "B", "F11 A gone from X");
        ExpectQueue(s, Y, "C", "F11 A gone from Y");
        Check(!s.Snapshot().ReverseIndex.ContainsKey("A"), "F11 A reverse index empty");
        FifoEventResult illegal = s.Join("A", 999, 1);
        Check(!illegal.Accepted && illegal.Code == "UNSUPPORTED_TYPE", "F11 illegal type");
        FifoEventResult lobby = s.Join("A", X, 1, lobbyOk: false);
        Check(!lobby.Accepted && lobby.Code == "STALE_LOBBY", "F11 wrong lobby");
        FifoEventResult stale = s.Join("A", X, 1, epochOk: false);
        Check(!stale.Accepted && stale.Code == "STALE_LOBBY", "F11 stale request");
        ExpectQueue(s, X, "B", "F11 illegal does not change others X");
        ExpectQueue(s, Y, "C", "F11 illegal does not change others Y");
        Report("F11.illegal", s, stale);
    }

    private static void F12()
    {
        FifoScheduler s = CreateScheduler(4);
        Admit(s, "A", "B", "C");
        int attempts = 0;
        s.SetCommitHandler(_ =>
        {
            ++attempts;
            return attempts == 1 ? FifoCommitOutcome.FailedUncommitted : FifoCommitOutcome.Succeeded;
        });
        s.Join("A", X, 1);
        s.Join("B", X, 1);
        Check(s.TryGetSequence("A", X, out long seqA), "F12 A seq before fail");
        Check(s.TryGetSequence("B", X, out long seqB), "F12 B seq before fail");
        FifoEventResult fail = s.Join("C", X, 1);
        Report("F12.fail", s, fail);
        Check(fail.OpenedTables.Count == 0, "F12 no table on failed commit");
        Check(s.CommittedTables == 0, "F12 no committed table / no GO");
        ExpectQueue(s, X, "ABC", "F12 order kept");
        Check(s.TryGetSequence("A", X, out long seqA2) && seqA2 == seqA, "F12 A sequence kept");
        Check(s.TryGetSequence("B", X, out long seqB2) && seqB2 == seqB, "F12 B sequence kept");
        Check(s.TryGetSequence("C", X, out long seqC) && seqC > seqB, "F12 C sequence kept");
        Check(s.StorageFault, "F12 storage fault recorded");
        FifoEventResult recover = s.RecoverStorage();
        Report("F12.recover", s, recover);
        Check(recover.OpenedTables.Count == 1, "F12 recover opens exactly one table");
        Check(string.Join("", recover.OpenedTables[0].PlayerIds) == "ABC", "F12 recover ABC");
        Check(s.CommittedTables == 1, "F12 one committed table");
        ExpectQueue(s, X, "", "F12 empty after recover");

        FifoScheduler seated = CreateScheduler(4);
        Admit(seated, "A", "B", "C");
        seated.Join("A", X, 1);
        seated.Join("B", X, 1);
        FifoEventResult opened = seated.Join("C", X, 1);
        string tableId = opened.OpenedTables[0].Id;
        seated.Disconnect("A", 1);
        FifoEventResult resume = seated.Resume("A", 1);
        Report("F12.postCommitResume", seated, resume);
        Check(seated.IsSeated("A") && seated.SeatedTable("A") == tableId, "F12 resume original table");
        Check(resume.OpenedTables.Count == 0, "F12 resume does not open another table");
        Check(seated.CommittedTables == 1, "F12 still one table");
        ExpectQueue(seated, X, "", "F12 seated resume no requeue");
    }

    private static void F15()
    {
        FifoScheduler s = CreateScheduler(4);
        Admit(s, "A", "B", "C", "D", "E", "F", "G", "H", "I");
        s.SetTypeEligible("I", Z, false);
        FifoEventResult blocked = s.Join("I", Z, 1);
        Check(!blocked.Accepted && blocked.Code == "INELIGIBLE", "F15 ineligible cannot join");
        ExpectQueue(s, Z, "", "F15 ineligible does not occupy head");

        s.OccupyFixtureTables(s.MaxTables);
        s.Join("A", Z, 1); s.Join("B", Z, 1); s.Join("C", Z, 1);
        s.Join("D", FastFourEast, 1); s.Join("E", FastFourEast, 1); s.Join("F", FastFourEast, 1);
        s.Join("G", SpecialFourEast, 1); s.Join("H", SpecialFourEast, 1);
        FifoEventResult wait = s.Join("I", FastFourEast, 1);
        Report("F15.wait", s, wait);
        ExpectQueue(s, Z, "ABC", "F15 Z not mixed");
        ExpectQueue(s, FastFourEast, "DEFI", "F15 fast queue");
        ExpectQueue(s, SpecialFourEast, "GH", "F15 special queue");
        Check(wait.OpenedTables.Count == 0, "F15 full capacity holds ready queues");

        IDictionary origin = LoadOriginTypes();
        Check(s.SlotTicketCount(OriginSlot(origin, Z)) == 3, "F15 Z slot count");
        Check(s.SlotTicketCount(OriginSlot(origin, FastFourEast)) == 4, "F15 fast slot count");
        Check(s.SlotTicketCount(OriginSlot(origin, SpecialFourEast)) == 2, "F15 special slot count");

        s.SetTypeEligible("C", Z, false);
        ExpectQueue(s, Z, "AB", "F15 lost eligibility leaves head");
        Check(!s.Snapshot().ReverseIndex.ContainsKey("C") || !s.Snapshot().ReverseIndex["C"].Contains(Z), "F15 C removed from Z");

        FifoEventResult release = s.ReleaseAny(1);
        Report("F15.release", s, release);
        Check(release.OpenedTables.Count == 1, "F15 one ready queue opens");
        Check(release.OpenedTables[0].Type == FastFourEast && string.Join("", release.OpenedTables[0].PlayerIds) == "DEFI",
            "F15 fast table stays unmixed");
        ExpectQueue(s, Z, "AB", "F15 Z still short");
        ExpectQueue(s, SpecialFourEast, "GH", "F15 special still short");
        Check(s.QueuePlayers(Z).All(id => id != "C"), "F15 C not on Z");
    }

    private static void ReturnAcrossTables()
    {
        foreach (bool releaseByCount in new[] { false, true })
        {
            FifoScheduler fifo = new(2);
            fifo.RegisterType(new FifoTypeSpec(X, 3, 0));
            foreach (char id in "ABCDE") fifo.Admit(id.ToString(), 1);
            foreach (char id in "ABC") fifo.Join(id.ToString(), X, 1);
            string first = fifo.SeatedTable("A");
            Check(first.Length > 0, "missing first table");
            fifo.LeaveSeat("A");
            bool left = fifo.CheckInvariants(out string leaveError);
            foreach (char id in "ADE") fifo.Join(id.ToString(), X, 1);
            string next = fifo.SeatedTable("A");
            Check(next.Length > 0 && next != first, "second table not opened");
            if (releaseByCount) fifo.ReleaseAny(1);
            else fifo.ReleaseTable(first);
            Check(fifo.SeatedTable("A") == next, "old table release erased new seat");
            Check(left, leaveError);
            Check(fifo.CheckInvariants(out string error), error);
        }
    }

    private static void F16()
    {
        int[] seeds = [1, 7, 99, 20261224];
        int eventsPerSeed = 1000;
        foreach (int seed in seeds)
            RunF16Seed(seed, eventsPerSeed);
        Console.WriteLine($"F16 seeds={seeds.Length} eventsPerSeed={eventsPerSeed} totalEvents={seeds.Length * eventsPerSeed}");
    }

    private static void RunF16Seed(int seed, int eventCount)
    {
        FifoScheduler production = CreateScheduler(2);
        FifoReferenceModel reference = new(2, LoadOriginTypes());
        string[] ids = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L"];
        int[] types = [X, Y, Z, W, FastFourEast, SpecialFourEast];
        foreach (string id in ids)
        {
            production.Admit(id, 1);
            reference.Admit(id, 1);
        }
        production.OccupyFixtureTables(2);
        reference.OccupyFixtureTables(2);
        Random random = new(seed);
        List<string> log = [];
        for (int i = 0; i < eventCount; ++i)
        {
            string id = ids[random.Next(ids.Length)];
            int type = types[random.Next(types.Length)];
            int roll = random.Next(10);
            string step;
            switch (roll)
            {
                case 0:
                case 1:
                case 2:
                    production.Join(id, type, 1);
                    reference.Join(id, type, 1);
                    step = "JOIN " + id + " " + type;
                    break;
                case 3:
                    production.Cancel(id, type);
                    reference.Cancel(id, type);
                    step = "CANCEL " + id + " " + type;
                    break;
                case 4:
                    production.CancelAll(id);
                    reference.CancelAll(id);
                    step = "CANCEL_ALL " + id;
                    break;
                case 5:
                    production.Disconnect(id, 1);
                    reference.Disconnect(id, 1);
                    step = "DISCONNECT " + id;
                    break;
                case 6:
                    production.Resume(id, 1);
                    reference.Resume(id, 1);
                    step = "RESUME " + id;
                    break;
                case 7:
                    if (production.OccupiedTables > 0)
                    {
                        production.ReleaseAny(1);
                        reference.ReleaseAny(1);
                        step = "RELEASE";
                    }
                    else
                    {
                        production.Join(id, type, 1);
                        reference.Join(id, type, 1);
                        step = "JOIN " + id + " " + type;
                    }
                    break;
                case 8:
                    production.Heartbeat(id);
                    production.AdvanceTime(1000);
                    reference.Heartbeat();
                    reference.AdvanceTime(1000);
                    step = "TIME";
                    break;
                default:
                    bool eligible = random.Next(2) == 0;
                    production.SetTypeEligible(id, type, eligible);
                    reference.SetTypeEligible(id, type, eligible);
                    step = "ELIGIBLE " + id + " " + type + " " + eligible;
                    break;
            }
            log.Add(i + ":" + step);
            if (!production.CheckInvariants(out string error))
                FailF16(seed, i, log, "production invariant " + error);
            if (!reference.CheckInvariants(out string refError))
                FailF16(seed, i, log, "reference invariant " + refError);
            if (production.NextSequence != reference.NextSequence)
                FailF16(seed, i, log, "nextSequence production=" + production.NextSequence + " reference=" + reference.NextSequence);
            string mismatch = CompareModels(production, reference);
            if (mismatch.Length > 0) FailF16(seed, i, log, mismatch);
        }
        FifoEventResult last = production.Heartbeat("A");
        Report("F16.seed" + seed, production, last);
        Console.WriteLine($"F16 seed={seed} events={eventCount} scheduleTotal={production.ScheduleCount} committed={production.CommittedTables}");
    }

    private static void FailF16(int seed, int index, List<string> log, string reason)
    {
        int start = Math.Max(0, index - 12);
        string prefix = string.Join(" | ", log.Skip(start));
        throw new Exception($"F16 seed={seed} event={index} {reason} prefix={prefix}");
    }

    private static string CompareModels(FifoScheduler production, FifoReferenceModel reference)
    {
        foreach (int type in new[] { X, Y, Z, W, FastFourEast, SpecialFourEast })
        {
            string left = string.Join(",", production.QueuePlayers(type));
            string right = string.Join(",", reference.QueuePlayers(type));
            if (left != right) return "queue " + type + " production=" + left + " reference=" + right;
            string leftSeq = string.Join(",", production.QueueSequences(type));
            string rightSeq = string.Join(",", reference.QueueSequences(type));
            if (leftSeq != rightSeq) return "seq " + type + " production=" + leftSeq + " reference=" + rightSeq;
        }
        string leftTables = string.Join(";", production.Snapshot().Tables.Where(t => !t.Fixture)
            .Select(t => t.Type + ":" + string.Join(",", t.PlayerIds)).Order());
        string rightTables = string.Join(";", reference.Tables.Select(t => t.Type + ":" + string.Join(",", t.PlayerIds)).Order());
        if (leftTables != rightTables) return "tables production=" + leftTables + " reference=" + rightTables;
        if (production.OccupiedTables != reference.OccupiedTables)
            return "occupied production=" + production.OccupiedTables + " reference=" + reference.OccupiedTables;
        if (production.CommittedTables != reference.CommittedTables)
            return "committed production=" + production.CommittedTables + " reference=" + reference.CommittedTables;
        return "";
    }
}

// Independent list model. It must not call FifoScheduler matching methods.
internal sealed class FifoReferenceModel
{
    private readonly Dictionary<int, List<RefTicket>> queues = [];
    private readonly Dictionary<int, int> playersNeeded = [];
    private readonly Dictionary<string, RefPlayer> players = new(StringComparer.Ordinal);
    private readonly List<RefTable> tables = [];
    private readonly int maxTables;
    private long nextSequence;
    private int fixtureSerial;
    private int tableSerial;
    private int committedTables;

    public FifoReferenceModel(int maxTables, IDictionary originTypes)
    {
        this.maxTables = maxTables;
        foreach (DictionaryEntry entry in originTypes)
        {
            int type = (int)entry.Key!;
            object rule = entry.Value!;
            object options = rule.GetType().GetProperty("Options")!.GetValue(rule)!;
            int count = (int)options.GetType().GetProperty("Players")!.GetValue(options)!;
            queues[type] = [];
            playersNeeded[type] = count;
        }
    }

    public int OccupiedTables => tables.Count;
    public int CommittedTables => committedTables;
    public long NextSequence => nextSequence;
    public IReadOnlyList<RefTable> Tables => tables.Where(t => !t.Fixture).ToArray();

    public void Admit(string playerId, long generation)
    {
        players[playerId] = new RefPlayer(playerId) { Generation = generation, Connected = true, InLobby = true };
    }

    public void Join(string playerId, int type, long generation)
    {
        if (!queues.ContainsKey(type)) return;
        if (!players.TryGetValue(playerId, out RefPlayer? player) || !player.Connected) return;
        if (player.Generation != generation || !player.InLobby || player.Seated) return;
        if (!Eligible(player, type)) return;
        if (player.Tickets.ContainsKey(type)) { Schedule(); return; }
        long sequence = ++nextSequence;
        RefTicket ticket = new(playerId, type, sequence, generation);
        queues[type].Add(ticket);
        player.Tickets[type] = ticket;
        player.Restore.RemoveAll(item => item.Type == type);
        Schedule();
    }

    public void Cancel(string playerId, int type)
    {
        if (players.TryGetValue(playerId, out RefPlayer? player))
        {
            Remove(player, type);
            player.Restore.RemoveAll(item => item.Type == type);
        }
        Schedule();
    }

    public void CancelAll(string playerId)
    {
        if (players.TryGetValue(playerId, out RefPlayer? player))
        {
            Drop(player);
            player.Restore.Clear();
        }
        Schedule();
    }

    public void Disconnect(string playerId, long generation)
    {
        if (!players.TryGetValue(playerId, out RefPlayer? player) || player.Generation != generation) return;
        player.Connected = false;
        if (!player.Seated)
        {
            player.Restore.Clear();
            foreach (RefTicket ticket in player.Tickets.Values.OrderBy(t => t.Sequence))
                player.Restore.Add((ticket.Type, ticket.Sequence));
            Drop(player);
        }
        Schedule();
    }

    public void Resume(string playerId, long generation)
    {
        if (!players.TryGetValue(playerId, out RefPlayer? player) || player.Generation != generation) return;
        player.Connected = true;
        if (!player.Seated && player.InLobby)
        {
            foreach ((int type, _) in player.Restore.OrderBy(item => item.Sequence).ToArray())
            {
                if (!queues.ContainsKey(type) || !Eligible(player, type) || player.Tickets.ContainsKey(type)) continue;
                long sequence = ++nextSequence;
                RefTicket ticket = new(playerId, type, sequence, player.Generation);
                queues[type].Add(ticket);
                player.Tickets[type] = ticket;
            }
        }
        player.Restore.Clear();
        Schedule();
    }

    public void SetTypeEligible(string playerId, int type, bool eligible)
    {
        RefPlayer player = players[playerId];
        if (eligible) player.Ineligible.Remove(type);
        else player.Ineligible.Add(type);
        Revalidate(player);
        Schedule();
    }

    public void OccupyFixtureTables(int count)
    {
        for (int i = 0; i < count; ++i)
            tables.Add(new RefTable("fixture-" + (++fixtureSerial).ToString(CultureInfo.InvariantCulture), 0, [], true));
        Schedule();
    }

    public void ReleaseAny(int count)
    {
        foreach (RefTable table in tables.OrderBy(t => t.Id, StringComparer.Ordinal).Take(count).ToArray())
        {
            tables.Remove(table);
            if (table.Fixture) continue;
            foreach (string playerId in table.PlayerIds)
            {
                players[playerId].Seated = false;
                players[playerId].TableId = "";
            }
        }
        Schedule();
    }

    public void Heartbeat() { }
    public void AdvanceTime(long deltaMs) { _ = deltaMs; }

    public IReadOnlyList<string> QueuePlayers(int type) => queues[type].Select(t => t.PlayerId).ToArray();
    public IReadOnlyList<long> QueueSequences(int type) => queues[type].Select(t => t.Sequence).ToArray();

    public bool CheckInvariants(out string error)
    {
        error = "";
        HashSet<string> seated = new(StringComparer.Ordinal);
        foreach (RefTable table in tables.Where(t => !t.Fixture))
        {
            if (table.PlayerIds.Count != playersNeeded[table.Type]) { error = "ref table size"; return false; }
            foreach (string id in table.PlayerIds)
            {
                if (!seated.Add(id) || !players[id].Seated || players[id].Tickets.Count != 0)
                { error = "ref seat " + id; return false; }
            }
        }
        foreach ((int type, List<RefTicket> queue) in queues)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            long previous = 0;
            foreach (RefTicket ticket in queue)
            {
                if (!seen.Add(ticket.PlayerId) || ticket.Sequence <= previous) { error = "ref queue order"; return false; }
                previous = ticket.Sequence;
                if (!players[ticket.PlayerId].Tickets.TryGetValue(type, out RefTicket? indexed) || !ReferenceEquals(indexed, ticket))
                { error = "ref reverse"; return false; }
            }
        }
        if (OccupiedTables < maxTables)
        {
            foreach (int type in queues.Keys)
            {
                if (Peek(type) is not null) { error = "ref unmatched ready queue"; return false; }
            }
        }
        return true;
    }

    private void Schedule()
    {
        while (OccupiedTables < maxTables)
        {
            foreach (RefPlayer player in players.Values) Revalidate(player);
            RefPick? best = null;
            foreach (int type in queues.Keys)
            {
                RefPick? pick = Peek(type);
                if (pick is null) continue;
                if (best is null || pick.Head < best.Head || (pick.Head == best.Head && pick.Type < best.Type))
                    best = pick;
            }
            if (best is null) break;
            string tableId = "table-" + (++tableSerial).ToString(CultureInfo.InvariantCulture);
            foreach (string id in best.PlayerIds)
            {
                Drop(players[id]);
                players[id].Restore.Clear();
                players[id].Seated = true;
                players[id].TableId = tableId;
            }
            tables.Add(new RefTable(tableId, best.Type, best.PlayerIds, false));
            ++committedTables;
        }
    }

    private RefPick? Peek(int type)
    {
        List<string> ids = [];
        List<long> sequences = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (RefTicket ticket in queues[type])
        {
            RefPlayer player = players[ticket.PlayerId];
            if (!Valid(player, ticket) || !seen.Add(ticket.PlayerId)) continue;
            ids.Add(ticket.PlayerId);
            sequences.Add(ticket.Sequence);
            if (ids.Count == playersNeeded[type]) break;
        }
        if (ids.Count < playersNeeded[type]) return null;
        return new RefPick(type, sequences[0], ids);
    }

    private void Revalidate(RefPlayer player)
    {
        foreach (int type in player.Tickets.Keys.ToArray())
            if (!Valid(player, player.Tickets[type])) Remove(player, type);
        if (player.Seated || !player.Connected || !player.InLobby)
            player.Restore.RemoveAll(item => !queues.ContainsKey(item.Type) || !Eligible(player, item.Type));
    }

    private bool Valid(RefPlayer player, RefTicket ticket) =>
        player.Connected && player.InLobby && !player.Seated && player.Generation == ticket.Generation
        && player.Tickets.TryGetValue(ticket.Type, out RefTicket? indexed) && ReferenceEquals(indexed, ticket)
        && Eligible(player, ticket.Type);

    private bool Eligible(RefPlayer player, int type) => player.AccountEligible && !player.Ineligible.Contains(type);

    private void Drop(RefPlayer player)
    {
        foreach (int type in player.Tickets.Keys.ToArray()) Remove(player, type);
    }

    private void Remove(RefPlayer player, int type)
    {
        if (!player.Tickets.Remove(type, out RefTicket? ticket)) return;
        queues[type].Remove(ticket);
    }

    private sealed class RefPlayer
    {
        public RefPlayer(string id) { Id = id; }
        public string Id { get; }
        public long Generation { get; set; } = 1;
        public bool Connected { get; set; }
        public bool InLobby { get; set; } = true;
        public bool Seated { get; set; }
        public string TableId { get; set; } = "";
        public bool AccountEligible { get; set; } = true;
        public HashSet<int> Ineligible { get; } = [];
        public Dictionary<int, RefTicket> Tickets { get; } = [];
        public List<(int Type, long Sequence)> Restore { get; } = [];
    }

    private sealed record RefTicket(string PlayerId, int Type, long Sequence, long Generation);
    internal sealed record RefTable(string Id, int Type, IReadOnlyList<string> PlayerIds, bool Fixture);
    private sealed record RefPick(int Type, long Head, IReadOnlyList<string> PlayerIds);
}
