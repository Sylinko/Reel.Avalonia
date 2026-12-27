using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;

namespace Reel.Avalonia.Tests.Outputs;

public sealed class ReviewPlanTests
{
    [Test]
    public async Task LoadAsync_WhenTimelinePredatesReview_SelectsRealCuesAndNeverClaimsPassed()
    {
        var path = NextPath("old.reel.json");
        await File.WriteAllTextAsync(path, """
            {
              "Width": 21, "Height": 9, "Fps": 30, "FrameCount": 12,
              "Markers": [{"Frame": 5, "Name": "change"}, {"Frame": 12, "Name": "exclusive cut"}]
            }
            """);
        var plan = await ReviewPlan.LoadAsync(path);
        Assert.That(plan.Size, Is.EqualTo(new PixelSize(21, 9)));
        Assert.That(plan.Review.Status, Is.EqualTo(ReviewStatus.NotChecked));
        Assert.That(plan.Review.KeyFrames.Select(f => f.Index), Is.EqualTo([0, 5, 11]));
        Assert.That(plan.Review.KeyFrames[1].Caption, Is.EqualTo("change"));
    }

    [Test]
    public async Task LoadAsync_WhenUnversionedReviewExists_KeepsTheOriginalSelection()
    {
        var path = NextPath("previous.reel.json");
        var keyFrames = new[] { new ReviewFrame(5, "Action", null), new ReviewFrame(6, "Final frame", null) };
        var data = new
        {
            Width = 64, Height = 32, Fps = 60, FrameCount = 7,
            Review = new { Status = "NotChecked", KeyFrames = keyFrames, Findings = Array.Empty<ReviewFinding>() }
        };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(data));
        var plan = await ReviewPlan.LoadAsync(path);
        Assert.That(plan.Review.KeyFrames, Is.EqualTo(keyFrames));
        Assert.Throws<ArgumentException>(() => FFmpeg.ReadFramesAsync("unopened.mp4", [0, 7], _ => { }, plan));
        Assert.Throws<ArgumentException>(() => NativeFFmpeg.ReadFramesAsync("unopened.mp4", [2, 2], _ => { }, plan));
    }

    [TestCase(2, 0, 1, null)]
    [TestCase(1, 0, 8, null)]
    [TestCase(1, 1, 1, null)]
    [TestCase(1, 1, 0, null)]
    [TestCase(1, 0, 1, "absent")]
    public async Task LoadAsync_WhenVersionOrSelectionIsInvalid_RejectsPlanBeforeDecode(
        int version, int first, int next, string? region)
    {
        var path = NextPath("invalid.reel.json");
        var data = new
        {
            ReviewVersion = version, Width = 11, Height = 8, Fps = 10, FrameCount = 8,
            Review = new
            {
                Status = "NotChecked", Findings = Array.Empty<ReviewFinding>(),
                KeyFrames = new[] { new ReviewFrame(first, "one", null), new ReviewFrame(next, "two", region) }
            }
        };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(data));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReviewPlan.LoadAsync(path));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadFramesAsync_WhenThereIsNoTimeline_ReportsDimensionsAndPreservesAlpha(bool native)
    {
        if (native)
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            {
                Assert.Ignore("This test host supplies a native FFmpeg runtime for Windows x64.");
            }
        }
        else
        {
            var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
            var search = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!search.Split(Path.PathSeparator).Any(dir => File.Exists(Path.Combine(dir, name))))
                Assert.Ignore("FFmpeg is required for the optional CLI decoder.");
        }

        var path = NextPath("alpha.pam");
        var header = Encoding.ASCII.GetBytes("P7\nWIDTH 3\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n");
        byte[] pixels = [31, 47, 29, 0, 19, 28, 139, 127, 94, 77, 213, 255];
        await File.WriteAllBytesAsync(path, [.. header, .. pixels]);
        var received = 0;
        if (native) await NativeFFmpeg.ReadFramesAsync(path, [0], Consume);
        else await FFmpeg.ReadFramesAsync(path, [0], Consume);
        Assert.That(received, Is.EqualTo(1));

        void Consume(ReviewImage image)
        {
            Assert.That(image.Index, Is.Zero);
            Assert.That(image.Size, Is.EqualTo(new PixelSize(3, 1)));
            Assert.That(image.Pixels.ToArray(), Is.EqualTo(pixels));
            received++;
        }
    }

    private static string NextPath(string name)
    {
        var root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"plan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return Path.Combine(root, name);
    }
}
