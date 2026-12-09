using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.Core.Sources.Local;

namespace Muonium.Peak.Tools.LocalProbe
{
    /// <summary>
    /// Standalone probe for the local-file source: builds a throw-away folder of fake names and checks
    /// scan / parse / search / URL encoding / lyrics. Exit code 0 = all checks passed, 1 = a check failed.
    /// </summary>
    internal static class Program
    {
        private static readonly CancellationToken None = CancellationToken.None;
        private static readonly List<string> WarnLines = new List<string>();
        private static int _pass;
        private static int _fail;

        private static int Main()
        {
            if (!Console.IsOutputRedirected) Console.OutputEncoding = new UTF8Encoding(false);
            LocalLog.Sink = line =>
            {
                lock (WarnLines) WarnLines.Add(line);
                Console.Error.WriteLine(line);
            };

            string root = Path.Combine(Path.GetTempPath(), "MuoniumLocalProbe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Run(root);
            }
            catch (Exception exception)
            {
                Check("probe.unhandled", false, exception.ToString());
            }
            finally
            {
                TryDelete(root);
            }

            Console.WriteLine();
            Console.WriteLine("PASS=" + _pass + " FAIL=" + _fail + " root=" + root);
            return _fail == 0 ? 0 : 1;
        }

        private static void Run(string root)
        {
            string live = Path.Combine(root, "现场");
            string album = Path.Combine(root, "专辑集");
            string deep = Path.Combine(album, "子目录", "深一层");
            Directory.CreateDirectory(live);
            Directory.CreateDirectory(album);
            Directory.CreateDirectory(deep);

            string ricePath = Path.Combine(live, "周杰伦 - 稻香.mp3");
            string upperPath = Path.Combine(live, "UPPER.MP3");
            string innerPath = Path.Combine(deep, "inner.opus");
            string songPath = Path.Combine(album, "Artist Name - Song Title.flac");
            string barePath = Path.Combine(album, "NoSeparatorSong.ogg");
            string emDashPath = Path.Combine(album, "solo—长破折号歌名.wav");
            string compactPath = Path.Combine(album, "artistB-紧凑破折号.m4a");
            string longStem = "超长文件名" + new string('长', 60);
            string longPath = Path.Combine(album, longStem + ".wav");

            Touch(ricePath);
            Touch(upperPath);
            Touch(innerPath);
            Touch(songPath);
            Touch(barePath);
            Touch(emDashPath);
            Touch(compactPath);
            Touch(longPath);
            Touch(Path.Combine(album, "无扩展名文件")); // 无扩展名：必须被忽略
            Touch(Path.Combine(album, "notes.txt"));    // 非音频：必须被忽略

            var source = new LocalMusicSource(new LocalMusicOptions(root));
            Console.WriteLine("== 索引 ==");
            IReadOnlyList<Track> all = Await(source.SearchAsync(string.Empty, 100, None));
            foreach (Track track in all)
            {
                Console.WriteLine("  " + track.Album + " | " +
                                  (track.Artists.Length == 0 ? "(无艺术家)" : track.Artists) + " | " +
                                  track.Title + " | " + track.Id);
            }
            Console.WriteLine();

            // --- 扫描 ---
            Check("source.id", source.Id == "local" && source.DisplayName == "本地音乐",
                source.Id + " / " + source.DisplayName);
            Check("scan.count=8", all.Count == 8, "count=" + all.Count);
            bool sorted = true;
            for (int i = 1; i < all.Count; i++)
            {
                if (string.Compare(all[i - 1].Title, all[i].Title, StringComparison.OrdinalIgnoreCase) > 0)
                {
                    sorted = false;
                    break;
                }
            }
            Check("scan.sorted-by-title", sorted, Titles(all));
            Check("scan.skipped=0", source.SkippedFileCount == 0, "skipped=" + source.SkippedFileCount);
            Check("scan.recursive", Find(all, innerPath) != null, innerPath);
            Check("scan.skip-noext-and-txt", Find(all, Path.Combine(album, "notes.txt")) == null &&
                                             Await(source.SearchAsync("无扩展名", 10, None)).Count == 0, "无扩展名文件/notes.txt 未入索引");
            bool metadata = true;
            string metadataDetail = string.Empty;
            foreach (Track track in all)
            {
                bool ok = track.SourceId == "local" && track.DurationMs == 0 && track.Id == Path.GetFullPath(track.Id);
                if (!ok && metadataDetail.Length == 0)
                {
                    metadataDetail = track.Title + " sourceId=" + track.SourceId + " durationMs=" + track.DurationMs;
                }
                metadata &= ok;
            }
            Check("track.metadata", metadata, metadataDetail.Length == 0 ? "sourceId=local durationMs=0 id=绝对路径" : metadataDetail);

            // --- Track 解析 ---
            CheckParse("parse.space-dash", Find(all, ricePath), "周杰伦", "稻香", "现场");
            CheckParse("parse.space-dash-multiword", Find(all, songPath), "Artist Name", "Song Title", "专辑集");
            CheckParse("parse.em-dash", Find(all, emDashPath), "solo", "长破折号歌名", "专辑集");
            CheckParse("parse.compact-dash", Find(all, compactPath), "artistB", "紧凑破折号", "专辑集");
            CheckParse("parse.no-separator", Find(all, barePath), string.Empty, "NoSeparatorSong", "专辑集");
            CheckParse("parse.upper-extension", Find(all, upperPath), string.Empty, "UPPER", "现场");
            CheckParse("parse.nested-album", Find(all, innerPath), string.Empty, "inner", "深一层");
            Track longTrack = Find(all, longPath);
            Check("parse.long-name", longTrack != null && longTrack.Title == longStem,
                longTrack == null ? "missing" : "len=" + longTrack.Title.Length);

            // --- limit ---
            IReadOnlyList<Track> limited = Await(source.SearchAsync(string.Empty, 3, None));
            bool limitPrefix = limited.Count == 3;
            for (int i = 0; limitPrefix && i < limited.Count; i++) limitPrefix = ReferenceEquals(limited[i], all[i]);
            Check("limit.3", limitPrefix, "count=" + limited.Count);
            Check("limit.zero", Await(source.SearchAsync("a", 0, None)).Count == 0, "limit=0 返回空");
            Check("limit.cancelled", Cancelled(source), "已取消的 token 抛 OperationCanceledException");

            // --- 搜索 ---
            Check("search.empty-returns-all", all.Count == 8, "count=" + all.Count);
            Check("search.null-keyword", Await(source.SearchAsync(null, 100, None)).Count == 8, "null 当作空关键词");
            CheckHit("search.title-case-insensitive", Await(source.SearchAsync("song title", 10, None)), 1, "Song Title");
            CheckHit("search.artists", Await(source.SearchAsync("ARTIST", 10, None)), 2, "Artist Name / artistB");
            CheckHit("search.album", Await(source.SearchAsync("专辑集", 10, None)), 5, "专辑名命中");
            CheckHit("search.file-name", Await(source.SearchAsync("opus", 10, None)), 1, "inner.opus");
            CheckHit("search.title-chinese", Await(source.SearchAsync("稻香", 10, None)), 1, "稻香");
            CheckHit("search.no-match", Await(source.SearchAsync("zzz-不存在", 10, None)), 0, string.Empty);
            CheckHit("search.limit-with-keyword", Await(source.SearchAsync("专辑集", 2, None)), 2, "limit=2");

            // --- 扩展名过滤（大小写、可省略点） ---
            var custom = new LocalMusicOptions(root) { Extensions = new[] { "MP3", ".Flac" } };
            var customSource = new LocalMusicSource(custom);
            IReadOnlyList<Track> customHits = Await(customSource.SearchAsync(string.Empty, 100, None));
            Check("extensions.custom", customHits.Count == 3, "count=" + customHits.Count + " " + Titles(customHits));

            // --- 缓存 / Rescan ---
            CheckHit("cache.no-rescan", Await(source.SearchAsync("新歌", 10, None)), 0, "重扫前不可见");
            Touch(Path.Combine(album, "新歌.flac"));
            CheckHit("cache.still-stale", Await(source.SearchAsync("新歌", 10, None)), 0, "缓存未失效");
            source.Rescan();
            CheckHit("rescan.sees-new-file", Await(source.SearchAsync("新歌", 10, None)), 1, "Rescan 后可见");

            // --- file:// URL ---
            Track rice = Find(Await(source.SearchAsync("稻香", 10, None)), ricePath);
            StreamUrl stream = rice == null ? null : Await(source.ResolveStreamAsync(rice, None));
            Check("stream.not-null", stream != null, rice == null ? "稻香 未入索引" : "ok");
            if (stream != null)
            {
                string expected = "/" + Path.GetFullPath(ricePath).Replace('\\', '/');
                string decoded = Uri.UnescapeDataString(stream.Url.Substring("file://".Length));
                Check("url.scheme", stream.Url.StartsWith("file:///", StringComparison.Ordinal), stream.Url);
                Check("url.no-backslash", stream.Url.IndexOf('\\') < 0, stream.Url);
                Check("url.percent-space", stream.Url.Contains("%20"), stream.Url);
                Check("url.percent-non-ascii", stream.Url.Contains("%E7%8E%B0%E5%9C%BA"), stream.Url); // 现场
                Check("url.round-trip", decoded == expected, decoded + " != " + expected);
                Check("url.format", stream.Format == "mp3", stream.Format);
                Check("url.quality", stream.Quality == "local", stream.Quality);
            }
            Track upper = Find(Await(source.SearchAsync("UPPER", 10, None)), upperPath);
            StreamUrl upperStream = upper == null ? null : Await(source.ResolveStreamAsync(upper, None));
            Check("url.upper-extension-format", upperStream != null && upperStream.Format == "mp3" &&
                                               upperStream.Url.EndsWith("UPPER.MP3", StringComparison.Ordinal),
                upperStream == null ? "null" : upperStream.Format + " " + upperStream.Url);

            // --- 歌词 ---
            string lrcText = "[00:01.00]第一行歌词\n[00:02.50]第二行歌词";
            File.WriteAllText(Path.ChangeExtension(songPath, ".lrc"), lrcText, new UTF8Encoding(false));
            Track song = Find(Await(source.SearchAsync("Song Title", 10, None)), songPath);
            string lrc = song == null ? null : Await(source.FetchLyricsAsync(song, None));
            Check("lyrics.read", lrc == lrcText, lrc == null ? "null" : "len=" + lrc.Length);
            Track noLrc = Find(Await(source.SearchAsync("NoSeparatorSong", 10, None)), barePath);
            Check("lyrics.absent-null", noLrc != null && Await(source.FetchLyricsAsync(noLrc, None)) == null, "无 .lrc 返回 null");

            // --- 缺失文件 ---
            File.Delete(ricePath);
            StreamUrl missing = rice == null ? null : Await(source.ResolveStreamAsync(rice, None));
            Check("stream.missing-null", missing == null, missing == null ? "null" : missing.Url);
            bool warned;
            lock (WarnLines) warned = WarnLines.Exists(line => line.Contains("文件不存在") && line.Contains("[WARN]"));
            Check("stream.missing-warn", warned, "WARN 已输出");
        }

        private static void CheckParse(string name, Track track, string artists, string title, string album)
        {
            if (track == null)
            {
                Check(name, false, "track 未找到");
                return;
            }
            bool ok = track.Artists == artists && track.Title == title && track.Album == album;
            Check(name, ok, "artists=[" + track.Artists + "] title=[" + track.Title + "] album=[" + track.Album + "]");
        }

        private static void CheckHit(string name, IReadOnlyList<Track> hits, int expected, string note)
        {
            Check(name, hits.Count == expected, "count=" + hits.Count + " expected=" + expected +
                                                 (note.Length == 0 ? string.Empty : " " + note) +
                                                 " -> " + Titles(hits));
        }

        private static bool Cancelled(LocalMusicSource source)
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                try
                {
                    source.SearchAsync("x", 10, cts.Token).GetAwaiter().GetResult();
                    return false;
                }
                catch (OperationCanceledException)
                {
                    return true;
                }
            }
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (ok)
            {
                _pass++;
                Console.WriteLine("PASS " + name);
                return;
            }
            _fail++;
            Console.WriteLine("FAIL " + name + " :: " + detail);
        }

        private static Track Find(IReadOnlyList<Track> tracks, string path)
        {
            string full = Path.GetFullPath(path);
            foreach (Track track in tracks)
            {
                if (string.Equals(track.Id, full, StringComparison.OrdinalIgnoreCase)) return track;
            }
            return null;
        }

        private static string Titles(IReadOnlyList<Track> tracks)
        {
            var titles = new List<string>();
            foreach (Track track in tracks) titles.Add(track.Title);
            return "[" + string.Join(", ", titles.ToArray()) + "]";
        }

        private static T Await<T>(Task<T> task)
        {
            return task.GetAwaiter().GetResult();
        }

        private static void Touch(string path)
        {
            using (File.Create(path)) { }
        }

        private static void TryDelete(string root)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch (Exception)
            {
                // 临时目录清理失败不影响结论
            }
        }
    }
}
