using System;

namespace Muonium.Peak.UI.Island
{
    /// <summary>
    /// Expand/collapse clock: one t in [0,1] for the whole morph, ported from the original island
    /// state machine. Geometry is a pure function of t, so a tap that arrives mid-animation folds
    /// back along the same path instead of jumping.
    /// </summary>
    internal sealed class IslandTransition
    {
        private const double OpenSeconds = 0.42;   // shorter than a full-screen morph: the capsule is small
        private const double CloseSeconds = 0.32;
        // A stalled frame must not skip the animation; freezing reads better than a jump.
        private const double MaxStepSeconds = 0.05;

        private const int Idle = 0;
        private const int Opening = 1;
        private const int Open = 2;
        private const int Closing = 3;

        private int _state = Idle;
        private double _t;

        internal double Progress { get { return _t; } }

        internal bool IsIdle { get { return _state == Idle; } }

        /// <summary>True while opening, open or closing: a tap during closing re-opens rather than stacking.</summary>
        internal bool IsExpanded { get { return _state != Idle; } }

        internal void BeginOpen()
        {
            if (_state == Open || _state == Opening) return;   // idempotent, matches the original beginOpen
            _state = Opening;
        }

        internal void BeginClose()
        {
            if (_state == Opening || _state == Open) _state = Closing;
        }

        /// <summary>Advances one frame. The caller passes unscaled time so menus do not freeze the morph.</summary>
        internal void Tick(double deltaSeconds)
        {
            if (!(deltaSeconds > 0.0)) return;   // drops NaN and negative steps instead of rewinding
            double step = Math.Min(MaxStepSeconds, deltaSeconds);

            if (_state == Opening)
            {
                _t += step / OpenSeconds;
                if (_t >= 1.0)
                {
                    _t = 1.0;
                    _state = Open;
                }
            }
            else if (_state == Closing)
            {
                _t -= step / CloseSeconds;
                if (_t <= 0.0)
                {
                    _t = 0.0;
                    _state = Idle;
                }
            }
        }
    }
}
