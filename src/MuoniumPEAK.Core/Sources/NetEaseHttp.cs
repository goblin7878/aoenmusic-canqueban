using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>Transport, protocol or response-shape failure. Never used to hide an unavailable stream.</summary>
    public sealed class NetEaseApiException : Exception
    {
        public NetEaseApiException(string message) : base(message)
        {
        }

        public NetEaseApiException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    public sealed class NetEaseHttpResponse
    {
        public int Status;
        public string Body;
        public byte[] Bytes;
        public readonly Dictionary<string, string> SetCookies = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Header(string name)
        {
            string value;
            return Headers.TryGetValue(name, out value) ? value : null;
        }
    }

    /// <summary>
    /// NetEase transport, mirroring Java MuHttp: form-encoded bodies, the Chinese form-urlencode rules,
    /// explicit cookie string, Set-Cookie harvested for the QR handshake.
    /// </summary>
    public sealed class NetEaseHttp : IDisposable
    {
        private static readonly char[] Allowed =
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.*".ToCharArray();

        private readonly HttpClient _client;
        private readonly string _userAgent;
        private readonly bool _useCookies;
        private int _cookieHeaderLogged;
        private bool _disposed;

        public NetEaseHttp(string userAgent, int connectTimeoutMs, int readTimeoutMs)
        {
            _userAgent = string.IsNullOrEmpty(userAgent) ? NetEaseOptions.DefaultUserAgent : userAgent;
            // UseCookies=false is load-bearing, not a style choice: with the handler owning a cookie
            // container, HttpClientHandler on Unity Mono drops the Cookie header we set by hand
            // (TryAddWithoutValidation at SendAsync), so every authenticated request left as anonymous and
            // account/get answered code=200 on the game side while .NET 10 with the same cookie said
            // LoggedIn=true. The jar stays ours: MergeCookies/BuildCookies strings only.
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            _useCookies = handler.UseCookies;
            int connect = Math.Max(1000, connectTimeoutMs);
            int read = Math.Max(1000, readTimeoutMs);
            _client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds((double)connect + read) };
        }

        public Task<NetEaseHttpResponse> GetAsync(string url, IDictionary<string, string> query,
            IDictionary<string, string> headers, IDictionary<string, string> cookies, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(url)) throw new ArgumentException("url is required", nameof(url));
            string full = query == null || query.Count == 0 ? url : url + "?" + EncodeForm(query);
            return SendAsync(full, HttpMethod.Get, null, null, headers, cookies, ct);
        }

        public Task<NetEaseHttpResponse> PostFormAsync(string url, IDictionary<string, string> form,
            IDictionary<string, string> headers, IDictionary<string, string> cookies, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(url)) throw new ArgumentException("url is required", nameof(url));
            byte[] body = Encoding.UTF8.GetBytes(EncodeForm(form));
            return SendAsync(url, HttpMethod.Post, body, "application/x-www-form-urlencoded", headers, cookies, ct);
        }

        private async Task<NetEaseHttpResponse> SendAsync(string url, HttpMethod method, byte[] body,
            string contentType, IDictionary<string, string> headers, IDictionary<string, string> cookies,
            CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(method, url))
            {
                if (body != null)
                {
                    request.Content = new ByteArrayContent(body);
                    if (contentType != null)
                    {
                        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                    }
                }
                request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                if (headers != null)
                {
                    foreach (var entry in headers)
                    {
                        request.Headers.TryAddWithoutValidation(entry.Key, entry.Value);
                    }
                }
                if (cookies != null && cookies.Count > 0)
                {
                    request.Headers.TryAddWithoutValidation("Cookie", Join(cookies, "; "));
                }
                LogCookieHeaderOnce(request, cookies);

                HttpResponseMessage response;
                try
                {
                    response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new NetEaseApiException("HTTP 请求失败: " + method + " " + url, ex);
                }

                using (response)
                {
                    byte[] bytes = response.Content == null
                        ? new byte[0]
                        : await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    var result = new NetEaseHttpResponse
                    {
                        Status = (int)response.StatusCode,
                        Bytes = bytes,
                        Body = Encoding.UTF8.GetString(bytes),
                    };
                    foreach (var header in response.Headers)
                    {
                        result.Headers[header.Key] = string.Join(", ", header.Value);
                    }
                    if (response.Content != null)
                    {
                        foreach (var header in response.Content.Headers)
                        {
                            result.Headers[header.Key] = string.Join(", ", header.Value);
                        }
                    }
                    CollectSetCookies(response, result);
                    return result;
                }
            }
        }

        /// <summary>
        /// One line on the first request only: how long the Cookie header is and whether it is attached to the
        /// outgoing message. Names and values never reach the log. "attached=true, handlerUseCookies=false" is
        /// the shape that works under Unity Mono; "attached=false" means the request really is anonymous.
        /// </summary>
        private void LogCookieHeaderOnce(HttpRequestMessage request, IDictionary<string, string> cookies)
        {
            if (Interlocked.Exchange(ref _cookieHeaderLogged, 1) != 0) return;
            IEnumerable<string> values;
            bool attached = request.Headers.TryGetValues("Cookie", out values);
            int length = 0;
            int fields = 0;
            if (attached)
            {
                foreach (string value in values)
                {
                    length += value == null ? 0 : value.Length;
                }
            }
            if (cookies != null) fields = cookies.Count;
            NetEaseLog.Info("Cookie 头诊断（首次请求）: offered=" + (cookies != null && cookies.Count > 0 ? "true" : "false") +
                            " attached=" + (attached ? "true" : "false") +
                            " length=" + length.ToString(CultureInfo.InvariantCulture) +
                            " fields=" + fields.ToString(CultureInfo.InvariantCulture) +
                            " handlerUseCookies=" + (_useCookies ? "true" : "false"));
        }

        private static void CollectSetCookies(HttpResponseMessage response, NetEaseHttpResponse result)
        {
            IEnumerable<string> values;
            if (!response.Headers.TryGetValues("Set-Cookie", out values)) return;
            foreach (string raw in values)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                int semicolon = raw.IndexOf(';');
                string pair = semicolon >= 0 ? raw.Substring(0, semicolon) : raw;
                int eq = pair.IndexOf('=');
                if (eq < 0) continue;
                string name = pair.Substring(0, eq).Trim();
                string value = pair.Substring(eq + 1).Trim();
                if (name.Length > 0 && value.Length > 0)
                {
                    result.SetCookies[name] = value;
                }
            }
        }

        public static string EncodeForm(IDictionary<string, string> form)
        {
            if (form == null || form.Count == 0) return string.Empty;
            var sb = new StringBuilder();
            foreach (var entry in form)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(EncodeComponent(entry.Key)).Append('=').Append(EncodeComponent(entry.Value));
            }
            return sb.ToString();
        }

        /// <summary>java.net.URLEncoder semantics: keep [a-zA-Z0-9-_.*], space becomes '+', the rest is %XX.</summary>
        public static string EncodeComponent(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            var sb = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                char c = (char)bytes[i];
                if (Array.IndexOf(Allowed, c) >= 0)
                {
                    sb.Append(c);
                }
                else if (c == ' ')
                {
                    sb.Append('+');
                }
                else
                {
                    sb.Append('%').Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            return sb.ToString();
        }

        public static string Join(IDictionary<string, string> map, string separator)
        {
            if (map == null || map.Count == 0) return string.Empty;
            return string.Join(separator, map.Select(entry => entry.Key + "=" + entry.Value));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _client.Dispose();
        }
    }
}
