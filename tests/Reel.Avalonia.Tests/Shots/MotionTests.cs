using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;

namespace Reel.Avalonia.Tests.Shots;

public sealed class MotionTests
{
    [AvaloniaTest]
    public async Task WatchMotion_WhenChangesCrossCues_ReportsOnlyOverBudgetRunsWithinEachWindow()
    {
        var left = new Border { Background = Brushes.Black };
        var right = new Border { Background = Brushes.Black };
        Grid.SetColumn(right, 1);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { left, right } };
        var window = new Window { Width = 32, Height = 16, Content = grid, WindowDecorations = WindowDecorations.None };
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var path = NextPath();
            var take = await recorder.RecordAsync(PngSequence.ToDirectory(path), 60, shot =>
            {
                shot.WatchMotion("all", new PixelRect(0, 0, 32, 16));
                shot.WatchMotion("edge", new PixelRect(31, 15, 1, 1), maxStillFrames: 0);
                shot.AdvanceToFrame(2);
                shot.WatchMotion("left", new PixelRect(0, 0, 16, 16), maxStillFrames: 1);
                left.Background = Brushes.Lime;
                shot.AdvanceToFrame(3);
                right.Background = Brushes.Blue;
                shot.AdvanceToFrame(4);
                right.InvalidateVisual(); // New capture, identical image.
                shot.AdvanceToFrame(5);
                left.Background = Brushes.Red;
                shot.AdvanceToFrame(7);
                shot.StopWatching("left");
                return shot.CutAtFrame(9);
            });

            var all = take.Regions[0];
            var edge = take.Regions[1];
            var region = take.Regions[2];
            var pause = region.Pauses.Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(take.TailFrames, Is.EqualTo(3));
                Assert.That(all.ChangedFrames, Is.EqualTo([2, 3, 5]));
                Assert.That(all.Pauses, Is.Empty);
                Assert.That(edge.ChangedFrames, Is.EqualTo([3]));
                Assert.That(edge.Pauses.Select(p => (p.StartFrame, p.EndFrame)), Is.EqualTo([(1, 3), (4, 9)]));
                Assert.That(region.StartFrame, Is.EqualTo(2));
                Assert.That(region.EndFrame, Is.EqualTo(7));
                Assert.That(region.ChangedFrames, Is.EqualTo([2, 5]));
                Assert.That(region.LastChangedFrame, Is.EqualTo(5));
                Assert.That(region.TailFrames, Is.EqualTo(1));
                Assert.That(pause, Is.EqualTo(new MotionPause(3, 5, 0, 1)));
                Assert.That(take.Frames[4].Held, Is.False);
                Assert.That(take.Frames[4].Changed, Is.False);
            }

            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(path, "take.reel.json")));
            var saved = json.RootElement.GetProperty("Regions")[2];
            using (Assert.EnterMultipleScope())
            {
                Assert.That(saved.GetProperty("Name").GetString(), Is.EqualTo("left"));
                Assert.That(saved.GetProperty("Width").GetInt32(), Is.EqualTo(16));
                Assert.That(edge.X, Is.EqualTo(31));
                Assert.That(edge.Y, Is.EqualTo(15));
                Assert.That(edge.Height, Is.EqualTo(1));
                Assert.That(saved.GetProperty("Pauses")[0].GetProperty("FrameCount").GetInt32(), Is.EqualTo(2));
                Assert.That(json.RootElement.GetProperty("TailFrames").GetInt32(), Is.EqualTo(3));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task WatchMotion_WhenRegionIsInvalid_RejectsItAndIsolatesTheNextTake()
    {
        var window = new Window { Width = 32, Height = 16, WindowDecorations = WindowDecorations.None };
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var failedPath = NextPath();
            try
            {
                await recorder.RecordAsync(PngSequence.ToDirectory(failedPath), 60, shot =>
                {
                    shot.AdvanceFrames(1);
                    shot.WatchMotion("overflow", new PixelRect(1, 0, int.MaxValue, 1));
                    return shot.CutAfterFrames(1);
                });
                Assert.Fail("An invalid region was accepted.");
            }
            catch (ArgumentOutOfRangeException error)
            {
                Assert.That(error.ParamName, Is.EqualTo("region"));
            }
            Assert.That(Directory.Exists(failedPath), Is.False);

            var take = await recorder.RecordAsync(PngSequence.ToDirectory(NextPath()), 60, shot =>
            {
                var pixel = new PixelRect(0, 0, 1, 1);
                Assert.Throws<ArgumentOutOfRangeException>(() => shot.WatchMotion("negative", pixel, -1));
                Assert.Throws<ArgumentOutOfRangeException>(() => shot.WatchMotion("empty", default));
                shot.WatchMotion("only", pixel, maxStillFrames: 0);
                Assert.Throws<ArgumentException>(() => shot.WatchMotion("only", pixel));
                Assert.Throws<InvalidOperationException>(() => shot.StopWatching("only"));
                shot.AdvanceFrames(1);
                shot.StopWatching("only");
                Assert.Throws<InvalidOperationException>(() => shot.StopWatching("only"));
                return shot.CutAfterFrames(0);
            });

            var only = take.Regions.Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(take.Frames[0].Changed, Is.True);
                Assert.That(take.TailFrames, Is.Zero);
                Assert.That(only.LastChangedFrame, Is.Null);
                Assert.That(only.TailFrames, Is.Zero);
                Assert.That(only.Pauses, Is.Empty);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Analyze_WhenWallTimesStraddleAFramePeriod_SeparatesStepsFromWriterWaits()
    {
        // 60 fps: the first whole tick at or beyond a frame period is 166,667.
        var frames = new List<FrameSample>
        {
            new(0, 0, 0, false, true, 166666, 190000),
            new(1, 166667, 0, true, false, 166667, 0),
            new(2, 333333, 0, true, false, 200000, 166666),
            new(3, 500000, 0, true, false, 200000, 180000),
            new(4, 666667, 0, true, false, 0, 230000)
        };
        var take = new Take(60, 1, 1, 0, 0, [], [new FrameCapture(0, 0)], frames, []);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(take.SlowSteps.Single(), Is.EqualTo(new TimingInterval(1, 4, 2, 20, 56.6667)));
            Assert.That(take.WriterWaits, Is.EqualTo([new TimingInterval(0, 1, 0, 19, 19), new TimingInterval(3, 5, 4, 23, 41)]));
            Assert.That(take.TailFrames, Is.EqualTo(4));
            Assert.That(take.Regions, Is.Empty);
        }
    }

    private static string NextPath() => Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"motion-{Guid.NewGuid():N}");
}
