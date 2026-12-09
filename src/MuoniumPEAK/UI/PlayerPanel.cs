using System;
using System.Collections.Generic;
using System.Threading;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI.Island;
using Muonium.Peak.UI.Pages;
using Muonium.Peak.WorldLyrics;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// The page contract: a page builds itself into the container the shell hands over and refreshes
    /// from the context. It never reaches the shell, the window or a sibling page, and it never owns
    /// the player.
    /// </summary>
    internal interface IPlayerPage
    {
        void Build(RectTransform parent, PlayerPageContext context);
        void Refresh(PlayerPageContext context);
    }

    /// <summary>
    /// Everything a page may use. The shell owns the player, the source list, the status line and
    /// the page switching; pages only read this seam, so no page has to know which page is which.
    /// </summary>
    internal sealed class PlayerPageContext
    {
        internal IMusicPlayer Player;
        internal IReadOnlyList<IMusicSource> Sources;
        internal IQrLoginSource Qr;
        /// <summary>Lyric provider, or null when nothing in this build can fetch lyrics.</summary>
        internal ILyricsSource Lyrics;
        /// <summary>Library provider, or null when this build has none; the home page then says 未接入曲库.</summary>
        internal ILibrarySource Library;
        internal UiThreadPump Pump;
        internal IMusicSource ActiveSource;

        internal Action<string> Log;
        /// <summary>Pages push the document they fetched so the world-space lyrics view can reuse it.</summary>
        internal Action<LyricsDoc> ReportLyrics;
        internal Action<string> SetStatus;
        internal Action<Track> PlayTrack;
        internal Action<string> OpenSearch;
        internal Action OpenLyrics;
        internal Action OpenHome;
        internal Action OpenSettings;
        /// <summary>Opens the playlist detail page for one library entry (liked list, playlist or daily bucket).</summary>
        internal Action<LibrarySelection> OpenPlaylist;
        /// <summary>Asks the shell to run the account self-check again, after a manual login.</summary>
        internal Action RequestAccountRecheck;

        /// <summary>Plugin settings; the settings page reads and writes these and saves after each change.</summary>
        internal Config Config;
        /// <summary>Re-reads every world-lyrics option and pushes it into the view (settings page callback).</summary>
        internal Action WorldLyricsSettingsChanged;

        /// <summary>Title-bar readout of the account self-check, mirrored by the settings page.</summary>
        internal string AccountStatus;
        /// <summary>Why the readout says what it says, e.g. a stored credential the server rejected.</summary>
        internal string AccountNote;
        /// <summary>False until the self-check has produced a verdict.</summary>
        internal bool AccountChecked;
        /// <summary>Verdict of the self-check; authoritative over <see cref="ILibrarySource.HasCredential"/>.</summary>
        internal bool AccountLoggedIn;

        /// <summary>Cancelled by Destroy(); page tasks link to it so a late reply never writes a torn-down control.</summary>
        internal CancellationToken Lifetime;

        /// <summary>Query handed from the home page to the search page, consumed on the search page's next Refresh.</summary>
        internal string PendingKeyword;

        private readonly List<Action> _cleanups = new List<Action>();

        internal void AddCleanup(Action cleanup)
        {
            if (cleanup != null) _cleanups.Add(cleanup);
        }

        /// <summary>Runs every page cleanup once; one failing page must not stop the rest.</summary>
        internal void RunCleanups()
        {
            for (int i = 0; i < _cleanups.Count; i++)
            {
                try
                {
                    _cleanups[i]();
                }
                catch (Exception e)
                {
                    if (Log != null) Log("page cleanup failed: " + e.GetType().Name + ": " + e.Message);
                }
            }
            _cleanups.Clear();
        }
    }

    /// <summary>One library entry the home page hands over to the playlist page.</summary>
    internal sealed class LibrarySelection
    {
        internal string PlaylistId;
        internal string Name;
        /// <summary>liked | created | collected | daily.</summary>
        internal string Kind;
    }

    /// <summary>
    /// Multi-page player shell, built entirely at runtime: no prefabs, no Resources textures, no
    /// imported assets. The window, the title bar, the page tabs and the status line live here;
    /// every page owns its own controls under UI/Pages and sees the player only through
    /// <see cref="PlayerPageContext"/>. Switching a tab only toggles page root objects, so the
    /// player, the queue and any in-flight source request survive a page change.
    /// </summary>
    public sealed class PlayerPanel : IPlayerPanel
    {
        private const string RootName = "MuoniumPEAK.Root";
        private const float PanelWidth = 900f;
        private const float PanelHeight = 940f;
        private const float SideMargin = 16f;
        private const float TitleTop = 10f;
        private const float TitleHeight = 32f;
        private const float NavTop = 48f;
        private const float NavHeight = 40f;
        private const float ContentTop = 98f;
        private const float StatusHeight = 26f;
        private const float TabWidth = 84f;
        private const float TabGap = 6f;

        private const int HomePageIndex = 0;
        private const int SearchPageIndex = 1;
        private const int LyricsPageIndex = 3;
        private const int SettingsPageIndex = 4;
        /// <summary>The playlist detail page has no tab: the home page opens it for one entry.</summary>
        private const int PlaylistPageIndex = 5;

        private const float AccountButtonWidth = 104f;
        private const float AccountStatusWidth = 300f;

        private const string AccountPendingText = "校验中…";
        private const string AccountLoggedInText = "已登录";
        private const string AccountNotLoggedInText = "未登录";
        private const string AccountFailedText = "校验失败";

        private static readonly string[] TabTitles = { "首页", "搜索", "播放", "歌词", "设置" };

        /// <summary>One name per page root; the playlist page is the one with no tab.</summary>
        private static readonly string[] PageNames = { "首页", "搜索", "播放", "歌词", "设置", "歌单" };

        private readonly IReadOnlyList<IMusicSource> _sources;
        private readonly IMusicPlayer _player;
        private readonly IQrLoginSource _qr;
        private readonly ILyricsSource _lyrics;
        private readonly ILibrarySource _library;
        private readonly Action<string> _log;
        private readonly UiThreadPump _pump;

        private PlayerPageContext _context;
        private IPlayerPage[] _pages;
        private PlaylistPage _playlistPage;
        private RectTransform[] _pageRoots;
        private Button[] _tabButtons;
        private Text[] _tabLabels;

        private GameObject _canvasRoot;
        private GameObject _createdEventSystem;
        private GameObject _panel;
        private PanelHostBehaviour _host;
        private RectTransform _hudLayer;
        private IslandWidget _island;
        private WorldLyricsView _worldLyrics;
        /// <summary>Last lyric document handed over by the lyrics page; the settings page reuses it for visibility.</summary>
        private LyricsDoc _lyricsDoc;
        private IslandDriver _islandDriver;
        private Text _status;
        private Text _statusNow;
        private Button _sourceButton;
        private Text _sourceLabel;
        private Text _accountStatus;

        private CancellationTokenSource _lifetime;
        private CancellationTokenSource _accountCts;
        private IMusicSource _activeSource;
        private int _sourceIndex;
        private int _currentPage;
        private bool _built;
        private bool _buildFailed;
        private bool _disposed;
        private bool _allDirty = true;

        public PlayerPanel(IMusicSource source, IMusicPlayer player, IQrLoginSource qr, Action<string> log)
            : this(source == null ? null : new[] { source }, player, qr, null, null, log)
        {
        }

        public PlayerPanel(IReadOnlyList<IMusicSource> sources, IMusicPlayer player, IQrLoginSource qr, Action<string> log)
            : this(sources, player, qr, null, null, log)
        {
        }

        public PlayerPanel(IMusicSource source, IMusicPlayer player, IQrLoginSource qr, ILyricsSource lyrics, Action<string> log)
            : this(source == null ? null : new[] { source }, player, qr, lyrics, null, log)
        {
        }

        public PlayerPanel(IReadOnlyList<IMusicSource> sources, IMusicPlayer player, IQrLoginSource qr, ILyricsSource lyrics, Action<string> log)
            : this(sources, player, qr, lyrics, null, log)
        {
        }

        public PlayerPanel(IMusicSource source, IMusicPlayer player, IQrLoginSource qr, ILyricsSource lyrics, ILibrarySource library, Action<string> log)
            : this(source == null ? null : new[] { source }, player, qr, lyrics, library, log)
        {
        }

        /// <summary>
        /// Full form. Both optional seams may be null: no lyric provider, or no library provider —
        /// the home page then says 未接入曲库 instead of pretending to have playlists.
        /// </summary>
        public PlayerPanel(IReadOnlyList<IMusicSource> sources, IMusicPlayer player, IQrLoginSource qr, ILyricsSource lyrics, ILibrarySource library, Action<string> log)
        {
            _sources = sources ?? new IMusicSource[0];
            _player = player;
            _qr = qr;
            _lyrics = lyrics;
            _library = library;
            _log = log;
            _pump = new UiThreadPump(Log);

            if (_sources.Count > 0)
            {
                _sourceIndex = 0;
                _activeSource = _sources[0];
            }

            MakeContext();
            HookPlayer();

            // The island is standing HUD, so the canvas and the island exist from construction:
            // Show() only reveals the window from here on.
            EnsureCanvas();
        }

        public bool IsOpen
        {
            get
            {
                try
                {
                    return _built && !_buildFailed && _panel != null && _panel.activeSelf;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public void Toggle()
        {
            try
            {
                if (IsOpen) Hide();
                else Show();
            }
            catch (Exception e)
            {
                // A broken panel must never take the game's input loop down with it.
                Log("Toggle failed, panel stays inert: " + e.GetType().Name + ": " + e.Message);
            }
        }

        public void Show()
        {
            try
            {
                if (!EnsureWindow())
                {
                    Log("Show ignored: window is unavailable");
                    return;
                }

                _panel.SetActive(true);
                GameInputGate.Acquire();
                _pump.Drain();
                _allDirty = true;
                RefreshAll();
                UpdateSourceLabel();
                BringHudToFront();
            }
            catch (Exception e)
            {
                Log("Show failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        public void Hide()
        {
            try
            {
                if (_buildFailed || _panel == null) return;
                GameInputGate.Release();
                EventSystemBootstrap.Release(Log);
                _panel.SetActive(false);
            }
            catch (Exception e)
            {
                Log("Hide failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Tears the shell down in one pass: player events, page tasks (through the shared
        /// lifetime), page cleanups (decoded QR Texture2D/Sprite, lyric view, row references), the
        /// island, the per-frame drivers and the runtime canvas. The player itself is left
        /// untouched. Repeated calls are harmless because every step nulls what it released.
        /// </summary>
        public void Destroy()
        {
            try
            {
                UnhookPlayer();
            }
            catch (Exception e)
            {
                Log("event unhook failed: " + e.GetType().Name + ": " + e.Message);
            }

            _disposed = true;
            try { if (_worldLyrics != null) { _worldLyrics.Destroy(); _worldLyrics = null; } }
            catch (Exception e) { Log("world lyrics destroy failed: " + e.GetType().Name); }
            try { EventSystemBootstrap.Release(Log); }
            catch (Exception e) { Log("pointer release failed: " + e.GetType().Name + ": " + e.Message); }
            CancelAccountCheck();
            CancelLifetime();

            if (_context != null)
            {
                _context.RunCleanups();
                _context.PendingKeyword = null;
            }

            // The island unhooks its own player events and drops its own EventSystem, so it goes
            // before the canvas; detaching the frame hook first makes it unreachable either way.
            if (_islandDriver != null)
            {
                _islandDriver.Frame = null;
                _islandDriver = null;
            }

            if (_island != null)
            {
                try
                {
                    _island.Destroy();
                }
                catch (Exception e)
                {
                    Log("island destroy failed: " + e.GetType().Name + ": " + e.Message);
                }
                _island = null;
            }

            _pump.Clear();

            if (_host != null)
            {
                try
                {
                    _host.Tick = null;
                    _host.Pump = null;
                    UnityEngine.Object.Destroy(_host);
                }
                catch (Exception e)
                {
                    Log("host destroy failed: " + e.GetType().Name + ": " + e.Message);
                }
                _host = null;
            }

            if (_canvasRoot != null)
            {
                try
                {
                    UnityEngine.Object.Destroy(_canvasRoot);
                }
                catch (Exception e)
                {
                    Log("canvas destroy failed: " + e.GetType().Name + ": " + e.Message);
                }
                _canvasRoot = null;
                _hudLayer = null;
            }

            if (_createdEventSystem != null)
            {
                try
                {
                    UnityEngine.Object.Destroy(_createdEventSystem);
                }
                catch (Exception e)
                {
                    Log("input module destroy failed: " + e.GetType().Name + ": " + e.Message);
                }
                _createdEventSystem = null;
            }

            _panel = null;
            _pages = null;
            _pageRoots = null;
            _tabButtons = null;
            _tabLabels = null;
            _status = null;
            _statusNow = null;
            _sourceButton = null;
            _sourceLabel = null;
            _accountStatus = null;
            _playlistPage = null;
            _lyricsDoc = null;
            _currentPage = HomePageIndex;
            _built = false;
        }

        private bool EnsureWindow()
        {
            if (_built) return true;
            if (_buildFailed) return false;
            if (!EnsureCanvas()) return false;

            try
            {
                BuildWindow();
                _built = true;
                return true;
            }
            catch (Exception e)
            {
                _buildFailed = true;
                Log("window build failed: " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
                // Only the window is torn down: the canvas and the island are independent of it.
                TeardownWindow();
                return false;
            }
        }

        /// <summary>
        /// Creates the canvas, the drivers and the island if they are missing. Not latched on
        /// failure: a canvas that could not be built on one frame may build on the next Show().
        /// </summary>
        private bool EnsureCanvas()
        {
            if (_canvasRoot != null) return true;

            try
            {
                BuildCanvas();
                return true;
            }
            catch (Exception e)
            {
                Log("canvas build failed: " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
                if (_islandDriver != null)
                {
                    _islandDriver.Frame = null;
                    _islandDriver = null;
                }
                _island = null;
                _hudLayer = null;
                _host = null;
                if (_canvasRoot != null)
                {
                    try { UnityEngine.Object.Destroy(_canvasRoot); } catch { }
                    _canvasRoot = null;
                }
                return false;
            }
        }

        /// <summary>Drops the window and everything inside it, leaving canvas, island and drivers up.</summary>
        private void TeardownWindow()
        {
            if (_context != null) _context.RunCleanups();

            if (_panel != null)
            {
                try { UnityEngine.Object.Destroy(_panel); } catch { }
            }

            _panel = null;
            _pages = null;
            _pageRoots = null;
            _tabButtons = null;
            _tabLabels = null;
            _status = null;
            _statusNow = null;
            _sourceButton = null;
            _sourceLabel = null;
            _accountStatus = null;
            _playlistPage = null;
            _currentPage = HomePageIndex;
        }

        private void MakeContext()
        {
            var cts = new CancellationTokenSource();
            _lifetime = cts;
            _context = new PlayerPageContext
            {
                Player = _player,
                Sources = _sources,
                Qr = _qr,
                Lyrics = _lyrics,
                Library = _library,
                Pump = _pump,
                Log = Log,
                SetStatus = SetStatus,
                PlayTrack = PlayTrack,
                OpenSearch = OpenSearch,
                OpenLyrics = OpenLyrics,
                OpenHome = OpenHome,
                OpenSettings = OpenSettings,
                OpenPlaylist = OpenPlaylist,
                RequestAccountRecheck = BeginAccountCheck,
                ReportLyrics = ApplyWorldLyrics,
                Config = App.Settings,
                WorldLyricsSettingsChanged = ApplyWorldLyricsOptions,
                ActiveSource = _activeSource,
                Lifetime = cts.Token,
            };
        }

        private void CancelLifetime()
        {
            CancellationTokenSource cts = _lifetime;
            if (cts == null) return;
            try
            {
                // Cancelled but never disposed: every page CTS is linked to this token and would
                // unregister against a disposed parent.
                cts.Cancel();
            }
            catch (Exception e)
            {
                Log("page lifetime cancel failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Canvas, per-frame drivers and the persistent island. Runs from the constructor: the island
        /// must exist without the window ever being opened, so nothing here depends on Show().
        /// </summary>
        private void BuildCanvas()
        {
            UiFontProvider.Initialize(Log);

            // A rebuild after Destroy() must not inherit the cancelled token of the previous life.
            if (_context == null || _context.Lifetime.IsCancellationRequested) MakeContext();
            _disposed = false;

            _canvasRoot = new GameObject(RootName, typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(_canvasRoot);

            var canvas = _canvasRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            canvas.pixelPerfect = false;

            var scaler = _canvasRoot.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            _canvasRoot.AddComponent<GraphicRaycaster>();

            _host = _canvasRoot.AddComponent<PanelHostBehaviour>();
            _host.Pump = _pump;
            _host.Tick = OnTick;

            // Own container on the canvas rather than inside the window: Hide() must not hide the island.
            _hudLayer = UiFactory.NewRect("MuoniumPEAK.Hud", _canvasRoot.transform);
            UiFactory.Stretch(_hudLayer, 0f, 0f, 0f, 0f);
            _island = IslandWidget.Create(_hudLayer, _player, _sources, _lyrics, Log);

            // The island needs every frame and keeps running while the window is hidden, so it gets a
            // driver of its own; PanelHostBehaviour.Tick only fires at 0.25s for the window.
            _islandDriver = _canvasRoot.AddComponent<IslandDriver>();
            _islandDriver.Frame = IslandFrame;

            // Owns its own WorldSpace canvas: a nested canvas would inherit this overlay render mode.
            _worldLyrics = WorldLyricsView.Create(Log);
            ApplyWorldLyricsOptions();

            Log("canvas built: ScreenSpaceOverlay/100 + CanvasScaler 1920x1080 + GraphicRaycaster, "
                + "root DontDestroyOnLoad, island HUD mounted on '" + _hudLayer.name + "'");
        }

        /// <summary>The player window: title bar, page tabs, status line and the five pages.</summary>
        private void BuildWindow()
        {
            _createdEventSystem = EventSystemBootstrap.Ensure(Log);

            _panel = UiFactory.NewObject("Window", _canvasRoot.transform);
            var panelRect = (RectTransform)_panel.transform;
            panelRect.anchorMin = new Vector2(1f, 0.5f);
            panelRect.anchorMax = new Vector2(1f, 0.5f);
            panelRect.pivot = new Vector2(1f, 0.5f);
            panelRect.anchoredPosition = new Vector2(-24f, 0f);
            panelRect.sizeDelta = new Vector2(PanelWidth, PanelHeight);

            Image background = UiFactory.ApplyRounded(_panel.AddComponent<Image>(), UiTheme.RadiusWindow);
            background.color = UiTheme.Window;
            background.raycastTarget = true;

            BuildTitleBar();
            BuildNavBar();
            BuildStatusBar();
            BuildPages();

            BringHudToFront();

            _allDirty = true;
            RefreshAll();
            UpdateSourceLabel();

            // One self-check per window build, on the main thread, awaited off it.
            BeginAccountCheck();

            Log("window built: shell of " + TabTitles.Length + " tabs over " + PageNames.Length
                + " page roots (+ 歌单详情), font '" + UiFontProvider.Name + "'");
        }

        private void BuildTitleBar()
        {
            RectTransform band = UiFactory.NewBand("TitleBar", _panel.transform, TitleTop, TitleHeight, SideMargin, SideMargin);

            Text title = UiFactory.NewText("TitleBar.Title", band, "MuoniumPlayer", UiTheme.FontTitle, TextAnchor.MiddleLeft, UiTheme.Text, true);
            UiFactory.Stretch(UiFactory.RectOf(title), 0f, 0f, 470f, 0f);

            Text hint = UiFactory.NewText("TitleBar.Hint", band, "F8 显示 / 隐藏", UiTheme.FontCaption, TextAnchor.MiddleRight, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(hint), 180f, 0f, 470f, 0f);

            // The answer to "am I actually logged in" sits in the one band every page shows. It is
            // written only by the self-check, never by HasCredential.
            _accountStatus = UiFactory.NewText("TitleBar.Account.Status", band, AccountPendingText, UiTheme.FontCaption, TextAnchor.MiddleRight, UiTheme.TextDim);
            RectTransform statusRect = UiFactory.RectOf(_accountStatus);
            statusRect.anchorMin = new Vector2(1f, 0f);
            statusRect.anchorMax = new Vector2(1f, 1f);
            statusRect.pivot = new Vector2(1f, 0.5f);
            statusRect.offsetMin = new Vector2(-(AccountButtonWidth + AccountStatusWidth), 2f);
            statusRect.offsetMax = new Vector2(-AccountButtonWidth - 8f, -2f);
            _accountStatus.horizontalOverflow = HorizontalWrapMode.Overflow;

            Button account = UiFactory.NewButton("TitleBar.Account", band, "账号", OnAccountClicked, UiTheme.FontCaption);
            UiFactory.PinRight(UiFactory.RectOf(account), AccountButtonWidth, 2f, 2f);
        }

        private void BuildNavBar()
        {
            RectTransform band = UiFactory.NewBand("NavBar", _panel.transform, NavTop, NavHeight, SideMargin, SideMargin);

            _tabButtons = new Button[TabTitles.Length];
            _tabLabels = new Text[TabTitles.Length];
            for (int i = 0; i < TabTitles.Length; i++)
            {
                Button tab = UiFactory.NewButton("NavBar.Tab." + i, band, TabTitles[i], TabHandler(i), UiTheme.FontBody);
                RectTransform rect = UiFactory.RectOf(tab);
                rect.anchorMin = new Vector2(0f, 0f);
                rect.anchorMax = new Vector2(0f, 1f);
                rect.pivot = new Vector2(0f, 0.5f);
                rect.anchoredPosition = new Vector2(i * (TabWidth + TabGap), 0f);
                rect.sizeDelta = new Vector2(TabWidth, 0f);

                _tabButtons[i] = tab;
                _tabLabels[i] = tab.GetComponentInChildren<Text>();
            }

            _sourceButton = UiFactory.NewButton("NavBar.Source", band, "音源", OnSourceClicked, UiTheme.FontCaption);
            UiFactory.PinRight(UiFactory.RectOf(_sourceButton), 240f, 2f, 2f);
            _sourceLabel = _sourceButton.GetComponentInChildren<Text>();
        }

        private void BuildStatusBar()
        {
            RectTransform band = UiFactory.NewFooter("StatusBar", _panel.transform, 10f, StatusHeight, SideMargin, SideMargin);

            Image rule = UiFactory.NewImage("StatusBar.Rule", band, UiTheme.Bar);
            RectTransform ruleRect = UiFactory.RectOf(rule);
            ruleRect.anchorMin = new Vector2(0f, 1f);
            ruleRect.anchorMax = new Vector2(1f, 1f);
            ruleRect.pivot = new Vector2(0.5f, 1f);
            ruleRect.offsetMin = new Vector2(0f, -1f);
            ruleRect.offsetMax = new Vector2(0f, 0f);

            _status = UiFactory.NewText("StatusBar.Status", band, "就绪", UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            // Right inset keeps a long status from running under the now-playing readout.
            UiFactory.Stretch(UiFactory.RectOf(_status), 0f, 0f, 360f, 0f);
            _status.horizontalOverflow = HorizontalWrapMode.Wrap;

            _statusNow = UiFactory.NewText("StatusBar.Now", band, "未在播放", UiTheme.FontCaption, TextAnchor.MiddleRight, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_statusNow), 360f, 0f, 0f, 0f);
            _statusNow.horizontalOverflow = HorizontalWrapMode.Overflow;
        }

        private void BuildPages()
        {
            RectTransform content = UiFactory.NewFill("Pages", _panel.transform, ContentTop, SideMargin, SideMargin, 10f + StatusHeight + 8f);

            _playlistPage = new PlaylistPage();
            _pages = new IPlayerPage[]
            {
                new HomePage(),
                new SearchPage(),
                new PlayPage(),
                new LyricsPage(),
                new SettingsPage(),
                _playlistPage,
            };
            _pageRoots = new RectTransform[_pages.Length];

            for (int i = 0; i < _pages.Length; i++)
            {
                RectTransform host = UiFactory.NewRect("Page." + PageNames[i], content);
                UiFactory.Stretch(host, 0f, 0f, 0f, 0f);
                _pageRoots[i] = host;

                try
                {
                    _pages[i].Build(host, _context);
                }
                catch (Exception e)
                {
                    // One broken page must not cost the other four: the host stays, the page reports.
                    Log("page '" + PageNames[i] + "' build failed: " + e.GetType().Name + ": " + e.Message);
                }

                host.gameObject.SetActive(i == _currentPage);
            }

            _currentPage = HomePageIndex;
            TintTabs();
        }

        private UnityAction TabHandler(int index)
        {
            return delegate { SelectPage(index); };
        }

        private void SelectPage(int index)
        {
            try
            {
                if (_pageRoots == null || index < 0 || index >= _pageRoots.Length) return;
                _currentPage = index;

                for (int i = 0; i < _pageRoots.Length; i++)
                {
                    if (_pageRoots[i] != null) _pageRoots[i].gameObject.SetActive(i == index);
                }

                TintTabs();

                if (_built && _pages != null && index < _pages.Length && _pages[index] != null)
                {
                    _pages[index].Refresh(_context);
                }
            }
            catch (Exception e)
            {
                Log("page switch failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void TintTabs()
        {
            for (int i = 0; i < _tabButtons.Length; i++)
            {
                if (_tabButtons[i] == null) continue;
                // The playlist detail page is a sub-page of home: home keeps the highlight.
                bool active = i == (_currentPage == PlaylistPageIndex ? HomePageIndex : _currentPage);
                var image = _tabButtons[i].targetGraphic as Image;
                if (image != null) image.color = active ? UiTheme.Accent : UiTheme.Bar;
                if (_tabLabels[i] != null) _tabLabels[i].color = active ? UiTheme.Text : UiTheme.TextDim;
            }
        }

        private void OnAccountClicked()
        {
            SelectPage(SettingsPageIndex);
        }

        /// <summary>
        /// The account self-check: one request per window build (and once more whenever the settings
        /// page confirms a manual login), started on the main thread and awaited off it. Its verdict
        /// is authoritative — <see cref="ILibrarySource.HasCredential"/> only says a credential file
        /// exists, which a stale cookie passes while the server keeps rejecting it.
        /// </summary>
        private void BeginAccountCheck()
        {
            try
            {
                if (_disposed || _accountStatus == null) return;

                CancelAccountCheck();

                PlayerPageContext context = _context;
                if (context == null) return;

                var login = _qr as ICookieLogin;
                if (login == null)
                {
                    PublishAccountUnavailable(AccountFailedText, "本音源不支持账号校验",
                        "账号自检不可用：本音源不支持 cookie 校验");
                    Log("account self-check skipped: IQrLoginSource is not an ICookieLogin");
                    return;
                }

                CancellationTokenSource cts;
                try
                {
                    cts = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                _accountCts = cts;
                SetAccountReadout(AccountPendingText, context.AccountNote, context.AccountChecked && context.AccountLoggedIn);
                VerifyAccountAsync(login, cts);
            }
            catch (Exception e)
            {
                Log("account self-check dispatch failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private async void VerifyAccountAsync(ICookieLogin login, CancellationTokenSource cts)
        {
            try
            {
                AccountCheck check = await login.CheckAccountAsync(cts.Token);
                if (cts.IsCancellationRequested) return;
                AccountCheck snapshot = check;
                _pump.Post(delegate { ApplyAccountCheck(snapshot); });
            }
            catch (OperationCanceledException)
            {
                // Window rebuilt or panel destroyed mid-flight: nothing to report.
            }
            catch (Exception e)
            {
                // Type name only: exception text can echo the request that carried the credential.
                Log("account self-check failed: " + e.GetType().Name);
                if (cts.IsCancellationRequested) return;
                string kind = e.GetType().Name;
                _pump.Post(delegate
                {
                    PublishAccountUnavailable(AccountFailedText, "校验请求失败：" + kind,
                        "账号自检失败：" + kind);
                });
            }
            finally
            {
                if (ReferenceEquals(_accountCts, cts)) _accountCts = null;
                try { cts.Dispose(); } catch { }
            }
        }

        private void ApplyAccountCheck(AccountCheck check)
        {
            try
            {
                if (check == null)
                {
                    PublishAccountUnavailable(AccountFailedText, "校验未返回结果", "账号自检失败：未返回结果");
                    return;
                }

                ILibrarySource library = _library;
                bool credential = false;
                try
                {
                    credential = library != null && library.HasCredential;
                }
                catch (Exception e)
                {
                    Log("credential probe failed: " + e.GetType().Name + ": " + e.Message);
                }

                if (!check.LoggedIn)
                {
                    string reason = string.IsNullOrEmpty(check.Message) ? AccountNotLoggedInText : check.Message;
                    // The check wins: a stored cookie the server rejects is not a login.
                    string note = credential ? "本地存有凭据，服务端未认可" : null;
                    PublishAccount(false, AccountNotLoggedInText, note,
                        note == null ? "账号自检：" + reason : "账号自检：" + reason + "（以自检为准）");
                    Log("account self-check: not logged in (" + reason + ")");
                    return;
                }

                string who = !string.IsNullOrEmpty(check.Nickname)
                    ? check.Nickname
                    : (check.UserId > 0 ? check.UserId.ToString() : string.Empty);
                string badge = string.IsNullOrEmpty(who) ? AccountLoggedInText : AccountLoggedInText + "：" + who;
                string notice = credential ? null : "本地未记录凭据，以服务端自检为准";
                PublishAccount(true, badge, notice,
                    notice == null ? "账号自检：已登录" : "账号自检：已登录（" + notice + "）");
                Log("account self-check: logged in (uid " + check.UserId + ")");
            }
            catch (Exception e)
            {
                Log("account self-check apply failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Publishes a self-check verdict to the title bar, the settings page and the pages. A verdict
        /// latches: from here on it decides whether the library is reachable, whatever HasCredential says.
        /// </summary>
        private void PublishAccount(bool loggedIn, string badge, string note, string statusLine)
        {
            if (_context != null)
            {
                _context.AccountChecked = true;
                _context.AccountLoggedIn = loggedIn;
            }
            SetAccountReadout(badge, note, loggedIn);
            if (!string.IsNullOrEmpty(statusLine)) SetStatus(statusLine);
        }

        /// <summary>
        /// The check could not produce a verdict (no ICookieLogin, transport failure). The badge says
        /// 校验失败, but no verdict is latched: a failed request is not evidence that the user is logged
        /// out, so the library gate keeps falling back to <see cref="ILibrarySource.HasCredential"/>.
        /// </summary>
        private void PublishAccountUnavailable(string badge, string note, string statusLine)
        {
            SetAccountReadout(badge, note, false);
            if (!string.IsNullOrEmpty(statusLine)) SetStatus(statusLine);
        }

        private void SetAccountReadout(string badge, string note, bool loggedIn)
        {
            try
            {
                if (_context != null)
                {
                    _context.AccountStatus = badge;
                    _context.AccountNote = note;
                }
                if (_accountStatus != null)
                {
                    _accountStatus.text = badge ?? string.Empty;
                    _accountStatus.color = loggedIn ? UiTheme.Text : UiTheme.TextDim;
                }
                _allDirty = true;
            }
            catch (Exception e)
            {
                Log("account readout failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void CancelAccountCheck()
        {
            CancellationTokenSource cts = _accountCts;
            _accountCts = null;
            if (cts == null) return;
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch (Exception e)
            {
                Log("account self-check cancel failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OnSourceClicked()
        {
            try
            {
                if (_sources.Count == 0)
                {
                    SetStatus("没有可用音源");
                    return;
                }
                _sourceIndex = (_sourceIndex + 1) % _sources.Count;
                _activeSource = _sources[_sourceIndex];
                if (_context != null) _context.ActiveSource = _activeSource;
                UpdateSourceLabel();
                SetStatus("音源：" + SafeSourceName());
                _allDirty = true;
            }
            catch (Exception e)
            {
                Log("source cycle failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OpenSearch(string keyword)
        {
            try
            {
                if (_context != null) _context.PendingKeyword = keyword;
                SelectPage(SearchPageIndex);
            }
            catch (Exception e)
            {
                Log("open search failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OpenLyrics()
        {
            SelectPage(LyricsPageIndex);
        }

        private void OpenHome()
        {
            try
            {
                SelectPage(HomePageIndex);
            }
            catch (Exception e)
            {
                Log("open home failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OpenSettings()
        {
            try
            {
                SelectPage(SettingsPageIndex);
            }
            catch (Exception e)
            {
                Log("open settings failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OpenPlaylist(LibrarySelection selection)
        {
            try
            {
                PlaylistPage page = _playlistPage;
                if (selection == null || page == null) return;
                page.Open(selection);
                SelectPage(PlaylistPageIndex);
            }
            catch (Exception e)
            {
                Log("open playlist failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void PlayTrack(Track track)
        {
            try
            {
                if (track == null) return;

                IMusicPlayer player = _player;
                if (player == null)
                {
                    SetStatus("播放器不可用");
                    return;
                }

                // Queue the clicked entry, then play it explicitly: Enqueue alone would not
                // guarantee playback when the queue is not consuming.
                player.Enqueue(new[] { track }, false);
                PlayTrackAsync(track);
                _allDirty = true;
            }
            catch (Exception e)
            {
                Log("play request failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private async void PlayTrackAsync(Track track)
        {
            IMusicPlayer player = _player;
            if (player == null) return;
            try
            {
                await player.PlayAsync(track, CancellationToken.None);
                if (_disposed) return;
                _pump.Post(MarkDirty);
            }
            catch (Exception e)
            {
                Log("play failed: " + e.GetType().Name + ": " + e.Message);
                string message = e.Message;
                _pump.Post(delegate { SetStatus("播放失败：" + message); });
            }
        }

        private void OnTick()
        {
            try
            {
                if (_buildFailed || _panel == null || !_panel.activeSelf) return;

                if (_allDirty)
                {
                    RefreshAll();
                    return;
                }

                RefreshStatusBar();

                if (_pages != null && _currentPage < _pages.Length && _pages[_currentPage] != null)
                {
                    _pages[_currentPage].Refresh(_context);
                }
            }
            catch (Exception e)
            {
                Log("tick failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Keeps the HUD layer last among the canvas children so the island draws over the window no
        /// matter which of the two was built first.
        /// </summary>
        private void BringHudToFront()
        {
            try
            {
                if (_hudLayer == null || _hudLayer.parent == null) return;
                if (_hudLayer.GetSiblingIndex() != _hudLayer.parent.childCount - 1) _hudLayer.SetAsLastSibling();
            }
            catch (Exception e)
            {
                Log("hud reorder failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Per-frame island entry point, invoked by <see cref="IslandDriver"/> on the canvas root, so
        /// the island keeps ticking while the window is hidden.
        /// </summary>
        /// <summary>Pushes every world-lyrics config value into the view, then asks it to re-apply styling.</summary>
        private void ApplyWorldLyricsOptions()
        {
            WorldLyricsView view = _worldLyrics;
            Config config = App.Settings;
            if (view == null || config == null) return;

            try
            {
                WorldLyricsOptions options = view.Options;
                options.AlwaysOnTop = config.WorldLyricsThroughWall.Value;
                options.SideLayout = ParseSideLayout(config.WorldLyricsLayout.Value);
                options.LyricY = config.WorldLyricsY.Value;
                options.Distance = config.WorldLyricsDistance.Value;
                options.FontScale = config.WorldLyricsFontScale.Value;
                options.SideX = config.WorldLyricsSideX.Value;
                options.Occlusion = config.WorldLyricsOcclusion.Value;
                options.KeepInView = config.WorldLyricsKeepInView.Value;
                options.Yaw = config.WorldLyricsYaw.Value;
                options.Pitch = config.WorldLyricsPitch.Value;

                options.Font = config.WorldLyricsFont.Value;
                options.Bold = config.WorldLyricsBold.Value;
                options.Italic = config.WorldLyricsItalic.Value;
                options.GlowStrength = config.WorldLyricsGlowStrength.Value;
                options.GlowRadius = config.WorldLyricsGlowRadius.Value;
                options.OutlineWidth = config.WorldLyricsOutlineWidth.Value;
                options.ShowTranslation = config.WorldLyricsShowTranslation.Value;
                options.LineHeightFraction = config.WorldLyricsLineHeightFraction.Value;
                options.NextLineScale = config.WorldLyricsNextLineScale.Value;

                options.LineGap = config.WorldLyricsLineGap.Value;
                options.Drift = config.WorldLyricsDrift.Value;
                options.MinDistance = config.WorldLyricsMinDistance.Value;
                options.WidthFraction = config.WorldLyricsWidthFraction.Value;
                options.SideWidthFraction = config.WorldLyricsSideWidthFraction.Value;
                options.VerticalOffset = config.WorldLyricsVerticalOffset.Value;
                options.MaxLines = config.WorldLyricsMaxLines.Value;
                options.NextLineAlpha = config.WorldLyricsNextLineAlpha.Value;
                options.MaxPlayerDistance = config.WorldLyricsMaxPlayerDistance.Value;
                options.FadeStartDistance = config.WorldLyricsFadeStartDistance.Value;
                options.FadeEndDistance = config.WorldLyricsFadeEndDistance.Value;
                options.FadeSeconds = config.WorldLyricsFadeSeconds.Value;

                view.RefreshSettings();

                LyricsDoc doc = _lyricsDoc;
                view.SetVisible(config.WorldLyrics.Value && doc != null && !doc.IsEmpty);
            }
            catch (Exception e)
            {
                Log("world lyrics options failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static WorldLyricsSideLayout ParseSideLayout(string raw)
        {
            if (string.Equals(raw, "Center", StringComparison.OrdinalIgnoreCase)) return WorldLyricsSideLayout.Center;
            if (string.Equals(raw, "LeftOnly", StringComparison.OrdinalIgnoreCase)) return WorldLyricsSideLayout.LeftOnly;
            return WorldLyricsSideLayout.Both;
        }

        /// <summary>Copies the lyric document the lyrics page just fetched into the world-space view.</summary>
        private void ApplyWorldLyrics(LyricsDoc doc)
        {
            WorldLyricsView world = _worldLyrics;
            if (world == null) return;

            try
            {
                _lyricsDoc = doc;
                world.SetDocument(doc);
                Config settings = App.Settings;
                bool enabled = settings == null || settings.WorldLyrics.Value;
                world.SetVisible(enabled && doc != null && !doc.IsEmpty);
            }
            catch (Exception e)
            {
                Log("world lyrics apply failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void IslandFrame()
        {
            WorldLyricsView world = _worldLyrics;
            if (world != null && _player != null)
            {
                try { world.SetPosition(_player.PositionMs); }
                catch (Exception) { }
            }

            IslandWidget island = _island;
            if (island == null) return;
            try
            {
                island.Tick();
            }
            catch (Exception e)
            {
                Log("island tick failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void RefreshAll()
        {
            if (_pages != null)
            {
                for (int i = 0; i < _pages.Length; i++)
                {
                    if (_pages[i] == null) continue;
                    try
                    {
                        _pages[i].Refresh(_context);
                    }
                    catch (Exception e)
                    {
                        Log("page '" + PageNames[i] + "' refresh failed: " + e.GetType().Name + ": " + e.Message);
                    }
                }
            }

            RefreshStatusBar();
            UpdateSourceLabel();
            _allDirty = false;
        }

        private void RefreshStatusBar()
        {
            if (_statusNow == null) return;

            IMusicPlayer player = _player;
            Track current = null;
            long position = 0;
            long duration = 0;
            try
            {
                if (player != null)
                {
                    current = player.Current;
                    position = player.PositionMs;
                    duration = player.DurationMs;
                }
            }
            catch (Exception e)
            {
                Log("status read failed: " + e.GetType().Name + ": " + e.Message);
            }

            string text = current == null
                ? "未在播放"
                : UiFactory.SafeText(current.Title, "未知曲目") + " — " + UiFactory.SafeText(current.Artists, "未知艺人");
            _statusNow.text = text + "  " + UiFactory.FormatMs(position) + " / " + UiFactory.FormatMs(duration);
        }

        private string SafeSourceName()
        {
            return _activeSource != null ? UiFactory.SafeText(_activeSource.DisplayName, _activeSource.Id) : "无";
        }

        private void UpdateSourceLabel()
        {
            try
            {
                if (_sourceLabel == null) return;
                _sourceLabel.text = "音源: " + SafeSourceName();
            }
            catch (Exception e)
            {
                Log("source label refresh failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void SetStatus(string message)
        {
            try
            {
                if (_status != null) _status.text = message ?? string.Empty;
            }
            catch (Exception e)
            {
                Log("status write failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void MarkDirty()
        {
            _allDirty = true;
        }

        private void HookPlayer()
        {
            if (_player == null)
            {
                Log("no IMusicPlayer injected; panel runs in inert mode");
                return;
            }
            try
            {
                _player.TrackChanged += OnTrackChanged;
                _player.PlayingChanged += OnPlayingChanged;
            }
            catch (Exception e)
            {
                Log("player subscription failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void UnhookPlayer()
        {
            if (_player == null) return;
            _player.TrackChanged -= OnTrackChanged;
            _player.PlayingChanged -= OnPlayingChanged;
        }

        private void OnTrackChanged(Track track)
        {
            _pump.Post(MarkDirty);
        }

        private void OnPlayingChanged(bool playing)
        {
            _pump.Post(MarkDirty);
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
    }

    /// <summary>
    /// Per-frame driver for the standing HUD. It sits on the canvas root instead of the window
    /// because the island must tick while the window is hidden, and PanelHostBehaviour's tick only
    /// fires at 0.25s for the window.
    /// </summary>
    internal sealed class IslandDriver : MonoBehaviour
    {
        internal Action Frame;

        private void Update()
        {
            Action frame = Frame;
            if (frame == null) return;
            try
            {
                frame();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MuoniumPEAK/UI] island frame failed: " + e.GetType().Name + ": " + e.Message);
            }
        }
    }
}
