using System;
using UnityEngine;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// Resolves the runtime UI font. No bundled font asset: the built-in Unity font is a Latin-only
    /// legacy font with no CJK glyphs, so an installed OS font is tried first.
    /// </summary>
    internal static class UiFontProvider
    {
        // Order matters: the first installed candidate wins and its name goes to the log.
        private static readonly string[] Candidates =
        {
            "Microsoft YaHei",
            "SimHei",
            "SimSun",
            "Noto Sans CJK SC",
        };

        private const string BuiltinFallback = "LegacyRuntime.ttf";
        private const int SampleSize = 16;

        private static bool _resolved;
        private static Font _font;
        private static string _name = "none";
        private static Action<string> _log;

        internal static Font Font
        {
            get
            {
                EnsureResolved();
                return _font;
            }
        }

        internal static string Name
        {
            get
            {
                EnsureResolved();
                return _name;
            }
        }

        internal static void Initialize(Action<string> log)
        {
            _log = log;
            EnsureResolved();
        }

        private static void EnsureResolved()
        {
            if (_resolved) return;
            _resolved = true;

            string[] installed = null;
            try
            {
                installed = UnityEngine.Font.GetOSInstalledFontNames();
            }
            catch (Exception e)
            {
                // Enumeration is optional: without it every candidate is attempted blind.
                Log("font: OS font enumeration unavailable (" + e.GetType().Name + "); probing candidates directly");
            }

            for (int i = 0; i < Candidates.Length; i++)
            {
                string candidate = Candidates[i];
                if (installed != null && installed.Length > 0 && !Contains(installed, candidate))
                {
                    Log("font: '" + candidate + "' not installed, skipping");
                    continue;
                }

                try
                {
                    Font created = UnityEngine.Font.CreateDynamicFontFromOSFont(candidate, SampleSize);
                    if (created != null)
                    {
                        _font = created;
                        _name = candidate;
                        Log("font: selected OS dynamic font '" + candidate + "'");
                        return;
                    }
                    Log("font: CreateDynamicFontFromOSFont('" + candidate + "') returned null, skipping");
                }
                catch (Exception e)
                {
                    Log("font: CreateDynamicFontFromOSFont('" + candidate + "') failed: " + e.GetType().Name + ": " + e.Message);
                }
            }

            // Last resort: the built-in font. Latin-only, so CJK labels may render blank.
            try
            {
                _font = Resources.GetBuiltinResource<Font>(BuiltinFallback);
                if (_font != null)
                {
                    _name = BuiltinFallback;
                    Log("font: no CJK OS font found, falling back to builtin '" + BuiltinFallback + "' (Latin glyphs only)");
                    return;
                }
            }
            catch (Exception e)
            {
                Log("font: builtin '" + BuiltinFallback + "' unavailable: " + e.GetType().Name + ": " + e.Message);
            }

            _font = null;
            _name = "none";
            Log("font: no font available at all; text will not render");
        }

        private static bool Contains(string[] names, string value)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static void Log(string message)
        {
            try
            {
                if (_log != null) _log(message);
            }
            catch
            {
                // A logger must never break UI construction.
            }
        }
    }
}
