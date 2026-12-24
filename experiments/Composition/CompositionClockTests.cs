using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Reel.Avalonia.Capture;
using Reel.Avalonia.Experiments.Baselines;
using Reel.Avalonia.Timing;

namespace Reel.Avalonia.Experiments.Composition;

/// <summary>
/// Compare two independent animations in one framebuffer. The top row grows via
/// layout; only the server's Offset animation can move the bottom row.
/// </summary>
[Explicit("Timing experiment")]
public sealed class CompositionClockTests
{
    [AvaloniaTest]
    public Task Step_WhenUiStalls_KeepsLayoutAndServerMotionOnTheSameFrame() => RunPairedShotAsync(false);

    [AvaloniaTest]
    public Task Step_WhenLayoutRoundsUp_DistinguishesPixelSnappingFromClockDrift() => RunPairedShotAsync(true);

    private static async Task RunPairedShotAsync(bool useLayoutRounding)
    {
        using var shot = new Shot();
        shot.Tile.UseLayoutRounding = useLayoutRounding;
        var compositor = shot.Show();
        using var clock = new ManualCompositionClock(compositor);
        var pulse = LocalAnimationClock.Attach(shot.Tile);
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
        var run = animation.RunAsync(shot.Tile);
        shot.StartMotion(compositor);
        // Keep reporting synchronous: an extra dispatcher turn could change which draw is sampled.
        // ReSharper disable MethodHasAsyncOverload
        TestContext.Out.WriteLine($"Avalonia {typeof(Window).Assembly.GetName().Version}; Stopwatch Hz: {Stopwatch.Frequency}");
        TestContext.Out.WriteLine("index,requestedTicks,compositionTicks,captureTimestamp,widthPx,offsetPx,logicalWidth");
        var snapped = 0;
        for (var i = 0; i <= 60; i++)
        {
            var position = FrameTime(i);
            clock.AdvanceTo(position);
            pulse(position);
            var sample = shot.Draw();
            var width = shot.Tile.Width;
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{i},{position.Ticks},{(sample.Time - clock.Origin).Ticks},{sample.Timestamp},{sample.Width},{sample.Offset},{width:F6}"));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(sample.Time - clock.Origin, Is.EqualTo(position).Within(TimeSpan.FromTicks(1)));
                Assert.That(sample.Offset, Is.EqualTo(i), $"Server offset at step {i}");
                // Layoutable rounds sizes up by default: 9.000002 DIPs becomes 10 px at 1x.
                // The two supported hosts interpolate local time at tick or millisecond precision.
                Assert.That(width, Is.EqualTo(i + 8).Within(0.061), $"Logical width at step {i}");
                var expected = useLayoutRounding ? (int)Math.Ceiling(width) : i + 8;
                Assert.That(sample.Width, Is.EqualTo(expected), $"Layout width at step {i}");
            }
            if (sample.Width != i + 8)
            {
                snapped++;
            }

            if (i != 15)
            {
                continue;
            }

            // Inject a stall, then demand fresh pixels without advancing either clock.
            Thread.Sleep(100);
            for (var repeat = 0; repeat < 3; repeat++)
            {
                var held = shot.Draw();
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(held, Is.EqualTo(sample with { Timestamp = held.Timestamp }));
                    Assert.That(held.Timestamp, Is.GreaterThan(sample.Timestamp));
                }
                var wallTime = Stopwatch.GetElapsedTime(sample.Timestamp, held.Timestamp);
                TestContext.Out.WriteLine($"Frozen: wall +{wallTime.TotalMilliseconds:F3} ms, composition +0 ticks, x={held.Offset}");
            }
        }

        await run.WaitAsync(TimeSpan.FromSeconds(2));
        TestContext.Out.WriteLine($"Rounding={useLayoutRounding}; layout edges off ideal grid: {snapped}/61");
        // ReSharper restore MethodHasAsyncOverload
    }

    [AvaloniaTest]
    public void Step_WhenOnlyAnOrdinaryVisualMoves_RendersWithoutAnInvalidationProbe()
    {
        using var shot = new Shot();
        shot.Tile.VerticalAlignment = VerticalAlignment.Bottom;
        using var clock = new ManualCompositionClock(shot.Show());
        var visual = ElementComposition.GetElementVisual(shot.Tile);
        Assert.That(visual, Is.Not.Null);
        AnimateOffset(visual);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.That(shot.Latest.Offset, Is.Zero);

        // After the initial commit there are no UI updates, custom visuals or layout calls.
        for (var i = 1; i <= 60; i++)
        {
            var position = FrameTime(i);
            clock.AdvanceTo(position);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(shot.Latest.Time - clock.Origin, Is.EqualTo(position).Within(TimeSpan.FromTicks(1)));
                Assert.That(shot.Latest.Offset, Is.EqualTo(i));
            }
        }

        clock.AdvanceTo(FrameTime(61));
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var finished = shot.Latest;
        clock.AdvanceTo(FrameTime(120));
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(5);
        Assert.That(shot.Latest, Is.EqualTo(finished), "Idle ticks should not produce extra captures.");
    }

    [AvaloniaTest]
    public void Step_WhenAnotherWindowStartsLater_SharesTimeButNotAnimationOrigins()
    {
        using var first = new Shot();
        using var second = new Shot();
        var compositor = first.Show();
        var other = second.Show();
        Assert.That(other, Is.SameAs(compositor));
        using var clock = new ManualCompositionClock(compositor);
        Assert.Throws<InvalidOperationException>(() =>
        {
            using var nested = new ManualCompositionClock(other);
        });

        first.StartMotion(compositor);
        Assert.That(first.Draw().Offset, Is.Zero);
        clock.AdvanceTo(TimeSpan.FromMilliseconds(250));
        Assert.That(first.Draw().Offset, Is.EqualTo(15));
        second.StartMotion(other);
        for (var step = 1; step <= 5; step++)
        {
            var time = TimeSpan.FromMilliseconds(250 * step);
            clock.AdvanceTo(time);
            var b = second.Draw();
            var a = first.Latest;
            TestContext.Out.WriteLine($"{time.TotalMilliseconds} ms: A={a.Offset} px, B={b.Offset} px");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(a.Time, Is.EqualTo(b.Time));
                Assert.That(b.Time - clock.Origin, Is.EqualTo(time).Within(TimeSpan.FromTicks(1)));
                Assert.That(a.Offset, Is.EqualTo(Math.Min(60, step * 15)));
                Assert.That(b.Offset, Is.EqualTo((step - 1) * 15));
            }
        }
    }

    [AvaloniaTest]
    public void Dispose_WhenShotThrows_ResumesFromTheLastSampleWithoutRewinding()
    {
        using var shot = new Shot();
        var compositor = shot.Show();
        // Both Assert.Throws calls execute inline: the shot outlives the outer call and the clock the inner one.
        // ReSharper disable AccessToDisposedClosure
        Assert.Throws<OperationCanceledException>(() =>
        {
            using var clock = new ManualCompositionClock(compositor);
            shot.StartMotion(compositor);
            Assert.That(shot.Draw().Offset, Is.Zero);
            clock.AdvanceTo(TimeSpan.FromMilliseconds(500));
            Assert.That(shot.Draw().Offset, Is.EqualTo(30));
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceTo(TimeSpan.Zero));
            throw new OperationCanceledException();
        });
        // ReSharper restore AccessToDisposedClosure

        var before = shot.Latest;
        var resumed = shot.Draw();
        Assert.That(resumed.Time, Is.GreaterThan(before.Time));
        var start = Stopwatch.GetTimestamp();
        while (resumed.Offset == before.Offset && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1))
        {
            resumed = shot.Draw();
        }

        TestContext.Out.WriteLine($"Resumed: x={before.Offset} → {resumed.Offset} px after {(resumed.Time - before.Time).TotalMilliseconds:F3} ms");
        Assert.That(resumed.Offset, Is.GreaterThan(before.Offset));
        using var next = new ManualCompositionClock(compositor);
        Assert.That(next.Origin, Is.GreaterThanOrEqualTo(resumed.Time));
    }

    private static TimeSpan FrameTime(int index) => TimeSpan.FromTicks((index * TimeSpan.TicksPerSecond + 30) / 60);

    private static void AnimateOffset(CompositionVisual visual)
    {
        var offset = visual.Compositor.CreateVector3KeyFrameAnimation();
        offset.Duration = TimeSpan.FromSeconds(1);
        // Offset on a layout-owned visual already includes the tile's position.
        offset.InsertKeyFrame(1f, new System.Numerics.Vector3(60, (float)visual.Offset.Y, (float)visual.Offset.Z), new LinearEasing());
        visual.StartAnimation(nameof(CompositionVisual.Offset), offset);
    }

    private readonly record struct Sample(TimeSpan Time, long Timestamp, int Width, int Offset);

    private sealed class Shot : IDisposable
    {
        public Border Tile { get; } = new()
        {
            Background = Brushes.White, Width = 8, Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };

        public Sample Latest { get; private set; }

        private readonly Border _stage = new() { Background = Brushes.Black };
        private readonly Window _window = new() { Width = 80, Height = 32, WindowDecorations = WindowDecorations.None };
        private readonly Bar _bar = new();
        private readonly HeadlessFrameSource _source;
        private int _captures;

        public Shot()
        {
            _stage.Child = Tile;
            _window.Content = _stage;
            _source = new HeadlessFrameSource(_window, Capture);
        }

        public Compositor Show()
        {
            _window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var root = ElementComposition.GetElementVisual(_stage);
            Assert.That(root, Is.Not.Null);
            return root.Compositor;
        }

        public void StartMotion(Compositor compositor)
        {
            var visual = compositor.CreateCustomVisual(_bar);
            visual.Size = new Vector(8, 32);
            ElementComposition.SetElementChildVisual(_stage, visual);
            AnimateOffset(visual);
        }

        public Sample Draw()
        {
            var previous = _captures;
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(_captures, Is.GreaterThan(previous), "Expected a fresh framebuffer unlock.");
                Assert.That(Latest.Time, Is.EqualTo(_bar.Now), "Frame source and custom visual disagree.");
            }
            return Latest;
        }

        public void Dispose()
        {
            _window.Close();
            _source.Dispose();
        }

        private void Capture(RenderedFrame frame)
        {
            // Green is byte 1 in BGRA and RGBA. Threshold the edges at half coverage.
            var width = 0;
            var offset = -1;
            for (var x = 0; x < frame.Size.Width; x++)
            {
                if (frame.Pixels[8 * frame.RowBytes + 4 * x + 1] >= 128)
                {
                    width++;
                }

                if (offset < 0 && frame.Pixels[24 * frame.RowBytes + 4 * x + 1] >= 128)
                {
                    offset = x;
                }
            }

            Latest = new Sample(frame.CompositionTime, frame.CaptureTimestamp, width, offset);
            _captures++;
        }
    }

    private sealed class Bar : CompositionCustomVisualHandler
    {
        public TimeSpan Now { get; private set; }

        public override void OnAnimationFrameUpdate() => Invalidate();

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            Now = CompositionNow;
            // The bar never moves in local coordinates, even on forced redraws.
            drawingContext.FillRectangle(Brushes.White, new Rect(0, 16, 8, 16));
            RegisterForNextAnimationFrameUpdate();
        }
    }
}
