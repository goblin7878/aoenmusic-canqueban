using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace Muonium.Peak
{
    internal sealed class Config
    {
        internal readonly ConfigEntry<KeyCode> PanelKey;
        internal readonly ConfigEntry<string> CacheDirectory;
        internal readonly ConfigEntry<string> Quality;
        internal readonly ConfigEntry<string> LocalDirectory;
        internal readonly ConfigEntry<int> LoginQrType;
        internal readonly ConfigEntry<string> LoginTransport;
        internal readonly ConfigEntry<bool> PartyFollow;
        internal readonly ConfigEntry<bool> WorldLyrics;
        internal readonly ConfigEntry<string> WorldLyricsLayout;
        internal readonly ConfigEntry<float> WorldLyricsY;
        internal readonly ConfigEntry<float> WorldLyricsDistance;
        internal readonly ConfigEntry<float> WorldLyricsFontScale;
        internal readonly ConfigEntry<float> WorldLyricsSideX;
        internal readonly ConfigEntry<bool> WorldLyricsOcclusion;
        internal readonly ConfigEntry<bool> WorldLyricsKeepInView;
        internal readonly ConfigEntry<float> WorldLyricsYaw;
        internal readonly ConfigEntry<float> WorldLyricsPitch;
        internal readonly ConfigEntry<bool> WorldLyricsThroughWall;

        // ---- 字体与外观（设置页可调，即时生效并写盘） ----
        internal readonly ConfigEntry<string> WorldLyricsFont;
        internal readonly ConfigEntry<bool> WorldLyricsBold;
        internal readonly ConfigEntry<bool> WorldLyricsItalic;
        internal readonly ConfigEntry<float> WorldLyricsGlowStrength;
        internal readonly ConfigEntry<float> WorldLyricsGlowRadius;
        internal readonly ConfigEntry<float> WorldLyricsOutlineWidth;
        internal readonly ConfigEntry<bool> WorldLyricsShowTranslation;
        internal readonly ConfigEntry<float> WorldLyricsLineHeightFraction;
        internal readonly ConfigEntry<float> WorldLyricsNextLineScale;

        // ---- 排版与动效（设置页可调） ----
        internal readonly ConfigEntry<float> WorldLyricsLineGap;
        internal readonly ConfigEntry<float> WorldLyricsDrift;
        internal readonly ConfigEntry<float> WorldLyricsMinDistance;
        internal readonly ConfigEntry<float> WorldLyricsWidthFraction;
        internal readonly ConfigEntry<float> WorldLyricsSideWidthFraction;
        internal readonly ConfigEntry<float> WorldLyricsVerticalOffset;
        internal readonly ConfigEntry<int> WorldLyricsMaxLines;
        internal readonly ConfigEntry<float> WorldLyricsNextLineAlpha;
        internal readonly ConfigEntry<float> WorldLyricsMaxPlayerDistance;
        internal readonly ConfigEntry<float> WorldLyricsFadeStartDistance;
        internal readonly ConfigEntry<float> WorldLyricsFadeEndDistance;
        internal readonly ConfigEntry<float> WorldLyricsFadeSeconds;

        private readonly ConfigFile _file;

        internal Config(BaseUnityPlugin plugin)
        {
            var c = plugin.Config;
            _file = c;
            PanelKey = c.Bind("UI", "PanelKey", KeyCode.F8, "Key that opens the MuoniumPlayer panel.");
            CacheDirectory = c.Bind("Playback", "CacheDirectory", "BepInEx/config/MuoniumPEAK/cache",
                "Where downloaded audio is cached. Relative paths resolve against the game directory.");
            WorldLyrics = c.Bind("WorldLyrics", "Enabled", true, "Show the current lyric line in world space.");
            WorldLyricsLayout = c.Bind("WorldLyrics", "Layout", "Both", "Both = one line on each side; LeftOnly = both on the left; Center = old centred stack.");
            WorldLyricsY = c.Bind("WorldLyrics", "Y", 0.58f, "Viewport height 0..1 (clamped 0.2..0.8).");
            WorldLyricsDistance = c.Bind("WorldLyrics", "Distance", 2.4f, "Nominal camera distance in metres (0.4..12); the wall probe pulls it in front of terrain.");
            WorldLyricsFontScale = c.Bind("WorldLyrics", "FontScale", 1f, "Font size multiplier (0.2..4).");
            WorldLyricsSideX = c.Bind("WorldLyrics", "SideX", 0.22f, "Horizontal viewport inset for the side layout (0.05..0.45).");
            WorldLyricsOcclusion = c.Bind("WorldLyrics", "WallClamp", true, "SphereCast pull-in so the board stays in front of walls. This is what makes it visible in caves.");
            WorldLyricsKeepInView = c.Bind("WorldLyrics", "KeepInView", true, "true: the board follows your view; false: freeze the anchor until the next line.");
            WorldLyricsYaw = c.Bind("WorldLyrics", "Yaw", 4.5f, "Per-side outward yaw in degrees (left is negative), 0..45.");
            WorldLyricsPitch = c.Bind("WorldLyrics", "Pitch", -2.1f, "Pitch tilt in degrees, -45..45.");
            WorldLyricsThroughWall = c.Bind("WorldLyrics", "ThroughTerrain", true, "Render through terrain only when the shader really exposes _ZTest; PEAK's build does not, so this usually degrades to the wall clamp (the log says which path ran).");

            WorldLyricsFont = c.Bind("WorldLyrics", "Font", "msyhbd.ttc",
                "Preferred font file (Windows Fonts directory) for the lyric board. Falls back to other system fonts when missing.");
            WorldLyricsBold = c.Bind("WorldLyrics", "Bold", true, "Render the lyric board with bold font style.");
            WorldLyricsItalic = c.Bind("WorldLyrics", "Italic", false, "Render the lyric board with italic font style.");
            WorldLyricsGlowStrength = c.Bind("WorldLyrics", "GlowStrength", 0.55f, "Outer glow strength 0..1.");
            WorldLyricsGlowRadius = c.Bind("WorldLyrics", "GlowRadius", 0.28f, "Outer glow radius 0..1.");
            WorldLyricsOutlineWidth = c.Bind("WorldLyrics", "OutlineWidth", 0f, "Outline width 0..0.5 (0 = none).");
            WorldLyricsShowTranslation = c.Bind("WorldLyrics", "ShowTranslation", true, "Show the translated line under each lyric line when available.");
            WorldLyricsLineHeightFraction = c.Bind("WorldLyrics", "LineHeightFraction", 0.10f, "Current-line glyph height as a fraction of screen height (0.008..0.2).");
            WorldLyricsNextLineScale = c.Bind("WorldLyrics", "NextLineScale", 0.72f, "Next line size relative to the current line (0.2..1).");

            WorldLyricsLineGap = c.Bind("WorldLyrics", "LineGap", 0.16f, "Vertical viewport gap between the current and the next line (0.02..0.5).");
            WorldLyricsDrift = c.Bind("WorldLyrics", "Drift", 0.02f, "Slow upward drift of a line during its lifetime, viewport units per second (0..0.15).");
            WorldLyricsMinDistance = c.Bind("WorldLyrics", "MinDistance", 0.35f, "Floor for the wall-clamp distance in metres (0.1..1.0).");
            WorldLyricsWidthFraction = c.Bind("WorldLyrics", "WidthFraction", 0.62f, "Line width in centred layout as a fraction of screen width (0.1..0.98).");
            WorldLyricsSideWidthFraction = c.Bind("WorldLyrics", "SideWidthFraction", 0.40f, "Line width in the left/right layout as a fraction of screen width (0.1..0.5).");
            WorldLyricsVerticalOffset = c.Bind("WorldLyrics", "VerticalOffset", -0.18f, "Extra vertical offset in centred layout, viewport units (-0.4..0.4).");
            WorldLyricsMaxLines = c.Bind("WorldLyrics", "MaxLines", 2, "Maximum wrapped lines per lyric line (1..5); longer lines are ellipsised.");
            WorldLyricsNextLineAlpha = c.Bind("WorldLyrics", "NextLineAlpha", 0f, "Preview (next) line opacity 0..1. Default 0 = only the current line is shown, so every line assembles word by word.");
            WorldLyricsMaxPlayerDistance = c.Bind("WorldLyrics", "MaxPlayerDistance", 0f, "Hide the board when the camera is farther than this from the local player, metres (0 = off).");
            WorldLyricsFadeStartDistance = c.Bind("WorldLyrics", "FadeStartDistance", 0f, "Distance attenuation start in metres (0 = off).");
            WorldLyricsFadeEndDistance = c.Bind("WorldLyrics", "FadeEndDistance", 0f, "Distance attenuation end in metres; must be greater than FadeStartDistance.");
            WorldLyricsFadeSeconds = c.Bind("WorldLyrics", "FadeSeconds", 0.25f, "Fade in/out duration in seconds (0..2).");

            PartyFollow = c.Bind("Party", "FollowHost", false,
                "Listen together: when someone in the Photon room plays a track, start the same track here. Off by default so a session cannot hijack your playback.");
            LoginTransport = c.Bind("Source", "LoginTransport", "weapi",
                "QR login transport: weapi (music.163.com, type=1) or eapi (interfacepc.music.163.com, type=3, the one the other PEAK music mod uses). Switch to eapi if scanning is blocked by risk control.");
            LoginQrType = c.Bind("Source", "LoginQrType", 1,
                "QR login channel type. 1 = music/source spec, 3 = the value the ncm path uses. Change and retry if scanning is blocked by risk control (8821).");
            LocalDirectory = c.Bind("Source", "LocalDirectory", "BepInEx/config/MuoniumPEAK/local",
                "Folder scanned for local music (mp3/flac/m4a/wav/ogg...). Relative paths resolve against the game directory.");
            Quality = c.Bind("Source", "Quality", "exhigh", "Requested stream quality: standard | higher | exhigh | lossless.");
        }

        /// <summary>立即把当前配置写回 BepInEx 配置文件；失败只吞掉异常，不影响游戏。</summary>
        internal void Save()
        {
            try { _file.Save(); }
            catch { }
        }
    }
}
