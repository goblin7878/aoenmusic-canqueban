using System;
using System.IO;

namespace Muonium.Peak.Core.Sources.Local
{
    /// <summary>
    /// Injectable settings for the local-file source. Free of host-loader and game-engine types: the host fills it in.
    /// </summary>
    public sealed class LocalMusicOptions
    {
        /// <summary>Container extensions accepted when none are configured.</summary>
        public static readonly string[] DefaultExtensions =
        {
            ".mp3", ".flac", ".m4a", ".wav", ".ogg", ".oga", ".aac", ".opus", ".wma",
        };

        /// <summary>Folder scanned recursively. Null or empty: the source finds nothing and logs a warning.</summary>
        public string Directory;

        /// <summary>Accepted extensions; ".mp3" and "mp3" are both accepted, case does not matter.</summary>
        public string[] Extensions;

        public LocalMusicOptions()
        {
            Extensions = (string[])DefaultExtensions.Clone();
        }

        public LocalMusicOptions(string directory) : this()
        {
            Directory = directory;
        }

        /// <summary>Per-user player folder used when the host configures nothing ($APPDATA/MuoniumPEAK/Music).</summary>
        public static string DefaultDirectory()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
            return Path.Combine(Path.Combine(root, "MuoniumPEAK"), "Music");
        }
    }
}
