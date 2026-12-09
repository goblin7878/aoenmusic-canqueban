using UnityEngine;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// Flat dark palette plus the type scale and corner radii the shell and its pages share.
    /// Numbers and colours only: the rounded look comes from UiFactory's generated nine-slice
    /// sprite, never from an imported texture.
    /// </summary>
    internal static class UiTheme
    {
        // Type scale taken from the original player: page title / body / caption.
        internal const int FontTitle = 20;
        internal const int FontBody = 16;
        internal const int FontCaption = 13;

        internal const int RadiusWindow = 16;
        internal const int RadiusPanel = 12;
        internal const int RadiusCard = 10;

        internal static readonly Color Window = new Color32(0x12, 0x14, 0x18, 0xF2);
        /// <summary>Semi-transparent page surface stacked on the window.</summary>
        internal static readonly Color Surface = new Color32(0x18, 0x1C, 0x22, 0xE6);
        internal static readonly Color Row = new Color32(0x1E, 0x22, 0x28, 0xE6);
        internal static readonly Color RowCurrent = new Color32(0x27, 0x5B, 0x8C, 0xF0);
        internal static readonly Color Field = new Color32(0x22, 0x27, 0x2E, 0xFF);
        internal static readonly Color Bar = new Color32(0x2C, 0x33, 0x3D, 0xFF);
        internal static readonly Color Accent = new Color32(0x3E, 0x8B, 0xD6, 0xFF);
        internal static readonly Color AccentDim = new Color32(0x25, 0x50, 0x77, 0xFF);
        internal static readonly Color Text = new Color32(0xEC, 0xF0, 0xF5, 0xFF);
        internal static readonly Color TextDim = new Color32(0x9A, 0xA3, 0xAF, 0xFF);
    }
}
