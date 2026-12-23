using Avalonia;
using Avalonia.Headless;
using Avalonia.Themes.Simple;

[assembly: AvaloniaTestApplication(typeof(Reel.Avalonia.Tests.TestApplication))]

namespace Reel.Avalonia.Tests;

/// <summary>
/// Runs shots on Avalonia's dispatcher with a real software renderer and no desktop window.
/// </summary>
public sealed class TestApplication : Application
{
    public TestApplication()
    {
        Styles.Add(new SimpleTheme());
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<TestApplication>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
