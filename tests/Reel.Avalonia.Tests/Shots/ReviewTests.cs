using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using SkiaSharp;

namespace Reel.Avalonia.Tests.Shots;

public sealed class ReviewTests
{
    private static readonly PixelRect Area = new(0, 0, 64, 32);

    [AvaloniaTest]
    public async Task ExpectMotion_WhenChecksFail_PublishesMediaAndSpecificEvidence()
    {
        var (take, directory) = await RecordAsync((shot, tile) =>
        {
            shot.WatchMotion("continuous", Area, maxStillFrames: 1);
            shot.AdvanceToFrame(1);
            tile.Background = Brushes.Lime;
            shot.AdvanceToFrame(2);
            shot.ExpectMotion("absent", Area, minTailFrames: 6);
            shot.AdvanceToFrame(4);
            shot.StopWatching("absent");
            shot.StopWatching("continuous");

            shot.ExpectMotion("cut", Area, minTailFrames: 2);
            tile.Background = Brushes.Blue;
            shot.AdvanceToFrame(6);
            shot.Mark("exclusive cut");
            return shot.CutAfterFrames(0);
        });

        ReviewFinding[] expected =
        [
            new(FindingKind.LongPause, "continuous", 2, 4, 2, 1),
            new(FindingKind.MissingMotion, "absent", 2, 4, 0, 1),
            new(FindingKind.ShortTail, "cut", 4, 6, 1, 2)
        ];
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "take.reel.json")));
        var review = json.RootElement.GetProperty("Review");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(take.Review.Status, Is.EqualTo(ReviewStatus.NeedsReview));
            Assert.That(take.Review.Findings, Is.EqualTo(expected));
            Assert.That(review.GetProperty("Status").GetString(), Is.EqualTo("NeedsReview"));
            Assert.That(review.GetProperty("Findings").Deserialize<ReviewFinding[]>(), Is.EqualTo(expected));
            Assert.That(review.GetProperty("KeyFrames").Deserialize<ReviewFrame[]>(), Is.EqualTo(take.Review.KeyFrames));
            Assert.That(take.Review.KeyFrames.Select(f => f.Index), Is.EqualTo([0, 1, 2, 3, 4, 5]));
            Assert.That(File.Exists(Path.Combine(directory, "frame-000005.png")), Is.True);
        }
    }

    [AvaloniaTest]
    public async Task SaveContactSheet_WhenTailMeetsMinimum_DrawsSelectedFramesInOrder()
    {
        var (take, directory) = await RecordAsync((shot, tile) =>
        {
            shot.AdvanceToFrame(1);
            Assert.Throws<ArgumentOutOfRangeException>(() => shot.ExpectMotion("transition", Area, minTailFrames: -1));
            shot.ExpectMotion("transition", Area, minTailFrames: 2);
            tile.Background = Brushes.Lime;
            return shot.CutAtFrame(4);
        });

        var path = PngSequence.SaveContactSheet(take, directory);
        using var sheet = SKBitmap.Decode(path);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(take.Review.Status, Is.EqualTo(ReviewStatus.Passed));
            Assert.That(take.Review.Findings, Is.Empty);
            Assert.That(take.Review.KeyFrames.Select(f => f.Index), Is.EqualTo([0, 1, 3]));
            Assert.That(sheet.GetPixel(sheet.Width / 6, sheet.Height / 2), Is.EqualTo(SKColors.Red));
            Assert.That(sheet.GetPixel(sheet.Width / 2, sheet.Height / 2), Is.EqualTo(SKColors.Lime));
            Assert.That(sheet.GetPixel(5 * sheet.Width / 6, sheet.Height / 2), Is.EqualTo(SKColors.Lime));
            Assert.Throws<IOException>(() => PngSequence.SaveContactSheet(take, directory));
        }
    }

    [AvaloniaTest]
    public async Task SaveContactSheetAsync_WhenReopeningTimeline_UsesTheSameSelectionForPngAndCustomFrames()
    {
        var (take, directory) = await RecordAsync((shot, _) =>
        {
            shot.ExpectMotion("no paint", Area);
            return shot.CutAfterFrames(5);
        });
        var plan = await ReviewPlan.LoadAsync(Path.Combine(directory, "take.reel.json"));
        Assert.That(plan.Review.Status, Is.EqualTo(ReviewStatus.NeedsReview));
        Assert.That(plan.Review.Findings, Is.EqualTo(take.Review.Findings));
        Assert.That(plan.Review.KeyFrames, Is.EqualTo(take.Review.KeyFrames));

        var path = PngSequence.SaveContactSheet(plan, directory, Path.Combine(directory, "after", "source.png"));
        var pixels = new byte[Area.Width * Area.Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
            pixels[i + 3] = 255;
        }
        var custom = await plan.SaveContactSheetAsync(Path.Combine(directory, "custom.png"), (indices, consume, _) =>
        {
            foreach (var index in indices) consume(new ReviewImage(index, plan.Size, pixels));
            return Task.CompletedTask;
        });
        using var original = SKBitmap.Decode(path);
        using var copy = SKBitmap.Decode(custom);
        Assert.That(copy.Pixels, Is.EqualTo(original.Pixels));

        var invalid = Path.Combine(directory, "invalid.png");
        await Assert.ThrowsAsync<InvalidDataException>(() => plan.SaveContactSheetAsync(invalid, (indices, consume, _) =>
        {
            consume(new ReviewImage(indices[^1], plan.Size, pixels));
            return Task.CompletedTask;
        }));
        Assert.That(File.Exists(invalid), Is.False);
    }

    [AvaloniaTest]
    public async Task Review_WhenOnlyObserving_LeavesStaticTakeUnchecked()
    {
        var (take, _) = await RecordAsync((shot, _) =>
        {
            shot.WatchMotion("rest", Area);
            return shot.CutAtFrame(10);
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(take.Review.Status, Is.EqualTo(ReviewStatus.NotChecked));
            Assert.That(take.Review.Findings, Is.Empty);
            Assert.That(take.Review.KeyFrames.Select(f => f.Index), Is.EqualTo([0, 9]));
        }
    }

    [AvaloniaTest]
    public async Task Review_WhenMarkersOutnumberTiles_PrioritizesTheFailedTransitionAndActualFinalFrame()
    {
        var (take, _) = await RecordAsync((shot, tile) =>
        {
            for (var i = 0; i < 20; i++)
            {
                shot.Mark($"cue-{i}");
                shot.AdvanceFrames(1);
            }
            shot.ExpectMotion("late", Area, minTailFrames: 1);
            tile.Background = Brushes.Lime;
            return shot.CutAfterFrames(1);
        });

        var frames = take.Review.KeyFrames;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(take.Review.Findings.Single(), Is.EqualTo(new ReviewFinding(FindingKind.ShortTail, "late", 20, 21, 0, 1)));
            Assert.That(frames, Has.Count.EqualTo(9));
            Assert.That(frames.Select(f => f.Index), Is.Ordered.And.Unique);
            Assert.That(frames[^2].Index, Is.EqualTo(19));
            Assert.That(frames[^1].Index, Is.EqualTo(20));
            Assert.That(frames[^1].Region, Is.EqualTo("late"));
        }
    }

    private static async Task<(Take Take, string Directory)> RecordAsync(Func<Shot, Border, ShotEnd> play)
    {
        var tile = new Border { Background = Brushes.Red };
        var window = new Window { Width = Area.Width, Height = Area.Height, Content = tile, WindowDecorations = WindowDecorations.None };
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"review-{Guid.NewGuid():N}");
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var take = await recorder.RecordAsync(PngSequence.ToDirectory(directory), 60, shot => play(shot, tile));
            return (take, directory);
        }
        finally
        {
            window.Close();
        }
    }
}
