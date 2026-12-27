# Reel.Avalonia.Headless

Record a window on the UI thread of an isolated Avalonia 12 Headless application. This package provides `WindowRecorder` and pulls in `Reel.Avalonia` for scripting, diagnostics and PNG output. Use the same `using Reel.Avalonia;` directive for both.

Configure a real software renderer in the host, for example `.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })`. Attach before the first `Show()`. The host owns the window and closes it after recording.

```csharp
using var recorder = WindowRecorder.Attach(window);
try
{
    window.Show();
    var take = await recorder.RecordAsync(
        output: PngSequence.ToDirectory("artifacts/frames"),
        fps: 60,
        play: shot => shot.CutAfterFrames(120));
}
finally
{
    window.Close();
}
```

Choose a fresh directory for each take. For MP4, also reference the matching `Reel.Avalonia.FFmpeg` package and use `FFmpeg.Mp4("artifacts/demo.mp4")` instead.

The recorder controls the shared compositor, media and dispatcher clocks during playback. Keep rendering on the UI thread and do not run concurrent shots in the same application. A desktop window is not a supported source.

## Choose which clock a delay uses

A 300 ms debounce should take 18 frames at 60 fps even when encoding is slow. Keep the shot callback synchronous. Start the asynchronous work and let `RunUntil` sample the window while it runs:

```csharp
var take = await recorder.RecordAsync(
    PngSequence.ToDirectory("artifacts/reveal"),
    fps: 60,
    play: shot =>
    {
        var reveal = RevealAsync(shot, tile);
        shot.RunUntil(reveal, maxFrames: 30);
        return shot.CutAfterFrames(12);
    });

static async Task RevealAsync(Shot shot, Border tile)
{
    await shot.Delay(TimeSpan.FromMilliseconds(300));
    tile.Background = Brushes.Lime;
}
```

Here `tile` is a visible `Avalonia.Controls.Border`; `Brushes` is in `Avalonia.Media`. The tail lets the new state paint. Completing a task does not itself capture an image.

- `shot.AdvanceBy(duration)` advances the script. `shot.Delay(duration)` returns a task **without** advancing it. The default `ShotTime.Adjusted` follows the controlled application clock, including timer deadlines between frames.
- `shot.Delay(duration, ShotTime.Wall)` uses real elapsed time. It does not pace recording: the number of output frames before it completes depends on how quickly the shot runs. `RunUntil` limits frames; the recorder's `timeout:` always limits real time.
- For code that already takes a .NET clock, pass `shot.TimeProvider` and `shot.CancellationToken`. For example, `Task.Delay(duration, clock, token)` can run unchanged with `TimeProvider.System` outside Reel. The adjusted clock supports one-shot and periodic timers, rearming and disposal. Callbacks run on the shot dispatcher. Ordinary delays, worker scheduling and I/O do not switch clocks automatically.

The shot token is cancelled when playback ends, even at a successful cut. `shot.Delay` also accepts an optional `cancellationToken:` to cancel an individual wait. When passing the clock to application code, pass the token too: a wait without cancellation can outlive the last tick. Do not block the UI thread waiting for an adjusted timer, or keep using this clock after the cut.

A script or writer failure allows another take with a fresh output. If the framebuffer source itself fails (for example, the window changed pixel size mid-shot), attach a new recorder to a new window. The disconnected source cannot serve a retry from an old image.
