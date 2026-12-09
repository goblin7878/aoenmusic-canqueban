namespace Muonium.Peak.Core.Contract
{
    /// <summary>A resolved, directly playable stream URL.</summary>
    public sealed class StreamUrl
    {
        public string Url;
        /// <summary>Lower-case container extension: mp3, flac, m4a, mp4 (empty when unknown).</summary>
        public string Format;
        /// <summary>Source-specific quality label, for display only.</summary>
        public string Quality;
        public long BitrateKbps;
    }
}
