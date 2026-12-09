using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Lyrics
{
    /// <summary>
    /// NetEase YRC parser: "[lineStart,lineDuration](wordStart,wordDuration,0)text" repeated per line.
    /// Two facts from the Java side drive the shape of this class:
    /// the word start is absolute milliseconds for NetEase but relative to the line start in some other
    /// providers, so normalizeWordStart (screens/ncm/LyricParser.java) is ported here and every emitted
    /// LyricWord carries absolute times already; and "{" JSON lines are credits metadata that the renderer
    /// skips (screens/ncm/LyricParser.java:127), so they are dropped here because LyricsDoc has no
    /// metadata flag to carry them.
    /// </summary>
    public static class YrcParser
    {
        private static readonly Regex LineTag = new Regex(
            @"^\[(\d+),(\d+)(?:,-?\d+)?\]", RegexOptions.Compiled);

        private static readonly Regex WordTag = new Regex(
            @"\((\d+),(\d+),(\d+)\)([^(]+)", RegexOptions.Compiled);

        public static List<LyricLine> Parse(string text)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrEmpty(text)) return result;

            string[] rawLines = text.Split('\n');
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i].Trim();
                if (line.Length == 0) continue;
                if (line[0] == '{') continue;

                Match head = LineTag.Match(line);
                if (!head.Success) continue;

                long startMs = ParseLong(head.Groups[1].Value);
                long durationMs = ParseLong(head.Groups[2].Value);
                string rest = line.Substring(head.Length);

                var words = new List<LyricWord>();
                var textBuilder = new StringBuilder();
                string pendingPrefix = string.Empty;

                MatchCollection tokens = WordTag.Matches(rest);
                for (int w = 0; w < tokens.Count; w++)
                {
                    long rawStart = ParseLong(tokens[w].Groups[1].Value);
                    long wordDuration = ParseLong(tokens[w].Groups[2].Value);
                    string wordText = tokens[w].Groups[4].Value;
                    textBuilder.Append(wordText);

                    if (wordDuration <= 0L)
                    {
                        // 时长为 0 的词片带不了高亮区间，并进前一个词（或作为前缀）免得丢字。
                        if (words.Count > 0) words[words.Count - 1].Text += wordText;
                        else pendingPrefix += wordText;
                        continue;
                    }

                    long absoluteStart = NormalizeWordStart(startMs, durationMs, rawStart);
                    words.Add(new LyricWord
                    {
                        StartMs = absoluteStart,
                        EndMs = absoluteStart + wordDuration,
                        Text = pendingPrefix + wordText,
                    });
                    pendingPrefix = string.Empty;
                }

                if (pendingPrefix.Length > 0 && words.Count > 0)
                {
                    words[words.Count - 1].Text += pendingPrefix;
                }

                string lineText = textBuilder.Length > 0 ? textBuilder.ToString() : rest.Trim();
                if (lineText.Length == 0) continue;

                NormalizeWordDurations(words, startMs, durationMs);
                result.Add(new LyricLine
                {
                    StartMs = startMs,
                    EndMs = startMs + Math.Max(0L, durationMs),
                    Text = lineText,
                    Words = words,
                });
            }
            return result;
        }

        /// <summary>Ported from Java normalizeWordStart: absolute ms stays as is, relative ms is rebased.</summary>
        private static long NormalizeWordStart(long lineStart, long lineDuration, long wordStart)
        {
            if (wordStart >= lineStart) return wordStart;
            if (wordStart >= 0L && (lineDuration <= 0L || wordStart <= lineDuration + 1000L))
            {
                return lineStart + wordStart;
            }
            return lineStart;
        }

        /// <summary>
        /// Ported from Java normalizeWordDurations: every word must start inside its line, run at least 1ms
        /// and stop at the line end, otherwise a karaoke sweep can run past the row it belongs to.
        /// </summary>
        private static void NormalizeWordDurations(List<LyricWord> words, long lineStart, long lineDuration)
        {
            long lineEnd = lineStart + Math.Max(1L, lineDuration);
            for (int i = 0; i < words.Count; i++)
            {
                LyricWord word = words[i];
                long start = Math.Max(lineStart, word.StartMs);
                long nextStart = i + 1 < words.Count ? Math.Max(start + 1L, words[i + 1].StartMs) : lineEnd;
                long duration = word.EndMs > word.StartMs ? word.EndMs - word.StartMs : nextStart - start;
                if (lineEnd > start) duration = Math.Min(duration, lineEnd - start);
                if (duration < 1L) duration = 1L;
                word.StartMs = start;
                word.EndMs = start + duration;
            }
        }

        private static long ParseLong(string value)
        {
            long parsed;
            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : 0L;
        }
    }
}
