using System;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Cover
{
    /// <summary>
    /// A rounded album-art slot built entirely at runtime: it owns no prefab, no imported sprite and
    /// no player state, so any list row or page can drop one in. The widget is a plate/photo pair
    /// inside a Mask, so the corner radius is independent of the artwork and of the slot size.
    /// </summary>
    public sealed class CoverView
    {
        private RectTransform _root;
        private Image _plate;
        private RawImage _photo;

        private Action<string> _log;
        private Sprite _fallback;
        private Sprite _sprite;
        private string _spriteKey;
        private string _url;
        private string _requestedUrl;
        private bool _disposed;

        private CoverView() { }

        /// <summary>Builds the widget under <paramref name="parent"/> and stretches it to fill.</summary>
        public static CoverView Create(RectTransform parent, int roundedRadius, Action<string> log)
        {
            var view = new CoverView();
            view._log = log;
            view.Build(parent, roundedRadius);
            return view;
        }

        /// <summary>Points the slot at a cover URL; null or empty clears it back to the placeholder.</summary>
        public void SetUrl(string url)
        {
            if (_disposed) return;

            string next = url == null ? string.Empty : url.Trim();
            if (next == _url) return;

            CoverCache.Detach(_requestedUrl, this);
            _requestedUrl = null;
            _url = next;

            if (next.Length == 0)
            {
                Apply(null, null);
                return;
            }

            if (_log != null)
            {
                string host = next;
                try { host = new Uri(next).Host; } catch (Exception) { }
                _log("cover: request " + host + " for this view");
            }

            Sprite cached;
            if (CoverCache.TryGet(next, out cached))
            {
                Apply(cached, next);
                return;
            }

            // Hold the placeholder until the download lands: an empty slot with a plate reads better
            // than a slot that flickers as the artwork arrives.
            Apply(null, null);
            _requestedUrl = next;
            CoverCache.Request(next, this, _log);
        }

        /// <summary>Artwork-like sprite shown while there is no cover, or after a failed one. Null allowed.</summary>
        public void SetFallback(Sprite fallback)
        {
            if (_disposed) return;

            _fallback = fallback;
            if (_sprite == null) Apply(null, null);
        }

        /// <summary>Idempotent teardown: releases the cache claim and destroys the widget's own objects.</summary>
        public void Destroy()
        {
            if (_disposed) return;
            _disposed = true;

            CoverCache.Detach(_requestedUrl, this);
            _requestedUrl = null;
            _url = null;

            if (_spriteKey != null)
            {
                CoverCache.Unpin(_spriteKey);
                _spriteKey = null;
            }

            _sprite = null;
            _fallback = null;
            _log = null;

            if (_photo != null)
            {
                _photo.texture = null;
                _photo = null;
            }

            _plate = null;

            if (_root != null)
            {
                UnityEngine.Object.Destroy(_root.gameObject);
                _root = null;
            }
        }

        /// <summary>Single completion callback from <see cref="CoverCache"/>; ignores stale and dead view states.</summary>
        internal void OnLoaded(string url, Sprite sprite)
        {
            if (_disposed)
            {
                Trace("onloaded dropped: view disposed");
                return;
            }

            if (!string.Equals(url, _requestedUrl, StringComparison.Ordinal))
            {
                Trace("onloaded dropped: url mismatch requested=" + (_requestedUrl ?? "<null>") + " got=" + (url ?? "<null>"));
                return;
            }

            _requestedUrl = null;
            if (sprite == null)
            {
                Trace("onloaded dropped: null sprite");
                return;
            }

            Trace("onloaded accepted");
            Apply(sprite, url);
        }

        private void Trace(string message)
        {
            if (_log != null) _log("cover: " + message);
        }

        private void Build(RectTransform parent, int roundedRadius)
        {
            _root = UiFactory.NewRect("Cover", parent);
            UiFactory.Stretch(_root, 0f, 0f, 0f, 0f);

            // Rounded corners: UiFactory's generated nine-slice sprite is the Mask graphic, and
            // Image.Type.Sliced keeps the radius constant at any slot size. The Mask clips the
            // artwork through its alpha channel, so the downloaded texture is never resampled and
            // one shared white sprite serves every radius in the app.
            // No background plate: it was the dark rounded rectangle that showed as a black frame around the
            // artwork (and, before that, as the "empty" square). An idle cover is simply nothing.

            // The artwork is a plain stretched Image with preserveAspect. An earlier version cropped it
            // through a Mask + AspectRatioFitter.EnvelopeParent, which needs a real layout pass before the
            // photo has any size; in game that left the cover invisible, so visibility wins over rounded crop.
            // RawImage draws the downloaded Texture2D as-is: no Sprite import settings, no Image.Type, no
            // layout pass required. An Image here reported a loaded 200x200 texture yet stayed invisible.
            GameObject photoObject = UiFactory.NewObject("Cover.Photo", _root);
            var photo = (RectTransform)photoObject.transform;
            photo.anchorMin = Vector2.zero;
            photo.anchorMax = Vector2.one;
            photo.offsetMin = Vector2.zero;
            photo.offsetMax = Vector2.zero;
            _photo = photoObject.AddComponent<RawImage>();
            _photo.color = Color.white;
            _photo.enabled = false;
            _photo.raycastTarget = false;
            photoObject.transform.SetAsLastSibling();
        }

        private void Apply(Sprite sprite, string key)
        {
            if (_disposed) return;

            Trace("apply sprite=" + (sprite == null ? "<null>" : "ok") + " key=" + (key ?? "<null>"));

            if (_spriteKey != null)
            {
                CoverCache.Unpin(_spriteKey);
                _spriteKey = null;
            }

            _sprite = sprite;

            if (sprite != null)
            {
                if (key != null)
                {
                    CoverCache.Pin(key);
                    _spriteKey = key;
                }

                Show(sprite);
                return;
            }

            if (_fallback != null)
            {
                Show(_fallback);
                return;
            }

            _photo.texture = null;
            _photo.enabled = false;
            if (_plate != null) _plate.enabled = true;
        }

        private void Show(Sprite sprite)
        {
            _photo.texture = sprite.texture;
            _photo.uvRect = new Rect(0f, 0f, 1f, 1f);
            _photo.color = Color.white;
            _photo.enabled = true;

            // The plate is the empty state only. Leaving it enabled under the artwork showed its dark
            // rounded edge as a black frame around the cover in the island capsule.
            if (_plate != null) _plate.enabled = false;

            if (_log != null && _root != null)
            {
                RectTransform photoRect = (RectTransform)_photo.transform;
                _log("cover: shown root=" + _root.rect.width.ToString("0") + "x" + _root.rect.height.ToString("0") +
                     " photo=" + photoRect.rect.width.ToString("0") + "x" + photoRect.rect.height.ToString("0") +
                     " tex=" + sprite.texture.width + "x" + sprite.texture.height);
            }
        }
    }
}
