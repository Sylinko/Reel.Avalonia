using System.Diagnostics;
using System.Numerics;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Headless.NUnit;
using Avalonia.Layout;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Reel.Avalonia.Timing;

namespace Reel.Avalonia.Experiments.Composition;

/// <summary>
/// Exercises the application's default animation clock, without overriding any control's Clock.
/// </summary>
[Explicit("Timing experiment")]
public sealed class MediaClockTests
{
    [AvaloniaTest]
    public void RequestAnimationFrame_WhenMediaTimeIsHeld_RepeatsTheTimestampAndResumesOnDisposal()
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        var position = TimeSpan.FromMilliseconds(250);
        TimeSpan held;
        using (var media = new ManualMediaClock(compositor))
        {
            Assert.Throws<InvalidOperationException>(() =>
            {
                using var nested = new ManualMediaClock(compositor);
            });

            Assert.That(shot.Pulse(), Is.EqualTo(media.Origin));
            media.AdvanceTo(position);
            held = shot.Pulse();
            Assert.That(held - media.Origin, Is.EqualTo(position).Within(TimeSpan.FromTicks(1)));
            // Assert.Throws invokes the callback synchronously inside the media clock's lifetime.
            // ReSharper disable once AccessToDisposedClosure
            Assert.Throws<ArgumentOutOfRangeException>(() => media.AdvanceTo(TimeSpan.Zero));
            Assert.That(shot.Pulse(), Is.EqualTo(held));
        }

        Assert.That(shot.Pulse(), Is.GreaterThan(held));
    }

    [AvaloniaTest]
    public async Task AdvanceTo_WhenGlobalAndServerClocksDiverge_TracksEachInItsOwnPixelRow()
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        using var media = new ManualMediaClock(compositor);
        using var server = new ManualCompositionClock(compositor);
        var animation = new Animation
        {
            Duration = TimeSpan.FromSeconds(1),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Layoutable.WidthProperty, 8d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Layoutable.WidthProperty, 68d) } }
            }
        };
        var run = animation.RunAsync(shot.Top);
        var visual = ElementComposition.GetElementVisual(shot.Bottom);
        Assert.That(visual, Is.Not.Null);
        var offset = compositor.CreateVector3KeyFrameAnimation();
        offset.Duration = TimeSpan.FromSeconds(1);
        offset.InsertKeyFrame(1f, new Vector3(60, 16, 0), new LinearEasing());
        visual.StartAnimation(nameof(CompositionVisual.Offset), offset);

        // Yielding between samples would allow the live dispatcher to advance independently.
        // ReSharper disable MethodHasAsyncOverload
        // Initially run both, then move one clock at a time, then finish in sync.
        TestContext.Out.WriteLine("rafMs,compositionMs,widthPx,offsetPx");
        foreach (var (uiMs, serverMs) in new[] { (0, 0), (250, 250), (500, 250), (500, 500), (750, 750), (1000, 1000) })
        {
            var uiTime = TimeSpan.FromMilliseconds(uiMs);
            var serverTime = TimeSpan.FromMilliseconds(serverMs);
            media.AdvanceTo(uiTime);
            server.AdvanceTo(serverTime);
            var callback = shot.Pulse() - media.Origin;
            var sample = shot.Latest;
            var composition = sample.Time - server.Origin;
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{callback.TotalMilliseconds},{composition.TotalMilliseconds},{sample.Width},{sample.Offset}"));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(callback, Is.EqualTo(uiTime).Within(TimeSpan.FromTicks(1)));
                Assert.That(composition, Is.EqualTo(serverTime).Within(TimeSpan.FromTicks(1)));
                Assert.That(shot.Top.Width, Is.EqualTo(8 + uiMs * 60 / 1000));
                Assert.That(sample.Width, Is.EqualTo(shot.Top.Width));
                Assert.That(sample.Offset, Is.EqualTo(serverMs * 60 / 1000));
            }
        }

        // ReSharper restore MethodHasAsyncOverload
        await run.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [AvaloniaTest]
    public async Task Tick_WhenBothAnimationClocksAreFrozen_DispatcherTimerStillChangesPixels()
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        using var media = new ManualMediaClock(compositor);
        using var server = new ManualCompositionClock(compositor);
        shot.Top.Width = 16;
        var held = shot.Pulse();
        var before = shot.Latest;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(before.Width, Is.EqualTo(16));
            Assert.That(before.Time, Is.EqualTo(server.Origin));
        }

        // Wait for the real dispatcher event. Its callback changes ordinary layout while
        // animation time stays still, as a stream of incoming text would.
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = Stopwatch.GetTimestamp();
        var tile = shot.Top;
        using var timer = DispatcherTimer.RunOnce(() =>
        {
            tile.Width = 32;
            fired.SetResult();
        }, TimeSpan.FromMilliseconds(50));
        await fired.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.That(shot.Pulse(), Is.EqualTo(held));
        var after = shot.Latest;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(after.Time, Is.EqualTo(before.Time));
            Assert.That(after.Timestamp, Is.GreaterThan(before.Timestamp));
            Assert.That(after.Width, Is.EqualTo(32));
        }
        var wall = Stopwatch.GetElapsedTime(start, after.Timestamp);
        // Restore both shared clocks before any further asynchronous suspension.
        // ReSharper disable once MethodHasAsyncOverload
        TestContext.Out.WriteLine($"Timer → redraw in {wall.TotalMilliseconds:F3} ms; frozen clocks, width {before.Width} → {after.Width} px");
    }
}
