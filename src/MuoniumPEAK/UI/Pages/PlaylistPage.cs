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
    /// Playlist detail: the tracks of the entry the home page picked (a playlist, the liked list, or
    /// the daily recommendation). It reuses the search page's row and scroll construction so both
    /// lists read the same, and it owns its request lifetime: opening another entry, leaving the
    /// panel or destroying the window cancels the in-flight fetch instead of letting a late reply
    /// write into a torn-down control.
    ///
    /// Loaded track lists are cached per entry key, so going back to the home page and returning
    /// costs no request; 「刷新」 drops that entry's cache and re-fetches.
    /// </summary>
    internal sealed class PlaylistPage : IPlayerPage
    {
        private const float RowHeight = 56f;

        /// <summary>Artwork square on the left of every row, and the inset that centers it vertically.</summary>
        private const float RowCoverSize = 32f;
        private const int RowCoverRadius = 8;
        private const float RowCoverLeft = 12f;
        /// <summary>Where the title starts: cover inset + cover + gap.</summary>
        private const float RowTextLeft = 52f;

        private const string DailyKind = "daily";
        private const string BackLabel = "← 返回首页";
        private const string NoSelectionText = "未选择歌单，回首页点一个歌单进入";
        private const string NoLibraryText = "未接入曲库";
        private const string EmptyTracksText = "这个歌单还没有曲目";
        private const string ReadingText = "读取曲目…";

        private const int StateIdle = 0;
        private const int StateLoading = 1;
        private const int StateLoaded = 2;
        private const int StateFailed = 3;

        private static readonly IReadOnlyList<Track> NoTracks = new Track[0];

        private readonly List<ResultRow> _rows = new List<ResultRow>();
        /// <summary>Rows taken off screen by another entry; rebound instead of rebuilt.</summary>
        private readonly List<ResultRow> _spare = new List<ResultRow>();
        private readonly Dictionary<string, IReadOnlyList<Track>> _cache =
            new Dictionary<string, IReadOnlyList<Track>>(StringComparer.Ordinal);

        private PlayerPageContext _context;
        private Text _title;
        private Text _state;
        private Button _refresh;
        private ScrollRect _scroll;
        private RectTransform _content;
        private CancellationTokenSource _cts;
        private LibrarySelection _selection;
        private string _paintedKey;
        private int _loadState;

        public void Build(RectTransform parent, PlayerPageContext context)
        {
            _context = context;

            RectTransform bar = UiFactory.NewBand("Playlist.Bar", parent, 0f, 40f, 0f, 0f);

            Button back = UiFactory.NewButton("Playlist.Back", bar, BackLabel, OnBackClicked, UiTheme.FontCaption);
            RectTransform backRect = UiFactory.RectOf(back);
            backRect.anchorMin = new Vector2(0f, 0f);
            backRect.anchorMax = new Vector2(0f, 1f);
            backRect.pivot = new Vector2(0f, 0.5f);
            backRect.offsetMin = new Vector2(0f, 2f);
            backRect.offsetMax = new Vector2(128f, -2f);

            _title = UiFactory.NewText("Playlist.Title", bar, "歌单", UiTheme.FontTitle, TextAnchor.MiddleLeft, UiTheme.Text, true);
            UiFactory.Stretch(UiFactory.RectOf(_title), 136f, 0f, 104f, 0f);

            _refresh = UiFactory.NewButton("Playlist.Refresh", bar, "刷新", OnRefreshClicked, UiTheme.FontCaption);
            UiFactory.PinRight(UiFactory.RectOf(_refresh), 96f, 2f, 2f);

            RectTransform stateBand = UiFactory.NewBand("Playlist.State", parent, 44f, 24f, 0f, 0f);
            _state = UiFactory.NewText("Playlist.State.Text", stateBand, NoSelectionText, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_state), 0f, 0f, 0f, 0f);

            RectTransform listBand = UiFactory.NewFill("Playlist.List", parent, 74f, 0f, 0f, 0f);
            Image background = UiFactory.NewPanel("Playlist.List.Background", listBand, UiTheme.Surface, UiTheme.RadiusPanel);
            UiFactory.Stretch(UiFactory.RectOf(background), 0f, 0f, 0f, 0f);

            _scroll = UiFactory.NewScrollView("Playlist.Scroll", listBand, out _content);
            UiFactory.Stretch(UiFactory.RectOf(_scroll), 8f, 8f, 8f, 8f);

            context.AddCleanup(Release);
        }

        /// <summary>Points the page at one library entry; the next Refresh paints or fetches it.</summary>
        internal void Open(LibrarySelection selection)
        {
            try
            {
                if (selection == null) return;
                _selection = selection;
                _loadState = StateIdle;
                _paintedKey = null;
                if (_title != null) _title.text = UiFactory.SafeText(selection.Name, "歌单");
                SetState(ReadingText);
            }
            catch (Exception e)
            {
                Report("open failed", e);
            }
        }

        public void Refresh(PlayerPageContext context)
        {
            try
            {
                if (context == null || _content == null) return;

                LibrarySelection selection = _selection;
                if (selection == null)
                {
                    SetState(NoSelectionText);
                    return;
                }

                if (_title != null) _title.text = UiFactory.SafeText(selection.Name, "歌单");

                string key = KeyOf(selection);
                IReadOnlyList<Track> cached;
                if (_cache.TryGetValue(key, out cached))
                {
                    _loadState = StateLoaded;
                    Paint(key, cached);
                    return;
                }

                if (_loadState == StateIdle) BeginLoad(context.Library, selection);
            }
            catch (Exception e)
            {
                Report("refresh failed", e);
            }
        }

        private void OnBackClicked()
        {
            try
            {
                CancelRequest();
                PlayerPageContext context = _context;
                if (context == null || context.OpenHome == null) return;
                context.OpenHome();
            }
            catch (Exception e)
            {
                Report("back failed", e);
            }
        }

        private void OnRefreshClicked()
        {
            try
            {
                LibrarySelection selection = _selection;
                PlayerPageContext context = _context;
                if (selection == null || context == null) return;

                // Only this entry is invalidated; the list on screen stays until the new one lands.
                _cache.Remove(KeyOf(selection));
                _loadState = StateIdle;
                BeginLoad(context.Library, selection);
            }
            catch (Exception e)
            {
                Report("refresh click failed", e);
            }
        }

        private void BeginLoad(ILibrarySource library, LibrarySelection selection)
        {
            PlayerPageContext context = _context;
            if (context == null || selection == null) return;
            if (library == null)
            {
                _loadState = StateFailed;
                SetState(NoLibraryText);
                SetStatus(NoLibraryText);
                SetRefreshEnabled(false);
                return;
            }
            if (_loadState == StateLoading) return;

            CancelRequest();
            CancellationTokenSource cts;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            string key = KeyOf(selection);
            _cts = cts;
            _loadState = StateLoading;
            SetState(ReadingText);
            SetRefreshEnabled(false);
            LoadAsync(library, selection, key, cts);
        }

        private async void LoadAsync(ILibrarySource library, LibrarySelection selection, string key, CancellationTokenSource cts)
        {
            try
            {
                IReadOnlyList<Track> tracks = IsDaily(selection)
                    ? await library.GetDailyRecommendAsync(cts.Token)
                    : await library.GetPlaylistTracksAsync(selection.PlaylistId, cts.Token);
                if (cts.IsCancellationRequested) return;
                IReadOnlyList<Track> snapshot = tracks;
                PlayerPageContext context = _context;
                if (context == null) return;
                context.Pump.Post(delegate { Apply(key, snapshot); });
            }
            catch (OperationCanceledException)
            {
                // Superseded by another entry, a refresh or a teardown.
            }
            catch (Exception e)
            {
                Report("track request failed", e);
                if (cts.IsCancellationRequested) return;
                PlayerPageContext context = _context;
                if (context == null) return;
                string message = e.Message;
                context.Pump.Post(delegate { ApplyFailure(message); });
            }
            finally
            {
                if (ReferenceEquals(_cts, cts)) _cts = null;
                try { cts.Dispose(); } catch { }
            }
        }

        private void Apply(string key, IReadOnlyList<Track> tracks)
        {
            try
            {
                _cache[key] = tracks ?? NoTracks;
                _loadState = StateLoaded;
                LibrarySelection selection = _selection;
                if (selection == null || !string.Equals(KeyOf(selection), key, StringComparison.Ordinal)) return;
                _paintedKey = null;
                Paint(key, _cache[key]);
            }
            catch (Exception e)
            {
                Report("apply failed", e);
            }
        }

        /// <summary>A failed request keeps the previous list: only the state line and the panel status move.</summary>
        private void ApplyFailure(string message)
        {
            try
            {
                _loadState = StateFailed;
                SetRefreshEnabled(true);
                SetState("加载失败：" + message);
                SetStatus("歌单加载失败：" + message);
            }
            catch (Exception e)
            {
                Report("failure apply failed", e);
            }
        }

        private void Paint(string key, IReadOnlyList<Track> tracks)
        {
            if (string.Equals(_paintedKey, key, StringComparison.Ordinal))
            {
                HighlightCurrent();
                return;
            }

            _paintedKey = key;
            RecycleRows();

            int count = tracks == null ? 0 : tracks.Count;
            for (int i = 0; i < count; i++)
            {
                Track track = tracks[i];
                if (track == null) continue;
                _rows.Add(Bind(RentRow(), track, i));
            }

            if (_scroll != null) _scroll.verticalNormalizedPosition = 1f;
            SetState(count == 0 ? EmptyTracksText : "共 " + count + " 首");
            SetRefreshEnabled(true);
            HighlightCurrent();
        }

        /// <summary>
        /// The search page's row shell, verbatim: one clickable band with a 32 px artwork slot on the
        /// left and title / artists / duration to its right. Content arrives through <see cref="Bind"/>.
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
            CoverView cover = CoverRounded.AttachCover(slot, RowCoverRadius, Log);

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
            // Reopening an entry swaps the picture through the view's own cache claim: a hit repaints
            // from memory, a miss keeps the empty slot until the download lands.
            if (row.Cover != null) row.Cover.SetUrl(track.CoverUrl);
            return row;
        }

        /// <summary>
        /// The shell's play seam already does the two steps this page owes: Enqueue([track], false)
        /// then PlayAsync, so the page never touches the player directly.
        /// </summary>
        private void OnRowClicked(Track track)
        {
            try
            {
                PlayerPageContext context = _context;
                if (track == null || context == null) return;
                if (context.PlayTrack == null)
                {
                    SetStatus("播放器不可用");
                    return;
                }
                context.PlayTrack(track);
                Highlight(track);
            }
            catch (Exception e)
            {
                Report("row click failed", e);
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
            for (int i = 0; i < _rows.Count; i++)
            {
                ResultRow row = _rows[i];
                if (row == null || row.Background == null) continue;
                row.Background.color = SameTrack(row.Entry, current) ? UiTheme.RowCurrent : UiTheme.Row;
            }
        }

        private static bool SameTrack(Track left, Track right)
        {
            if (left == null || right == null) return false;
            if (!string.Equals(left.Id, right.Id, StringComparison.Ordinal)) return false;
            return string.Equals(left.SourceId, right.SourceId, StringComparison.Ordinal)
                || string.IsNullOrEmpty(left.SourceId) || string.IsNullOrEmpty(right.SourceId);
        }

        /// <summary>
        /// Takes the visible rows off screen without destroying them, so another entry rebinds the same
        /// objects. Clearing the cover URL also hands the cache claim back: an off-screen row must not
        /// pin a sprite nothing is showing.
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

        private static string KeyOf(LibrarySelection selection)
        {
            if (selection == null) return string.Empty;
            return (selection.Kind ?? string.Empty) + "|" + (selection.PlaylistId ?? string.Empty);
        }

        private static bool IsDaily(LibrarySelection selection)
        {
            if (selection == null) return false;
            return string.Equals(selection.Kind, DailyKind, StringComparison.Ordinal)
                || string.IsNullOrEmpty(selection.PlaylistId);
        }

        private void SetState(string message)
        {
            try
            {
                if (_state != null) _state.text = message ?? string.Empty;
            }
            catch (Exception e)
            {
                Report("state write failed", e);
            }
        }

        private void SetRefreshEnabled(bool enabled)
        {
            try
            {
                if (_refresh != null) _refresh.interactable = enabled;
            }
            catch (Exception e)
            {
                Report("refresh toggle failed", e);
            }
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

        private void CancelRequest()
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

        private void Release()
        {
            CancelRequest();
            DestroyRows();
            _cache.Clear();
            _paintedKey = null;
            _selection = null;
            _loadState = StateIdle;
        }

        private void Log(string message)
        {
            try
            {
                if (_context != null && _context.Log != null) _context.Log(message);
            }
            catch
            {
                // Logging must never break the page.
            }
        }

        private void Report(string what, Exception e)
        {
            Log("playlist page: " + what + ": " + e.GetType().Name + ": " + e.Message);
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
