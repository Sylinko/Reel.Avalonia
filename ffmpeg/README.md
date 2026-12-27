# Reel.Avalonia.FFmpeg

Use `FFmpeg.Mp4("artifacts/chat.mp4")` as the output of a Reel.Avalonia recording. For a Headless shot, reference both `Reel.Avalonia.Headless` and `Reel.Avalonia.FFmpeg`. They share the `Reel.Avalonia` namespace. The encoder depends on the core, not on a particular capture backend.

Install an **FFmpeg executable** on PATH, or pass its full path as `executable:`. The default encoder requires libx264. No native binaries are included. The recorder streams the frames to one process; there is no raw video file or image sequence. If your project also references FFmpeg.AutoGen, import `using ReelCli = Reel.Avalonia.FFmpeg;` and call `ReelCli.Mp4` to avoid the global `FFmpeg` namespace.

```csharp
using ReelCli = Reel.Avalonia.FFmpeg;

var take = await recorder.RecordAsync(
    output: ReelCli.Mp4("artifacts/chat.mp4", crf: 16, background: Colors.White),
    fps: 60,
    play: shot => shot.CutAfterFrames(120));

var sheet = await ReelCli.SaveContactSheetAsync(take, "artifacts/chat.mp4");
```

The example assumes an attached recorder and an already shown window. Import `Avalonia.Media` for `Colors`.

The optional last line writes `chat.review.png` from the completed MP4. Call it while the Avalonia renderer is initialized. If FFmpeg is not on PATH, pass `executable:` to both calls. The decoder reads `take.Review.KeyFrames` in a single pass and removes odd-size padding. The sheet shows the encoded image; [motion checks](https://github.com/Sylinko/Reel.Avalonia/blob/main/README.md#check-the-cut) use source pixels before encoding.

## Choose the encoder and decoder separately

```csharp
var encoder = FFmpegEncoder.Nvenc(cq: 24).WithOption("preset", "p5");
var take = await recorder.RecordAsync(
    ReelCli.Mp4(path, encoder), 60, shot => shot.CutAfterFrames(120));

var decoder = new FFmpegDecoder("h264").WithOption("threads", "2");
var sheet = await ReelCli.SaveContactSheetAsync(take, path, decoder);
```

Pass a fresh MP4 `path`. The encoder goes on the output side of the pipe; the decoder is an input option for review only. Omit the decoder for automatic selection. Each `WithOption` creates a new profile. You can also name another compatible encoder, e.g. `new FFmpegEncoder("libx265").WithOption("crf", "20")`. Explicit selections are not retried with a different codec.

Set value-taking AVOptions with `WithOption(key, value)`. Remove a preset key with `WithoutOption("cq")` before switching rate control. For private keys outside the common set, Reel queries the selected executable's `-h encoder=...`, `decoder=...` or `muxer=...` declarations. Supply the decoder name when using private decoder keys. Values are individual arguments, not shell commands. For direct AVOptions or an in-process host, use [Native](https://github.com/Sylinko/Reel.Avalonia/blob/main/ffmpeg-native/README.md).

Reel rejects CLI diagnostics for unused codec options, invalid nested options and substituted formats even after an exit code of zero. It cannot detect settings that a third-party encoder ignores without reporting a warning.

NVENC requires a compatible FFmpeg build, NVIDIA driver and GPU. Prefer the default BT.709 conversion over `Nvenc(directRgba: true)` for BT.709 delivery; direct RGBA uses a different matrix on the tested runtime.

## Keep fine colored UI detail

Use `Video` for frame format, range, geometry and muxer settings. The callback runs once; it does not mutate a shared preset. This example uses the same `ReelCli` alias as above:

```csharp
var output = ReelCli.Video("artifacts/ui.mkv", video =>
{
    video.Encoder = FFmpegEncoder.X264(crf: 12);
    video.PixelFormat = "yuv444p";
    video.Matrix = VideoMatrix.Bt709;
    video.PadToEven = false;
    video.MuxerOptions["cluster_time_limit"] = "500";
});
```

Pass `output` to `RecordAsync`. The native backend accepts the same settings via `NativeFFmpeg.Video`. CLI also accepts a trusted simple filter chain, e.g. `video.Filter = "hflip"`. It runs before final color conversion. Filters must preserve frame count, order and dimensions; Reel checks the dimensions and final frame count, and rebuilds timestamps on the shot grid. Watch rectangles describe **source** pixels, not transformed geometry.

Reel infers the muxer for .mp4, .mov, .mkv, .webm and .avi. Set `video.Container` for another compatible single-file muxer. Choose a codec suitable for that muxer. The default video input is limited BT.709 YUV420P. Use `FullRange = true` for full-range YUV or `Matrix = VideoMatrix.Bt601` for the 601 coefficients. RGB input has its own range and matrix handling. For transparent video see [ProRes 4444](https://github.com/Sylinko/Reel.Avalonia/blob/main/ffmpeg-native/README.md#keep-alpha-for-compositing).

## Read pixels without a running application

```csharp
var plan = await ReviewPlan.LoadAsync("artifacts/ui.reel.json");
var selected = plan.Review.KeyFrames.Select(frame => frame.Index).ToArray();
await ReelCli.ReadFramesAsync("artifacts/ui.mkv", selected, image =>
{
    Console.WriteLine($"Frame {image.Index}: {image.Size}, {image.Pixels.Length} bytes");
}, plan);
```

Pass distinct ascending display indices. Each callback borrows packed, straight-alpha RGBA8; copy it before retaining it. Omit the plan for the full coded dimensions. With an initialized Avalonia renderer, `await ReelCli.SaveContactSheetAsync(plan, path, outputPath: "recheck.png")` builds a sheet from the saved selection.

## Supply your own writer

For a custom single-file encoder, derive from [VideoFileOutput](https://github.com/Sylinko/Reel.Avalonia/blob/main/ffmpeg/VideoFileOutput.cs). Use `CodedSize` and `Fps` on the first write; write only to `Temporary`. Consume the borrowed pixels in `WriteFrameAsync`, drain and close the staging file in `FinishAsync`, and release resources in `CloseAsync` even if writing never began. The base handles validation, optional padding and matte, cancellation at operation boundaries, cleanup, timeline naming and publication. It does not launch a process. For sockets, multiple destinations or custom scheduling implement `IFrameOutput` instead.

## Output contract

- The default recording is silent, constant frame rate, H.264, 8-bit 4:2:0. Lower CRF gives higher quality and larger files; the default is 16. This is not a lossless pixel reference.
- MP4 has no alpha in this profile. Choose an opaque background (black by default). Odd widths or heights are padded on the right or bottom with the same color, without scaling the UI. Use the PNG sequence for lossless RGBA or configure alpha with `Video`.
- Choose a fresh path for each take. FFmpeg writes a temporary MP4 beside the destination. Only a successful encode publishes the video, without replacing an existing file. Await `RecordAsync` before opening it. Reel writes the timeline next to the video as `chat.reel.json`.
