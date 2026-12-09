using System;
using System.Collections;
using System.Collections.Generic;
using Muonium.Peak.Audio;
using UnityEngine;
using UnityEngine.Networking;

namespace Muonium.Peak.UI.Cover
{
    /// <summary>
    /// One download per URL, shared by every view that asked for it while it was still running.
    /// Waiters are served once, from the coroutine's single completion, so a list of rows showing the
    /// same album does not fetch it eight times.
    /// </summary>
    internal sealed class CoverRequest
    {
        internal string Url;
        internal Action<string> Log;
        internal readonly List<CoverView> Waiters = new List<CoverView>();
    }

    /// <summary>
    /// URL -> Sprite memory cache with an LRU cap, plus the in-flight registry that de-duplicates
    /// concurrent requests. A sprite is owned here and only here: views pin the URL they display and
    /// unpin on rebind or destroy, and eviction destroys only sprites nothing is showing, so no view
    /// is ever left holding a destroyed texture. Sprites and their Texture2D are created on the main
    /// thread (the coroutine runs there) and destroyed on the main thread by eviction.
    /// </summary>
    internal static class CoverCache
    {
        /// <summary>Live sprites kept before the least recently used one is destroyed.</summary>
        internal const int Capacity = 48;

        /// <summary>Per-request budget; UnityWebRequest reports a timeout as an Abort result.</summary>
        internal const int TimeoutSeconds = 10;

        private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        /// <summary>URLs oldest-first; the tail is the most recently used.</summary>
        private static readonly List<string> Recency = new List<string>();
        /// <summary>URL -> how many live views are displaying it. A pinned entry is never destroyed.</summary>
        private static readonly Dictionary<string, int> Pins = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly Dictionary<string, CoverRequest> InFlight = new Dictionary<string, CoverRequest>(StringComparer.Ordinal);

        /// <summary>Cache hit, also refreshing the entry's position in the LRU order.</summary>
        internal static bool TryGet(string url, out Sprite sprite)
        {
            sprite = null;
            if (string.IsNullOrEmpty(url)) return false;

            if (Sprites.TryGetValue(url, out sprite) && sprite != null)
            {
                Touch(url);
                return true;
            }

            // A destroyed sprite can survive in the map if Unity killed it behind our back; drop it.
            Sprites.Remove(url);
            Recency.Remove(url);
            sprite = null;
            return false;
        }

        /// <summary>
        /// Joins the request already running for this URL, or starts one. Main thread only: the
        /// coroutine host is a MonoBehaviour and UnityWebRequest must be created there.
        /// </summary>
        internal static void Request(string url, CoverView view, Action<string> log)
        {
            if (string.IsNullOrEmpty(url)) return;

            CoverRequest request;
            if (InFlight.TryGetValue(url, out request))
            {
                if (view != null) request.Waiters.Add(view);
                return;
            }

            request = new CoverRequest { Url = url, Log = log };
            if (view != null) request.Waiters.Add(view);
            InFlight[url] = request;
            MainThreadDispatcher.RunCoroutine(Load(request));
        }

        /// <summary>Drops a waiter that was rebound or destroyed before its download finished.</summary>
        internal static void Detach(string url, CoverView view)
        {
            if (string.IsNullOrEmpty(url) || view == null) return;

            CoverRequest request;
            if (InFlight.TryGetValue(url, out request)) request.Waiters.Remove(view);
        }

        internal static void Pin(string url)
        {
            if (string.IsNullOrEmpty(url)) return;

            int count;
            Pins.TryGetValue(url, out count);
            Pins[url] = count + 1;
        }

        internal static void Unpin(string url)
        {
            if (string.IsNullOrEmpty(url)) return;

            int count;
            if (!Pins.TryGetValue(url, out count)) return;
            if (count <= 1) Pins.Remove(url);
            else Pins[url] = count - 1;
            Trim();
        }

        private static bool IsPinned(string url)
        {
            int count;
            return Pins.TryGetValue(url, out count) && count > 0;
        }

        private static void Touch(string url)
        {
            Recency.Remove(url);
            Recency.Add(url);
        }

        private static void Store(string url, Sprite sprite)
        {
            Sprite previous;
            if (Sprites.TryGetValue(url, out previous))
            {
                Sprites.Remove(url);
                Recency.Remove(url);
                if (previous != null && previous != sprite && !IsPinned(url)) Release(previous);
            }

            Sprites[url] = sprite;
            Touch(url);
            Trim();
        }

        /// <summary>
        /// Evicts least recently used unpinned entries down to <see cref="Capacity"/>. If every entry
        /// is on screen the cache keeps growing instead: a stale sprite on a visible row is a worse
        /// outcome than a temporarily larger cache, and the next unpin trims it back.
        /// </summary>
        private static void Trim()
        {
            while (Recency.Count > Capacity)
            {
                int victim = -1;
                for (int i = 0; i < Recency.Count; i++)
                {
                    if (!IsPinned(Recency[i]))
                    {
                        victim = i;
                        break;
                    }
                }
                if (victim < 0) return;

                string url = Recency[victim];
                Recency.RemoveAt(victim);
                Sprite released;
                if (Sprites.TryGetValue(url, out released))
                {
                    Sprites.Remove(url);
                    Release(released);
                }
            }
        }

        private static void Release(Sprite sprite)
        {
            if (sprite == null) return;

            Texture2D texture = sprite.texture;
            UnityEngine.Object.Destroy(sprite);
            if (texture != null) UnityEngine.Object.Destroy(texture);
        }

        /// <summary>
        /// The CDN answers the bare album URL inconsistently and always sends the original size. Asking for
        /// "?param=WxH" is what the other PEAK music mod does, and it is served from a different cache path.
        /// </summary>
        internal static string Normalize(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;

            string text = raw.Trim();
            int query = text.IndexOf('?');
            if (query > 0) text = text.Substring(0, query);
            if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                text = "https://" + text.Substring("http://".Length);
            }

            return text + "?param=" + CoverPixels + "y" + CoverPixels;
        }

        private const int CoverPixels = 200;
        private const string NetEaseUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

        private static IEnumerator Load(CoverRequest request)
        {
            // The cache key and the completion callback must use the URL the view asked for; only the
            // actual fetch is rewritten (https + ?param=WxH), otherwise the waiter compares two
            // different strings and drops every result.
            string url = request.Url;
            string fetchUrl = Normalize(url);
            UnityWebRequest web = null;
            Texture2D texture = null;
            Sprite sprite = null;
            int status = 0;
            string reason = null;

            try
            {
                // The engine's own texture downloader: it decodes on a worker thread and hands the
                // main thread a finished Texture2D, so the coroutine never blocks on an image.
                web = UnityWebRequestTexture.GetTexture(fetchUrl, false);
                // The image CDN answers 403 to anonymous clients; the same headers the API calls use
                // are what make it serve the file, and a slow route needs more than ten seconds.
                web.SetRequestHeader("User-Agent", NetEaseUserAgent);
                web.SetRequestHeader("Referer", "https://music.163.com/");
                web.timeout = TimeoutSeconds;
                yield return web.SendWebRequest();

                status = web.responseCode > 0 ? (int)web.responseCode : 0;
                if (web.result != UnityWebRequest.Result.Success)
                {
                    reason = string.IsNullOrEmpty(web.error) ? web.result.ToString() : web.error;
                }
                else
                {
                    try
                    {
                        texture = DownloadHandlerTexture.GetContent(web);
                    }
                    catch (Exception decode)
                    {
                        reason = "decode failed: " + decode.GetType().Name;
                    }

                    if (texture == null)
                    {
                        reason = reason ?? "no texture";
                    }
                    else
                    {
                        // Sprite.Create needs the main thread, and this coroutine runs there.
                        texture.name = "MuoniumPEAK.Cover";
                        texture.wrapMode = TextureWrapMode.Clamp;
                        texture.filterMode = FilterMode.Bilinear;
                        sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                            new Vector2(0.5f, 0.5f), 100f);
                        sprite.name = texture.name;
                    }
                }
            }
            finally
            {
                if (web != null) web.Dispose();
            }

            if (sprite == null)
            {
                if (texture != null) UnityEngine.Object.Destroy(texture);
                Warn(request.Log, url, status, reason ?? "no image");
            }
            else
            {
                if (request.Log != null)
                {
                    request.Log("cover: loaded " + Host(url) + " " + texture.width + "x" + texture.height);
                }

                Store(url, sprite);
            }

            InFlight.Remove(url);

            CoverView[] waiters = request.Waiters.ToArray();
            request.Waiters.Clear();
            for (int i = 0; i < waiters.Length; i++)
            {
                if (waiters[i] != null) waiters[i].OnLoaded(url, sprite);
            }
        }

        /// <summary>
        /// Diagnostics name the host and the status only: cover URLs routinely carry an expiring
        /// signature in the query string, and a log line is not the place to publish it.
        /// </summary>
        private static void Warn(Action<string> log, string url, int status, string reason)
        {
            if (log == null) return;

            log("cover warn: " + Host(url) + " status " + status + " " + reason);
        }

        private static string Host(string url)
        {
            Uri parsed;
            if (Uri.TryCreate(url, UriKind.Absolute, out parsed) && !string.IsNullOrEmpty(parsed.Host))
            {
                return parsed.IsDefaultPort ? parsed.Host : parsed.Host + ":" + parsed.Port;
            }

            return "(unparsed url)";
        }
    }
}
