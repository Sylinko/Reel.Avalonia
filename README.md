# Reel.Avalonia

Record a window from the same C# code that drives it. Write a silent MP4 and a frame-by-frame timeline, or preserve alpha with a PNG sequence or [ProRes 4444](ffmpeg-native/README.md#keep-alpha-for-compositing). No desktop session or screen capture is required.

**Recording an Everywhere shot?** Start with the [working chat sample](samples/Everywhere/README.md). Its [script](samples/Everywhere/Program.cs) feeds a local model, records a real streaming reply and checks the result. Set `REEL_SAMPLE_SCALE=2` to render more pixels without changing the layout. The older `experiments/Everywhere` project is for clock research, not production shots.

**Want to operate a window yourself?** Try the [guided Desktop experiment](samples/Desktop/README.md). Its separate director panel follows the actions in an offline demo and stays out of the recording. Compare real-time and half-speed animation without changing the rest of the take. To [add a cursor in post](samples/Desktop/README.md#add-a-cursor-in-post), opt into a separate input track and read the small index before opening the event stream.

## Choose a package

| Package | Provides | Direct dependencies |
| --- | --- | --- |
| [Reel.Avalonia](src/Reel.Avalonia.csproj) | Shot scripting, sampling, frame buffers, diagnostics, PNG and the output contract | Avalonia |
| [Reel.Avalonia.Headless](headless/README.md) | `WindowRecorder.Attach`, framebuffer capture and fixed-step clocks | Reel.Avalonia, Avalonia.Headless |
| [Reel.Avalonia.FFmpeg](ffmpeg/README.md) | `FFmpeg.Mp4`, `FFmpeg.Video`, CLI extraction and codec profiles | Reel.Avalonia |
| [Reel.Avalonia.FFmpeg.Native](ffmpeg-native/README.md) | `NativeFFmpeg.Mp4`, `NativeFFmpeg.Video`, in-process extraction | Reel.Avalonia.FFmpeg, FFmpeg.AutoGen |

For **PNG**, reference **Reel.Avalonia.Headless**. For **MP4**, add the CLI or Native package. Both work independently of the capture backend. All use `using Reel.Avalonia;`.

Upgrading a shot from the single-recorder preview? Add the Headless reference and rebuild. `WindowRecorder` moved to the Headless assembly, but its name and call site are unchanged.

## Add to a test project

1. Use an existing Avalonia 12 Headless host on .NET 8, 10 or 11. Use a real software renderer, e.g. `.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })`. Keep UI-thread rendering enabled. See [TestApplication.cs](tests/Reel.Avalonia.Tests/TestApplication.cs). NUnit is optional.
2. Use matching package versions, or reference the [Headless project](headless/Reel.Avalonia.Headless.csproj) and, for MP4, the [FFmpeg project](ffmpeg/Reel.Avalonia.FFmpeg.csproj) from a local checkout.
3. The example below uses the CLI: put FFmpeg with libx264 on PATH or pass `executable:`. For an in-process writer, [reference Native and supply a runtime](ffmpeg-native/README.md) instead. Use `NativeFFmpeg.Mp4(path, FFmpegEncoder.Nvenc())` for NVIDIA H.264 with BT.709 conversion. Either backend can [choose the encoder and decoder separately](ffmpeg/README.md#choose-the-encoder-and-decoder-separately).

## Record a first shot

The example uses an existing `Avalonia.Headless.NUnit` test host. Run on the UI thread. Attach **before the first Show**. Use a fresh output path for each run. Relative paths use the host's working directory, which can be the test binary directory.

```csharp
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using NUnit.Framework;
using Reel.Avalonia;
using ReelCli = Reel.Avalonia.FFmpeg;

public sealed class DemoShots
{
    [AvaloniaTest]
    public async Task RecordSwitch()
    {
        var tile = new Border { Background = Brushes.RoyalBlue };
        var window = new Window { Width = 640, Height = 360, Content = tile };
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var take = await recorder.RecordAsync(
                output: ReelCli.Mp4("artifacts/switch.mp4"),
                fps: 60,
                play: shot =>
                {
                    shot.AdvanceToFrame(30);
                    shot.Mark("switch");
                    tile.Background = Brushes.Gold;
                    return shot.CutAtFrame(90);
                });

            Assert.That(take.FrameCount, Is.EqualTo(90));
            Assert.That(take.Diagnostics.LastChangedFrame, Is.EqualTo(30));
        }
        finally
        {
            window.Close();
        }
    }
}
```

This writes `switch.mp4` and `switch.reel.json` in `artifacts/`. The cue is at 0.5 s, the cut at 1.5 s. Replace the tile with your own window and interactions. For transparent corners or acrylic in post, use `output: PngSequence.ToDirectory("artifacts/frames")` instead. It creates a new directory with `frame-000000.png` onwards and `take.reel.json`. MP4 flattens alpha over black or the opaque `background:` you supply.

For a runnable test without FFmpeg or an Everywhere checkout, run this in the Reel repository:

```sh
dotnet test tests/Reel.Avalonia.Tests -f net11.0 --filter FullyQualifiedName~WindowRecorderTests
```

## Script a real interaction

- Prepare the host, local data, services and model outside `RecordAsync`. This time is not in the video. The host owns the window and any application tasks.
- Inside `play`, use ordinary synchronous C#. `AdvanceToFrame(30)` records frames 0–29 and cues frame 30. `AdvanceFrames(n)` is relative. `AdvanceTo` and `AdvanceBy` round a `TimeSpan` to the nearest output frame, ties up. Prefer absolute cues to avoid accumulating rounding errors. You cannot rewind.
- Use `shot.RunUntil(task, maxFrames: 180)` or `shot.RunUntil(() => ready, maxFrames: 180)`. They test immediately and keep recording up to the budget. Task failures propagate. Do not block, start a nested dispatcher loop or call `.Wait()`. Three seconds of **output** at 60 fps need not take three seconds of wall time.
- For an application delay, [choose its clock](headless/README.md#choose-which-clock-a-delay-uses). `shot.Delay(duration)` follows adjusted time; `shot.Delay(duration, ShotTime.Wall)` follows real time. Neither advances the script. Use `RunUntil` to drive the task. An application can accept `shot.TimeProvider` and `shot.CancellationToken` without referencing Reel. The token is cancelled at the cut; recording timeouts use wall time.
- Mark meaningful cues with `shot.Mark("reply.completed")`. Finishing a task is not a paint receipt. Keep a tail with `return shot.CutAfterFrames(30);` or cut at a fixed exclusive boundary with `return shot.CutAtFrame(204);`. Confirm the final content and inspect the resulting frames.
- Keep the physical size constant. To increase density in a supporting Headless host, call `window.SetRenderScaling(2)` after showing and before recording. Use one recording at a time in the isolated dispatcher. Await `RecordAsync` before disposing the recorder or opening the files.

## Read a take

Start with `Review.Status`, `Diagnostics.LastChangedFrame` and `Markers`. If the last change is at the cut, inspect the tail. A long still section is not automatically a freeze. For example, a static window may submit no new image for dozens of output frames.

| Evidence | Meaning |
| --- | --- |
| `Markers[].Frame`, `Frames[].Index`, `PositionTicks` | Zero-based output grid; 10,000,000 ticks per second. A cue can precede the first visible response. |
| `Frames[i].CaptureIndex` | Index into `Captures`. Several source unlocks can occur between samples. The most recent warmup capture may predate the shot. |
| `Captures[].CompositionTicks` | Original compositor time in 100 ns units. Subtract `CompositionOriginTicks` for shot-relative time. |
| `Captures[].Timestamp` | Stopwatch ticks at framebuffer release. Divide differences by `TimestampFrequency`. Neither clock measures display presentation. |
| `Held`, `Changed` | Same capture as the previous sample vs. different RGBA bytes before encoding. A fresh render can be visually identical. The first sample counts as changed. |
| `StepTicks`, `WriterWaitTicks` | Real processing before submission vs. waiting for writer capacity, both in 100 ns units. `Diagnostics` summarizes them in milliseconds. A slow step can include user code. |

The recorder steps Avalonia's dispatcher, media and composition clocks together, including deadlines between frames. Application stopwatches, ordinary delays, workers and I/O still run on real time. Compare final content and motion before asking for byte-identical frames.

### Check the cut

The [Everywhere shot](samples/Everywhere/Program.cs) checks two separate transitions. When the model finishes, the final line is still fading in and the stop button is changing back to Send. Both must move and then settle for at least six frames (100 ms at 60 fps).

| Intent | Script at the cue | What can fail |
| --- | --- | --- |
| Require a transition | `shot.ExpectMotion("button", rect, minTailFrames: 6)` | `MissingMotion` if nothing changed; otherwise `ShortTail` if fewer than six still samples follow the last change. Omit the minimum to require only a change. |
| Require continuous movement | `shot.WatchMotion("spinner", rect, maxStillFrames: 2)` | `LongPause` for an entire run of three or more unchanged samples. Stop the watch before intentional holds. |
| Just measure | `shot.WatchMotion("reply", rect)` | None. A static region can be intentional. |

Use a unique name per take and a nonempty `PixelRect` inside the source image. Convert DIPs with `PixelRect.FromRect(bounds, scale)`. Each watch includes at least one sample, from the current cue until `shot.StopWatching(name)` or the cut. All intervals include `StartFrame` and exclude `EndFrame`.

Read `take.Review` in C# or `Review` in the JSON. `Status` is `NotChecked` for observation alone, `Passed` when all requested checks pass or `NeedsReview` when any fail. Each entry in `Findings` names a region, interval, kind, observed count and limit. A failed check preserves the media. To make a test fail, assert the status **after** saving the visual evidence. Try the [deliberately early cut](samples/Everywhere/README.md#try-a-deliberately-early-cut).

A change means at least one RGBA byte differs from the preceding output sample before padding or encoding. Frame 0 is the baseline. A watch starting at 140 compares 140 with 139. Keep unrelated motion out of the rectangle and check application state separately: a blinking caret cannot prove the right reply appeared.

- In `take.Regions`, `ChangedFrames` lists changed indices. `LastChangedFrame` is null if none changed. `TailFrames` counts consecutive unchanged samples at the end of the watch, excluding frame 0. For the whole image use `take.TailFrames`.
- Within a pause, `HeldFrames` counts samples without a new capture and `OutsideChanges` counts samples where pixels changed elsewhere.

### See the selected frames

`take.Review.KeyFrames` gives up to nine distinct output indices in playback order. Reel reserves the final image, prioritizes findings and their neighbors, then uses cues, last changes and motion in the remaining gaps. After `RecordAsync`, use the matching completed file or directory while Avalonia's renderer is initialized:

- Video: `var sheet = await ReelCli.SaveContactSheetAsync(take, videoPath);` writes a sibling `*.review.png`. Use `NativeFFmpeg.SaveContactSheetAsync(take, videoPath)` for in-process decoding. Both read the delivered video, so compression may slightly change the appearance.
- PNG: `var sheet = PngSequence.SaveContactSheet(take, directory);` writes `take.review.png` inside the sequence. No FFmpeg needed.

Both return the full path and refuse to overwrite a sheet. Frame numbers refer to `Frames[].Index`. Above the images, the thicker track is the watch span and colored ticks mark changes. The sheet summarizes up to four regions with findings first. Use the JSON for the full list.

### Review after the recording process exits

Read the recorded selection and extract the pixels without rebuilding the original app. This example uses the CLI alias from the first shot; `NativeFFmpeg.ReadFramesAsync` works with the same arguments.

```csharp
var plan = await ReviewPlan.LoadAsync("artifacts/switch.reel.json");
var indices = plan.Review.KeyFrames.Select(image => image.Index).ToArray();
await ReelCli.ReadFramesAsync("artifacts/switch.mp4", indices, image =>
{
    Console.WriteLine($"Frame {image.Index} at {image.Size}");
}, plan);
```

The callback borrows straight RGBA8 until it returns. Supply ascending, distinct indices. A plan checks dimensions and removes padding; omit it to read the full coded picture. No renderer is needed for pixel extraction. A saved plan retains the original verdict instead of grading compressed pixels again. Older timelines without a verdict use markers and endpoints with `NotChecked`.

For another sheet with a running Avalonia renderer, pass the plan instead of the take and choose a fresh `outputPath:`. A [custom source](src/ReviewPlan.cs) can call `plan.SaveContactSheetAsync(path, reader)` and provide the requested images without using either encoder package. To change only the writer, see [VideoFileOutput](ffmpeg/README.md#supply-your-own-writer).

### Did recording slow down?

`SlowSteps` and `WriterWaits` group consecutive samples where the step or the wait for writer capacity individually took at least one output frame period in wall time. Each interval reports the first peak frame, peak duration and total duration in milliseconds. These are separate from pixel changes: even a blocked script or a slow encoder can produce every frame of a fixed-step animation. See the [split-screen controls](experiments/Capture.md#distinguish-a-local-pause-from-a-slow-recording).

## Recording boundaries

The **Headless** backend uses [typed Avalonia internals](headless/Internals/AvaloniaInternals.cs) for capture and clock control. Its access generator is a private build dependency. Only the optional dispatcher clock is discovered by reflection at the start of a take. Unsupported hosts fail rather than silently switching clocks. The [Desktop experiment](samples/Desktop/README.md) uses visual snapshots, not the Headless recorder. No desktop backend ships in the packages. The core does not depend on Headless, Skia, a test framework or an encoder.

The writer has three reusable slots plus the latest source image. A slow encoder waits **between** steps, outside the framebuffer lock. A successful fixed-step take loses no selected frames; `DroppedFrames` does not count unsampled source unlocks. Memory for pixel storage is bounded; timing metadata grows with the recording. MP4 streams to one CLI process or an in-process codec without staging raw frames on disk. Custom [IFrameOutput](src/Outputs/IFrameOutput.cs) writers receive packed, straight-alpha RGBA8 on a worker. Copy before returning if you need to retain pixels. Never dispatch back to the UI thread from a writer.

Use `cancellationToken:` to abort or `timeout:` to change the five-minute real-time budget. Cancellation is cooperative; it cannot interrupt arbitrary blocking code. Reel disposes the output and restores the clocks on failure. File outputs refuse to overwrite existing destinations. You can retry a script or writer failure with a new output. After a framebuffer capture error, create a new window and attach a new recorder. If the report write fails after media publication, the media may remain.

For renderer experiments, see the [capture notes](experiments/Capture.md) and [clock experiments](experiments/README.md).

## Build and verify

The library targets Avalonia 12.0.0 on .NET 8, 10 and 11. Install all three runtimes to run the full test suite.

```sh
dotnet restore Reel.Avalonia.slnx
dotnet build Reel.Avalonia.slnx -c Release --no-restore
dotnet test Reel.Avalonia.slnx -c Release --no-build
dotnet pack src/Reel.Avalonia.csproj -c Release --no-build -o artifacts/packages
dotnet pack headless/Reel.Avalonia.Headless.csproj -c Release --no-build -o artifacts/packages
dotnet pack ffmpeg/Reel.Avalonia.FFmpeg.csproj -c Release --no-build -o artifacts/packages
dotnet pack ffmpeg-native/Reel.Avalonia.FFmpeg.Native.csproj -c Release --no-build -o artifacts/packages
```

CI checks two Avalonia hosts: 12.0.0 and the latest stable version from NuGet. Reproduce the second run with a specific host version, for example:

```sh
dotnet test tests/Reel.Avalonia.Tests -c Release -p:TestAvaloniaVersion=12.2.2
```

`TestAvaloniaVersion` changes the host only. The core and Headless libraries still compile against Avalonia and Avalonia.Headless 12.0.0 respectively. The host chooses the renderer and test framework. Package versions live in [Directory.Packages.props](Directory.Packages.props).

[Contributing guidelines](AGENTS.md) · [MIT license](LICENSE)
