using System;
using System.Collections.Generic;
using System.Threading;
using Muonium.Peak.Core.Contract;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Island
{
    /// <summary>
    /// Dynamic island: a capsule pinned to the top of the screen that always shows what is playing
    /// and expands into a quick-search surface. It talks to the player and the sources through the
    /// Contract interfaces only, so it mounts on any canvas and needs no PlayerPanel.
    ///
    /// Threading: player events can fire on any thread, so they are only queued; every control write
    /// happens inside Tick(), which the owner calls on the main thread each frame.
    /// </summary>
    public sealed class IslandWidget
    {
        private const string RootName = "MuoniumPEAK.Island";
        private const float CapsuleTopMargin = 12f;
        private const int SearchLimit = 20;
        private const int QueuePreview = 10;
        // Same debounce the original island uses for type-to-search: stop typing, then one request.
        private const float SearchDebounceSeconds = 0.3f;
        private const float FadeSeconds = 0.25f;
        private const float RaycastAlphaFloor = 0.02f;
        private const string EmptyKeywordStatus = "输入关键词开始搜索";
        private const string SearchFailedPrefix = "搜索失败：";
        private const string PlayFailedPrefix = "播放失败：";

        private static readonly Color Scrim = new Color(0f, 0f, 0f, 0f);

        private readonly IMusicPlayer _player;
        private readonly IReadOnlyList<IMusicSource> _sources;
        private readonly Action<string> _log;
        private readonly UiThreadPump _pump;
        private readonly IslandTransition _transition = new IslandTransition();
        private readonly ILyricsSource _lyricsSource;
        private readonly IslandLyrics _lyrics;

        private GameObject _root;
        private CanvasGroup _group;
        private Image _scrim;
        private IslandCapsule _capsule;
        private IslandExpandedPanel _panel;
        private GameObject _createdEventSystem;

        private bool _disposed;
        private bool _visible = true;

        private CancellationTokenSource _searchCts;
        private int _searchGeneration;
        private string _pendingKeyword = string.Empty;
        private string _searchedKeyword = string.Empty;
        private float _lastInputSeconds;
        private bool _sourcesLogged;

        // Repaint gates: the lyric document (version) and the line under it (index/text) only reach
        // the controls when one of them actually moved, so a 60 Hz Tick writes no text.
        private int _paintedLyricVersion = -1;
        private int _paintedLyricIndex = -2;
        private string _paintedLyricText;

        private IslandWidget(IMusicPlayer player, IReadOnlyList<IMusicSource> sources, ILyricsSource lyrics, Action<string> log)
        {
            _player = player;
            _sources = sources ?? new IMusicSource[0];
            _log = log;
            _pump = new UiThreadPump(Log);
            _lyricsSource = lyrics;
            _lyrics = new IslandLyrics(lyrics, _pump, Log);
        }

        /// <summary>Builds the island without lyrics; the capsule row simply stays empty.</summary>
        public static IslandWidget Create(RectTransform parent, IMusicPlayer player, IReadOnlyList<IMusicSource> sources, Action<string> log)
        {
            return Create(parent, player, sources, null, log);
        }

        /// <summary>
        /// Builds the island under an existing uGUI parent (a canvas with a GraphicRaycaster).
        /// <paramref name="lyrics"/> is the source behind the capsule row and the expanded lyric list;
        /// null keeps the island useful for a track whose source cannot answer lyric requests.
        /// </summary>
        public static IslandWidget Create(RectTransform parent, IMusicPlayer player, IReadOnlyList<IMusicSource> sources, ILyricsSource lyrics, Action<string> log)
        {
            if (parent == null) throw new ArgumentNullException("parent");

            var widget = new IslandWidget(player, sources, lyrics, log);
            widget.Build(parent);
            return widget;
        }

        /// <summary>Hard show/hide for the host. Hiding also collapses, so the next show starts small.</summary>
        public void SetVisible(bool visible)
        {
            if (_disposed) return;

            try
            {
                _visible = visible;
                if (_root != null && _root.activeSelf != visible) _root.SetActive(visible);

                if (!visible)
                {
                    Collapse();
                    return;
                }

                _pump.Drain();
                RefreshAll();
            }
            catch (Exception e)
            {
                Log("island: SetVisible failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// The single per-frame entry point: drains event callbacks posted by other threads, advances
        /// the morph clock, then refreshes progress, the debounced search and the idle fade.
        /// </summary>
        public void Tick()
        {
            if (_disposed) return;

            try
            {
                _pump.Drain();
                if (!_visible) return;

                float delta = Time.unscaledDeltaTime;
                _transition.Tick(delta);
                ApplyTransition();

                // The status is read from the player on every frame, not only on PlayingChanged:
                // one missed event would otherwise leave the capsule reporting the wrong state until
                // the next transition. Read once here and share it with the fade decision.
                Track current = Current();
                RefreshPlaybackState(current);

                RefreshProgress();
                RefreshLyrics();
                ConsumeDebouncedSearch();
                RefreshFade(current != null, delta);
            }
            catch (Exception e)
            {
                Log("island: tick failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Tears the widget down. Unhooks first so no new callback is queued, then drops everything
        /// already queued: an event that lands after this point cannot reach a destroyed control.
        /// </summary>
        public void Destroy()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                UnhookPlayer();
            }
            catch (Exception e)
            {
                Log("island: event unhook failed: " + e.GetType().Name + ": " + e.Message);
            }

            CancelSearch();
            if (_lyrics != null)
            {
                try { _lyrics.Destroy(); } catch (Exception e) { Log("island: lyrics release failed: " + e.GetType().Name + ": " + e.Message); }
            }
            _pump.Clear();

            if (_panel != null)
            {
                try { _panel.Clear(); } catch (Exception e) { Log("island: panel clear failed: " + e.GetType().Name + ": " + e.Message); }
                _panel = null;
            }
            if (_capsule != null)
            {
                // Releases the capsule's CoverView (it unpins its cache entry) before the root dies.
                try { _capsule.Clear(); } catch (Exception e) { Log("island: capsule clear failed: " + e.GetType().Name + ": " + e.Message); }
                _capsule = null;
            }
            _scrim = null;
            _group = null;

            if (_root != null)
            {
                try { UnityEngine.Object.Destroy(_root); } catch (Exception e) { Log("island: root destroy failed: " + e.GetType().Name + ": " + e.Message); }
                _root = null;
            }

            if (_createdEventSystem != null)
            {
                // Only the EventSystem this widget created is destroyed; a reused one belongs to the game.
                try { UnityEngine.Object.Destroy(_createdEventSystem); } catch (Exception e) { Log("island: input module destroy failed: " + e.GetType().Name + ": " + e.Message); }
                _createdEventSystem = null;
            }

        }

        private void Build(RectTransform parent)
        {
            UiFontProvider.Initialize(Log);
            // No EventSystem bootstrapping here: the island is a HUD and the panel owns the pointer hookup.
            _createdEventSystem = null;

            _root = UiFactory.NewObject(RootName, parent);
            var rootRect = (RectTransform)_root.transform;
            // Full-canvas: the blank-area dismiss target needs the whole screen, and the capsule and
            // panel anchor themselves to the top instead of the root's own box.
            UiFactory.Stretch(rootRect, 0f, 0f, 0f, 0f);

            _group = _root.AddComponent<CanvasGroup>();
            _group.alpha = 0f;
            _group.blocksRaycasts = false;

            BuildScrim(rootRect);

            _capsule = new IslandCapsule();
            _capsule.Build(rootRect, Toggle, OnPlayPauseClicked, Log);
            PlaceTopCenter(_capsule.Root, CapsuleTopMargin, IslandCapsule.Width, IslandCapsule.Height);

            _panel = new IslandExpandedPanel();
            var hooks = new IslandPanelHooks
            {
                SearchChanged = OnSearchChanged,
                SearchSubmitted = OnSearchSubmitted,
                ResultClicked = OnResultClicked,
                QueueClicked = OnQueueClicked,
                LyricClicked = OnLyricClicked,
                Previous = OnPreviousClicked,
                Next = OnNextClicked,
                Stop = OnStopClicked,
            };
            _panel.Build(rootRect, hooks, Log);
            PlaceTopCenter(_panel.Root, CapsuleTopMargin + IslandCapsule.Height + IslandExpandedPanel.GapBelowCapsule,
                IslandExpandedPanel.Width, IslandExpandedPanel.Height);

            HookPlayer();
            RefreshAll();
            _lyrics.BeginTrack(Current());
            RefreshLyrics();

            Log("island built: capsule " + IslandCapsule.Width + "x" + IslandCapsule.Height
                + ", panel " + IslandExpandedPanel.Width + "x" + IslandExpandedPanel.Height
                + ", " + _sources.Count + " source(s), lyrics "
                + (_lyricsSource == null ? "off" : "on") + ", font '" + UiFontProvider.Name + "'");
        }

        /// <summary>
        /// Invisible full-screen click catcher. It sits behind the capsule and the panel, so a click
        /// that misses both is what dismisses the expanded state, and it only exists while expanded.
        /// </summary>
        private void BuildScrim(RectTransform parent)
        {
            _scrim = UiFactory.NewImage("Scrim", parent, Scrim);
            UiFactory.Stretch(UiFactory.RectOf(_scrim), 0f, 0f, 0f, 0f);
            _scrim.raycastTarget = true;

            var button = _scrim.gameObject.AddComponent<Button>();
            button.targetGraphic = _scrim;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(delegate { Collapse(); });
        }

        private static void PlaceTopCenter(RectTransform rect, float topOffset, float width, float height)
        {
            rect.anchorMin = new Vector2(0.5f, 1f);
            rect.anchorMax = new Vector2(0.5f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -topOffset);
            rect.sizeDelta = new Vector2(width, height);
        }

        // ------------------------------------------------------------------ events

        private void HookPlayer()
        {
            if (_player == null)
            {
                Log("island: no IMusicPlayer injected; capsule stays in inert mode");
                return;
            }

            try
            {
                _player.TrackChanged += OnTrackChanged;
                _player.PlayingChanged += OnPlayingChanged;
            }
            catch (Exception e)
            {
                Log("island: player subscription failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void UnhookPlayer()
        {
            if (_player == null) return;
            _player.TrackChanged -= OnTrackChanged;
            _player.PlayingChanged -= OnPlayingChanged;
        }

        /// <summary>Queues only: the payload thread is unknown, so the write waits for Tick().</summary>
        private void OnTrackChanged(Track track)
        {
            _pump.Post(delegate
            {
                if (_disposed) return;
                // The lyric request belongs to the old track: cancel it and let the capsule keep
                // showing the new title even when the source cannot answer.
                _lyrics.BeginTrack(Current());
                RefreshAll();
                RefreshLyrics();
                if (Current() == null && _transition.IsExpanded) Collapse();
            });
        }

        private void OnPlayingChanged(bool playing)
        {
            _pump.Post(delegate
            {
                if (_disposed) return;
                // The payload is only a hint: the authoritative value is read again here, and again
                // on every Tick, so a dropped or stale event costs at most one frame.
                RefreshPlaybackState(Current());
            });
        }

        // ------------------------------------------------------------------ expand / collapse

        private void Toggle()
        {
            if (_disposed) return;
            if (_transition.IsExpanded) Collapse();
            else Expand();
        }

        private void Expand()
        {
            if (_disposed || _panel == null) return;

            if (Current() == null)
            {
                Log("island: nothing playing, expand ignored");
                return;
            }

            _transition.BeginOpen();
            RefreshQueue();
            ApplyTransition();
        }

        private void Collapse()
        {
            if (_disposed) return;
            // An in-flight search belongs to the surface being dismissed; results stay painted so
            // reopening is instant.
            CancelSearch();
            _transition.BeginClose();
            ApplyTransition();
        }

        private void ApplyTransition()
        {
            if (_panel != null) _panel.ApplyTransition(_transition.Progress);

            if (_scrim != null)
            {
                bool needed = !_transition.IsIdle;
                if (_scrim.gameObject.activeSelf != needed) _scrim.gameObject.SetActive(needed);
            }
        }

        // ------------------------------------------------------------------ refresh

        private void RefreshAll()
        {
            if (_disposed) return;

            Track current = Current();
            if (_capsule != null) _capsule.SetTrack(current);
            // Cover, title and artist of both surfaces follow the current track; CoverView.SetUrl is
            // a no-op when the URL did not move, so this stays cheap on repeat refreshes.
            if (_panel != null) _panel.SetNowPlaying(current);
            RefreshPlaybackState(current);

            RefreshProgress();
            RefreshQueue();
        }

        /// <summary>
        /// The one place that decides what the two surfaces show about playback. It reads
        /// <see cref="IMusicPlayer.IsPlaying"/> on every call (every frame from Tick), so a missed
        /// PlayingChanged cannot latch a wrong state; the controls themselves write only on change.
        /// </summary>
        private void RefreshPlaybackState(Track current)
        {
            bool hasTrack = current != null;
            bool playing = hasTrack && IsPlaying();

            if (_capsule != null) _capsule.SetPlaybackState(hasTrack, playing);
            if (_panel != null) _panel.SetPlayingState(hasTrack, playing);
        }

        private void RefreshProgress()
        {
            if (_capsule == null) return;

            long position = 0;
            long duration = 0;
            if (_player != null)
            {
                try
                {
                    position = _player.PositionMs;
                    duration = _player.DurationMs;
                }
                catch (Exception e)
                {
                    Log("island: position read failed: " + e.GetType().Name + ": " + e.Message);
                    return;
                }
            }

            _capsule.SetProgress(position, duration);
        }

        /// <summary>
        /// Feeds the playback position to the lyric state and repaints only what moved: the capsule
        /// row on a new line, the list highlight on a new line index, the list rows on a new document.
        /// Everything runs inside Tick, so no Unity call ever happens on the source's thread.
        /// </summary>
        private void RefreshLyrics()
        {
            if (_lyrics == null) return;

            long position = 0L;
            if (_player != null)
            {
                try { position = _player.PositionMs; }
                catch (Exception e)
                {
                    Log("island: position read failed: " + e.GetType().Name + ": " + e.Message);
                    return;
                }
            }

            _lyrics.SetPosition(position);

            if (_lyrics.Version != _paintedLyricVersion)
            {
                _paintedLyricVersion = _lyrics.Version;
                _paintedLyricIndex = -2;   // the rebuilt rows carry no highlight yet
                if (_panel != null) _panel.PopulateLyrics(_lyrics.Doc, _lyrics.Status);
            }

            if (_capsule != null)
            {
                string text = _lyrics.CurrentText;
                if (!string.Equals(text, _paintedLyricText, StringComparison.Ordinal))
                {
                    _paintedLyricText = text;
                    _capsule.SetLyricLine(text);
                }
            }

            if (_panel != null)
            {
                if (_lyrics.CurrentIndex != _paintedLyricIndex)
                {
                    _paintedLyricIndex = _lyrics.CurrentIndex;
                    _panel.HighlightLyric(_paintedLyricIndex);
                }
                _panel.TickLyricsScroll();
            }
        }

        private void RefreshQueue()
        {
            if (_panel == null) return;

            IReadOnlyList<Track> queue = null;
            if (_player != null)
            {
                try { queue = _player.Queue; }
                catch (Exception e) { Log("island: queue read failed: " + e.GetType().Name + ": " + e.Message); }
            }

            Track current = Current();
            _panel.PopulateQueue(queue, current, QueuePreview);
            _panel.HighlightCurrent(current);
        }

        /// <summary>
        /// Fades the whole island out when nothing is current. Transparency rather than SetActive:
        /// the capsule must still react to the first TrackChanged, and a 0.25 s ramp reads as the
        /// island breathing out instead of blinking away.
        /// </summary>
        private void RefreshFade(bool hasTrack, float delta)
        {
            if (_group == null) return;

            float target = hasTrack ? 1f : 0f;
            float alpha = Mathf.MoveTowards(_group.alpha, target, delta / FadeSeconds);
            if (!Mathf.Approximately(_group.alpha, alpha)) _group.alpha = alpha;

            bool interactive = alpha > RaycastAlphaFloor;
            if (_group.blocksRaycasts != interactive)
            {
                _group.blocksRaycasts = interactive;
                _group.interactable = interactive;
            }
        }

        // ------------------------------------------------------------------ search

        private void OnSearchChanged(string text)
        {
            if (_disposed || _panel == null) return;

            _pendingKeyword = (text ?? string.Empty).Trim();
            _lastInputSeconds = Time.unscaledTime;

            if (_pendingKeyword.Length > 0) return;

            // Clearing the field drops the pending request instead of spending the debounce window.
            _searchedKeyword = string.Empty;
            CancelSearch();
            _panel.ClearResults();
            _panel.SetStatus(EmptyKeywordStatus);
        }

        private void OnSearchSubmitted(string text)
        {
            if (_disposed) return;

            string keyword = (text ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                if (_panel != null) _panel.SetStatus(EmptyKeywordStatus);
                return;
            }

            // Enter bypasses the debounce window and re-runs even for the keyword already searched.
            _pendingKeyword = keyword;
            _searchedKeyword = keyword;
            RunSearch(keyword);
        }

        private void ConsumeDebouncedSearch()
        {
            if (_panel == null || !_transition.IsExpanded) return;
            if (_pendingKeyword.Length == 0) return;
            if (string.Equals(_pendingKeyword, _searchedKeyword, StringComparison.Ordinal)) return;
            if (Time.unscaledTime - _lastInputSeconds < SearchDebounceSeconds) return;

            _searchedKeyword = _pendingKeyword;
            RunSearch(_pendingKeyword);
        }

        private void RunSearch(string keyword)
        {
            IMusicSource source = ResolveSource();
            if (source == null)
            {
                _panel.SetStatus("没有可用音源");
                return;
            }

            CancelSearch();
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            int generation = ++_searchGeneration;

            _panel.SetStatus("搜索中…");
            SearchAsync(source, keyword, cts, generation);
        }

        private async void SearchAsync(IMusicSource source, string keyword, CancellationTokenSource cts, int generation)
        {
            try
            {
                IReadOnlyList<Track> found = await source.SearchAsync(keyword, SearchLimit, cts.Token);
                if (cts.IsCancellationRequested) return;
                IReadOnlyList<Track> snapshot = found;
                string echoed = keyword;
                _pump.Post(delegate
                {
                    // Two guards: a newer request (or a torn-down widget) owns the surface now.
                    if (_disposed || _panel == null || generation != _searchGeneration) return;
                    _panel.PopulateResults(snapshot, echoed);
                    _panel.HighlightCurrent(Current());
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer keyword or dismissed by a collapse.
            }
            catch (Exception e)
            {
                Log("island: search failed: " + e.GetType().Name + ": " + e.Message);
                string message = e.Message;
                _pump.Post(delegate
                {
                    if (_disposed || _panel == null || generation != _searchGeneration) return;
                    _panel.SetStatus(SearchFailedPrefix + message);
                });
            }
            finally
            {
                if (ReferenceEquals(_searchCts, cts)) _searchCts = null;
                try { cts.Dispose(); } catch { }
            }
        }

        private void CancelSearch()
        {
            CancellationTokenSource cts = _searchCts;
            _searchCts = null;
            if (cts == null) return;

            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch (Exception e)
            {
                Log("island: search cancel failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Search runs on the source that owns the current track, so a queue mixing two catalogues
        /// still searches the catalogue it is playing from; otherwise the first source answers.
        /// </summary>
        private IMusicSource ResolveSource()
        {
            if (_sources.Count == 0) return null;

            Track current = Current();
            string sourceId = current != null ? current.SourceId : null;
            if (!string.IsNullOrEmpty(sourceId))
            {
                for (int i = 0; i < _sources.Count; i++)
                {
                    IMusicSource candidate = _sources[i];
                    if (candidate != null && string.Equals(candidate.Id, sourceId, StringComparison.Ordinal)) return candidate;
                }
            }

            IMusicSource fallback = _sources[0];
            if (!_sourcesLogged)
            {
                _sourcesLogged = true;
                Log("island: search uses source '" + (fallback != null ? fallback.Id : "none") + "'");
            }
            return fallback;
        }

        // ------------------------------------------------------------------ transport

        private void OnPlayPauseClicked()
        {
            try
            {
                if (_player == null) return;

                Track current = Current();
                if (current == null) return;

                if (IsPlaying()) _player.Pause();
                else _player.Resume();

                // Straight back to the source of truth: the widget never caches what it just did.
                RefreshPlaybackState(current);
            }
            catch (Exception e)
            {
                Log("island: play/pause failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OnPreviousClicked()
        {
            SkipAsync("skip previous", true);
        }

        private void OnNextClicked()
        {
            SkipAsync("skip next", false);
        }

        private async void SkipAsync(string what, bool previous)
        {
            if (_player == null) return;

            try
            {
                if (previous) await _player.SkipPreviousAsync();
                else await _player.SkipNextAsync();

                _pump.Post(delegate
                {
                    if (_disposed) return;
                    RefreshAll();
                });
            }
            catch (Exception e)
            {
                Log("island: " + what + " failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OnStopClicked()
        {
            try
            {
                if (_player == null) return;
                _player.Stop();
                Collapse();
                RefreshAll();
            }
            catch (Exception e)
            {
                Log("island: stop failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OnResultClicked(Track track)
        {
            if (track == null || _player == null) return;

            try
            {
                // Queue first, then play explicitly: Enqueue alone does not start playback.
                _player.Enqueue(new[] { track }, false);
                PlayAsync(track);
            }
            catch (Exception e)
            {
                Log("island: result click failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OnQueueClicked(Track track)
        {
            if (track == null) return;
            PlayAsync(track);
        }

        /// <summary>A lyric row jumps to its own start; the next Tick repaints the highlight from PositionMs.</summary>
        private void OnLyricClicked(long positionMs)
        {
            try
            {
                if (_player != null) _player.SeekTo(positionMs);
            }
            catch (Exception e)
            {
                Log("island: lyric seek failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private async void PlayAsync(Track track)
        {
            IMusicPlayer player = _player;
            if (player == null) return;

            try
            {
                await player.PlayAsync(track, CancellationToken.None);
                _pump.Post(delegate
                {
                    if (_disposed) return;
                    RefreshAll();
                });
            }
            catch (Exception e)
            {
                Log("island: play failed: " + e.GetType().Name + ": " + e.Message);
                string message = e.Message;
                _pump.Post(delegate
                {
                    if (_disposed || _panel == null) return;
                    _panel.SetStatus(PlayFailedPrefix + message);
                });
            }
        }

        // ------------------------------------------------------------------ player reads

        private Track Current()
        {
            if (_player == null) return null;

            try
            {
                return _player.Current;
            }
            catch (Exception e)
            {
                Log("island: current read failed: " + e.GetType().Name + ": " + e.Message);
                return null;
            }
        }

        private bool IsPlaying()
        {
            if (_player == null) return false;

            try
            {
                return _player.IsPlaying;
            }
            catch (Exception e)
            {
                Log("island: IsPlaying read failed: " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        private void Log(string message)
        {
            try
            {
                if (_log != null) _log(message);
            }
            catch
            {
                // Logging must never break the widget.
            }
        }
    }
}
