using System.Collections.Generic;
using UnityEngine;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// Makes the game treat the panel as one of its own menu windows.
    /// GUIManager.UpdateWindowStatus() walks MenuWindow.AllActiveWindows every frame and derives
    /// windowShowingCursor (CursorHandler then unlocks/shows the cursor) and windowBlockingInput
    /// (Character.CanDoInput() then reports false, so CharacterMovement.Sample() zeroes look/move).
    /// MenuWindow.Open() is internal to Assembly-CSharp, so the entry is added to the public static
    /// list directly instead of calling it.
    /// </summary>
    internal static class GameInputGate
    {
        private static GameObject _host;
        private static PeakMenuWindow _window;

        internal static void Acquire()
        {
            if (_window == null)
            {
                _host = new GameObject("MuoniumPlayerInputGate");
                Object.DontDestroyOnLoad(_host);
                _window = _host.AddComponent<PeakMenuWindow>();
            }

            List<MenuWindow> windows = MenuWindow.AllActiveWindows;
            bool added = false;
            if (windows != null && !windows.Contains(_window))
            {
                windows.Add(_window);
                added = true;
            }

            if (added && Plugin.Log != null)
            {
                Plugin.Log.LogInfo("[input] panel registered as blocking window (cursor shown, character input paused)");
            }
        }

        internal static void Release()
        {
            if (_window == null)
            {
                return;
            }

            List<MenuWindow> windows = MenuWindow.AllActiveWindows;
            if (windows != null && windows.Remove(_window) && Plugin.Log != null)
            {
                Plugin.Log.LogInfo("[input] panel released, game input restored");
            }
        }
    }

    /// <summary>A window that only exists to set the two cursor/input flags; it never shows UI of its own.</summary>
    internal sealed class PeakMenuWindow : MenuWindow
    {
        // The panel owns visibility; the base class must not open, hide or close itself.
        public override bool openOnStart => false;
        public override bool selectOnOpen => false;
        public override bool closeOnPause => false;
        public override bool closeOnUICancel => false;
        public override bool autoHideOnClose => false;

        public override bool blocksPlayerInput => true;
        public override bool showCursorWhileOpen => true;
    }
}
