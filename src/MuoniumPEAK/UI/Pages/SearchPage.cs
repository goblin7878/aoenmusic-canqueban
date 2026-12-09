using System;
using System.Collections.Generic;
using System.Threading;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI.Cover;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Pages
{
    /// <summary>
    /// Search page: query field, result count and the clickable result list. The page owns its own
    /// request lifetime, so leaving the tab (or tearing the panel down) cancels the search instead
    /// of letting a late reply write into a hidden control.
    /// </summary>
    internal sealed class SearchPage : IPlayerPage
    {
        private const float RowHeight = 56f;
        private const int SearchLimit = 30;
        private const string EmptyHint = "输入关键词后回车";

        /// <summary>Artwork square on the left of every row, and the inset that centers it vertically.</summary>
        private const float RowCoverSize = 32f;
        private const int RowCoverRadius = 8;
        private const float RowCoverLeft = 12f;
        /// <summary>Where the title starts: cover inset + cover + gap.</summary>
        private const float RowTextLeft = 52f;

        private readonly List<ResultRow> _rows = new List<ResultRow>();
        /// <summary>Rows taken off screen by a new result set; rebound instead of rebuilt.</summary>
        private readonly List<ResultRow> _spare = new List<ResultRow>();

        private PlayerPageContext _context;
        private InputField _input;
        private Text _count;
        private ScrollRect _scroll;
        private RectTransform _content;
        private CancellationTokenSource _cts;

        public void Build(RectTransform parent, PlayerPageContext context)
        {
            _context = context;

            RectTransform bar = UiFactory.NewBand("Search.Bar", parent, 0f, 40f, 0f, 0f);
            _input = UiFactory.NewInputField("Search.Field", bar, "搜索歌曲 / 歌手", OnSubmitted);
            UiFactory.SliceX(UiFactory.RectOf(_input), 0f, 0.8f, 0f, 8f);

            Button submit = UiFactory.NewButton("Search.Submit", bar, "搜索", OnClicked, UiTheme.FontBody);
            UiFactory.SliceX(UiFactory.RectOf(submit), 0.81f, 1f, 0f, 0f);

            RectTransform countBand = UiFactory.NewBand("Search.Count", parent, 48f, 22f, 0f, 0f);
            _count = UiFactory.NewText("Search.Count.Text", countBand, EmptyHint, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_count), 0f, 0f, 0f, 0f);

            RectTransform listBand = UiFactory.NewFill("Search.List", parent, 76f, 0f, 0f, 0f);
            Image background = UiFactory.NewPanel("Search.List.Background", listBand, UiTheme.Surface, UiTheme.RadiusPanel);
            UiFactory.Stretch(UiFactory.RectOf(background), 0f, 0f, 0f, 0f);

            _scroll = UiFactory.NewScrollView("Search.Scroll", listBand, out _content);
            UiFactory.Stretch(UiFactory.RectOf(_scroll), 8f, 8f, 8f, 8f);

            context.AddCleanup(Release);
        }

        public void Refresh(PlayerPageContext context)
        {
            try
            {
                // The home page asks for a query instead of calling this page directly, so the two
                // pages never know each other's types. The request is consumed here, on the frame
                // the shell switched the tab in.
                if (context != null && context.PendingKeyword != null)
                {
                    string keyword = context.PendingKeyword;
                    context.PendingKeyword = null;
                    if (_input != null) _input.text = keyword;
                    RunSearch();
                    return;
                }
                HighlightCurrent();
            }
            catch (Exception e)
            {
                Report("refresh failed", e);
            }
        }

        private void OnSubmitted(string keyword)
        {
            RunSearch();
        }

        private void OnClicked()
        {
            RunSearch();
        }

        private void RunSearch()
        {
            try
            {
                string keyword = _input != null ? (_input.text ?? string.Empty).Trim() : string.Empty;
                if (keyword.Length == 0)
                {
                    SetStatus("请输入搜索关键词");
                    return;
                }
                SearchAsync(keyword);
            }
            catch (Exception e)
            {
                Report("dispatch failed", e);
            }
        }

        private async void SearchAsync(string keyword)
        {
            PlayerPageContext context = _context;
            if (context == null) return;

            IMusicSource source = context.ActiveSource;
            if (source == null)
            {
                SetStatus("没有可用音源");
                return;
            }

            CancelSearch();
            CancellationTokenSource cts;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
            }
            catch (ObjectDisposedException)
            {
                // Panel already torn down: nothing to search for.
                return;
            }

            _cts = cts;
            SetStatus("搜索中…");
            SetCount("搜索中…");

            try
            {
                IReadOnlyList<Track> found = await source.SearchAsync(keyword, SearchLimit, cts.Token);
                if (cts.IsCancellationRequested) return;
                IReadOnlyList<Track> snapshot = found;
                string echoed = keyword;
                context.Pump.Post(delegate { Populate(snapshot, echoed); });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer search.
            }
            catch (Exception e)
            {
                Report("request failed", e);
                if (cts.IsCancellationRequested) return;
                string message = e.Message;
                context.Pump.Post(delegate
                {
                    SetStatus("搜索失败：" + message);
                    SetCount("搜索失败");
                });
            }
            finally
            {
                if (ReferenceEquals(_cts, cts)) _cts = null;
                try { cts.Dispose(); } catch { }
            }
        }

        private void CancelSearch()
        {
            CancellationTokenSource cts = _cts;
            _cts = null;
            if (cts == null) return;
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch (Exception e)
            {
                Report("cancel failed", e);
            }
        }

        private void Populate(IReadOnlyList<Track> tracks, string keyword)
        {
            try
            {
                RecycleRows();
                if (_content == null) return;

                int count = tracks == null ? 0 : tracks.Count;
                for (int i = 0; i < count; i++)
                {
                    Track track = tracks[i];
                    if (track == null) continue;
                    _rows.Add(Bind(RentRow(), track, i));
                }

                if (_scroll != null) _scroll.verticalNormalizedPosition = 1f;
                SetCount(count == 0 ? "没有结果：" + keyword : "共 " + count + " 首（" + keyword + "）");
                SetStatus(count == 0 ? "没有找到结果：" + keyword : "找到 " + count + " 首（" + keyword + "）");
                HighlightCurrent();
            }
            catch (Exception e)
            {
                Report("populate failed", e);
            }
        }

        /// <summary>
        /// Builds one row shell: the clickable band, the 32 px artwork slot and the three text bands.
        /// Content arrives through <see cref="Bind"/>, so a reused row allocates nothing.
        /// </summary>
        private ResultRow CreateRow()
        {
            RectTransform rect = UiFactory.NewRect("Row", _content);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = new Vector2(0f, RowHeight);
            UiFactory.MarkLayout(rect, RowHeight);

            Image image = UiFactory.ApplyRounded(rect.gameObject.AddComponent<Image>(), 6);
            image.color = UiTheme.Row;
            image.raycastTarget = true;

            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            colors.pressedColor = new Color(0.72f, 0.72f, 0.72f, 1f);
            colors.selectedColor = Color.white;
            button.colors = colors;

            // A fixed-size slot of its own: the rounded mask therefore has a resolved rect at build
            // time and no layout pass has to run before the artwork becomes visible.
            RectTransform slot = UiFactory.NewRect("Row.Cover", rect);
            UiFactory.Place(slot, RowCoverLeft, (RowHeight - RowCoverSize) * 0.5f, RowCoverSize, RowCoverSize);
            CoverView cover = CoverRounded.AttachCover(slot, RowCoverRadius, LogCover);

            Text title = UiFactory.NewText("Row.Title", rect, string.Empty, UiTheme.FontBody, TextAnchor.MiddleLeft, UiTheme.Text);
            UiFactory.SliceX(UiFactory.RectOf(title), 0f, 0.62f, RowTextLeft, 4f);

            Text artists = UiFactory.NewText("Row.Artists", rect, string.Empty, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.SliceX(UiFactory.RectOf(artists), 0.62f, 0.88f, 4f, 4f);

            Text duration = UiFactory.NewText("Row.Duration", rect, string.Empty, UiTheme.FontCaption, TextAnchor.MiddleRight, UiTheme.TextDim);
            UiFactory.SliceX(UiFactory.RectOf(duration), 0.88f, 1f, 4f, 12f);

            var row = new ResultRow
            {
                Rect = rect,
                Background = image,
                Title = title,
                Artists = artists,
                Duration = duration,
                Cover = cover,
            };

            // The click reads the row's current entry, so a rebound row plays the track it shows.
            button.onClick.AddListener(delegate { OnRowClicked(row.Entry); });
            return row;
        }

        /// <summary>Next row off the spare pool, or a fresh shell. Front-first keeps visual order.</summary>
        private ResultRow RentRow()
        {
            if (_spare.Count == 0) return CreateRow();

            ResultRow row = _spare[0];
            _spare.RemoveAt(0);
            if (row.Rect != null) row.Rect.gameObject.SetActive(true);
            return row;
        }

        /// <summary>Points a row at a track: text, highlight and artwork URL only, never the objects.</summary>
        private ResultRow Bind(ResultRow row, Track track, int index)
        {
            row.Entry = track;
            if (row.Rect != null) row.Rect.name = "Row." + index;
            if (row.Title != null) row.Title.text = UiFactory.SafeText(track.Title, "未知曲目");
            if (row.Artists != null) row.Artists.text = UiFactory.SafeText(track.Artists, "未知艺人");
            if (row.Duration != null) row.Duration.text = UiFactory.FormatMs(track.DurationMs);
            if (row.Background != null) row.Background.color = UiTheme.Row;
            // Scroll reuse swaps the picture through the view's own cache claim: a hit repaints from
            // memory, a miss keeps the empty slot until the download lands.
            if (row.Cover != null) row.Cover.SetUrl(track.CoverUrl);
            return row;
        }

        private void OnRowClicked(Track track)
        {
            try
            {
                if (track == null || _context == null) return;
                if (_context.PlayTrack == null)
                {
                    SetStatus("播放器不可用");
                    return;
                }
                _context.PlayTrack(track);
                Highlight(track);
            }
            catch (Exception e)
            {
                Report("row click failed", e);
            }
        }

        /// <summary>
        /// Takes the visible rows off screen without destroying them, so the next result set rebinds
        /// the same objects. Clearing the cover URL also hands the cache claim back: an off-screen row
        /// must not pin a sprite nothing is showing.
        /// </summary>
        private void RecycleRows()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                ResultRow row = _rows[i];
                if (row == null) continue;
                row.Entry = null;
                if (row.Cover != null) row.Cover.SetUrl(null);
                if (row.Rect != null) row.Rect.gameObject.SetActive(false);
                _spare.Add(row);
            }
            _rows.Clear();
        }

        /// <summary>Page teardown: every view unpins its cover and every row object dies.</summary>
        private void DestroyRows()
        {
            for (int i = 0; i < _rows.Count; i++) DestroyRow(_rows[i]);
            _rows.Clear();
            for (int i = 0; i < _spare.Count; i++) DestroyRow(_spare[i]);
            _spare.Clear();
        }

        private static void DestroyRow(ResultRow row)
        {
            if (row == null) return;
            row.Entry = null;
            // CoverView.Destroy is what unpins the cached sprite; a row destroyed without it would
            // keep its artwork pinned for the life of the process.
            if (row.Cover != null)
            {
                row.Cover.Destroy();
                row.Cover = null;
            }
            if (row.Rect != null) UnityEngine.Object.Destroy(row.Rect.gameObject);
            row.Rect = null;
            row.Background = null;
            row.Title = null;
            row.Artists = null;
            row.Duration = null;
        }

        private void LogCover(string message)
        {
            try
            {
                if (_context != null && _context.Log != null) _context.Log(message);
            }
            catch
            {
                // A cover log line must never break the page.
            }
        }

        private void HighlightCurrent()
        {
            Track current = null;
            try
            {
                if (_context != null && _context.Player != null) current = _context.Player.Current;
            }
            catch (Exception e)
            {
                Report("current read failed", e);
            }
            Highlight(current);
        }

        private void Highlight(Track current)
        {
            try
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    ResultRow row = _rows[i];
                    if (row == null || row.Background == null) continue;
                    row.Background.color = SameTrack(row.Entry, current) ? UiTheme.RowCurrent : UiTheme.Row;
                }
            }
            catch (Exception e)
            {
                Report("highlight failed", e);
            }
        }

        private static bool SameTrack(Track left, Track right)
        {
            if (left == null || right == null) return false;
            if (!string.Equals(left.Id, right.Id, StringComparison.Ordinal)) return false;
            return string.Equals(left.SourceId, right.SourceId, StringComparison.Ordinal)
                || string.IsNullOrEmpty(left.SourceId) || string.IsNullOrEmpty(right.SourceId);
        }

        private void SetStatus(string message)
        {
            try
            {
                if (_context != null && _context.SetStatus != null) _context.SetStatus(message);
            }
            catch (Exception e)
            {
                Report("status write failed", e);
            }
        }

        private void SetCount(string message)
        {
            try
            {
                if (_count != null) _count.text = message ?? string.Empty;
            }
            catch (Exception e)
            {
                Report("count write failed", e);
            }
        }

        private void Release()
        {
            CancelSearch();
            DestroyRows();
        }

        private void Report(string what, Exception e)
        {
            try
            {
                if (_context != null && _context.Log != null) _context.Log("search page: " + what + ": " + e.GetType().Name + ": " + e.Message);
            }
            catch
            {
                // Logging must never break the page.
            }
        }

        private sealed class ResultRow
        {
            internal Track Entry;
            internal RectTransform Rect;
            internal Image Background;
            internal Text Title;
            internal Text Artists;
            internal Text Duration;
            internal CoverView Cover;
        }
    }
}
