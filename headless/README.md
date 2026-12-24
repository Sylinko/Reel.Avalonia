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
