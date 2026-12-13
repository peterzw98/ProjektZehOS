using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Scheduling;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class ClassRunQueuesTests
{
    private const ulong Tick = ClassRunQueues<FakeThread>.TickNs;

    private sealed class FakeThread(string name)
    {
        public ClassThreadState State { get; } = new();
        public override string ToString() => name;
    }

    private static ClassRunQueues<FakeThread> Queues(int capacity = 8) => new(capacity, t => t.State);

    private static FakeThread Make(string name, ThreadClass threadClass = ThreadClass.Normal, ulong remaining = 0)
    {
        var thread = new FakeThread(name);
        thread.State.Class = threadClass;
        thread.State.RemainingNs = remaining;
        return thread;
    }

    [TestMethod]
    public void Ready_SameThreadTwice_QueuedOnce()
    {
        var queues = Queues();
        var a = Make("a");
        queues.Ready(a);
        queues.Ready(a);
        Assert.AreEqual(1, queues.Count);
    }

    [TestMethod]
    public void Ready_FullClass_ReturnsFalseAndKeepsOrder()
    {
        var queues = Queues(2);
        FakeThread a = Make("a"), b = Make("b"), c = Make("c");
        Assert.IsTrue(queues.Ready(a));
        Assert.IsTrue(queues.Ready(b));
        Assert.IsFalse(queues.Ready(c));
        Assert.AreSame(a, queues.Pick(null));
        Assert.AreSame(b, queues.Pick(null));
    }

    [TestMethod]
    public void Pick_PrefersHigherClass()
    {
        var queues = Queues();
        FakeThread n = Make("n"), b = Make("b", ThreadClass.Background), i = Make("i", ThreadClass.Interactive);
        queues.Ready(n);
        queues.Ready(b);
        queues.Ready(i);
        Assert.AreSame(i, queues.Pick(null));
        Assert.AreSame(n, queues.Pick(null));
        Assert.AreSame(b, queues.Pick(null));
        Assert.IsNull(queues.Pick(null));
    }

    [TestMethod]
    public void Pick_SetsSliceForClass()
    {
        var queues = Queues();
        FakeThread i = Make("i", ThreadClass.Interactive), b = Make("b", ThreadClass.Background);
        queues.Ready(i);
        queues.Ready(b);
        queues.Pick(null);
        Assert.AreEqual(Tick, i.State.RemainingNs);
        queues.Pick(null);
        Assert.AreEqual(4 * Tick, b.State.RemainingNs);
    }

    [TestMethod]
    public void Pick_LowerClassWaiting_KeepsRunning()
    {
        var queues = Queues();
        FakeThread n = Make("n", remaining: 5_000_000), b = Make("b", ThreadClass.Background);
        queues.Ready(b);
        Assert.AreSame(n, queues.Pick(n));
        Assert.AreEqual(1, queues.Count);
    }

    [TestMethod]
    public void Pick_SameClassWaitingAfterSliceEnd_Switches()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1"), n2 = Make("n2");
        queues.Ready(n2);
        Assert.AreSame(n2, queues.Pick(n1));
    }

    [TestMethod]
    public void Yielded_PreemptedByHigherClass_ReturnsToFrontWithRemainder()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1", remaining: 5_000_000), n2 = Make("n2"), i = Make("i", ThreadClass.Interactive);
        queues.Ready(n2);
        queues.Ready(i);
        Assert.AreSame(i, queues.Pick(n1));
        queues.Yielded(n1);
        Assert.AreSame(n1, queues.Pick(null));
        Assert.AreEqual(5_000_000UL, n1.State.RemainingNs);
        Assert.AreSame(n2, queues.Pick(null));
    }

    // smp1-Hänger (Story Ladybird, #716): Ein Thread, der per Thread.Yield abgibt, bevor ein Tick seine Scheibe belastet hat, darf
    // nicht wie ein verdrängter vorn zurück, sonst bekäme er jede Runde, die die Aushungerungsgrenze seiner Klasse gibt.
    [TestMethod]
    public void Yielded_VoluntarilyWhileHigherClassWaits_GoesToBackWithFreshSlice()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1", remaining: 5_000_000), n2 = Make("n2"), i = Make("i", ThreadClass.Interactive);
        queues.Ready(n2);
        queues.Ready(i);
        Assert.AreSame(i, queues.Pick(n1, yielded: true));
        queues.Yielded(n1);
        Assert.AreSame(n2, queues.Pick(null));
        Assert.AreSame(n1, queues.Pick(null));
        Assert.AreEqual(2 * Tick, n1.State.RemainingNs);
    }

    [TestMethod]
    public void Pick_YieldingHigherClass_KeepsCpuAsBefore()
    {
        var queues = Queues();
        FakeThread i = Make("i", ThreadClass.Interactive, remaining: Tick), n = Make("n");
        queues.Ready(n);
        Assert.AreSame(i, queues.Pick(i, yielded: true));
        Assert.AreSame(n, queues.At(0));
    }

    [TestMethod]
    public void Yielded_AfterSliceEnd_GoesToBackWithFreshSlice()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1", remaining: 2 * Tick), n2 = Make("n2"), n3 = Make("n3");
        queues.Ready(n2);
        queues.Ready(n3);
        Assert.IsFalse(queues.Tick(n1, Tick));
        Assert.IsTrue(queues.Tick(n1, Tick));
        Assert.AreSame(n2, queues.Pick(n1));
        queues.Yielded(n1);
        Assert.AreSame(n3, queues.At(0));
        Assert.AreSame(n1, queues.At(1));
        Assert.AreEqual(0UL, n1.State.RemainingNs);
    }

    [TestMethod]
    public void Pick_ThreadWokenWhileRunning_DoesNotRefillSlice()
    {
        var queues = Queues();
        var n1 = Make("n1", remaining: Tick);
        queues.Ready(n1);
        Assert.AreSame(n1, queues.Pick(null));
        Assert.AreEqual(Tick, n1.State.RemainingNs);
        var n2 = Make("n2");
        queues.Ready(n2);
        Assert.IsTrue(queues.Tick(n1, Tick));
    }

    [TestMethod]
    public void Tick_SliceNotExpired_ReturnsFalse()
    {
        var queues = Queues();
        var n = Make("n", remaining: 2 * Tick);
        Assert.IsFalse(queues.Tick(n, Tick));
        Assert.AreEqual(Tick, n.State.RemainingNs);
    }

    [TestMethod]
    public void Tick_AloneAfterSlice_RefillsAndKeepsCpu()
    {
        var queues = Queues();
        var n = Make("n", remaining: Tick);
        Assert.IsFalse(queues.Tick(n, Tick));
        Assert.IsFalse(queues.Tick(n, 2 * Tick));
        Assert.AreEqual(2 * Tick, n.State.RemainingNs);
    }

    [TestMethod]
    public void Tick_OnlyLowerClassWaiting_KeepsCpuUntilStarvationLimit()
    {
        var queues = Queues();
        FakeThread n = Make("n", remaining: Tick), b = Make("b", ThreadClass.Background);
        queues.Ready(b);
        for (int slice = 1; slice < ClassRunQueues<FakeThread>.StarvationLimit; slice++)
        {
            Assert.IsFalse(queues.Tick(n, n.State.RemainingNs), $"Scheibe {slice}");
        }
        Assert.IsTrue(queues.Tick(n, n.State.RemainingNs));
        Assert.AreSame(b, queues.Pick(n));
        queues.Yielded(n);
        // Die Zählung beginnt neu: b läuft bis zum nächsten Tick, n wartet, danach hungert nichts.
        Assert.IsTrue(queues.Tick(b, Tick));
        Assert.AreSame(n, queues.Pick(b));
    }

    [TestMethod]
    public void Starvation_NormalBeforeBackground()
    {
        var queues = Queues();
        FakeThread i = Make("i", ThreadClass.Interactive, Tick), n = Make("n"), b = Make("b", ThreadClass.Background);
        queues.Ready(n);
        queues.Ready(b);
        for (int slice = 1; slice < ClassRunQueues<FakeThread>.StarvationLimit; slice++) Assert.IsFalse(queues.Tick(i, i.State.RemainingNs));
        Assert.IsTrue(queues.Tick(i, i.State.RemainingNs));
        Assert.AreSame(n, queues.Pick(i));
        queues.Yielded(i);
        n.State.RemainingNs = 0;
        Assert.IsTrue(queues.Tick(n, Tick));
        Assert.AreSame(b, queues.Pick(n));
        queues.Yielded(n);
        b.State.RemainingNs = 0;
        Assert.IsTrue(queues.Tick(b, Tick));
        Assert.AreSame(i, queues.Pick(b));
    }

    [TestMethod]
    public void Tick_CurrentAlsoQueued_NotCountedAsWaiterAndMovedToBack()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1", remaining: Tick), n2 = Make("n2");
        queues.Ready(n1);
        queues.Ready(n2);
        Assert.IsTrue(queues.Tick(n1, Tick));
        Assert.AreSame(n2, queues.At(0));
        Assert.AreSame(n1, queues.At(1));
        // Allein in der eigenen Queue zu stehen ist kein Grund zum Wechsel.
        var alone = Queues();
        var n3 = Make("n3", remaining: Tick);
        alone.Ready(n3);
        Assert.IsFalse(alone.Tick(n3, Tick));
    }

    [TestMethod]
    public void InteractiveThatBlocks_GivesCpuToNormalAndPreemptsOnWake()
    {
        // Etappe 5: die Hauptschleife ist ein normaler Thread der Klasse Interaktiv, der blockiert und geweckt wird.
        var queues = Queues();
        var i = Make("i", ThreadClass.Interactive);
        var n = Make("n");
        queues.Ready(i);
        queues.Ready(n);
        Assert.AreSame(i, queues.Pick(null));
        queues.Blocked(i);
        Assert.AreSame(n, queues.Pick(null));
        Assert.IsFalse(queues.Tick(n, Tick));
        ulong rest = n.State.RemainingNs;
        queues.Ready(i);
        Assert.AreSame(i, queues.Pick(n));
        queues.Yielded(n);
        queues.Blocked(i);
        Assert.AreSame(n, queues.Pick(null));
        Assert.AreEqual(rest, n.State.RemainingNs);
        Assert.AreEqual(0, queues.Count);
    }

    [TestMethod]
    public void Pick_ReturnsRunning_WhenNoBetterThreadWaits()
    {
        // Der Adapter bildet das auf null ab (Upstream-Vertrag PickNext): der Laufende behaelt die CPU.
        var queues = Queues();
        var n = Make("n", remaining: Tick);
        queues.Ready(Make("b", ThreadClass.Background));
        Assert.AreSame(n, queues.Pick(n));
        Assert.AreEqual(1, queues.Count);
    }

    [TestMethod]
    public void Blocked_NotQueued_IsNoOp()
    {
        var queues = Queues();
        var a = Make("a");
        var b = Make("b");
        queues.Ready(b);
        queues.Blocked(a);
        Assert.AreEqual(1, queues.Count);
        Assert.AreSame(b, queues.At(0));
    }

    [TestMethod]
    public void SetClass_QueuedThread_MovesBetweenQueues()
    {
        var queues = Queues();
        var n = Make("n");
        queues.Ready(n);
        Assert.IsTrue(queues.SetClass(n, ThreadClass.Background));
        Assert.AreEqual(0, queues.CountOf(ThreadClass.Normal));
        Assert.AreEqual(1, queues.CountOf(ThreadClass.Background));
    }

    [TestMethod]
    public void SetClass_TargetFull_KeepsThreadWhereItWas()
    {
        var queues = Queues(1);
        FakeThread n = Make("n"), b = Make("b", ThreadClass.Background);
        queues.Ready(n);
        queues.Ready(b);
        Assert.IsFalse(queues.SetClass(n, ThreadClass.Background));
        Assert.AreEqual(ThreadClass.Normal, n.State.Class);
        Assert.AreEqual(1, queues.CountOf(ThreadClass.Normal));
    }

    [TestMethod]
    public void Blocked_RemovesFromAnyClass()
    {
        var queues = Queues();
        FakeThread i = Make("i", ThreadClass.Interactive), n = Make("n"), b = Make("b", ThreadClass.Background);
        queues.Ready(i);
        queues.Ready(n);
        queues.Ready(b);
        queues.Blocked(n);
        Assert.AreEqual(2, queues.Count);
        Assert.AreSame(i, queues.Pick(null));
        Assert.AreSame(b, queues.Pick(null));
    }

    [TestMethod]
    public void PickFailed_ReturnsToFront()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1"), n2 = Make("n2");
        queues.Ready(n1);
        queues.Ready(n2);
        Assert.AreSame(n1, queues.Pick(null));
        queues.PickFailed(n1);
        Assert.AreSame(n1, queues.Pick(null));
    }

    [TestMethod]
    public void PeekStealable_SkipsThreadsThatMayNotMove()
    {
        var queues = Queues();
        FakeThread i = Make("i", ThreadClass.Interactive), n = Make("n");
        queues.Ready(i);
        queues.Ready(n);
        Assert.AreSame(n, queues.PeekStealable(t => !ReferenceEquals(t, i)));
        Assert.AreEqual(2, queues.Count);
    }

    [TestMethod]
    public void ThreadWithoutState_IsNormalWithoutSlice()
    {
        var queues = new ClassRunQueues<object>(4, _ => null);
        var a = new object();
        Assert.IsTrue(queues.Ready(a));
        Assert.AreEqual(1, queues.CountOf(ThreadClass.Normal));
        Assert.AreSame(a, queues.Pick(null));
        Assert.IsFalse(queues.Tick(a, Tick));
    }

    [TestMethod]
    public void Waiting_PublishedAfterEveryQueueChange()
    {
        var queues = Queues();
        FakeThread a = Make("a"), b = Make("b");
        queues.Ready(a);
        queues.Ready(b);
        Assert.AreEqual(2, queues.Waiting);
        Assert.AreSame(a, queues.Pick(null));
        Assert.AreEqual(1, queues.Waiting);
        queues.Yielded(a);
        Assert.AreEqual(2, queues.Waiting);
        queues.Blocked(b);
        Assert.AreEqual(1, queues.Waiting);
        Assert.IsTrue(queues.SetClass(a, ThreadClass.Background));
        Assert.AreEqual(1, queues.Waiting);
        Assert.AreSame(a, queues.Pick(null));
        queues.PickFailed(a);
        Assert.AreEqual(1, queues.Waiting);
        // Tick mit Umsetzen ans Ende: die Zahl bleibt gleich.
        var c = Make("c", remaining: Tick);
        queues.Ready(c);
        queues.Ready(Make("d"));
        int before = queues.Waiting;
        Assert.IsTrue(queues.Tick(c, Tick));
        Assert.AreEqual(before, queues.Waiting);
        Assert.AreEqual(queues.Count, queues.Waiting);
    }

    [TestMethod]
    public void Starvation_CounterResetsWhenClassBecomesEmpty()
    {
        var queues = Queues();
        FakeThread n = Make("n", remaining: Tick), b1 = Make("b1", ThreadClass.Background), b2 = Make("b2", ThreadClass.Background);
        queues.Ready(b1);
        for (int slice = 1; slice < ClassRunQueues<FakeThread>.StarvationLimit; slice++) Assert.IsFalse(queues.Tick(n, n.State.RemainingNs));
        queues.Blocked(b1);
        queues.Ready(b2);
        // b2 ist neu bereit und erbt die sieben Scheiben von b1 nicht.
        Assert.IsFalse(queues.Tick(n, n.State.RemainingNs));
    }

    // #1173: Weckpruefungen zwischen zwei Ticks (Cosmos-Patch wake-checks) loesen zusaetzliche Auswahlen aus. Die folgenden Tests
    // halten fest, dass Aushungerung und Zeitscheiben trotzdem in Ticks zaehlen.
    [TestMethod]
    public void Starvation_ManyPicksWithinOneTick_CountOnce()
    {
        var queues = Queues();
        FakeThread i = Make("i", ThreadClass.Interactive), n = Make("n", remaining: 2 * Tick), b = Make("b", ThreadClass.Background);
        queues.Ready(b);
        for (int round = 0; round < 3 * ClassRunQueues<FakeThread>.StarvationLimit; round++)
        {
            queues.Ready(i);
            Assert.AreSame(i, queues.Pick(n), $"Runde {round}");
            queues.Yielded(n);
            queues.Blocked(i);
            Assert.AreSame(n, queues.Pick(null), $"Runde {round}");
        }
    }

    [TestMethod]
    public void Pick_SameClassWokenBeforeSliceEnd_KeepsRunningUntilSliceEnds()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1", remaining: 2 * Tick), n2 = Make("n2");
        queues.Ready(n2);
        Assert.AreSame(n1, queues.Pick(n1));
        Assert.AreEqual(2 * Tick, n1.State.RemainingNs);
        Assert.IsFalse(queues.Tick(n1, Tick));
        Assert.AreSame(n1, queues.Pick(n1));
        Assert.IsTrue(queues.Tick(n1, Tick));
        Assert.AreSame(n2, queues.Pick(n1));
    }

    [TestMethod]
    public void Pick_YieldingThreadWithSameClassWaiting_Switches()
    {
        var queues = Queues();
        FakeThread n1 = Make("n1", remaining: Tick), n2 = Make("n2");
        queues.Ready(n2);
        Assert.AreSame(n2, queues.Pick(n1, yielded: true));
        queues.Yielded(n1);
        Assert.AreEqual(0UL, n1.State.RemainingNs);
    }

    [TestMethod]
    public void Pick_StarvedThread_KeepsCpuUntilNextTick()
    {
        var queues = Queues();
        FakeThread n = Make("n", remaining: Tick), b = Make("b", ThreadClass.Background), i = Make("i", ThreadClass.Interactive);
        queues.Ready(b);
        for (int slice = 1; slice < ClassRunQueues<FakeThread>.StarvationLimit; slice++) queues.Tick(n, n.State.RemainingNs);
        Assert.IsTrue(queues.Tick(n, n.State.RemainingNs));
        Assert.AreSame(b, queues.Pick(n));
        queues.Yielded(n);
        queues.Ready(i);
        Assert.AreSame(b, queues.Pick(b), "Wecken vor dem Tick nimmt ihm die CPU nicht");
        Assert.IsTrue(queues.Tick(b, Tick), "der Tick holt die abgewiesene Auswahl nach");
        Assert.AreSame(i, queues.Pick(b), "nach dem Tick gilt wieder der Vorrang");
    }

    /// <summary>
    /// Eine CPU ueber 4 s: ein Interaktiv-Thread schlaeft bis zur naechsten Weckpruefung und rechnet je 0,5 ms, dazu zwei rechnende
    /// Normal-Threads und ein rechnender Hintergrund-Thread. Schritt 0,5 ms; Tick alle 10 ms, dazwischen gleichmaessig Weckpruefungen.
    /// </summary>
    private static (double NormalRunMs, double BackgroundPercent, double BackgroundGapMs) Simulate(int wakeChecks)
    {
        const int stepsPerTick = 20, ticks = 400;
        var queues = Queues();
        FakeThread i = Make("i", ThreadClass.Interactive), n1 = Make("n1"), n2 = Make("n2"), b = Make("b", ThreadClass.Background);
        foreach (var thread in new[] { i, n1, n2, b }) queues.Ready(thread);
        var running = queues.Pick(null)!;
        bool asleep = false;
        int background = 0, gap = 0, maxGap = 0, normalTurns = 0, normalSteps = 0;
        FakeThread? lastNormal = null;

        void Switch(FakeThread? current)
        {
            var next = queues.Pick(current);
            if (next == null || ReferenceEquals(next, current)) return;
            if (current != null) queues.Yielded(current);
            running = next;
        }

        for (int step = 1; step <= ticks * stepsPerTick; step++)
        {
            if (ReferenceEquals(running, b)) { background++; gap = 0; } else maxGap = Math.Max(maxGap, ++gap);
            if (running.State.Class == ThreadClass.Normal)
            {
                normalSteps++;
                if (!ReferenceEquals(running, lastNormal)) { normalTurns++; lastNormal = running; }
            }
            if (ReferenceEquals(running, i)) { asleep = true; queues.Blocked(i); Switch(null); }
            bool tick = step % stepsPerTick == 0;
            bool woken = asleep && step % (stepsPerTick / wakeChecks) == 0;
            if (woken) { asleep = false; queues.Ready(i); }
            if ((tick && queues.Tick(running, Tick)) || woken) Switch(running);
        }
        return (normalSteps * 0.5 / normalTurns, 100.0 * background / (ticks * stepsPerTick), maxGap * 0.5);
    }

    [TestMethod]
    public void WakeChecks_DoNotChangeSlicesAndStarvation()
    {
        var once = Simulate(1);
        var five = Simulate(5);
        string text = $"1 Pruefung je Tick: {once}; 5 Pruefungen: {five}";
        Console.WriteLine(text);
        Assert.IsTrue(five.NormalRunMs >= 15, text); // 20 ms Scheibe, davon rechnet der Interaktiv-Thread 5 ms
        Assert.IsTrue(five.BackgroundGapMs > 70, text);
        Assert.IsTrue(five.BackgroundGapMs < 100, text);
        Assert.AreEqual(once.BackgroundPercent, five.BackgroundPercent, 2.0, text);
    }
}
