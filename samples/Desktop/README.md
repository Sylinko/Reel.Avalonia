# Record a guided desktop take

Run this non-packable experiment to operate a real Win32 window while a separate director panel follows the application. The fixture simulates a mod store locally. It does not start Everywhere, install a mod or capture the rest of the desktop.

## Take a turn

Use Windows, .NET 11 and FFmpeg with libx264 on PATH. From the repository root in PowerShell:

```powershell
$env:REEL_DESKTOP_DIR = Join-Path $pwd "artifacts/desktop/manual-$(Get-Date -Format yyyyMMdd-HHmmss-fff)"
dotnet run --project samples/Desktop -c Release -p:TestAvaloniaVersion=12.2.2
Get-ChildItem $env:REEL_DESKTOP_DIR
```

Click **打开模组商店**, select **Circle**, then click **安装**. Take your time between cues. The director follows the store's actual state changes, not a countdown. Recording includes a snapshot requested at least 550 ms after installation finishes. An encoder stall during that interval cannot make an older request count as the final observation. Close the store to cancel. There is a one-minute session budget. Keep the window on a monitor with constant scaling.

Use a new directory for each take, or unset `REEL_DESKTOP_DIR` for a timestamped path under the process working directory. Open `Install.review.png` for the storyboard, `Install.mp4` for the 60 fps video and `Install.desktop.json` for evidence. Check `IsAccepted` in the desktop report. Both manual and automatic takes require two independent checks: `Review.Status` must be `Passed` (the progress rail changed and ended with at least six unchanged samples) and `HasCapturedEndpoints` must be true (the first and last selected images show an empty and a full rail, respectively). Neither grades smoothness. If a check fails the panel shows **已保存 · 请复查**, the sample exits with an error and the files remain available. Load `Install.desktop.json` with `ReviewPlan.LoadAsync` to reuse its motion review.

## Add a cursor in post

Set `$env:REEL_DESKTOP_INPUT = '60'` **before** the manual run above. The title bar indicates when input is being recorded. You still get a clean MP4. The extra files let you change pointer size, click feedback or keycap timing without another take. Set the variable to `$null` to turn it off.

| Value | Mouse moves |
| --- | --- |
| unset or `off` | No input files. Automatic `OnClick` rehearsals always skip input. |
| `actions` | No moves. Clicks and scrolls still carry coordinates. |
| `60` (or 1–10000) | Keep the last move in each wall-time bucket. An intervening action splits a bucket, preserving the approach and departure. |
| `raw` | Keep every in-client mouse move delivered as an Avalonia routed event, not hardware polling samples. |

[WindowInput](Input/WindowInput.cs) listens only to the recorded window during the take. Presses, releases and wheel deltas bypass move sampling. Keyboard cues are limited to Enter, Space and Tab gestures starting on the fixture's buttons. Repeats are collapsed. No typed text, global input, director events or outside coordinates are collected. Hide the pointer on `Leave`; clear held states on `Reset` (deactivation). A captured release outside can lack coordinates. This one-minute demo buffers the chosen events in memory and writes them after capture.

**Read `Install.input.json` first.** It lists the source size, rate, movement counts, the first 12 mouse/key presses in `Highlights`, and a byte range per nonempty output second. Use `Chunks` to select the relevant part of the UTF-8 `Install.input.jsonl` instead of feeding an entire path to an agent. For example, inspect just the actions in the first press's second in PowerShell 7 on .NET 7 or later:

```powershell
$index = Get-Content (Join-Path $env:REEL_DESKTOP_DIR 'Install.input.json') -Raw | ConvertFrom-Json
if (!$index.Highlights.Count) { throw 'No click or key press in this take.' }
$frame = $index.Highlights[0].Frame
$chunk = $index.Chunks | Where-Object { $_.StartFrame -le $frame -and $frame -lt $_.EndFrame }
$stream = [IO.File]::OpenRead((Join-Path $env:REEL_DESKTOP_DIR $index.Data))
try {
    $stream.Position = $chunk.Offset
    $bytes = [byte[]]::new($chunk.Length)
    $stream.ReadExactly($bytes, 0, $bytes.Length)
    [Text.Encoding]::UTF8.GetString($bytes).TrimEnd().Split("`n") |
        ConvertFrom-Json | Where-Object Kind -ne Move | Format-Table Frame, Kind, X, Y, Button, Key
} finally { $stream.Dispose() }
```

**Start in the middle of a take.** For frame `f`, find the first chunk with `EndFrame > f`. Its `StateBefore` holds the last recorded source-pixel position (`X`, `Y`; null means hidden), pressed mouse `Buttons` and held `Keys` before that chunk. If `f < StartFrame`, the seek landed in a quiet gap and this is already the state to draw. Otherwise read only that byte range, starting from the checkpoint and applying rows through frame `f` in order. If there is no later chunk, use the index's `FinalState`, including when the track is empty. Older indexes without checkpoints need replay from the beginning.

- `X` and `Y` are relative to the client top left, before any encoder padding. Apply the same crop and zoom as the video. `Leave` hides the pointer without ending a drag. A captured `Up` still releases its button without coordinates. `Reset` hides the pointer and clears all buttons and keys.
- `WallTicks` measures UI dispatch on the snapshot clock in Desktop. `OutputTicks` uses the same [playback map](Input/PlaybackMap.cs) as the frames, including slow sections. Both are relative 100 ns ticks. `PointerTimestamp` is Avalonia's original platform stamp; do not subtract it from either clock.
- `Frame` is the zero-based output interval containing the input. Keep file order for events in the same frame. A UI response can appear later; check the application's markers for that.

For a reproducible example without a person, [InputRehearsalTests](../../experiments/Desktop/InputRehearsalTests.cs) drives the same controls through Headless at 2× scaling and records the mouse and Space key. Run `dotnet test experiments -c Release --filter FullyQualifiedName~InputRehearsalTests` with `REEL_INPUT_DEMO_DIR` set to your output directory. This shot uses the scripted shot clock rather than wall time. [InputTrackTests](../../experiments/Desktop/InputTrackTests.cs) covers burst sampling, time remapping, byte seeks and isolation.

## Repeat the same interaction

The following settings apply to one process. Use a fresh shell or clear them when returning to manual operation.

| Variable | Effect |
| --- | --- |
| `REEL_DESKTOP_AUTO=1` | Rehearse the same three buttons via `OnClick`, with the director deliberately overlapping the target. Save `Director.png` and `Saved.png` separately. Use the same rail and motion checks as manual operation. |
| `REEL_DESKTOP_SPEED=0.5` | Run the fixture's installation animation at half speed. Map that interval to half its wall duration in the output. Default: 1. |
| `REEL_DESKTOP_KEEP_WALL=1` | Keep wall time even for the slowed interval. The director timer always uses wall time. |
| `REEL_DESKTOP_RENDERER` | `default` uses platform selection. `software` or `angle` requests only that Win32 renderer, without fallback to the other. |

```powershell
$env:REEL_DESKTOP_DIR = $null
$env:REEL_DESKTOP_AUTO = '1'
$env:REEL_DESKTOP_RENDERER = 'software'
try {
    foreach ($speed in '1', '0.5') {
        $env:REEL_DESKTOP_SPEED = $speed
        dotnet run --project samples/Desktop -c Release -p:TestAvaloniaVersion=12.0.0
        if ($LASTEXITCODE) { throw "Rehearsal failed at $speed" }
    }
} finally {
    $env:REEL_DESKTOP_AUTO = $env:REEL_DESKTOP_RENDERER = $env:REEL_DESKTOP_SPEED = $null
}
```

## Read the clocks

[StoreWindow](StoreWindow.cs) changes only the installation animation's `SpeedRatio`. It does not change the process clock, application tasks, timers or other animations. [DesktopTimeline](DesktopTimeline.cs) projects a wall timestamp onto the output grid. Before installation the timestamps agree. During installation only the elapsed installation time is scaled. From completion onward the clocks advance at the same rate again, retaining the accumulated offset.

- All relative times are in 100 ns ticks. `Actions` records application cues in wall and output time. `Markers` selects the first output using a snapshot **requested** at or after each cue. A marker is not a presentation receipt.
- `Snapshots` records the request, UI continuation with a bitmap (`Available`), and completion of the RGBA copy. `OutputTicks` projects availability. `UiProgressAtRequest` is the control's layout value at request; `FillPixels` counts teal pixels along the recorded rail's center row.
- `Frames[i].CaptureIndex` indexes `Snapshots`. The first snapshot supplies the lead-in. Each subsequent image takes effect at the next output grid point until superseded. Faster sampling can leave snapshots unselected; slower sampling can repeat a snapshot (`Held`). The last snapshot is included. No interpolation or reconstruction is performed.
- In this experiment `StepTicks` is request-to-copy duration on first use, zero on holds. The writer is awaited off the UI thread, without a capacity queue. `WriterWaitTicks` is consequently zero; encoding can still delay the next request.

## What changed with slower animation?

One automated run per configuration, Windows at 125% scaling, 850 × 515 source pixels. The two versions exercise different paths; compare speeds **within** each path, not performance between hosts.

| Host and requested renderer | Animation | Installation wall → output (ms) | Repeated widths / in-progress frames |
| --- | --- | ---: | ---: |
| 12.0.0 software | 1× | 1236.8 → 1236.8 | 35 / 73 |
| 12.0.0 software | 0.5× | 2432.4 → 1216.2 | 1 / 72 |
| 12.2.2 ANGLE | 1× | 1232.4 → 1232.4 | 1 / 72 |
| 12.2.2 ANGLE | 0.5× | 2420.9 → 1210.4 | 0 / 72 |
| 12.2.2 ANGLE, keep wall time | 0.5× | 2425.5 → 2425.5 | 1 / 143 |

For each output frame, look up the source `FillPixels`. Count values strictly between 2 and `Regions[0].Width - 2` to exclude both ends. Count a repeat if the width equals the previous output frame's width. A separate check decoded the MP4 center row: the same repeat counts, with width differences of at most two pixels from source. A repeat measures this specific animation, not a lost display presentation.

## What the sample captures

The public `Compositor.CreateCompositionVisualSnapshot` API renders the window's Avalonia visual tree into an offscreen target. It excludes the separate director, native window chrome, system cursor and other native windows. It does not read the final desktop image or measure GPU Present. GPU readback and the additional render have a cost. Only one snapshot request is in flight.

On the software path an unreadable bitmap needs a redraw before copying. At 125% scaling the default DIP source rectangle cropped the right and bottom edges. Passing explicit physical-pixel source and destination rectangles restored the full 760-pixel rail. Both manual and automated takes check the endpoints to catch a regression. The experiment reuses Reel's output, region analysis and review rendering; it is not a public desktop backend for `WindowRecorder.Attach`.
