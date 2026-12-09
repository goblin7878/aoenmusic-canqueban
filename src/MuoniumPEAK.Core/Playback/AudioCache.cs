using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Muonium.Peak.Core.Playback
{
    /// <summary>
    /// Maps a (source, track, quality, extension) key to a stable file path under one root directory and reports
    /// whether that file already exists. Path logic plus directory creation only: downloading and decoding belong
    /// to the audio backend.
    /// </summary>
    public sealed class AudioCache
    {
        /// <summary>Upper bound for the generated file name (the part after the root directory and bucket).</summary>
        public const int MaxFileNameLength = 120;

        /// <summary>Extension used when the caller has none (the P0 sources serve MP3).</summary>
        public const string DefaultExtension = "mp3";

        private const int MaxExtensionLength = 8;
        private const int HashLength = 8;

        private static readonly char[] InvalidChars = BuildInvalidChars();

        private static readonly char[] UrlSuffixSeparators = { '?', '#' };

        private static readonly string[] ReservedNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        /// <summary>Creates <paramref name="rootDirectory"/> when it does not exist yet.</summary>
        public AudioCache(string rootDirectory)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                throw new ArgumentException("Cache directory is required.", nameof(rootDirectory));
            }

            RootDirectory = Path.GetFullPath(rootDirectory);
            Directory.CreateDirectory(RootDirectory);
        }

        /// <summary>Absolute cache root.</summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Path for one variant. Stable: the same arguments always produce the same path, and arguments that
        /// differ produce different paths (the over-long case keeps them apart through a hash suffix).
        /// Only touches the file system through <see cref="Path"/>.
        /// </summary>
        public string GetPath(string sourceId, string trackId, string quality, string extension)
        {
            string bucket = Sanitize(sourceId, "source");
            string fileName = BuildFileName(trackId, quality, NormalizeExtension(extension));
            return Path.Combine(RootDirectory, bucket, fileName);
        }

        /// <summary>Same path as <see cref="GetPath"/>, with the bucket directory created so it can be written.</summary>
        public string GetOrCreatePath(string sourceId, string trackId, string quality, string extension)
        {
            string path = GetPath(sourceId, trackId, quality, extension);
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            return path;
        }

        /// <summary>Cache hit test; <paramref name="path"/> is the path that would be used either way.</summary>
        public bool TryGetExisting(string sourceId, string trackId, string quality, string extension, out string path)
        {
            path = GetPath(sourceId, trackId, quality, extension);
            return File.Exists(path);
        }

        /// <summary>
        /// Lower-case container extension without the dot, sanitized and capped. Falls back to
        /// <see cref="DefaultExtension"/> for null, blank or unusable input.
        /// </summary>
        public static string NormalizeExtension(string extension)
        {
            string candidate = extension == null ? null : extension.Trim().TrimStart('.');
            string sanitized = Sanitize(candidate, null);
            if (sanitized == null)
            {
                return DefaultExtension;
            }

            if (sanitized.Length > MaxExtensionLength)
            {
                sanitized = sanitized.Substring(0, MaxExtensionLength);
            }

            return sanitized.ToLowerInvariant();
        }

        /// <summary>Container extension taken from a URL, ignoring query and fragment.</summary>
        public static string ExtensionFromUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return DefaultExtension;
            }

            string path = url;
            int cut = path.IndexOfAny(UrlSuffixSeparators);
            if (cut >= 0)
            {
                path = path.Substring(0, cut);
            }

            return NormalizeExtension(Path.GetExtension(path));
        }

        private static string BuildFileName(string trackId, string quality, string extension)
        {
            string stem = Sanitize(trackId, "track");
            string qualityTag = Sanitize(quality, null);
            if (qualityTag != null)
            {
                stem = stem + "-" + qualityTag;
            }

            if (IsReservedName(stem))
            {
                stem = "_" + stem;
            }

            string name = stem + "." + extension;
            if (name.Length <= MaxFileNameLength)
            {
                return name;
            }

            int budget = MaxFileNameLength - extension.Length - HashLength - 2;
            if (budget < 1)
            {
                budget = 1;
            }

            string trimmed = stem.Length <= budget ? stem : stem.Substring(0, budget).TrimEnd(' ', '.');
            return trimmed + "-" + StableHash(trackId + "\u0001" + quality).ToString("x8", CultureInfo.InvariantCulture) + "." + extension;
        }

        private static string Sanitize(string value, string fallback)
        {
            if (value == null)
            {
                return fallback;
            }

            StringBuilder builder = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < ' ' || c == '\u007f' || Array.IndexOf(InvalidChars, c) >= 0)
                {
                    builder.Append('_');
                    continue;
                }

                builder.Append(c);
            }

            string result = builder.ToString().Trim().Trim('.');
            return result.Length == 0 ? fallback : result;
        }

        private static bool IsReservedName(string stem)
        {
            for (int i = 0; i < ReservedNames.Length; i++)
            {
                if (string.Equals(ReservedNames[i], stem, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>FNV-1a over UTF-8: stable across processes, unlike <see cref="string.GetHashCode"/>.</summary>
        private static uint StableHash(string value)
        {
            uint hash = 2166136261u;
            if (value == null)
            {
                return hash;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(value);
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= 16777619u;
            }

            return hash;
        }

        private static char[] BuildInvalidChars()
        {
            List<char> chars = new List<char>(Path.GetInvalidFileNameChars());
            const string extra = "<>:\"/\\|?*";
            for (int i = 0; i < extra.Length; i++)
            {
                if (!chars.Contains(extra[i]))
                {
                    chars.Add(extra[i]);
                }
            }

            return chars.ToArray();
        }
    }
}
