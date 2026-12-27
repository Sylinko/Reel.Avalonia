using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Themes.Simple;
using Reel.Avalonia;
using Reel.Avalonia.Samples.Daylight;

var directory = Path.GetFullPath(args.SingleOrDefault() ??
    Path.Combine("artifacts", "daylight", DateTime.Now.ToString("yyyyMMdd-HHmmss")));

var shouldCrop = Environment.GetEnvironmentVariable("REEL_DAYLIGHT_CROP") == "1";

// Dispatch can resume us on the session thread. Synchronous disposal would wait for itself.
await using var session = HeadlessUnitTestSession.StartNew(typeof(DaylightApp));
var take = await session.Dispatch(async () =>
{
    var window = new Window { Width = 840, Height = 330, Content = new DaylightSwitch() };
    using var recorder = WindowRecorder.Attach(window);
    try
    {
        window.Show();
        var track = CaptureRegion.FromRect(DaylightSwitch.TrackBounds);
        var result = await recorder.RecordAsync(
            output: PngSequence.ToDirectory(directory),
            fps: 25,
            region: shouldCrop ? track.WithPadding(new Thickness(70, 46)) : null,
            play: shot =>
            {
                shot.AdvanceToFrame(16);
                shot.Mark("sunset");
                shot.ExpectMotion("night", track, minTailFrames: 6);
                Click();

                shot.AdvanceToFrame(80);
                shot.StopWatching("night");
                shot.Mark("sunrise");
                shot.ExpectMotion("day", track, minTailFrames: 6);
                Click();
                return shot.CutAtFrame(128);
            });

        Console.WriteLine(PngSequence.SaveContactSheet(result, directory));
        return result;
    }
    finally
    {
        window.Close();
    }

    void Click()
    {
        var center = DaylightSwitch.TrackBounds.Center;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }
}, CancellationToken.None);

Console.WriteLine($"{take.Width}×{take.Height}, {take.FrameCount} frames, {take.DroppedFrames} dropped. Review: {take.Review.Status}");
foreach (var finding in take.Review.Findings)
{
    Console.WriteLine($"{finding.Region}: {finding.Kind} at [{finding.StartFrame}, {finding.EndFrame}).");
}
return take.Review.Status == ReviewStatus.Passed && take.DroppedFrames == 0 ? 0 : 1;

internal sealed class DaylightApp : Application
{
    public DaylightApp() => Styles.Add(new SimpleTheme());

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<DaylightApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
