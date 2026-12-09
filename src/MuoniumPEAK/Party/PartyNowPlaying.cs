using System;

namespace Muonium.Peak.Party
{
    /// <summary>
    /// Immutable snapshot of what another party member reported playing. Produced only by
    /// <see cref="PartySyncService.RemoteChanged"/>; never constructed by consumers.
    /// </summary>
    public sealed class PartyNowPlaying
    {
        internal PartyNowPlaying(
            string trackId,
            string title,
            string artists,
            string sourceId,
            long positionMs,
            bool playing,
            string senderName)
        {
            TrackId = trackId ?? string.Empty;
            Title = title ?? string.Empty;
            Artists = artists ?? string.Empty;
            SourceId = sourceId ?? string.Empty;
            PositionMs = positionMs;
            Playing = playing;
            SenderName = senderName ?? string.Empty;
        }

        public string TrackId { get; }

        public string Title { get; }

        public string Artists { get; }

        public string SourceId { get; }

        public long PositionMs { get; }

        public bool Playing { get; }

        public string SenderName { get; }

        public override string ToString()
        {
            return SenderName + ": " + Artists + " - " + Title + " @" + PositionMs + "ms" + (Playing ? "" : " (paused)");
        }
    }
}
