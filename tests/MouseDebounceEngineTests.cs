using System;
using System.Text;

namespace MouseDebounceTests
{
    using MouseDebounceV2;

    internal static class MouseDebounceEngineTests
    {
        private const int Interval = 60;
        private const int DoubleClickSize = 4;
        private const int DragSize = 8;

        private static int _failures;

        private struct StepResult
        {
            public readonly MouseDecision Due;
            public readonly MouseDecision Event;

            public StepResult(MouseDecision due, MouseDecision mouseEvent)
            {
                Due = due;
                Event = mouseEvent;
            }
        }

        private sealed class Scenario
        {
            private readonly StringBuilder _output = new StringBuilder();
            private readonly StringBuilder _decisions = new StringBuilder();

            public readonly MouseDebounceEngine Engine;
            public int BlockedCount;

            public Scenario()
                : this(Interval, DragSize, DragSize)
            {
            }

            public Scenario(int interval, int dragWidth, int dragHeight)
            {
                Engine = new MouseDebounceEngine(interval,
                    DoubleClickSize, DoubleClickSize, dragWidth, dragHeight);
            }

            public string Output { get { return _output.ToString(); } }
            public string Decisions { get { return _decisions.ToString(); } }

            // Mirrors HookCallback: DOWN must reach Process first so an overdue
            // drag release can be replayed atomically before the new press.
            public StepResult Step(MouseEventSample sample)
            {
                MouseDecision due = MouseDecision.None(Engine.Generation);
                if (sample.Kind != MouseEventKind.LeftDown)
                {
                    due = Engine.Advance(sample.Time);
                    Apply(due, sample);
                    if (sample.Kind == MouseEventKind.Move &&
                        due.Kind == MouseDecisionKind.EmitRelease)
                    {
                        return new StepResult(due,
                            MouseDecision.None(Engine.Generation));
                    }
                }

                MouseDecision mouseEvent = Engine.Process(sample);
                Apply(mouseEvent, sample);
                return new StepResult(due, mouseEvent);
            }

            public MouseDecision Tick(uint time)
            {
                MouseDecision decision = Engine.Advance(time);
                Apply(decision, new MouseEventSample(MouseEventKind.Move, time, 0, 0));
                return decision;
            }

            public MouseDecision Stop()
            {
                MouseDecision decision = Engine.Stop();
                Apply(decision, new MouseEventSample(MouseEventKind.Move, 0, 0, 0));
                return decision;
            }

            private void Apply(MouseDecision decision, MouseEventSample sample)
            {
                if (decision.CountAsBlocked) BlockedCount++;

                switch (decision.Kind)
                {
                    case MouseDecisionKind.Forward:
                        char forwarded = EventCharacter(sample.Kind);
                        _output.Append(forwarded);
                        AppendDecision("F:" + forwarded);
                        break;
                    case MouseDecisionKind.Suppress:
                        AppendDecision("S:" + EventCharacter(sample.Kind));
                        break;
                    case MouseDecisionKind.EmitRelease:
                        _output.Append('u');
                        AppendDecision("I:u");
                        break;
                    case MouseDecisionKind.ReplayReleaseDown:
                        _output.Append("ud");
                        AppendDecision("I:ud");
                        break;
                    case MouseDecisionKind.EmitPress:
                        _output.Append('d');
                        AppendDecision("I:d");
                        break;
                }
            }

            private void AppendDecision(string value)
            {
                if (_decisions.Length != 0) _decisions.Append(',');
                _decisions.Append(value);
            }
        }

        private static MouseEventSample D(uint time, int x)
        {
            return new MouseEventSample(MouseEventKind.LeftDown, time, x, 0);
        }

        private static MouseEventSample U(uint time, int x)
        {
            return new MouseEventSample(MouseEventKind.LeftUp, time, x, 0);
        }

        private static MouseEventSample M(uint time, int x)
        {
            return new MouseEventSample(MouseEventKind.Move, time, x, 0);
        }

        private static MouseEventSample M(uint time, int x, int y)
        {
            return new MouseEventSample(MouseEventKind.Move, time, x, y);
        }

        private static char EventCharacter(MouseEventKind kind)
        {
            return kind == MouseEventKind.LeftDown ? 'd' :
                (kind == MouseEventKind.LeftUp ? 'u' : 'm');
        }

        private static void Expect(string name, string expected, string actual)
        {
            if (expected == actual) return;
            _failures++;
            Console.Error.WriteLine(name + ": expected " + expected + ", got " + actual);
        }

        private static void ExpectInt(string name, int expected, int actual)
        {
            if (expected == actual) return;
            _failures++;
            Console.Error.WriteLine(name + ": expected " + expected + ", got " + actual);
        }

        private static void ExpectKind(string name, MouseDecisionKind expected,
            MouseDecision actual)
        {
            if (expected == actual.Kind) return;
            _failures++;
            Console.Error.WriteLine(name + ": expected " + expected + ", got " + actual.Kind);
        }

        private static void ExpectTrue(string name, bool value)
        {
            if (value) return;
            _failures++;
            Console.Error.WriteLine(name + ": expected true");
        }

        private static void ExpectFalse(string name, bool value)
        {
            if (!value) return;
            _failures++;
            Console.Error.WriteLine(name + ": expected false");
        }

        private static void TestTaskbarClickReleasesImmediately()
        {
            Scenario scenario = new Scenario();
            StepResult down = scenario.Step(D(0, 100));
            ExpectKind("taskbar DOWN forwards", MouseDecisionKind.Forward, down.Event);
            ExpectTrue("taskbar press tracks movement", scenario.Engine.NeedsMoveTracking);

            StepResult up = scenario.Step(U(20, 100));
            ExpectKind("taskbar UP has no due action", MouseDecisionKind.None, up.Due);
            ExpectKind("taskbar UP forwards immediately", MouseDecisionKind.Forward, up.Event);
            ExpectFalse("taskbar click has no pending release", scenario.Engine.IsReleasePending);
            ExpectFalse("taskbar click stops movement tracking", scenario.Engine.NeedsMoveTracking);

            scenario.Step(M(21, 101));
            Expect("taskbar click output order", "dum", scenario.Output);
            Expect("taskbar click decision order", "F:d,F:u,F:m", scenario.Decisions);
        }

        private static void TestMicroMovementRemainsClick()
        {
            Scenario scenario = new Scenario();
            scenario.Step(D(0, 0));
            scenario.Step(M(5, 1));
            scenario.Step(M(10, 2));
            StepResult up = scenario.Step(U(20, 2));

            ExpectKind("micro movement UP forwards", MouseDecisionKind.Forward, up.Event);
            ExpectFalse("micro movement is not drag", scenario.Engine.IsDragging);
            ExpectFalse("micro movement has no pending release", scenario.Engine.IsReleasePending);
            Expect("micro movement output", "dmmu", scenario.Output);
        }

        private static void TestTrueDragDelaysOnlyItsRelease()
        {
            Scenario scenario = new Scenario();
            scenario.Step(D(0, 0));
            scenario.Step(M(10, 10));
            ExpectTrue("large movement confirms drag", scenario.Engine.IsDragging);

            StepResult up = scenario.Step(U(100, 10));
            ExpectKind("drag UP is suppressed", MouseDecisionKind.Suppress, up.Event);
            ExpectTrue("drag release has wake", up.Event.HasWake);
            ExpectTrue("drag release is pending", scenario.Engine.IsReleasePending);
            ExpectKind("drag timer waits before deadline", MouseDecisionKind.None,
                scenario.Tick(159));
            ExpectKind("drag timer releases at deadline", MouseDecisionKind.EmitRelease,
                scenario.Tick(160));
            Expect("true drag output", "dmu", scenario.Output);
        }

        private static void TestDragBounceStaysOneDrag()
        {
            Scenario scenario = new Scenario();
            scenario.Step(D(0, 0));
            scenario.Step(M(10, 10));
            scenario.Step(U(100, 10));
            StepResult bounceDown = scenario.Step(D(105, 10));
            scenario.Step(M(110, 12));
            scenario.Step(U(150, 12));
            scenario.Tick(210);

            ExpectKind("drag bounce DOWN suppressed", MouseDecisionKind.Suppress,
                bounceDown.Event);
            ExpectTrue("drag bounce is counted", bounceDown.Event.CountAsBlocked);
            Expect("drag bounce output", "dmmu", scenario.Output);
            Expect("drag bounce decisions",
                "F:d,F:m,S:u,S:d,F:m,S:u,I:u", scenario.Decisions);
            ExpectInt("drag bounce count", 1, scenario.BlockedCount);
        }

        private static void TestClickBounceIsDiscarded()
        {
            Scenario scenario = new Scenario();
            scenario.Step(D(0, 0));
            scenario.Step(U(20, 0));
            StepResult bounceDown = scenario.Step(D(25, 0));
            StepResult bounceUp = scenario.Step(U(30, 0));

            ExpectFalse("candidate DOWN is not counted early", bounceDown.Event.CountAsBlocked);
            ExpectTrue("candidate UP confirms blocked click", bounceUp.Event.CountAsBlocked);
            ExpectFalse("click bounce has no release timer", scenario.Engine.IsReleasePending);
            ExpectKind("click bounce tick emits nothing", MouseDecisionKind.None,
                scenario.Tick(80));
            Expect("click bounce output", "du", scenario.Output);
            Expect("click bounce decisions", "F:d,F:u,S:d,S:u", scenario.Decisions);
            ExpectInt("click bounce count", 1, scenario.BlockedCount);
        }

        private static void TestBounceChainAndStablePress()
        {
            Scenario chain = new Scenario();
            chain.Step(D(0, 0));
            chain.Step(U(10, 0));
            chain.Step(D(15, 0));
            chain.Step(U(20, 0));
            chain.Step(D(25, 0));
            chain.Step(U(30, 0));
            Expect("click bounce chain output", "du", chain.Output);
            ExpectInt("click bounce chain count", 2, chain.BlockedCount);

            Scenario shortPress = new Scenario();
            shortPress.Step(D(0, 0));
            shortPress.Step(U(10, 0));
            shortPress.Step(D(20, 0));
            shortPress.Step(U(69, 0));
            Expect("short candidate press is filtered", "du", shortPress.Output);

            Scenario stable = new Scenario();
            stable.Step(D(0, 0));
            stable.Step(U(10, 0));
            stable.Step(D(20, 0));
            stable.Step(U(100, 0));
            Expect("stable candidate remains filtered", "du", stable.Output);
            ExpectInt("stable candidate is counted at UP", 1, stable.BlockedCount);
        }

        private static void TestCandidateCanRecoverAsDrag()
        {
            Scenario scenario = new Scenario();
            scenario.Step(D(0, 0));
            scenario.Step(U(20, 0));
            scenario.Step(D(25, 1));
            StepResult safeMove = scenario.Step(M(526, 10));
            ExpectKind("first safe MOVE only repositions real cursor",
                MouseDecisionKind.Forward, safeMove.Event);
            ExpectTrue("candidate remains until a second safe MOVE",
                scenario.Engine.HasCandidateDown);

            StepResult move = scenario.Step(M(530, 20));

            ExpectKind("candidate drag restores DOWN without moving cursor",
                MouseDecisionKind.EmitPress, move.Event);
            ExpectFalse("crossing MOVE is dropped before drag starts",
                scenario.Engine.IsDragging);
            ExpectInt("recovered candidate is not counted", 0, scenario.BlockedCount);

            scenario.Step(M(534, 30));
            ExpectTrue("next MOVE confirms recovered drag", scenario.Engine.IsDragging);
            scenario.Step(U(550, 30));
            scenario.Tick(610);
            Expect("candidate drag output", "dumdmu", scenario.Output);
            Expect("candidate drag decisions", "F:d,F:u,S:d,F:m,I:d,F:m,S:u,I:u",
                scenario.Decisions);
        }

        private static void TestCandidateRecoveryLeavesDoubleClickZone()
        {
            Scenario scenario = new Scenario(Interval, 4, 4);
            scenario.Step(D(0, 0));
            scenario.Step(U(10, 0));
            scenario.Step(D(15, 0));

            StepResult dragEdge = scenario.Step(M(16, 2));
            ExpectKind("drag edge inside double-click zone only forwards",
                MouseDecisionKind.Forward, dragEdge.Event);
            StepResult firstSafe = scenario.Step(M(17, 3));
            ExpectKind("first point outside double-click zone only forwards",
                MouseDecisionKind.Forward, firstSafe.Event);
            StepResult secondSafe = scenario.Step(M(18, 4));
            ExpectKind("second safe point restores DOWN",
                MouseDecisionKind.EmitPress, secondSafe.Event);
            ExpectFalse("restored DOWN has not moved yet", scenario.Engine.IsDragging);

            scenario.Step(M(19, 5));
            ExpectTrue("next real MOVE starts drag", scenario.Engine.IsDragging);
            scenario.Step(U(20, 5));
            scenario.Tick(80);
            Expect("recovery leaves double-click zone before DOWN", "dummdmu",
                scenario.Output);

            Scenario stoppedAfterSafeMove = new Scenario(Interval, 4, 4);
            stoppedAfterSafeMove.Step(D(0, 0));
            stoppedAfterSafeMove.Step(U(10, 0));
            stoppedAfterSafeMove.Step(D(15, 0));
            stoppedAfterSafeMove.Step(M(16, 3));
            stoppedAfterSafeMove.Step(U(17, 3));
            Expect("one safe MOVE then UP still filters second click", "dum",
                stoppedAfterSafeMove.Output);
        }

        private static void TestCandidateDoesNotExpireIntoSecondClick()
        {
            Scenario held = new Scenario();
            held.Step(D(0, 0));
            held.Step(U(10, 0));
            held.Step(D(20, 0));
            ExpectKind("held candidate has no deadline action",
                MouseDecisionKind.None, held.Tick(70));
            ExpectKind("held candidate stays suppressed over time",
                MouseDecisionKind.None, held.Tick(1000));
            ExpectTrue("held candidate remains a candidate",
                held.Engine.HasCandidateDown);
            held.Step(U(1010, 0));
            Expect("held contact bounce never becomes second click", "du",
                held.Output);
            ExpectInt("held contact bounce counts once", 1, held.BlockedCount);

            Scenario repeatedDown = new Scenario();
            repeatedDown.Step(D(0, 0));
            repeatedDown.Step(U(10, 0));
            repeatedDown.Step(D(20, 0));
            StepResult duplicate = repeatedDown.Step(D(30, 0));
            ExpectFalse("candidate duplicate DOWN creates no timer",
                duplicate.Event.HasWake);
            ExpectKind("candidate duplicate DOWN remains inert",
                MouseDecisionKind.None, repeatedDown.Tick(1000));

            Scenario stopped = new Scenario();
            stopped.Step(D(0, 0));
            stopped.Step(U(10, 0));
            stopped.Step(D(20, 0));
            ExpectKind("stop discards an unconfirmed candidate",
                MouseDecisionKind.None, stopped.Stop());
            ExpectFalse("stop clears candidate state",
                stopped.Engine.HasCandidateDown);
            Expect("stop does not manufacture a click", "du", stopped.Output);
            ExpectKind("second stop is idempotent", MouseDecisionKind.None,
                stopped.Stop());

            Scenario failed = new Scenario();
            failed.Step(D(0, 0));
            failed.Step(U(10, 0));
            failed.Step(D(20, 0));
            failed.Engine.InjectionFailed();
            ExpectFalse("injection failure clears candidate",
                failed.Engine.HasCandidateDown);
            ExpectFalse("candidate failure clears movement tracking",
                failed.Engine.NeedsMoveTracking);
        }

        private static void TestDoubleClickIntervalBoundaries()
        {
            Scenario above = new Scenario();
            above.Step(D(0, 0));
            above.Step(U(20, 0));
            above.Step(D(81, 0));
            above.Step(U(100, 0));
            Expect("double click above interval", "dudu", above.Output);

            Scenario equal = new Scenario();
            equal.Step(D(0, 0));
            equal.Step(U(20, 0));
            equal.Step(D(80, 0));
            equal.Step(U(100, 0));
            Expect("double click at interval", "dudu", equal.Output);

            Scenario below = new Scenario();
            below.Step(D(0, 0));
            below.Step(U(20, 0));
            below.Step(D(70, 0));
            below.Step(U(79, 0));
            Expect("double click below interval", "du", below.Output);
            ExpectInt("double click below interval count", 1, below.BlockedCount);

            Scenario nearEndHeld = new Scenario();
            nearEndHeld.Step(D(0, 0));
            nearEndHeld.Step(U(20, 0));
            nearEndHeld.Step(D(79, 0));
            ExpectKind("near-boundary candidate has no early action",
                MouseDecisionKind.None, nearEndHeld.Tick(79));
            ExpectKind("near-boundary candidate does not expire",
                MouseDecisionKind.None, nearEndHeld.Tick(80));
            nearEndHeld.Step(U(100, 0));
            Expect("held second press below interval is filtered", "du",
                nearEndHeld.Output);
        }

        private static void TestBounceLocationRules()
        {
            Scenario hardWindow = new Scenario();
            hardWindow.Step(D(0, 0));
            hardWindow.Step(U(20, 0));
            hardWindow.Step(D(40, 100));
            hardWindow.Step(U(50, 100));
            Expect("hard bounce ignores impossible location jump", "du", hardWindow.Output);

            Scenario laterFarClick = new Scenario();
            laterFarClick.Step(D(0, 0));
            laterFarClick.Step(U(20, 0));
            laterFarClick.Step(D(50, 100));
            laterFarClick.Step(U(70, 100));
            Expect("far click after hard window forwards", "dudu", laterFarClick.Output);
        }

        private static void TestDragRectangleAndYAxis()
        {
            Scenario inside = new Scenario();
            inside.Step(D(0, 0));
            inside.Step(M(1, 3));
            inside.Step(M(2, 0, 3));
            ExpectFalse("movement inside drag rectangle stays click", inside.Engine.IsDragging);

            Scenario edge = new Scenario();
            edge.Step(D(0, 0));
            edge.Step(M(1, 4));
            ExpectTrue("positive drag rectangle edge starts drag", edge.Engine.IsDragging);

            Scenario vertical = new Scenario();
            vertical.Step(D(0, 0));
            vertical.Step(M(1, 0, 10));
            ExpectTrue("vertical movement starts drag", vertical.Engine.IsDragging);
        }

        private static void TestTimerAndGenerationEdges()
        {
            Scenario early = new Scenario();
            early.Step(D(0, 0));
            early.Step(M(5, 10));
            early.Step(U(20, 10));
            MouseDecision wait = early.Tick(79);
            ExpectKind("early timer does not release", MouseDecisionKind.None, wait);
            ExpectTrue("early timer keeps wake", wait.HasWake);
            ExpectKind("timer releases at exact wake", MouseDecisionKind.EmitRelease,
                early.Tick(80));

            Scenario moveWake = new Scenario();
            moveWake.Step(D(0, 0));
            moveWake.Step(M(5, 10));
            moveWake.Step(U(20, 10));
            StepResult moveAfterDeadline = moveWake.Step(M(80, 12));
            ExpectKind("MOVE at release deadline flushes first",
                MouseDecisionKind.EmitRelease, moveAfterDeadline.Due);
            ExpectKind("MOVE at release deadline is dropped",
                MouseDecisionKind.None, moveAfterDeadline.Event);
            Expect("release-before-MOVE output", "dmu",
                moveWake.Output);

            Scenario stale = new Scenario();
            stale.Step(D(0, 0));
            stale.Step(M(5, 10));
            stale.Step(U(20, 10));
            uint oldGeneration = stale.Engine.Generation;
            stale.Step(D(25, 10));
            ExpectTrue("bounce invalidates old generation",
                stale.Engine.Generation != oldGeneration);
            ExpectKind("stale wake cannot release active drag", MouseDecisionKind.None,
                stale.Tick(80));
            stale.Step(U(100, 10));
            ExpectKind("new drag wake releases", MouseDecisionKind.EmitRelease,
                stale.Tick(160));

            Scenario replacedWake = new Scenario();
            replacedWake.Step(D(0, 0));
            replacedWake.Step(M(5, 10));
            replacedWake.Step(U(20, 10));
            replacedWake.Step(D(25, 10));
            replacedWake.Step(U(30, 10));
            MouseDecision oldWake = replacedWake.Tick(80);
            ExpectKind("old wake cannot release replacement pending drag",
                MouseDecisionKind.None, oldWake);
            ExpectTrue("old wake reschedules replacement deadline",
                oldWake.HasWake && oldWake.WakeAt == 90U);
            ExpectKind("replacement deadline releases normally",
                MouseDecisionKind.EmitRelease, replacedWake.Tick(90));

            Scenario repeatedUp = new Scenario();
            repeatedUp.Step(D(0, 0));
            repeatedUp.Step(M(5, 10));
            repeatedUp.Step(U(20, 10));
            StepResult secondUp = repeatedUp.Step(U(30, 10));
            ExpectKind("repeated pending UP is suppressed",
                MouseDecisionKind.Suppress, secondUp.Event);
            ExpectTrue("repeated UP keeps first deadline",
                secondUp.Event.HasWake && secondUp.Event.WakeAt == 80U);
            repeatedUp.Tick(80);
            Expect("repeated UP exposes one release", "dmu", repeatedUp.Output);

            Scenario upAtDeadline = new Scenario();
            upAtDeadline.Step(D(0, 0));
            upAtDeadline.Step(M(5, 10));
            upAtDeadline.Step(U(20, 10));
            StepResult exactUp = upAtDeadline.Step(U(80, 10));
            ExpectKind("UP at deadline emits release first",
                MouseDecisionKind.EmitRelease, exactUp.Due);
            ExpectKind("physical UP at deadline is suppressed",
                MouseDecisionKind.Suppress, exactUp.Event);
            Expect("UP at deadline exposes one release", "dmu",
                upAtDeadline.Output);

            Scenario snapshot = new Scenario();
            snapshot.Step(D(0, 0));
            snapshot.Step(M(5, 10));
            snapshot.Step(U(20, 10));
            snapshot.Engine.IntervalMilliseconds = 500;
            ExpectKind("pending drag keeps original interval",
                MouseDecisionKind.EmitRelease, snapshot.Tick(80));
        }

        private static void TestOverdueDownOrdering()
        {
            Scenario scenario = new Scenario();
            scenario.Step(D(0, 0));
            scenario.Step(M(5, 10));
            scenario.Step(U(20, 10));
            StepResult nextDown = scenario.Step(D(80, 10));
            ExpectKind("overdue DOWN atomically replays release and press",
                MouseDecisionKind.ReplayReleaseDown, nextDown.Event);
            ExpectFalse("overdue DOWN clears pending release",
                scenario.Engine.IsReleasePending);
            scenario.Step(U(100, 10));
            Expect("overdue DOWN event order", "dmudu", scenario.Output);
        }

        private static void TestWrapStopAndDuplicateEvents()
        {
            Scenario wrap = new Scenario();
            wrap.Step(D(0xffffff00U, 0));
            wrap.Step(M(0xffffff10U, 10));
            wrap.Step(U(0xfffffff0U, 10));
            ExpectKind("wrapped timer waits at 59 ms", MouseDecisionKind.None,
                wrap.Tick(0x0000002bU));
            ExpectKind("wrapped timer releases at 60 ms", MouseDecisionKind.EmitRelease,
                wrap.Tick(0x0000002cU));

            Scenario stop = new Scenario();
            stop.Step(D(0, 0));
            stop.Step(M(5, 10));
            stop.Step(U(20, 10));
            ExpectKind("stop flushes pending drag release", MouseDecisionKind.EmitRelease,
                stop.Stop());
            ExpectFalse("stop clears pending state", stop.Engine.IsReleasePending);

            Scenario duplicateDown = new Scenario();
            duplicateDown.Step(D(0, 0));
            duplicateDown.Step(D(10, 0));
            duplicateDown.Step(D(20, 0));
            duplicateDown.Step(U(100, 0));
            Expect("duplicate DOWN has no release debt", "du", duplicateDown.Output);
            ExpectFalse("duplicate DOWN click has no pending release",
                duplicateDown.Engine.IsReleasePending);

            Scenario duplicateUp = new Scenario();
            duplicateUp.Step(D(0, 0));
            duplicateUp.Step(M(5, 10));
            duplicateUp.Step(U(20, 10));
            duplicateUp.Tick(80);
            StepResult repeatedUp = duplicateUp.Step(U(90, 10));
            ExpectKind("UP after injected release is suppressed",
                MouseDecisionKind.Suppress, repeatedUp.Event);
            Expect("duplicate UP does not expose another release", "dmu",
                duplicateUp.Output);

            Scenario stray = new Scenario();
            stray.Step(U(0, 0));
            stray.Step(D(100, 0));
            stray.Step(U(120, 0));
            Expect("stray UP passes through", "udu", stray.Output);
        }

        private static void TestClickTimestampWrapAndReset()
        {
            Scenario wrap = new Scenario();
            wrap.Step(D(0xffffffe0U, 0));
            wrap.Step(U(0xfffffff0U, 0));
            wrap.Step(D(0x00000020U, 0));
            wrap.Step(U(0x0000002bU, 0));
            Expect("click bounce across timestamp wrap", "du", wrap.Output);

            Scenario wrapPersistent = new Scenario();
            wrapPersistent.Step(D(0xffffffe0U, 0));
            wrapPersistent.Step(U(0xfffffff0U, 0));
            wrapPersistent.Step(D(0x00000020U, 0));
            ExpectKind("wrapped candidate waits at 59 ms",
                MouseDecisionKind.None, wrapPersistent.Tick(0x0000002bU));
            ExpectKind("wrapped candidate does not expire at 60 ms",
                MouseDecisionKind.None, wrapPersistent.Tick(0x0000002cU));
            wrapPersistent.Step(U(0x00000040U, 0));
            Expect("candidate stays filtered across timestamp wrap", "du",
                wrapPersistent.Output);

            Scenario reset = new Scenario();
            reset.Step(D(0, 0));
            reset.Step(M(5, 10));
            reset.Step(U(20, 10));
            reset.Engine.InjectionFailed();
            ExpectFalse("injection failure clears pending release",
                reset.Engine.IsReleasePending);
            ExpectFalse("injection failure clears movement tracking",
                reset.Engine.NeedsMoveTracking);
            ExpectKind("events forward after reset state", MouseDecisionKind.Forward,
                reset.Engine.Process(D(100, 0)));
        }

        private static void RunAll()
        {
            TestTaskbarClickReleasesImmediately();
            TestMicroMovementRemainsClick();
            TestTrueDragDelaysOnlyItsRelease();
            TestDragBounceStaysOneDrag();
            TestClickBounceIsDiscarded();
            TestBounceChainAndStablePress();
            TestCandidateCanRecoverAsDrag();
            TestCandidateRecoveryLeavesDoubleClickZone();
            TestCandidateDoesNotExpireIntoSecondClick();
            TestDoubleClickIntervalBoundaries();
            TestBounceLocationRules();
            TestDragRectangleAndYAxis();
            TestTimerAndGenerationEdges();
            TestOverdueDownOrdering();
            TestWrapStopAndDuplicateEvents();
            TestClickTimestampWrapAndReset();
        }

        public static int Main()
        {
            RunAll();
            if (_failures != 0)
            {
                Console.Error.WriteLine(_failures + " test(s) failed.");
                return 1;
            }
            Console.WriteLine("MouseDebounceEngine tests passed.");
            return 0;
        }
    }
}
