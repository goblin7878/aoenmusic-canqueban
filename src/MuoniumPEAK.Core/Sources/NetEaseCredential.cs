using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>
    /// music_auth.json as written by Java MuCredentialStore. The whole document is preserved on save
    /// so a file shared with the Java mod keeps its QQ / extra fields; only neteaseCookie and lastUpdated move.
    /// </summary>
    public sealed class NetEaseCredential
    {
        public const string CookieKey = "neteaseCookie";
        public const string UpdatedKey = "lastUpdated";

        private readonly JObject _root;

        public NetEaseCredential()
        {
            _root = new JObject();
            _root[CookieKey] = string.Empty;
        }

        private NetEaseCredential(JObject root)
        {
            _root = root ?? new JObject();
            if (!(_root[CookieKey] is JValue)) _root[CookieKey] = string.Empty;
        }

        public string NeteaseCookie
        {
            get
            {
                JToken token = _root[CookieKey];
                return token == null || token.Type == JTokenType.Null ? string.Empty : token.ToString();
            }
            set { _root[CookieKey] = value ?? string.Empty; }
        }

        public bool HasCookie
        {
            get { return NeteaseCookie.Length > 0; }
        }

        public string ToJson()
        {
            _root[UpdatedKey] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return _root.ToString(Newtonsoft.Json.Formatting.Indented);
        }

        public static NetEaseCredential ParseJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return new NetEaseCredential();
            JObject parsed;
            try
            {
                parsed = JObject.Parse(json);
            }
            catch (Exception ex)
            {
                throw new NetEaseApiException("凭证 JSON 解析失败", ex);
            }
            return new NetEaseCredential(parsed);
        }

        /// <summary>
        /// A missing file is a normal first run (empty credential). A corrupt file is reported through
        /// NetEaseLog with the full exception and then treated as empty: it must not brick the source.
        /// </summary>
        public static NetEaseCredential Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new NetEaseCredential();
            try
            {
                return ParseJson(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                NetEaseLog.Error("凭证文件读取失败: " + path, ex);
                return new NetEaseCredential();
            }
        }

        public void Save(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is required", nameof(path));
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, ToJson(), new UTF8Encoding(false));
            NetEaseLog.Info("凭证已写入 " + path + " (lastUpdated=" +
                            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + ")");
        }
    }
}
