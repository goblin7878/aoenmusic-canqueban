using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Muonium.Peak.Core.Contract
{
    public interface IMusicSource
    {
        string Id { get; }
        string DisplayName { get; }

        Task<IReadOnlyList<Track>> SearchAsync(string keyword, int limit, CancellationToken ct);
        Task<StreamUrl> ResolveStreamAsync(Track track, CancellationToken ct);
        /// <summary>LRC text, or null when the source has no lyrics for this track.</summary>
        Task<string> FetchLyricsAsync(Track track, CancellationToken ct);
    }
}
