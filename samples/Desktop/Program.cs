using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Rendering.Composition;
using Avalonia.Themes.Simple;
using Avalonia.Threading;
using Reel.Avalonia.Samples.Desktop.Input;

namespace Reel.Avalonia.Samples.Desktop;

internal sealed class Program : Application
{
    private static readonly bool IsAuto = Environment.GetEnvironmentVariable("REEL_DESKTOP_AUTO") == "1";
    private static readonly double Speed = Environment.GetEnvironmentVariable("REEL_DESKTOP_SPEED") switch
    {
        "0.5" => 0.5,
        null or "1" => 1,
        _ => throw new ArgumentException("Use 0.5 or 1 for REEL_DESKTOP_SPEED.")
    };
    private static readonly string Renderer = Environment.GetEnvironmentVariable("REEL_DESKTOP_RENDERER") ?? "default";
    private static readonly string DirectoryPath = Path.GetFullPath(Environment.GetEnvironmentVariable("REEL_DESKTOP_DIR")
        ?? Path.Combine("artifacts", "desktop", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture)));

    [STAThread]
    public static int Main(string[] args)
    {
        var app = AppBuilder.Configure<Program>().UsePlatformDetect();
        if (Renderer == "default") return app.StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

        var mode = Renderer switch
        {
            "software" => Win32RenderingMode.Software,
            "angle" => Win32RenderingMode.AngleEgl,
            _ => throw new ArgumentException("Choose default, software or angle for REEL_DESKTOP_RENDERER.")
        };
        return app.With(new Win32PlatformOptions { RenderingMode = [mode] })
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public override void Initialize() => Styles.Add(new SimpleTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new StoreWindow(Speed) { IsEnabled = false };
            desktop.MainWindow = window;
            window.Opened += OnOpened;
        }
        base.OnFrameworkInitializationCompleted();
    }

    // Window.Opened requires a void event handler. Await the session and report failures through the exit code.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    private async void OnOpened(object? sender, EventArgs args)
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop || sender is not StoreWindow window)
            return;

        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var exit = 0;
        var director = new DirectorWindow();
        window.Closing += Closing;
        director.Closing += Closing;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, stop.Token);
            if (Path.Exists(DirectoryPath)) throw new IOException($"Use a new take directory: {DirectoryPath}");
            Directory.CreateDirectory(DirectoryPath);
            await ShootAsync(window, director, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            exit = 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            exit = 1;
        }
        finally
        {
            window.Closing -= Closing;
            director.Closing -= Closing;
            desktop.Shutdown(exit);
        }

        void Closing(object? o, WindowClosingEventArgs e)
        {
            e.Cancel = true;
            // Both subscriptions are removed before leaving the using scope.
            // ReSharper disable once AccessToDisposedClosure
            stop.Cancel();
        }
    }

    private static int? MoveRate(string value) => value switch
    {
        "raw" => null,
        "actions" => 0,
        _ when int.TryParse(value, out var hz) && hz is >= 1 and <= 10000 => hz,
        _ => throw new ArgumentException("Use off, actions, raw or 1–10000 Hz for REEL_DESKTOP_INPUT.")
    };

    private static async Task ShootAsync(StoreWindow target, DirectorWindow director, CancellationToken token)
    {
        // OnClick rehearsal has no pointer path. Don't mistake incidental movement for a performance.
        var mode = IsAuto ? null : Environment.GetEnvironmentVariable("REEL_DESKTOP_INPUT");
        var area = target.Screens.ScreenFromWindow(target)?.WorkingArea ?? throw new InvalidOperationException("No display.");
        var scale = target.RenderScaling;
        var left = area.X + Math.Max(0, (area.Width - (int)((target.Width + director.Width + 36) * scale)) / 2);
        target.Position = new PixelPoint(left, target.Position.Y);
        // In rehearsals the panel deliberately overlaps the target. Only the latter is recorded.
        var x = Math.Min(left + (int)((target.Width + (IsAuto ? -100 : 30)) * scale), area.Right - (int)(director.Width * scale));
        director.Position = new PixelPoint(x, target.Position.Y + (int)(62 * scale));
        director.UpdateCue(0, TimeSpan.Zero, Speed);
        director.Show();

        var file = Path.Combine(DirectoryPath, "Install.mp4");
        await using var output = FFmpeg.Mp4(file);
        var visual = ElementComposition.GetElementVisual(target) ?? throw new InvalidOperationException("Target not ready.");
        using var first = await visual.Compositor.CreateCompositionVisualSnapshot(visual, scale);
        var point = target.Track.TranslatePoint(default, target) ?? throw new InvalidOperationException("Missing track.");
        var track = PixelRect.FromRect(new Rect(point, target.Track.Bounds.Size), scale);
        var rate = Environment.GetEnvironmentVariable("REEL_DESKTOP_KEEP_WALL") == "1" ? 1 : Speed;
        var timeline = new DesktopTimeline(first.PixelSize, track, rate, scale);
        target.IsEnabled = true;

        var elapsed = Stopwatch.StartNew();
        var title = target.Title;
        Task? preview = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            director.UpdateCue(target.Step, elapsed.Elapsed, Speed);
            if (IsAuto && target.Step == 2) preview ??= SavePanelAsync("Director.png");
            if (IsAuto && target.Step < 3 && elapsed.Elapsed.TotalSeconds >= 0.65 + target.Step * 0.75)
            {
                target.Rehearse();
            }
        };
        target.CueChanged += step =>
        {
            timeline.Mark(step, elapsed.Elapsed.Ticks);
            director.UpdateCue(step, elapsed.Elapsed, Speed);
        };
        timeline.Mark(0, 0);
        var input = mode is null or "" or "off" ? null : new WindowInput(target, () => elapsed.Elapsed.Ticks, MoveRate(mode));
        try
        {
            if (input != null)
            {
                var label = input.MoveHz switch { null => "全部移动", 0 => "仅操作", _ => $"{input.MoveHz} Hz" };
                target.Title = $"{title}  ·  正在录制窗口指针与按钮按键  /  {label}";
            }
            timer.Start();
            await timeline.CaptureAsync(target, output, () => elapsed.Elapsed.Ticks, token);
            await target.Installation;
        }
        finally
        {
            input?.Dispose();
            if (input != null) target.Title = title;
            timer.Stop();
            elapsed.Stop();
            if (preview != null) await preview;
        }

        director.UpdateCue(-1, elapsed.Elapsed, Speed);
        await output.CompleteAsync(token);
        if (input != null)
        {
            await input.SaveAsync(file, timeline.Fps, timeline.FrameCount, timeline.Project, "Desktop", token);
        }
        await timeline.SaveAsync(file, Renderer, Speed, token);
        director.UpdateCue(timeline.IsAccepted ? -2 : -3, elapsed.Elapsed, Speed);
        Console.WriteLine($"Motion: {timeline.Review.Status}, endpoints captured: {timeline.HasCapturedEndpoints}. " +
            $"{timeline.FrameCount} frames from {timeline.Snapshots.Count} snapshots. {file}");
        if (IsAuto) await SavePanelAsync("Saved.png");
        else await Task.Delay(2200, token);

        if (!timeline.IsAccepted)
        {
            throw new InvalidOperationException("The captured progress rail did not fill and settle. Check Install.review.png.");
        }

        async Task SavePanelAsync(string name)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, token);
            var panel = ElementComposition.GetElementVisual(director) ?? throw new InvalidOperationException("Missing panel.");
            using var picture = await panel.Compositor.CreateCompositionVisualSnapshot(panel, director.RenderScaling);
#pragma warning disable CS0618 // The encoder options overload isn't available on the 12.0.0 host.
            picture.Save(Path.Combine(DirectoryPath, name));
#pragma warning restore CS0618
        }
    }
}
