<div align="center">
  <img src="img/icon-large.png" width="96" height="96" alt=""/>
  <h1>Reel.Avalonia</h1>
  <p><strong>Script the shot. Capture every frame. Know when to cut.</strong><br/>
  A programmable Avalonia UI recording framework for developers and AI agents.</p>
  <p>
    <a href="https://www.nuget.org/packages/Reel.Avalonia"><img src="https://img.shields.io/nuget/v/Reel.Avalonia?style=flat-square" alt="NuGet"/></a>
    <a href="#choose-a-package"><img src="https://img.shields.io/badge/Avalonia-12-6654DB?style=flat-square" alt="Avalonia 12"/></a>
    <a href="global.json"><img src="https://img.shields.io/badge/.NET-8%20%7C%2010%20%7C%2011-512BD4?style=flat-square" alt=".NET 8, 10 and 11"/></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-147D77?style=flat-square" alt="MIT license"/></a>
  </p>
</div>

- **Event-driven shots:** In C#, [cue actions](#timing-a-shot) by frame or when the app is ready.
- **Guided recording:** Follow live prompts as you operate the [Windows desktop demo](samples/Desktop/README.md).
- **Clock control:** Step Avalonia's clocks frame by frame in [Headless](headless/README.md).
- **Timeline analysis:** Compare app events with [UI changes](#check-the-cut) and [recording delays](#did-recording-slow-down).
- **Flexible output:** Export MP4, PNG sequences or [ProRes 4444](ffmpeg-native/README.md#keep-alpha-for-compositing), or [use your own writer](ffmpeg/README.md#supply-your-own-writer).

<div align="center">
  <a href="samples/Daylight/README.md"><img src="img/daylight.gif" width="840" alt="An Avalonia switch slides to night as the sun sets over a lake, then back to daylight."/></a>
  <p><a href="samples/Daylight/Program.cs">Shot script</a> · <a href="img/daylight-review.png">Contact sheet</a> · <a href="#record-a-first-shot">Quick start</a></p>
</div>

**Where would you cut?** The script clicks a real Avalonia `ToggleButton` twice. The second click lands on frame **80**. The switch starts moving on **81** and settles on **114**. With six still frames required, the earliest safe cut is just after frame **120**.

Run the shot from a checkout with the [.NET 11 SDK](global.json). No desktop session, FFmpeg or test runner needed:

```sh
dotnet run --project samples/Daylight -c Release
```

Open `take.review.png` in the printed directory, alongside 128 PNGs and the `take.reel.json` timeline. Try [shortening the shot to 118 frames](samples/Daylight/README.md): the sun is up, but only three still frames remain. Reel reports `ShortTail` and keeps the recording.

## Choose a package

Start with **Headless** for a window. Add one video backend for a silent MP4 or [transparent ProRes 4444](ffmpeg-native/README.md#keep-alpha-for-compositing). PNG sequences preserve alpha without an encoder.

| Package | What you get | What you supply |
| --- | --- | --- |
| [Reel.Avalonia.Headless](headless/README.md) | `WindowRecorder.Attach`, fixed-step clocks and the core package | An Avalonia Headless host with a real renderer |
| [Reel.Avalonia.FFmpeg](ffmpeg/README.md) | `FFmpeg.Mp4`, `FFmpeg.Video`, frame extraction | FFmpeg on PATH or an executable path |
| [Reel.Avalonia.FFmpeg.Native](ffmpeg-native/README.md) | In-process encoding and review, including the FFmpeg package | Compatible FFmpeg 7.1 libraries |
| [Reel.Avalonia](src/README.md) | Shot scripts, PNG output, review plans and `IFrameOutput` | Avalonia only, for integrations without a window recorder |

All four packages use the `Reel.Avalonia` namespace. The Headless package provides `WindowRecorder.Attach`.

## Add to a test project

Use matching versions of Headless and your chosen backend. For the MP4 example below, run these in your Avalonia 12 Headless test project against a feed containing the packages:

```sh
dotnet add package Reel.Avalonia.Headless --version 0.1.0
dotnet add package Reel.Avalonia.FFmpeg --version 0.1.0
```

For a local checkout, [build a local feed](eng/pack.ps1) or reference the [Headless](headless/Reel.Avalonia.Headless.csproj) and [FFmpeg](ffmpeg/Reel.Avalonia.FFmpeg.csproj) projects directly. Configure the host with `.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })` and keep UI-thread rendering enabled. See [TestApplication.cs](tests/Reel.Avalonia.Tests/TestApplication.cs). NUnit is optional.

The example needs FFmpeg with libx264 on PATH. You can pass `executable:`, [select a different encoder](ffmpeg/README.md#choose-the-encoder-and-decoder-separately) or [encode in process](ffmpeg-native/README.md#record-on-the-gpu-review-on-the-cpu).

## Record a first shot

The example uses an existing `Avalonia.Headless.NUnit` test host. Run on the UI thread. Attach **before the first Show**. Use a fresh output path for each run. Relative paths use the host's working directory, which can be the test binary directory.

```csharp
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using NUnit.Framework;
using Reel.Avalonia;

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
                output: FFmpeg.Mp4("artifacts/switch.mp4"),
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

To exercise the underlying recorder without FFmpeg, run this from the repository root:

```sh
dotnet test tests/Reel.Avalonia.Tests -f net11.0 --filter FullyQualifiedName~WindowRecorderTests
```

## Frame a control or a group

Pass `region: CaptureRegion.FromControl(chatPanel)` to `RecordAsync` to record just that panel. To include several controls, frame them together and add padding for shadows. Here the text box starts empty and the Send button starts disabled:

```csharp
var area = CaptureRegion.FromControls(messageBox, sendButton).WithPadding(16);
var take = await recorder.RecordAsync(
    output: FFmpeg.Mp4("artifacts/composer.mp4"),
    fps: 60,
    region: area,
    play: shot =>
    {
        shot.WatchMotion("text", messageBox);
        shot.ExpectMotion("send", sendButton, minTailFrames: 6);
        shot.AdvanceToFrame(12);
        messageBox.Text = "Hello";
        sendButton.IsEnabled = true;
        return shot.CutAtFrame(60);
    });
```

Reel crops the composited window, so the background, overlapping controls and the space between them stay in the shot. The frame locks before the script starts. Each watch locks when you call it. Use `CaptureRegion.Create` for a one-off rule or [implement `ICaptureRegion`](headless/README.md#reuse-a-framing-rule) to share one across shots. Try the [Daylight close-up](samples/Daylight/README.md#frame-a-close-up).

## Script a real interaction

- **Streaming text:** the [Everywhere chat shot](samples/Everywhere/README.md) uses the application's own window and an offline model. Set `REEL_SAMPLE_SCALE=2` for a denser render. Use the [shot script](samples/Everywhere/Program.cs) rather than the older clock probes.
- **Human input:** the [Desktop experiment](samples/Desktop/README.md) guides the operator from a separate panel. Compare real-time and half-speed animation, or [record input for a cursor overlay](samples/Desktop/README.md#add-a-cursor-in-post). Desktop is a sample, not a packaged backend.

### Timing a shot

- Prepare the host, local data, services and model outside `RecordAsync`. This time is not in the video. The host owns the window and any application tasks.
- Inside `play`, use ordinary synchronous C#. `AdvanceToFrame(30)` records frames 0 through 29 and cues frame 30. `AdvanceFrames(n)` is relative. `AdvanceTo` and `AdvanceBy` round a `TimeSpan` to the nearest output frame, ties up. Prefer absolute cues to avoid accumulating rounding errors. You cannot rewind.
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

In one [Everywhere chat recording](samples/Everywhere/README.md), the task completed on frame **141**. The final line kept fading in until **152**, and the Send button changed through **158**. The first safe exclusive cut for six still frames was **165**: frames 159 through 164 were all needed. Set that expectation on each region instead of assuming the task's completion time is the cut.

| Intent | Script at the cue | What can fail |
| --- | --- | --- |
| Require a transition | `shot.ExpectMotion("button", rect, minTailFrames: 6)` | `MissingMotion` if nothing changed; otherwise `ShortTail` if fewer than six still samples follow the last change. Omit the minimum to require only a change. |
| Require continuous movement | `shot.WatchMotion("spinner", rect, maxStillFrames: 2)` | `LongPause` for an entire run of three or more unchanged samples. Stop the watch before intentional holds. |
| Just measure | `shot.WatchMotion("reply", rect)` | None. A static region can be intentional. |

Use a unique name per take. Pass a control or [capture region](#frame-a-control-or-a-group) for automatic positioning. A `PixelRect` must be nonempty and relative to the recorded image, before encoder padding. Each watch includes at least one sample, from the current cue until `shot.StopWatching(name)` or the cut. All intervals include `StartFrame` and exclude `EndFrame`.

Read `take.Review` in C# or `Review` in the JSON. `Status` is `NotChecked` for observation alone, `Passed` when all requested checks pass or `NeedsReview` when any fail. Each entry in `Findings` names a region, interval, kind, observed count and limit. A failed check preserves the media. To make a test fail, assert the status **after** saving the visual evidence. Try the [deliberately early cut](samples/Everywhere/README.md#try-a-deliberately-early-cut).

A change means at least one RGBA byte differs from the preceding output sample before padding or encoding. Frame 0 is the baseline. A watch starting at 140 compares 140 with 139. Keep unrelated motion out of the rectangle and check application state separately: a blinking caret cannot prove the right reply appeared.

- In `take.Regions`, `ChangedFrames` lists changed indices. `LastChangedFrame` is null if none changed. `TailFrames` counts consecutive unchanged samples at the end of the watch, excluding frame 0. For the whole image use `take.TailFrames`.
- Within a pause, `HeldFrames` counts samples without a new capture and `OutsideChanges` counts samples where pixels changed elsewhere.

### See the selected frames

[![The Daylight review: click markers, switch motion and the last change in each transition.](img/daylight-review.png)](img/daylight-review.png)

`take.Review.KeyFrames` gives up to nine distinct output indices in playback order. Reel reserves the final image, prioritizes findings and their neighbors, then uses cues, last changes and motion in the remaining gaps. After `RecordAsync`, use the matching completed file or directory while Avalonia's renderer is initialized:

- Video: `var sheet = await FFmpeg.SaveContactSheetAsync(take, videoPath);` writes a sibling `*.review.png`. Use `NativeFFmpeg.SaveContactSheetAsync(take, videoPath)` for in-process decoding. Both read the delivered video, so compression may slightly change the appearance.
- PNG: `var sheet = PngSequence.SaveContactSheet(take, directory);` writes `take.review.png` inside the sequence. No FFmpeg needed.

Both return the full path and refuse to overwrite a sheet. Frame numbers refer to `Frames[].Index`. Above the images, the thicker track is the watch span and colored ticks mark changes. The sheet summarizes up to four regions with findings first. Use the JSON for the full list.

### Review after the recording process exits

Read the recorded selection and extract the pixels without rebuilding the original app. For in-process decoding, use `NativeFFmpeg.ReadFramesAsync` with the same arguments.

```csharp
using Reel.Avalonia;

var plan = await ReviewPlan.LoadAsync("artifacts/switch.reel.json");
var indices = plan.Review.KeyFrames.Select(image => image.Index).ToArray();
await FFmpeg.ReadFramesAsync("artifacts/switch.mp4", indices, image =>
{
    Console.WriteLine($"Frame {image.Index} at {image.Size}");
}, plan);
```

The callback borrows straight RGBA8 until it returns. Supply ascending, distinct indices. A plan checks dimensions and removes padding; omit it to read the full coded picture. No renderer is needed for pixel extraction. A saved plan retains the original verdict instead of grading compressed pixels again. Older timelines without a verdict use markers and endpoints with `NotChecked`.

For another sheet with a running Avalonia renderer, pass the plan instead of the take and choose a fresh `outputPath:`. A [custom source](src/ReviewPlan.cs) can call `plan.SaveContactSheetAsync(path, reader)` and provide the requested images without using either encoder package. To change only the writer, see [VideoFileOutput](ffmpeg/README.md#supply-your-own-writer).

### Did recording slow down?

`SlowSteps` and `WriterWaits` group consecutive samples where the step or the wait for writer capacity individually took at least one output frame period in wall time. Each interval reports the first peak frame, peak duration and total duration in milliseconds. These are separate from pixel changes: even a blocked script or a slow encoder can produce every frame of a fixed-step animation. See the [split-screen controls](experiments/Capture.md#distinguish-a-local-pause-from-a-slow-recording).

## Recording boundaries

The **Headless** backend uses [typed Avalonia internals](headless/Internals/AvaloniaInternals.cs) for capture and clock control. Its access generator is a private build dependency. Only the optional dispatcher clock is discovered by reflection at the start of a take. Unsupported hosts fail rather than silently switching clocks. The Desktop experiment uses visual snapshots rather than Headless capture. The core does not depend on Headless, Skia, a test framework or an encoder.

The writer has three reusable slots plus the latest source image. A slow encoder waits **between** steps, outside the framebuffer lock. A successful fixed-step take loses no selected frames; `DroppedFrames` does not count unsampled source unlocks. Memory for pixel storage is bounded; timing metadata grows with the recording. MP4 streams to one CLI process or an in-process codec without staging raw frames on disk. Custom [IFrameOutput](src/Outputs/IFrameOutput.cs) writers receive packed, straight-alpha RGBA8 on a worker. Copy before returning if you need to retain pixels. Never dispatch back to the UI thread from a writer.

Use `cancellationToken:` to abort or `timeout:` to change the five-minute real-time budget. Cancellation is cooperative; it cannot interrupt arbitrary blocking code. Reel disposes the output and restores the clocks on failure. File outputs refuse to overwrite existing destinations. You can retry a script or writer failure with a new output. After a framebuffer capture error, create a new window and attach a new recorder. If the report write fails after media publication, the media may remain.

For renderer experiments, see the [capture notes](experiments/Capture.md) and [clock experiments](experiments/README.md).

## Build and verify

Use the SDK in [global.json](global.json) and install the .NET 8, 10 and 11 runtimes to exercise all targets. The CLI integration tests need `ffmpeg` and `ffprobe`. The Windows x64 test host supplies a native runtime separately.

```sh
dotnet build Reel.Avalonia.slnx -c Release
dotnet test Reel.Avalonia.slnx -c Release --no-build
```

The [release workflow](.github/workflows/nuget-publish.yml) runs only when a GitHub Release is published. It tests the **12.0.0** baseline and the four packed libraries in the latest stable Avalonia host before publishing to NuGet. To try a particular host from source, run `dotnet test tests/Reel.Avalonia.Tests -c Release -p:TestAvaloniaVersion=12.2.2`. The host selects the renderer and test framework. See [dependency versions](Directory.Packages.props).

[Contributing](.github/CONTRIBUTING.md) · [Agent guide](AGENTS.md) · [Report a vulnerability](.github/SECURITY.md) · [MIT license](LICENSE)
