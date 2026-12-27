using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using SkiaSharp;

namespace Reel.Avalonia.Tests.Shots;

public sealed class CaptureRegionTests
{
    [AvaloniaTest]
    public async Task RecordAsync_WhenFramingTwoControls_CropsCompositedPixelsAndMapsWatchesAtDoubleScale()
    {
        var canvas = new Canvas { Background = Brushes.Black };
        var left = Add(canvas, 12, 8, 12, 8, Brushes.Red);
        var right = Add(canvas, 36, 16, 8, 8, Brushes.Lime);
        Add(canvas, 14, 10, 4, 4, Brushes.Blue); // Above the first control, not part of its subtree.
        var outside = Add(canvas, 56, 8, 8, 8, Brushes.White);
        var targets = new Control[] { left, right };
        var pair = CaptureRegion.FromControls(targets).WithPadding(new Thickness(4, 2, 6, 4));
        targets[1] = outside;
        var window = CreateWindow(canvas);
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            window.SetRenderScaling(2);
            var path = NextPath();
            var take = await recorder.RecordAsync(PngSequence.ToDirectory(path), 60, pair, shot =>
            {
                shot.ExpectMotion("left", left, minTailFrames: 1);
                shot.WatchMotion("right", right, maxStillFrames: 1);
                shot.WatchMotion("local", new PixelRect(9, 5, 1, 1));
                shot.WatchMotion("both", pair);
                shot.AdvanceFrames(1);
                outside.Background = Brushes.Red;
                shot.AdvanceFrames(1);
                left.Background = Brushes.White;
                return shot.CutAtFrame(4);
            });

            using var image = SKBitmap.Decode(Path.Combine(path, "frame-000000.png"));
            var plan = await ReviewPlan.LoadAsync(Path.Combine(path, "take.reel.json"));
            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(path, "take.reel.json")));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(take.SourceOrigin, Is.EqualTo(new PixelPoint(16, 12)));
                Assert.That(json.RootElement.GetProperty("SourceOrigin").GetProperty("X").GetInt32(), Is.EqualTo(16));
                Assert.That(plan.Size, Is.EqualTo(new PixelSize(84, 44)));
                Assert.That((image.Width, image.Height), Is.EqualTo((84, 44)));
                Assert.That(image.GetPixel(9, 5), Is.EqualTo(SKColors.Red));
                Assert.That(image.GetPixel(14, 10), Is.EqualTo(SKColors.Blue));
                Assert.That(image.GetPixel(40, 14), Is.EqualTo(SKColors.Black));
                Assert.That(image.GetPixel(60, 24), Is.EqualTo(SKColors.Lime));
                Assert.That(take.Frames[1].Changed, Is.False);
                Assert.That(Bounds(take.Regions[0]), Is.EqualTo(new PixelRect(8, 4, 24, 16)));
                Assert.That(Bounds(take.Regions[1]), Is.EqualTo(new PixelRect(56, 20, 16, 16)));
                Assert.That(Bounds(take.Regions[3]), Is.EqualTo(new PixelRect(plan.Size)));
                Assert.That(take.Regions[0].ChangedFrames, Is.EqualTo([2]));
                Assert.That(take.Regions[2].ChangedFrames, Is.EqualTo([2]));
                Assert.That(plan.Review.Findings.Single().Region, Is.EqualTo("right"));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task RecordAsync_WhenControlMoves_KeepsFramingFixedAndMeasuresLaterWatchesAtTheirCue()
    {
        var canvas = new Canvas { Background = Brushes.Black };
        var tile = Add(canvas, 8, 4, 16, 8, Brushes.Red);
        var window = CreateWindow(canvas);
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var path = NextPath();
            var region = CaptureRegion.FromControl(tile);
            var take = await recorder.RecordAsync(PngSequence.ToDirectory(path), 30, region: region, play: shot =>
            {
                shot.WatchMotion("original", tile);
                shot.AdvanceFrames(1);
                Canvas.SetLeft(tile, 16);
                shot.ExpectMotion("overlap", tile);
                shot.AdvanceFrames(1);
                Canvas.SetLeft(tile, 48);
                Assert.Throws<ArgumentOutOfRangeException>(() => shot.WatchMotion("outside", tile));
                return shot.CutAtFrame(3);
            });

            using var last = SKBitmap.Decode(Path.Combine(path, "frame-000002.png"));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(take.SourceOrigin, Is.EqualTo(new PixelPoint(8, 4)));
                Assert.That((take.Width, take.Height), Is.EqualTo((16, 8)));
                Assert.That(Bounds(take.Regions[0]), Is.EqualTo(new PixelRect(0, 0, 16, 8)));
                Assert.That(Bounds(take.Regions[1]), Is.EqualTo(new PixelRect(8, 0, 8, 8)));
                Assert.That(take.Regions[0].ChangedFrames, Is.EqualTo([1, 2]));
                Assert.That(take.Regions[1].ChangedFrames, Is.EqualTo([2]));
                Assert.That(last.GetPixel(12, 4), Is.EqualTo(SKColors.Black));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task RecordAsync_WhenUsingCustomBounds_ResolvesOncePerTakeAndClipsBeforeRoundingOut()
    {
        var canvas = new Canvas { Background = Brushes.Black };
        var window = CreateWindow(canvas);
        using var recorder = WindowRecorder.Attach(window);
        var calls = 0;
        var framing = CaptureRegion.Create(w =>
        {
            calls++;
            return new Rect(w.ClientSize.Width - 9, 3, 20, 10);
        });
        try
        {
            window.Show();
            window.SetRenderScaling(1.25);
            var take = await recorder.RecordAsync(PngSequence.ToDirectory(NextPath()), 30, framing, shot =>
            {
                var added = Add(canvas, 88, 4, 4, 4, Brushes.Blue);
                shot.WatchMotion("new", added);
                return shot.CutAfterFrames(3);
            });
            var full = await recorder.RecordAsync(PngSequence.ToDirectory(NextPath()), 30, shot => shot.CutAtFrame(1));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(take.SourceOrigin, Is.EqualTo(new PixelPoint(108, 3)));
                Assert.That((take.Width, take.Height), Is.EqualTo((12, 14)));
                Assert.That(Bounds(take.Regions.Single()), Is.EqualTo(new PixelRect(2, 2, 5, 5)));
                Assert.That(full.SourceOrigin, Is.EqualTo(default(PixelPoint)));
                Assert.That((full.Width, full.Height), Is.EqualTo((120, 80)));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task RecordAsync_WhenUsingCallerDefinedRegions_MapsPaddedAndUnpaddedMotionToTheCrop()
    {
        var canvas = new Canvas { Background = Brushes.Black };
        var edge = Add(canvas, 42, 30, 2, 2, Brushes.Red);
        var center = Add(canvas, 48, 30, 2, 2, Brushes.Red);
        var window = CreateWindow(canvas);
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            window.SetRenderScaling(2);
            var inner = new CenterSquare(8);
            var padded = inner.WithPadding(new Thickness(2, 1, 4, 3));
            var take = await recorder.RecordAsync(PngSequence.ToDirectory(NextPath()), 30, new CenterSquare(16), shot =>
            {
                shot.ExpectMotion("inner", inner);
                shot.WatchMotion("padded", padded);
                shot.AdvanceFrames(1);
                edge.Background = Brushes.Blue;
                shot.AdvanceFrames(1);
                center.Background = Brushes.Blue;
                return shot.CutAtFrame(3);
            });

            using (Assert.EnterMultipleScope())
            {
                Assert.That(take.SourceOrigin, Is.EqualTo(new PixelPoint(80, 48)));
                Assert.That((take.Width, take.Height), Is.EqualTo((32, 32)));
                Assert.That(Bounds(take.Regions[0]), Is.EqualTo(new PixelRect(8, 8, 16, 16)));
                Assert.That(Bounds(take.Regions[1]), Is.EqualTo(new PixelRect(4, 6, 28, 24)));
                Assert.That(take.Regions[0].ChangedFrames, Is.EqualTo([2]));
                Assert.That(take.Regions[1].ChangedFrames, Is.EqualTo([1, 2]));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Resolve_WhenTargetIsNested_UsesAllTransformedCornersAndClipsPadding()
    {
        var group = new Canvas { Width = 40, Height = 24, RenderTransform = new TranslateTransform(4, 2) };
        var canvas = new Canvas { Children = { group } };
        Canvas.SetLeft(group, 8);
        Canvas.SetTop(group, 4);
        var tile = Add(group, 2, 4, 8, 6, Brushes.Red);
        tile.RenderTransform = new ScaleTransform(2, 2);
        var window = CreateWindow(canvas);
        try
        {
            window.Show();
            var region = CaptureRegion.FromControl(tile, padding: 3);
            Assert.That(region.Resolve(window), Is.EqualTo(new PixelRect(7, 4, 22, 18)));
            Assert.That(region.WithPadding(12).Resolve(window), Is.EqualTo(new PixelRect(0, 0, 38, 31)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task RecordAsync_WhenTargetIsInvalid_RejectsItBeforePlaybackAndAllowsRetry()
    {
        var canvas = new Canvas();
        var tile = Add(canvas, 8, 4, 16, 8, Brushes.Red);
        var window = CreateWindow(canvas);
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var invalid = CaptureRegion.FromControls(tile, new Border());
            var path = NextPath();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                recorder.RecordAsync(PngSequence.ToDirectory(path), 30, invalid, _ => throw new AssertionException("Ran script.")));
            Assert.That(Directory.Exists(path), Is.False);
            Assert.Throws<ArgumentException>(() => CaptureRegion.FromControls());
            Assert.Throws<ArgumentOutOfRangeException>(() => CaptureRegion.FromControl(tile, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => CaptureRegion.FromRect(default));
            var empty = new CenterSquare(0);
            Assert.Throws<ArgumentOutOfRangeException>(() => empty.Resolve(window));
            Assert.Throws<ArgumentOutOfRangeException>(() => empty.WithPadding(2).Resolve(window));
            Assert.Throws<InvalidOperationException>(() => CaptureRegion.FromRect(new Rect(120, 0, 2, 2)).Resolve(window));

            var retry = await recorder.RecordAsync(PngSequence.ToDirectory(path), 30, CaptureRegion.FromControl(tile),
                shot => shot.CutAtFrame(1));
            Assert.That(retry.Width, Is.EqualTo(16));
        }
        finally
        {
            window.Close();
        }
    }

    private static Window CreateWindow(Canvas canvas) =>
        new() { Width = 96, Height = 64, Content = canvas, WindowDecorations = WindowDecorations.None };

    private static Border Add(Canvas canvas, double x, double y, double width, double height, IBrush brush)
    {
        var tile = new Border { Width = width, Height = height, Background = brush };
        Canvas.SetLeft(tile, x);
        Canvas.SetTop(tile, y);
        canvas.Children.Add(tile);
        return tile;
    }

    private static PixelRect Bounds(MotionReport report) => new(report.X, report.Y, report.Width, report.Height);

    private static string NextPath() => Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"region-{Guid.NewGuid():N}");

    private sealed class CenterSquare(double size) : ICaptureRegion
    {
        public Rect GetBounds(Window window)
        {
            var client = window.ClientSize;
            return new Rect((client.Width - size) / 2, (client.Height - size) / 2, size, size);
        }
    }
}
