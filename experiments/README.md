# Headless timing experiments

For a public API recording, use [samples/Everywhere](../samples/Everywhere/README.md). For timing research, start with [the Everywhere chat replay](Everywhere/README.md) to see the clocks working together in a real window. That optional shot uses the application's own build. Its [clock diagnostic](Everywhere/ClockDiagnostics.md) traces elapsed-time operands and tests which groups change pixels. The fixtures below run independently of Everywhere.

For the Windows MP4 comparison, see [CLI vs Sdcb vs AutoGen](Encoding/README.md). The standalone encoder experiment keeps the native runtime out of this test project.

## Phase 1: who owns animation time?

**Drive both clocks for a fixed-step shot.** In Avalonia Headless, pulsing a control's animation clock moves its layout but leaves the compositor running in real time. Conversely, a render timer tick asks Avalonia to do work; it does not mean that 1/60 s has passed.

## Reproduce

Run from the repository root. The timing fixtures are explicit NUnit tests in a non-packable .NET 11 project. Each uses a fresh Headless application with Skia and UI-thread rendering. The pure stopwatch flow tests also run in the normal suite.

```sh
dotnet test experiments -c Release --filter FullyQualifiedName~Clock --logger "console;verbosity=detailed"
dotnet test experiments -c Release --filter FullyQualifiedName~Diagnostics --logger "console;verbosity=detailed"
```

Add `-p:TestAvaloniaVersion=12.2.2` for the second host. The default is 12.0.0. Use `FullyQualifiedName~CompositionClockTests` for just the five composition cases or `FullyQualifiedName~MediaClockTests` for the global clock. Keep generated logs under `artifacts/`.

| Question | Runnable experiment | Evidence |
| --- | --- | --- |
| Does local time freeze rendering? How much does half speed buy? | [LocalClockTests](Baselines/LocalClockTests.cs) | Width, pixel counts, draw time and a 30-position playback comparison |
| Can layout and compositor animations share one timeline? | [CompositionClockTests](Composition/CompositionClockTests.cs) | Per-step CSV, native-only movement, two staggered windows, cancellation and resume |
| Can we step the default UI clock without rebinding every control? | [MediaClockTests](Composition/MediaClockTests.cs) | RAF timestamps, ordinary animation and server positions, a live dispatcher timer |
| Can timers and awaited animations stay aligned? | [SchedulingClockTests](Scheduling/SchedulingClockTests.cs) | Timer deadlines, continuation priorities, eight chained delays and a two-second stall |
| Does a long gap mean the UI froze? | [TimingControlTests](Diagnostics/TimingControlTests.cs) | JSON with source timestamps, UI probe latency, region changes, queue counts and retained frame numbers |
| Did only one part of the image stop, or did recording slow down? | [MotionControlTests](Diagnostics/MotionControlTests.cs) | [Split-screen pixel checks, idle tail, blocked script and delayed writer](Capture.md#distinguish-a-local-pause-from-a-slow-recording) |

## Which clock members can be bound directly?

[AccessorCompatibilityTests](Scheduling/AccessorCompatibilityTests.cs) compares the production [dispatcher pump](../headless/Timing/ManualDispatcherClock.cs) against a cached-reflection baseline. The baseline discovers and stops the dispatcher clocks independently, uses `FieldInfo` for elapsed ticks and deadlines, binds delegates for `Now` and `PromoteTimers`, and restarts the clocks on exit. Both paths use the same media and compositor clocks and compare timer delivery times and the full framebuffer at each output position.

```sh
dotnet test experiments -c Release --filter FullyQualifiedName~AccessorCompatibilityTests --logger "console;verbosity=detailed"
```

Repeat with `-p:TestAvaloniaVersion=12.2.2`. In the compatibility run we loaded the same 12.0.0-built Reel and probe DLLs in both host output directories, leaving the host's Avalonia binaries and dependency manifest in place.

| Headless host | Storage found | Dispatcher.Now delta with only the backend advanced by 100 ms | With all sources advanced |
| --- | --- | ---: | ---: |
| 12.0.0 | `_timeProvider`, separate captured stopwatch | 0 ms | 100 ms |
| 12.2.2 | `_clockOffset`, no provider field | 100 ms | 100 ms |

Each missing field returned null from reflection and threw `MissingFieldException` on direct access. On .NET 11 the named closure accessor also matched the 12.0.0 target. The experiment demonstrates a storage change, not a closure rename. Discover the optional second clock once; no per-step fallback is needed for the four common members in these hosts.

Both hosts delivered eight 25 ms ticks through 200 ms. All 13 sampled 80 × 32 RGBA frames matched their respective baselines. For 100,000 warmed pairs of one stopped stopwatch write and one non-null deadline read, cached reflection allocated 4,800,000 bytes on .NET 11.0.1 and 8,000,000 on .NET 8.0.34; typed access allocated zero measured bytes. The .NET 8 check used a separate test project linking this fixture and TwoRowShot without the named closure accessor. These are thread-local allocation counts, not end-to-end encoding measurements.

## Run timer deadlines between output frames

[SchedulingClockTests](Scheduling/SchedulingClockTests.cs) drives a real `DispatcherTimer`, a provider-aware `Task.Delay` and an awaited `Animation.RunAsync` on the same UI thread. Run just these probes with the filter `FullyQualifiedName~SchedulingClockTests`. [TwoRowShot](Composition/TwoRowShot.cs) measures width and horizontal position in the actual framebuffer.

**Keep the output grid fixed, but service deadlines inside each interval.** A repeating timer rearms from delivery, not from the original deadline. Jumping from 99 to 350 ms on a 100 ms timer produced one tick at 350 and the next at 450. Eight 25 ms intervals illustrate the effect even without a wall-time stall:

| Pump policy at 60 Hz | Observed dispatcher milliseconds, for both a repeating timer and a chain of eight delays | First sample showing the eighth update |
| --- | --- | ---: |
| Only at output positions | 33, 66, 100, 133, 166, 200, 233, 266 | 16 |
| Also at intervening deadlines | 25, 50, 75, 100, 125, 150, 175, 200 | 12 |

[ManualDispatcherClock.PumpTo](../headless/Timing/ManualDispatcherClock.cs) reads the next timer deadline, advances the media, composition and dispatcher clocks together, promotes due operations, and drains the UI queue. It checks again after callbacks can rearm timers. Only the requested output position is sampled; intermediate draws do not add output samples. The dispatcher uses whole milliseconds, rounded down from absolute shot time. The other two clocks retain their finer resolution.

**Task completion, a UI mutation and a new image are different events.** One control deliberately delivers the delay timer at Send priority, with the awaiter captured at Normal. At 300 ms the task completed while the width was still 8. Running Normal jobs changed the property to 40 while the last frame still showed 8 pixels. Only after painting did the framebuffer show 40. This is a controlled priority split, not a claim that every await posts a new job.

**Two-second stall.** The top bar waits 300 ms and animates from 8 to 56 px over 400 ms. The bottom bar moves 6 px per 100 ms timer tick. A deliberate two-second UI block after sample 17 left dispatcher time at 283 ms even after pumping jobs; an ordinary `Task.Delay(300)` had already finished. The provider-aware wait resumed at sample 18, the first changed width appeared at 19, and the animation's awaiter ran at 42. Both hosts matched all **61 full 80 × 32 frames** (60 intervals plus the endpoint) against their own unstalled take. The reported gap is measured between framebuffer unlocks, not inferred from sample numbers.

| Headless host | Dispatcher stopwatches controlled | Gap at 17 → 18, normal / stalled |
| --- | ---: | ---: |
| 12.0.0 | 2 | 0.87 / 2009.57 ms |
| 12.2.2 | 1 | 0.87 / 2006.05 ms |

This hook is restricted to an isolated Headless dispatcher. In Avalonia's `src/Avalonia.Base`, compare `Threading/Dispatcher.cs`, `Threading/Dispatcher.Timers.cs`, `Threading/DispatcherTimer.cs` and `Platform/ManagedDispatcherImpl.cs`. In 12.0.0 the deadline delegate can close over a different stopwatch from the backend. In 12.2.2 the backend clock plus an offset supplies both. The probe resumes the affected stopwatches on disposal and tests a live timer afterwards.

Use only positive whole-millisecond one-shot delays with this test provider. Complete or cancel them before leaving the synchronous stepping scope; never enter a nested native loop or wait for untracked external work while frozen. This does not redirect ordinary delays, simulate thread-pool scheduling or force background I/O to complete. The [Everywhere service shot](Everywhere/README.md#leave-the-asynchronous-path-in-charge) exercises the actual background parser and dispatcher without forcing each update. Only the historical pixel control prepares documents explicitly.

## The global clock also drives animation callbacks

[ManualMediaClock](../headless/Timing/ManualMediaClock.cs) controls `MediaContext._time`, shared by ordinary animations using the default clock and by `RequestAnimationFrame` (RAF). Pair it with [ManualCompositionClock](../headless/Timing/ManualCompositionClock.cs) for an entire application, rather than attaching a clock per control. Both build on [ManualStopwatch](../headless/Timing/ManualStopwatch.cs) and must be scoped to a single-threaded, isolated Headless session.

At UI/server times of 250/250, 500/250 and 500/500 ms the two measured edges were 23/15, 38/15 and 38/30 px on both hosts. With both clocks frozen, a 50 ms **dispatcher timer still ran** and changed the measured width from 16 to 32 px. RAF time, dispatcher deadlines and an application's own stopwatch reads are distinct. See Avalonia's `Media/MediaContext.Clock.cs` and `Media/MediaContext.Compositor.cs`: a pending composition batch can defer a pulse. Register one callback and pump the pending work, rather than requesting duplicate callbacks.

## Two clocks, one framebuffer

[LocalAnimationClock](Baselines/LocalAnimationClock.cs) binds a disconnected Avalonia clock to a new control **before** starting its animation. Pulse zero first. In the local-only control, holding the width at 28 px for 50 ms still advanced `CompositionNow` by about 50 ms.

[ManualCompositionClock](../headless/Timing/ManualCompositionClock.cs) takes exclusive control of the **shared compositor**, not a window. Freeze it before committing a new animation. For each absolute position, advance the compositor, pulse the local clock, flush UI changes and request a render. Check for an actual framebuffer unlock. The paired test uses the last fresh sample of each step; extra renders may share one time.

The experiment traces the following paths in the Avalonia source tags `12.0.0` (220dea3f5e) and `12.2.2` (544998eebf), under `src/Avalonia.Base/Rendering/Composition/`:

1. `Compositor.cs` stamps batches with `Server.Clock.Elapsed`. The animation's start time comes from the commit.
2. `Server/ServerCompositor.cs` samples the same stopwatch into `ServerNow` at the start of `RenderCore`. Writing to `ServerNow` alone loses the change on the next pass.
3. `Server/ServerObjectAnimations.cs` evaluates animations at that time. `CompositionCustomVisualHandler.cs` exposes it as `CompositionNow`.

This is a research hook. It stops **one** stopwatch and writes its private `_elapsed` field in stopwatch ticks. It rejects a background render loop, a stopped clock, a backwards step or an incompatible runtime layout. Disposal resumes the same stopwatch from the last sample, including on cancellation. Do not use it in a shared app session. A production implementation should prefer an injectable compositor time source. It does not virtualize dispatcher timers, application tasks, independently bound clocks or display presentation.

## What the pixels showed

Windows, .NET 11, Skia, 1× scale, `Stopwatch.Frequency = 10,000,000`. Results below describe one run on each host. Time offsets in the CSV are 100 ns ticks relative to the frozen origin. `captureTimestamp` is the independent stopwatch sample at framebuffer release. Compare timestamps by subtraction, not by subtracting a composition time from a capture time.

- The top strip grows from 8 to 68 via a normal width animation. A separate server-side `Offset` keyframe moves the bottom strip from x=0 to x=60. Its drawing code never changes local coordinates. Sample 0 through 60 inclusive: **60 intervals plus an endpoint**.
- Each host ran the pair twice, with and without layout rounding. Across 122 samples per host, the largest observed time error was **0 ticks**, and every bottom edge position matched its index. At 250 ms, a 100 ms UI stall followed by three fresh redraws left the time and both edges unchanged. The real capture timestamps advanced.
- With just a regular `Border`, no custom visual or layout work after commit, 60 timer ticks at successive virtual times produced the 60 expected moves. Five idle ticks after settling produced no new capture.
- Starting B at 250 ms gave A/B offsets of 15/0, 30/15, 45/30, 60/45 and 60/60 at successive 250 ms steps. An exception at 500 ms in a separate shot resumed live movement from x=30, then x=31.

**A repeated pixel can be layout rounding.** On 12.0.0 the first two nonzero steps produced widths of 9.000002 and 9.999998 DIPs. Both rounded up to 10 px. With default rounding, 20 of 61 widths were one pixel ahead of the ideal grid; with rounding disabled on the test tile, zero were. On 12.2.2 the local animation used millisecond precision (8.96 and 9.98 DIPs); neither run missed the ideal pixel grid. Keep the application's rounding policy when recording. See `Layout/Layoutable.cs` and ``Animation/AnimationInstance`1.cs`` under `src/Avalonia.Base/`.

## When real time skips a deadline

The local-only pacing control compares 30 output positions over 500 ms with a dense pixel reference. Wall-paced runs skip missed deadlines and hold the most recent available sample. A deliberate 100 ms UI block near 200 ms gave these counts of **wrong output positions**, not measured display drops:

| Host | 1× wall pace | 0.5× wall pace | Fixed steps |
| --- | ---: | ---: | ---: |
| 12.0.0 | 5/30 | 3/30 | 0/30 |
| 12.2.2 | 6/30 | 2/30 | 0/30 |

No-block controls had zero errors in this run. Wall-paced counts vary with scheduling. Slowing down reduced the gap; fixed stepping waited for the work.

In the diagnostic controls, idle and blocked UI both produced ~100 ms capture gaps. A posted UI callback took about 0.01 ms when idle versus 102–105 ms when blocked. With a stalled writer, the two-slot preview queue dropped five frames while the UI stayed responsive. A still left region could coexist with a moving right region. In a forced burst, 61 draws covered less than 2 ms of composition time.

Use these as separate signals. `MaxRetainedCaptureGapMs` measures spacing of **original capture timestamps** that reached the writer. The 1080p control alternates unobserved and four-slot queued rendering in ABBA order, with 40 warm-up and 180 measured draws per pass. Its writer samples two pixels; it measures neither video encoding nor monitor refresh.
