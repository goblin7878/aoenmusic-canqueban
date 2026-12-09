using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// Hooks the panel's pointer input onto the game's own EventSystem.
    ///
    /// It deliberately never CREATES an EventSystem and never adds an input module: doing either while the
    /// game has not built its own yet produced a second EventSystem with two pointer modules, which broke
    /// mouse input for the whole game (observed in the field, 13:09 log). If no EventSystem exists yet the
    /// hookup is simply deferred to the next time the panel is shown.
    /// </summary>
    internal static class EventSystemBootstrap
    {
        /// <summary>Name of the EventSystem older builds created; destroyed on sight so a reload heals a bad session.</summary>
        private const string LegacyHostName = "MuoniumPEAK EventSystem";

        /// <summary>Always returns null now; kept so call sites do not need to change.</summary>
        internal static GameObject Ensure(Action<string> log)
        {
            DestroyLeftoverHost(log);

            EventSystem existing = null;
            try
            {
                existing = EventSystem.current;
            }
            catch (Exception e)
            {
                Report(log, "input: EventSystem.current probe failed: " + e.GetType().Name + ": " + e.Message);
            }

            if (existing == null)
            {
                Report(log, "input: no EventSystem yet, pointer hookup deferred");
                return null;
            }

            int modules = CountModules(existing);
            Report(log, "input: reusing existing EventSystem (" + Describe(existing) + ", modules=" + modules + ")");
            if (modules == 0)
            {
                // Adding one here is exactly the mistake that broke game input; leave the game alone.
                Report(log, "input: that EventSystem has no input module yet, not adding one");
                return null;
            }

            UiPointerInput.Acquire(existing, log);
            return null;
        }

        /// <summary>Puts back every pointer action <see cref="Ensure"/> had to fill.</summary>
        internal static void Release(Action<string> log)
        {
            try
            {
                UiPointerInput.Release(null, log);
            }
            catch (Exception e)
            {
                Report(log, "input: pointer release failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void DestroyLeftoverHost(Action<string> log)
        {
            try
            {
                EventSystem[] all = Resources.FindObjectsOfTypeAll<EventSystem>();
                if (all == null || all.Length < 2) return;

                for (int i = 0; i < all.Length; i++)
                {
                    EventSystem candidate = all[i];
                    if (candidate == null || candidate.gameObject == null) continue;
                    if (!string.Equals(candidate.gameObject.name, LegacyHostName, StringComparison.Ordinal)) continue;

                    Report(log, "input: destroying leftover EventSystem from an older build");
                    UnityEngine.Object.Destroy(candidate.gameObject);
                }
            }
            catch (Exception e)
            {
                Report(log, "input: leftover scan failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static int CountModules(EventSystem system)
        {
            try
            {
                BaseInputModule[] modules = system.GetComponents<BaseInputModule>();
                return modules == null ? 0 : modules.Length;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        internal static string Describe(EventSystem system)
        {
            try
            {
                if (system == null) return "<null>";
                BaseInputModule[] modules = system.GetComponents<BaseInputModule>();
                string moduleName = modules == null || modules.Length == 0 ? "<none>" : modules[0].GetType().Name;
                return "'" + system.gameObject.name + "' module=" + moduleName;
            }
            catch (Exception)
            {
                return "<unreadable>";
            }
        }

        internal static void Report(Action<string> log, string message)
        {
            if (log != null) log(message);
        }
    }
}
