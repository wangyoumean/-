using System;

namespace MouseDebounceV2
{
    // Pure reducer for click debounce and drag-release debounce. MouseFilter
    // owns Win32 hooks, timers, and execution of synthetic-input actions.
    internal enum MouseEventKind
    {
        Move,
        LeftDown,
        LeftUp
    }

    internal struct MouseEventSample
    {
        public readonly MouseEventKind Kind;
        public readonly uint Time;
        public readonly int X;
        public readonly int Y;

        public MouseEventSample(MouseEventKind kind, uint time, int x, int y)
        {
            Kind = kind;
            Time = time;
            X = x;
            Y = y;
        }
    }

    internal enum MouseDecisionKind
    {
        None,
        Forward,
        Suppress,
        EmitRelease,
        ReplayReleaseDown,
        EmitPress
    }

    internal struct MouseDecision
    {
        public readonly MouseDecisionKind Kind;
        public readonly bool CountAsBlocked;
        public readonly bool HasWake;
        public readonly uint WakeAt;
        public readonly uint Generation;

        public MouseDecision(MouseDecisionKind kind, bool countAsBlocked,
            bool hasWake, uint wakeAt, uint generation)
        {
            Kind = kind;
            CountAsBlocked = countAsBlocked;
            HasWake = hasWake;
            WakeAt = wakeAt;
            Generation = generation;
        }

        public static MouseDecision None(uint generation)
        {
            return new MouseDecision(MouseDecisionKind.None, false, false, 0, generation);
        }

        public static MouseDecision Forward(uint generation)
        {
            return new MouseDecision(MouseDecisionKind.Forward, false, false, 0, generation);
        }

        public static MouseDecision Suppress(bool countAsBlocked, bool hasWake,
            uint wakeAt, uint generation)
        {
            return new MouseDecision(MouseDecisionKind.Suppress, countAsBlocked,
                hasWake, wakeAt, generation);
        }

        public static MouseDecision EmitRelease(uint generation)
        {
            return new MouseDecision(MouseDecisionKind.EmitRelease, false, false, 0, generation);
        }

        public static MouseDecision Wait(uint wakeAt, uint generation)
        {
            return new MouseDecision(MouseDecisionKind.None, false, true, wakeAt, generation);
        }

        public static MouseDecision ReplayReleaseDown(uint generation)
        {
            return new MouseDecision(MouseDecisionKind.ReplayReleaseDown, false, false, 0, generation);
        }

        public static MouseDecision EmitPress(uint generation)
        {
            return new MouseDecision(MouseDecisionKind.EmitPress,
                false, false, 0, generation);
        }
    }

    internal sealed class MouseDebounceEngine
    {
        public const int DefaultIntervalMilliseconds = 60;
        public const int MinimumIntervalMilliseconds = 20;
        public const int MaximumIntervalMilliseconds = 500;

        private const int HardBounceMilliseconds = 25;

        private int _intervalMilliseconds;
        private readonly int _doubleClickWidth;
        private readonly int _doubleClickHeight;
        private readonly int _dragWidth;
        private readonly int _dragHeight;

        private bool _logicalDown;
        private bool _dragging;
        private int _downX;
        private int _downY;

        // Only confirmed drags defer UP. Ordinary clicks forward UP immediately,
        // preventing post-click pointer movement from becoming an artificial drag.
        private bool _releasePending;
        private uint _pendingReleaseTime;
        private int _pendingReleaseX;
        private int _pendingReleaseY;
        private uint _pendingWakeAt;
        private int _pendingIntervalMilliseconds;

        // A non-drag click filters a suspicious next DOWN instead of delaying
        // its own UP. The candidate is discarded unless it moves far enough to
        // become an intentional drag.
        private bool _candidateDown;
        private int _candidateDownX;
        private int _candidateDownY;
        private int _candidateLastX;
        private int _candidateLastY;

        private bool _hasLastUp;
        private uint _lastUpTime;
        private int _lastUpX;
        private int _lastUpY;
        private bool _lastUpWasDrag;

        private uint _generation;
        private bool _releaseAlreadyEmitted;

        public MouseDebounceEngine(int intervalMilliseconds, int doubleClickWidth,
            int doubleClickHeight, int dragWidth, int dragHeight)
        {
            _intervalMilliseconds = ClampInterval(intervalMilliseconds);
            _doubleClickWidth = Math.Max(1, doubleClickWidth);
            _doubleClickHeight = Math.Max(1, doubleClickHeight);
            _dragWidth = Math.Max(1, dragWidth);
            _dragHeight = Math.Max(1, dragHeight);
        }

        public int IntervalMilliseconds
        {
            get { return _intervalMilliseconds; }
            set { _intervalMilliseconds = ClampInterval(value); }
        }

        public bool NeedsMoveTracking
        {
            get { return _logicalDown || _candidateDown || _releasePending; }
        }

        public bool IsReleasePending
        {
            get { return _releasePending; }
        }

        public bool HasCandidateDown
        {
            get { return _candidateDown; }
        }

        public bool IsDragging
        {
            get { return _dragging; }
        }

        public uint Generation
        {
            get { return _generation; }
        }

        public MouseDecision Process(MouseEventSample sample)
        {
            if (_releaseAlreadyEmitted)
            {
                if (sample.Kind == MouseEventKind.LeftUp)
                {
                    _releaseAlreadyEmitted = false;
                    return MouseDecision.Suppress(false, false, 0, _generation);
                }
                _releaseAlreadyEmitted = false;
            }

            switch (sample.Kind)
            {
                case MouseEventKind.LeftDown:
                    return ProcessDown(sample);
                case MouseEventKind.LeftUp:
                    return ProcessUp(sample);
                default:
                    return ProcessMove(sample);
            }
        }

        public MouseDecision Advance(uint now)
        {
            if (_releasePending)
            {
                if (Elapsed(now, _pendingReleaseTime) < (uint)_pendingIntervalMilliseconds)
                {
                    return MouseDecision.Wait(_pendingWakeAt, _generation);
                }

                CompleteDragRelease();
                return MouseDecision.EmitRelease(_generation);
            }

            return MouseDecision.None(_generation);
        }

        public MouseDecision Stop()
        {
            if (_releasePending)
            {
                CompleteDragRelease();
                return MouseDecision.EmitRelease(_generation);
            }

            Reset();
            return MouseDecision.None(_generation);
        }

        public void InjectionFailed()
        {
            _logicalDown = false;
            _dragging = false;
            _releasePending = false;
            _pendingWakeAt = 0;
            _pendingIntervalMilliseconds = 0;
            ClearCandidateDown();
            _releaseAlreadyEmitted = false;
            _generation++;
        }

        public void Reset()
        {
            _logicalDown = false;
            _dragging = false;
            _releasePending = false;
            _pendingWakeAt = 0;
            _pendingIntervalMilliseconds = 0;
            ClearCandidateDown();
            _hasLastUp = false;
            _lastUpWasDrag = false;
            _releaseAlreadyEmitted = false;
            _generation++;
        }

        private MouseDecision ProcessDown(MouseEventSample sample)
        {
            if (_releasePending)
            {
                uint gap = Elapsed(sample.Time, _pendingReleaseTime);
                if (gap < (uint)_pendingIntervalMilliseconds)
                {
                    ClearPendingRelease();
                    _generation++;
                    return MouseDecision.Suppress(true, false, 0, _generation);
                }

                ClearPendingRelease();
                _logicalDown = true;
                _dragging = false;
                _downX = sample.X;
                _downY = sample.Y;
                _generation++;
                return MouseDecision.ReplayReleaseDown(_generation);
            }

            if (_candidateDown)
            {
                return MouseDecision.Suppress(false, false, 0, _generation);
            }

            if (_logicalDown)
            {
                return MouseDecision.Suppress(true, false, 0, _generation);
            }

            if (IsClickBounceCandidate(sample))
            {
                _candidateDown = true;
                _candidateDownX = sample.X;
                _candidateDownY = sample.Y;
                _candidateLastX = sample.X;
                _candidateLastY = sample.Y;
                _generation++;
                return MouseDecision.Suppress(false, false, 0, _generation);
            }

            _logicalDown = true;
            _dragging = false;
            _downX = sample.X;
            _downY = sample.Y;
            return MouseDecision.Forward(_generation);
        }

        private MouseDecision ProcessUp(MouseEventSample sample)
        {
            if (_candidateDown)
            {
                ClearCandidateDown();
                RememberUp(sample.Time, sample.X, sample.Y, false);
                _generation++;
                return MouseDecision.Suppress(true, false, 0, _generation);
            }

            if (_releasePending)
            {
                return MouseDecision.Suppress(false, true, _pendingWakeAt, _generation);
            }

            if (!_logicalDown)
            {
                return MouseDecision.Forward(_generation);
            }

            if (!_dragging)
            {
                _logicalDown = false;
                RememberUp(sample.Time, sample.X, sample.Y, false);
                return MouseDecision.Forward(_generation);
            }

            _releasePending = true;
            _pendingReleaseTime = sample.Time;
            _pendingReleaseX = sample.X;
            _pendingReleaseY = sample.Y;
            _pendingIntervalMilliseconds = _intervalMilliseconds;
            _pendingWakeAt = unchecked(sample.Time + (uint)_pendingIntervalMilliseconds);
            _generation++;
            return MouseDecision.Suppress(false, true, _pendingWakeAt, _generation);
        }

        private MouseDecision ProcessMove(MouseEventSample sample)
        {
            if (_candidateDown)
            {
                int previousX = _candidateLastX;
                int previousY = _candidateLastY;
                _candidateLastX = sample.X;
                _candidateLastY = sample.Y;

                bool previousIsSafe = IsOutsideDragRectangle(
                        _candidateDownX, _candidateDownY, previousX, previousY) &&
                    !IsWithinDoubleClickRectangle(
                        _lastUpX, _lastUpY, previousX, previousY);
                bool currentIsSafe = IsOutsideDragRectangle(
                        _candidateDownX, _candidateDownY, sample.X, sample.Y) &&
                    !IsWithinDoubleClickRectangle(
                        _lastUpX, _lastUpY, sample.X, sample.Y);

                if (previousIsSafe && currentIsSafe)
                {
                    ClearCandidateDown();
                    _logicalDown = true;
                    _dragging = false;
                    _downX = previousX;
                    _downY = previousY;
                    _generation++;
                    // The hook injects only DOWN and suppresses this MOVE. The
                    // next physical MOVE starts the drag without ever changing
                    // the cursor position synthetically.
                    return MouseDecision.EmitPress(_generation);
                }

                // First let at least one real MOVE carry the pointer outside
                // both the drag threshold and the previous click's double-click
                // rectangle. Requiring two consecutive safe samples guarantees
                // injected DOWN cannot be interpreted as another click even if
                // cursor position visibility differs inside the low-level hook.
                return MouseDecision.Forward(_generation);
            }

            if (_logicalDown && !_dragging &&
                IsOutsideDragRectangle(_downX, _downY, sample.X, sample.Y))
            {
                _dragging = true;
            }
            return MouseDecision.Forward(_generation);
        }

        private bool IsClickBounceCandidate(MouseEventSample sample)
        {
            if (!_hasLastUp) return false;

            uint gap = Elapsed(sample.Time, _lastUpTime);
            if (gap >= (uint)_intervalMilliseconds) return false;

            int hardWindow = Math.Min(HardBounceMilliseconds, _intervalMilliseconds);
            if (gap < (uint)hardWindow) return true;
            if (_lastUpWasDrag) return false;

            return IsWithinDoubleClickRectangle(_lastUpX, _lastUpY, sample.X, sample.Y);
        }

        private bool IsWithinDoubleClickRectangle(int originX, int originY, int x, int y)
        {
            long dx = Math.Abs((long)x - originX);
            long dy = Math.Abs((long)y - originY);
            long radiusX = Math.Max(2, (_doubleClickWidth + 1) / 2);
            long radiusY = Math.Max(2, (_doubleClickHeight + 1) / 2);
            return dx <= radiusX && dy <= radiusY;
        }

        private bool IsOutsideDragRectangle(int originX, int originY, int x, int y)
        {
            long left = (long)originX - (_dragWidth / 2);
            long top = (long)originY - (_dragHeight / 2);
            long right = left + _dragWidth;
            long bottom = top + _dragHeight;
            return x < left || x >= right || y < top || y >= bottom;
        }

        private void CompleteDragRelease()
        {
            RememberUp(_pendingReleaseTime, _pendingReleaseX, _pendingReleaseY, true);
            ClearPendingRelease();
            _logicalDown = false;
            _dragging = false;
            _releaseAlreadyEmitted = true;
            _generation++;
        }

        private void ClearPendingRelease()
        {
            _releasePending = false;
            _pendingWakeAt = 0;
            _pendingIntervalMilliseconds = 0;
        }

        private void ClearCandidateDown()
        {
            _candidateDown = false;
        }

        private void RememberUp(uint time, int x, int y, bool wasDrag)
        {
            _hasLastUp = true;
            _lastUpTime = time;
            _lastUpX = x;
            _lastUpY = y;
            _lastUpWasDrag = wasDrag;
        }

        private static uint Elapsed(uint now, uint then)
        {
            return unchecked(now - then);
        }

        private static int ClampInterval(int value)
        {
            return Math.Max(MinimumIntervalMilliseconds,
                Math.Min(MaximumIntervalMilliseconds, value));
        }
    }
}
