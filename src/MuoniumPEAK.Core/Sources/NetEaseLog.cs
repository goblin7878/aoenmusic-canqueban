using System;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>Diagnostics for the NetEase source. Default sink writes to stderr; the host may replace it.</summary>
    public static class NetEaseLog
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

        public static void Error(string message, Exception exception = null)
        {
            Emit("ERROR", exception == null ? message : message + " :: " + exception);
        }

        private static void Emit(string level, string message)
        {
            var sink = Sink;
            if (sink == null) return;
            sink("[Muonium][NetEase][" + level + "] " + message);
        }

        private static void WriteToStderr(string line)
        {
            try
            {
                Console.Error.WriteLine(line);
            }
            catch (Exception)
            {
                // stderr may be closed by the host; diagnostics must never break playback.
            }
        }
    }
}
