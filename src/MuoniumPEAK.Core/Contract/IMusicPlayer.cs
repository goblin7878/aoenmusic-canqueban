using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Muonium.Peak.Core.Contract
{
    /// <summary>The single seam the UI drives and the audio backend implements.</summary>
    public interface IMusicPlayer
    {
        event Action<Track> TrackChanged;
        event Action<bool> PlayingChanged;

        Track Current { get; }
        bool IsPlaying { get; }
        long PositionMs { get; }
        long DurationMs { get; }
        float Volume { get; set; }
        IReadOnlyList<Track> Queue { get; }

        void Enqueue(IEnumerable<Track> tracks, bool playNow);
        Task PlayAsync(Track track, CancellationToken ct);
        void Pause();
        void Resume();
        /// <summary>Jumps inside the current track; ignored when nothing is loaded. Used by the lyrics view.</summary>
        void SeekTo(long positionMs);
        Task SkipNextAsync();
        Task SkipPreviousAsync();
        void Stop();
    }
}
