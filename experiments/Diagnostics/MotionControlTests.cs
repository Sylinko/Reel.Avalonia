using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Reel.Avalonia.Experiments.Diagnostics;

/// <summary>
/// Compare the public recorder's reports to two independent green channels in its actual output.
/// The injected delays are wall time only. No test assumes the machine is otherwise fast or idle.
/// </summary>
[Explicit("Fixed-step motion and pacing controls")]
public sealed class MotionControlTests
{
    private const int Fps = 60;
    private const int ActiveFrames = 12;
    private const int RestFrames = 5;
    private const int BlockedFrame = 7;
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(4d / Fps);

    [AvaloniaTest]
    public async Task Record_WhenLeftStopsWhileRightMoves_ReportsOnlyTheOverBudgetInterval()
    {
        var take = await RecordAsync(Control.LeftPause);
        var left = take.Regions.Single(r => r.Name == "left");
        var pause = left.Pauses.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(left.ChangedFrames, Is.EqualTo([1, 2, 7, 8, 11]));
            // [9, 11) is exactly the two-frame allowance. Only [3, 7) exceeds it.
            Assert.That(pause, Is.EqualTo(new MotionPause(3, 7, HeldFrames: 0, OutsideChanges: 4)));
            Assert.That(pause.FrameCount, Is.EqualTo(4));
            Assert.That(take.Review.Status, Is.EqualTo(ReviewStatus.NeedsReview));
            Assert.That(take.Review.Findings.Single(), Is.EqualTo(new ReviewFinding(FindingKind.LongPause, "left", 3, 7, 4, 2)));
        }
    }

    [AvaloniaTest]
    public async Task Record_WhenScriptBlocks_ReportsASlowStepWithoutStoppingMotion()
    {
        var take = await RecordAsync(Control.BlockScript);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Indices(take.SlowSteps), Does.Contain(BlockedFrame));
            Assert.That(take.Regions.SelectMany(r => r.Pauses), Is.Empty);
            Assert.That(take.Review.Status, Is.EqualTo(ReviewStatus.Passed));
        }
    }

    [AvaloniaTest]
    public async Task Record_WhenWriterLags_ReportsBackpressureWithoutStoppingMotion()
    {
        var take = await RecordAsync(Control.DelayWriter);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(take.WriterWaits, Is.Not.Empty);
            Assert.That(take.Regions.SelectMany(r => r.Pauses), Is.Empty);
            Assert.That(take.Review.Status, Is.EqualTo(ReviewStatus.Passed));
        }
    }

    private static async Task<Take> RecordAsync(Control control)
    {
        var left = new Border { Background = Brushes.Black, Width = 32, HorizontalAlignment = HorizontalAlignment.Left };
        var right = new Border { Background = Brushes.Black, Width = 32, HorizontalAlignment = HorizontalAlignment.Right };
        var window = new Window
        {
            Width = 64,
            Height = 32,
            WindowDecorations = WindowDecorations.None,
            Content = new Grid { Children = { left, right } }
        };
        var output = new PixelLog(control == Control.DelayWriter);
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var take = await recorder.RecordAsync(output, Fps, shot =>
            {
                shot.WatchMotion("left", new PixelRect(0, 0, 32, 32), maxStillFrames: 2);
                shot.WatchMotion("right", new PixelRect(32, 0, 32, 32), maxStillFrames: 0);
                shot.AdvanceFrames(1);
                for (var i = 1; i < ActiveFrames; i++)
                {
                    if (control == Control.BlockScript && i == BlockedFrame)
                    {
                        // Inject four nominal frame periods of synchronous UI work, not an animation delay.
                        Thread.Sleep(Hold);
                    }

                    var color = new ImmutableSolidColorBrush(Color.FromRgb(0, (byte)i, 0));
                    if (control != Control.LeftPause || i is 1 or 2 or 7 or 8 or 11)
                    {
                        left.Background = color;
                    }
                    right.Background = color;
                    shot.AdvanceFrames(1);
                }
                shot.StopWatching("left");
                shot.StopWatching("right");
                shot.WatchMotion("rest", new PixelRect(0, 0, 64, 32));
                return shot.CutAfterFrames(RestFrames);
            });

            var moving = Enumerable.Range(0, ActiveFrames).Concat(Enumerable.Repeat(11, RestFrames)).ToArray();
            var expectedLeft = control == Control.LeftPause
                ? [0, 1, 2, 2, 2, 2, 2, 7, 8, 8, 8, 11, 11, 11, 11, 11, 11]
                : moving;
            var rightTrack = take.Regions.Single(r => r.Name == "right");
            var rest = take.Regions.Single(r => r.Name == "rest");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(output.Left, Is.EqualTo(expectedLeft));
                Assert.That(output.Right, Is.EqualTo(moving));
                Assert.That(take.FrameCount, Is.EqualTo(ActiveFrames + RestFrames));
                Assert.That(take.DroppedFrames, Is.Zero);
                Assert.That(take.HeldFrames, Is.Positive);
                Assert.That(take.TailFrames, Is.EqualTo(RestFrames));
                Assert.That(rightTrack.ChangedFrames, Is.EqualTo(Enumerable.Range(1, ActiveFrames - 1)));
                Assert.That(rightTrack.EndFrame, Is.EqualTo(ActiveFrames));
                Assert.That(rightTrack.Pauses, Is.Empty);
                Assert.That(rest.LastChangedFrame, Is.Null);
                Assert.That(rest.TailFrames, Is.EqualTo(RestFrames));
                Assert.That(rest.Pauses, Is.Empty);

                // Compare the two report tracks independently with their raw wall-clock measurements.
                var slow = take.Frames.Where(f => f.StepTicks * Fps >= TimeSpan.TicksPerSecond).Select(f => f.Index);
                var waiting = take.Frames.Where(f => f.WriterWaitTicks * Fps >= TimeSpan.TicksPerSecond).Select(f => f.Index);
                Assert.That(Indices(take.SlowSteps), Is.EqualTo(slow));
                Assert.That(Indices(take.WriterWaits), Is.EqualTo(waiting));
            }

            await TestContext.Out.WriteLineAsync(
                $"{control}: slow steps {Summary(take.SlowSteps)}, writer waits {Summary(take.WriterWaits)}, " +
                $"left pauses [{string.Join(", ", take.Regions.Single(r => r.Name == "left").Pauses)}], " +
                $"tail {take.TailFrames}, held {take.HeldFrames}, dropped {take.DroppedFrames}");
            return take;
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<int> Indices(IEnumerable<TimingInterval> intervals) =>
        intervals.SelectMany(i => Enumerable.Range(i.StartFrame, i.EndFrame - i.StartFrame));

    private static string Summary(IEnumerable<TimingInterval> intervals) =>
        string.Join(", ", intervals
            .Select(s => $"[{s.StartFrame}, {s.EndFrame}) peak {s.PeakMs:F2} ms at {s.PeakFrame}")
            .DefaultIfEmpty("none"));

    private enum Control { LeftPause, BlockScript, DelayWriter }

    private sealed class PixelLog(bool delayWriter) : IFrameOutput
    {
        public string? ReportPath => null;
        public List<int> Left { get; } = [];
        public List<int> Right { get; } = [];

        public async ValueTask WriteAsync(VideoFrame frame, CancellationToken cancellationToken)
        {
            // A deliberately slow sink fills the bounded queue. Read after the delay to exercise buffer lifetime.
            if (delayWriter && frame.Index < 6)
            {
                await Task.Delay(Hold, cancellationToken);
            }
            var row = frame.Pixels.Span[(16 * frame.Size.Width * 4)..];
            Left.Add(row[16 * 4 + 1]);
            Right.Add(row[48 * 4 + 1]);
        }

        public ValueTask CompleteAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
