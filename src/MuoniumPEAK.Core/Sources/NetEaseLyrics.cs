using System;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.Core.Lyrics;
using Newtonsoft.Json.Linq;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>
    /// NetEase lyric source: one /weapi/song/lyric request carrying lrc + tlyric + yrc, assembled into a
    /// LyricsDoc. Runs on the caller's task; the result must be applied to Unity objects on the main thread.
    /// </summary>
    public sealed class NetEaseLyrics : ILyricsSource
    {
        public const string SourceId = NetEaseApiCore.SourceId;

        private readonly NetEaseApiCore _api;

        public NetEaseLyrics(NetEaseApiCore api)
        {
            if (api == null) throw new ArgumentNullException(nameof(api));
            _api = api;
        }

        public async Task<LyricsDoc> FetchLyricsDocAsync(Track track, CancellationToken ct)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (string.IsNullOrEmpty(track.Id))
            {
                NetEaseLog.Warn("歌词请求缺少歌曲 id");
                return LyricsParser.Empty();
            }

            try
            {
                // All tracks in one request: lv (lrc), tv (translation), rv (romanization), kv (kana) and yv.
                // yv is not optional for the word-by-word track: with lv/tv/rv/kv alone the service writes no
                // "yrc" key at all, so the karaoke highlight would never light up.
                var parameters = new JObject
                {
                    ["id"] = track.Id,
                    ["lv"] = "-1",
                    ["tv"] = "-1",
                    ["rv"] = "-1",
                    ["kv"] = "-1",
                    ["yv"] = "-1",
                };
                JObject data = await _api.WeapiAsync("/weapi/song/lyric", parameters, ct).ConfigureAwait(false);

                string lrc = TrackText(data, "lrc");
                string translated = TrackText(data, "tlyric");
                string yrc = TrackText(data, "yrc");

                LyricsDoc doc = LyricsParser.Parse(lrc, translated, yrc);
                doc.SourceId = SourceId;
                doc.TrackId = track.Id;
                if (doc.IsEmpty)
                {
                    NetEaseLog.Warn("歌曲 id=" + track.Id + " 上游无可用歌词（lrc=" + LengthOf(lrc) +
                                    " tlyric=" + LengthOf(translated) + " yrc=" + LengthOf(yrc) + "）");
                }
                return doc;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                NetEaseLog.Warn("歌词请求失败 id=" + track.Id + ": " + e.GetType().Name + ": " + e.Message);
                return LyricsParser.Empty();
            }
        }

        /// <summary>Each track nests its text under "lyric"; a missing or blank track answers null.</summary>
        private static string TrackText(JObject data, string key)
        {
            JObject track = JsonExt.ObjOrNull(data, key);
            if (track == null) return null;
            string text = JsonExt.TextOr(track, "lyric", null);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static string LengthOf(string text)
        {
            return text == null ? "-" : text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
