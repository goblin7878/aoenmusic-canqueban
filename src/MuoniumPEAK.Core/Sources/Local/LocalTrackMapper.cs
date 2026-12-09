using System;
using System.IO;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Sources.Local
{
    /// <summary>
    /// File name to Track mapping. "艺术家 - 标题" splitting tolerates " - ", "-" and "—", tried in that
    /// order; a name that does not split keeps the whole stem as Title with an empty Artists.
    /// </summary>
    public static class LocalTrackMapper
    {
        private static readonly string[] Separators = { " - ", "—", "-" };

        /// <summary>Absolute, normalized path used as Track.Id.</summary>
        public static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is required", nameof(path));
            return Path.GetFullPath(path);
        }

        public static string StemOf(string filePath)
        {
            return Path.GetFileNameWithoutExtension(filePath) ?? string.Empty;
        }

        /// <summary>Album is the containing folder name; a drive root yields an empty string.</summary>
        public static string AlbumOf(string filePath)
        {
            string dir = Path.GetDirectoryName(NormalizePath(filePath));
            if (string.IsNullOrEmpty(dir)) return string.Empty;
            return Path.GetFileName(dir) ?? string.Empty;
        }

        /// <summary>Splits "艺术家 - 标题"; without a usable separator Artists stays empty and Title is the whole stem.</summary>
        public static void SplitFileName(string stem, out string artists, out string title)
        {
            artists = string.Empty;
            title = stem ?? string.Empty;
            if (string.IsNullOrEmpty(stem)) return;
            foreach (string separator in Separators)
            {
                int at = stem.IndexOf(separator, StringComparison.Ordinal);
                if (at <= 0) continue;
                string left = stem.Substring(0, at).Trim();
                string right = stem.Substring(at + separator.Length).Trim();
                if (left.Length == 0 || right.Length == 0) continue;
                artists = left;
                title = right;
                return;
            }
        }

        /// <summary>
        /// Builds the Track for one file: Id = normalized absolute path, DurationMs = 0 (no decoder is bundled),
        /// CoverUrl = null.
        /// </summary>
        public static Track FromFile(string filePath)
        {
            string full = NormalizePath(filePath);
            string artists;
            string title;
            SplitFileName(StemOf(full), out artists, out title);
            return new Track
            {
                SourceId = LocalMusicSource.SourceId,
                Id = full,
                Title = title,
                Artists = artists,
                Album = AlbumOf(full),
                CoverUrl = null,
                DurationMs = 0,
            };
        }
    }
}
