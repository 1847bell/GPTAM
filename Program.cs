using Avalonia;
using TKCode.Arc;

namespace GPTAccountManager;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args) => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseArc(arc => arc.UseArcControls().WithTheme(theme => theme
            .Appearance(ArcAppearance.System)
            .Accent(ArcAccentPreset.Neutral)))
        .StartWithClassicDesktopLifetime(args);
}
