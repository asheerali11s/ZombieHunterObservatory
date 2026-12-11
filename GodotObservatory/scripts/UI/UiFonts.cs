using Godot;

namespace ZombieHunterObservatory.UI;

/// <summary>
/// Shared font set for the HUD and 3D labels. A clean sans for headings/labels,
/// a monospace for live numeric telemetry, and a letter-spaced caps variant for captions.
/// </summary>
public static class UiFonts
{
    private static readonly string[] SansFamilies =
        { "Segoe UI Variable Display", "Segoe UI", "Inter", "SF Pro Display", "Roboto", "Noto Sans", "DejaVu Sans", "sans-serif" };

    private static readonly string[] MonoFamilies =
        { "Cascadia Mono", "Cascadia Code", "JetBrains Mono", "Consolas", "SF Mono", "DejaVu Sans Mono", "Liberation Mono", "monospace" };

    private static Font? _sans;
    private static Font? _sansSemibold;
    private static Font? _sansBold;
    private static Font? _mono;
    private static Font? _monoBold;
    private static Font? _caption;

    public static Font Sans => _sans ??= Create(SansFamilies, 400);
    public static Font SansSemibold => _sansSemibold ??= Create(SansFamilies, 600);
    public static Font SansBold => _sansBold ??= Create(SansFamilies, 700);
    public static Font Mono => _mono ??= Create(MonoFamilies, 400);
    public static Font MonoBold => _monoBold ??= Create(MonoFamilies, 700);

    /// <summary>Small uppercase captions with extra tracking.</summary>
    public static Font Caption => _caption ??= new FontVariation
    {
        BaseFont = SansSemibold,
        SpacingGlyph = 1
    };

    private static Font Create(string[] families, int weight) => new SystemFont
    {
        FontNames = families,
        FontWeight = weight,
        Antialiasing = TextServer.FontAntialiasing.Gray,
        Hinting = TextServer.Hinting.Light,
        SubpixelPositioning = TextServer.SubpixelPositioning.Auto,
        MultichannelSignedDistanceField = false
    };
}
