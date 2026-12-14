using System.Windows;
using System.Windows.Media;

namespace Noctera.App.ViewModels;

/// <summary>
/// Each world has its own gold: the Studio keeps the warm gold, the Arena a cooler steel-gold. The theme's brushes are
/// swapped, and the pages refer to them dynamically, so every screen follows without being rebuilt.
/// </summary>
public static class Theme
{
    private static readonly (string Key, byte Alpha, bool Light)[] Brushes =
    [
        ("Gold", 0xFF, false), ("GoldLight", 0xFF, true), ("Hairline", 0x24, false), ("HairlineSoft", 0x1A, false),
        ("HairlineStrong", 0x59, false), ("GoldWash", 0x14, false),
    ];

    public static void Accent(Side side)
    {
        if (Application.Current?.Resources is not { } resources) return;
        var (gold, light) = side == Side.Gaming
            ? (Color.FromRgb(0xBC, 0xB7, 0xA2), Color.FromRgb(0xE2, 0xDE, 0xCF))
            : (Color.FromRgb(0xC8, 0xB4, 0x8A), Color.FromRgb(0xE6, 0xD6, 0xB3));
        foreach (var (key, alpha, isLight) in Brushes)
        {
            var c = isLight ? light : gold;
            var color = Color.FromArgb(alpha, c.R, c.G, c.B);
            // A new brush each time: brushes used in styles are frozen, and the pages refer to these dynamically.
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
