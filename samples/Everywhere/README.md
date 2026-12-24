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

A fresh take produces `Everywhere.mp4` (600 × 360, 60 fps, 204 frames) and `Everywhere.reel.json`. For a different host checkout, pass `-p:EverywhereRoot=...` to the sample build. This project is outside the solution because it uses Everywhere's own Avalonia and native binaries. Its asset exclusions keep the host's HarfBuzzSharp runtime paired with its managed DLL. Omit these exclusions in a standard NuGet-based test project.

For a closer crop in the edit, set `$env:REEL_SAMPLE_SCALE = '2'` before launching the DLL, and choose a fresh `REEL_SAMPLE_DIR`. Headless renders 1200 × 720 pixels with the same 600 × 360 DIP layout and timing. This is a new render, not an upscale of the MP4. Leave the variable unset or use `'1'` for normal density.

Edit the question and frame/text pairs in [Program.cs](Program.cs). `reply.start` and `reply.eof` mark **input** at frames 18 and 140. `reply.completed` marks when the shot observes the generation task completing. Keep time for the visible transition back to the send button. The fixture checks the entire source reply and displayed text for this script's bold markers and numbered list; adjust that check for other Markdown. The [model adapter](../../experiments/Everywhere/OfflineReply.cs) starts at `GenerateAsync` so the host does not need the desktop automation process.

The MP4 uses a light matte behind the translucent window. For compositing with alpha, change the output to `PngSequence.ToDirectory(directory)` in a fresh directory.

## Check the cut before editing

```powershell
$take = Get-Content -Raw (Join-Path $env:REEL_SAMPLE_DIR 'Everywhere.reel.json') | ConvertFrom-Json
$take.Markers | Format-Table Name, Frame
$take.Diagnostics
$done = ($take.Markers | Where-Object Name -eq 'reply.completed').Frame
"Frames of motion after completion: $($take.Diagnostics.LastChangedFrame - $done)"
```

Compare the decoded video near the first words, list reveal, scroll and return to send. In the first 2× take, completion was observed at frame 141 and the last RGBA change at 158. Use the current report rather than fixing those numbers into the edit. If the reply is clipped, extend the cut and the final verification cue together. A timeout before the cut means the application did not finish within the wait budget; check input and task state before changing the budget.

For feedback, keep the shot code, video and sibling JSON together. Include the host version, output scale, the first frame you expected to look different, and what the agent had to work around. Avoid sharing personal chat history or live credentials.
