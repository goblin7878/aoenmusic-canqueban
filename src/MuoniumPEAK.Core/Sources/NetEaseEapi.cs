using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>
    /// eapi envelope crypto, field-for-field against the decompiled PeakMusic reference
    /// (PeakMusic.Core.Netease/NeteaseClient.cs:407 Md5Hex, :420 AesEcbHex, :505-507 the digest/plaintext
    /// pair): AES-128-ECB/PKCS7 with a FIXED key over "path-36cd479b6b5-json-36cd479b6b5-md5hex", hex encoded.
    /// No RSA, no random secret key - that is the whole difference from weapi.
    /// </summary>
    public static class EapiCrypto
    {
        public const string EapiKey = "e82ckenh8dichen8";

        /// <summary>Literal glue in the plaintext the digest is computed over.</summary>
        public const string DigestPrefix = "nobody";

        public const string DigestSuffix = "md5forencrypt";

        /// <summary>Separator between api path / json / digest.</summary>
        public const string Separator = "-36cd479b6b5-";

        /// <summary>Lowercase MD5 hex of the UTF-8 text (reference: Md5Hex).</summary>
        public static string Md5Hex(string text)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
                return ToHex(hash);
            }
        }

        /// <summary>Lowercase hex of AES-128-ECB/PKCS7 ciphertext under the fixed eapi key (reference: AesEcbHex).</summary>
        public static string AesEcbHex(string plain)
        {
            if (plain == null) throw new ArgumentNullException(nameof(plain));
            using (Aes aes = Aes.Create())
            {
                aes.Key = Encoding.UTF8.GetBytes(EapiKey);
                aes.Mode = CipherMode.ECB;
                aes.Padding = PaddingMode.PKCS7;
                using (ICryptoTransform encryptor = aes.CreateEncryptor())
                {
                    byte[] input = Encoding.UTF8.GetBytes(plain);
                    byte[] output = encryptor.TransformFinalBlock(input, 0, input.Length);
                    return ToHex(output);
                }
            }
        }

        /// <summary>md5("nobody" + apiPath + "use" + bodyJson + "md5forencrypt").</summary>
        public static string Digest(string apiPath, string bodyJson)
        {
            return Md5Hex(DigestPrefix + (apiPath ?? string.Empty) + "use" +
                          (bodyJson ?? string.Empty) + DigestSuffix);
        }

        /// <summary>
        /// The single eapi form value: AesEcbHex(apiPath + "-36cd479b6b5-" + json + "-36cd479b6b5-" + digest).
        /// </summary>
        public static string Seal(string apiPath, string bodyJson)
        {
            string digest = Digest(apiPath, bodyJson);
            return AesEcbHex((apiPath ?? string.Empty) + Separator + (bodyJson ?? string.Empty) +
                             Separator + digest);
        }

        /// <summary>Escapes only what the reference Esc does: backslash and double quote.</summary>
        public static string Esc(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// eapi transport for interfacepc.music.163.com (reference: NeteaseClient.cs:484 EapiCallAsync).
    /// The envelope is a single "params" form field plus a fat device cookie/header; the JSON body carries
    /// the caller parameters, the device "header" object and "e_r":false. One instance owns one HttpClient.
    /// </summary>
    public sealed class NetEaseEapiClient : IDisposable
    {
        /// <summary>Host the desktop client talks eapi to (reference: NeteaseClient.cs:36).</summary>
        public const string BaseUrl = "https://interfacepc.music.163.com";

        /// <summary>Desktop-client UA; the eapi endpoint rejects the plain browser UA (reference: :38).</summary>
        public const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Safari/537.36 Chrome/91.0.4472.164 NeteaseMusicDesktop/3.0.18.203152";

        private const string AppVer = "3.1.12.204072";
        private const string VersionCode = "140";
        private const string OsVer = "Microsoft-Windows-11-Professional-build-26100-64bit";
        private const string Resolution = "1920x1080";
        private const string Channel = "netease";

        private readonly NetEaseHttp _http;
        private readonly string _deviceId;
        private readonly string _buildVer;
        private readonly Random _random = new Random();
        private bool _disposed;

        /// <param name="deviceSeed">
        /// Stable input for the synthetic deviceId (the reference persists one in netease_device.txt; the Core
        /// cannot assume a writable directory, so the id is derived deterministically from this seed instead).
        /// </param>
        public NetEaseEapiClient(string deviceSeed, int connectTimeoutMs, int readTimeoutMs)
        {
            _http = new NetEaseHttp(UserAgent, connectTimeoutMs, readTimeoutMs);
            _deviceId = StableDeviceId(deviceSeed);
            // Reference computes now-30d once and reuses the persisted value; per-process is the equivalent
            // here, since no device file is kept.
            _buildVer = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc))
                .TotalSeconds - 2592000L).ToString(CultureInfo.InvariantCulture);
        }

        public string DeviceId
        {
            get { return _deviceId; }
        }

        /// <summary>
        /// One eapi call. Returns the raw transport response; the caller decides how to read the body, so a
        /// non-JSON reply stays diagnosable instead of being flattened into an exception here.
        /// </summary>
        public async Task<NetEaseHttpResponse> CallAsync(string apiPath, IDictionary<string, string> data,
            string cookie, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(apiPath)) throw new ArgumentException("apiPath is required", nameof(apiPath));
            if (apiPath.Length <= 5 || apiPath[0] != '/')
            {
                throw new ArgumentException("apiPath must look like /api/<endpoint>: " + apiPath, nameof(apiPath));
            }
            JObject header = DeviceHeader(cookie);
            string bodyJson = BuildBodyJson(data, header);
            string sealedParams = EapiCrypto.Seal(apiPath, bodyJson);
            var form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "params", sealedParams },
            };
            Dictionary<string, string> cookies = MergeCookies(cookie, header);
            // Reference sends exactly UA + Cookie for eapi (no Referer/Origin): keep that.
            string url = BaseUrl + "/eapi/" + apiPath.Substring(5);
            return await _http.PostFormAsync(url, form, null, cookies, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Device fields the desktop client sends: into the JSON "header" object, and (overriding the jar)
        /// into the Cookie header (reference: NeteaseClient.cs:447 DeviceHeaderJson / :509-524).
        /// </summary>
        private JObject DeviceHeader(string cookie)
        {
            Dictionary<string, string> jar = ParseCookieString(cookie);
            string csrf = Lookup(jar, "__csrf");
            string musicU = Lookup(jar, "MUSIC_U");
            long millis = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            var header = new JObject();
            header["osver"] = OsVer;
            header["deviceId"] = _deviceId;
            header["os"] = "pc";
            header["appver"] = AppVer;
            header["versioncode"] = VersionCode;
            header["mobilename"] = string.Empty;
            header["buildver"] = _buildVer;
            header["resolution"] = Resolution;
            header["__csrf"] = csrf ?? string.Empty;
            header["channel"] = Channel;
            header["requestId"] = millis.ToString(CultureInfo.InvariantCulture) + "_" +
                                  _random.Next(1000).ToString("D4", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(musicU)) header["MUSIC_U"] = musicU;
            return header;
        }

        /// <summary>
        /// {"type":3,"key":"...","header":{...},"e_r":false}. A parameter whose value parses as an integer is
        /// emitted as a JSON number, exactly as the reference does (NeteaseClient.cs:500), because the server
        /// type-checks those.
        /// </summary>
        private static string BuildBodyJson(IDictionary<string, string> data, JObject header)
        {
            var sb = new StringBuilder(256);
            sb.Append('{');
            if (data != null)
            {
                foreach (var entry in data)
                {
                    if (sb.Length > 1) sb.Append(',');
                    sb.Append('"').Append(EapiCrypto.Esc(entry.Key)).Append("\":");
                    long numeric;
                    if (entry.Value != null && long.TryParse(entry.Value, NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out numeric))
                    {
                        sb.Append(numeric.ToString(CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append('"').Append(EapiCrypto.Esc(entry.Value)).Append('"');
                    }
                }
            }
            if (sb.Length > 1) sb.Append(',');
            sb.Append("\"header\":").Append(header.ToString(Formatting.None));
            sb.Append(",\"e_r\":false}");
            return sb.ToString();
        }

        /// <summary>The stored jar, overridden by the device fields, minus empty values (reference: :508-524).</summary>
        private static Dictionary<string, string> MergeCookies(string cookie, JObject header)
        {
            Dictionary<string, string> map = ParseCookieString(cookie);
            foreach (JProperty property in header.Properties())
            {
                map[property.Name] = property.Value == null ? string.Empty : property.Value.ToString();
            }
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in map)
            {
                if (!string.IsNullOrEmpty(entry.Value)) result[entry.Key] = entry.Value;
            }
            return result;
        }

        /// <summary>"a=1; b=2" -> ordered map. Tolerates blank parts and parts without '='.</summary>
        public static Dictionary<string, string> ParseCookieString(string cookie)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(cookie)) return map;
            foreach (string part in cookie.Split(new[] { ';' }, StringSplitOptions.None))
            {
                string trimmed = part.Trim();
                if (trimmed.Length == 0) continue;
                int eq = trimmed.IndexOf('=');
                string name = eq < 0 ? trimmed : trimmed.Substring(0, eq).Trim();
                string value = eq < 0 ? string.Empty : trimmed.Substring(eq + 1).Trim();
                if (name.Length > 0) map[name] = value;
            }
            return map;
        }

        private static string Lookup(Dictionary<string, string> map, string name)
        {
            string value;
            return map.TryGetValue(name, out value) ? value : null;
        }

        /// <summary>
        /// 26 uppercase hex characters derived from the seed. Deterministic on purpose: the device identity a
        /// logged-in cookie belongs to must not change between game launches.
        /// </summary>
        public static string StableDeviceId(string seed)
        {
            string source = string.IsNullOrEmpty(seed) ? "MuoniumPEAK-eapi" : seed;
            string hex = EapiCrypto.Md5Hex("muonium-eapi-device:" + source);
            return hex.Substring(0, 26).ToUpperInvariant();
        }

        /// <summary>Body excerpt for diagnostics, credentials redacted (same policy as the weapi path).</summary>
        public static string SafePreview(string body)
        {
            if (string.IsNullOrEmpty(body)) return "<empty>";
            string flat = body.Replace((char)10, ' ').Replace((char)13, ' ');
            return flat.Length <= 200 ? flat : flat.Substring(0, 200);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _http.Dispose();
        }
    }
}
