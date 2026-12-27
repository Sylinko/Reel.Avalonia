# Internal capture experiments

For the public fixed-step API use the [recording guide](../README.md). The first experiment checks its output timeline. The internal probes below it test raw framebuffer unlocks and nonblocking overflow policies.

## Distinguish a local pause from a slow recording

[MotionControlTests](Diagnostics/MotionControlTests.cs) records two 32 × 32 tiles at 60 fps. Each tile's green channel encodes the step number. The writer reads both values from every output frame, independently of the motion report. Each shot has 12 active samples followed by five intentionally still samples with no pause budget.

```sh
dotnet test experiments -c Release --filter FullyQualifiedName~MotionControlTests --logger "console;verbosity=detailed"
```

On .NET 11 with Avalonia 12.0.0 and 12.2.2 (`-p:TestAvaloniaVersion=12.2.2`), all three shots preserved all 17 samples and reported five trailing still frames. Intervals below are zero-based with exclusive ends.

| Intervention | Observed on both hosts |
| --- | --- |
| Stop only the left tile for four samples, then two. Allow two. | Left pause `[3, 7)`: four changes outside, zero held captures. No pause at `[9, 11)`. |
| Block the UI script for four frame periods at frame 7. | Slow step `[7, 8)`. Neither tile paused. |
| Delay the writer by four frame periods on each of its first six writes. | Writer waits `[3, 9)`. Neither tile paused. |

The first shot returns `NeedsReview` with one `LongPause` on the left. Both wall-time controls return `Passed`. Wall-time intervals depend on machine load. For example, a cold first step also crossed the threshold in the left-pause shot. The tests compare intervals with raw step and wait durations rather than requiring a particular machine speed.

## Run the first shot

Use the .NET SDK specified in [global.json](../global.json). From the repository root:

```sh
dotnet test tests/Reel.Avalonia.Tests -f net11.0 --filter FullyQualifiedName~MovingTileTests
```

[MovingTileTests](../tests/Reel.Avalonia.Tests/Shots/MovingTileTests.cs) draws a white tile on the left half of a black window, then moves it to the right. It checks both frames **after** the second draw so an overwritten first frame fails the test. The [test host](../tests/Reel.Avalonia.Tests/TestApplication.cs) uses Avalonia Headless with Skia and needs no visible window.

## Observe a compositor animation

```sh
dotnet test tests/Reel.Avalonia.Tests -f net11.0 --filter FullyQualifiedName~HeadlessFrameSourceTests
```

[HeadlessFrameSourceTests](../tests/Reel.Avalonia.Tests/Shots/HeadlessFrameSourceTests.cs) moves a bar across eight cells without further UI changes. Each captured position and composition time must match the animation's own draw log. Extra timer ticks after the animation stops must produce no additional frames.

The [internal capture prototype](../headless/Capture/HeadlessFrameSource.cs) attaches before the first `Window.Show()`. It observes the target window's framebuffer at unlock, without requesting redraws. It requires a software framebuffer (tested with Skia and `UseHeadlessDrawing = false`). [HeadlessSurface](../headless/Internals/HeadlessSurface.cs) forwards readiness and wraps the original window's lock without a dynamic proxy. Detaching before the first render makes the surface available to another recorder. After rendering, a cached target can outlive the observer and must keep publishing frames.

Avalonia 12.0.0's reference assembly adds a non-C# member to `IPlatformRenderSurface` that prevents implementing it (CS0535). The [Headless build](../headless/Reel.Avalonia.Headless.csproj) gives the access generator NuGet's matching runtime asset for `Avalonia.Base` instead. The generated references stay in the intermediate directory. The running application supplies its own unmodified assemblies.

- `CompositionTime` is the compositor's original animation time for the pass, in `TimeSpan` units.
- `CaptureTimestamp` is sampled just before the consumer runs. Use `Stopwatch.GetElapsedTime` between samples. Neither clock measures display presentation.
- Pixels are borrowed until the callback returns. Copy any rows needed for later work; never wait on the UI thread from the callback. A consumer error stops capture and is rethrown on the next observation check or on disposal after the renderer has been allowed to publish its buffer.

## Write frames without waiting for the encoder

[BufferedShotTests](../tests/Reel.Avalonia.Tests/Shots/BufferedShotTests.cs) pauses the writer on its first frame, changes the window five times and closes it before allowing the writer to read any pixels.

```sh
dotnet test tests/Reel.Avalonia.Tests -f net11.0 --filter FullyQualifiedName~BufferedShotTests
```

In the internal prototype, create a [FrameQueue](../src/Capture/FrameQueue.cs) with `await using`, then attach a `HeadlessFrameSource` with `using` and pass it `queue.Capture`. This order detaches capture on the UI thread before queue disposal waits for the remaining writes.

The render callback copies the pixels once. A single background worker calls the writer in order. `BufferedFrame.Pixels` stays valid across awaits **until the writer returns**. Finish reading it before returning. Slots grow on demand and are reused; capacity includes the active write. Four 1920 × 1080 slots at four bytes per pixel hold about 31.6 MiB of pixel data.

- **Fail-on-overflow probe:** `FrameOverflow.Fail` stops intake at the first full queue. Accepted frames drain before `FrameOverflowException` reports the first missing frame number and composition time.
- **Preview:** `FrameOverflow.DropOldest` replaces the oldest waiting frame, never the active write. Use at least two slots. Original frame numbers and timestamps survive gaps.

Await disposal to observe errors. `Completion` also exposes early writer failure. Cancellation stops intake, signals the active writer and abandons pending work; an active write that ignores cancellation must return before its storage can be released. After completion, `Counts.Dropped` counts frames lost to capacity limits. `Received - Written - Dropped` is the number of frames abandoned due to failure or cancellation. [FrameQueueTests](../tests/Reel.Avalonia.Tests/Capture/FrameQueueTests.cs) covers both policies and shutdown.
