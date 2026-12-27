using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using SkiaSharp;

namespace Reel.Avalonia.Tests.Outputs;

public sealed class CodecTests
{
    [Test]
    public void WithOption_WhenReusingAProfile_DoesNotChangeOtherShots()
    {
        var original = FFmpegEncoder.Nvenc();
        var other = original.WithOption("preset", "p5");
        Assert.That(original.Options["preset"], Is.EqualTo("p4"));
        Assert.That(other.Options["preset"], Is.EqualTo("p5"));
        Assert.That(other.Options["cq"], Is.EqualTo("24"));
        Assert.Throws<ArgumentException>(() => original.WithOption("time_base", "1/30"));
        Assert.Throws<ArgumentException>(() => new FFmpegDecoder().WithOption("skip_frame", "nokey"));
        Assert.Throws<ArgumentException>(() => original.WithOption("-i", "other.mp4"));
    }

    [AvaloniaTest]
    public async Task SaveContactSheetAsync_WhenUsingNativeCodecs_RecordsAndReviewsWithoutAnExecutable()
    {
        RequireRuntime();
        var path = NextPath();
        var tile = new Border { Background = Brushes.Red };
        var window = new Window { Width = 127, Height = 65, Content = tile, WindowDecorations = WindowDecorations.None };
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var encoder = FFmpegEncoder.X264().WithOption("preset", "fast").WithOption("bf", "2");
            var take = await recorder.RecordAsync(NativeFFmpeg.Mp4(path, encoder), 60, shot =>
            {
                shot.AdvanceToFrame(4);
                tile.Background = Brushes.Lime;
                return shot.CutAfterFrames(4);
            });
            Assert.That(File.Exists(Path.ChangeExtension(path, ".reel.json")), Is.True);
            var decoder = new FFmpegDecoder("h264").WithOption("threads", "2");
            var sheet = await NativeFFmpeg.SaveContactSheetAsync(take, path, decoder);
            TestContext.Out.WriteLine(sheet);
            using var image = SKBitmap.Decode(sheet);
            Assert.That(image, Is.Not.Null);
            var colors = image.Pixels;
            Assert.That(colors.Count(p => p.Red > 230 && p.Green < 20), Is.GreaterThan(1000));
            Assert.That(colors.Count(p => p.Green > 230 && p.Red < 20), Is.GreaterThan(1000));
            Assert.Throws<IOException>(() => NativeFFmpeg.Mp4(path));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public async Task WriteAsync_WhenEncoderOrOptionIsUnavailable_DoesNotSubstituteOrPublish()
    {
        RequireRuntime();
        var path = NextPath();
        var frame = new VideoFrame(0, 60, new PixelSize(64, 32), new byte[64 * 32 * 4]);
        await using (var missing = NativeFFmpeg.Mp4(path, new FFmpegEncoder("missing_codec")))
        {
            var error = await Assert.ThrowsAsync<IOException>(async () => await missing.WriteAsync(frame, CancellationToken.None));
            Assert.That(error?.Message, Does.Contain("missing_codec"));
        }
        await using (var invalid = NativeFFmpeg.Mp4(path, FFmpegEncoder.X264().WithOption("typo_preset", "fast")))
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(async () => await invalid.WriteAsync(frame, CancellationToken.None));
            Assert.That(error?.Message, Does.Contain("typo_preset"));
        }
        await using (var cancelled = NativeFFmpeg.Mp4(path))
        {
            await cancelled.WriteAsync(frame, CancellationToken.None);
            await Assert.CatchAsync<OperationCanceledException>(async () =>
                await cancelled.CompleteAsync(new CancellationToken(true)));
        }
        Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(path)!), Is.Empty);
    }

    [Test]
    public async Task ReadAsync_WhenReusingRgbaBuffer_ConvertsMatteAndDrainsTheFinalFrame()
    {
        RequireRuntime();
        await VerifyFramesAsync(FFmpegEncoder.X264(0), useCli: false);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [Explicit("Requires an NVIDIA encoder and an NVENC-enabled FFmpeg CLI on PATH.")]
    public async Task ReadAsync_WhenUsingNvenc_DecodesWithSoftware(bool useCli, bool directRgba)
    {
        RequireRuntime();
        await VerifyFramesAsync(FFmpegEncoder.Nvenc(directRgba: directRgba), useCli);
    }

    private static async Task VerifyFramesAsync(FFmpegEncoder encoder, bool useCli)
    {
        var path = NextPath();
        var size = new PixelSize(319, 179);
        var pixels = new byte[size.Width * size.Height * 4];
        await using (var output = useCli
            ? FFmpeg.Mp4(path, encoder, Colors.Lime)
            : NativeFFmpeg.Mp4(path, encoder, Colors.Lime))
        {
            for (var i = 0; i < 8; i++)
            {
                for (var p = 0; p < pixels.Length; p += 4)
                {
                    pixels[p] = 255;
                    pixels[p + 3] = (byte)(i * 36);
                }
                await output.WriteAsync(new VideoFrame(i, 24, size, pixels), CancellationToken.None);
                Assert.That(pixels[3], Is.EqualTo(i * 36));
                Array.Clear(pixels);
            }
            await output.CompleteAsync(CancellationToken.None);
        }

        var frames = new List<byte[]>();
        var decoder = new FFmpegDecoder("h264").WithOption("threads", "1");
        int[] indices = [0, 3, 7];
        var codedSize = new PixelSize(320, 180);
        await NativeFFmpeg.ReadFramesAsync(path, indices, image =>
        {
            Assert.That(image.Size, Is.EqualTo(codedSize));
            frames.Add(image.Pixels.ToArray());
        }, decoder: decoder);
        Assert.That(frames, Has.Count.EqualTo(indices.Length));
        for (var i = 0; i < indices.Length; i++)
        {
            Assert.That(frames[i], Has.Length.EqualTo(codedSize.Width * codedSize.Height * 4));
            var offset = (codedSize.Width * (size.Height - 5) + 12) * 4;
            Assert.That(frames[i][offset], Is.EqualTo(indices[i] * 36).Within(6));
            Assert.That(frames[i][offset + 1], Is.EqualTo(255 - indices[i] * 36).Within(6));
        }
        if (!useCli) return;
        var count = 0;
        await FFmpeg.ReadFramesAsync(path, indices, _ => count++, decoder: decoder);
        Assert.That(count, Is.EqualTo(indices.Length));
    }

    private static void RequireRuntime()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            Assert.Ignore("This test host supplies a native FFmpeg runtime for Windows x64.");
        }
    }

    private static string NextPath() =>
        Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"codec-{Guid.NewGuid():N}", "审片 1.mp4");
}
