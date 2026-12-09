using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Sources.Local
{
    /// <summary>
    /// Local music files as an IMusicSource. Pure netstandard2.1 C#: no game-engine or host-loader types.
    /// The folder is scanned recursively once and the result is cached until Rescan(); no decoder is bundled,
    /// so Track.DurationMs stays 0 and the reported format is the container extension.
    /// </summary>
    public sealed class LocalMusicSource : IMusicSource
    {
        public const string SourceId = "local";

        /// <summary>Files larger than this are skipped: an unsupported container must not stall the index.</summary>
        public const long MaxFileBytes = 200L * 1024L * 1024L;

        private readonly HashSet<string> _extensions;
        private readonly object _gate = new object();
        private volatile IReadOnlyList<Track> _index;
        private int _skipped;

        public LocalMusicSource(LocalMusicOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            _extensions = BuildExtensionSet(options.Extensions);
            Root = string.IsNullOrEmpty(options.Directory) ? null : LocalTrackMapper.NormalizePath(options.Directory);
        }

        public string Id
        {
            get { return SourceId; }
        }

        public string DisplayName
        {
            get { return "本地音乐"; }
        }

        /// <summary>Normalized folder being scanned, or null when the host configured none.</summary>
        public string Root { get; private set; }

        /// <summary>Files skipped by the last scan: oversized, unreadable, or vanished mid-walk.</summary>
        public int SkippedFileCount
        {
            get { lock (_gate) return _skipped; }
        }

        /// <summary>Drops the cached index so the next search rescans the folder.</summary>
        public void Rescan()
        {
            lock (_gate)
            {
                _index = null;
                _skipped = 0;
            }
        }

        public Task<IReadOnlyList<Track>> SearchAsync(string keyword, int limit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (limit <= 0) return Task.FromResult<IReadOnlyList<Track>>(new List<Track>());
            IReadOnlyList<Track> cached = _index;
            if (cached != null) return Task.FromResult(Filter(cached, keyword, limit));
            var work = new Func<IReadOnlyList<Track>>(() =>
            {
                ct.ThrowIfCancellationRequested();
                return Filter(GetIndex(), keyword, limit);
            });
            return Task.Run(work, ct);
        }

        public Task<StreamUrl> ResolveStreamAsync(Track track, CancellationToken ct)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (string.IsNullOrEmpty(track.Id)) throw new ArgumentException("track.Id is required", nameof(track));
            ct.ThrowIfCancellationRequested();
            string path = track.Id;
            if (!File.Exists(path))
            {
                LocalLog.Warn("取流失败：文件不存在 path=" + path);
                return Task.FromResult<StreamUrl>(null);
            }
            var stream = new StreamUrl
            {
                Url = ToFileUrl(path),
                Format = FormatOf(path),
                Quality = "local",
                BitrateKbps = 0,
            };
            return Task.FromResult(stream);
        }

        public Task<string> FetchLyricsAsync(Track track, CancellationToken ct)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (string.IsNullOrEmpty(track.Id)) throw new ArgumentException("track.Id is required", nameof(track));
            ct.ThrowIfCancellationRequested();
            string lrcPath = Path.ChangeExtension(track.Id, ".lrc");
            if (!File.Exists(lrcPath)) return Task.FromResult<string>(null);
            return Task.Run(() => ReadLrc(lrcPath), ct);
        }

        /// <summary>file:/// URL of an absolute path, with spaces and non-ASCII percent-encoded per segment.</summary>
        public static string ToFileUrl(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is required", nameof(path));
            string full = LocalTrackMapper.NormalizePath(path).Replace('\\', '/');
            var builder = new StringBuilder("file:///");
            int start = 0;
            if (full.Length >= 2 && char.IsLetter(full[0]) && full[1] == ':')
            {
                builder.Append(full[0]).Append(':');
                start = 2;
            }
            string[] segments = full.Substring(start).Split('/');
            foreach (string segment in segments)
            {
                if (segment.Length == 0) continue;
                builder.Append('/').Append(Uri.EscapeDataString(segment));
            }
            return builder.ToString();
        }

        private static string FormatOf(string path)
        {
            return Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        }

        private static string ReadLrc(string path)
        {
            try
            {
                return File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception exception)
            {
                LocalLog.Warn("读取歌词失败 path=" + path + " :: " + exception.Message);
                return null;
            }
        }

        private static HashSet<string> BuildExtensionSet(string[] extensions)
        {
            string[] source = extensions == null || extensions.Length == 0
                ? LocalMusicOptions.DefaultExtensions
                : extensions;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in source)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string extension = raw.Trim();
                if (extension[0] != '.') extension = "." + extension;
                set.Add(extension.ToLowerInvariant());
            }
            return set;
        }

        private static bool Contains(string haystack, string needle)
        {
            return !string.IsNullOrEmpty(haystack) && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static IReadOnlyList<Track> Filter(IReadOnlyList<Track> index, string keyword, int limit)
        {
            string needle = keyword == null ? string.Empty : keyword.Trim();
            var hits = new List<Track>();
            foreach (Track track in index)
            {
                if (hits.Count >= limit) break;
                if (needle.Length == 0 || Matches(track, needle)) hits.Add(track);
            }
            return hits;
        }

        private static bool Matches(Track track, string needle)
        {
            return Contains(track.Title, needle)
                   || Contains(track.Artists, needle)
                   || Contains(track.Album, needle)
                   || Contains(Path.GetFileName(track.Id), needle)
                   || Contains(LocalTrackMapper.StemOf(track.Id), needle);
        }

        private IReadOnlyList<Track> GetIndex()
        {
            lock (_gate)
            {
                if (_index == null) _index = BuildIndex();
                return _index;
            }
        }

        /// <summary>Walks the folder; returns an empty list (not cached) when the root is unusable.</summary>
        private IReadOnlyList<Track> BuildIndex()
        {
            var tracks = new List<Track>();
            int skipped = 0;
            string root = Root;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                LocalLog.Warn("本地音乐目录不可用 dir=" + (root ?? "(未配置)"));
                _skipped = 0;
                return tracks;
            }

            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir)) pending.Push(sub);
                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        string extension = Path.GetExtension(file).ToLowerInvariant();
                        if (!_extensions.Contains(extension)) continue;
                        long length;
                        try
                        {
                            length = new FileInfo(file).Length;
                        }
                        catch (Exception exception)
                        {
                            skipped++;
                            LocalLog.Warn("跳过无法读取的文件 path=" + file + " :: " + exception.Message);
                            continue;
                        }
                        if (length > MaxFileBytes)
                        {
                            skipped++;
                            LocalLog.Info("跳过超过 200MB 的文件 path=" + file +
                                          " size=" + length.ToString(CultureInfo.InvariantCulture));
                            continue;
                        }
                        tracks.Add(LocalTrackMapper.FromFile(file));
                    }
                }
                catch (Exception exception)
                {
                    skipped++;
                    LocalLog.Warn("跳过无法读取的目录 dir=" + dir + " :: " + exception.Message);
                }
            }

            tracks.Sort(CompareByTitle);
            _skipped = skipped;
            LocalLog.Info("扫描完成 dir=" + root + " tracks=" + tracks.Count.ToString(CultureInfo.InvariantCulture) +
                          " skipped=" + skipped.ToString(CultureInfo.InvariantCulture) +
                          " extensions=" + string.Join(",", new List<string>(_extensions).ToArray()));
            return tracks;
        }

        private static int CompareByTitle(Track left, Track right)
        {
            int byTitle = string.Compare(left.Title, right.Title, StringComparison.OrdinalIgnoreCase);
            if (byTitle != 0) return byTitle;
            return string.Compare(left.Id, right.Id, StringComparison.OrdinalIgnoreCase);
        }
    }
}
