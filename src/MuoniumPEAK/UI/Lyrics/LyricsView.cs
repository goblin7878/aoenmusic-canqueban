using System;
using System.Collections.Generic;
using System.Text;
using Muonium.Peak.Core.Contract;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Lyrics
{
    /// <summary>
    /// Embeddable lyric list: vertical rows, the current line centred and enlarged, sung rows dimmed, and a
    /// per-word karaoke sweep when the document carries yrc timings. Every member touches Unity objects, so
    /// the owner must call them from the main thread; nothing here takes a lock.
    /// Per-word highlight uses ONE uGUI Text per row with richText and a color tag per word: a second layer
    /// would need a mask or a second glyph run per line, while tags cost a string rebuild of the current
    /// line only.
    /// </summary>
    public sealed class LyricsView
    {
        private const string EmptyText = "暂无歌词";

        private const float RowHeight = 34f;
        private const float RowHeightWithTranslation = 48f;
        private const float RowSpacing = 6f;
        private const float TranslationBand = 20f;
        private const int CurrentFontSize = 22;
        private const int IdleFontSize = 17;
        private const int TranslationFontSize = 14;

        // SetPosition runs every frame; the expensive part (index search, style pass, rich text rebuild,
        // scroll target) is capped at 10Hz while the smooth motion keeps running per frame.
        private const float RebuildIntervalSeconds = 0.1f;
        private const float ScrollLerpRate = 12f;
        private const float ManualScrollHoldSeconds = 3f;

        private static readonly Color SungText = new Color(UiTheme.TextDim.r, UiTheme.TextDim.g, UiTheme.TextDim.b, 0.55f);
        private static readonly string SungHex = ColorUtility.ToHtmlStringRGB(UiTheme.Accent);
        private static readonly string UnsungHex = ColorUtility.ToHtmlStringRGB(UiTheme.TextDim);

        private sealed class Row
        {
            public RectTransform Rect;
            public Button Button;
            public Text Main;
            public Text Translation;
            public LyricLine Line;
        }

        private readonly List<Row> _rows = new List<Row>();
        private readonly List<float> _rowTops = new List<float>();
        private readonly List<float> _rowHeights = new List<float>();

        private RectTransform _root;
        private RectTransform _content;
        private ScrollRect _scroll;
        private Text _placeholder;
        private Action<long> _seekToMs;
        private Action<string> _log;

        private LyricsDoc _doc;
        private int _current = -1;
        private float _targetY;
        private float _writtenY;
        private float _holdUntil;
        private float _lastRebuildSeconds = -1f;
        private bool _snap;

        public static LyricsView Create(RectTransform parent, Action<long> seekToMs, Action<string> log)
        {
            var view = new LyricsView();
            view._seekToMs = seekToMs;
            view._log = log;

            GameObject root = UiFactory.NewObject("LyricsView", parent);
            view._root = (RectTransform)root.transform;
            UiFactory.Stretch(view._root, 0f, 0f, 0f, 0f);

            RectTransform content;
            ScrollRect scroll = UiFactory.NewScrollView("LyricsScroll", view._root, out content);
            UiFactory.Stretch(UiFactory.RectOf(scroll), 0f, 0f, 0f, 0f);
            // 行高与行位置都由本组件算：工厂预设的布局组会按行自身矩形重新推高，滚动目标就会和实际
            // 行几何错位，所以两个布局组件一并关掉。
            VerticalLayoutGroup layout = content.GetComponent<VerticalLayoutGroup>();
            if (layout != null) layout.enabled = false;
            ContentSizeFitter fitter = content.GetComponent<ContentSizeFitter>();
            if (fitter != null) fitter.enabled = false;

            view._scroll = scroll;
            view._content = content;

            view._placeholder = UiFactory.NewText("LyricsEmpty", view._root, EmptyText, 18,
                TextAnchor.MiddleCenter, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(view._placeholder), 0f, 0f, 0f, 0f);
            return view;
        }

        public void SetDocument(LyricsDoc doc)
        {
            try
            {
                DestroyRows();
                _doc = doc;
                _current = -1;
                _targetY = 0f;
                _writtenY = 0f;
                _holdUntil = 0f;
                _lastRebuildSeconds = -1f;
                _snap = false;
                if (_content != null)
                {
                    _content.anchoredPosition = Vector2.zero;
                    _content.sizeDelta = new Vector2(0f, 0f);
                }

                bool hasLines = doc != null && !doc.IsEmpty;
                if (_placeholder != null) _placeholder.enabled = !hasLines;
                if (!hasLines) return;

                List<LyricLine> lines = doc.Lines;
                float top = 0f;
                for (int i = 0; i < lines.Count; i++)
                {
                    string translation = TranslationAt(doc, i);
                    float height = string.IsNullOrEmpty(translation) ? RowHeight : RowHeightWithTranslation;
                    Row row = BuildRow(i, lines[i], translation, height);
                    row.Rect.anchoredPosition = new Vector2(0f, -top);
                    _rows.Add(row);
                    _rowTops.Add(top);
                    _rowHeights.Add(height);
                    top += height + RowSpacing;
                }

                if (_content != null)
                {
                    float total = _rowTops[_rowTops.Count - 1] + _rowHeights[_rowHeights.Count - 1];
                    _content.sizeDelta = new Vector2(0f, total);
                }
                ApplyStyles();
            }
            catch (Exception e)
            {
                Log("lyrics: set document failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        public void SetPosition(long positionMs)
        {
            if (_doc == null || _rows.Count == 0) return;
            DetectUserScroll();

            float now = Time.realtimeSinceStartup;
            if (_lastRebuildSeconds < 0f || now - _lastRebuildSeconds >= RebuildIntervalSeconds)
            {
                _lastRebuildSeconds = now;
                int index = IndexAt(positionMs);
                if (index != _current)
                {
                    _current = index;
                    ApplyStyles();
                }
                if (_current >= 0 && _current < _rows.Count)
                {
                    UpdateWordHighlight(_rows[_current], _doc.Lines[_current], positionMs);
                }
                UpdateScrollTarget();
            }
            ApplyScrollMotion();
        }

        public void Clear()
        {
            try
            {
                DestroyRows();
                _doc = null;
                _current = -1;
                _targetY = 0f;
                _writtenY = 0f;
                _holdUntil = 0f;
                _lastRebuildSeconds = -1f;
                _snap = false;
                if (_content != null)
                {
                    _content.anchoredPosition = Vector2.zero;
                    _content.sizeDelta = new Vector2(0f, 0f);
                }
                if (_placeholder != null) _placeholder.enabled = true;
            }
            catch (Exception e)
            {
                Log("lyrics: clear failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        public void Destroy()
        {
            try
            {
                DestroyRows();
                if (_root != null) UnityEngine.Object.Destroy(_root.gameObject);
            }
            catch (Exception e)
            {
                Log("lyrics: destroy failed: " + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                _root = null;
                _content = null;
                _scroll = null;
                _placeholder = null;
                _doc = null;
                _seekToMs = null;
                _log = null;
            }
        }

        private Row BuildRow(int index, LyricLine line, string translation, float height)
        {
            GameObject go = UiFactory.NewObject("LyricRow", _content);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = new Vector2(0f, height);

            var hit = go.AddComponent<Image>();
            hit.color = new Color(1f, 1f, 1f, 0f); // 透明仍可命中：行要能点，但不该看见底板
            hit.raycastTarget = true;

            var button = go.AddComponent<Button>();
            button.targetGraphic = hit;
            button.transition = Selectable.Transition.None;
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            var row = new Row { Rect = rect, Button = button, Line = line };
            Text main = UiFactory.NewText("Text", go.transform, line.Text ?? string.Empty, IdleFontSize,
                TextAnchor.MiddleCenter, UiTheme.TextDim);
            main.horizontalOverflow = HorizontalWrapMode.Wrap;
            main.verticalOverflow = VerticalWrapMode.Truncate;
            if (string.IsNullOrEmpty(translation))
            {
                UiFactory.Stretch(UiFactory.RectOf(main), 12f, 0f, 12f, 0f);
            }
            else
            {
                UiFactory.Stretch(UiFactory.RectOf(main), 12f, 2f, 12f, TranslationBand);
                Text sub = UiFactory.NewText("Translation", go.transform, translation, TranslationFontSize,
                    TextAnchor.MiddleCenter, UiTheme.TextDim);
                UiFactory.Stretch(UiFactory.RectOf(sub), 12f, height - TranslationBand + 1f, 12f, 2f);
                row.Translation = sub;
            }
            row.Main = main;

            int captured = index;
            button.onClick.AddListener(delegate { OnRowClicked(captured); });
            return row;
        }

        /// <summary>Binary search for the last line that already started; the first line wins during an intro.</summary>
        private int IndexAt(long positionMs)
        {
            List<LyricLine> lines = _doc.Lines;
            int low = 0;
            int high = lines.Count - 1;
            int found = 0;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (lines[middle].StartMs <= positionMs)
                {
                    found = middle;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }
            return lines[0].StartMs > positionMs ? 0 : found;
        }

        private void ApplyStyles()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                Row row = _rows[i];
                Text main = row.Main;
                if (main == null) continue;
                bool current = i == _current;
                main.fontSize = current ? CurrentFontSize : IdleFontSize;
                if (row.Translation != null)
                {
                    row.Translation.color = current ? UiTheme.Text : UiTheme.TextDim;
                }
                if (!current && main.supportRichText)
                {
                    // 上一条高亮行带着彩色富文本离开时还原成纯文本，否则那一行会一直停在半唱状态。
                    main.supportRichText = false;
                    main.text = row.Line != null ? (row.Line.Text ?? string.Empty) : string.Empty;
                }
                main.color = current ? UiTheme.Accent : (i < _current ? SungText : UiTheme.TextDim);
            }
        }

        private void UpdateWordHighlight(Row row, LyricLine line, long positionMs)
        {
            if (row == null || row.Main == null || line == null) return;
            if (!line.HasWords)
            {
                if (row.Main.supportRichText)
                {
                    row.Main.supportRichText = false;
                    row.Main.text = line.Text ?? string.Empty;
                }
                return;
            }

            var builder = new StringBuilder();
            for (int i = 0; i < line.Words.Count; i++)
            {
                LyricWord word = line.Words[i];
                builder.Append("<color=#").Append(positionMs >= word.StartMs ? SungHex : UnsungHex).Append('>');
                builder.Append(word.Text);
                builder.Append("</color>");
            }
            row.Main.supportRichText = true;
            row.Main.color = Color.white; // 逐字颜色来自标签，行底色不能再叠一层
            row.Main.text = builder.ToString();
        }

        private void UpdateScrollTarget()
        {
            if (_scroll == null || _content == null || _rows.Count == 0) return;
            float viewportHeight = ((RectTransform)_scroll.transform).rect.height;
            if (viewportHeight <= 1f) return; // 布局还没跑过，下一帧再算

            float target = 0f;
            if (_current >= 0 && _current < _rowTops.Count)
            {
                float center = _rowTops[_current] + _rowHeights[_current] * 0.5f;
                // 内容顶对齐视口顶：内容上移 N 像素即 anchoredPosition.y = -N。
                target = viewportHeight * 0.5f - center;
            }
            float contentHeight = _rowTops[_rowTops.Count - 1] + _rowHeights[_rowHeights.Count - 1];
            float lowest = Mathf.Min(0f, viewportHeight - contentHeight);
            _targetY = Mathf.Clamp(target, lowest, 0f);
        }

        private void ApplyScrollMotion()
        {
            if (_content == null || _rows.Count == 0) return;
            if (Time.realtimeSinceStartup < _holdUntil) return;

            Vector2 position = _content.anchoredPosition;
            float next;
            if (_snap)
            {
                next = _targetY;
                _snap = false;
            }
            else
            {
                float factor = 1f - Mathf.Exp(-ScrollLerpRate * Time.unscaledDeltaTime);
                next = Mathf.Lerp(position.y, _targetY, factor);
                if (Mathf.Abs(next - _targetY) < 0.5f) next = _targetY;
            }
            if (!Mathf.Approximately(next, position.y))
            {
                position.y = next;
                _content.anchoredPosition = position;
            }
            _writtenY = _content.anchoredPosition.y;
        }

        private void DetectUserScroll()
        {
            if (_content == null) return;
            float now = Time.realtimeSinceStartup;
            if (now < _holdUntil) return;
            if (Mathf.Abs(_content.anchoredPosition.y - _writtenY) > 1f)
            {
                // 位置不是本组件写的 → 用户滚轮/拖拽翻歌词，暂停自动跟随，别把人拽回当前行。
                _holdUntil = now + ManualScrollHoldSeconds;
            }
        }

        private void OnRowClicked(int index)
        {
            try
            {
                if (_doc == null || index < 0 || index >= _doc.Lines.Count) return;
                LyricLine line = _doc.Lines[index];
                _holdUntil = 0f;
                _lastRebuildSeconds = -1f;
                _current = index;
                ApplyStyles();
                UpdateWordHighlight(_rows[index], line, line.StartMs);
                UpdateScrollTarget();
                _snap = true;
                ApplyScrollMotion();

                Action<long> seek = _seekToMs;
                if (seek != null) seek(line.StartMs);
            }
            catch (Exception e)
            {
                Log("lyrics: row click failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static string TranslationAt(LyricsDoc doc, int index)
        {
            if (doc.Translation == null || index < 0 || index >= doc.Translation.Count) return null;
            return doc.Translation[index];
        }

        private void DestroyRows()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                Row row = _rows[i];
                try
                {
                    if (row.Button != null) row.Button.onClick.RemoveAllListeners();
                    if (row.Rect != null) UnityEngine.Object.Destroy(row.Rect.gameObject);
                }
                catch (Exception e)
                {
                    Log("lyrics: row release failed: " + e.GetType().Name + ": " + e.Message);
                }
            }
            _rows.Clear();
            _rowTops.Clear();
            _rowHeights.Clear();
        }

        private void Log(string message)
        {
            Action<string> log = _log;
            if (log == null) return;
            try
            {
                log(message);
            }
            catch (Exception)
            {
                // 日志通道本身出错不能反过来打断歌词渲染。
            }
        }
    }
}
