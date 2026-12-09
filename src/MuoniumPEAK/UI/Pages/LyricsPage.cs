using System;
using System.Threading;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.UI.Lyrics;
using UnityEngine;
using UnityEngine.UI;

namespace Muonium.Peak.UI.Pages
{
    /// <summary>
    /// Lyrics page: hosts <see cref="LyricsView"/> in the lyric body and feeds it from the injected
    /// <see cref="ILyricsSource"/>. The dynamic island is still only a mount point (see
    /// <c>Lyrics.IslandHost</c>): it is separate work, so nothing here references an island type.
    /// The view owns nothing async, so the fetch lifetime, the track-change subscription and the
    /// per-tick position feed all live here and die with the page.
    /// </summary>
    internal sealed class LyricsPage : IPlayerPage
    {
        // Local files carry no NetEase song id, so a lyric request could only come back empty.
        private const string LocalSourceId = "local";
        private const string EmptyLyricsText = "暂无歌词";
        private const string FetchFailedText = "歌词获取失败";
        private const string NoSourceText = "本音源不提供歌词";

        private PlayerPageContext _context;
        private RectTransform _islandHost;
        private RectTransform _lyricsHost;
        private Text _status;
        private LyricsView _view;
        private CancellationTokenSource _cts;
        private string _loadedTrackKey;

        public void Build(RectTransform parent, PlayerPageContext context)
        {
            _context = context;

            RectTransform captionBand = UiFactory.NewBand("Lyrics.Caption", parent, 0f, 22f, 0f, 0f);
            Text caption = UiFactory.NewText("Lyrics.Caption.Text", captionBand, "歌词", UiTheme.FontCaption, TextAnchor.MiddleLeft, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(caption), 0f, 0f, 280f, 0f);

            _status = UiFactory.NewText("Lyrics.Caption.Status", captionBand, string.Empty, UiTheme.FontCaption, TextAnchor.MiddleRight, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(_status), 0f, 0f, 0f, 0f);

            // Island mount point: fixed-height band above the lyric body. Not wired in this milestone.
            _islandHost = UiFactory.NewBand("Lyrics.IslandHost", parent, 26f, 64f, 0f, 0f);
            Image islandFrame = UiFactory.NewPanel("Lyrics.IslandHost.Frame", _islandHost, UiTheme.Surface, UiTheme.RadiusCard);
            UiFactory.Stretch(UiFactory.RectOf(islandFrame), 0f, 0f, 0f, 0f);
            Text islandPlaceholder = UiFactory.NewText("Lyrics.IslandHost.Placeholder", _islandHost, "灵动岛挂点（IslandView 待接入）", UiTheme.FontCaption, TextAnchor.MiddleCenter, UiTheme.TextDim);
            UiFactory.Stretch(UiFactory.RectOf(islandPlaceholder), 16f, 0f, 16f, 0f);

            // Lyric body: background first, then the view stretched over it.
            _lyricsHost = UiFactory.NewFill("Lyrics.Host", parent, 98f, 0f, 0f, 0f);
            Image hostFrame = UiFactory.NewPanel("Lyrics.Host.Frame", _lyricsHost, UiTheme.Surface, UiTheme.RadiusPanel);
            UiFactory.Stretch(UiFactory.RectOf(hostFrame), 0f, 0f, 0f, 0f);

            _view = LyricsView.Create(_lyricsHost, OnSeekRequested, context.Log);

            if (context.Player != null)
            {
                try
                {
                    context.Player.TrackChanged += OnTrackChanged;
                }
                catch (Exception e)
                {
                    Report("track subscription failed", e);
                }
            }

            context.AddCleanup(Release);
            LoadForCurrentTrack();
        }

        public void Refresh(PlayerPageContext context)
        {
            try
            {
                if (context == null || _view == null) return;

                // The view throttles its own rebuild, so feeding it every tick is the intended use.
                IMusicPlayer player = context.Player;
                if (player == null) return;

                long position = 0;
                try
                {
                    position = player.PositionMs;
                }
                catch (Exception e)
                {
                    Report("position read failed", e);
                    return;
                }

                _view.SetPosition(position);
            }
            catch (Exception e)
            {
                Report("refresh failed", e);
            }
        }

        /// <summary>
        /// Player events may fire off the main thread, so the reload is queued and runs inside the
        /// shell's pump drain instead of touching the view here.
        /// </summary>
        private void OnTrackChanged(Track track)
        {
            PlayerPageContext context = _context;
            if (context == null || context.Pump == null) return;
            context.Pump.Post(LoadForCurrentTrack);
        }

        private void LoadForCurrentTrack()
        {
            try
            {
                PlayerPageContext context = _context;
                if (context == null || _view == null) return;

                Track track = null;
                try
                {
                    if (context.Player != null) track = context.Player.Current;
                }
                catch (Exception e)
                {
                    Report("current track read failed", e);
                }

                string key = TrackKey(track);
                if (string.Equals(key, _loadedTrackKey, StringComparison.Ordinal)) return;
                _loadedTrackKey = key;

                CancelFetch();

                if (track == null)
                {
                    _view.Clear();
                    SetStatus(string.Empty);
                    return;
                }

                if (context.Lyrics == null)
                {
                    _view.Clear();
                    SetStatus(NoSourceText);
                    return;
                }

                if (string.Equals(track.SourceId, LocalSourceId, StringComparison.Ordinal))
                {
                    _view.Clear();
                    SetStatus(EmptyLyricsText);
                    return;
                }

                FetchAsync(context, track);
            }
            catch (Exception e)
            {
                Report("load failed", e);
            }
        }

        private async void FetchAsync(PlayerPageContext context, Track track)
        {
            CancellationTokenSource cts;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
            }
            catch (ObjectDisposedException)
            {
                // Panel already torn down: nothing to fetch for.
                return;
            }

            _cts = cts;

            try
            {
                LyricsDoc doc = await context.Lyrics.FetchLyricsDocAsync(track, cts.Token);
                if (cts.IsCancellationRequested) return;
                LyricsDoc snapshot = doc;
                Track requested = track;
                context.Pump.Post(delegate { ApplyDocument(requested, snapshot); });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a track change or by Destroy().
            }
            catch (Exception e)
            {
                Report("fetch failed", e);
                if (cts.IsCancellationRequested) return;
                context.Pump.Post(ApplyFailure);
            }
            finally
            {
                if (ReferenceEquals(_cts, cts)) _cts = null;
                try { cts.Dispose(); } catch { }
            }
        }

        private void ApplyDocument(Track requested, LyricsDoc doc)
        {
            if (_context != null && _context.ReportLyrics != null) _context.ReportLyrics(doc);
            try
            {
                if (_context == null || _view == null) return;

                // A reply for the previous track must not overwrite the one now playing.
                Track current = null;
                try
                {
                    if (_context.Player != null) current = _context.Player.Current;
                }
                catch (Exception e)
                {
                    Report("current track read failed", e);
                }

                if (!SameTrack(requested, current)) return;

                _view.SetDocument(doc);
                SetStatus(doc == null || doc.IsEmpty ? EmptyLyricsText : string.Empty);
            }
            catch (Exception e)
            {
                Report("apply document failed", e);
            }
        }

        private void ApplyFailure()
        {
            try
            {
                if (_view != null) _view.Clear();
                SetStatus(FetchFailedText);
            }
            catch (Exception e)
            {
                Report("apply failure failed", e);
            }
        }

        private void OnSeekRequested(long positionMs)
        {
            try
            {
                IMusicPlayer player = _context != null ? _context.Player : null;
                if (player != null) player.SeekTo(positionMs);
            }
            catch (Exception e)
            {
                Report("seek failed", e);
            }
        }

        private void CancelFetch()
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
            PlayerPageContext context = _context;
            if (context != null && context.Player != null)
            {
                try
                {
                    context.Player.TrackChanged -= OnTrackChanged;
                }
                catch (Exception e)
                {
                    Report("track unsubscribe failed", e);
                }
            }

            CancelFetch();

            if (_view != null)
            {
                try
                {
                    _view.Destroy();
                }
                catch (Exception e)
                {
                    Report("view destroy failed", e);
                }
                _view = null;
            }

            _loadedTrackKey = null;
        }

        private static string TrackKey(Track track)
        {
            if (track == null) return string.Empty;
            return (track.SourceId ?? string.Empty) + "/" + (track.Id ?? string.Empty);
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
                if (_status != null) _status.text = message ?? string.Empty;
            }
            catch (Exception e)
            {
                Report("status write failed", e);
            }
        }

        private void Report(string what, Exception e)
        {
            try
            {
                if (_context != null && _context.Log != null) _context.Log("lyrics page: " + what + ": " + e.GetType().Name + ": " + e.Message);
            }
            catch
            {
                // Logging must never break the page.
            }
        }
    }
}
