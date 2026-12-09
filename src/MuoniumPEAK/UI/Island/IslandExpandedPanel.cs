using System;
using System.Collections.Generic;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI.Cover;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Island
{
    /// <summary>Every callback the expanded surface raises; the widget owns the behaviour behind them.</summary>
    internal sealed class IslandPanelHooks
    {
        internal Action<string> SearchChanged;
        internal Action<string> SearchSubmitted;
        internal Action<Track> ResultClicked;
        internal Action<Track> QueueClicked;
        internal Action<long> LyricClicked;
        internal Action Previous;
        internal Action Next;
        internal Action Stop;
    }

    /// <summary>
    /// Expanded state: quick search on the left, the first ten queue entries on the right, and the
    /// transport row underneath. Pure presentation, like the reference overlay: it paints what the
    /// owner hands it and reports clicks back.
    /// </summary>
    internal sealed class IslandExpandedPanel
    {
        internal const float Width = 660f;
        // 376 for the old four bands + 62 for the now-playing band (56 + 6 gap) on top.
        internal const float Height = 438f;
        internal const float GapBelowCapsule = 8f;

        private const float SidePadding = 12f;

        // Now-playing band: fixed cover slot, then title/artist, then the status word on the right.
        private const float NowPlayingTop = 10f;
        private const float NowPlayingHeight = 56f;
        private const int NowPlayingCoverRadius = 8;
        private const float NowPlayingTextLeft = NowPlayingHeight + 10f;
        private const float NowPlayingStateWidth = 76f;
        private const string NoTrackText = "无播放";
        private const string PlayingText = "播放中";
        private const string PausedText = "已暂停";
        private const float ResultRowHeight = 32f;
        private const float QueueRowHeight = 26f;
        private const int QueueLabelLimit = 10;

        // Row-level lyrics only: the per-word sweep belongs to the lyrics page, so equal heights and
        // a layout group are enough here and the scroll target stays a plain multiplication.
        private const float LyricRowHeight = 26f;
        private const float LyricRowSpacing = 4f;   // same spacing UiFactory gives the layout group

        private const int TabList = 0;
        private const int TabLyrics = 1;

        private const int CornerRadius = 18;

        private readonly List<Row> _resultRows = new List<Row>();
        private readonly List<Row> _queueRows = new List<Row>();
        private readonly List<Row> _lyricRows = new List<Row>();

        private IslandPanelHooks _hooks;
        private RectTransform _root;
        private CanvasGroup _group;
        private InputField _search;
        private Text _status;
        private ScrollRect _resultScroll;
        private RectTransform _resultContent;
        private ScrollRect _queueScroll;
        private RectTransform _queueContent;

        private RectTransform _listBody;
        private RectTransform _lyricsBody;
        private ScrollRect _lyricScroll;
        private RectTransform _lyricContent;
        private Text _lyricPlaceholder;
        private CoverView _cover;
        private Text _nowTitle;
        private Text _nowArtists;
        private Text _nowState;
        private Action<string> _log;
        private int _tab = TabList;
        private int _highlight = -1;
        private bool _scrollDirty;

        internal RectTransform Root { get { return _root; } }

        internal void Build(RectTransform parent, IslandPanelHooks hooks, Action<string> log)
        {
            _hooks = hooks;
            _log = log;

            GameObject go = UiFactory.NewObject("Expanded", parent);
            _root = (RectTransform)go.transform;
            _group = go.AddComponent<CanvasGroup>();
            _group.alpha = 0f;

            var background = UiFactory.ApplyRounded(go.AddComponent<Image>(), CornerRadius);
            background.color = UiTheme.Surface;
            background.raycastTarget = true;   // the panel itself must swallow clicks meant for the scrim

            BuildNowPlaying();
            BuildHeader();
            BuildStatus();
            BuildBody();
            BuildControls();

            go.SetActive(false);
        }

        /// <summary>
        /// Top band: cover, title/artist and the playback status word. The status is repainted from
        /// the live player state every frame by the owner, so it cannot latch on a missed event.
        /// </summary>
        private void BuildNowPlaying()
        {
            RectTransform band = Band("NowPlaying", NowPlayingTop, NowPlayingHeight, SidePadding, SidePadding);

            // CoverView stretches into its parent, so the parent rect is exactly the 56 px slot.
            RectTransform slot = UiFactory.NewRect("NowPlaying.Cover", band);
            slot.anchorMin = new Vector2(0f, 0.5f);
            slot.anchorMax = new Vector2(0f, 0.5f);
            slot.pivot = new Vector2(0f, 0.5f);
            slot.anchoredPosition = Vector2.zero;
            slot.sizeDelta = new Vector2(NowPlayingHeight, NowPlayingHeight);
            _cover = CoverView.Create(slot, NowPlayingCoverRadius, Log);

            _nowTitle = UiFactory.NewText("NowPlaying.Title", band, "未在播放", 16, TextAnchor.MiddleLeft, UiTheme.Text, true);
            UiFactory.Stretch(UiFactory.RectOf(_nowTitle), NowPlayingTextLeft, 4f, NowPlayingStateWidth + 8f, 28f);
            _nowTitle.horizontalOverflow = HorizontalWrapMode.Overflow;

            _nowArtists = UiFactory.NewText("NowPlaying.Artists", band, string.Empty, 13, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_nowArtists), NowPlayingTextLeft, 30f, NowPlayingStateWidth + 8f, 4f);
            _nowArtists.horizontalOverflow = HorizontalWrapMode.Overflow;

            _nowState = UiFactory.NewText("NowPlaying.State", band, NoTrackText, 13, TextAnchor.MiddleRight, UiTheme.TextDim, true);
            RectTransform stateRect = UiFactory.RectOf(_nowState);
            stateRect.anchorMin = new Vector2(1f, 0.5f);
            stateRect.anchorMax = new Vector2(1f, 0.5f);
            stateRect.pivot = new Vector2(1f, 0.5f);
            stateRect.anchoredPosition = Vector2.zero;
            stateRect.sizeDelta = new Vector2(NowPlayingStateWidth, 20f);
        }

        private void BuildHeader()
        {
            RectTransform band = Band("Header", 72f, 38f, SidePadding, SidePadding);

            _search = UiFactory.NewInputField("Search.Input", band, "搜索歌曲 / 歌手", OnSearchSubmitted);
            UiFactory.SliceX(UiFactory.RectOf(_search), 0f, 0.8f, 0f, 8f);
            _search.onValueChanged.AddListener(delegate (string text)
            {
                if (_hooks != null && _hooks.SearchChanged != null) _hooks.SearchChanged(text);
            });

            Button search = UiFactory.NewButton("Search.Button", band, "搜索", delegate
            {
                if (_search != null) OnSearchSubmitted(_search.text);
            }, 16);
            UiFactory.SliceX(UiFactory.RectOf(search), 0.81f, 1f, 0f, 0f);
        }

        /// <summary>Status line on the left, the two view tabs on the right: no extra band needed.</summary>
        private void BuildStatus()
        {
            RectTransform band = Band("Status", 114f, 18f, SidePadding, SidePadding);
            _status = UiFactory.NewText("Status.Text", band, "输入关键词开始搜索", 13, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.SliceX(UiFactory.RectOf(_status), 0f, 0.70f, 0f, 6f);
            _status.horizontalOverflow = HorizontalWrapMode.Overflow;

            Button list = UiFactory.NewButton("Status.Tab.List", band, "搜索 · 队列", delegate { SetTab(TabList); }, 12);
            UiFactory.SliceX(UiFactory.RectOf(list), 0.70f, 0.855f, 0f, 4f);

            Button lyrics = UiFactory.NewButton("Status.Tab.Lyrics", band, "歌词", delegate { SetTab(TabLyrics); }, 12);
            UiFactory.SliceX(UiFactory.RectOf(lyrics), 0.86f, 1f, 4f, 0f);
        }

        private void BuildBody()
        {
            RectTransform body = Band("Body", 138f, 236f, SidePadding, SidePadding);

            // Two stacked bodies share the same box; the tabs show exactly one of them, so search and
            // the queue keep their side-by-side split while the lyric list gets the full width.
            _listBody = UiFactory.NewRect("Body.List", body);
            UiFactory.Stretch(_listBody, 0f, 0f, 0f, 0f);

            RectTransform left = Column(_listBody, "Results", 0f, 0.545f, 0f, 6f, "搜索结果");
            _resultScroll = UiFactory.NewScrollView("Results.Scroll", left, out _resultContent);
            // NewScrollView leaves its own rect at the default zero size, and the viewport inside is
            // stretched to it, so the scroll has to be sized before it can show anything.
            UiFactory.Stretch(UiFactory.RectOf(_resultScroll), 0f, 18f, 0f, 0f);

            RectTransform right = Column(_listBody, "Queue", 0.555f, 1f, 6f, 0f, "队列 · 前 " + QueueLabelLimit);
            _queueScroll = UiFactory.NewScrollView("Queue.Scroll", right, out _queueContent);
            UiFactory.Stretch(UiFactory.RectOf(_queueScroll), 0f, 18f, 0f, 0f);

            BuildLyricsBody(body);
            SetTab(TabList);
        }

        private void BuildLyricsBody(RectTransform body)
        {
            _lyricsBody = UiFactory.NewRect("Body.Lyrics", body);
            UiFactory.Stretch(_lyricsBody, 0f, 0f, 0f, 0f);

            RectTransform column = Column(_lyricsBody, "Lyrics", 0f, 1f, 0f, 0f, "歌词 · 点击跳转");
            _lyricScroll = UiFactory.NewScrollView("Lyrics.Scroll", column, out _lyricContent);
            UiFactory.Stretch(UiFactory.RectOf(_lyricScroll), 0f, 18f, 0f, 0f);

            _lyricPlaceholder = UiFactory.NewText("Lyrics.Placeholder", column, "暂无歌词", 13, TextAnchor.MiddleCenter, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_lyricPlaceholder), 0f, 18f, 0f, 0f);
        }

        /// <summary>One titled column; the caller hangs the scroll under the caption it creates here.</summary>
        private RectTransform Column(RectTransform parent, string name, float xMin, float xMax, float leftPad, float rightPad, string caption)
        {
            GameObject go = UiFactory.NewObject(name, parent);
            var rect = (RectTransform)go.transform;
            UiFactory.SliceX(rect, xMin, xMax, leftPad, rightPad);

            Text label = UiFactory.NewText(name + ".Caption", rect, caption, 13, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Band((RectTransform)label.transform, 0f, 16f);
            return rect;
        }

        private void BuildControls()
        {
            RectTransform band = Band("Controls", 382f, 38f, SidePadding, SidePadding);

            Button previous = UiFactory.NewButton("Controls.Previous", band, "上一首", delegate
            {
                if (_hooks != null && _hooks.Previous != null) _hooks.Previous();
            }, 16);
            UiFactory.SliceX(UiFactory.RectOf(previous), 0f, 0.32f, 0f, 4f);

            Button next = UiFactory.NewButton("Controls.Next", band, "下一首", delegate
            {
                if (_hooks != null && _hooks.Next != null) _hooks.Next();
            }, 16);
            UiFactory.SliceX(UiFactory.RectOf(next), 0.325f, 0.645f, 4f, 4f);

            Button stop = UiFactory.NewButton("Controls.Stop", band, "停止", delegate
            {
                if (_hooks != null && _hooks.Stop != null) _hooks.Stop();
            }, 16);
            UiFactory.SliceX(UiFactory.RectOf(stop), 0.65f, 1f, 4f, 0f);
        }

        private RectTransform Band(string name, float top, float height, float leftPad, float rightPad)
        {
            GameObject go = UiFactory.NewObject(name, _root);
            var rect = (RectTransform)go.transform;
            UiFactory.Band(rect, top, height, leftPad, rightPad);
            return rect;
        }

        /// <summary>Fade plus a small settle; the capsule stays clickable behind it, so no geometry morph.</summary>
        internal void ApplyTransition(double progress)
        {
            if (_root == null) return;

            float p = Mathf.Clamp01((float)progress);
            bool active = p > 0.001f;
            if (_root.gameObject.activeSelf != active) _root.gameObject.SetActive(active);
            if (!active) return;

            if (_group != null) _group.alpha = p;
            float scale = 0.96f + 0.04f * p;
            _root.localScale = new Vector3(scale, scale, 1f);
        }

        internal void SetStatus(string message)
        {
            if (_status == null) return;
            _status.text = message ?? string.Empty;
        }

        /// <summary>Cover, title and artist of the track the player reports right now.</summary>
        internal void SetNowPlaying(Track track)
        {
            // null and "" both clear the slot back to its plate, so a track without artwork and no
            // track at all degrade to the same idle square instead of a stale picture.
            if (_cover != null) _cover.SetUrl(track == null ? null : track.CoverUrl);

            if (_nowTitle != null)
            {
                string title = track == null ? "未在播放" : Safe(track.Title, "未知曲目");
                if (!string.Equals(_nowTitle.text, title, StringComparison.Ordinal)) _nowTitle.text = title;
            }

            if (_nowArtists != null)
            {
                string artists = track == null ? string.Empty : Safe(track.Artists, string.Empty);
                if (!string.Equals(_nowArtists.text, artists, StringComparison.Ordinal)) _nowArtists.text = artists;
            }
        }

        /// <summary>Status word of the panel; painted from the live player state on every frame.</summary>
        internal void SetPlayingState(bool hasTrack, bool playing)
        {
            if (_nowState == null) return;

            bool isPlaying = hasTrack && playing;
            string status = !hasTrack ? NoTrackText : (isPlaying ? PlayingText : PausedText);
            if (!string.Equals(_nowState.text, status, StringComparison.Ordinal)) _nowState.text = status;

            Color color = isPlaying ? UiTheme.Accent : UiTheme.TextDim;
            if (_nowState.color != color) _nowState.color = color;
        }

        internal void ClearResults()
        {
            ClearRows(_resultRows);
        }

        internal void PopulateResults(IReadOnlyList<Track> tracks, string keyword)
        {
            ClearRows(_resultRows);
            if (_resultContent == null) return;

            int count = tracks == null ? 0 : tracks.Count;
            for (int i = 0; i < count; i++)
            {
                Track track = tracks[i];
                if (track == null) continue;
                AddRow(_resultRows, _resultContent, ResultRowHeight, track,
                    Safe(track.Title, "未知曲目"), Safe(track.Artists, "未知艺人"), FormatMs(track.DurationMs),
                    _hooks != null ? _hooks.ResultClicked : null);
            }

            if (_resultScroll != null) _resultScroll.verticalNormalizedPosition = 1f;
            if (count == 0) SetStatus(string.IsNullOrEmpty(keyword) ? "没有找到结果" : "没有找到结果：" + keyword);
            else SetStatus("找到 " + count + " 首（" + keyword + "）");
        }

        internal void PopulateQueue(IReadOnlyList<Track> queue, Track current, int limit)
        {
            ClearRows(_queueRows);
            if (_queueContent == null) return;

            int count = queue == null ? 0 : Mathf.Min(limit, queue.Count);
            if (count == 0)
            {
                Text empty = UiFactory.NewText("Queue.Empty", _queueContent, "队列为空", 13, TextAnchor.MiddleLeft, UiTheme.TextDim);
                var emptyRect = (RectTransform)empty.transform;
                emptyRect.anchorMin = new Vector2(0f, 1f);
                emptyRect.anchorMax = new Vector2(1f, 1f);
                emptyRect.pivot = new Vector2(0.5f, 1f);
                emptyRect.sizeDelta = new Vector2(0f, QueueRowHeight);
                UiFactory.MarkLayout(emptyRect, QueueRowHeight);
                _queueRows.Add(new Row { Body = empty.gameObject });
                return;
            }

            for (int i = 0; i < count; i++)
            {
                Track track = queue[i];
                if (track == null) continue;
                AddRow(_queueRows, _queueContent, QueueRowHeight, track,
                    (i + 1) + "  " + Safe(track.Title, "未知曲目"), Safe(track.Artists, string.Empty), string.Empty,
                    _hooks != null ? _hooks.QueueClicked : null);
            }

            if (_queueScroll != null) _queueScroll.verticalNormalizedPosition = 1f;
            HighlightCurrent(current);
        }

        /// <summary>Switches the body between the search/queue split and the lyric list.</summary>
        internal void SetTab(int tab)
        {
            _tab = tab;
            if (_listBody != null && _listBody.gameObject.activeSelf != (tab == TabList)) _listBody.gameObject.SetActive(tab == TabList);
            if (_lyricsBody != null && _lyricsBody.gameObject.activeSelf != (tab == TabLyrics)) _lyricsBody.gameObject.SetActive(tab == TabLyrics);
            if (tab == TabLyrics) _scrollDirty = true;   // an inactive rect has no size to scroll against
        }

        /// <summary>
        /// Rebuilds the lyric list for a new document. When there are no lines the list is hidden and
        /// the placeholder carries the reason, so "no lyrics" never looks like a rendering failure.
        /// </summary>
        internal void PopulateLyrics(LyricsDoc doc, string emptyStatus)
        {
            ClearRows(_lyricRows);
            _highlight = -1;
            _scrollDirty = true;
            if (_lyricContent == null) return;

            bool hasLines = doc != null && !doc.IsEmpty;
            if (_lyricScroll != null && _lyricScroll.gameObject.activeSelf != hasLines) _lyricScroll.gameObject.SetActive(hasLines);
            if (_lyricPlaceholder != null)
            {
                _lyricPlaceholder.enabled = !hasLines;
                _lyricPlaceholder.text = string.IsNullOrEmpty(emptyStatus) ? "暂无歌词" : emptyStatus;
            }

            if (!hasLines) return;

            List<LyricLine> lines = doc.Lines;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i] == null) continue;
                AddLyricRow(i, lines[i]);
            }

            if (_lyricScroll != null) _lyricScroll.verticalNormalizedPosition = 1f;
        }

        /// <summary>Row-level highlight; the scroll follows on the next layout, see <see cref="TickLyricsScroll"/>.</summary>
        internal void HighlightLyric(int index)
        {
            for (int i = 0; i < _lyricRows.Count; i++)
            {
                Row row = _lyricRows[i];
                if (row == null) continue;

                bool current = row.LineIndex == index;
                if (row.Background != null) row.Background.color = current ? UiTheme.RowCurrent : UiTheme.Row;
                if (row.Label != null) row.Label.color = current ? UiTheme.Accent : UiTheme.TextDim;
            }

            if (_highlight != index)
            {
                _highlight = index;
                _scrollDirty = true;
            }
        }

        /// <summary>
        /// Centres the current line. Retried while the list has no measurable height yet: the lyric
        /// body is inactive on the other tab and an inactive rect reports nothing to scroll against.
        /// </summary>
        internal void TickLyricsScroll()
        {
            if (!_scrollDirty) return;
            if (_lyricScroll == null) { _scrollDirty = false; return; }

            float viewHeight = ((RectTransform)_lyricScroll.transform).rect.height;
            if (viewHeight <= 1f) return;

            int count = _lyricRows.Count;
            if (count == 0) { _scrollDirty = false; return; }

            float contentHeight = count * LyricRowHeight + (count - 1) * LyricRowSpacing;
            float scrollable = contentHeight - viewHeight;
            if (scrollable <= 1f)
            {
                _lyricScroll.verticalNormalizedPosition = 1f;
                _scrollDirty = false;
                return;
            }

            int target = Mathf.Clamp(_highlight, 0, count - 1);
            float center = target * (LyricRowHeight + LyricRowSpacing) + LyricRowHeight * 0.5f;
            float offset = Mathf.Clamp(center - viewHeight * 0.5f, 0f, scrollable);
            _lyricScroll.verticalNormalizedPosition = 1f - offset / scrollable;
            _scrollDirty = false;
        }

        internal void HighlightCurrent(Track current)
        {
            Paint(_resultRows, current);
            Paint(_queueRows, current);
        }

        private void Paint(List<Row> rows, Track current)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                Row row = rows[i];
                if (row == null || row.Background == null) continue;
                row.Background.color = SameTrack(row.Entry, current) ? UiTheme.RowCurrent : UiTheme.Row;
            }
        }

        private void AddRow(List<Row> rows, RectTransform content, float height, Track track, string primary, string secondary, string trailing, Action<Track> click)
        {
            GameObject go = UiFactory.NewObject("Row." + rows.Count, content);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = new Vector2(0f, height);
            UiFactory.MarkLayout(rect, height);

            var image = go.AddComponent<Image>();
            image.color = UiTheme.Row;
            image.raycastTarget = true;

            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            colors.pressedColor = new Color(0.72f, 0.72f, 0.72f, 1f);
            colors.selectedColor = Color.white;
            button.colors = colors;

            Text title = UiFactory.NewText("Row.Primary", go.transform, primary, 14, TextAnchor.MiddleLeft, UiTheme.Text);
            UiFactory.SliceX(UiFactory.RectOf(title), 0f, 0.66f, 8f, 4f);

            if (!string.IsNullOrEmpty(secondary))
            {
                Text artists = UiFactory.NewText("Row.Secondary", go.transform, secondary, 12, TextAnchor.MiddleLeft, UiTheme.TextDim);
                UiFactory.SliceX(UiFactory.RectOf(artists), 0.66f, string.IsNullOrEmpty(trailing) ? 1f : 0.88f, 4f, 4f);
            }

            if (!string.IsNullOrEmpty(trailing))
            {
                Text tail = UiFactory.NewText("Row.Trailing", go.transform, trailing, 12, TextAnchor.MiddleRight, UiTheme.TextDim);
                UiFactory.SliceX(UiFactory.RectOf(tail), 0.88f, 1f, 4f, 8f);
            }

            if (click != null && track != null)
            {
                Track captured = track;
                button.onClick.AddListener(delegate { click(captured); });
            }

            rows.Add(new Row { Entry = track, Background = image, Body = go });
        }

        private void AddLyricRow(int index, LyricLine line)
        {
            GameObject go = UiFactory.NewObject("Lyric." + index, _lyricContent);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = new Vector2(0f, LyricRowHeight);
            UiFactory.MarkLayout(rect, LyricRowHeight);

            var image = go.AddComponent<Image>();
            image.color = UiTheme.Row;
            image.raycastTarget = true;

            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            Text label = UiFactory.NewText("Lyric.Text", go.transform, line.Text ?? string.Empty, 13, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(label), 8f, 0f, 8f, 0f);

            // The seek target is the line's own start, or its first word when the source gave yrc
            // timings — the same moment the capsule row switched to this line.
            long seekMs = line.HasWords && line.Words[0] != null ? line.Words[0].StartMs : line.StartMs;
            button.onClick.AddListener(delegate
            {
                Action<long> click = _hooks != null ? _hooks.LyricClicked : null;
                if (click != null) click(seekMs);
            });

            _lyricRows.Add(new Row { Background = image, Label = label, Body = go, LineIndex = index });
        }

        private static void ClearRows(List<Row> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                Row row = rows[i];
                if (row == null || row.Body == null) continue;
                try { UnityEngine.Object.Destroy(row.Body); } catch { }
            }
            rows.Clear();
        }

        /// <summary>Detaches the row lists from the widget so a late refresh cannot touch destroyed controls.</summary>
        internal void Clear()
        {
            // CoverView.Destroy unpins this view's cache entry and destroys its own rect; dropping the
            // GameObject alone would leave the sprite pinned forever.
            if (_cover != null)
            {
                try { _cover.Destroy(); }
                catch (Exception e) { Log("island: panel cover release failed: " + e.GetType().Name + ": " + e.Message); }
                _cover = null;
            }

            ClearRows(_resultRows);
            ClearRows(_queueRows);
            ClearRows(_lyricRows);
            _hooks = null;
            _search = null;
            _status = null;
            _resultScroll = null;
            _queueScroll = null;
            _resultContent = null;
            _queueContent = null;
            _listBody = null;
            _lyricsBody = null;
            _lyricScroll = null;
            _lyricContent = null;
            _lyricPlaceholder = null;
            _nowTitle = null;
            _nowArtists = null;
            _nowState = null;
            _root = null;
            _log = null;
        }

        private void OnSearchSubmitted(string text)
        {
            if (_hooks != null && _hooks.SearchSubmitted != null) _hooks.SearchSubmitted(text);
        }

        private void Log(string message)
        {
            try
            {
                if (_log != null) _log(message);
            }
            catch
            {
                // Logging must never break the panel.
            }
        }

        private static bool SameTrack(Track left, Track right)
        {
            if (left == null || right == null) return false;
            if (!string.Equals(left.Id, right.Id, StringComparison.Ordinal)) return false;
            return string.Equals(left.SourceId, right.SourceId, StringComparison.Ordinal)
                   || string.IsNullOrEmpty(left.SourceId) || string.IsNullOrEmpty(right.SourceId);
        }

        private static string Safe(string value, string fallback)
        {
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        private static string FormatMs(long milliseconds)
        {
            if (milliseconds < 0) milliseconds = 0;
            long seconds = milliseconds / 1000;
            return (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        }

        private sealed class Row
        {
            internal Track Entry;
            internal Image Background;
            internal GameObject Body;
            /// <summary>Lyric rows only: which document line this row paints.</summary>
            internal Text Label;
            internal int LineIndex;
        }
    }
}
