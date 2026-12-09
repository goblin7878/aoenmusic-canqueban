using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>
    /// NetEase Cloud Music as an IMusicSource. Pure netstandard2.1 C#: no game-engine or host-loader types.
    /// Unavailable streams return null and are always logged with the upstream code/msg; transport and
    /// response-shape failures throw NetEaseApiException.
    /// </summary>
    public sealed class NetEaseSource : IMusicSource, IDisposable
    {
        private readonly NetEaseOptions _options;
        private NetEaseLyrics _lyrics;
        private NetEaseLibrary _library;
        private readonly NetEaseApiCore _api;
        private bool _disposed;

        public NetEaseSource(NetEaseOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _api = new NetEaseApiCore(options);
        }

        public string Id
        {
            get { return NetEaseApiCore.SourceId; }
        }

        public string DisplayName
        {
            get { return "网易云音乐"; }
        }

        public NetEaseQuality Quality
        {
            get { return _options.Quality; }
            set { _options.Quality = value; }
        }

        public string Cookie
        {
            get { return _api.Cookie; }
            set { _api.Cookie = value; }
        }

        /// <summary>
        /// Lyrics over the same client and cookie jar, so a logged-in credential also unlocks VIP lyrics.
        /// Lazy: nothing is allocated until a lyrics view asks for it.
        /// </summary>
        public ILyricsSource Lyrics
        {
            get
            {
                if (_lyrics == null) _lyrics = new NetEaseLyrics(_api);
                return _lyrics;
            }
        }

        /// <summary>
        /// The account's playlists, one playlist's tracks and the daily recommendation over the same client,
        /// so the library sees the same cookie jar as search, streams and lyrics. Lazy for the same reason
        /// Lyrics is: nothing is allocated until a library shelf asks for it.
        /// </summary>
        public ILibrarySource Library
        {
            get
            {
                if (_library == null) _library = new NetEaseLibrary(_api);
                return _library;
            }
        }

        public async Task<IReadOnlyList<Track>> SearchAsync(string keyword, int limit, CancellationToken ct)
        {
            if (keyword == null) throw new ArgumentNullException(nameof(keyword));
            if (limit <= 0) return new List<Track>();
            return await _api.SearchAsync(keyword, limit, 0, ct).ConfigureAwait(false);
        }

        public async Task<StreamUrl> ResolveStreamAsync(Track track, CancellationToken ct)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (string.IsNullOrEmpty(track.Id)) throw new ArgumentException("track.Id is required", nameof(track));
            NetEaseSongUrlResult result = await _api.GetSongUrlAsync(track, _options.Quality, ct)
                .ConfigureAwait(false);
            if (!result.Available)
            {
                NetEaseLog.Warn("取流失败 id=" + track.Id + " level=" + _options.QualityLabel() +
                                " topCode=" + result.TopCode.ToString(CultureInfo.InvariantCulture) +
                                " itemCode=" + result.ItemCode.ToString(CultureInfo.InvariantCulture) +
                                " msg=" + (result.Message ?? "-"));
                return null;
            }
            NetEaseLog.Info("取流成功 id=" + track.Id + " level=" + result.Stream.Quality +
                            " format=" + result.Stream.Format +
                            " bitrateKbps=" + result.Stream.BitrateKbps.ToString(CultureInfo.InvariantCulture));
            return result.Stream;
        }

        public async Task<string> FetchLyricsAsync(Track track, CancellationToken ct)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (string.IsNullOrEmpty(track.Id)) throw new ArgumentException("track.Id is required", nameof(track));
            string lrc = await _api.GetLyricAsync(track.Id, ct).ConfigureAwait(false);
            if (lrc == null)
            {
                NetEaseLog.Info("无歌词 id=" + track.Id);
            }
            return lrc;
        }

        /// <summary>
        /// Self-check for the cookie fallback: true login means the server accepted the credential, not that
        /// a cookie string is merely present. Never throws; the message always explains the outcome.
        /// </summary>
        public Task<AccountCheck> CheckAccountAsync(CancellationToken ct)
        {
            return _api.GetAccountAsync(ct);
        }

        /// <summary>Persists the current cookie in the music_auth.json shape when a path is configured.</summary>
        /// <summary>Logs out: clears the in-memory cookie and persists the empty state over the old file.</summary>
        public void ClearCredential()
        {
            _api.ClearLogin();
            SaveCredential();
            NetEaseLog.Warn("凭据已清除（已退出登录）");
        }

        public void SaveCredential()
        {
            if (string.IsNullOrEmpty(_options.CredentialFilePath))
            {
                NetEaseLog.Warn("未配置 CredentialFilePath，登录态未落盘");
                return;
            }
            var credential = NetEaseCredential.Load(_options.CredentialFilePath);
            credential.NeteaseCookie = _api.Cookie;
            credential.Save(_options.CredentialFilePath);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _api.Dispose();
        }
    }
}
