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

## Choose a fixed region

Pass an `ICaptureRegion` as `region:` to `RecordAsync`. Omit it or pass `null` for the whole window. Both `shot.WatchMotion` and `shot.ExpectMotion` accept these regions or a control directly, e.g. `shot.ExpectMotion("send", sendButton)`.

| What to frame | Region |
| --- | --- |
| A single control | `CaptureRegion.FromControl(chatPanel)` |
| A button with room for its shadow | `CaptureRegion.FromControl(sendButton, padding: 12)` |
| Two controls and the space between them | `CaptureRegion.FromControls(messageBox, sendButton).WithPadding(new Thickness(12, 8))` |
| A rectangle inside a custom drawing | `CaptureRegion.FromRect(new Rect(24, 16, 320, 180))` |
| The right half of the current client area | `CaptureRegion.Create(w => new Rect(w.ClientSize.Width / 2, 0, w.ClientSize.Width / 2, w.ClientSize.Height))` |

**When it locks.** Reel updates layout on the UI thread before measuring. The recorder resolves its region once before `play`. Each watch resolves its own target at the cue, so you can watch a control added during the shot. The custom callback returns a rectangle in window DIPs and runs once per use. A moving control can leave the frame. Include its full travel in the initial bounds if needed.

**What you see.** Reel takes the axis-aligned bounds of the transformed controls, adds padding in DIPs around the group, clips to the client area and rounds outwards to physical pixels. Use `area.Resolve(window)` to inspect those bounds after `Show()`. Targets must belong to the recorded window and have visible, nonempty bounds. You get the window pixels, including any occlusion, not a separate render of each control.

**Coordinates.** Input stays in window coordinates. Control and region watches are clipped to the recorded area; a completely disjoint watch fails. A raw `PixelRect` watch must already fit inside the recording, relative to its top left. The timeline's `Width`, `Height` and motion reports describe the crop before encoder padding. Add `take.SourceOrigin` to a recorded position to recover its window pixel coordinates.

### Reuse a framing rule

For a one-off rule, use `CaptureRegion.Create`. To share a rule across recordings, implement `ICaptureRegion`. For example, this region centers a 16:9 shot inside any other region, without resizing the UI:

```csharp
public sealed class WideShot(ICaptureRegion source) : ICaptureRegion
{
    public Rect GetBounds(Window window)
    {
        var bounds = source.GetBounds(window);
        var unit = Math.Min(bounds.Width / 16, bounds.Height / 9);
        return new Rect(bounds.Center.X - 8 * unit, bounds.Center.Y - 4.5 * unit, 16 * unit, 9 * unit);
    }
}
```

Pass `region: new WideShot(CaptureRegion.FromControl(chatPanel))` to the recorder. Return client DIPs from `GetBounds` so Reel can clip and round once, after all the framing rules have run.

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
