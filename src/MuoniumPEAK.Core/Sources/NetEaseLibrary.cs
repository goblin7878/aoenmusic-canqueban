using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using Newtonsoft.Json.Linq;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>
    /// The logged-in account's library on top of the shared <see cref="NetEaseApiCore"/> client: the user's
    /// playlists (/weapi/user/playlist), one playlist's tracks (/weapi/v6/playlist/detail) and the daily
    /// recommendation (/weapi/v3/discovery/recommend/songs), field-for-field against Java MuNeteaseApi.
    /// Never throws: a missing credential, a transport failure or a changed response shape is reported as one
    /// WARN plus an empty list, because the caller is a UI shelf that has to render "nothing here" instead of dying.
    /// </summary>
    public sealed class NetEaseLibrary : ILibrarySource
    {
        /// <summary>我喜欢的音乐: NetEase serves it as an ordinary playlist flagged specialType=5.</summary>
        public const string KindLiked = "liked";

        /// <summary>Owned by the logged-in account and not the liked list (specialType 0/300/...).</summary>
        public const string KindCreated = "created";

        /// <summary>Collected from another account (subscribed=true, or the owner id is not ours).</summary>
        public const string KindCollected = "collected";

        /// <summary>Java getUserPlaylists reads the same flag; 5 is the liked-songs list.</summary>
        private const int LikedSpecialType = 5;

        /// <summary>Page size of /weapi/user/playlist; the endpoint caps a page at 1000, 100 keeps it cheap.</summary>
        private const int PlaylistPageSize = 100;

        /// <summary>Hard stop on paging so a hostile "more" flag cannot cost unbounded requests.</summary>
        private const int MaxPlaylistPages = 5;

        /// <summary>
        /// n passed to /weapi/v6/playlist/detail. One call then returns the whole list (measured: n=1000
        /// returned all 418 entries of a 404-track list) instead of paging with s=.
        /// </summary>
        private const int PlaylistTrackLimit = 1000;

        private readonly NetEaseApiCore _api;

        public NetEaseLibrary(NetEaseApiCore api)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
        }

        /// <summary>
        /// Cookie presence only. Resolving "the server accepted it" is a network call, so it happens inside
        /// the three methods (one GetAccountAsync per playlist listing) rather than on every property read.
        /// </summary>
        public bool HasCredential
        {
            get { return _api != null && !string.IsNullOrEmpty(_api.Cookie); }
        }

        // ---- playlists -----------------------------------------------------

        /// <summary>
        /// uid from /weapi/w/nuser/account/get, then /weapi/user/playlist pages until "more" is false or a
        /// short page arrives. One account check per call is what makes "not logged in" a WARN with the
        /// upstream code instead of a silent empty shelf.
        /// </summary>
        public async Task<IReadOnlyList<PlaylistBrief>> GetPlaylistsAsync(CancellationToken ct)
        {
            var playlists = new List<PlaylistBrief>();
            if (!HasCredential)
            {
                NetEaseLog.Warn("歌单列表返回空：没有凭据（cookie 为空），请先登录网易云");
                return playlists;
            }
            try
            {
                AccountCheck account = await _api.GetAccountAsync(ct).ConfigureAwait(false);
                if (!account.LoggedIn || account.UserId <= 0L)
                {
                    NetEaseLog.Warn("歌单列表返回空：服务端未接受该凭据（" +
                                    (string.IsNullOrEmpty(account.Message) ? "无说明" : account.Message) +
                                    "）。这是凭据问题，不是网络问题");
                    return playlists;
                }
                long uid = account.UserId;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int page = 0; page < MaxPlaylistPages; page++)
                {
                    var parameters = new JObject
                    {
                        ["uid"] = NetEaseOptions.Invariant(uid),
                        ["limit"] = NetEaseOptions.Invariant(PlaylistPageSize),
                        ["offset"] = NetEaseOptions.Invariant(page * PlaylistPageSize),
                        ["includeVideo"] = "true",
                    };
                    JObject data = await _api.WeapiAsync("/weapi/user/playlist", parameters, ct)
                        .ConfigureAwait(false);
                    JArray list = JsonExt.ArrOrNull(data, "playlist");
                    int code = JsonExt.IntOr(data, "code", -1);
                    if (list == null)
                    {
                        NetEaseLog.Warn("/weapi/user/playlist 未返回 playlist 数组，code=" +
                                        NetEaseOptions.Invariant(code) + "：" + Hint(code));
                        break;
                    }
                    foreach (JToken token in list)
                    {
                        var entry = token as JObject;
                        if (entry == null) continue;
                        try
                        {
                            PlaylistBrief brief = ToBrief(entry, uid);
                            if (brief == null) continue;
                            if (!seen.Add(brief.Id)) continue;
                            playlists.Add(brief);
                        }
                        catch (Exception ex)
                        {
                            NetEaseLog.Warn("跳过无法解析的歌单 id=" +
                                            (JsonExt.TextOr(entry, "id", "?") ?? "?") + " :: " + ex.Message);
                        }
                    }
                    if (list.Count < PlaylistPageSize || !BoolOr(data, "more", false)) break;
                }
                NetEaseLog.Info("歌单列表：uid=" + NetEaseOptions.Invariant(uid) + " 共 " +
                                NetEaseOptions.Invariant(playlists.Count) + " 个");
                return playlists;
            }
            catch (Exception ex)
            {
                NetEaseLog.Warn("歌单列表失败（网络或解析）：" + ex.GetType().Name + ": " + ex.Message);
                return playlists;
            }
        }

        /// <summary>
        /// specialType 5 is the liked-songs list; otherwise subscribed=true (or an owner id that is not the
        /// logged-in uid) means "collected", the rest is the account's own. Field names as the live response
        /// returns them: id / name / coverImgUrl / trackCount / specialType / subscribed / userId / creator.userId.
        /// </summary>
        private static PlaylistBrief ToBrief(JObject entry, long uid)
        {
            string id = JsonExt.TextOr(entry, "id", null);
            if (string.IsNullOrEmpty(id)) return null;
            long ownerId = JsonExt.LongOr(entry, "userId", 0L);
            if (ownerId <= 0L) ownerId = JsonExt.LongOr(JsonExt.ObjOrNull(entry, "creator"), "userId", 0L);
            int specialType = JsonExt.IntOr(entry, "specialType", 0);
            string kind;
            if (specialType == LikedSpecialType)
            {
                kind = KindLiked;
            }
            else if (BoolOr(entry, "subscribed", false) || (ownerId > 0L && ownerId != uid))
            {
                kind = KindCollected;
            }
            else
            {
                kind = KindCreated;
            }
            return new PlaylistBrief
            {
                Id = id,
                Name = JsonExt.TextOr(entry, "name", string.Empty) ?? string.Empty,
                CoverUrl = JsonExt.TextOr(entry, "coverImgUrl", null),
                // trackCount is the playlist's own claim, so a missing field stays 0 rather than throwing.
                TrackCount = JsonExt.IntOr(entry, "trackCount", 0),
                Kind = kind,
            };
        }

        // ---- one playlist ---------------------------------------------------

        /// <summary>
        /// /weapi/v6/playlist/detail with the Java parameter triple (id, n, s=8) and the playlist.tracks
        /// array parsed field-for-field. Tracks the response omits (region-locked / video entries) are
        /// simply not there: nothing is synthesized for them.
        /// </summary>
        public async Task<IReadOnlyList<Track>> GetPlaylistTracksAsync(string playlistId, CancellationToken ct)
        {
            var tracks = new List<Track>();
            if (string.IsNullOrEmpty(playlistId))
            {
                NetEaseLog.Warn("歌单详情返回空：playlistId 为空");
                return tracks;
            }
            if (!HasCredential)
            {
                NetEaseLog.Warn("歌单详情 " + playlistId + " 返回空：没有凭据（cookie 为空），请先登录网易云");
                return tracks;
            }
            try
            {
                var parameters = new JObject
                {
                    ["id"] = playlistId,
                    ["n"] = NetEaseOptions.Invariant(PlaylistTrackLimit),
                    ["s"] = "8",
                };
                JObject data = await _api.WeapiAsync("/weapi/v6/playlist/detail", parameters, ct)
                    .ConfigureAwait(false);
                JObject playlist = JsonExt.ObjOrNull(data, "playlist");
                if (playlist == null)
                {
                    int code = JsonExt.IntOr(data, "code", -1);
                    NetEaseLog.Warn("/weapi/v6/playlist/detail 未返回 playlist（id=" + playlistId + "），code=" +
                                    NetEaseOptions.Invariant(code) + "：" + Hint(code));
                    return tracks;
                }
                AppendTracks(JsonExt.ArrOrNull(playlist, "tracks"), tracks, "歌单 " + playlistId);
                NetEaseLog.Info("歌单详情 id=" + playlistId + " 曲目=" + NetEaseOptions.Invariant(tracks.Count) +
                                " trackCount=" + NetEaseOptions.Invariant(JsonExt.IntOr(playlist, "trackCount", 0)));
                return tracks;
            }
            catch (Exception ex)
            {
                NetEaseLog.Warn("歌单详情 " + playlistId + " 失败（网络或解析）：" + ex.GetType().Name + ": " +
                                ex.Message);
                return tracks;
            }
        }

        // ---- daily recommendation -------------------------------------------

        /// <summary>/weapi/v3/discovery/recommend/songs: data.dailySongs is the one array (Java parity).</summary>
        public async Task<IReadOnlyList<Track>> GetDailyRecommendAsync(CancellationToken ct)
        {
            var tracks = new List<Track>();
            if (!HasCredential)
            {
                NetEaseLog.Warn("每日推荐返回空：没有凭据（cookie 为空），请先登录网易云");
                return tracks;
            }
            try
            {
                JObject data = await _api
                    .WeapiAsync("/weapi/v3/discovery/recommend/songs", new JObject(), ct)
                    .ConfigureAwait(false);
                JArray songs = JsonExt.ArrOrNull(JsonExt.ObjOrNull(data, "data"), "dailySongs");
                if (songs == null)
                {
                    int code = JsonExt.IntOr(data, "code", -1);
                    NetEaseLog.Warn("/weapi/v3/discovery/recommend/songs 未返回 data.dailySongs，code=" +
                                    NetEaseOptions.Invariant(code) + "：" + Hint(code));
                    return tracks;
                }
                AppendTracks(songs, tracks, "每日推荐");
                NetEaseLog.Info("每日推荐曲目=" + NetEaseOptions.Invariant(tracks.Count));
                return tracks;
            }
            catch (Exception ex)
            {
                NetEaseLog.Warn("每日推荐失败（网络或解析）：" + ex.GetType().Name + ": " + ex.Message);
                return tracks;
            }
        }

        // ---- parsing helpers ------------------------------------------------

        /// <summary>
        /// One bad song must not cost the whole list: each entry goes through the shared ParseTrack and a
        /// failure is logged with its id, exactly like the search result parser does.
        /// </summary>
        private static void AppendTracks(JArray songs, List<Track> tracks, string what)
        {
            if (songs == null)
            {
                NetEaseLog.Warn(what + "：响应里没有曲目数组");
                return;
            }
            foreach (JToken token in songs)
            {
                var song = token as JObject;
                if (song == null) continue;
                try
                {
                    tracks.Add(NetEaseApiCore.ParseTrack(song));
                }
                catch (Exception ex)
                {
                    NetEaseLog.Warn("跳过无法解析的曲目 id=" + (JsonExt.TextOr(song, "id", "?") ?? "?") +
                                    " :: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// JsonExt has no boolean accessor and adding one would move a shared file: three states are enough
        /// for "more", so a missing or non-boolean flag keeps the caller's fallback.
        /// </summary>
        private static bool BoolOr(JObject parent, string key, bool fallback)
        {
            if (parent == null || key == null) return fallback;
            JToken token = parent[key];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type == JTokenType.Boolean) return (bool)token;
            return fallback;
        }

        /// <summary>
        /// Turns an upstream code into "whose fault is this": a 301/250 is the credential, a 200 without data
        /// is a shape change, and a missing code means the body was not the JSON we expect.
        /// </summary>
        private static string Hint(int code)
        {
            switch (code)
            {
                case 200:
                    return "服务端 200 但没有数据，可能是接口字段变化";
                case 301:
                    return "未登录：凭据未被接受（cookie 无效或已过期），不是网络问题";
                case 250:
                case 27:
                    return "登录态失效：凭据未被接受，不是网络问题";
                case -2:
                    return "触发风控，需要重新登录或更换网络";
                default:
                    return code < 0
                        ? "响应里没有 code（网络异常或非 JSON 响应）"
                        : "上游业务失败";
            }
        }
    }
}
