# Reel.Avalonia

Script an Avalonia interaction in C#, record it at a fixed frame rate and check the resulting pixels. Every recording includes a timeline of cues, frames and motion checks.

**Recording your first window?** Install [Reel.Avalonia.Headless](https://www.nuget.org/packages/Reel.Avalonia.Headless) in an Avalonia 12 Headless host. It brings in this package. Use a real software renderer and attach the recorder before showing the window.

```csharp
using Reel.Avalonia;

using var recorder = WindowRecorder.Attach(window);
try
{
    window.Show();
    var take = await recorder.RecordAsync(
        PngSequence.ToDirectory("artifacts/first-take"), 60,
        shot => shot.CutAfterFrames(120));
    Console.WriteLine($"{take.FrameCount} frames, {take.TailFrames} still at the end");
}
finally
{
    window.Close();
}
```

Choose a fresh directory for each run. This example records two seconds of transparent-capable PNG frames and a `take.reel.json` timeline. Add actions inside the shot and use `shot.ExpectMotion("send", sendButton)` to check a control. To record only part of the window, pass `region: CaptureRegion.FromControl(panel)` or another [fixed region](https://github.com/Sylinko/Reel.Avalonia/blob/main/headless/README.md#choose-a-fixed-region) to `RecordAsync`.

## Choose an output

- **PNG with alpha or a custom writer:** this package provides `PngSequence` and `IFrameOutput`.
- **Video with an FFmpeg executable:** add [Reel.Avalonia.FFmpeg](https://www.nuget.org/packages/Reel.Avalonia.FFmpeg).
- **In-process video:** add [Reel.Avalonia.FFmpeg.Native](https://www.nuget.org/packages/Reel.Avalonia.FFmpeg.Native) and supply an FFmpeg 7.1 runtime.
- **Review an earlier recording:** load the timeline with `ReviewPlan.LoadAsync(path)`. No window is needed to inspect the recorded findings.

[First shot and setup](https://github.com/Sylinko/Reel.Avalonia#record-a-first-shot) · [Motion checks](https://github.com/Sylinko/Reel.Avalonia#check-the-cut) · [Source](https://github.com/Sylinko/Reel.Avalonia)
