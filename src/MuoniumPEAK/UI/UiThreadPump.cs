using System;
using System.Collections.Concurrent;
using UnityEngine;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// Marshals callbacks produced by awaited source/player tasks onto the Unity main thread.
    /// Source implementations own their own threading, so no UI touch happens on their thread.
    /// </summary>
    internal sealed class UiThreadPump
    {
        private const int MaxBacklog = 256;

        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();
        private readonly Action<string> _log;

        internal UiThreadPump(Action<string> log)
        {
            _log = log;
        }

        internal void Post(Action action)
        {
            if (action == null) return;
            // Player events can fire while the panel has never been opened (nothing drains it).
            // Bound the backlog instead of growing it for the whole session.
            if (_queue.Count > MaxBacklog)
            {
                Action stale;
                if (_queue.TryDequeue(out stale)) Report("UI backlog overflow; oldest action dropped");
            }
            _queue.Enqueue(action);
        }

        internal void Drain(int budget = 64)
        {
            for (int i = 0; i < budget; i++)
            {
                Action action;
                if (!_queue.TryDequeue(out action)) return;
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Report("posted UI action failed: " + e.GetType().Name + ": " + e.Message);
                }
            }
        }

        internal void Clear()
        {
            Action dropped;
            while (_queue.TryDequeue(out dropped))
            {
            }
        }

        private void Report(string message)
        {
            try
            {
                if (_log != null) _log(message);
            }
            catch
            {
                // Logging must never break the pump.
            }
        }
    }

    /// <summary>Per-frame drain + low frequency ticker for the panel. Lives on the DontDestroyOnLoad root.</summary>
    internal sealed class PanelHostBehaviour : MonoBehaviour
    {
        internal UiThreadPump Pump;
        internal Action Tick;
        internal float TickInterval = 0.25f;

        private float _accumulator;

        private void Update()
        {
            try
            {
                if (Pump != null) Pump.Drain();

                _accumulator += Time.unscaledDeltaTime;
                if (_accumulator < TickInterval) return;
                _accumulator = 0f;
                if (Tick != null) Tick();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MuoniumPEAK/UI] tick failed: " + e.GetType().Name + ": " + e.Message);
            }
        }
    }
}
