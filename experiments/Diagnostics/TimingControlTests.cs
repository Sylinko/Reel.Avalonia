using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Reel.Avalonia.Capture;

namespace Reel.Avalonia.Experiments.Diagnostics;

/// <summary>
/// Controlled inputs, not a stall classifier. The default headless renderer shares the UI thread.
/// Composition ticks are TimeSpan ticks; all timestamps are Stopwatch ticks, not presentation times.
/// </summary>
[Explicit("Timing experiment")]
public sealed class TimingControlTests
{
    [AvaloniaTest]
    public Task Capture_WhenBothRegionsMove_TracksEachDraw() => ObserveAsync(Scenario.Moving);

    [AvaloniaTest]
    public Task Capture_WhenIdle_BracketsTheQuietInterval() => ObserveAsync(Scenario.Idle);

    [AvaloniaTest]
    public Task Capture_WhenUiIsBlocked_RecordsThePostedCallback() => ObserveAsync(Scenario.UiHold);

    [AvaloniaTest]
    public Task Capture_WhenWriterWaits_RetainsFirstAndLast() => ObserveAsync(Scenario.Backlog);

    [AvaloniaTest]
    public Task Capture_WhenLeftIsFrozen_TracksTheRightRegion() => ObserveAsync(Scenario.StillRegion);

    [AvaloniaTest]
    public Task Capture_WhenTicksAreForcedInABurst_RecordsSourceTime() => ObserveAsync(Scenario.Burst);

    [AvaloniaTest]
    public async Task Capture_WhenCopying1080pFrames_ReportsLoopAndDrainTimes()
    {
        // Reverse order in the second pair. The light writer samples two pixels, with no encoding.
        foreach (var isQueued in new[] { false, true, true, false })
        {
            var window = CreateWindow(1920, 1080);
            var signal = new Signal();
            var written = new List<Sample>();
            var queue = isQueued ? new FrameQueue(4, (frame, _) =>
            {
                written.Add(Sample.Read(frame));
                return ValueTask.CompletedTask;
            }) : null;
            try
            {
                long start;
                long end;
                long prefix;
                await using (queue)
                {
                    using var source = queue == null ? null : new HeadlessFrameSource(window, queue.Capture);
                    signal.Show(window, warmup: 40);
                    signal.DrawLimit = 180;
                    prefix = queue?.Counts.Received ?? 0;
                    start = Stopwatch.GetTimestamp();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(signal.DrawLimit);
                    end = Stopwatch.GetTimestamp();
                }

                var drainedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Assert.That(signal.DrawTicks, Has.Count.EqualTo(signal.DrawLimit));
                using var bitmap = window.GetLastRenderedFrame();
                Assert.That(bitmap, Is.Not.Null);
                using var buffer = bitmap.Lock();
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(buffer.Size, Is.EqualTo(new PixelSize(1920, 1080)));
                    Assert.That(buffer.Format.BitsPerPixel, Is.EqualTo(32));
                }
                var lastGreen = Marshal.ReadByte(buffer.Address, 1079 * buffer.RowBytes + 1919 * 4 + 1);
                Assert.That(lastGreen, Is.EqualTo(signal.DrawLimit));
                if (queue != null)
                {
                    var total = prefix + signal.DrawLimit;
                    Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(total, total, 0)));
                    var measured = written.Skip((int)prefix).ToArray();
                    using (Assert.EnterMultipleScope())
                    {
                        Assert.That(measured.Select(s => s.CompositionTicks), Is.EqualTo(signal.DrawTicks));
                        Assert.That(measured, Has.All.Matches<Sample>(s =>
                            s.LeftGreen == s.RightGreen && s.RightGreen == s.Number - prefix));
                    }
                }

                // Do not yield the UI thread while the last rendered frame is locked.
                // ReSharper disable once MethodHasAsyncOverload
                TestContext.Out.WriteLine(JsonSerializer.Serialize(new
                {
                    Scenario = "1080p",
                    Avalonia = typeof(Window).Assembly.GetName().Version,
                    IsQueued = isQueued,
                    Draws = signal.DrawTicks.Count,
                    LoopMs = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds,
                    ThroughDrainMs = drainedMs
                }));
            }
            finally
            {
                window.Close();
            }
        }
    }

    private static async Task ObserveAsync(Scenario scenario)
    {
        var window = CreateWindow(64, 32);
        var signal = new Signal();
        var captured = new List<Sample>();
        var written = new List<Sample>();
        var isBacklogged = scenario == Scenario.Backlog;
        using var started = new ManualResetEventSlim();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async ValueTask WriteAsync(BufferedFrame frame, CancellationToken token)
        {
            if (isBacklogged)
            {
                // The queue is drained and disposed before the outer event can be disposed.
                // ReSharper disable once AccessToDisposedClosure
                started.Set();
                await release.Task.WaitAsync(token);
            }

            written.Add(Sample.Read(frame));
        }

        var overflow = isBacklogged ? FrameOverflow.DropOldest : FrameOverflow.Fail;
        var queue = new FrameQueue(isBacklogged ? 2 : 96, WriteAsync, overflow);
        double postedUiDelayMs;
        await using (queue)
        {
            try
            {
                var isRecording = false;
                using var source = new HeadlessFrameSource(window, frame =>
                {
                    // The callback is installed before Show and must see the switch after warmup.
                    // ReSharper disable once AccessToModifiedClosure
                    if (!isRecording)
                    {
                        return;
                    }

                    captured.Add(Sample.Read(captured.Count + 1, frame.CompositionTime, frame.CaptureTimestamp,
                        frame.Size, frame.RowBytes, frame.Pixels));
                    queue.Capture(frame);
                });

                var visual = signal.Show(window, warmup: 4);
                signal.IsLeftFrozen = scenario == Scenario.StillRegion;
                signal.DrawLimit = scenario == Scenario.Idle ? 1 : int.MaxValue;
                isRecording = true;
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (isBacklogged)
                {
                    // Outside the framebuffer callback. Do not pump more ticks until slot one is active.
                    Assert.That(started.Wait(TimeSpan.FromSeconds(10)), Is.True);
                }

                postedUiDelayMs = Drive(scenario, visual);
            }
            finally
            {
                release.TrySetResult();
                window.Close();
            }
        }

        var minimum = scenario switch
        {
            Scenario.Burst => 61,
            Scenario.Idle or Scenario.UiHold => 2,
            _ => 7
        };
        Assert.That(captured, Has.Count.GreaterThanOrEqualTo(minimum));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(captured.Select(s => s.CompositionTicks), Is.EqualTo(signal.DrawTicks));
            Assert.That(captured.Select(s => s.CaptureTimestamp), Is.Ordered);
            foreach (var sample in captured)
            {
                Assert.That(sample.RightGreen, Is.EqualTo(sample.Number));
                Assert.That(sample.LeftGreen, Is.EqualTo(signal.IsLeftFrozen ? 0 : sample.RightGreen));
            }
        }

        var retained = isBacklogged ? [captured[0], captured[^1]] : captured;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(written, Is.EqualTo(retained));
            Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(captured.Count, written.Count, captured.Count - written.Count)));
            if (scenario == Scenario.Idle)
            {
                Assert.That(captured, Has.Count.EqualTo(2));
            }
        }

        await TestContext.Out.WriteLineAsync(JsonSerializer.Serialize(new
        {
            Scenario = scenario.ToString(),
            Avalonia = typeof(Window).Assembly.GetName().Version,
            Stopwatch.Frequency,
            PostedUiDelayMs = postedUiDelayMs,
            CompositionSpanMs = TimeSpan.FromTicks(signal.DrawTicks[^1] - signal.DrawTicks[0]).TotalMilliseconds,
            MaxCaptureGapMs = MaxGap(captured),
            MaxRetainedCaptureGapMs = MaxGap(written),
            LeftChanges = captured.Zip(captured.Skip(1)).Count(p => p.First.LeftGreen != p.Second.LeftGreen),
            RightChanges = captured.Zip(captured.Skip(1)).Count(p => p.First.RightGreen != p.Second.RightGreen),
            queue.Counts,
            WrittenNumbers = written.Select(s => s.Number),
            Captures = captured
        }));
    }

    private static double MaxGap(List<Sample> samples)
    {
        return samples.Zip(samples.Skip(1)).Max(p =>
            Stopwatch.GetElapsedTime(p.First.CaptureTimestamp, p.Second.CaptureTimestamp).TotalMilliseconds);
    }

    private static double Drive(Scenario scenario, CompositionCustomVisual visual)
    {
        var dispatcher = Dispatcher.UIThread;
        var posted = Stopwatch.GetTimestamp();
        var dispatched = 0L;
        dispatcher.Post(() => dispatched = Stopwatch.GetTimestamp());

        // Six nominal 60 Hz intervals, or one deliberate hold of the same duration.
        // RunJobs can also fire due timer ticks; observe the actual draws, not the loop count.
        if (scenario == Scenario.Burst)
        {
            dispatcher.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(60);
        }
        else
        {
            if (scenario == Scenario.UiHold)
            {
                Thread.Sleep(TimeSpan.FromSeconds(6 / 60d));
            }

            for (var step = scenario == Scenario.UiHold ? 6 : 1; step <= 6; step++)
            {
                dispatcher.RunJobs();
                var remaining = TimeSpan.FromSeconds(step / 60d) - Stopwatch.GetElapsedTime(posted);
                if (remaining > TimeSpan.Zero)
                {
                    Thread.Sleep(remaining);
                }

                if (scenario == Scenario.Idle && step == 6)
                {
                    visual.SendHandlerMessage("Redraw");
                    dispatcher.RunJobs();
                }

                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        Assert.That(dispatched, Is.GreaterThanOrEqualTo(posted));
        return Stopwatch.GetElapsedTime(posted, dispatched).TotalMilliseconds;
    }

    private static Window CreateWindow(int width, int height)
    {
        return new Window { Width = width, Height = height, WindowDecorations = WindowDecorations.None };
    }

    private enum Scenario { Moving, Idle, UiHold, Backlog, StillRegion, Burst }

    private readonly record struct Sample(
        long Number, long CompositionTicks, long CaptureTimestamp, byte LeftGreen, byte RightGreen)
    {
        public static Sample Read(BufferedFrame frame)
        {
            return Read(frame.Number, frame.CompositionTime, frame.CaptureTimestamp,
                frame.Size, frame.RowBytes, frame.Pixels.Span);
        }

        public static Sample Read(
            long number, TimeSpan time, long timestamp, PixelSize size, int stride, ReadOnlySpan<byte> pixels)
        {
            // Copy just the green bytes (RGBA or BGRA) while the callback owns the pixels.
            var row = pixels[(size.Height / 2 * stride)..];
            var left = size.Width / 4;
            var right = size.Width * 3 / 4;
            return new Sample(number, time.Ticks, timestamp, row[left * 4 + 1], row[right * 4 + 1]);
        }
    }

    private sealed class Signal : CompositionCustomVisualHandler
    {
        public List<long> DrawTicks { get; } = [];
        public bool IsLeftFrozen { get; set; }
        public int DrawLimit { get; set; } = int.MaxValue;

        public CompositionCustomVisual Show(Window window, int warmup)
        {
            var stage = new Border { Background = Brushes.Black };
            window.Content = stage;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var root = ElementComposition.GetElementVisual(stage);
            Assert.That(root, Is.Not.Null);
            var visual = root.Compositor.CreateCustomVisual(this);
            visual.Size = new Vector((float)window.Width, (float)window.Height);
            ElementComposition.SetElementChildVisual(stage, visual);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(warmup - DrawTicks.Count);
            DrawTicks.Clear();
            return visual;
        }

        public override void OnMessage(object message) => Invalidate();
        public override void OnAnimationFrameUpdate() => Invalidate();

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            DrawTicks.Add(CompositionNow.Ticks);
            var color = new ImmutableSolidColorBrush(Color.FromRgb(0, (byte)DrawTicks.Count, 0));
            var half = EffectiveSize.X / 2;
            drawingContext.FillRectangle(IsLeftFrozen ? Brushes.Black : color, new Rect(0, 0, half, EffectiveSize.Y));
            drawingContext.FillRectangle(color, new Rect(half, 0, half, EffectiveSize.Y));
            if (DrawTicks.Count < DrawLimit)
            {
                RegisterForNextAnimationFrameUpdate();
            }
        }
    }
}
