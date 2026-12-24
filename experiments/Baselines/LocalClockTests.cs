using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Reel.Avalonia.Experiments.Baselines;

/// <summary>
/// Drives a single control's animation clock without replacing the compositor or the dispatcher.
/// </summary>
[Explicit("Timing experiment")]
public sealed class LocalClockTests
{
    [AvaloniaTest]
    public async Task Pulse_WhenLocalTimeIsHeld_StopsWidthButNotCompositionTime()
    {
        var probe = new CompositionProbe();
        await AnimateAsync(1000, 88, shot =>
        {
            foreach (var (ms, expected) in new[] { (0, 8), (250, 28), (750, 68), (1000, 88) })
            {
                var pixels = shot.Step(TimeSpan.FromMilliseconds(ms));
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(shot.Width, Is.EqualTo(expected));
                    Assert.That(pixels, Is.EqualTo(expected));
                }
                TestContext.Out.WriteLine(
                    $"Step {ms} ms: Width={shot.Width}, white={pixels} px, CompositionNow={probe.Now.TotalMilliseconds:F3} ms");

                if (ms is 0 or 1000)
                {
                    continue;
                }

                // Keep the compositor drawing for 50 ms without issuing another local pulse.
                var composition = probe.Now;
                var draws = probe.Draws;
                var start = Stopwatch.GetTimestamp();
                do
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                } while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromMilliseconds(50));

                var elapsed = Stopwatch.GetElapsedTime(start);
                var held = shot.ReadPixels();
                TestContext.Out.WriteLine(
                    $"Hold {ms} ms: Width={shot.Width}, white={held} px, draws={probe.Draws - draws}, " +
                    $"composition Δ={(probe.Now - composition).TotalMilliseconds:F3} ms, wall Δ={elapsed.TotalMilliseconds:F3} ms");
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(probe.Now, Is.GreaterThan(composition));
                    Assert.That(shot.Width, Is.EqualTo(expected));
                    Assert.That(held, Is.EqualTo(pixels));
                }
            }
        }, probe);
    }

    [AvaloniaTest]
    public async Task Sample_WhenTheUiThreadStalls_OnlyFixedStepsPreserveEveryOutputPosition()
    {
        // A half-frame is 1/120 s. Measure Skia's actual edge at each position, including
        // the endpoint. Avalonia 12.2.2 interpolates at whole milliseconds; 12.0.0 uses ticks.
        var reference = new int[61];
        await AnimateAsync(500, 68, shot =>
        {
            for (var i = 0; i < reference.Length; i++)
            {
                reference[i] = shot.Step(LocalTime(i));
                Assert.That(reference[i], Is.EqualTo(8 + i).Within(1));
                if (i == 1)
                {
                    TestContext.Out.WriteLine(
                        $"At {LocalTime(i).TotalMilliseconds:F4} ms: Width={shot.Width:F5}, white={reference[i]} px");
                }
            }
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(reference[0], Is.EqualTo(8));
            Assert.That(reference[^1], Is.EqualTo(68));
        }

        await TestContext.Out.WriteLineAsync("mode,blocked,readbacks,elapsedMs,stallMs,maxLocalGapMs,wrongOf30,worstErrorPx");
        foreach (var shouldBlock in new[] { false, true })
        {
            await CompareAsync(new Pace("1x", 2, true), shouldBlock, reference);
            await CompareAsync(new Pace("0.5x", 1, true), shouldBlock, reference);
            await CompareAsync(new Pace("fixed", 2, false), shouldBlock, reference);
        }
    }

    private static TimeSpan LocalTime(int halfFrame)
    {
        return TimeSpan.FromTicks((long)Math.Round(halfFrame * TimeSpan.TicksPerSecond / 120d));
    }

    private static async Task CompareAsync(Pace pace, bool shouldBlock, int[] reference)
    {
        var samples = new List<(int HalfFrame, int Pixels)>();
        var stall = TimeSpan.Zero;
        var elapsed = TimeSpan.Zero;
        await AnimateAsync(500, 68, shot =>
        {
            var wall = Stopwatch.StartNew();
            var tick = 0;
            while (true)
            {
                var local = Math.Min(tick * pace.HalfFramesPerTick, 60);
                samples.Add((local, shot.Step(LocalTime(local))));
                if (local == 60)
                {
                    elapsed = wall.Elapsed;
                    break;
                }

                if (shouldBlock && stall == TimeSpan.Zero && local >= 24)
                {
                    // Inject a real UI stall after the first readback at or beyond 200 ms.
                    var start = wall.Elapsed;
                    Thread.Sleep(100);
                    stall = wall.Elapsed - start;
                }

                var nextTick = tick + 1;
                if (!pace.IsWallPaced)
                {
                    tick = nextTick;
                    continue;
                }

                // Skip missed 60 Hz wall deadlines rather than replaying them in a burst.
                SpinWait.SpinUntil(() => wall.Elapsed.TotalSeconds * 60 >= nextTick);
                tick = (int)(wall.Elapsed.TotalSeconds * 60);
            }
        });

        foreach (var (position, pixels) in samples)
        {
            Assert.That(pixels, Is.EqualTo(reference[position]), $"{pace.Name}, half-frame {position}");
        }

        // Hold the last available local sample at each 60 Hz output position in [0, 500 ms).
        // The final readback above checks the endpoint, not an extra output frame.
        var errors = Enumerable.Range(0, 30).Select(index =>
        {
            var held = samples.Last(sample => sample.HalfFrame <= 2 * index);
            return Math.Abs(held.Pixels - reference[2 * index]);
        }).ToArray();
        var maxGap = samples.Zip(samples.Skip(1), (a, b) => b.HalfFrame - a.HalfFrame).Max();
        var wrong = errors.Count(error => error != 0);
        await TestContext.Out.WriteLineAsync(FormattableString.Invariant(
            $"{pace.Name},{shouldBlock},{samples.Count},{elapsed.TotalMilliseconds:F3},{stall.TotalMilliseconds:F3},{LocalTime(maxGap).TotalMilliseconds:F3},{wrong},{errors.Max()}"));

        Assert.That(stall > TimeSpan.Zero, Is.EqualTo(shouldBlock));
        if (!pace.IsWallPaced)
        {
            Assert.That(wrong, Is.Zero);
        }
        else if (shouldBlock)
        {
            Assert.That(wrong, Is.Positive);
        }
    }

    private static async Task AnimateAsync(int durationMs, double endWidth, Action<Shot> measure, CompositionProbe? probe = null)
    {
        var tile = new Border { Width = 8, Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
        var stage = new Border { Child = tile, Background = Brushes.Black };
        var window = new Window { Width = 96, Height = 32, WindowDecorations = WindowDecorations.None, Content = stage };
        try
        {
            window.Show();
            Draw();
            if (probe is not null)
            {
                var root = ElementComposition.GetElementVisual(stage);
                Assert.That(root, Is.Not.Null);
                var visual = root.Compositor.CreateCustomVisual(probe);
                visual.Size = new Vector(96, 32);
                ElementComposition.SetElementChildVisual(stage, visual);
                Draw();
            }

            var shot = new Shot(window, tile, LocalAnimationClock.Attach(tile));
            var animation = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(durationMs),
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Layoutable.WidthProperty, 8d) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Layoutable.WidthProperty, endWidth) } }
                }
            };
            var run = animation.RunAsync(tile);
            measure(shot);
            await run.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            window.Close();
        }
    }

    private static void Draw()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private readonly record struct Pace(string Name, int HalfFramesPerTick, bool IsWallPaced);

    private sealed class Shot(Window window, Border tile, Action<TimeSpan> pulse)
    {
        public double Width => tile.Width;

        public int Step(TimeSpan local)
        {
            pulse(local);
            Draw();
            return ReadPixels();
        }

        public int ReadPixels()
        {
            using var frame = window.GetLastRenderedFrame();
            Assert.That(frame, Is.Not.Null);
            using var pixels = frame.Lock();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(pixels.Format.BitsPerPixel, Is.EqualTo(32));
                Assert.That(pixels.Size, Is.EqualTo(new PixelSize(96, 32)));
            }

            // Sample green (byte 1 for RGBA and BGRA) above the compositor strip.
            var row = pixels.Address + 8 * pixels.RowBytes;
            var white = 0;
            for (var x = 0; x < pixels.Size.Width; x++)
            {
                if (Marshal.ReadByte(row, 4 * x + 1) == 255)
                {
                    white++;
                }
            }
            return white;
        }
    }

    private sealed class CompositionProbe : CompositionCustomVisualHandler
    {
        public TimeSpan Now { get; private set; }
        public int Draws { get; private set; }

        public override void OnAnimationFrameUpdate() => Invalidate();

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            Now = CompositionNow;
            Draws++;
            drawingContext.FillRectangle(Brushes.Red, new Rect(0, 16, 96, 16));
            RegisterForNextAnimationFrameUpdate();
        }
    }
}
