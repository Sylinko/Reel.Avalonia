# Replay an Everywhere chat

Start with **Release + service** to record the real `ChatWindow` consuming an offline reply. The [shot](Program.cs) controls when input becomes available. Everywhere decides when to consume it, update Markdown, animate the text, follow the tail and switch the stop button back to send. No network model or personal chat history is involved.

| Goal | Build | `REEL_STREAM` | `REEL_REDRAW` |
| --- | --- | --- | --- |
| Record a normal reply | Release | service | 0 |
| Exercise merging with the same text split into 44 fragments | Release | burst | 0 |
| Check which timing branches ran | [Diagnose](ClockDiagnostics.md) | burst | 0 |
| Reproduce the historical pixel reference | Recorded | prepared | 1 |

The stream and the build are independent. Unset `REEL_STREAM` still means `prepared` for existing scripts.

Windows, .NET 11, Everywhere 1.0.0 at `282d4c91` with its own Avalonia fork, LiveMarkdown 3.2.0, MiSans, 600 × 360 RGBA. Each pair used separate processes. The second blocked the UI thread for 160 ms before deltas at zero-based frames 24, 88 and 115. Compare all four channels **before encoding**, across 204 samples at 60 Hz (3.4 s).

## Record without editing application source

This optional project is outside the solution. It uses the application's own Avalonia fork and links the recorder sources. On Windows with MiSans installed, start from the Reel root with a clean sibling worktree at `../Everywhere.Reel` (commit `282d4c91`, pinned submodules). No LiveMarkdown checkout is needed.

```powershell
dotnet build ../Everywhere.Reel/tests/Everywhere.Core.Tests -c Release
if ($LASTEXITCODE) { throw 'Host build failed' }
$config = 'Release'
$env:REEL_STREAM = 'service'
$env:REEL_REDRAW = '0'
dotnet build experiments/Everywhere -c $config
if ($LASTEXITCODE) { throw 'Shot build failed' }

$shot = "experiments/Everywhere/bin/$config/net11.0/EverywhereShot.dll"
$root = Join-Path $pwd "artifacts/chat/$config-$env:REEL_STREAM-$(Get-Date -Format yyyyMMdd-HHmmss)"
$env:REEL_CLOCK_PLAN = $null
$env:REEL_REFERENCE = $null
$env:REEL_DELAY = '0'
$env:REEL_SAMPLE_DIR = "$root/reference"
dotnet $shot
if ($LASTEXITCODE) { throw 'Reference failed' }
$env:REEL_REFERENCE = $env:REEL_SAMPLE_DIR
$env:REEL_DELAY = '1'
$env:REEL_SAMPLE_DIR = "$root/stalled"
dotnet $shot
if ($LASTEXITCODE) { throw 'Stalled take failed' }
```

## Leave the asynchronous path in charge

[OfflineReply](OfflineReply.cs) supplies an `IModelSessionFactory` and a streaming `IChatClient` backed by a channel. The shot creates the user and empty assistant nodes and enters `IChatService.GenerateAsync` inside `ChatContext.ExecuteAsync`. The higher-level `SendMessageAsync` first contacts the desktop Automation Host, which this isolated test host does not start. Tools, title generation and notifications are off. This tests response generation and presentation, not desktop input or live transport.

Wait for the offline request **before** stepping the clocks. During recording the shot offers eleven phrases, or four fragments on consecutive frames for each phrase. It closes the channel with the final fragment (frame 140 or 143), then keeps sampling until frame 203. It never writes the reply span, prepares a document, waits for individual fragments, pauses for completion or sets the final busy state. A late or incomplete reply fails the shot rather than being painted into place.

The [dispatcher clock](../../headless/Timing/ManualDispatcherClock.cs) services intervening timer deadlines alongside the media and compositor clocks. Release uses the original application and renderer DLLs. The application's stopwatch reads, thread pool and Markdown parser still run in real time. A worker finishing at a different step can change the animation even with identical inputs.

### Normal and stalled takes

| Release input | Distinct nonempty document versions sampled (normal / stalled) | First idle sample | Last pixel change | Different RGBA frames |
| --- | ---: | ---: | ---: | ---: |
| 11 phrases | 11 / 11 | 142 / 142 | 159 / 159 | 127 / 204 |
| 44 fragments | 29 / 29 | 145 / 145 | 162 / 162 | 146 / 204 |

All four takes consumed the complete reply in order, produced the expected five text blocks, scrolled 58 DIPs and ended on identical raw pixels. The busy flag cleared **17 samples before** the last pixel change. The table describes these runs, not required frame numbers or display drops.

A separate stalled **Diagnose + burst** take with no clock plan reached `ChatMarkdownPresentation.Refresh`'s elapsed-time check 29 times. In 20 cases the interval was below 33 ms, the branch that schedules a delayed refresh. There were 30 commits but only 29 nonempty versions sampled. Neither the number of commits nor the number of output samples is a count of model fragments.

For another application, replace the external input source and assert its own final result. Here the shot checks the raw reply, ordered layout text, nondecreasing document versions, actual reveal and scroll, completed generation and settled motion. Inspect the pixels separately: a completed request is not a paint receipt.

## Reproduce the prepared control

Set `$config = 'Recorded'`, `REEL_STREAM=prepared` and `REEL_REDRAW=1` in the paired commands. [PreparedReply](PreparedReply.cs) writes a text span directly, awaits document preparation per phrase and ends its simulated operation at frame 168. This bypasses normal coalescing to isolate animation timing. It is not needed for the service shot.

[ClockWeaver](ClockWeaver.cs) runs as an MSBuild task using the Mono.Cecil DLL already present in the host. [EverywhereShot.csproj](EverywhereShot.csproj) keeps the original compile references. The task reads clean assemblies on each build, writes separate copies under `obj/Recorded` or `obj/Diagnose`, and hands those to the runtime copy step. No changes reach the input binaries, NuGet cache, or standard Release output.

The Recorded allowlist covers five method bodies and **six calls**:

| Assembly | Target | Redirected reads |
| --- | --- | --- |
| Everywhere.Core | `UpdateStreamingScroll` and the callback in `RequestStreamingScrollFrame` | Two timestamps and one elapsed-to-now |
| LiveMarkdown.Avalonia | `ApplyRevealUpdate`, `OnRevealLayoutUpdated`, `StreamingTextRevealHandler.OnMessage` | Two timestamps and one elapsed-to-now |

Each copy receives an internal clock type. The shot supplies its read delegate before creating the window. The one-argument elapsed overload uses the shot timestamp as its end; existing two-argument calls, parse throttling, timeouts and capture timestamps stay untouched. The build requires the expected method shapes and call counts, rejects signed inputs and disallows a custom `RevealAssembly`. The shot checks that **both** delegates ran. A new compiler or library version may change these methods; inspect the call sites before revising the allowlist.

### Paired result with the same final render barrier

| Inputs | Differing frames, normal vs. stalled | Differing frames vs. archived source-patched reference (normal / stalled) |
| --- | ---: | ---: |
| Original Release assemblies | 136 / 204 | 128 and 124 |
| Recorded copies | 0 / 204 | 0 and 0 |

Both Recorded takes matched all 176,256,000 RGBA bytes of the original `batch-a` take. They had 416 and 414 framebuffer releases over the sampled interval. The 204 selected outputs were fresh in both cases. The stalled take's capture gaps at the three injection points were 197, 182 and 185 ms. An incremental rebuild followed by another stalled run produced 419 releases and the same 204 frames. Equal pixels do not imply equal internal state: the active reveal snapshot count differed from the archive at two or three samples per take.

## Read a take

Each take holds about 168 MiB of packed frames in memory for this short experiment, then writes `frames.raw` and `trace.json`. The trace includes zero-based differing indices. `PositionTicks`, `RafTicks` and `ServerTicks` are shot-relative 100 ns ticks. `Timestamp` is an independent raw stopwatch timestamp at framebuffer unlock; divide differences by `Frequency`. `Capture` is the source sequence number, not the output index. A held sample retains its source time and number. Recording a long take requires a bounded writer.

For a service shot, compare `Offered` (enqueued), `Consumed` (the model iterator was resumed after yielding), `SourceVersion` (text buffer) and `Version` (document bound to the renderer). These are observations of different stages, not synchronized receipts. Use `GenerationCompleted` and `IsBusy` for operation state, `Active` and `Shift` for ongoing motion. A held sample can still have new application state.

For the observed `Rgba8888` format, a preview can be made with FFmpeg:

```powershell
ffmpeg -f rawvideo -pixel_format rgba -video_size 600x360 -framerate 60 -i "$root/stalled/frames.raw" -c:v libx264 -crf 14 -pix_fmt yuv420p "$root/preview.mp4"
```

## Original source-patch experiments

| Clock and sampling policy | Different whole-window frames | What changed |
| --- | ---: | --- |
| MediaContext + Composition | 148 | The version, scroll offset and busy state matched; row translation differed at 170 samples. |
| Also drive row translation | 64 | Translation matched. Differences remained in the text viewport. |
| Also drive text reveal | 0 | Same pixels despite different capture counts. |
| Same policy, independent repeat | 1 | Ten pixels at the lower rounded corners on frame 80. The entire transcript matched. |
| Dirty the root before pumping all jobs | 32 | The same ten pixels varied. More invalidation alone did not help. |
| Finish with a dedicated background paint and render barrier | 0 | Both stalled runs matched the unstalled reference. All 204 steps published fresh pixels. |

These counts are observations, not thresholds. The ordinary and final paint policies can produce slightly different edge coverage. Compare runs **within** each policy. Even when the pixels matched, the number of live reveal snapshots sometimes differed at completion.

- **Scroll:** `ChatMessageItemsControl.StreamingScroll.cs` schedules a frame but computes the decay from a separate stopwatch. [scroll.patch](scroll.patch) supplies shot time in the same units, leaving the curve alone.
- **Text:** UI-side spans retain creation times. The compositor subtracts the age of the newest span on receipt. [reveal.patch](reveal.patch) supplies shot time to those three reads. It leaves deferred-mount expiration and parser scheduling on real time.
- **Sampling:** the normal mode takes the last available framebuffer, marking a hold when no new frame was published. With `REEL_REDRAW=1`, after the application pulse, invalidate the real background border and request a composition batch. Process jobs at or above `Render` priority, above the automatic `UiThreadRender` timer. Require both `batch.Rendered` and a new unlock before reading. This costs another paint. It does not crop or mask the corners.

### Reproduce the source variants

For the earlier comparison only, use fresh disposable copies **separate from the clean Recorded host**. For scroll alone apply [scroll.patch](scroll.patch), rebuild the host, and build the shot in **Release**. For both patches, also extract a LiveMarkdown.Avalonia `v3.2.0` snapshot under `artifacts/markdown-clock` with its build props and central versions:

```powershell
# Only on fresh copies, from the Reel root:
$lab = (Resolve-Path experiments/Everywhere).Path
git -C ../Everywhere.Reel apply "$lab/scroll.patch"
git apply --directory=artifacts/markdown-clock "$lab/reveal.patch"

dotnet build ../Everywhere.Reel/tests/Everywhere.Core.Tests -c Release
$md = "artifacts/markdown-clock/src/LiveMarkdown.Avalonia"
dotnet build $md -c Release -f net11.0 -p:Version=3.2.0 -p:PackageVersion=3.2.0 -p:AssemblyVersion=3.2.0.0 -p:FileVersion=3.2.0.0 -p:InformationalVersion=3.2.0 -p:IncludeSourceRevisionInInformationalVersion=false
$reveal = (Resolve-Path "$md/bin/Release/net11.0/LiveMarkdown.Avalonia.dll").Path
dotnet build $lab -c Release "-p:RevealAssembly=$reveal"
```

Run the [paired commands](#record-without-editing-application-source) starting at `$shot` with `$config = 'Release'` and `$env:REEL_STREAM = 'prepared'`. Use `REEL_REDRAW=0` for ordinary sampling; use `1` for the final render barrier.
