# Reel.Avalonia.FFmpeg

Use `FFmpeg.Mp4("artifacts/chat.mp4")` as the output of a Reel.Avalonia recording. For a Headless shot, reference both `Reel.Avalonia.Headless` and `Reel.Avalonia.FFmpeg`. They share the `Reel.Avalonia` namespace. The encoder depends on the core, not on a particular capture backend.

Install an **FFmpeg executable with libx264** on your PATH, or pass its full path as `executable:`. No native binaries are included. The recorder streams the frames to one process; there is no raw video file or image sequence.

```csharp
var take = await recorder.RecordAsync(
    output: FFmpeg.Mp4("artifacts/chat.mp4", crf: 16, background: Colors.White),
    fps: 60,
    play: shot => shot.CutAfterFrames(120));
```

The example assumes an attached recorder and an already shown window. Import `Avalonia.Media` for `Colors`.

- The recording is silent, constant frame rate, H.264, 8-bit 4:2:0. Lower CRF gives higher quality and larger files; the default is 16. This is not a lossless pixel reference.
- MP4 has no alpha in this profile. Choose an opaque background (black by default). Odd widths or heights are padded on the right or bottom with the same color, without scaling the UI. For transparent output use Reel's PNG sequence instead.
- Choose a fresh path for each take. FFmpeg writes a temporary MP4 beside the destination. Only a successful encode publishes the video, without replacing an existing file. Await `RecordAsync` before opening it. Reel writes the timeline next to the video as `chat.reel.json`.
