using System.Globalization;
using Newtonsoft.Json.Linq;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>Null-safe Json.NET accessors mirroring Java JsonExt and the intOr/longOr/textOr helpers.</summary>
    internal static class JsonExt
    {
        public static JObject ObjOrNull(JObject parent, string key)
        {
            if (parent == null || key == null) return null;
            JToken token = parent[key];
            return token as JObject;
        }

        public static JArray ArrOrNull(JObject parent, string key)
        {
            if (parent == null || key == null) return null;
            JToken token = parent[key];
            return token as JArray;
        }

        public static string TextOr(JObject parent, string key, string fallback)
        {
            if (parent == null || key == null) return fallback;
            JToken token = parent[key];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type == JTokenType.String) return (string)token;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                return token.ToString();
            }
            return fallback;
        }

        public static string StringOrNull(JObject parent, string key)
        {
            return TextOr(parent, key, null);
        }

        public static int IntOr(JObject parent, string key, int fallback)
        {
            if (parent == null || key == null) return fallback;
            JToken token = parent[key];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type == JTokenType.Integer) return (int)token;
            if (token.Type == JTokenType.String)
            {
                int parsed;
                if (int.TryParse((string)token, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    return parsed;
                }
            }
            return fallback;
        }

        public static long LongOr(JObject parent, string key, long fallback)
        {
            if (parent == null || key == null) return fallback;
            JToken token = parent[key];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type == JTokenType.Integer) return (long)token;
            if (token.Type == JTokenType.Float) return (long)(double)token;
            if (token.Type == JTokenType.String)
            {
                long parsed;
                if (long.TryParse((string)token, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    return parsed;
                }
            }
            return fallback;
        }
    }
}
