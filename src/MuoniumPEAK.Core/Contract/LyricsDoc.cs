using System.Collections.Generic;

namespace Muonium.Peak.Core.Contract
{
    /// <summary>One lyric line, optionally split into words for the per-word (yrc) highlight.</summary>
    public sealed class LyricLine
    {
        public long StartMs;
        public long EndMs;
        public string Text;
        /// <summary>Per-word timings, empty when the source only offers line-level lyrics.</summary>
        public List<LyricWord> Words = new List<LyricWord>();

        public bool HasWords { get { return Words != null && Words.Count > 0; } }
    }

    public sealed class LyricWord
    {
        public long StartMs;
        public long EndMs;
        public string Text;
    }

    /// <summary>Everything a lyrics view needs, from any source.</summary>
    public sealed class LyricsDoc
    {
        public string SourceId;
        public string TrackId;
        /// <summary>Original timed lines.</summary>
        public List<LyricLine> Lines = new List<LyricLine>();
        /// <summary>Translated lines (same count/order as Lines) or null.</summary>
        public List<string> Translation;
        /// <summary>Per-word timings when the source provides them (NetEase yrc); false means line-level only.</summary>
        public bool HasWordTimings;

        public bool IsEmpty { get { return Lines == null || Lines.Count == 0; } }
    }

    public interface ILyricsSource
    {
        System.Threading.Tasks.Task<LyricsDoc> FetchLyricsDocAsync(Track track, System.Threading.CancellationToken ct);
    }
}
