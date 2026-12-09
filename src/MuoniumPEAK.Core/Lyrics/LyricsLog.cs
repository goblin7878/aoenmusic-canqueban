using System;

namespace Muonium.Peak.Core.Lyrics
{
    /// <summary>
    /// Diagnostics for the lyric pipeline. Kept separate from NetEaseLog because the parsers also serve
    /// the local-file source, so a mixed WARN line must not claim to come from NetEase.
    /// </summary>
    public static class LyricsLog
    {
        public static Action<string> Sink = WriteToStderr;

        public static void Info(string message)
        {
            Emit("INFO", message);
        }

        public static void Warn(string message)
        {
            Emit("WARN", message);
        }

        private static void Emit(string level, string message)
        {
            var sink = Sink;
            if (sink == null) return;
            sink("[Muonium][Lyrics][" + level + "] " + message);
        }

        private static void WriteToStderr(string line)
        {
            try
            {
                Console.Error.WriteLine(line);
            }
            catch (Exception)
            {
                // stderr may be closed by the host; diagnostics must never break the caller.
            }
        }
    }
}
