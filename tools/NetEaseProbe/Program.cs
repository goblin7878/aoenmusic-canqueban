using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.Core.Sources;

namespace Muonium.Peak.Tools.NetEaseProbe
{
    /// <summary>
    /// Standalone NetEase probe: search / url / qr against the real service, no game launch.
    /// Exit code 0 = the command did what it promised, 1 = the service said no (see stderr), 2 = bad usage.
    /// </summary>
    internal static class Program
    {
        private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

        private static int Main(string[] args)
        {
            // Always: the evidence for these commands is Chinese playlist/track names, and a redirected
            // Windows console would otherwise encode them with the OEM code page.
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            catch (Exception)
            {
                // No console to configure (CI pipe): the default encoding still writes the ASCII parts.
            }
            if (args.Length == 0)
            {
                Usage();
                return 2;
            }

            string verb = args[0].ToLowerInvariant();
            var positional = new List<string>();
            var settings = new ProbeSettings();
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.StartsWith("--auth=", StringComparison.Ordinal))
                {
                    settings.CredentialPath = arg.Substring("--auth=".Length);
                }
                else if (arg.StartsWith("--cookie=", StringComparison.Ordinal))
                {
                    settings.Cookie = arg.Substring("--cookie=".Length);
                }
                else if (arg.StartsWith("--quality=", StringComparison.Ordinal))
                {
                    settings.Quality = ParseQuality(arg.Substring("--quality=".Length));
                }
                else if (arg == "--qrtype")
                {
                    if (i + 1 >= args.Length) return MissingQrType();
                    string raw = args[++i];
                    int qrType;
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out qrType))
                    {
                        return MissingQrType();
                    }
                    settings.LoginQrType = qrType;
                }
                else if (arg.StartsWith("--qrtype=", StringComparison.Ordinal))
                {
                    string raw = arg.Substring("--qrtype=".Length);
                    int qrType;
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out qrType))
                    {
                        return MissingQrType();
                    }
                    settings.LoginQrType = qrType;
                }
                else if (arg.StartsWith("--transport=", StringComparison.Ordinal))
                {
                    string raw = arg.Substring("--transport=".Length);
                    if (!settings.SetTransport(raw))
                    {
                        Console.Error.WriteLine("--transport 只接受 weapi 或 eapi，收到: " + raw);
                        return 2;
                    }
                }
                else if (arg == "--transport")
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--transport 需要 weapi 或 eapi");
                        return 2;
                    }
                    string raw = args[++i];
                    if (!settings.SetTransport(raw))
                    {
                        Console.Error.WriteLine("--transport 只接受 weapi 或 eapi，收到: " + raw);
                        return 2;
                    }
                }
                else if (arg.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("未知选项: " + arg);
                    return 2;
                }
                else
                {
                    positional.Add(arg);
                }
            }

            try
            {
                switch (verb)
                {
                    case "search":
                        if (positional.Count == 0)
                        {
                            Usage();
                            return 2;
                        }
                        return SearchCommand(settings, string.Join(" ", positional));
                    case "url":
                        if (positional.Count == 0)
                        {
                            Usage();
                            return 2;
                        }
                        return UrlCommand(settings, positional[0]);
                    case "qr":
                        return QrCommand(settings);
                    case "qrpoll":
                        return QrPollCommand(settings, positional);
                    case "account":
                        return AccountCommand(settings);
                    case "playlists":
                        return PlaylistsCommand(settings);
                    case "playlist":
                        if (positional.Count == 0)
                        {
                            Usage();
                            return 2;
                        }
                        return PlaylistCommand(settings, positional[0]);
                    case "daily":
                        return DailyCommand(settings);
                    case "raw":
                        return RawCommand(settings, positional);
                    case "crypto":
                        return CryptoCommand(positional);
                    default:
                        Usage();
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("PROBE FAILED: " + ex.GetType().Name + ": " + ex.Message);
                if (ex.InnerException != null)
                {
                    Console.Error.WriteLine("  inner: " + ex.InnerException.GetType().Name + ": " +
                                            ex.InnerException.Message);
                }
                return 1;
            }
        }

        private static int SearchCommand(ProbeSettings settings, string keyword)
        {
            using (var source = new NetEaseSource(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                var tracks = source.SearchAsync(keyword, 10, cts.Token).GetAwaiter().GetResult();
                Console.WriteLine("SEARCH keyword=" + keyword + " hits=" + tracks.Count.ToString(CultureInfo.InvariantCulture));
                int shown = 0;
                foreach (Track track in tracks)
                {
                    if (shown >= 3) break;
                    shown++;
                    Console.WriteLine("  " + shown.ToString(CultureInfo.InvariantCulture) +
                                      ". id=" + track.Id +
                                      " title=" + track.Title +
                                      " artists=" + track.Artists +
                                      " duration=" + FormatDuration(track.DurationMs) +
                                      " (" + track.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms)" +
                                      " album=" + track.Album);
                }
                Console.WriteLine(tracks.Count > 0 ? "RESULT: OK" : "RESULT: EMPTY");
                return tracks.Count > 0 ? 0 : 1;
            }
        }

        private static int UrlCommand(ProbeSettings settings, string songId)
        {
            using (var source = new NetEaseSource(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                var track = new Track
                {
                    SourceId = NetEaseApiCore.SourceId,
                    Id = songId,
                    Title = "(probe)",
                    Artists = "(probe)",
                };
                StreamUrl stream = source.ResolveStreamAsync(track, cts.Token).GetAwaiter().GetResult();
                if (stream == null || string.IsNullOrEmpty(stream.Url))
                {
                    Console.WriteLine("RESOLVE: null - 上游未给直链，原始 code/msg 见 stderr");
                    return 1;
                }
                Console.WriteLine("RESOLVE: url=" + Truncate(stream.Url, 80));
                Console.WriteLine("RESOLVE: format=" + stream.Format + " quality=" + stream.Quality +
                                  " bitrateKbps=" + stream.BitrateKbps.ToString(CultureInfo.InvariantCulture));
                return GetHead(settings, stream.Url, 8192, cts.Token);
            }
        }

        private static int GetHead(ProbeSettings settings, string url, int bytes, CancellationToken ct)
        {
            using (var http = new HttpClient())
            {
                http.Timeout = CommandTimeout;
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.TryAddWithoutValidation("Range", "bytes=0-" +
                        (bytes - 1).ToString(CultureInfo.InvariantCulture));
                    request.Headers.TryAddWithoutValidation("User-Agent", settings.ToOptions().UserAgent);
                    using (HttpResponseMessage response = http
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                        .GetAwaiter().GetResult())
                    {
                        long? length = response.Content.Headers.ContentLength;
                        Console.WriteLine("GET: status=" + (int)response.StatusCode +
                                          " reason=" + (response.ReasonPhrase ?? "-") +
                                          " contentType=" + (response.Content.Headers.ContentType == null
                                              ? "-"
                                              : response.Content.Headers.ContentType.ToString()) +
                                          " contentLength=" + (length.HasValue
                                              ? length.Value.ToString(CultureInfo.InvariantCulture)
                                              : "-"));
                        var buffer = new byte[bytes];
                        int total = 0;
                        using (Stream stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        {
                            int read;
                            while (total < buffer.Length &&
                                   (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
                            {
                                total += read;
                            }
                        }
                        Console.WriteLine("GET: bytesRead=" + total.ToString(CultureInfo.InvariantCulture) +
                                          " headHex=" + Hex(buffer, Math.Min(total, 8)));
                        return total > 0 ? 0 : 1;
                    }
                }
            }
        }

        /// <summary>
        /// account - ask /weapi/w/nuser/account/get who the credential in settings belongs to. This is the
        /// only probe command that proves "the server accepted the cookie", as opposed to "a cookie exists".
        /// Exit 0 = logged in, 1 = not logged in (the message carries the upstream code).
        /// </summary>
        private static int AccountCommand(ProbeSettings settings)
        {
            using (var source = new NetEaseSource(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                AccountCheck check = source.CheckAccountAsync(cts.Token).GetAwaiter().GetResult();
                Console.WriteLine("ACCOUNT LoggedIn=" + (check.LoggedIn ? "true" : "false"));
                Console.WriteLine("ACCOUNT UserId=" + check.UserId.ToString(CultureInfo.InvariantCulture));
                Console.WriteLine("ACCOUNT Nickname=" + (string.IsNullOrEmpty(check.Nickname) ? "-" : check.Nickname));
                Console.WriteLine("ACCOUNT Message=" + (string.IsNullOrEmpty(check.Message) ? "-" : check.Message));
                return check.LoggedIn ? 0 : 1;
            }
        }

        /// <summary>
        /// playlists - the account's library shelf through ILibrarySource: id / name / track count / kind.
        /// kind=liked is 我喜欢的音乐 (specialType 5), created is the account's own, collected is subscribed.
        /// Exit 0 = at least one playlist, 1 = empty (the WARN on stderr names code vs credential vs network).
        /// </summary>
        private static int PlaylistsCommand(ProbeSettings settings)
        {
            using (var source = new NetEaseSource(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                ILibrarySource library = source.Library;
                Console.WriteLine("LIBRARY HasCredential=" + (library.HasCredential ? "true" : "false"));
                var briefs = library.GetPlaylistsAsync(cts.Token).GetAwaiter().GetResult();
                Console.WriteLine("PLAYLISTS count=" + briefs.Count.ToString(CultureInfo.InvariantCulture));
                int shown = 0;
                foreach (PlaylistBrief brief in briefs)
                {
                    shown++;
                    Console.WriteLine("  " + shown.ToString(CultureInfo.InvariantCulture) +
                                      ". id=" + brief.Id +
                                      " tracks=" + brief.TrackCount.ToString(CultureInfo.InvariantCulture) +
                                      " kind=" + (string.IsNullOrEmpty(brief.Kind) ? "-" : brief.Kind) +
                                      " name=" + (string.IsNullOrEmpty(brief.Name) ? "-" : brief.Name));
                }
                Console.WriteLine(briefs.Count > 0 ? "RESULT: OK" : "RESULT: EMPTY (原因见 stderr 的 WARN)");
                return briefs.Count > 0 ? 0 : 1;
            }
        }

        /// <summary>playlist &lt;id&gt; - first 10 tracks of one playlist through the same ILibrarySource.</summary>
        private static int PlaylistCommand(ProbeSettings settings, string playlistId)
        {
            using (var source = new NetEaseSource(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                ILibrarySource library = source.Library;
                Console.WriteLine("LIBRARY HasCredential=" + (library.HasCredential ? "true" : "false"));
                var tracks = library.GetPlaylistTracksAsync(playlistId, cts.Token).GetAwaiter().GetResult();
                Console.WriteLine("PLAYLIST id=" + playlistId +
                                  " tracks=" + tracks.Count.ToString(CultureInfo.InvariantCulture));
                PrintTracks(tracks, 10);
                Console.WriteLine(tracks.Count > 0 ? "RESULT: OK" : "RESULT: EMPTY (原因见 stderr 的 WARN)");
                return tracks.Count > 0 ? 0 : 1;
            }
        }

        /// <summary>daily - first 10 songs of /weapi/v3/discovery/recommend/songs.</summary>
        private static int DailyCommand(ProbeSettings settings)
        {
            using (var source = new NetEaseSource(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                ILibrarySource library = source.Library;
                Console.WriteLine("LIBRARY HasCredential=" + (library.HasCredential ? "true" : "false"));
                var tracks = library.GetDailyRecommendAsync(cts.Token).GetAwaiter().GetResult();
                Console.WriteLine("DAILY tracks=" + tracks.Count.ToString(CultureInfo.InvariantCulture));
                PrintTracks(tracks, 10);
                Console.WriteLine(tracks.Count > 0 ? "RESULT: OK" : "RESULT: EMPTY (原因见 stderr 的 WARN)");
                return tracks.Count > 0 ? 0 : 1;
            }
        }

        private static void PrintTracks(IReadOnlyList<Track> tracks, int max)
        {
            int shown = 0;
            foreach (Track track in tracks)
            {
                if (shown >= max) break;
                shown++;
                Console.WriteLine("  " + shown.ToString(CultureInfo.InvariantCulture) +
                                  ". id=" + track.Id +
                                  " title=" + track.Title +
                                  " artists=" + track.Artists +
                                  " album=" + (string.IsNullOrEmpty(track.Album) ? "-" : track.Album) +
                                  " duration=" + FormatDuration(track.DurationMs));
            }
        }

        private static int MissingQrType()
        {
            Console.Error.WriteLine("--qrtype 需要一个整数，例如 --qrtype 3");
            return 2;
        }

        private static int QrCommand(ProbeSettings settings)
        {
            using (var login = new NetEaseQrLogin(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                Console.WriteLine("QR: transport=" + login.Api.LoginTransport);
                QrTicket ticket = login.RequestQrAsync(cts.Token).GetAwaiter().GetResult();
                string path = Path.Combine(AppContext.BaseDirectory, "netease-qr.png");
                File.WriteAllBytes(path, ticket.PngBytes);
                Console.WriteLine("QR: key=" + ticket.Key);
                Console.WriteLine("QR: contentUrl=" + ticket.ContentUrl);
                Console.WriteLine("QR: png=" + Path.GetFullPath(path) +
                                  " bytes=" + ticket.PngBytes.Length.ToString(CultureInfo.InvariantCulture));
                QrPoll poll = login.PollQrAsync(ticket, cts.Token).GetAwaiter().GetResult();
                Console.WriteLine("POLL: kind=" + poll.Kind + " message=" + (poll.Message ?? "-") +
                                  " displayName=" + (poll.DisplayName ?? "-"));
                if (poll.Kind == QrPollKind.Authorized)
                {
                    Console.WriteLine("POLL: credentialJson=" + poll.CredentialJson);
                }
                return 0;
            }
        }

        /// <summary>
        /// qrpoll &lt;unikey&gt; [n] - poll one key n times (default 3, 2s apart) through the same mapping the
        /// game uses, printing code/Retryable/文案 per round. Lets one run capture the whole "after scanning"
        /// sequence: 801 801 ... then 802, and 8821 when risk control fires.
        /// </summary>
        private static int QrPollCommand(ProbeSettings settings, List<string> positional)
        {
            if (positional.Count == 0)
            {
                Usage();
                return 2;
            }
            string key = positional[0];
            int times = 3;
            if (positional.Count > 1 && !int.TryParse(positional[1], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out times))
            {
                Console.Error.WriteLine("qrpoll: 次数不是整数: " + positional[1]);
                return 2;
            }
            if (times < 1)
            {
                Console.Error.WriteLine("qrpoll: 次数至少 1");
                return 2;
            }
            if (times > 30) times = 30;

            using (var api = new NetEaseApiCore(settings.ToOptions()))
            using (var login = new NetEaseQrLogin(api))
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20 + times * 10)))
            {
                var ticket = new QrTicket
                {
                    Key = key,
                    ContentUrl = NetEaseQrLogin.LoginUrlPrefix + key,
                };
                Console.WriteLine("QRPOLL key=" + key + " times=" + times +
                                  " transport=" + api.LoginTransport +
                                  " interval=" + PollInterval.TotalSeconds.ToString(CultureInfo.InvariantCulture) + "s");
                int retryable = 0;
                for (int i = 1; i <= times; i++)
                {
                    QrPoll poll = login.PollQrAsync(ticket, cts.Token).GetAwaiter().GetResult();
                    NetEaseQrPollResult raw = login.LastPoll;
                    if (poll.Retryable) retryable++;
                    Console.WriteLine("  #" + i.ToString(CultureInfo.InvariantCulture) +
                                      " code=" + (raw == null
                                          ? "-"
                                          : raw.Code.ToString(CultureInfo.InvariantCulture)) +
                                      " retryable=" + (poll.Retryable ? "true" : "false") +
                                      " kind=" + poll.Kind +
                                      " message=" + (poll.Message ?? "-") +
                                      " displayName=" + (poll.DisplayName ?? "-"));
                    if (poll.Kind == QrPollKind.Authorized || poll.Kind == QrPollKind.Expired) break;
                    if (i < times) Thread.Sleep(PollInterval);
                }
                Console.WriteLine("QRPOLL done retryableRounds=" + retryable.ToString(CultureInfo.InvariantCulture));
                return 0;
            }
        }

        /// <summary>raw &lt;path&gt; [k=v ...] - dump the decoded weapi JSON for one endpoint.</summary>
        private static int RawCommand(ProbeSettings settings, List<string> positional)
        {
            if (positional.Count == 0)
            {
                Usage();
                return 2;
            }
            var parameters = new Newtonsoft.Json.Linq.JObject();
            for (int i = 1; i < positional.Count; i++)
            {
                int eq = positional[i].IndexOf('=');
                if (eq <= 0) continue;
                parameters[positional[i].Substring(0, eq)] = positional[i].Substring(eq + 1);
            }
            using (var api = new NetEaseApiCore(settings.ToOptions()))
            using (var cts = new CancellationTokenSource(CommandTimeout))
            {
                var data = api.WeapiAsync(positional[0], parameters, cts.Token).GetAwaiter().GetResult();
                Console.WriteLine("RAW " + positional[0] + " params=" + parameters.ToString(Newtonsoft.Json.Formatting.None));
                Console.WriteLine(data.ToString(Newtonsoft.Json.Formatting.Indented));
                return 0;
            }
        }

        /// <summary>crypto &lt;json&gt; [secKey16] - print the weapi params/encSecKey for cross-checking.</summary>
        private static int CryptoCommand(List<string> positional)
        {
            if (positional.Count == 0)
            {
                Usage();
                return 2;
            }
            string secKey = positional.Count > 1 ? positional[1] : "abcdefghijklmnop";
            WeapiPayload payload = WeapiCrypto.Encrypt(positional[0], secKey);
            Console.WriteLine("CRYPTO secKey=" + secKey);
            Console.WriteLine("CRYPTO params=" + payload.Params);
            Console.WriteLine("CRYPTO encSecKey=" + payload.EncSecKey);
            return 0;
        }

        private static NetEaseQuality ParseQuality(string value)
        {
            if (string.Equals(value, "standard", StringComparison.OrdinalIgnoreCase))
            {
                return NetEaseQuality.Standard;
            }
            if (string.Equals(value, "high", StringComparison.OrdinalIgnoreCase))
            {
                return NetEaseQuality.High;
            }
            return NetEaseQuality.Lossless;
        }

        private static string FormatDuration(long milliseconds)
        {
            if (milliseconds <= 0) return "00:00";
            long totalSeconds = milliseconds / 1000L;
            long minutes = totalSeconds / 60L;
            long seconds = totalSeconds % 60L;
            return minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                   seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        private static string Hex(byte[] buffer, int count)
        {
            if (count <= 0) return "-";
            var sb = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++)
            {
                sb.Append(buffer[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return "-";
            return value.Length <= max ? value : value.Substring(0, max);
        }

        private static void Usage()
        {
            Console.Error.WriteLine("用法:");
            Console.Error.WriteLine("  search <keyword>   打印前 3 首（id/标题/艺人/时长）");
            Console.Error.WriteLine("  url <songId>       解析直链（前 80 字）并 GET 前 8KB");
            Console.Error.WriteLine("  qr                 生成二维码 PNG 落盘并跑一轮轮询");
            Console.Error.WriteLine("  qrpoll <key> [n]   同一 key 连续轮询 n 次（间隔 2s），打印 code/Retryable/文案");
            Console.Error.WriteLine("  account            用当前 cookie 调 /w/nuser/account/get，打印 LoggedIn/UserId/Nickname/Message");
            Console.Error.WriteLine("  playlists          账号歌单列表（id/名称/曲目数/Kind）");
            Console.Error.WriteLine("  playlist <id>      该歌单前 10 首");
            Console.Error.WriteLine("  daily              每日推荐前 10 首");
            Console.Error.WriteLine("  raw <path> [k=v]   dump 一个 weapi 端点的 JSON 响应");
            Console.Error.WriteLine("  crypto <json> [k]  打印 weapi params/encSecKey（对拍用）");
            Console.Error.WriteLine("  选项: --auth=<music_auth.json> --cookie=<MUSIC_U=...> " +
                                    "--quality=standard|high|lossless --qrtype=<1|3>（qr/qrpoll 的 weapi type，默认 1） " +
                                    "--transport=weapi|eapi（qr/qrpoll 走哪个协议，默认 weapi；eapi 固定 type=3）");
        }

        private sealed class ProbeSettings
        {
            public string CredentialPath = NetEaseOptions.DefaultCredentialPath();
            public string Cookie;
            public NetEaseQuality Quality = NetEaseQuality.Lossless;
            public int LoginQrType = 1;
            public string LoginTransport = NetEaseOptions.TransportWeapi;

            /// <summary>Accepts weapi/eapi (case-insensitive) and nothing else; false means bad usage.</summary>
            public bool SetTransport(string value)
            {
                if (string.Equals(value, NetEaseOptions.TransportWeapi, StringComparison.OrdinalIgnoreCase))
                {
                    LoginTransport = NetEaseOptions.TransportWeapi;
                    return true;
                }
                if (string.Equals(value, NetEaseOptions.TransportEapi, StringComparison.OrdinalIgnoreCase))
                {
                    LoginTransport = NetEaseOptions.TransportEapi;
                    return true;
                }
                return false;
            }

            public NetEaseOptions ToOptions()
            {
                return new NetEaseOptions
                {
                    Quality = Quality,
                    CredentialFilePath = CredentialPath,
                    Cookie = Cookie,
                    LoginQrType = LoginQrType,
                    LoginTransport = LoginTransport,
                };
            }
        }
    }
}
