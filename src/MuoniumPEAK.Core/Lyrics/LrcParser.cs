using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Lyrics
{
    /// <summary>
    /// LRC parser, field-for-field against Java LyricParser.parseLrc (muonium-common, music/source).
    /// Semantics that change behaviour if "simplified":
    /// one text line may carry several timestamps and then becomes one line per timestamp; [offset:±ms]
    /// shifts every timestamp of the text it appears in; both [mm:ss.xx] and [mm:ss:xx] seconds forms are
    /// accepted; a line without a timestamp is metadata (作词/作曲/标题) and is dropped.
    /// </summary>
    public static class LrcParser
    {
        private static readonly Regex TimeTag = new Regex(
            @"\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]", RegexOptions.Compiled);

        private static readonly Regex OffsetTag = new Regex(
            @"\[offset:\s*([+-]?\d+)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Tuned lines in file order; EndMs is left equal to StartMs for the caller to fill.</summary>
        public static List<LyricLine> Parse(string text)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrEmpty(text)) return result;

            long offset = ReadOffset(text);
            string[] rawLines = text.Split('\n');
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i].Trim();
                if (line.Length == 0) continue;

                MatchCollection tags = TimeTag.Matches(line);
                if (tags.Count == 0) continue;

                Match lastTag = tags[tags.Count - 1];
                string content = line.Substring(lastTag.Index + lastTag.Length).Trim();
                for (int t = 0; t < tags.Count; t++)
                {
                    long startMs = TimestampToMs(tags[t]) + offset;
                    if (startMs < 0L) startMs = 0L;
                    result.Add(new LyricLine
                    {
                        StartMs = startMs,
                        EndMs = startMs,
                        Text = content,
                    });
                }
            }
            return result;
        }

        private static long ReadOffset(string text)
        {
            Match match = OffsetTag.Match(text);
            if (!match.Success) return 0L;
            long offset;
            return long.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out offset)
                ? offset
                : 0L;
        }

        private static long TimestampToMs(Match tag)
        {
            long minutes;
            if (!long.TryParse(tag.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out minutes))
            {
                minutes = 0L;
            }

            double seconds;
            if (!double.TryParse(tag.Groups[2].Value.Replace(':', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out seconds))
            {
                seconds = 0.0;
            }
            return minutes * 60000L + (long)(seconds * 1000.0);
        }
    }
}
