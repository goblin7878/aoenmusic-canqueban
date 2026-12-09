using System;
using System.Collections.Generic;
using System.IO;
using Muonium.Peak.Core.Contract;
using Muonium.Peak.Core.Playback;

namespace Muonium.Peak.Tools.PlaybackProbe
{
    /// <summary>
    /// Headless checks for the Unity-free playback logic: PlayQueue boundaries/repeat/shuffle, AudioCache path
    /// sanitize/collision/cache-hit, PlaybackState immutability. No Unity, no game process, no network.
    /// Exit code is 0 only when every case passes.
    /// </summary>
    internal static class Program
    {
        private static int _pass;
        private static int _fail;
        private static readonly List<string> Failures = new List<string>();

        private static int Main()
        {
            string cacheRoot = Path.Combine(Path.GetTempPath(), "muonium-probe-" + Guid.NewGuid().ToString("N"));

            try
            {
                QueueCases();
                CacheCases(cacheRoot);
                StateCases();
            }
            catch (Exception e)
            {
                Console.WriteLine("EXCEPTION  " + e);
                _fail++;
                Failures.Add("unhandled exception");
            }
            finally
            {
                try
                {
                    if (Directory.Exists(cacheRoot))
                    {
                        Directory.Delete(cacheRoot, true);
                    }
                }
                catch (Exception)
                {
                    // Leaving a temp directory behind must not fail the run.
                }
            }

            Console.WriteLine();
            Console.WriteLine("RESULT  PASS=" + _pass + "  FAIL=" + _fail);
            if (_fail > 0)
            {
                Console.WriteLine("FAILED CASES:");
                for (int i = 0; i < Failures.Count; i++)
                {
                    Console.WriteLine("  - " + Failures[i]);
                }
            }

            return _fail == 0 ? 0 : 1;
        }

        // ---------- PlayQueue ----------

        private static void QueueCases()
        {
            Section("PlayQueue: empty queue");

            PlayQueue empty = new PlayQueue(new Random(1));
            Equal("P01 empty: Count=0", 0, empty.Count);
            Check("P02 empty: IsEmpty", empty.IsEmpty);
            Check("P03 empty: Current is null", empty.Current == null);
            Equal("P04 empty: CurrentIndex=-1", -1, empty.CurrentIndex);
            Check("P05 empty: Next()=false", !empty.Next());
            Check("P06 empty: Next(auto)=false", !empty.Next(true));
            Check("P07 empty: Previous()=false", !empty.Previous());

            Section("PlayQueue: fill and walk");
            PlayQueue q = new PlayQueue(new Random(1));
            q.AddRange(null);
            Equal("P08 AddRange(null) keeps Count=0", 0, q.Count);
            q.AddRange(new[] { Track("a"), null, Track("b"), Track("c") });
            Equal("P09 AddRange skips null entries", 3, q.Count);
            Check("P10 nothing current before the first advance", q.Current == null);

            Check("P11 first Next selects head", q.Next() && q.Current.Id == "a");
            Equal("P12 CurrentIndex is the insertion index of the head", 0, q.CurrentIndex);
            Check("P13 Next -> b", q.Next() && q.Current.Id == "b");
            Check("P14 Next -> c", q.Next() && q.Current.Id == "c");
            Check("P15 Next at tail with Repeat.Off = false", !q.Next());
            Check("P16 tail Next leaves Current at c", q.Current.Id == "c");
            Check("P17 Next(auto) at tail with Repeat.Off = false", !q.Next(true));

            Section("PlayQueue: Previous walks back through history");
            Check("P18 Previous -> b", q.Previous() && q.Current.Id == "b");
            Check("P19 Previous -> a", q.Previous() && q.Current.Id == "a");
            Check("P20 Previous at head with Repeat.Off = false", !q.Previous());
            Check("P21 head Previous leaves Current at a", q.Current.Id == "a");

            Section("PlayQueue: single track");
            PlayQueue single = new PlayQueue(new Random(1));
            single.AddRange(new[] { Track("only") });
            Check("P22 single: first Next selects it", single.Next() && single.Current.Id == "only");
            Check("P23 single: second Next = false (Off)", !single.Next());
            Check("P24 single: Next(auto) = false (Off)", !single.Next(true));
            Check("P25 single: Previous at head = false (Off)", !single.Previous());
            single.Repeat = RepeatMode.All;
            Check("P26 single: Next wraps onto itself with Repeat.All", single.Next() && single.Current.Id == "only");

            Section("PlayQueue: Repeat.All wrap");
            PlayQueue all = BuildQueue(RepeatMode.All, "a", "b", "c");
            Walk(all, 3);
            Check("P27 at tail c with Repeat.All", all.Current.Id == "c");
            Check("P28 Next wraps to a", all.Next() && all.Current.Id == "a");
            Check("P29 Previous at head wraps to c", all.Previous() && all.Current.Id == "c");

            Section("PlayQueue: Repeat.One");
            PlayQueue one = BuildQueue(RepeatMode.One, "a", "b", "c");
            Walk(one, 2);
            Check("P30 at b with Repeat.One", one.Current.Id == "b");
            Check("P31 Next(auto) replays b", one.Next(true) && one.Current.Id == "b");
            Check("P32 manual Next ignores Repeat.One -> c", one.Next(false) && one.Current.Id == "c");
            Check("P33 Next(auto) at c still replays c", one.Next(true) && one.Current.Id == "c");
            Check("P34 Next(auto) from c with Repeat.One never ends", one.Next(true));

            Section("PlayQueue: TrySelect");
            PlayQueue select = BuildQueue(RepeatMode.Off, "a", "b", "c");
            Walk(select, 1);
            Check("P35 TrySelect(b) = true", select.TrySelect(select.Items[1]) && select.Current.Id == "b");
            Check("P36 TrySelect(unknown) = false", !select.TrySelect(Track("zz")));
            Check("P37 failed TrySelect keeps b", select.Current.Id == "b");
            Check("P38 TrySelect(null) = false", !select.TrySelect(null));

            Section("PlayQueue: shuffle");
            List<Track> six = new List<Track> { Track("s0"), Track("s1"), Track("s2"), Track("s3"), Track("s4"), Track("s5") };
            PlayQueue shuffled = new PlayQueue(new Random(7));
            shuffled.AddRange(six);
            shuffled.TrySelect(six[2]);
            Check("P39 selected s2 before shuffling", shuffled.Current.Id == "s2");
            shuffled.Shuffle = true;
            Check("P40 shuffle keeps the current track", shuffled.Current.Id == "s2");
            Equal("P41 shuffle keeps the Items index of the current track", 2, shuffled.CurrentIndex);

            List<string> visited = new List<string> { shuffled.Current.Id };
            while (shuffled.Next())
            {
                visited.Add(shuffled.Current.Id);
                if (visited.Count > 10)
                {
                    break;
                }
            }

            Equal("P42 shuffle visits every track exactly once", 6, visited.Count);
            Equal("P43 shuffle visits are distinct", 6, DistinctCount(visited));
            Check("P44 drained shuffled order stops at the tail", !shuffled.Next());

            Track lastVisited = shuffled.Current;
            shuffled.Shuffle = false;
            Check("P45 shuffle off keeps the current track", ReferenceEquals(lastVisited, shuffled.Current));
            Equal("P46 shuffle off reports the Items index of the current track", six.IndexOf(lastVisited), shuffled.CurrentIndex);

            PlayQueue seedA = new PlayQueue(new Random(11));
            PlayQueue seedB = new PlayQueue(new Random(11));
            seedA.AddRange(six);
            seedB.AddRange(six);
            seedA.Shuffle = true;
            seedB.Shuffle = true;
            Equal("P47 same seed produces the same shuffled order", DrainedOrder(seedA), DrainedOrder(seedB));

            PlayQueue growing = new PlayQueue(new Random(3));
            growing.AddRange(six);
            growing.TrySelect(six[1]);
            growing.Shuffle = true;
            Track growingCurrent = growing.Current;
            growing.AddRange(new[] { Track("s6"), Track("s7") });
            Equal("P48 AddRange while shuffled keeps every track", 8, growing.Count);
            Check("P49 AddRange while shuffled keeps the current track", ReferenceEquals(growingCurrent, growing.Current));

            Section("PlayQueue: Clear");
            PlayQueue cleared = BuildQueue(RepeatMode.All, "a", "b");
            Walk(cleared, 2);
            cleared.Clear();
            Equal("P50 Clear: Count=0", 0, cleared.Count);
            Check("P51 Clear: Current is null", cleared.Current == null);
            Equal("P52 Clear: CurrentIndex=-1", -1, cleared.CurrentIndex);
            Check("P53 Clear: Next()=false", !cleared.Next());
            Check("P54 Clear: Previous()=false", !cleared.Previous());

            Section("PlayQueue: repeat mode is settable through the model");
            cleared.AddRange(new[] { Track("x"), Track("y") });
            cleared.Repeat = RepeatMode.All;
            Equal("P55 Repeat setter round-trip", RepeatMode.All, cleared.Repeat);
        }

        // ---------- AudioCache ----------

        private static void CacheCases(string root)
        {
            Section("AudioCache: directory");

            Check("P56 root directory does not exist before construction", !Directory.Exists(root));
            AudioCache cache = new AudioCache(root);
            Check("P57 root directory is created by the constructor", Directory.Exists(root));
            Check("P58 RootDirectory is absolute", Path.IsPathRooted(cache.RootDirectory));

            Section("AudioCache: stable paths");
            string first = cache.GetPath("netease", "186016", "exhigh", "mp3");
            string again = cache.GetPath("netease", "186016", "exhigh", "mp3");
            Equal("P59 same key -> same path", first, again);

            bool differsTrack = !string.Equals(first, cache.GetPath("netease", "186017", "exhigh", "mp3"), StringComparison.OrdinalIgnoreCase);
            bool differsQuality = !string.Equals(first, cache.GetPath("netease", "186016", "lossless", "mp3"), StringComparison.OrdinalIgnoreCase);
            bool differsExt = !string.Equals(first, cache.GetPath("netease", "186016", "exhigh", "flac"), StringComparison.OrdinalIgnoreCase);
            bool differsSource = !string.Equals(first, cache.GetPath("qq", "186016", "exhigh", "mp3"), StringComparison.OrdinalIgnoreCase);
            Check("P60 different trackId -> different path", differsTrack);
            Check("P61 different quality -> different path", differsQuality);
            Check("P62 different extension -> different path", differsExt);
            Check("P63 different sourceId -> different path", differsSource);
            Check("P64 path ends with the expected extension", first.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));

            Section("AudioCache: sanitize");
            string hostile = cache.GetPath("netease", "a/b\\c:d*e?f\"g<h>i|j\u0001k", "ex high/1", "mp3");
            string leaf = Path.GetFileName(hostile);
            Check("P65 hostile trackId yields no invalid char in the file name", HasNoInvalidChar(leaf));
            Check("P66 sanitized file name keeps no path separator", leaf.IndexOf('/') < 0 && leaf.IndexOf('\\') < 0);
            Check("P67 hostile quality sanitized too", HasNoInvalidChar(leaf) && leaf.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));
            Check("P68 sanitized path still sits under the root", hostile.StartsWith(cache.RootDirectory, StringComparison.OrdinalIgnoreCase));

            Section("AudioCache: length cap");
            string longId = new string('x', 400);
            string longPath = cache.GetPath("netease", longId, "exhigh", "mp3");
            string longLeaf = Path.GetFileName(longPath);
            Equal("P69 file name length <= 120", true, longLeaf.Length <= AudioCache.MaxFileNameLength);
            Check("P70 truncated name keeps the extension (" + longLeaf.Length + " chars)", longLeaf.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));
            string otherLong = cache.GetPath("netease", new string('y', 400), "exhigh", "mp3");
            Check("P71 two over-long ids do not collide", !string.Equals(Path.GetFileName(otherLong), longLeaf, StringComparison.OrdinalIgnoreCase));

            Section("AudioCache: hit detection");
            string hitPath;
            Check("P72 miss before download", !cache.TryGetExisting("netease", "77", "exhigh", "mp3", out hitPath));
            string written = cache.GetOrCreatePath("netease", "77", "exhigh", "mp3");
            Equal("P73 GetOrCreatePath matches GetPath", hitPath, written);
            Check("P74 bucket directory created by GetOrCreatePath", Directory.Exists(Path.GetDirectoryName(written)));
            File.WriteAllBytes(written, new byte[] { 0x49, 0x44, 0x33 });
            Check("P75 hit after the file exists", cache.TryGetExisting("netease", "77", "exhigh", "mp3", out hitPath));
            Equal("P76 hit path equals the written path", written, hitPath);
            Equal("P77 cached byte length", 3, (int)new FileInfo(hitPath).Length);

            Section("AudioCache: extension helpers");
            Equal("P78 null extension -> mp3", "mp3", AudioCache.NormalizeExtension(null));
            Equal("P79 blank extension -> mp3", "mp3", AudioCache.NormalizeExtension("   "));
            Equal("P80 '.MP3' -> mp3", "mp3", AudioCache.NormalizeExtension(".MP3"));
            Equal("P81 'FLAC' -> flac", "flac", AudioCache.NormalizeExtension("FLAC"));
            Equal("P82 URL with query -> mp3", "mp3", AudioCache.ExtensionFromUrl("https://m7.music.126.net/x/y.mp3?auth=abc"));
            Equal("P83 URL with fragment -> flac", "flac", AudioCache.ExtensionFromUrl("https://h/y.flac#t=1"));
            Equal("P84 URL without extension -> mp3", "mp3", AudioCache.ExtensionFromUrl("https://h/stream"));
            Equal("P85 empty URL -> mp3", "mp3", AudioCache.ExtensionFromUrl(""));

            Section("AudioCache: windows reserved names");
            string reserved = Path.GetFileName(cache.GetPath("netease", "CON", null, "mp3"));
            Check("P86 reserved device name is prefixed (" + reserved + ")", reserved.StartsWith("_", StringComparison.Ordinal));
            string plain = Path.GetFileName(cache.GetPath("netease", "song", null, "mp3"));
            Equal("P87 empty quality adds no tag", "song.mp3", plain);
        }

        // ---------- PlaybackState ----------

        private static void StateCases()
        {
            Section("PlaybackState: immutable snapshot");

            PlaybackState none = PlaybackState.Empty;
            Check("P88 Empty has no track", !none.HasTrack && none.Track == null);
            Equal("P89 Empty is not playing", false, none.IsPlaying);
            Equal("P90 Empty position is 0", 0L, none.PositionMs);
            Equal("P91 Empty duration is 0", 0L, none.DurationMs);

            Track track = Track("t1");
            PlaybackState playing = new PlaybackState(track, true, 1234L, 200000L);
            Check("P92 snapshot keeps its track", ReferenceEquals(track, playing.Track));
            Equal("P93 snapshot position", 1234L, playing.PositionMs);
            Equal("P94 snapshot duration", 200000L, playing.DurationMs);

            PlaybackState clamped = new PlaybackState(track, false, -5L, -9L);
            Equal("P95 negative position clamps to 0", 0L, clamped.PositionMs);
            Equal("P96 negative duration clamps to 0", 0L, clamped.DurationMs);

            PlaybackState retargeted = playing.WithTrack(Track("t2"));
            Equal("P97 WithTrack resets position", 0L, retargeted.PositionMs);
            Equal("P98 WithTrack keeps the playing flag", true, retargeted.IsPlaying);
            Check("P99 original snapshot is unchanged", ReferenceEquals(track, playing.Track) && playing.PositionMs == 1234L);
            Check("P100 ToString carries the title", playing.ToString().Contains("t1"));
        }

        // ---------- helpers ----------

        private static Track Track(string id)
        {
            return new Track
            {
                Id = id,
                SourceId = "probe",
                Title = id,
                Artists = "probe",
                DurationMs = 1000L
            };
        }

        private static PlayQueue BuildQueue(RepeatMode mode, params string[] ids)
        {
            PlayQueue queue = new PlayQueue(new Random(1));
            List<Track> tracks = new List<Track>();
            for (int i = 0; i < ids.Length; i++)
            {
                tracks.Add(Track(ids[i]));
            }

            queue.AddRange(tracks);
            queue.Repeat = mode;
            return queue;
        }

        private static void Walk(PlayQueue queue, int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                queue.Next();
            }
        }

        private static int DistinctCount(List<string> values)
        {
            HashSet<string> set = new HashSet<string>(values);
            return set.Count;
        }

        private static string DrainedOrder(PlayQueue queue)
        {
            List<string> ids = new List<string>();
            while (queue.Next())
            {
                ids.Add(queue.Current.Id);
                if (ids.Count > 10)
                {
                    break;
                }
            }

            return string.Join(",", ids);
        }

        private static bool HasNoInvalidChar(string value)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < ' ')
                {
                    return false;
                }

                for (int j = 0; j < invalid.Length; j++)
                {
                    if (invalid[j] == c)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void Section(string title)
        {
            Console.WriteLine();
            Console.WriteLine("== " + title);
        }

        private static void Check(string name, bool condition)
        {
            Report(name, condition, null);
        }

        private static void Equal<T>(string name, T expected, T actual)
        {
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            Report(name, ok, ok ? null : "expected=" + expected + " actual=" + actual);
        }

        private static void Report(string name, bool ok, string detail)
        {
            if (ok)
            {
                _pass++;
                Console.WriteLine("  PASS  " + name);
                return;
            }

            _fail++;
            Failures.Add(name);
            Console.WriteLine("  FAIL  " + name + (detail == null ? "" : "  [" + detail + "]"));
        }
    }
}
