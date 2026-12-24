using System;
using System.Globalization;
using System.IO;

internal static class ScrollReviveTests
{
    private static int failures;

    public static int Main(string[] args)
    {
        Run("same-direction events pass immediately", SameDirectionPasses);
        Run("isolated reverse tick is confirmed as bounce", IsolatedBounceIsBlocked);
        Run("continued reverse input becomes intentional reversal", SustainedReversalPasses);
        Run("rapid double-bounce chatter does not trigger sustained reversal", RapidBounceChatterIsBlocked);
        Run("continued reversal after rapid chatter still passes", RapidChatterFollowedByIntentionalReversalPasses);
        Run("reverse input after a pause passes", SlowReversalPasses);
        Run("adaptive timing learns the 90th percentile plus margin", AdaptiveTimingLearns);
        Run("adaptive timing reaches both safety bounds", AdaptiveTimingUsesBounds);
        Run("diagnostic history remains capped at 100 events", HistoryIsBounded);

        if (args.Length == 1)
            Run("recorded faulty-mouse trace replays as expected", delegate { ReplayTrace(args[0]); });
        else
            Fail("recorded faulty-mouse trace replays as expected", "Trace path argument is missing.");

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "All ScrollRevive tests passed." : failures + " test(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    private static void SameDirectionPasses()
    {
        ScrollRevive.ResetForTests(false, 250);
        Assert(!ScrollRevive.ProcessForTests(-120, 100).Blocked, "initial event should pass");
        Assert(!ScrollRevive.ProcessForTests(-120, 108).Blocked, "same-direction event should pass");
    }

    private static void IsolatedBounceIsBlocked()
    {
        ScrollRevive.ResetForTests(false, 250);
        ScrollRevive.ProcessForTests(-120, 100);
        ScrollRevive.FilterTestResult suspect = ScrollRevive.ProcessForTests(120, 140);
        ScrollRevive.FilterTestResult recovery = ScrollRevive.ProcessForTests(-120, 148);
        Assert(suspect.Blocked, "isolated reverse tick should be blocked");
        Assert(!recovery.Blocked, "return to the original direction should pass");
        Assert(recovery.ConfirmedBounces == 1, "bounce should be confirmed by the return event");
    }

    private static void SustainedReversalPasses()
    {
        ScrollRevive.ResetForTests(false, 250);
        ScrollRevive.ProcessForTests(-120, 100);
        Assert(ScrollRevive.ProcessForTests(120, 140).Blocked, "reversal lead-in should be held");
        ScrollRevive.FilterTestResult result = ScrollRevive.ProcessForTests(120, 170);
        Assert(!result.Blocked, "continued reversal should pass");
        Assert(result.SustainedReversals == 1, "sustained reversal should be counted");
    }

    private static void RapidBounceChatterIsBlocked()
    {
        ScrollRevive.ResetForTests(false, 250);
        ScrollRevive.ProcessForTests(-120, 100);
        Assert(ScrollRevive.ProcessForTests(120, 101).Blocked, "initial reverse bounce should be blocked");
        ScrollRevive.FilterTestResult chatter = ScrollRevive.ProcessForTests(120, 103);
        Assert(chatter.Blocked, "rapid double-bounce should remain blocked");
        Assert(chatter.Outcome == "BLOCKED: rapid bounce chatter", "rapid chatter outcome should be explicit");
        ScrollRevive.FilterTestResult recovery = ScrollRevive.ProcessForTests(-120, 114);
        Assert(!recovery.Blocked, "return to the original direction should pass");
        Assert(recovery.ConfirmedBounces == 1, "original reverse bounce should still be confirmed");
        Assert(recovery.SustainedReversals == 0, "rapid chatter should not count as a sustained reversal");
    }

    private static void RapidChatterFollowedByIntentionalReversalPasses()
    {
        ScrollRevive.ResetForTests(false, 250);
        ScrollRevive.ProcessForTests(-120, 100);
        Assert(ScrollRevive.ProcessForTests(120, 110).Blocked, "reversal lead-in should be held");
        ScrollRevive.FilterTestResult chatter = ScrollRevive.ProcessForTests(120, 112);
        Assert(chatter.Blocked, "rapid chatter tick should be blocked");
        Assert(chatter.Outcome == "BLOCKED: rapid bounce chatter", "rapid chatter outcome should be explicit");
        ScrollRevive.FilterTestResult result = ScrollRevive.ProcessForTests(120, 125);
        Assert(!result.Blocked, "continued reversal past chatter window should pass");
        Assert(result.Outcome == "accepted: sustained reversal", "continued reversal outcome should be explicit");
        Assert(result.SustainedReversals == 1, "sustained reversal should be counted");
    }

    private static void SlowReversalPasses()
    {
        ScrollRevive.ResetForTests(false, 250);
        ScrollRevive.ProcessForTests(-120, 100);
        ScrollRevive.FilterTestResult result = ScrollRevive.ProcessForTests(120, 400);
        Assert(!result.Blocked, "reversal after the lock interval should pass");
        Assert(result.Outcome == "accepted: reversal after pause", "slow reversal outcome should be explicit");
    }

    private static void AdaptiveTimingLearns()
    {
        ScrollRevive.ResetForTests(true, 250);
        long now = 100;
        ScrollRevive.ProcessForTests(-120, now);
        foreach (int gap in new[] { 40, 50, 60, 70, 80 })
        {
            now += gap;
            Assert(ScrollRevive.ProcessForTests(120, now).Blocked, "training bounce should be blocked");
            now += 8;
            ScrollRevive.ProcessForTests(-120, now);
        }
        ScrollRevive.FilterTestResult result = ScrollRevive.ProcessForTests(-120, now + 8);
        Assert(result.ActiveLockMilliseconds == 105, "expected 80 ms p90 + 25 ms margin");
    }

    private static void AdaptiveTimingUsesBounds()
    {
        ScrollRevive.ResetForTests(true, 250);
        long now = 100;
        ScrollRevive.ProcessForTests(-120, now);
        for (int i = 0; i < 5; i++)
        {
            now += 8;
            ScrollRevive.ProcessForTests(120, now);
            now += 8;
            ScrollRevive.ProcessForTests(-120, now);
        }
        Assert(ScrollRevive.ProcessForTests(-120, now + 8).ActiveLockMilliseconds == 60,
            "short bounce samples should clamp to 60 ms");

        ScrollRevive.ResetForTests(true, 250);
        now = 100;
        ScrollRevive.ProcessForTests(-120, now);
        TrainAtGap(ref now, 240, 5);
        TrainAtGap(ref now, 260, 5);
        TrainAtGap(ref now, 280, 5);
        Assert(ScrollRevive.ProcessForTests(-120, now + 8).ActiveLockMilliseconds == 300,
            "progressively longer bounce samples should reach the 300 ms ceiling");
    }

    private static void TrainAtGap(ref long now, int gap, int count)
    {
        for (int i = 0; i < count; i++)
        {
            now += gap;
            ScrollRevive.ProcessForTests(120, now);
            now += 8;
            ScrollRevive.ProcessForTests(-120, now);
        }
    }

    private static void HistoryIsBounded()
    {
        ScrollRevive.ResetForTests(false, 250);
        ScrollRevive.FilterTestResult result = null;
        for (int i = 0; i < 125; i++)
            result = ScrollRevive.ProcessForTests(-120, 100 + i * 8);
        Assert(result != null && result.HistoryCount == 100, "history should retain exactly the newest 100 events");
    }

    private static void ReplayTrace(string path)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException("Trace file was not found: " + path);

        ScrollRevive.ResetForTests(false, 81);
        long now = 1000;
        int rows = 0;
        int blocked = 0;
        foreach (string rawLine in File.ReadAllLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) ||
                line.StartsWith("gap_ms", StringComparison.OrdinalIgnoreCase))
                continue;

            string[] fields = line.Split(',');
            if (fields.Length < 3)
                throw new InvalidOperationException("Invalid trace row: " + line);
            now += Int32.Parse(fields[0], CultureInfo.InvariantCulture);
            int delta = Int32.Parse(fields[1], CultureInfo.InvariantCulture);
            bool expectedBlocked = Boolean.Parse(fields[2]);
            ScrollRevive.FilterTestResult result = ScrollRevive.ProcessForTests(delta, now);
            Assert(result.Blocked == expectedBlocked,
                "trace row " + (rows + 1) + " expected blocked=" + expectedBlocked + " but got " + result.Blocked);
            if (result.Blocked)
                blocked++;
            rows++;
        }

        Assert(rows == 27, "expected 27 recorded events");
        Assert(blocked == 2, "expected two wrong-direction events to be blocked");
        ScrollRevive.FilterTestResult final = ScrollRevive.ProcessForTests(-120, now + 8);
        Assert(final.ConfirmedBounces == 2, "both recorded reverse ticks should be confirmed as bounce");
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception error)
        {
            Fail(name, error.Message);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void Fail(string name, string message)
    {
        failures++;
        Console.WriteLine("FAIL  " + name + ": " + message);
    }
}
