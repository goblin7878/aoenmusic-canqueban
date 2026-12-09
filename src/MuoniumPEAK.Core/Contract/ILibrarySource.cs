using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Muonium.Peak.Core.Contract
{
    /// <summary>One entry of the user's library: a playlist, the liked-songs list, or a recommendation bucket.</summary>
    public sealed class PlaylistBrief
    {
        public string Id;
        public string Name;
        public string CoverUrl;
        public int TrackCount;
        /// <summary>liked | created | collected | daily — display only.</summary>
        public string Kind;
    }

    /// <summary>
    /// The logged-in user's library. Every member tolerates "no credentials": implementations return what an
    /// anonymous caller can see (or an empty list) instead of throwing.
    /// </summary>
    public interface ILibrarySource
    {
        Task<IReadOnlyList<PlaylistBrief>> GetPlaylistsAsync(CancellationToken ct);
        Task<IReadOnlyList<Track>> GetPlaylistTracksAsync(string playlistId, CancellationToken ct);
        Task<IReadOnlyList<Track>> GetDailyRecommendAsync(CancellationToken ct);
        /// <summary>True when the source currently believes it holds a credential.</summary>
        bool HasCredential { get; }
    }
}
