using System;
using System.Collections;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.Core.Playback;
using UnityEngine;
using UnityEngine.Networking;

namespace Muonium.Peak.Audio
{
    /// <summary>
    /// One AudioSource plus the download/decode pipeline that feeds it.
    /// Threading: every member other than <see cref="LoadUrlAsync"/> and <see cref="LoadAsync(StreamUrl, string, CancellationToken)"/>
    /// must be called on the Unity main thread. Those two download on the thread pool and create the AudioClip on
    /// the main thread through <see cref="MainThreadDispatcher"/>.
    /// Ownership: the engine destroys every AudioClip it loads (<see cref="Unload"/>, <see cref="Discard"/>,
    /// <see cref="Dispose"/>) and aborts an in-flight request (<see cref="Abort"/>) before starting the next one.
    /// </summary>
    public sealed class UnityAudioEngine : IDisposable
    {
        private static readonly HttpClient Http = CreateHttpClient();

        private readonly GameObject _host;
        private readonly bool _ownsHost;
        private readonly AudioSource _source;

        private AudioClip _clip;
        private UnityWebRequest _request;
        private Coroutine _requestRoutine;
        private Coroutine _endWatch;
        private long _seekedPositionMs;
        private int _seekFrame = -1;
        private bool _paused;
        private float _volume = 1f;
        private bool _disposed;

        /// <summary>Raised on the main thread once when the clip reaches its end. Not raised for Pause or Stop.</summary>
        public event Action Ended;

        /// <param name="cache">Optional cache used by callers to derive download paths; the engine never writes to it itself.</param>
        /// <param name="host">Object that carries the AudioSource. When null the engine creates and owns a hidden one.</param>
        public UnityAudioEngine(AudioCache cache = null, GameObject host = null)
        {
            Cache = cache;

            if (host == null)
            {
                _ownsHost = true;
                host = new GameObject("MuoniumPEAK.Audio");
                host.hideFlags = HideFlags.HideAndDontSave;
                if (Application.isPlaying)
                {
                    UnityEngine.Object.DontDestroyOnLoad(host);
                }
            }

            _host = host;

            AudioSource source = host.GetComponent<AudioSource>();
            if (source == null)
            {
                source = host.AddComponent<AudioSource>();
            }

            _source = source;
            _source.playOnAwake = false;
            _source.loop = false;
            _source.spatialBlend = 0f;
            _source.volume = _volume;

            host.AddComponent<UnityAudioEngineLifetime>().Bind(this);
            MainThreadDispatcher.Ensure();
        }

        public AudioCache Cache { get; }

        public AudioSource Source
        {
            get { return _source; }
        }

        public AudioClip Clip
        {
            get { return _clip; }
        }

        public bool IsLoaded
        {
            get { return _clip != null; }
        }

        public bool IsPlaying
        {
            get { return _clip != null && _source != null && _source.isPlaying; }
        }

        public bool IsPaused
        {
            get { return _paused; }
        }

        public float Volume
        {
            get { return _volume; }
            set
            {
                _volume = Mathf.Clamp01(value);
                if (_source != null)
                {
                    _source.volume = _volume;
                }
            }
        }

        public long DurationMs
        {
            get
            {
                if (_clip == null)
                {
                    return 0L;
                }

                return (long)Math.Round(_clip.length * 1000.0);
            }
        }

        public long PositionMs
        {
            get
            {
                if (_clip == null || _source == null)
                {
                    return 0L;
                }

                // A seek happened this frame: the audio system has not ticked yet, so report the target rather than
                // the stale value the UI would otherwise read (and paint) for one frame.
                if (_seekFrame >= 0 && _seekFrame == Time.frameCount)
                {
                    return _seekedPositionMs;
                }

                int frequency = _clip.frequency;
                if (frequency <= 0)
                {
                    return (long)Math.Round(_source.time * 1000.0);
                }

                return _source.timeSamples * 1000L / frequency;
            }
        }

        /// <summary>
        /// Jumps inside the loaded clip. The target is clamped to [0, DurationMs]; when the duration is still
        /// unknown only the lower bound applies. Returns false when no clip is loaded, so a caller that has nothing
        /// to seek can stay silent. Main thread only.
        /// </summary>
        public bool SeekTo(long positionMs)
        {
            if (_disposed || _clip == null || _source == null)
            {
                return false;
            }

            long duration = DurationMs;
            long target = positionMs > 0L ? positionMs : 0L;
            if (duration > 0L && target > duration)
            {
                target = duration;
            }

            _source.time = target / 1000f;

            // Cache: the AudioSource reports its old position until the next audio tick.
            _seekedPositionMs = target;
            _seekFrame = Time.frameCount;
            return true;
        }

        /// <summary>Loads a file that is already on disk. The caller keeps ownership of nothing: the engine owns the clip.</summary>
        public Task<AudioClip> LoadFileAsync(string filePath, string format, CancellationToken ct)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("A file path is required.", nameof(filePath));
            }

            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("Cached audio file is missing.", filePath);
            }

            AudioType type = FormatToAudioType(format, filePath);
            string uri = ToFileUrl(filePath);
            return MainThreadDispatcher.RunOnMainTaskAsync(() => LoadClipAsync(uri, type, ct));
        }

        /// <summary>
        /// Resolves a stream: reuse <paramref name="cachePath"/> when the file is already there, otherwise download
        /// to it (or to a temporary file when the caller passes null), then decode it with UnityWebRequest.
        /// </summary>
        public Task<AudioClip> LoadAsync(StreamUrl stream, string cachePath, CancellationToken ct)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            string format = string.IsNullOrEmpty(stream.Format) ? AudioCache.ExtensionFromUrl(stream.Url) : stream.Format;

            // A local source (file:///… or a bare absolute path) must never reach HttpClient. LoadFileAsync keeps the
            // rest of the lifecycle intact: LoadClipAsync still aborts the previous request and releases the previous
            // clip, and the caller's generation token still rejects a clip that lost the race.
            string localPath;
            if (TryGetLocalFilePath(stream.Url, out localPath))
            {
                return LoadFileAsync(localPath, format, ct);
            }

            return LoadUrlAsync(stream.Url, cachePath, format, ct);
        }

        /// <summary>Download-then-decode. The download runs on the thread pool; the AudioClip is created on the main thread.</summary>
        public async Task<AudioClip> LoadUrlAsync(string url, string cachePath, string format, CancellationToken ct)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new ArgumentException("A stream URL is required.", nameof(url));
            }

            ct.ThrowIfCancellationRequested();

            AudioType type = FormatToAudioType(format, url);

            string path = cachePath;
            if (string.IsNullOrEmpty(path))
            {
                path = Path.Combine(
                    Path.GetTempPath(),
                    "muonium-" + Guid.NewGuid().ToString("N") + "." + AudioCache.NormalizeExtension(format));
            }

            if (!File.Exists(path))
            {
                string target = path;
                await Task.Run(() => DownloadAsync(url, target, ct), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }

            string uri = ToFileUrl(path);
            return await MainThreadDispatcher.RunOnMainTaskAsync(() => LoadClipAsync(uri, type, ct)).ConfigureAwait(false);
        }

        /// <summary>Assigns a clip and starts playback, retiring the previous clip and any in-flight request.</summary>
        public void Play(AudioClip clip)
        {
            ThrowIfDisposed();
            if (clip == null)
            {
                throw new ArgumentNullException(nameof(clip));
            }

            Abort();
            StopEndWatch();

            if (_clip != null && _clip != clip)
            {
                DestroyClipObject(_clip);
            }

            _clip = clip;
            _source.clip = clip;
            _source.volume = _volume;
            _paused = false;
            _seekFrame = -1;
            _source.Play();
            StartEndWatch(clip);
        }

        /// <summary>Resumes the already loaded clip from its current position.</summary>
        public void Play()
        {
            ThrowIfDisposed();
            if (_clip == null)
            {
                return;
            }

            _paused = false;
            if (!_source.isPlaying)
            {
                _source.Play();
            }

            StartEndWatch(_clip);
        }

        public void Pause()
        {
            if (_source == null)
            {
                return;
            }

            _paused = true;
            _source.Pause();
        }

        public void Resume()
        {
            if (_source == null || _clip == null)
            {
                return;
            }

            _paused = false;
            _source.UnPause();
            StartEndWatch(_clip);
        }

        /// <summary>Stops and rewinds, keeping the decoded clip loaded.</summary>
        public void Stop()
        {
            StopEndWatch();
            _paused = false;
            if (_source == null)
            {
                return;
            }

            _source.Stop();
            _source.time = 0f;
            _seekFrame = -1;
        }

        /// <summary>Cancels an in-flight load. The coroutine's finally still disposes the request.</summary>
        public void Abort()
        {
            UnityWebRequest request = _request;
            Coroutine routine = _requestRoutine;
            _request = null;
            _requestRoutine = null;

            if (request != null)
            {
                try
                {
                    request.Abort();
                }
                catch (Exception)
                {
                    // Already finished or disposed: nothing left to cancel.
                }
            }

            MainThreadDispatcher.StopCoroutineOnMain(routine);
        }

        /// <summary>Stops playback, destroys the loaded clip and aborts a pending load. Safe to call repeatedly.</summary>
        public void Unload()
        {
            Abort();
            ReleaseClip();
            _paused = false;
            StopEndWatch();
        }

        /// <summary>Destroys a clip this engine does not currently own, e.g. one that lost a race. Main thread only.</summary>
        public void Discard(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }

            if (clip == _clip)
            {
                ReleaseClip();
                return;
            }

            DestroyClipObject(clip);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Unload();

            if (_ownsHost && _host != null)
            {
                UnityEngine.Object.Destroy(_host);
            }
        }

        /// <summary>Container extension to the AudioType Unity decodes it with. FLAC/AAC have no AudioType member and are handed over as Unknown.</summary>
        public static AudioType FormatToAudioType(string format, string fallbackPathOrUrl = null)
        {
            string source = string.IsNullOrWhiteSpace(format)
                ? AudioCache.ExtensionFromUrl(fallbackPathOrUrl)
                : format;
            string extension = AudioCache.NormalizeExtension(source);

            switch (extension)
            {
                case "mp3":
                    return AudioType.MPEG;
                case "ogg":
                case "oga":
                    return AudioType.OGGVORBIS;
                case "wav":
                    return AudioType.WAV;
                case "aif":
                case "aiff":
                    return AudioType.AIFF;
                default:
                    return AudioType.UNKNOWN;
            }
        }

        /// <summary>
        /// True when <paramref name="url"/> points at a local file rather than a remote stream: a <c>file:</c> URI,
        /// or an absolute path (<c>C:\…</c>, <c>\\server\share\…</c>, <c>/unix/…</c>). Anything carrying a
        /// <c>scheme://</c> stays a URL, and a relative path is not treated as local.
        /// </summary>
        public static bool TryGetLocalFilePath(string url, out string path)
        {
            path = null;
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            string candidate = url.Trim();

            if (candidate.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (Uri.TryCreate(candidate, UriKind.Absolute, out uri) && uri.IsFile)
                {
                    path = uri.LocalPath;
                }
                else
                {
                    // Forms a URI parser rejects, such as "file:C:/a.mp3": strip the scheme and unescape by hand.
                    path = Uri.UnescapeDataString(candidate.Substring("file:".Length).TrimStart('/'));
                }

                return !string.IsNullOrEmpty(path);
            }

            if (candidate.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            if (!Path.IsPathRooted(candidate))
            {
                return false;
            }

            path = candidate;
            return true;
        }

        /// <summary>Absolute file URI for a local path, as UnityWebRequest expects it.</summary>
        public static string ToFileUrl(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("A file path is required.", nameof(path));
            }

            if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            return new Uri(Path.GetFullPath(path)).AbsoluteUri;
        }

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(120)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MuoniumPlayerPEAK/0.1");
            return client;
        }

        /// <summary>Runs on the thread pool: HttpClient streaming copy into "&lt;path&gt;.part", then an atomic move.</summary>
        private static async Task DownloadAsync(string url, string path, CancellationToken ct)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string partial = path + ".part";
            try
            {
                using (HttpResponseMessage response = await Http
                           .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                           .ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();

                    using (Stream source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (FileStream target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        await source.CopyToAsync(target, 81920, ct).ConfigureAwait(false);
                        await target.FlushAsync(ct).ConfigureAwait(false);
                    }
                }

                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                File.Move(partial, path);
            }
            catch
            {
                TryDelete(partial);
                throw;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // A leftover .part file is harmless: the next attempt overwrites it.
            }
        }

        private Task<AudioClip> LoadClipAsync(string uri, AudioType type, CancellationToken ct)
        {
            ThrowIfDisposed();

            // A new load always retires the previous request and clip.
            Abort();
            ReleaseClip();

            TaskCompletionSource<AudioClip> completion =
                new TaskCompletionSource<AudioClip>(TaskCreationOptions.RunContinuationsAsynchronously);
            _requestRoutine = MainThreadDispatcher.RunCoroutine(LoadClipRoutine(uri, type, completion, ct));
            return completion.Task;
        }

        /// <summary>
        /// Main-thread coroutine: the UnityWebRequest is created, polled and disposed here, so the AudioClip and
        /// every Unity API call happen on the main thread.
        /// </summary>
        private IEnumerator LoadClipRoutine(string uri, AudioType type, TaskCompletionSource<AudioClip> completion, CancellationToken ct)
        {
            UnityWebRequest request = null;
            CancellationTokenRegistration registration = default(CancellationTokenRegistration);
            try
            {
                request = UnityWebRequestMultimedia.GetAudioClip(uri, type);
                _request = request;
                UnityWebRequest captured = request;
                registration = ct.Register(() =>
                {
                    if (captured != null)
                    {
                        captured.Abort();
                    }
                });

                yield return request.SendWebRequest();

                if (ct.IsCancellationRequested)
                {
                    completion.TrySetCanceled();
                    yield break;
                }

                if (request.result != UnityWebRequest.Result.Success)
                {
                    completion.TrySetException(new InvalidOperationException(
                        "Audio load failed (" + request.result + "): " + request.error + " [" + uri + "]"));
                    yield break;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip == null)
                {
                    completion.TrySetException(new InvalidOperationException("Unity could not decode the audio file: " + uri));
                    yield break;
                }

                _clip = clip;
                _source.clip = clip;
                completion.TrySetResult(clip);
            }
            finally
            {
                registration.Dispose();
                if (request != null)
                {
                    if (_request == request)
                    {
                        _request = null;
                    }

                    request.Dispose();
                }

                _requestRoutine = null;

                // A stopped coroutine never reaches its result: unblock the awaiting caller instead of leaking it.
                if (!completion.Task.IsCompleted)
                {
                    completion.TrySetCanceled();
                }
            }
        }

        private void StartEndWatch(AudioClip clip)
        {
            StopEndWatch();
            _endWatch = MainThreadDispatcher.RunCoroutine(EndWatchRoutine(clip));
        }

        private void StopEndWatch()
        {
            Coroutine watch = _endWatch;
            _endWatch = null;
            MainThreadDispatcher.StopCoroutineOnMain(watch);
        }

        /// <summary>Polls the AudioSource once per frame and reports the end of the clip exactly once.</summary>
        private IEnumerator EndWatchRoutine(AudioClip clip)
        {
            bool started = false;
            while (true)
            {
                yield return null;

                if (_disposed || clip == null || _clip != clip || _source == null)
                {
                    break;
                }

                if (!started)
                {
                    if (_source.isPlaying)
                    {
                        started = true;
                    }

                    continue;
                }

                if (_source.isPlaying || _paused)
                {
                    continue;
                }

                _endWatch = null;
                Action handler = Ended;
                if (handler != null)
                {
                    handler();
                }

                yield break;
            }

            _endWatch = null;
        }

        private void ReleaseClip()
        {
            StopEndWatch();
            _seekFrame = -1;

            if (_source != null)
            {
                _source.Stop();
                _source.clip = null;
            }

            AudioClip clip = _clip;
            _clip = null;
            DestroyClipObject(clip);
        }

        private static void DestroyClipObject(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }

            UnityEngine.Object.Destroy(clip);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(UnityAudioEngine));
            }
        }
    }

    /// <summary>Releases the engine when the object that carries its AudioSource goes away (scene unload, host Destroy).</summary>
    internal sealed class UnityAudioEngineLifetime : MonoBehaviour
    {
        private UnityAudioEngine _owner;

        internal void Bind(UnityAudioEngine owner)
        {
            _owner = owner;
        }

        private void OnDestroy()
        {
            UnityAudioEngine owner = _owner;
            _owner = null;
            if (owner != null)
            {
                owner.Dispose();
            }
        }
    }
}
