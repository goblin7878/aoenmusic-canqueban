using System;
using System.Globalization;
using System.IO;

namespace Muonium.Peak.Core.Sources
{
    /// <summary>NetEase quality tier, mirroring Java AudioQuality (STANDARD/HIGH/LOSSLESS).</summary>
    public enum NetEaseQuality
    {
        Standard,
        High,
        Lossless,
    }

    /// <summary>
    /// Injectable NetEase settings. Deliberately free of host-loader and game-engine types: the host fills it in.
    /// </summary>
    public sealed class NetEaseOptions
    {
        public const string DefaultUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/123.0.0.0 Safari/537.36";

        /// <summary>Streaming tier used by ResolveStreamAsync.</summary>
        public NetEaseQuality Quality = NetEaseQuality.Lossless;

        /// <summary>
        /// music_auth.json in the Java MuCredentialStore shape. Null or empty means: do not touch the disk.
        /// </summary>
        public string CredentialFilePath;

        /// <summary>In-memory cookie body ("MUSIC_U=...; __csrf=..."). Wins over the credential file when non-empty.</summary>
        public string Cookie;

        /// <summary>
        /// weapi "type" of the QR handshake, used by both CreateQrKeyAsync (/login/qrcode/unikey) and
        /// PollQrAsync (/login/qrcode/client/login) so the two calls never disagree about the channel.
        /// Reference values: the music/source spec uses 1, core/ncm/api/CloudMusicApi uses 3. 1 is the
        /// long-standing value here; 3 is reachable through the probe's --qrtype without recompiling.
        /// </summary>
        public int LoginQrType = 1;

        /// <summary>weapi: the long-standing channel, unchanged default.</summary>
        public const string TransportWeapi = "weapi";

        /// <summary>eapi: AES-ECB envelope to interfacepc.music.163.com, the desktop-client channel.</summary>
        public const string TransportEapi = "eapi";

        /// <summary>
        /// Which protocol carries the QR handshake (unikey + client/login): "weapi" (default) or "eapi".
        /// Only the QR pair moves; search/url/account keep using weapi. eapi is worth trying because risk
        /// control (8821) is decided per channel + "type", and the reference implementation polls with
        /// type=3 from the desktop host - see NetEaseApiCore.EapiQrType.
        /// </summary>
        public string LoginTransport = TransportWeapi;

        /// <summary>True when LoginTransport selected eapi; never true by accident (case-insensitive match).</summary>
        public bool UseEapiTransport()
        {
            return string.Equals(LoginTransport, TransportEapi, StringComparison.OrdinalIgnoreCase);
        }

        public string UserAgent = DefaultUserAgent;

        public int ConnectTimeoutMs = 10000;

        public int ReadTimeoutMs = 20000;

        /// <summary>Value of the weapi "level" parameter (Java MuNeteaseApi.getSongUrl switch).</summary>
        public static string LevelOf(NetEaseQuality quality)
        {
            switch (quality)
            {
                case NetEaseQuality.Standard:
                    return "standard";
                case NetEaseQuality.High:
                    return "exhigh";
                default:
                    return "lossless";
            }
        }

        /// <summary>Per-user credential location used by the probe; the plugin passes its own path instead.</summary>
        public static string DefaultCredentialPath()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
            return Path.Combine(Path.Combine(root, "MuoniumPEAK"), "music_auth.json");
        }

        public string QualityLabel()
        {
            return LevelOf(Quality);
        }

        internal static string Invariant(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        internal static string Invariant(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
