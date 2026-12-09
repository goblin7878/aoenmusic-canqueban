using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI.Cover;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Pages
{
    /// <summary>
    /// Home page, "我的音乐": the user's own library in three segments — 我喜欢的音乐 pinned on top,
    /// then 我的歌单 (created + collected) and 每日推荐. Every row is a <see cref="PlaylistBrief"/>
    /// handed back to the shell, which opens the playlist page; this page never fetches tracks and
    /// never knows which page shows them.
    ///
    /// The playlist list is cached for the life of the window: switching tabs re-renders from the
    /// cache instead of re-requesting, and 「刷新」 is the only thing that drops it. A failed request
    /// leaves the previous list on screen and only moves the state line.
    /// </summary>
    internal sealed class HomePage : IPlayerPage
    {
        private const float RowHeight = 52f;
        private const float CaptionHeight = 26f;
        private const float HintHeight = 28f;

        /// <summary>Artwork square on the left of every playlist row, and the inset that centers it.</summary>
        private const float RowCoverSize = 32f;
        private const int RowCoverRadius = 8;
        private const float RowCoverLeft = 12f;
        /// <summary>Where the row label starts: cover inset + cover + gap.</summary>
        private const float RowTextLeft = 52f;

        private const int StateIdle = 0;
        private const int StateLoading = 1;
        private const int StateLoaded = 2;
        private const int StateFailed = 3;

        private const string LibraryKindLiked = "liked";
        private const string LibraryKindDaily = "daily";
        private const string DailyName = "每日推荐";

        private const string NoLibraryText = "未接入曲库";
        private const string NoCredentialText = "未登录，登录后可见歌单与收藏";
        private const string NoPlaylistText = "曲库里还没有歌单";
        private const string ReadingText = "正在读取曲库…";

        private readonly List<GameObject> _entries = new List<GameObject>();
        /// <summary>Live row views; each one must be destroyed explicitly to release its cache pin.</summary>
        private readonly List<CoverView> _covers = new List<CoverView>();

        private PlayerPageContext _context;
        private RectTransform _content;
        private Text _state;
        private Button _refresh;
        private CancellationTokenSource _cts;
        private IReadOnlyList<PlaylistBrief> _playlists;
        private int _loadState;
        private bool _gateLoggedIn;
        private string _painted;

        public void Build(RectTransform parent, PlayerPageContext context)
        {
            _context = context;

            RectTransform bar = UiFactory.NewBand("Home.Bar", parent, 0f, 40f, 0f, 0f);
            Text title = UiFactory.NewText("Home.Bar.Title", bar, "我的音乐", UiTheme.FontTitle, TextAnchor.MiddleLeft, UiTheme.Text, true);
            UiFactory.Stretch(UiFactory.RectOf(title), 0f, 0f, 96f, 0f);

            _refresh = UiFactory.NewButton("Home.Bar.Refresh", bar, "刷新", OnRefreshClicked, UiTheme.FontCaption);
            UiFactory.PinRight(UiFactory.RectOf(_refresh), 96f, 2f, 2f);

            RectTransform stateBand = UiFactory.NewBand("Home.State", parent, 44f, 24f, 0f, 0f);
            _state = UiFactory.NewText("Home.State.Text", stateBand, ReadingText, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_state), 0f, 0f, 0f, 0f);

            RectTransform listBand = UiFactory.NewFill("Home.Library", parent, 74f, 0f, 0f, 0f);
            Image background = UiFactory.NewPanel("Home.Library.Background", listBand, UiTheme.Surface, UiTheme.RadiusPanel);
            UiFactory.Stretch(UiFactory.RectOf(background), 0f, 0f, 0f, 0f);

            ScrollRect scroll = UiFactory.NewScrollView("Home.Library.Scroll", listBand, out _content);
            UiFactory.Stretch(UiFactory.RectOf(scroll), 8f, 8f, 8f, 8f);

            context.AddCleanup(Release);
        }

        public void Refresh(PlayerPageContext context)
        {
            try
            {
                if (context == null || _content == null) return;

                ILibrarySource library = context.Library;
                if (library == null)
                {
                    _loadState = StateIdle;
                    PaintNoLibrary();
                    return;
                }

                // The self-check is the authority on whether a library request is worth making; it
                // lands asynchronously and can flip later (manual login, rejected cookie).
                bool loggedIn = context.AccountChecked ? context.AccountLoggedIn : SafeHasCredential(library);
                if (loggedIn != _gateLoggedIn)
                {
                    // The gate moved: whatever was cached under the old verdict is no longer trusted.
                    _gateLoggedIn = loggedIn;
                    CancelRequest();
                    _loadState = StateIdle;
                    _painted = null;
                }

                if (!loggedIn)
                {
                    PaintNoCredential();
                    return;
                }

                if (_loadState == StateIdle) BeginLoad(library, false);
            }
            catch (Exception e)
            {
                Report("refresh failed", e);
            }
        }

        private void OnRefreshClicked()
        {
            try
            {
                ILibrarySource library = _context != null ? _context.Library : null;
                _painted = null;
                _loadState = StateIdle;
                if (library == null)
                {
                    PaintNoLibrary();
                    return;
                }
                BeginLoad(library, true);
            }
            catch (Exception e)
            {
                Report("refresh click failed", e);
            }
        }

        private void BeginLoad(ILibrarySource library, bool force)
        {
            PlayerPageContext context = _context;
            if (context == null || library == null) return;

            // Cached for the life of the window: a tab switch must not repeat the request. Only
            // 「刷新」 (force) skips the cache.
            if (!force)
            {
                if (_playlists != null)
                {
                    _loadState = StateLoaded;
                    PaintLibrary();
                    return;
                }
                if (_loadState == StateLoading) return;
            }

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

            _cts = cts;
            _loadState = StateLoading;
            SetState(ReadingText);
            SetRefreshEnabled(false);
            LoadAsync(library, cts);
        }

        private async void LoadAsync(ILibrarySource library, CancellationTokenSource cts)
        {
            try
            {
                IReadOnlyList<PlaylistBrief> loaded = await library.GetPlaylistsAsync(cts.Token);
                if (cts.IsCancellationRequested) return;
                IReadOnlyList<PlaylistBrief> snapshot = loaded;
                PlayerPageContext context = _context;
                if (context == null) return;
                context.Pump.Post(delegate { Apply(snapshot); });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a refresh, a page teardown or a login change.
            }
            catch (Exception e)
            {
                Report("library request failed", e);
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

        private void Apply(IReadOnlyList<PlaylistBrief> briefs)
        {
            try
            {
                _playlists = briefs ?? new PlaylistBrief[0];
                _loadState = StateLoaded;
                _painted = null;
                PaintLibrary();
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

        private void PaintLibrary()
        {
            if (_playlists == null)
            {
                PaintHint(NoPlaylistText);
                return;
            }

            string painted = Signature(_playlists);
            if (string.Equals(painted, _painted, StringComparison.Ordinal))
            {
                SetRefreshEnabled(true);
                return;
            }

            _painted = painted;
            ClearEntries();

            var liked = new List<PlaylistBrief>();
            var owned = new List<PlaylistBrief>();
            var daily = new List<PlaylistBrief>();
            for (int i = 0; i < _playlists.Count; i++)
            {
                PlaylistBrief brief = _playlists[i];
                if (brief == null) continue;
                if (string.Equals(brief.Kind, LibraryKindLiked, StringComparison.Ordinal)) liked.Add(brief);
                else if (string.Equals(brief.Kind, LibraryKindDaily, StringComparison.Ordinal)) daily.Add(brief);
                else owned.Add(brief);
            }

            AddCaption("Home.Caption.Liked", "我喜欢的音乐", liked.Count);
            if (liked.Count == 0) AddHint("Home.Hint.Liked", "还没有喜欢的歌曲");
            for (int i = 0; i < liked.Count; i++) AddPlaylistRow("Home.Liked." + i, liked[i]);

            AddCaption("Home.Caption.Owned", "我的歌单", owned.Count);
            if (owned.Count == 0) AddHint("Home.Hint.Owned", "还没有创建或收藏的歌单");
            for (int i = 0; i < owned.Count; i++) AddPlaylistRow("Home.Owned." + i, owned[i]);

            AddCaption("Home.Caption.Daily", DailyName, daily.Count);
            if (daily.Count == 0)
            {
                // The source may expose the daily bucket as an endpoint instead of a brief; the row
                // keeps the feature reachable either way.
                AddActionRow("Home.Daily.Entry", "播放" + DailyName, null, null, OpenDaily);
            }
            for (int i = 0; i < daily.Count; i++) AddPlaylistRow("Home.Daily." + i, daily[i]);

            SetRefreshEnabled(true);
            int total = liked.Count + owned.Count + daily.Count;
            SetState(total == 0 ? NoPlaylistText : "共 " + total + " 个歌单 / 列表");
        }

        private void PaintNoCredential()
        {
            if (string.Equals(_painted, "no-credential", StringComparison.Ordinal)) return;
            _painted = "no-credential";
            ClearEntries();
            AddHint("Home.Hint.NoCredential", NoCredentialText);
            AddActionRow("Home.NoCredential.Settings", "前往设置登录", null, null, OpenSettings);
            SetState(NoCredentialText);
            SetRefreshEnabled(false);
        }

        private void PaintNoLibrary()
        {
            if (string.Equals(_painted, "no-library", StringComparison.Ordinal)) return;
            _painted = "no-library";
            ClearEntries();
            AddHint("Home.Hint.NoLibrary", NoLibraryText);
            SetState(NoLibraryText);
            SetRefreshEnabled(false);
        }

        private void PaintHint(string text)
        {
            string painted = "hint:" + text;
            if (string.Equals(painted, _painted, StringComparison.Ordinal)) return;
            _painted = painted;
            ClearEntries();
            AddHint("Home.Hint.Empty", text);
            SetRefreshEnabled(true);
        }

        private void AddPlaylistRow(string name, PlaylistBrief brief)
        {
            if (brief == null) return;
            string title = UiFactory.SafeText(brief.Name, "未命名");
            int count = brief.TrackCount < 0 ? 0 : brief.TrackCount;
            PlaylistBrief captured = brief;
            AddActionRow(name, title, brief.CoverUrl, count + " 首", delegate { OpenEntry(captured); });
        }

        private void OpenEntry(PlaylistBrief brief)
        {
            PlayerPageContext context = _context;
            if (brief == null || context == null || context.OpenPlaylist == null) return;
            context.OpenPlaylist(new LibrarySelection
            {
                PlaylistId = brief.Id,
                Name = UiFactory.SafeText(brief.Name, "歌单"),
                Kind = brief.Kind,
            });
        }

        private void OpenDaily()
        {
            PlayerPageContext context = _context;
            if (context == null || context.OpenPlaylist == null) return;
            context.OpenPlaylist(new LibrarySelection { PlaylistId = null, Name = DailyName, Kind = LibraryKindDaily });
        }

        private void OpenSettings()
        {
            PlayerPageContext context = _context;
            if (context == null || context.OpenSettings == null) return;
            context.OpenSettings();
        }

        private void AddCaption(string name, string text, int count)
        {
            RectTransform rect = NewRow(name, CaptionHeight);

            Text label = UiFactory.NewText(name + ".Text", rect, text, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim, true);
            UiFactory.SliceX(UiFactory.RectOf(label), 0f, 0.7f, 12f, 0f);

            Text trailing = UiFactory.NewText(name + ".Count", rect, count <= 0 ? string.Empty : count + " 个", UiTheme.FontCaption, TextAnchor.MiddleRight, UiTheme.TextDim);
            UiFactory.SliceX(UiFactory.RectOf(trailing), 0.7f, 1f, 0f, 12f);
        }

        private void AddHint(string name, string text)
        {
            RectTransform rect = NewRow(name, HintHeight);
            Text label = UiFactory.NewText(name + ".Text", rect, text, UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.SliceX(UiFactory.RectOf(label), 0f, 1f, 12f, 12f);
        }

        /// <summary>One clickable library entry: artwork and name on the left, track count on the right.</summary>
        private void AddActionRow(string name, string title, string coverUrl, string trailingText, Action onClick)
        {
            RectTransform rect = NewRow(name, RowHeight);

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
            if (onClick != null) button.onClick.AddListener(delegate { Invoke(onClick); });

            // A fixed-size slot of its own: the rounded mask therefore has a resolved rect at build
            // time and no layout pass has to run before the artwork becomes visible.
            RectTransform slot = UiFactory.NewRect(name + ".Cover", rect);
            UiFactory.Place(slot, RowCoverLeft, (RowHeight - RowCoverSize) * 0.5f, RowCoverSize, RowCoverSize);
            CoverView cover = CoverRounded.AttachCover(slot, RowCoverRadius, Log);
            _covers.Add(cover);
            cover.SetUrl(coverUrl);

            Text label = UiFactory.NewText(name + ".Title", rect, UiFactory.SafeText(title, "未命名"), UiTheme.FontBody, TextAnchor.MiddleLeft, UiTheme.Text);
            UiFactory.SliceX(UiFactory.RectOf(label), 0f, 0.78f, RowTextLeft, 4f);

            if (!string.IsNullOrEmpty(trailingText))
            {
                Text trailing = UiFactory.NewText(name + ".Count", rect, trailingText, UiTheme.FontCaption, TextAnchor.MiddleRight, UiTheme.TextDim);
                UiFactory.SliceX(UiFactory.RectOf(trailing), 0.78f, 1f, 4f, 14f);
            }
        }

        private RectTransform NewRow(string name, float height)
        {
            RectTransform rect = UiFactory.NewRect(name, _content);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = new Vector2(0f, height);
            UiFactory.MarkLayout(rect, height);
            _entries.Add(rect.gameObject);
            return rect;
        }

        private void Invoke(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Report("row click failed", e);
            }
        }

        private void ClearEntries()
        {
            // Views first: CoverView.Destroy unpins the cached sprite and drops its own rect, and the
            // row GameObjects below are about to take the rest of the hierarchy with them.
            for (int i = 0; i < _covers.Count; i++)
            {
                CoverView cover = _covers[i];
                if (cover == null) continue;
                try { cover.Destroy(); } catch (Exception e) { Report("cover release failed", e); }
            }
            _covers.Clear();

            for (int i = 0; i < _entries.Count; i++)
            {
                GameObject entry = _entries[i];
                if (entry == null) continue;
                try { UnityEngine.Object.Destroy(entry); } catch { }
            }
            _entries.Clear();
        }

        private static string Signature(IReadOnlyList<PlaylistBrief> briefs)
        {
            var builder = new StringBuilder(64);
            builder.Append(briefs.Count);
            for (int i = 0; i < briefs.Count && i < 64; i++)
            {
                PlaylistBrief brief = briefs[i];
                builder.Append('|');
                if (brief == null)
                {
                    builder.Append('-');
                    continue;
                }
                builder.Append(brief.Kind).Append(':').Append(brief.Id).Append(':').Append(brief.TrackCount);
            }
            return builder.ToString();
        }

        private bool SafeHasCredential(ILibrarySource library)
        {
            try
            {
                return library != null && library.HasCredential;
            }
            catch (Exception e)
            {
                Report("credential probe failed", e);
                return false;
            }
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
            ClearEntries();
            _playlists = null;
            _painted = null;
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
            Log("home page: " + what + ": " + e.GetType().Name + ": " + e.Message);
        }
    }
}
