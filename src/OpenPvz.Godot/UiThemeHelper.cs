// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;

namespace OpenPvz.Godot;

/// <summary>
/// Shared CJK-safe SystemFont and sleek dark studio theme so Simplified Chinese labels,
/// floating causal text, and ChainInspectorPanel cards render crisply without tofu glyphs.
/// </summary>
public static class UiThemeHelper
{
    private static Font? _cachedFont;
    private static Theme? _cachedTheme;

    public static Font GetCjkFont()
    {
        if (_cachedFont != null) return _cachedFont;

        if (DisplayServer.GetName() == "headless")
        {
            _cachedFont = ThemeDB.FallbackFont;
            return _cachedFont;
        }

        var sys = new SystemFont
        {
            FontNames = new[]
            {
                "Microsoft YaHei UI",
                "Microsoft YaHei",
                "SimHei",
                "Noto Sans CJK SC",
                "PingFang SC",
                "Segoe UI",
            },
            Antialiasing = TextServer.FontAntialiasing.Gray,
            SubpixelPositioning = TextServer.SubpixelPositioning.Auto,
        };
        _cachedFont = sys;
        return _cachedFont;
    }

    public static Theme GetStudioTheme()
    {
        if (_cachedTheme != null) return _cachedTheme;

        var theme = new Theme
        {
            DefaultFont = GetCjkFont(),
            DefaultFontSize = 12,
        };

        var panelStyle = MakeBox(new Color(0.08f, 0.10f, 0.14f, 0.95f), new Color(0.24f, 0.32f, 0.42f, 0.85f), border: 1, radius: 6, padH: 8, padV: 6);
        theme.SetStylebox("panel", "PanelContainer", panelStyle);

        var btnNormal = MakeBox(new Color(0.15f, 0.19f, 0.26f, 1f), new Color(0.32f, 0.42f, 0.56f, 0.9f), border: 1, radius: 4, padH: 8, padV: 4);
        var btnHover = MakeBox(new Color(0.21f, 0.27f, 0.36f, 1f), new Color(0.45f, 0.72f, 0.96f, 1f), border: 1, radius: 4, padH: 8, padV: 4);
        var btnPressed = MakeBox(new Color(0.11f, 0.34f, 0.46f, 1f), new Color(0.30f, 0.92f, 0.96f, 1f), border: 1, radius: 4, padH: 8, padV: 4);
        theme.SetStylebox("normal", "Button", btnNormal);
        theme.SetStylebox("hover", "Button", btnHover);
        theme.SetStylebox("pressed", "Button", btnPressed);
        theme.SetStylebox("focus", "Button", btnHover);
        theme.SetColor("font_color", "Button", new Color(0.92f, 0.96f, 1.0f));
        theme.SetColor("font_hover_color", "Button", Colors.White);
        theme.SetColor("font_pressed_color", "Button", new Color(0.82f, 1.0f, 0.98f));
        theme.SetColor("font_color", "Label", new Color(0.90f, 0.94f, 0.98f));

        _cachedTheme = theme;
        return _cachedTheme;
    }

    public static void ReleaseCachedResources()
    {
        _cachedTheme = null;
        _cachedFont = null;
    }

    public static StyleBoxFlat MakeBox(
        Color bg,
        Color borderCol,
        int border = 1,
        int radius = 4,
        int padH = 6,
        int padV = 4,
        int leftAccent = 0)
    {
        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = borderCol,
            BorderWidthLeft = leftAccent > 0 ? leftAccent : border,
            BorderWidthRight = border,
            BorderWidthTop = border,
            BorderWidthBottom = border,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ContentMarginLeft = padH,
            ContentMarginRight = padH,
            ContentMarginTop = padV,
            ContentMarginBottom = padV,
        };
    }
}
