using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Playback
{
    /// <summary>
    /// Immutable snapshot of what the player is doing, for UI that polls once per frame.
    /// Read one instance, then read its members: a half-updated view is impossible by construction.
    /// </summary>
    public readonly struct PlaybackState
    {
        /// <summary>No track, not playing, zero position and duration.</summary>
        public static readonly PlaybackState Empty = new PlaybackState(null, false, 0L, 0L);

        public PlaybackState(Track track, bool isPlaying, long positionMs, long durationMs)
        {
            Track = track;
            IsPlaying = isPlaying;
            PositionMs = positionMs > 0L ? positionMs : 0L;
            DurationMs = durationMs > 0L ? durationMs : 0L;
        }

        public Track Track { get; }

        public bool IsPlaying { get; }

        public long PositionMs { get; }

        public long DurationMs { get; }

        public bool HasTrack
        {
            get { return Track != null; }
        }

        /// <summary>Same playback flags, new track, position reset to zero.</summary>
        public PlaybackState WithTrack(Track track)
        {
            return new PlaybackState(track, IsPlaying, 0L, 0L);
        }

        public override string ToString()
        {
            string title = Track == null ? "<none>" : Track.ToString();
            return title + " playing=" + IsPlaying + " pos=" + PositionMs + "ms dur=" + DurationMs + "ms";
        }
    }
}
