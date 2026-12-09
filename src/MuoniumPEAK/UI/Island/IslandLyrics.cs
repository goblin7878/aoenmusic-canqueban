using System;
using System.Collections.Generic;
using System.Threading;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.UI.Island
{
    /// <summary>
    /// Lyrics state for the island: one <see cref="LyricsDoc"/> for the track now playing plus the
    /// index of the line being sung. Kept apart from the two views so the capsule row and the
    /// expanded list read the same answer, and apart from the widget so a track change cancels the
    /// previous request in exactly one place.
    ///
    /// Threading: the fetch runs on the source's own thread, the reply is posted through the widget's
    /// pump, and every member here is expected to be called on the main thread. Only the pump couples
    /// this class to Unity; it creates no GameObject and reads no clock, so the line lookup is a pure
    /// function of the document and the position.
    /// </summary>
    internal sealed class IslandLyrics
    {
        // Only the NetEase source answers lyric requests; anything else would spend a request to
        // come back empty (a local file carries no song id at all).
        private const string NetEaseSourceId = "netease";

        internal const string IdleText = "未在播放";
        internal const string LoadingText = "歌词获取中…";
        internal const string EmptyText = "暂无歌词";
        internal const string UnsupportedText = "本音源不提供歌词";
        internal const string FailedText = "歌词获取失败";

        private readonly ILyricsSource _source;
        private readonly UiThreadPump _pump;
        private readonly Action<string> _log;

        private CancellationTokenSource _cts;
        private bool _disposed;
        private string _trackKey;
        private LyricsDoc _doc;
        private int _index = -1;
        private string _text;
        private string _status = IdleText;
        private int _version;

        internal IslandLyrics(ILyricsSource source, UiThreadPump pump, Action<string> log)
        {
            _source = source;
            _pump = pump;
            _log = log;
        }

        /// <summary>Bumped on every document/status change, so a view can diff instead of repainting.</summary>
        internal int Version { get { return _version; } }

        /// <summary>The document being shown, or null when the track has none.</summary>
        internal LyricsDoc Doc { get { return _doc; } }

        /// <summary>Why there is nothing to show; empty while a document with lines is loaded.</summary>
        internal string Status { get { return _status; } }

        /// <summary>Index of the line being sung, or -1 during an intro/gap and with no lyrics.</summary>
        internal int CurrentIndex { get { return _index; } }

        /// <summary>Text of the current line; null while nothing is being sung.</summary>
        internal string CurrentText { get { return _text; } }

        /// <summary>
        /// Points the island at the track now playing: cancels the previous request, drops the old
        /// document, then fetches only when the source can answer. A repeated event for the same
        /// track keeps what is already painted instead of refetching.
        /// </summary>
        internal void BeginTrack(Track track)
        {
            if (_disposed) return;

            string key = TrackKey(track);
            if (string.Equals(key, _trackKey, StringComparison.Ordinal)) return;

            _trackKey = key;
            CancelFetch();

            if (track == null)
            {
                SetDocument(null, IdleText);
                return;
            }

            if (_source == null || !string.Equals(track.SourceId, NetEaseSourceId, StringComparison.Ordinal))
            {
                SetDocument(null, UnsupportedText);
                return;
            }

            // Drop the previous track's lines before the request leaves: a capsule still showing the
            // last song's lyric while the new one loads reads as a stale answer, not as loading.
            SetDocument(null, LoadingText);
            FetchAsync(track, key);
        }

        /// <summary>
        /// Recomputes the current line for a playback position. Called every frame from the island's
        /// Tick, so the search is logarithmic and the write is skipped unless the line changed.
        /// </summary>
        internal void SetPosition(long positionMs)
        {
            if (_doc == null || _doc.IsEmpty)
            {
                _index = -1;
                _text = null;
                return;
            }

            int index = IndexAt(positionMs);
            if (index == _index) return;   // per-line throttle: the views only ever hear about changes

            _index = index;
            _text = index >= 0 && index < _doc.Lines.Count ? (_doc.Lines[index].Text ?? string.Empty) : string.Empty;
        }

        /// <summary>
        /// Hard teardown: cancels the in-flight request so a late reply cannot paint a destroyed
        /// island. The pump itself belongs to the widget and is not touched here.
        /// </summary>
        internal void Destroy()
        {
            _disposed = true;
            CancelFetch();
            _trackKey = null;
            SetDocument(null, IdleText);
        }

        private async void FetchAsync(Track track, string key)
        {
            var cts = new CancellationTokenSource();
            _cts = cts;

            try
            {
                LyricsDoc doc = await _source.FetchLyricsDocAsync(track, cts.Token);
                if (cts.IsCancellationRequested) return;

                LyricsDoc snapshot = doc;
                _pump.Post(delegate
                {
                    // Two guards, and not the token source: the finally below clears it before the
                    // pump drains, so identity against _cts would drop every successful reply.
                    if (_disposed) return;
                    if (!string.Equals(_trackKey, key, StringComparison.Ordinal)) return;

                    int lines = snapshot == null ? 0 : snapshot.Lines.Count;
                    SetDocument(snapshot, lines == 0 ? EmptyText : string.Empty);
                    Log("island: lyrics loaded for '" + key + "': " + lines + " line(s)");
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a track change or by Destroy().
            }
            catch (Exception e)
            {
                Log("island: lyrics fetch failed: " + e.GetType().Name + ": " + e.Message);
                if (cts.IsCancellationRequested) return;

                _pump.Post(delegate
                {
                    if (_disposed) return;
                    if (!string.Equals(_trackKey, key, StringComparison.Ordinal)) return;
                    SetDocument(null, FailedText);
                });
            }
            finally
            {
                if (ReferenceEquals(_cts, cts)) _cts = null;
                try { cts.Dispose(); } catch { }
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
                Log("island: lyric cancel failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void SetDocument(LyricsDoc doc, string status)
        {
            _doc = doc;
            _index = -1;
            _text = null;
            _status = status ?? string.Empty;
            _version++;
        }

        /// <summary>
        /// Last line that has already started, or -1 before the first one: an instrumental intro
        /// leaves the row empty rather than showing a line nobody is singing yet.
        /// Word timings decide when the source provides them, because a yrc line really starts at
        /// its first word — that is what the singer hears.
        /// </summary>
        private int IndexAt(long positionMs)
        {
            List<LyricLine> lines = _doc.Lines;
            int low = 0;
            int high = lines.Count - 1;
            int found = -1;

            while (low <= high)
            {
                int middle = (low + high) / 2;
                LyricLine line = lines[middle];
                if (line != null && StartOf(line) <= positionMs)
                {
                    found = middle;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return found;
        }

        /// <summary>First audible moment of a line: its first word when yrc timings exist.</summary>
        private static long StartOf(LyricLine line)
        {
            if (line == null) return long.MaxValue;
            if (line.HasWords && line.Words[0] != null) return line.Words[0].StartMs;
            return line.StartMs;
        }

        private static string TrackKey(Track track)
        {
            if (track == null) return null;
            return (track.SourceId ?? string.Empty) + "/" + (track.Id ?? string.Empty);
        }

        private void Log(string message)
        {
            Action<string> log = _log;
            if (log == null) return;

            try
            {
                log(message);
            }
            catch
            {
                // Logging must never break the widget.
            }
        }
    }
}
