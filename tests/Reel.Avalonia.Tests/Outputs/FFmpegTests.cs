using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;

namespace Reel.Avalonia.Tests.Outputs;

public sealed class FFmpegTests
{
    [Test]
    public async Task CompleteAsync_WhenWritingOddRgbaFrames_PreservesTimingOrderAndMatte()
    {
        RequireTool("ffmpeg");
        RequireTool("ffprobe");
        var path = NextPath();
        var size = new PixelSize(63, 35);
        var pixels = new byte[size.Width * size.Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
            pixels[i + 3] = 128;
        }

        await using (var output = FFmpeg.Mp4(path, background: Colors.Lime))
        {
            Assert.That(output.ReportPath, Is.EqualTo(Path.ChangeExtension(path, ".reel.json")));
            await output.WriteAsync(new VideoFrame(0, 24, size, pixels), CancellationToken.None);
            Assert.That(pixels[3], Is.EqualTo(128), "The encoder changed the borrowed pixels.");
            Array.Clear(pixels);
            await output.WriteAsync(new VideoFrame(1, 24, size, pixels), CancellationToken.None);
            await output.WriteAsync(new VideoFrame(2, 24, size, pixels), CancellationToken.None);
            Assert.That(File.Exists(path), Is.False);
            await output.CompleteAsync(CancellationToken.None);
        }

        Assert.Throws<IOException>(() => FFmpeg.Mp4(path));
        using var meta = JsonDocument.Parse(await RunAsync("ffprobe", "-show_streams", "-of", "json", path));
        var stream = meta.RootElement.GetProperty("streams")[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(stream.GetProperty("codec_name").GetString(), Is.EqualTo("h264"));
            Assert.That(stream.GetProperty("pix_fmt").GetString(), Is.EqualTo("yuv420p"));
            Assert.That(stream.GetProperty("avg_frame_rate").GetString(), Is.EqualTo("24/1"));
            Assert.That(stream.GetProperty("width").GetInt32(), Is.EqualTo(64));
            Assert.That(stream.GetProperty("height").GetInt32(), Is.EqualTo(36));
        }

        var rgb = await RunAsync("ffmpeg", "-i", path, "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1");
        const int Stride = 64 * 36 * 3;
        const int Center = (18 * 64 + 32) * 3;
        Assert.That(rgb, Has.Length.EqualTo(3 * Stride));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rgb[Center], Is.EqualTo(128).Within(6));
            Assert.That(rgb[Center + 1], Is.EqualTo(127).Within(6));
            Assert.That(rgb[Center + 2], Is.LessThan(6));
            for (var frame = 1; frame < 3; frame++)
            {
                var start = frame * Stride + Center;
                Assert.That(rgb[start], Is.LessThan(6));
                Assert.That(rgb[start + 1], Is.GreaterThan(249));
                Assert.That(rgb[start + 2], Is.LessThan(6));
            }
        }
    }

    [Test]
    public async Task DisposeAsync_WhenCancelledBeforeFlush_RemovesPartialVideo()
    {
        RequireTool("ffmpeg");
        var path = NextPath();
        await using (var output = FFmpeg.Mp4(path))
        {
            await output.WriteAsync(Frame(), CancellationToken.None);
            await Assert.CatchAsync<OperationCanceledException>(async () => await output.CompleteAsync(new CancellationToken(true)));
        }

        Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(path)!), Is.Empty);
    }

    [Test]
    public async Task CompleteAsync_WhenAnotherTakeWins_DoesNotReplaceItsVideo()
    {
        RequireTool("ffmpeg");
        var path = NextPath();
        await using (var output = FFmpeg.Mp4(path))
        {
            await output.WriteAsync(Frame(), CancellationToken.None);
            await File.WriteAllTextAsync(path, "other");
            await Assert.ThrowsAsync<IOException>(async () => await output.CompleteAsync(CancellationToken.None));
        }

        var text = await File.ReadAllTextAsync(path);
        string[] expectedFiles = [path];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(text, Is.EqualTo("other"));
            Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(path)!), Is.EquivalentTo(expectedFiles));
        }
    }

    [Test]
    public async Task WriteAsync_WhenExecutableMissing_ReportsTheExecutable()
    {
        var path = NextPath();
        var missing = Path.Combine(Path.GetDirectoryName(path)!, "not-found");
        await using var output = FFmpeg.Mp4(path, executable: missing);
        var error = await Assert.ThrowsAsync<FileNotFoundException>(async () => await output.WriteAsync(Frame(), CancellationToken.None));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(error?.FileName, Is.EqualTo(missing));
            Assert.That(File.Exists(path), Is.False);
        }
    }

    [Test]
    public async Task CompleteAsync_WhenProcessRejectsTheCommand_ReportsFailureWithoutPublishing()
    {
        // ffprobe accepts neither raw-video encoding options nor an output path.
        RequireTool("ffprobe");
        var path = NextPath();
        await using (var output = FFmpeg.Mp4(path, executable: "ffprobe"))
        {
            var error = await Assert.ThrowsAsync<IOException>(async () =>
            {
                await output.WriteAsync(Frame(), CancellationToken.None);
                await output.CompleteAsync(CancellationToken.None);
            });
            Assert.That(error?.Message, Does.Contain("FFmpeg"));
        }

        Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(path)!), Is.Empty);
    }

    private static string NextPath() =>
        Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"mp4-{Guid.NewGuid():N}", "录制 1.mp4");

    private static VideoFrame Frame() => new(0, 60, new PixelSize(64, 32), new byte[64 * 32 * 4]);

    private static void RequireTool(string tool)
    {
        var name = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!path.Split(Path.PathSeparator).Any(dir => File.Exists(Path.Combine(dir, name))))
        {
            Assert.Ignore($"{tool} is required for the optional encoder integration test.");
        }
    }

    private static async Task<byte[]> RunAsync(string tool, params string[] arguments)
    {
        var info = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            ArgumentList = { "-v", "error" }
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        using var process = Process.Start(info) ?? throw new IOException($"Cannot run {tool}.");
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output);
        await process.WaitForExitAsync();
        Assert.That(process.ExitCode, Is.Zero);
        return output.ToArray();
    }
}
