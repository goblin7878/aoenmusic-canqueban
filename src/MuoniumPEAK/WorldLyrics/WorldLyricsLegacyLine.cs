using System;
using System.Collections.Generic;
using System.Text;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 降级路径：TMP 字体资产/文本建不起来时用的 uGUI Text 行（改造前那套）。
    /// 逐字高亮走富文本双色标签（和 UI/Lyrics/LyricsView.cs 同法），描边保留 1 个 Outline + 1 个 Shadow：
    /// 这一条只在「TMP 不可用」时出现，目标是不崩、看得清，而不是追上 TMP 的观感。
    /// </summary>
    internal sealed class WorldLyricsLegacyLine : WorldLyricsLine
    {
        private const float OutlineWidthFraction = 0.03f;
        private const int OutlineMinPx = 1;
        private const int OutlineMaxPx = 2;
        private const float ShadowAlpha = 0.55f;
        private const int ShadowMinPx = 1;
        private const int ShadowMaxPx = 3;

        private readonly StringBuilder _builder = new StringBuilder(256);

        private Text _text;
        private Outline _outline;
        private Shadow _shadow;
        private List<LyricWord> _words;
        private string _plain = string.Empty;
        private bool _rich;
        private int _appliedSung = int.MinValue;

        private Color _sung = Color.white;
        private Color _unsung = Color.white;
        private float _alpha = 1f;
        private float _width = float.NaN;
        private float _height = float.NaN;

        internal static WorldLyricsLegacyLine Create(string name, Transform parent, Action<string> log)
        {
            var line = new WorldLyricsLegacyLine();
            try
            {
                line.Build(name, parent);
                return line;
            }
            catch (Exception e)
            {
                if (log != null) log("world lyrics: legacy line '" + name + "' failed: " + e.GetType().Name + ": " + e.Message);
                line.Release();
                return null;
            }
        }

        private void Build(string name, Transform parent)
        {
            _text = UiFactory.NewText(name, parent, string.Empty, 24, TextAnchor.MiddleCenter, UiTheme.Accent, true);
            RectTransform rect = UiFactory.RectOf(_text);
            rect.anchorMin = new Vector2(0.5f, 1f);
            rect.anchorMax = new Vector2(0.5f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = Vector2.zero;

            try
            {
                _outline = _text.gameObject.AddComponent<Outline>();
                _outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
                _outline.useGraphicAlpha = true;
            }
            catch (Exception)
            {
                _outline = null;
            }

            try
            {
                _shadow = _text.gameObject.AddComponent<Shadow>();
                _shadow.effectColor = new Color(0f, 0f, 0f, ShadowAlpha);
                _shadow.useGraphicAlpha = true;
            }
            catch (Exception)
            {
                _shadow = null;
            }
        }

        internal void SetPalette(Color sung, Color unsung)
        {
            _sung = sung;
            _unsung = unsung;
            _appliedSung = int.MinValue;
        }

        internal override void SetLine(LyricLine line)
        {
            _plain = line != null && line.Text != null ? line.Text : string.Empty;
            _words = line != null ? line.Words : null;
            _appliedSung = int.MinValue;
            _rich = false;
            if (_text == null) return;
            _text.supportRichText = false;
            if (!string.Equals(_text.text, _plain, StringComparison.Ordinal)) _text.text = _plain;
        }

        internal override void SetFontSize(float pixels)
        {
            if (_text == null) return;
            int px = Mathf.Clamp(Mathf.RoundToInt(pixels), 6, 400);
            if (_text.fontSize == px) return;
            _text.fontSize = px;

            float outline = Mathf.Clamp(Mathf.Round(px * OutlineWidthFraction), OutlineMinPx, OutlineMaxPx);
            if (_outline != null) _outline.effectDistance = new Vector2(outline, outline);
            float shadow = Mathf.Clamp(Mathf.Round(px * 0.05f), ShadowMinPx, ShadowMaxPx);
            if (_shadow != null) _shadow.effectDistance = new Vector2(shadow, -shadow);
        }

        internal override void SetRect(float width, float height, float topOffset)
        {
            if (_text == null) return;
            width = Mathf.Max(1f, width);
            height = Mathf.Max(1f, height);
            RectTransform rect = UiFactory.RectOf(_text);
            if (Mathf.Abs(width - _width) >= 0.01f || Mathf.Abs(height - _height) >= 0.01f)
            {
                _width = width;
                _height = height;
                rect.sizeDelta = new Vector2(width, height);
            }
            rect.anchoredPosition = new Vector2(0f, -topOffset);
        }

        internal override void ApplyHighlight(int sungWords, float alpha)
        {
            if (_text == null) return;
            _alpha = Mathf.Clamp01(alpha);

            bool withWords = sungWords >= 0 && _words != null && _words.Count > 0;
            if (!withWords)
            {
                if (_rich || !string.Equals(_text.text, _plain, StringComparison.Ordinal))
                {
                    _text.supportRichText = false;
                    _text.text = _plain;
                    _rich = false;
                }
                _text.color = Fade(_sung, _alpha);
                _appliedSung = int.MinValue;
                return;
            }

            if (_rich && _appliedSung == sungWords)
            {
                _text.color = new Color(1f, 1f, 1f, _alpha); // 颜色全在标签里，行色只负责整体透明度
                return;
            }
            _appliedSung = sungWords;

            string built = BuildRichText(sungWords);
            _text.supportRichText = true;
            _text.color = new Color(1f, 1f, 1f, _alpha);
            if (!string.Equals(_text.text, built, StringComparison.Ordinal)) _text.text = built;
            _rich = true;
        }

        /// <summary>已唱/未唱两色的富文本：单个 Text 就够，不需要第二套字形。</summary>
        private string BuildRichText(int sungWords)
        {
            _builder.Length = 0;
            string sungHex = ColorUtility.ToHtmlStringRGB(_sung);
            string unsungHex = ColorUtility.ToHtmlStringRGB(_unsung);
            for (int i = 0; i < _words.Count; i++)
            {
                LyricWord word = _words[i];
                if (word == null) continue;
                _builder.Append("<color=#").Append(i < sungWords ? sungHex : unsungHex).Append('>');
                _builder.Append(word.Text);
                _builder.Append("</color>");
            }
            return _builder.ToString();
        }

        private static Color Fade(Color color, float alpha)
        {
            color.a *= alpha;
            return color;
        }

        /// <summary>淡入淡出：只改行色 alpha（颜色标签负责的色相不动）。</summary>
        internal override void SetAlpha(float alpha)
        {
            alpha = Mathf.Clamp01(alpha);
            if (Mathf.Abs(alpha - _alpha) < 0.002f) return;
            _alpha = alpha;
            if (_text == null) return;
            Color color = _text.color;
            color.a = _rich ? alpha : _sung.a * alpha;
            _text.color = color;
        }

        internal override void SetVisible(bool visible)
        {
            if (_text == null) return;
            try
            {
                if (_text.enabled != visible) _text.enabled = visible;
            }
            catch (Exception)
            {
                // 正在被销毁的对象，忽略。
            }
        }

        internal override float PreferredWidth
        {
            get { return _text != null ? _text.preferredWidth : 0f; }
        }

        internal override float PreferredHeight
        {
            get { return _text != null ? _text.preferredHeight : 0f; }
        }

        /// <summary>
        /// 自检：降级路径没有材质/图集，只报字体、字号、行带尺寸和实际文字尺寸，
        /// 用来区分「没有字」和「字排到行带外面去了」。
        /// </summary>
        internal override string SelfCheck()
        {
            if (_text == null) return "ui=missing";
            RectTransform rect = UiFactory.RectOf(_text);
            Vector2 size = rect != null ? rect.sizeDelta : Vector2.zero;
            return "ui=uGUI Text font=" + (UiFontProvider.Name ?? "?")
                + " px=" + _text.fontSize
                + " rect=" + size.x.ToString("0") + "x" + size.y.ToString("0")
                + " text=" + (string.IsNullOrEmpty(_text.text) ? "empty" : _text.text.Length + " chars")
                + " preferred=" + _text.preferredWidth.ToString("0") + "x" + _text.preferredHeight.ToString("0")
                + " enabled=" + (_text.enabled ? "on" : "off")
                + " alpha=" + Mathf.Clamp(Mathf.RoundToInt(_alpha * 255f), 0, 255)
                + " layer=" + _text.gameObject.layer;
        }

        internal override void Release()
        {
            if (_text != null)
            {
                try { UnityEngine.Object.Destroy(_text.gameObject); } catch (Exception) { }
            }
            _text = null;
            _outline = null;
            _shadow = null;
            _words = null;
            _plain = string.Empty;
        }
    }
}
