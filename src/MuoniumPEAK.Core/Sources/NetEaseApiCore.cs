using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>Stream lookup outcome: a usable StreamUrl, or the upstream code/msg that explains its absence.</summary>
    public sealed class NetEaseSongUrlResult
    {
        public StreamUrl Stream;
        public int TopCode;
        public int ItemCode;
        public string Message;
        public long SizeBytes;
        public bool Trial;

        public bool Available
        {
            get { return Stream != null && !string.IsNullOrEmpty(Stream.Url); }
        }
    }

    /// <summary>
    /// One QR poll response: the raw upstream code (800/801/802/803, 8821 risk control, -1 when unparseable),
    /// whether the caller may keep polling (Retryable) and a scrubbed body excerpt for unmapped codes.
    /// </summary>
    public sealed class NetEaseQrPollResult
    {
        public int Code;
        public string Message;

        /// <summary>
        /// True only for 8821. NetEase risk control rejected this poll without spending the ticket, so the
        /// caller may keep the dialog open and poll the same key again; 800/803 end the handshake and every
        /// other code is treated as non-retryable until it is mapped.
        /// </summary>
        public bool Retryable;

        /// <summary>
        /// First 200 characters of the response body with credential-bearing fields scrubbed. Set on every
        /// poll, logged only for unmapped codes so LogOutput.log answers "what did the service actually say".
        /// </summary>
        public string BodyPreview;
    }

    /// <summary>
    /// NetEase Cloud Music weapi business endpoints, field-for-field against Java MuNeteaseApi
    /// (endpoint, parameter names, cookie semantics, quality switch).
    /// </summary>
    public sealed class NetEaseApiCore : IDisposable
    {
        public const string BaseUrl = "https://music.163.com";
        public const string SourceId = "netease";

        /// <summary>
        /// NetEase risk-control refusal, not a QR state: the ticket is neither scanned, confirmed nor
        /// expired, so retrying the same key later is legitimate (NeteaseTokenApi.java:100).
        /// </summary>
        public const int RiskControlCode = 8821;

        /// <summary>
        /// eapi "type" of the QR handshake. Fixed at 3: the desktop channel only mints and accepts type=3
        /// unikeys (reference NeteaseClient.cs:1120 / :1134), so NetEaseOptions.LoginQrType stays the weapi knob.
        /// </summary>
        public const int EapiQrType = 3;

        private readonly NetEaseOptions _options;
        private readonly NetEaseHttp _http;
        private readonly NetEaseEapiClient _eapi;
        private string _cookie;
        private bool _disposed;

        public NetEaseApiCore(NetEaseOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _http = new NetEaseHttp(options.UserAgent, options.ConnectTimeoutMs, options.ReadTimeoutMs);
            _cookie = ResolveInitialCookie(options);
            if (options.UseEapiTransport())
            {
                // Lazy by construction: the default weapi path allocates nothing extra and opens no second
                // HttpClient, so its behaviour is bit-for-bit the previous one.
                _eapi = new NetEaseEapiClient(options.CredentialFilePath, options.ConnectTimeoutMs,
                    options.ReadTimeoutMs);
                NetEaseLog.Info("登录传输=eapi（unikey/client-login 走 " + NetEaseEapiClient.BaseUrl + "，type=" +
                                EapiQrType.ToString(CultureInfo.InvariantCulture) + "）");
            }
        }

        /// <summary>Transport actually in use for the QR handshake; the probe prints it as evidence.</summary>
        public string LoginTransport
        {
            get { return _eapi != null ? NetEaseOptions.TransportEapi : NetEaseOptions.TransportWeapi; }
        }

        public string Cookie
        {
            get { return _cookie; }
            set { _cookie = value ?? string.Empty; }
        }

        public void ClearLogin()
        {
            _cookie = string.Empty;
        }

        /// <summary>weapi "type" for both QR calls, from NetEaseOptions.LoginQrType.</summary>
        private string QrType
        {
            get { return _options.LoginQrType.ToString(CultureInfo.InvariantCulture); }
        }

        private static string ResolveInitialCookie(NetEaseOptions options)
        {
            if (!string.IsNullOrEmpty(options.Cookie)) return options.Cookie;
            if (string.IsNullOrEmpty(options.CredentialFilePath)) return string.Empty;
            return NetEaseCredential.Load(options.CredentialFilePath).NeteaseCookie;
        }

        // ---- search -------------------------------------------------------

        /// <summary>
        /// Cloud search (Java endpoint) with a logged fallback: /weapi/cloudsearch/get/web answers
        /// {"code":50000005} to anonymous callers on some networks, while /weapi/search/get still returns
        /// result.songs. The fallback is only taken when the primary has no songs array at all, so a genuine
        /// empty result never costs a second request.
        /// </summary>
        public async Task<IReadOnlyList<Track>> SearchAsync(string keyword, int limit, int offset,
            CancellationToken ct)
        {
            if (keyword == null) throw new ArgumentNullException(nameof(keyword));
            var parameters = new JObject
            {
                ["s"] = keyword,
                ["type"] = "1",
                ["limit"] = NetEaseOptions.Invariant(limit),
                ["offset"] = NetEaseOptions.Invariant(offset),
                ["total"] = "true",
            };
            JObject data = await WeapiAsync("/weapi/cloudsearch/get/web", parameters, ct).ConfigureAwait(false);
            if (JsonExt.ArrOrNull(JsonExt.ObjOrNull(data, "result"), "songs") != null)
            {
                List<Track> cloud = ParseSearchSongs(data);
                await FillMissingCoversAsync(cloud, ct).ConfigureAwait(false);
                return cloud;
            }
            NetEaseLog.Warn("cloudsearch/get/web 未返回 songs，顶层 code=" +
                            JsonExt.IntOr(data, "code", -1).ToString(CultureInfo.InvariantCulture) +
                            " msg=" + (JsonExt.TextOr(data, "msg", null) ??
                                       JsonExt.TextOr(data, "message", "-")) +
                            "，回退 /weapi/search/get");
            JObject legacy = await WeapiAsync("/weapi/search/get", parameters, ct).ConfigureAwait(false);
            if (JsonExt.ArrOrNull(JsonExt.ObjOrNull(legacy, "result"), "songs") == null)
            {
                NetEaseLog.Warn("/weapi/search/get 同样未返回 songs，顶层 code=" +
                                JsonExt.IntOr(legacy, "code", -1).ToString(CultureInfo.InvariantCulture) +
                                " msg=" + (JsonExt.TextOr(legacy, "msg", null) ??
                                           JsonExt.TextOr(legacy, "message", "-")));
                return new List<Track>();
            }
            List<Track> results = ParseSearchSongs(legacy);
            await FillMissingCoversAsync(results, ct).ConfigureAwait(false);
            return results;
        }

        /// <summary>
        /// /weapi/search/get carries album.picId but no picUrl, so those rows would show an empty cover.
        /// One detail request per result page fills them; anything still without a cover keeps the plate.
        /// </summary>
        private async Task FillMissingCoversAsync(List<Track> tracks, CancellationToken ct)
        {
            if (tracks == null) return;

            var ids = new JArray();
            var payload = new JArray();
            int missing = 0;
            foreach (Track track in tracks)
            {
                if (track == null || !string.IsNullOrEmpty(track.CoverUrl)) continue;

                long id;
                if (!long.TryParse(track.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) continue;
                if (id <= 0L) continue;

                ids.Add(id);
                var entry = new JObject { ["id"] = id };
                payload.Add(entry);
                missing++;
                if (missing >= 20) break;
            }

            if (missing == 0) return;

            try
            {
                var detailParameters = new JObject
                {
                    ["ids"] = ids.ToString(Formatting.None),
                    ["c"] = payload.ToString(Formatting.None),
                };
                JObject detail = await WeapiAsync("/weapi/v3/song/detail", detailParameters, ct)
                    .ConfigureAwait(false);
                JArray songs = JsonExt.ArrOrNull(detail, "songs");
                if (songs == null) return;

                var covers = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (JToken token in songs)
                {
                    var song = token as JObject;
                    if (song == null) continue;
                    JObject album = JsonExt.ObjOrNull(song, "al") ?? JsonExt.ObjOrNull(song, "album");
                    string cover = album == null ? null : JsonExt.TextOr(album, "picUrl", null);
                    if (string.IsNullOrEmpty(cover)) continue;
                    covers[JsonExt.TextOr(song, "id", string.Empty)] = cover;
                }

                foreach (Track track in tracks)
                {
                    if (track == null || !string.IsNullOrEmpty(track.CoverUrl)) continue;
                    string cover;
                    if (covers.TryGetValue(track.Id ?? string.Empty, out cover)) track.CoverUrl = cover;
                }
            }
            catch (Exception e)
            {
                NetEaseLog.Warn("封面补全失败（不影响播放）:: " + e.Message);
            }
        }

        private static List<Track> ParseSearchSongs(JObject data)
        {
            JArray songs = JsonExt.ArrOrNull(JsonExt.ObjOrNull(data, "result"), "songs");
            var tracks = new List<Track>();
            if (songs == null) return tracks;
            foreach (JToken token in songs)
            {
                var song = token as JObject;
                if (song == null) continue;
                try
                {
                    tracks.Add(ParseTrack(song));
                }
                catch (Exception ex)
                {
                    NetEaseLog.Warn("跳过无法解析的搜索结果 id=" + JsonExt.TextOr(song, "id", "?") +
                                    " :: " + ex.Message);
                }
            }
            return tracks;
        }

        // ---- stream url ---------------------------------------------------

        public async Task<NetEaseSongUrlResult> GetSongUrlAsync(Track track, NetEaseQuality quality,
            CancellationToken ct)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            string level = NetEaseOptions.LevelOf(quality);
            var parameters = new JObject
            {
                ["ids"] = "[" + track.Id + "]",
                ["level"] = level,
                ["encodeType"] = "flac",
            };
            JObject data = await WeapiAsync("/weapi/song/enhance/player/url/v1", parameters, ct)
                .ConfigureAwait(false);
            var outcome = new NetEaseSongUrlResult
            {
                TopCode = JsonExt.IntOr(data, "code", -1),
                Message = JsonExt.TextOr(data, "msg", null) ?? JsonExt.TextOr(data, "message", null),
            };
            JArray items = JsonExt.ArrOrNull(data, "data");
            if (items == null || items.Count == 0)
            {
                if (outcome.Message == null) outcome.Message = "响应无 data 数组";
                return outcome;
            }
            var item = items[0] as JObject;
            if (item == null)
            {
                outcome.Message = "data[0] 不是对象";
                return outcome;
            }
            outcome.ItemCode = JsonExt.IntOr(item, "code", -1);
            string url = JsonExt.TextOr(item, "url", null);
            if (string.IsNullOrEmpty(url))
            {
                if (outcome.Message == null) outcome.Message = "上游未返回 url";
                return outcome;
            }
            string type = JsonExt.TextOr(item, "type", string.Empty);
            long size = JsonExt.LongOr(item, "size", 0L);
            long bitrate = JsonExt.LongOr(item, "br", 0L);
            JObject trial = JsonExt.ObjOrNull(item, "freeTrialInfo");
            outcome.SizeBytes = size;
            outcome.Trial = trial != null;
            if (outcome.Trial)
            {
                NetEaseLog.Warn("试听片段 id=" + track.Id + " start=" +
                                JsonExt.LongOr(trial, "start", 0L).ToString(CultureInfo.InvariantCulture) +
                                " end=" + JsonExt.LongOr(trial, "end", 0L).ToString(CultureInfo.InvariantCulture));
            }
            outcome.Stream = new StreamUrl
            {
                Url = url,
                Format = string.IsNullOrEmpty(type) ? string.Empty : type.Trim().ToLowerInvariant(),
                Quality = level,
                BitrateKbps = bitrate > 0 ? bitrate / 1000L : 0L,
            };
            return outcome;
        }

        // ---- lyrics -------------------------------------------------------

        /// <summary>LRC text, or null when the endpoint has no lyric body for this id.</summary>
        public async Task<string> GetLyricAsync(string songId, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(songId)) throw new ArgumentException("songId is required", nameof(songId));
            var parameters = new JObject
            {
                ["id"] = songId,
                ["lv"] = "-1",
                ["kv"] = "-1",
                ["tv"] = "-1",
                ["yv"] = "-1",
            };
            JObject data = await WeapiAsync("/weapi/song/lyric", parameters, ct).ConfigureAwait(false);
            JObject lrc = JsonExt.ObjOrNull(data, "lrc");
            string text = lrc == null ? null : JsonExt.TextOr(lrc, "lyric", null);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return text;
        }

        // ---- qr login -----------------------------------------------------

        public async Task<string> CreateQrKeyAsync(CancellationToken ct)
        {
            if (_eapi != null) return await CreateEapiQrKeyAsync(ct).ConfigureAwait(false);
            var parameters = new JObject { ["type"] = QrType };
            JObject data = await WeapiAsync("/weapi/login/qrcode/unikey", parameters, ct).ConfigureAwait(false);
            string unikey = JsonExt.TextOr(data, "unikey", null);
            if (string.IsNullOrEmpty(unikey))
            {
                throw new NetEaseApiException("网易云：获取 unikey 失败，code=" +
                                              JsonExt.IntOr(data, "code", -1).ToString(CultureInfo.InvariantCulture) +
                                              " msg=" + (JsonExt.TextOr(data, "msg", null) ??
                                                         JsonExt.TextOr(data, "message", "-")));
            }
            return unikey;
        }

        /// <summary>
        /// Raw QR poll. Codes follow Java QrLoginState: 801 WAITING, 802 SCANNED, 803 CONFIRMED,
        /// 800 EXPIRED, anything else ERROR (-1 included). 8821 is not a state of that machine: it is
        /// NetEase risk control refusing the request (see NeteaseTokenApi.java:100), so it is reported as a
        /// retryable error rather than an unknown one.
        /// </summary>
        public async Task<NetEaseQrPollResult> PollQrAsync(string key, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("key is required", nameof(key));
            if (_eapi != null) return await PollEapiQrAsync(key, ct).ConfigureAwait(false);
            var parameters = new JObject
            {
                ["key"] = key,
                // Same options value as CreateQrKeyAsync: a unikey minted for one channel is rejected by
                // the other, so the two calls must never disagree.
                ["type"] = QrType,
            };
            NetEaseHttpResponse response = await PostWeapiAsync("/weapi/login/qrcode/client/login", parameters, ct)
                .ConfigureAwait(false);
            var outcome = new NetEaseQrPollResult { Code = -1, Message = "响应无法解析" };
            if (response.Status != 200)
            {
                NetEaseLog.Warn("二维码轮询 HTTP " + response.Status.ToString(CultureInfo.InvariantCulture));
            }
            try
            {
                JObject json = JObject.Parse(response.Body);
                outcome.Code = JsonExt.IntOr(json, "code", -1);
                outcome.Message = JsonExt.TextOr(json, "message", null) ?? JsonExt.TextOr(json, "msg", null);
            }
            catch (Exception ex)
            {
                outcome.Message = "响应无法解析: " + SafePreview(response.Body);
                NetEaseLog.Warn("二维码轮询响应解析失败 :: " + ex.Message);
            }
            outcome.BodyPreview = SafePreview(response.Body);
            // 8821 is the only code whose ticket survives: risk control dropped the request, it did not
            // consume the unikey, so a later poll of the same key can still succeed.
            outcome.Retryable = outcome.Code == RiskControlCode;
            // No cookie merge here any more: PostWeapiAsync harvests Set-Cookie for every response, so the
            // session cookies from unikey/801/802 reach the jar without a 803 special case.
            return outcome;
        }

        /// <summary>
        /// Asks /weapi/w/nuser/account/get who the current cookie belongs to. Never throws: a network or
        /// shape failure is reported inside the result because the caller is a UI panel that only reads it.
        /// account.id > 0 is the only "accepted by the server" signal; the code field alone is not enough
        /// (a 301/250 with a null account means "this cookie is not logged in").
        /// </summary>
        public async Task<AccountCheck> GetAccountAsync(CancellationToken ct)
        {
            var check = new AccountCheck { Nickname = string.Empty, Message = string.Empty };
            try
            {
                JObject data = await WeapiAsync("/weapi/w/nuser/account/get", new JObject(), ct)
                    .ConfigureAwait(false);
                int code = JsonExt.IntOr(data, "code", -1);
                JObject account = JsonExt.ObjOrNull(data, "account");
                long userId = account == null ? 0L : JsonExt.LongOr(account, "id", 0L);
                JObject profile = JsonExt.ObjOrNull(data, "profile");
                string nickname = profile == null ? null : JsonExt.TextOr(profile, "nickname", null);
                check.Nickname = nickname ?? string.Empty;
                if (userId > 0L)
                {
                    check.LoggedIn = true;
                    check.UserId = userId;
                    check.Message = "已登录：" + (string.IsNullOrEmpty(nickname)
                        ? NetEaseOptions.Invariant(userId)
                        : nickname);
                }
                else
                {
                    check.Message = "未登录，cookie 无效或已过期（code=" +
                                    code.ToString(CultureInfo.InvariantCulture) + "）";
                    NetEaseLog.Warn("账号自检：未登录 code=" + code.ToString(CultureInfo.InvariantCulture) +
                                    (account == null ? " account=null" : " id=" +
                                     userId.ToString(CultureInfo.InvariantCulture)));
                }
                return check;
            }
            catch (Exception ex)
            {
                check.LoggedIn = false;
                check.UserId = 0L;
                check.Message = "账号自检失败：" + ex.GetType().Name + ": " + ex.Message;
                NetEaseLog.Warn(check.Message);
                return check;
            }
        }

        /// <summary>Best-effort nickname for the logged-in account; null when unavailable.</summary>
        public async Task<string> GetAccountNicknameAsync(CancellationToken ct)
        {
            AccountCheck check = await GetAccountAsync(ct).ConfigureAwait(false);
            return string.IsNullOrEmpty(check.Nickname) ? null : check.Nickname;
        }

        // ---- eapi qr login -------------------------------------------------

        /// <summary>
        /// eapi unikey. Same JObject-shaped result contract as the weapi branch: a missing unikey with the
        /// upstream code/message is an exception, an accepted one is the key string.
        /// </summary>
        private async Task<string> CreateEapiQrKeyAsync(CancellationToken ct)
        {
            EapiReply reply = await EapiCallAsync("/api/login/qrcode/unikey", EapiQrParams(), ct)
                .ConfigureAwait(false);
            string unikey = JsonExt.TextOr(reply.Json, "unikey", null);
            if (string.IsNullOrEmpty(unikey))
            {
                throw new NetEaseApiException("网易云(eapi)：获取 unikey 失败，code=" +
                                              JsonExt.IntOr(reply.Json, "code", -1)
                                                  .ToString(CultureInfo.InvariantCulture) +
                                              " msg=" + (JsonExt.TextOr(reply.Json, "msg", null) ??
                                                         JsonExt.TextOr(reply.Json, "message", "-")));
            }
            NetEaseLog.Info("eapi unikey 已获取，长度=" + unikey.Length.ToString(CultureInfo.InvariantCulture));
            return unikey;
        }

        /// <summary>
        /// eapi poll. Code mapping is shared with the weapi branch (800/801/802/803 + 8821 retryable); the only
        /// eapi-specific step is merging the "cookie" field of an 803 answer into the stored jar, because the
        /// desktop channel hands the session back inside the body.
        /// </summary>
        private async Task<NetEaseQrPollResult> PollEapiQrAsync(string key, CancellationToken ct)
        {
            Dictionary<string, string> parameters = EapiQrParams();
            parameters["key"] = key;
            var outcome = new NetEaseQrPollResult { Code = -1, Message = "响应无法解析" };
            EapiReply reply;
            try
            {
                reply = await EapiCallAsync("/api/login/qrcode/client/login", parameters, ct).ConfigureAwait(false);
            }
            catch (NetEaseApiException ex)
            {
                // Contract parity with the weapi poll: an unreadable answer is a Failed round carrying the
                // reason, never an exception thrown at the login dialog.
                outcome.Message = ex.Message;
                outcome.BodyPreview = ex.Message;
                NetEaseLog.Warn("eapi 二维码轮询失败 :: " + ex.Message);
                return outcome;
            }
            outcome.Code = JsonExt.IntOr(reply.Json, "code", -1);
            outcome.Message = JsonExt.TextOr(reply.Json, "message", null) ?? JsonExt.TextOr(reply.Json, "msg", null);
            outcome.BodyPreview = reply.BodyPreview;
            outcome.Retryable = outcome.Code == RiskControlCode;
            if (outcome.Code == 803) MergeEapiLoginCookie(reply.Json);
            return outcome;
        }

        private static Dictionary<string, string> EapiQrParams()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "type", EapiQrType.ToString(CultureInfo.InvariantCulture) },
            };
        }

        /// <summary>
        /// 803 carries the new session twice - as Set-Cookie (already harvested in EapiCallAsync) and as a
        /// "cookie" string or string array in the body. Merge the body copy as well, so the credential the host
        /// persists is the one the desktop channel just issued.
        /// </summary>
        private void MergeEapiLoginCookie(JObject json)
        {
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            AddCookiePairs(JsonExt.TextOr(json, "cookie", null), merged);
            JArray array = JsonExt.ArrOrNull(json, "cookie");
            if (array != null)
            {
                foreach (JToken token in array)
                {
                    if (token == null || token.Type == JTokenType.Null) continue;
                    AddCookiePairs(token.Type == JTokenType.String ? (string)token : token.ToString(), merged);
                }
            }
            if (merged.Count == 0) return;
            CaptureCookies(merged);
        }

        private static void AddCookiePairs(string text, Dictionary<string, string> into)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var entry in NetEaseEapiClient.ParseCookieString(text))
            {
                if (!string.IsNullOrEmpty(entry.Value)) into[entry.Key] = entry.Value;
            }
        }

        // ---- weapi kernel -------------------------------------------------

        public async Task<JObject> WeapiAsync(string path, JObject parameters, CancellationToken ct)
        {
            NetEaseHttpResponse response = await PostWeapiAsync(path, parameters, ct).ConfigureAwait(false);
            if (response.Status != 200)
            {
                NetEaseLog.Warn(path + " 返回 HTTP " + response.Status.ToString(CultureInfo.InvariantCulture));
            }
            try
            {
                return JObject.Parse(response.Body);
            }
            catch (Exception ex)
            {
                throw new NetEaseApiException("网易云：响应解析失败 (" + path + ")，HTTP " +
                                              response.Status.ToString(CultureInfo.InvariantCulture) +
                                              "，正文前 200 字：" + Preview(response.Body), ex);
            }
        }

        /// <summary>
        /// The one funnel every weapi request goes through. It also harvests Set-Cookie, which the Java
        /// mirror does not do at all (NeteaseTokenApi.java round-trips a caller-supplied token, so it has no
        /// session to continue) - that harvest is a deliberate port addition. The previous revision merged
        /// the jar only when the QR poll answered 803, which threw away the session cookies handed out by
        /// /login/qrcode/unikey and by each 801/802 poll; the confirm POST could then look like a different
        /// session than the scan. Merge on every response instead, with CaptureCookies' rules unchanged.
        /// </summary>
        private async Task<NetEaseHttpResponse> PostWeapiAsync(string path, JObject parameters,
            CancellationToken ct)
        {
            string json = parameters == null ? "{}" : parameters.ToString(Formatting.None);
            WeapiPayload encrypted = WeapiCrypto.Encrypt(json);
            var form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "params", encrypted.Params },
                { "encSecKey", encrypted.EncSecKey },
            };
            NetEaseHttpResponse response = await _http
                .PostFormAsync(BaseUrl + path, form, BaseHeaders(), BuildCookies(_cookie), ct)
                .ConfigureAwait(false);
            if (response.SetCookies != null && response.SetCookies.Count > 0)
            {
                CaptureCookies(response.SetCookies);
            }
            return response;
        }

        /// <summary>
        /// The single eapi request funnel: seal, POST the one "params" field, harvest Set-Cookie, parse. The
        /// -460 risk-control code is reported, not thrown, so the poll mapping (Failed, non-retryable) stays
        /// the one place that decides what a caller sees.
        /// </summary>
        private async Task<EapiReply> EapiCallAsync(string apiPath, IDictionary<string, string> data,
            CancellationToken ct)
        {
            NetEaseHttpResponse response = await _eapi.CallAsync(apiPath, data, _cookie, ct).ConfigureAwait(false);
            if (response.SetCookies != null && response.SetCookies.Count > 0)
            {
                CaptureCookies(response.SetCookies);
            }
            var reply = new EapiReply { BodyPreview = NetEaseEapiClient.SafePreview(response.Body) };
            if (response.Status != 200)
            {
                NetEaseLog.Warn("eapi " + apiPath + " 返回 HTTP " +
                                response.Status.ToString(CultureInfo.InvariantCulture));
            }
            if (string.IsNullOrEmpty(response.Body))
            {
                throw new NetEaseApiException("网易云(eapi)：响应为空 (" + apiPath + ")，HTTP " +
                                              response.Status.ToString(CultureInfo.InvariantCulture));
            }
            try
            {
                reply.Json = JObject.Parse(response.Body);
            }
            catch (Exception ex)
            {
                throw new NetEaseApiException("网易云(eapi)：响应解析失败 (" + apiPath + ")，HTTP " +
                                              response.Status.ToString(CultureInfo.InvariantCulture) +
                                              "，正文前 200 字：" + reply.BodyPreview, ex);
            }
            if (JsonExt.IntOr(reply.Json, "code", 200) == -460)
            {
                NetEaseLog.Warn("eapi " + apiPath + " 触发风控 -460");
            }
            return reply;
        }

        private sealed class EapiReply
        {
            public JObject Json;
            public string BodyPreview;
        }

        private static Dictionary<string, string> BaseHeaders()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "Referer", BaseUrl },
                { "Origin", BaseUrl },
            };
        }

        /// <summary>Java buildCookies: os=pc + appver=8.9.70 merged under the caller cookie string.</summary>
        private static Dictionary<string, string> BuildCookies(string cookieString)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "os", "pc" },
                { "appver", "8.9.70" },
            };
            if (string.IsNullOrEmpty(cookieString)) return map;
            foreach (string part in cookieString.Split(new[] { ';' }, StringSplitOptions.None))
            {
                int eq = part.IndexOf('=');
                string name = (eq < 0 ? part : part.Substring(0, eq)).Trim();
                string value = eq < 0 ? string.Empty : part.Substring(eq + 1).Trim();
                if (name.Length > 0) map[name] = value;
            }
            return map;
        }

        /// <summary>
        /// Java captureCookies: merge Set-Cookie into the stored cookie, dropping the synthetic os/appver
        /// pair so the stored jar only ever holds server-issued fields (NMTID, __csrf, MUSIC_U, ...).
        /// </summary>
        private void CaptureCookies(Dictionary<string, string> setCookies)
        {
            if (setCookies == null || setCookies.Count == 0) return;
            Dictionary<string, string> merged = BuildCookies(_cookie);
            merged.Remove("os");
            merged.Remove("appver");
            int changed = 0;
            foreach (var entry in setCookies)
            {
                string previous;
                if (!merged.TryGetValue(entry.Key, out previous) || previous != entry.Value)
                {
                    changed++;
                }
                merged[entry.Key] = entry.Value;
            }
            _cookie = NetEaseHttp.Join(merged, "; ");
            // Every weapi response runs this merge now, so stay silent unless the jar moved; otherwise one
            // anonymous search would repeat the same line several times per request.
            if (changed > 0)
            {
                NetEaseLog.Info("已捕获会话 cookie，变更字段=" +
                                changed.ToString(CultureInfo.InvariantCulture) +
                                " 总字段数=" + merged.Count.ToString(CultureInfo.InvariantCulture));
            }
        }

        // ---- parsing ------------------------------------------------------

        public static Track ParseTrack(JObject song)
        {
            if (song == null) throw new ArgumentNullException(nameof(song));
            JArray artists = JsonExt.ArrOrNull(song, "ar");
            if (artists == null) artists = JsonExt.ArrOrNull(song, "artists");
            var singers = new StringBuilder();
            if (artists != null)
            {
                foreach (JToken token in artists)
                {
                    var artist = token as JObject;
                    if (artist == null) continue;
                    string name = JsonExt.TextOr(artist, "name", null);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (singers.Length > 0) singers.Append(" / ");
                    singers.Append(name);
                }
            }
            JObject album = JsonExt.ObjOrNull(song, "al");
            if (album == null) album = JsonExt.ObjOrNull(song, "album");
            JToken durationToken = song["dt"] ?? song["duration"];
            long duration = 0L;
            if (durationToken != null && durationToken.Type != JTokenType.Null)
            {
                long.TryParse(durationToken.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out duration);
            }
            string cover = album == null ? null : JsonExt.TextOr(album, "picUrl", null);
            return new Track
            {
                SourceId = SourceId,
                Id = JsonExt.TextOr(song, "id", string.Empty),
                Title = JsonExt.TextOr(song, "name", string.Empty),
                Artists = singers.ToString(),
                Album = album == null ? string.Empty : JsonExt.TextOr(album, "name", string.Empty),
                CoverUrl = cover,
                DurationMs = duration,
            };
        }

        private static string Preview(string body)
        {
            if (string.IsNullOrEmpty(body)) return "<empty>";
            string flat = body.Replace((char)10, ' ').Replace((char)13, ' ');
            return flat.Length <= 200 ? flat : flat.Substring(0, 200);
        }

        /// <summary>
        /// Names whose value must never reach a log line: the weapi payload pair and the session cookies.
        /// Both a form separator ('=') and a JSON one (':') are honoured, since a diagnostic body can be
        /// either shape.
        /// </summary>
        private static readonly string[] SecretKeys =
        {
            "params", "encSecKey", "Cookie", "cookie", "MUSIC_U", "MUSIC_A", "__csrf", "NMTID",
        };

        /// <summary>Loggable body excerpt: Preview() with every credential-bearing value redacted.</summary>
        private static string SafePreview(string body)
        {
            if (string.IsNullOrEmpty(body)) return "<empty>";
            string flat = body.Replace((char)10, ' ').Replace((char)13, ' ');
            for (int i = 0; i < SecretKeys.Length; i++)
            {
                flat = RedactValue(flat, SecretKeys[i]);
            }
            return flat.Length <= 200 ? flat : flat.Substring(0, 200);
        }

        private static string RedactValue(string text, string key)
        {
            const string Replacement = "<redacted>";
            int from = 0;
            while (true)
            {
                int at = text.IndexOf(key, from, StringComparison.Ordinal);
                if (at < 0) return text;
                int sep = at + key.Length;
                // JSON keeps a quote between the name and its separator ("params":"..."), form encoding
                // does not (params=...) - both shapes must reach the value below.
                if (sep < text.Length && text[sep] == '"') sep++;
                if (sep >= text.Length || (text[sep] != '=' && text[sep] != ':'))
                {
                    from = sep;
                    continue;
                }
                int start = sep + 1;
                int end = start;
                if (end < text.Length && text[end] == '"')
                {
                    // Quoted JSON value: run to the closing quote and consume it, so the secret itself and
                    // the quotes around it both disappear.
                    end++;
                    while (end < text.Length && text[end] != '"') end++;
                    if (end < text.Length) end++;
                }
                else
                {
                    while (end < text.Length && text[end] != '&' && text[end] != ';' && text[end] != '"' &&
                           text[end] != ' ')
                    {
                        end++;
                    }
                }
                text = text.Substring(0, start) + Replacement + text.Substring(end);
                from = start + Replacement.Length;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _http.Dispose();
            if (_eapi != null) _eapi.Dispose();
        }
    }
}
