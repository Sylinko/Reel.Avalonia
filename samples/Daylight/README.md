# Record the Daylight switch

[Program.cs](Program.cs) clicks an Avalonia `ToggleButton` twice in a Headless window. The [control](DaylightSwitch.cs) animates the landscape with a `DoubleTransition`. Reel steps Avalonia's clocks and records the result; the script never sets an animation frame.

![The switch slides to night as the sun sets over the lake, then back to daylight.](../../img/daylight.gif)

From the repository root with the [.NET 11 SDK](../../global.json):

```sh
dotnet run --project samples/Daylight -c Release -- artifacts/daylight/frames
```

Choose a fresh directory, or omit `-- artifacts/daylight/frames` for a timestamped run. No desktop session, test runner or FFmpeg installation is needed to record.

Open `take.review.png` first. It shows the two clicks and the last visible change in the switch after each one. Both transitions must move and then hold for at least six frames. Change `CutAtFrame(128)` to `CutAtFrame(118)` and rerun in a fresh directory: the morning transition finishes, but only three still frames remain. The sample reports `ShortTail`, exits with a nonzero code and keeps the evidence.

The full take contains 128 PNGs at 840 × 330, 25 fps (5.12 seconds). In `take.reel.json`, the `sunset` and `sunrise` markers are **input** cues at frames 16 and 80. The switch first moves at frames 17 and 81 in this recording.

## Frame a close-up

```sh
dotnet run --project samples/Daylight -c Release -e REEL_DAYLIGHT_CROP=1 -- artifacts/daylight/crop
```

The switch draws the whole landscape, so [the shot](Program.cs) uses `CaptureRegion.FromRect` to select just the track. Padding adds 70 DIPs on each side and 46 above and below for a fixed 320 × 180 close-up. Both `ExpectMotion` calls still watch the unpadded track. Reel maps it into the crop; the clicks stay in window coordinates.

Omit `-e REEL_DAYLIGHT_CROP=1` for the full window.

## Rebuild the README loop

With FFmpeg on PATH, run this after the full take:

```sh
ffmpeg -v error -n -framerate 25 -i artifacts/daylight/frames/frame-%06d.png -filter_complex "mpdecimate=hi=1:lo=1:frac=0,split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1:dither=none" -fps_mode vfr -final_delay 56 -loop 0 artifacts/daylight/daylight.gif
```

The GIF holds identical frames instead of storing them again. Frame 114 is the last change, so the final image lasts `(128 - 114) × 4 = 56` hundredths of a second. Adjust `-final_delay` if you change the timing. Compare the result with [the checked-in loop](../../img/daylight.gif) before replacing it.
