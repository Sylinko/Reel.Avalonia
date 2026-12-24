using Avalonia;
using SkiaSharp;

namespace Reel.Avalonia.Tests.Outputs;

public sealed class PngSequenceTests
{
    private static string Root => Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts");

    [Test]
    public async Task CompleteAsync_WhenWritingOnWorker_PublishesOrderedStraightAlphaFrames()
    {
        var directory = NextDirectory();
        byte[] first = [255, 20, 1, 255, 1, 3, 231, 17, 13, 29, 87, 0, 9, 99, 169, 128];
        byte[] second = [128, 169, 99, 9, 0, 87, 29, 13, 17, 231, 3, 1, 255, 1, 20, 255];
        await Task.Run(async () =>
        {
            await using var output = PngSequence.ToDirectory(directory);
            Assert.That(output.ReportPath, Is.EqualTo(Path.Combine(directory, "take.reel.json")));
            await output.WriteAsync(new VideoFrame(0, 60, new PixelSize(2, 2), first), CancellationToken.None);
            await output.WriteAsync(new VideoFrame(1, 60, new PixelSize(2, 2), second), CancellationToken.None);
            Assert.That(Directory.Exists(directory), Is.False);
            await output.CompleteAsync(CancellationToken.None);
        });

        var actualFirst = ReadPixels(Path.Combine(directory, "frame-000000.png"));
        var actualSecond = ReadPixels(Path.Combine(directory, "frame-000001.png"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(actualFirst, Is.EqualTo(first));
            Assert.That(actualSecond, Is.EqualTo(second));
        }
        Assert.Throws<IOException>(() => PngSequence.ToDirectory(directory));
        File.Delete(Path.Combine(directory, "frame-000000.png"));
        File.Delete(Path.Combine(directory, "frame-000001.png"));
        Directory.Delete(directory);
    }

    [Test]
    public async Task DisposeAsync_WhenCompletionCancelled_RemovesUnpublishedSequence()
    {
        var directory = NextDirectory();
        await using (var output = PngSequence.ToDirectory(directory))
        {
            await output.WriteAsync(new VideoFrame(0, 60, new PixelSize(1, 1), new byte[4]), CancellationToken.None);
            await Assert.ThrowsAsync<OperationCanceledException>(
                async () => await output.CompleteAsync(new CancellationToken(true)));
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Directory.Exists(directory), Is.False);
            Assert.That(Directory.EnumerateDirectories(Root, $"{Path.GetFileName(directory)}.*.partial"), Is.Empty);
        }
    }

    private static string NextDirectory() => Path.Combine(Root, $"png-{Guid.NewGuid():N}");

    private static byte[] ReadPixels(string path)
    {
        using var bitmap = SKBitmap.Decode(path, new SKImageInfo(2, 2, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Assert.That(bitmap, Is.Not.Null);
        return bitmap.Bytes;
    }
}
