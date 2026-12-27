using System.Text.Json;
using Avalonia;

namespace Reel.Avalonia.Tests.Outputs;

public sealed class ReviewDecoderTests
{
    private static readonly PixelSize Size = new(63, 35);

    [SetUp]
    public void RequireDecoder()
    {
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!path.Split(Path.PathSeparator).Any(dir => File.Exists(Path.Combine(dir, name))))
        {
            Assert.Ignore("FFmpeg is required for the optional decoder integration test.");
        }
    }

    [Test]
    public async Task ReadFramesAsync_WhenSelectingOddFrames_EmitsOnlyRequestedIndicesWithoutPadding()
    {
        var path = await RecordAsync();
        int[] indices = [0, 3, 4, 7];
        var plan = await LoadPlanAsync(path, Size);
        var frames = new List<byte[]>();
        await FFmpeg.ReadFramesAsync(path, indices, image =>
        {
            Assert.That(image.Index, Is.EqualTo(indices[frames.Count]));
            Assert.That(image.Size, Is.EqualTo(Size));
            frames.Add(image.Pixels.ToArray());
        }, plan, new FFmpegDecoder("h264").WithOption("threads", "1"));

        Assert.That(frames, Has.Count.EqualTo(indices.Length));
        for (var i = 0; i < frames.Count; i++)
        {
            var pixels = frames[i];
            Assert.That(pixels, Has.Length.EqualTo(Size.Width * Size.Height * 4));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(pixels[0], Is.EqualTo(indices[i] * 30).Within(6));
                Assert.That(pixels[3], Is.EqualTo(255));
                // Bottom left is blue. A padded row stride would put this sample in the black right half.
                var offset = (Size.Height - 4) * Size.Width * 4;
                Assert.That(pixels[offset], Is.LessThan(6));
                Assert.That(pixels[offset + 2], Is.GreaterThan(249));
            }
        }
    }

    [Test]
    public async Task ReadFramesAsync_WhenVideoDoesNotMatchTake_ReportsMissingFrameOrWrongSize()
    {
        var path = await RecordAsync();
        var missing = await Assert.ThrowsAsync<IOException>(() =>
            FFmpeg.ReadFramesAsync(path, [2, 8], image => Assert.That(image.Size, Is.EqualTo(new PixelSize(64, 36)))));
        Assert.That(missing?.Message, Does.Contain("frame 8"));

        var plan = await LoadPlanAsync(path, new PixelSize(32, 16));
        await Assert.ThrowsAsync<IOException>(() =>
            FFmpeg.ReadFramesAsync(path, [0], _ => Assert.Fail("Unexpected image."), plan));
    }

    [Test]
    public async Task ReadFramesAsync_WhenConsumerFailsOrCancels_StopsAtFirstFrameAndPreservesCause()
    {
        var path = await RecordAsync();
        using var cancellation = new CancellationTokenSource();
        var count = 0;
        await Assert.CatchAsync<OperationCanceledException>(() => FFmpeg.ReadFramesAsync(path, [1, 2, 3], _ =>
        {
            count++;
            // ReadAsync invokes this consumer synchronously and is awaited before the token source is disposed.
            // ReSharper disable once AccessToDisposedClosure
            cancellation.Cancel();
        }, cancellationToken: cancellation.Token));
        Assert.That(count, Is.EqualTo(1));

        var expected = new InvalidOperationException("Render failed");
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FFmpeg.ReadFramesAsync(path, [0, 1, 2, 3, 4, 5, 6, 7], _ => throw expected));
        Assert.That(actual, Is.SameAs(expected));
    }

    private static async Task<ReviewPlan> LoadPlanAsync(string videoPath, PixelSize size)
    {
        var path = Path.ChangeExtension(videoPath, ".reel.json");
        var timeline = new { size.Width, size.Height, Fps = 24, FrameCount = 8, Markers = Array.Empty<ShotMarker>() };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(timeline));
        return await ReviewPlan.LoadAsync(path);
    }

    private static async Task<string> RecordAsync()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"decoder-{Guid.NewGuid():N}", "样片 1.mp4");
        await using var output = FFmpeg.Mp4(path, crf: 0);
        var pixels = new byte[Size.Width * Size.Height * 4];
        for (var i = 0; i < 8; i++)
        {
            for (var y = 0; y < Size.Height; y++)
            {
                for (var x = 0; x < Size.Width; x++)
                {
                    var offset = (y * Size.Width + x) * 4;
                    pixels[offset] = y < 16 ? (byte)(i * 30) : (byte)0;
                    pixels[offset + 2] = y >= 16 && x < 16 ? (byte)255 : (byte)0;
                    pixels[offset + 3] = 255;
                }
            }
            await output.WriteAsync(new VideoFrame(i, 24, Size, pixels), CancellationToken.None);
        }
        await output.CompleteAsync(CancellationToken.None);
        return path;
    }
}
