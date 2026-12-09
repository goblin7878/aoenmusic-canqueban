using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.Core.Playback;
using UnityEngine;

namespace Muonium.Peak.Audio
{
    /// <summary>
    /// <see cref="IMusicPlayer"/> over <see cref="PlayQueue"/> + <see cref="UnityAudioEngine"/>, optionally resolving
    /// streams through an <see cref="IMusicSource"/>. Public members are main-thread oriented (the UI calls them);
    /// both events are raised on the main thread only, whatever thread the work came back on.
    /// </summary>
    public sealed class UnityMusicPlayer : IMusicPlayer, IDisposable
    {
        private readonly object _gate = new object();
        private readonly PlayQueue _queue;
        private readonly UnityAudioEngine _engine;
        private readonly AudioCache _cache;
        private readonly IMusicSource _source;

        private Track _current;
        private CancellationTokenSource _playCts;
        private int _generation;
        private long _pendingSeekMs = -1L;
        private bool _playing;
        private bool _disposed;

        /// <param name="engine">Audio backend; owns the AudioClip lifetime.</param>
        /// <param name="queue">Defaults to a fresh queue.</param>
        /// <param name="cache">Defaults to the engine's cache; both being null means downloads go to a temp file.</param>
        /// <param name="source">May be null: the player then queues tracks but cannot resolve a stream.</param>
        public UnityMusicPlayer(UnityAudioEngine engine, PlayQueue queue = null, AudioCache cache = null, IMusicSource source = null)
        {
            if (engine == null)
            {
                throw new ArgumentNullException(nameof(engine));
            }

            _engine = engine;
            _queue = queue ?? new PlayQueue();
            _cache = cache ?? engine.Cache;
            _source = source;
            _engine.Ended += OnEngineEnded;
        }

        public event Action<Track> TrackChanged;

        public event Action<bool> PlayingChanged;

        public Track Current
        {
            get { return _current; }
        }

        public bool IsPlaying
        {
            get { return _playing && _engine.IsPlaying; }
        }

        public long PositionMs
        {
            get { return _engine.PositionMs; }
        }

        public long DurationMs
        {
            get { return _engine.DurationMs; }
        }

        public float Volume
        {
            get { return _engine.Volume; }
            set { _engine.Volume = value; }
        }

        public IReadOnlyList<Track> Queue
        {
            get { return _queue.Items; }
        }

        /// <summary>Queue model, for the UI's repeat/shuffle controls.</summary>
        public PlayQueue QueueModel
        {
            get { return _queue; }
        }

        public UnityAudioEngine Engine
        {
            get { return _engine; }
        }

        public RepeatMode Repeat
        {
            get { return _queue.Repeat; }
            set { _queue.Repeat = value; }
        }

        public bool Shuffle
        {
            get { return _queue.Shuffle; }
            set { _queue.Shuffle = value; }
        }

        /// <summary>One immutable snapshot the UI can read instead of polling five members.</summary>
        public PlaybackState State
        {
            get { return new PlaybackState(_current, IsPlaying, PositionMs, DurationMs); }
        }

        /// <summary>Appends tracks; with <paramref name="playNow"/> the first of them starts loading immediately.</summary>
        public void Enqueue(IEnumerable<Track> tracks, bool playNow)
        {
            ThrowIfDisposed();
            if (tracks == null)
            {
                return;
            }

            List<Track> batch = new List<Track>(tracks);
            Track first = null;
            for (int i = 0; i < batch.Count; i++)
            {
                if (batch[i] != null)
                {
                    first = batch[i];
                    break;
                }
            }

            if (first == null)
            {
                return;
            }

            _queue.AddRange(batch);

            if (playNow)
            {
                StartPlayback(first);
            }
        }

        public Task PlayAsync(Track track, CancellationToken ct)
        {
            ThrowIfDisposed();
            if (track == null)
            {
                Stop();
                return Task.CompletedTask;
            }

            return PlayCoreAsync(track, ct);
        }

        public void Pause()
        {
            _engine.Pause();
            SetPlaying(false);
        }

        public void Resume()
        {
            _engine.Resume();
            SetPlaying(_engine.IsPlaying);
        }

        /// <summary>
        /// Jumps inside the current track (lyrics view). Ignored when no track is current. While a decode is still
        /// running the target is remembered and applied the moment the clip starts, so a click on a lyric line
        /// during loading is not lost. Never raises <see cref="TrackChanged"/>.
        /// </summary>
        public void SeekTo(long positionMs)
        {
            if (_disposed || _current == null)
            {
                return;
            }

            long target = positionMs > 0L ? positionMs : 0L;

            if (!_engine.IsLoaded)
            {
                lock (_gate)
                {
                    _pendingSeekMs = target;
                }

                return;
            }

            lock (_gate)
            {
                _pendingSeekMs = -1L;
            }

            Track owner = _current;
            if (MainThreadDispatcher.IsMainThread)
            {
                ApplySeek(owner, target);
                return;
            }

            MainThreadDispatcher.Post(() => ApplySeek(owner, target));
        }

        private void ApplySeek(Track owner, long positionMs)
        {
            // A queued hop may land after a track switch: never seek the clip that replaced the target.
            if (_disposed || !ReferenceEquals(owner, _current) || !_engine.IsLoaded)
            {
                return;
            }

            bool wasPlaying = _engine.IsPlaying;
            if (!_engine.SeekTo(positionMs))
            {
                return;
            }

            bool playing = _engine.IsPlaying;
            if (playing != wasPlaying)
            {
                // Only a seek that really stopped playback (for example to the very end) reports a state change.
                SetPlaying(playing);
            }
        }

        /// <summary>Applies a seek that arrived while the clip was still being decoded. Main thread only.</summary>
        private void ApplyPendingSeek()
        {
            long pending;
            lock (_gate)
            {
                pending = _pendingSeekMs;
                _pendingSeekMs = -1L;
            }

            if (pending < 0L)
            {
                return;
            }

            ApplySeek(_current, pending);
        }

        public Task SkipNextAsync()
        {
            ThrowIfDisposed();
            if (!_queue.Next(false))
            {
                Stop();
                return Task.CompletedTask;
            }

            return PlayCurrentAsync();
        }

        public Task SkipPreviousAsync()
        {
            ThrowIfDisposed();
            if (!_queue.Previous())
            {
                return RestartCurrentAsync();
            }

            return PlayCurrentAsync();
        }

        /// <summary>Stops, destroys the loaded AudioClip and aborts a pending load.</summary>
        public void Stop()
        {
            CancelPendingPlay();
            _engine.Unload();
            SetCurrent(null);
            SetPlaying(false);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelPendingPlay();
            _engine.Ended -= OnEngineEnded;
            _engine.Unload();
            _engine.Dispose();
            _current = null;
            _playing = false;
        }

        private async Task PlayCoreAsync(Track track, CancellationToken ct)
        {
            if (_source == null)
            {
                throw new InvalidOperationException(
                    "UnityMusicPlayer has no IMusicSource, so there is no stream to resolve for '" + track + "'.");
            }

            CancellationTokenSource own = BeginPlay(out int generation);
            CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, own.Token);
            try
            {
                // Show the new track immediately; the download must not delay the UI reaction.
                await MainThreadDispatcher.RunOnMainAsync(() =>
                {
                    _queue.TrySelect(track);
                    SetCurrent(track);
                }).ConfigureAwait(false);

                StreamUrl stream = await _source.ResolveStreamAsync(track, linked.Token).ConfigureAwait(false);
                if (stream == null || string.IsNullOrWhiteSpace(stream.Url))
                {
                    throw new InvalidOperationException("Source returned no playable stream for '" + track + "'.");
                }

                if (generation != Volatile.Read(ref _generation))
                {
                    return;
                }

                string extension = string.IsNullOrEmpty(stream.Format)
                    ? AudioCache.ExtensionFromUrl(stream.Url)
                    : stream.Format;
                string cachePath = _cache == null
                    ? null
                    : _cache.GetOrCreatePath(string.IsNullOrEmpty(track.SourceId) ? _source.Id : track.SourceId, track.Id, stream.Quality, extension);

                AudioClip clip = await _engine.LoadAsync(stream, cachePath, linked.Token).ConfigureAwait(false);

                if (generation != Volatile.Read(ref _generation))
                {
                    // A newer play/skip/stop took over while decoding: never let the stale clip reach the source.
                    await MainThreadDispatcher.RunOnMainAsync(() => _engine.Discard(clip)).ConfigureAwait(false);
                    return;
                }

                await MainThreadDispatcher.RunOnMainAsync(() =>
                {
                    _engine.Play(clip);
                    SetPlaying(true);
                    ApplyPendingSeek();
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer request or cancelled by the caller: not an error.
            }
            finally
            {
                linked.Dispose();
            }
        }

        private Task PlayCurrentAsync()
        {
            Track track = _queue.Current;
            if (track == null)
            {
                Stop();
                return Task.CompletedTask;
            }

            return PlayAsync(track, CancellationToken.None);
        }

        /// <summary>Already at the head of the queue: replay the loaded clip from zero instead of dropping playback.</summary>
        private Task RestartCurrentAsync()
        {
            if (_queue.Current == null)
            {
                Stop();
                return Task.CompletedTask;
            }

            _engine.Stop();
            _engine.Play();
            SetPlaying(_engine.IsPlaying);
            return Task.CompletedTask;
        }

        private CancellationTokenSource BeginPlay(out int generation)
        {
            lock (_gate)
            {
                CancelPendingPlayLocked();
                _playCts = new CancellationTokenSource();
                generation = ++_generation;

                // A new track must not inherit a seek that was aimed at the previous one.
                _pendingSeekMs = -1L;
                return _playCts;
            }
        }

        private void CancelPendingPlay()
        {
            lock (_gate)
            {
                CancelPendingPlayLocked();
                _generation++;
                _pendingSeekMs = -1L;
            }
        }

        private void CancelPendingPlayLocked()
        {
            CancellationTokenSource previous = _playCts;
            if (previous == null)
            {
                return;
            }

            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already retired by its own play cycle.
            }
        }

        private void StartPlayback(Track track)
        {
            PlayAsync(track, CancellationToken.None)
                .ContinueWith(
                    task => Debug.LogError("[MuoniumPEAK] playback failed: " + task.Exception),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
        }

        private void OnEngineEnded()
        {
            if (_disposed)
            {
                return;
            }

            // auto: RepeatMode.One replays the current track, All wraps, Off stops here.
            if (!_queue.Next(true))
            {
                SetPlaying(false);
                return;
            }

            Track next = _queue.Current;
            if (next == null)
            {
                SetPlaying(false);
                return;
            }

            StartPlayback(next);
        }

        private void SetCurrent(Track track)
        {
            if (ReferenceEquals(_current, track))
            {
                return;
            }

            _current = track;
            RaiseOnMain(() =>
            {
                Action<Track> handler = TrackChanged;
                if (handler != null)
                {
                    handler(track);
                }
            });
        }

        private void SetPlaying(bool playing)
        {
            if (_playing == playing)
            {
                return;
            }

            _playing = playing;
            RaiseOnMain(() =>
            {
                Action<bool> handler = PlayingChanged;
                if (handler != null)
                {
                    handler(playing);
                }
            });
        }

        /// <summary>Events never fire off the main thread, whatever thread finished the load.</summary>
        private static void RaiseOnMain(Action action)
        {
            if (MainThreadDispatcher.IsMainThread)
            {
                action();
                return;
            }

            MainThreadDispatcher.Post(action);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(UnityMusicPlayer));
            }
        }
    }
}
