using System;

namespace Muonium.Peak.Core.Contract
{
    /// <summary>A single playable entry as returned by a source. Pure data, no Unity types.</summary>
    public sealed class Track
    {
        public string SourceId;
        public string Id;
        public string Title;
        public string Artists;
        public string Album;
        public string CoverUrl;
        public long DurationMs;

        public override string ToString() => Artists + " - " + Title;
    }
}
