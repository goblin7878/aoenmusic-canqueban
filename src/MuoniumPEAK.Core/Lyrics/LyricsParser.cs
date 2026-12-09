using System;
using System.Collections.Generic;
using System.Linq;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Lyrics
{
    /// <summary>
    /// Turns the three NetEase lyric tracks into one LyricsDoc, mirroring Java LyricParser.parse:
    /// yrc is the master track when it is present (lrc is then unused), lrc lines get their duration back
    /// filled from the next line, and the translation is matched by start time — exact first, then the
    /// first translated line within 500ms, exactly as the Java side does. A parse failure must never reach
    /// the player, so it is logged as WARN and answered with an empty document.
    /// </summary>
    public static class LyricsParser
    {
        public static LyricsDoc Empty()
        {
            return new LyricsDoc();
        }

        public static LyricsDoc Parse(string lrc, string translated, string yrc)
        {
            try
            {
                var doc = new LyricsDoc();
                bool usingYrc = !string.IsNullOrWhiteSpace(yrc);
                List<LyricLine> lines = usingYrc ? YrcParser.Parse(yrc) : LrcParser.Parse(lrc);

                if (usingYrc && lines.Count == 0)
                {
                    // A malformed yrc track must not blank the panel when a usable lrc track is in the same
                    // response, so fall back to it instead of returning nothing.
                    LyricsLog.Warn("yrc 解析出 0 行，回退 lrc 主轴");
                    lines = LrcParser.Parse(lrc);
                    usingYrc = false;
                }

                // OrderBy is a stable sort like Java List.sort, so lines sharing a timestamp keep file order.
                lines = lines.OrderBy(line => line.StartMs).ToList();
                if (!usingYrc) FillDurations(lines);

                doc.Lines = lines;
                doc.HasWordTimings = lines.Any(line => line.HasWords);
                doc.Translation = BuildTranslation(lines, translated);
                return doc;
            }
            catch (Exception e)
            {
                LyricsLog.Warn("歌词解析失败，按空歌词处理: " + e.GetType().Name + ": " + e.Message);
                return new LyricsDoc();
            }
        }

        /// <summary>LRC rows carry no duration: borrow the next line's start, the last line stays open.</summary>
        private static void FillDurations(List<LyricLine> lines)
        {
            for (int i = 0; i + 1 < lines.Count; i++)
            {
                long duration = lines[i + 1].StartMs - lines[i].StartMs;
                if (duration < 0L) duration = 0L;
                lines[i].EndMs = lines[i].StartMs + duration;
            }
        }

        /// <summary>
        /// One entry per master line (empty string when the translation has no counterpart), which is what
        /// LyricsDoc.Translation promises its renderer.
        /// </summary>
        private static List<string> BuildTranslation(List<LyricLine> lines, string translated)
        {
            if (string.IsNullOrWhiteSpace(translated)) return null;

            var map = new List<KeyValuePair<long, string>>();
            List<LyricLine> translatedLines = LrcParser.Parse(translated);
            for (int i = 0; i < translatedLines.Count; i++)
            {
                string text = translatedLines[i].Text;
                if (string.IsNullOrWhiteSpace(text)) continue;
                long startMs = translatedLines[i].StartMs;
                int existing = map.FindIndex(pair => pair.Key == startMs);
                if (existing >= 0) map[existing] = new KeyValuePair<long, string>(startMs, text);
                else map.Add(new KeyValuePair<long, string>(startMs, text));
            }
            if (map.Count == 0) return null;

            var result = new List<string>(lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                string text = MatchTranslation(map, lines[i].StartMs);
                result.Add(text ?? string.Empty);
            }
            return result;
        }

        private static string MatchTranslation(List<KeyValuePair<long, string>> map, long startMs)
        {
            for (int i = 0; i < map.Count; i++)
            {
                if (map[i].Key == startMs) return map[i].Value;
            }
            for (int i = 0; i < map.Count; i++)
            {
                long delta = map[i].Key - startMs;
                if (delta < 0L) delta = -delta;
                if (delta < 500L) return map[i].Value;
            }
            return null;
        }
    }
}
