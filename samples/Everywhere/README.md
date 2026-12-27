# Record the Everywhere chat

Run [Program.cs](Program.cs) to record the real `ChatWindow` with a scripted offline model. The [sample project](EverywhereDemo.csproj) references `Reel.Avalonia.Headless` for `WindowRecorder.Attach` and `Reel.Avalonia.FFmpeg` for MP4 output. Both bring in `Reel.Avalonia` automatically. The [fixture](ChatFixture.cs) owns the application and its isolated test profile. No model account, active desktop session or recorded conversation is required.

Use Windows x64 with MiSans, .NET 11 and FFmpeg with libx264 on PATH. The Everywhere test host must be built from an initialized sibling worktree at `../Everywhere.Reel` (tested at `282d4c91`). Run from the Reel repository root:

```powershell
# Only when the host has not already been built or has changed:
dotnet build ../Everywhere.Reel/tests/Everywhere.Core.Tests -c Release
if ($LASTEXITCODE) { throw 'Host build failed' }

dotnet build samples/Everywhere -c Release
if ($LASTEXITCODE) { throw 'Sample build failed' }
$env:REEL_SAMPLE_DIR = Join-Path $pwd "artifacts/chat-v1/$(Get-Date -Format yyyyMMdd-HHmmss)"
dotnet samples/Everywhere/bin/Release/net11.0/EverywhereDemo.dll
```

By default the sample writes `Everywhere.mp4` (600 × 360, 60 fps, 204 frames), `Everywhere.reel.json` and a contact sheet, `Everywhere.review.png`. For a different host checkout, pass `-p:EverywhereRoot=...` to the sample build. This project is outside the solution because it uses Everywhere's own Avalonia and native binaries. Its asset exclusions keep the host's HarfBuzzSharp runtime paired with its managed DLL. Omit these exclusions in a standard NuGet-based test project.

For a closer crop in the edit, set `$env:REEL_SAMPLE_SCALE = '2'` before launching the DLL, and choose a fresh `REEL_SAMPLE_DIR`. Headless renders 1200 × 720 pixels with the same 600 × 360 DIP layout and timing. This is a new render, not an upscale of the MP4. Leave the variable unset or use `'1'` for normal density.

Edit the question and frame/text pairs in [Program.cs](Program.cs). `reply.start` and `reply.eof` mark **input** at frames 18 and 140. `reply.completed` marks when the shot observes the generation task completing. Keep time for the visible transition back to the send button. The fixture checks the entire source reply and displayed text for this script's bold markers and numbered list; adjust that check for other Markdown. The [model adapter](../../experiments/Everywhere/OfflineReply.cs) starts at `GenerateAsync` so the host does not need the desktop automation process.

The MP4 uses a light matte behind the translucent window. For compositing with alpha, use `PngSequence.ToDirectory(directory)` in a fresh directory instead. Replace `await FFmpeg.SaveContactSheetAsync(take, output)` with `PngSequence.SaveContactSheet(take, directory)` and read `take.reel.json` and `take.review.png` inside that directory.

## Check the cut before editing

Open `Everywhere.review.png` first. The last line and the stop-to-send button must each change and then stay unchanged for at least six frames (100 ms at 60 fps). The sample checks the full reply even when the animation ends too close to the cut. `NeedsReview` leaves all three files available for inspection.

```powershell
$take = Get-Content -Raw (Join-Path $env:REEL_SAMPLE_DIR 'Everywhere.reel.json') | ConvertFrom-Json
$take.Review.Status
$take.Review.Findings | Format-Table
$take.Review.KeyFrames | Format-Table
$take.Markers | Format-Table Name, Frame
$take.Regions | Format-Table Name, StartFrame, EndFrame, LastChangedFrame, TailFrames
$take.SlowSteps
$take.WriterWaits
```

Compare `reply.completed` with the last change in each region. In one 2× take, the task completed at frame 141. The last line changed through 152 and the send button through 158. Use the markers and regions in your take to pick the cut. For each region, `TailFrames` counts unchanged samples before the exclusive cut. If the tail is short, inspect those frames in the MP4 before cutting.

Both watches start at `reply.eof` and compare source RGBA pixels before encoding, starting with frame 140 versus 139. Decoded MP4 frames can still differ slightly during a static tail due to compression. The rectangles are specific to this layout. `PixelRect.FromRect` scales them from DIPs to the selected pixel density. Reframe them if you change the text or window size. Longer holds are allowed: both transitions are expected to stop moving.

`SlowSteps` and `WriterWaits` group wall-time delays of at least one frame period, not dropped video frames. A slow writer can delay recording while preserving every sample.

## Try a deliberately early cut

Run the same script again with an exclusive cut of 154. The last recorded frame is now 153. Look for `ShortTail` in the review: the reply can be complete while the button is still animating.

```powershell
$env:REEL_SAMPLE_DIR = Join-Path $pwd "artifacts/chat-early/$(Get-Date -Format yyyyMMdd-HHmmss)"
$env:REEL_SAMPLE_CUT = '154'
try { dotnet samples/Everywhere/bin/Release/net11.0/EverywhereDemo.dll }
finally { $env:REEL_SAMPLE_CUT = $null }
```

For a boundary check, try cuts 164 and 165 in separate directories. In a pair of 2× runs, the button last changed at 158. Cut 164 preserved five unchanged samples (159–163), so only the button failed. Cut 165 preserved six and passed. For your own shot, the first cut that preserves a known tail is `lastChangedFrame + 1 + minTailFrames`. Allow additional reading time when editing.

To try another cut, change `REEL_SAMPLE_CUT` and choose a fresh directory. The layout check runs just before the last sample. Cutting before the generation task completes can time out instead of producing a review; leave time for the last fragment to arrive.

For feedback, keep the shot code, video, JSON and contact sheet together. Include the host version, output scale, the first frame you expected to look different, and what the agent had to work around. Avoid sharing personal chat history or live credentials.
