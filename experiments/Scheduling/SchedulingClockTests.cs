using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Headless.NUnit;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Reel.Avalonia.Experiments.Composition;
using Reel.Avalonia.Timing;

namespace Reel.Avalonia.Experiments.Scheduling;

[Explicit("Isolated UI-thread scheduling experiment")]
public sealed class SchedulingClockTests
{
    [AvaloniaTest]
    public async Task Delay_WhenTimerAndAwaiterUseDifferentPriorities_SeparatesCompletionMutationAndPaint()
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        using var media = new ManualMediaClock(compositor);
        using var server = new ManualCompositionClock(compositor);
        using var clock = new ManualDispatcherClock(compositor);
        using var context = AvaloniaSynchronizationContext.Ensure(DispatcherPriority.Normal);
        using var cancel = new CancellationTokenSource();
        shot.Pulse();
        var before = shot.Latest;
        var delay = Task.Delay(TimeSpan.FromMilliseconds(300), clock.ApplicationTime, cancel.Token);
        var update = UpdateAsync(delay, shot.Top);
        try
        {
            clock.AdvanceTo(TimeSpan.FromMilliseconds(300) - TimeSpan.FromTicks(1));
            Dispatcher.UIThread.RunJobs();
            Assert.That(delay.IsCompleted, Is.False);

            clock.AdvanceTo(TimeSpan.FromMilliseconds(300));
            Assert.That(delay.IsCompleted, Is.False, "Promoting a timer must not invoke user code.");
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(delay.IsCompletedSuccessfully, Is.True);
                Assert.That(update.IsCompleted, Is.False);
                Assert.That(shot.Top.Width, Is.EqualTo(8));
            }

            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(update.IsCompletedSuccessfully, Is.True);
                Assert.That(shot.Top.Width, Is.EqualTo(40));
                Assert.That(shot.Latest.Width, Is.EqualTo(8), "No paint at Normal priority.");
            }

            var raf = shot.Pulse();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(raf, Is.EqualTo(media.Origin));
                Assert.That(shot.Latest.Time, Is.EqualTo(server.Origin));
                Assert.That(shot.Latest.Width, Is.EqualTo(40));
                Assert.That(shot.Latest.Timestamp, Is.GreaterThan(before.Timestamp));
            }
            Log($"Sources={clock.SourceCount}; 300 ms: timer -> Normal awaiter -> paint (8 to 40 px)");
        }
        finally
        {
            CancelAndDrain(cancel);
        }
        await update;

        static async Task UpdateAsync(Task pending, Layoutable target)
        {
            await pending;
            Dispatcher.UIThread.VerifyAccess();
            target.Width = 40;
        }
    }

    [AvaloniaTest]
    public async Task AdvanceTo_WhenDeadlinesAreSkipped_RearmsAtDeliveryAndResumesLiveTimers()
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        var ticks = new List<long>();
        using (var clock = new ManualDispatcherClock(compositor))
        {
            using var timer = DispatcherTimer.Run(() =>
            {
                // The UI-thread timer is stopped before its enclosing clock is disposed.
                // ReSharper disable once AccessToDisposedClosure
                ticks.Add(clock.GetTimestamp());
                return true;
            }, TimeSpan.FromMilliseconds(100));
            using var cancel = new CancellationTokenSource();
            var pending = Task.Delay(TimeSpan.FromMilliseconds(150), clock.ApplicationTime, cancel.Token);
            clock.AdvanceTo(TimeSpan.FromMilliseconds(99));
            Dispatcher.UIThread.RunJobs();
            Assert.That(ticks, Is.Empty);
            // The next assertion checks cancellation before the dispatcher can run again.
            // ReSharper disable once MethodHasAsyncOverload
            cancel.Cancel();
            Assert.That(pending.IsCanceled, Is.True);
            foreach (var ms in new[] { 350, 350, 400, 449, 450 })
            {
                clock.AdvanceTo(TimeSpan.FromMilliseconds(ms));
                Dispatcher.UIThread.RunJobs();
            }

            Assert.That(ticks, Is.EqualTo(new long[] { 350, 450 }));
            // Assert.Throws runs this delegate immediately while the clock is still frozen.
            // ReSharper disable once AccessToDisposedClosure
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceTo(TimeSpan.Zero));
            Assert.Throws<InvalidOperationException>(() =>
            {
                using var nested = new ManualDispatcherClock(compositor);
            });
            Log($"Late 100 ms timer: {string.Join(", ", ticks)} ms; cancellation={pending.Status}");
        }

        // The outer test runner can enter its normal message loop again only after disposal.
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var live = DispatcherTimer.RunOnce(resumed.SetResult, TimeSpan.FromMilliseconds(25));
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(ticks, Has.Count.EqualTo(2));
    }

    [AvaloniaTest]
    public async Task RunAsync_WhenOneFrameCostsTwoSeconds_PreservesEveryPixelAndCompletionStep()
    {
        var normal = await RecordAsync(false);
        var stalled = await RecordAsync(true);
        Assert.That(stalled.Events, Is.EqualTo(normal.Events));
        var different = normal.Pixels.Zip(stalled.Pixels).Count(pair => !pair.First.AsSpan().SequenceEqual(pair.Second));
        Log($"Different whole-frame samples: {different}/{normal.Pixels.Count}");
        Assert.That(different, Is.Zero);
    }

    [AvaloniaTest]
    public async Task PumpTo_WhenIntervalsFallBetweenFrames_PreventsCumulativeTimerDrift()
    {
        var sampled = await MeasureIntervalsAsync(false);
        var scheduled = await MeasureIntervalsAsync(true);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(sampled, Is.EqualTo(new long[] { 33, 66, 100, 133, 166, 200, 233, 266 }));
            Assert.That(scheduled, Is.EqualTo(new long[] { 25, 50, 75, 100, 125, 150, 175, 200 }));
        }
    }

    private static async Task<List<long>> MeasureIntervalsAsync(bool serviceDeadlines)
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        using var media = new ManualMediaClock(compositor);
        using var server = new ManualCompositionClock(compositor);
        using var clock = new ManualDispatcherClock(compositor);
        using var context = AvaloniaSynchronizationContext.Ensure(DispatcherPriority.Normal);
        using var cancel = new CancellationTokenSource();
        var period = TimeSpan.FromMilliseconds(25);
        var ticks = new List<long>();
        var delays = new List<long>();
        using var timer = DispatcherTimer.Run(() =>
        {
            // The UI-thread timer is disposed before either the clock or the shot.
            // ReSharper disable AccessToDisposedClosure
            ticks.Add(clock.GetTimestamp());
            shot.Bottom.Margin = new Thickness(ticks.Count * 6, 0, 0, 0);
            // ReSharper restore AccessToDisposedClosure
            return ticks.Count < 8;
        }, period);
        var chain = WaitEightTimesAsync(clock.ApplicationTime, shot.Top, cancel.Token);
        try
        {
            for (var step = 0; step <= 16; step++)
            {
                var position = FrameTime(step);
                if (serviceDeadlines)
                {
                    clock.PumpTo(position, media, server);
                }
                else
                {
                    media.AdvanceTo(position);
                    server.AdvanceTo(position);
                    clock.AdvanceTo(position);
                    Dispatcher.UIThread.RunJobs();
                }

                shot.Top.InvalidateVisual();
                shot.Pulse();
                var expected = Math.Min(8, serviceDeadlines ? step * 2 / 3 : step / 2);
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(shot.Latest.Width, Is.EqualTo(8 + expected * 6), $"Delay chain, step {step}");
                    Assert.That(shot.Latest.Offset, Is.EqualTo(expected * 6), $"Timer, step {step}");
                    Assert.That(shot.Latest.Time - server.Origin, Is.EqualTo(position).Within(TimeSpan.FromTicks(1)));
                }
            }

            Assert.That(chain.IsCompletedSuccessfully, Is.True);
        }
        finally
        {
            CancelAndDrain(cancel);
        }
        await chain;
        Log($"Service deadlines={serviceDeadlines}: timer=[{string.Join(", ", ticks)}], delays=[{string.Join(", ", delays)}]");
        Assert.That(delays, Is.EqualTo(ticks));
        return ticks;

        async Task WaitEightTimesAsync(TimeProvider time, Layoutable target, CancellationToken token)
        {
            for (var i = 0; i < 8; i++)
            {
                await Task.Delay(period, time, token);
                delays.Add(time.GetElapsedTime(0).Ticks / TimeSpan.TicksPerMillisecond);
                target.Width = 8 + delays.Count * 6;
            }
        }
    }

    // Never yield for test output while the shot owns the dispatcher and animation clocks.
    private static void Log(string message) => TestContext.Out.WriteLine(message);

    private static void CancelAndDrain(CancellationTokenSource cancel)
    {
        // Cancel synchronously and run continuations before restoring the shared clocks.
        cancel.Cancel();
        Dispatcher.UIThread.RunJobs();
    }

    private static TimeSpan FrameTime(int step) => TimeSpan.FromTicks((step * TimeSpan.TicksPerSecond + 30) / 60);

    private static async Task<Take> RecordAsync(bool stall)
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        using var media = new ManualMediaClock(compositor);
        using var server = new ManualCompositionClock(compositor);
        using var clock = new ManualDispatcherClock(compositor);
        using var context = AvaloniaSynchronizationContext.Ensure(DispatcherPriority.Normal);
        using var cancel = new CancellationTokenSource();
        var frames = new List<byte[]>();
        var events = new List<string>();
        var samples = new List<TwoRowSample>();
        var step = 0;
        var tick = 0;
        shot.Top.UseLayoutRounding = false;
        using var timer = DispatcherTimer.Run(() =>
        {
            Mark("tick");
            // The UI-thread timer is disposed before the window closes.
            // ReSharper disable once AccessToDisposedClosure
            shot.Bottom.Margin = new Thickness(++tick * 6, 0, 0, 0);
            return tick < 10;
        }, TimeSpan.FromMilliseconds(100));
        var sequence = PlayAsync(clock.ApplicationTime, shot.Top, cancel.Token);
        try
        {
            for (step = 0; step <= 60; step++)
            {
                if (stall && step == 18)
                {
                    // Deliberate wall-time control. Neither the 300 ms delay nor the
                    // dispatcher's 300 ms tick should run during this simulated slow frame.
                    var ordinary = Task.Delay(300, CancellationToken.None);
                    Thread.Sleep(TimeSpan.FromSeconds(2));
                    Assert.That(ordinary.IsCompletedSuccessfully, Is.True);
                    await ordinary;
                    Assert.That(clock.GetTimestamp(), Is.EqualTo(283));
                    Dispatcher.UIThread.RunJobs();
                    using (Assert.EnterMultipleScope())
                    {
                        Assert.That(tick, Is.EqualTo(2));
                        Assert.That(events, Does.Not.Contain("delay@18"));
                    }
                }

                var position = FrameTime(step);
                clock.PumpTo(position, media, server);
                shot.Top.InvalidateVisual();
                var raf = shot.Pulse();
                var sample = shot.Latest;
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(raf - media.Origin, Is.EqualTo(position).Within(TimeSpan.FromTicks(1)));
                    Assert.That(sample.Time - server.Origin, Is.EqualTo(position).Within(TimeSpan.FromTicks(1)));
                    Assert.That(sample.Offset, Is.EqualTo(step / 6 * 6), $"Periodic timer at step {step}");
                    Assert.That(sample.Width, Is.EqualTo(8 + Math.Clamp(step - 18, 0, 24) * 2), $"Animated width at step {step}");
                }
                samples.Add(sample);
                frames.Add(shot.CopyPixels());
            }

            Assert.That(sequence.IsCompletedSuccessfully, Is.True);
        }
        finally
        {
            CancelAndDrain(cancel);
        }
        await sequence;
        var gap = Stopwatch.GetElapsedTime(samples[17].Timestamp, samples[18].Timestamp);
        if (stall)
        {
            Assert.That(gap, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(1900)));
        }
        Log(JsonSerializer.Serialize(new
        {
            Stall = stall, clock.SourceCount, GapMs = gap.TotalMilliseconds, Events = events,
            WidthPx = samples.Select(s => s.Width), OffsetPx = samples.Select(s => s.Offset)
        }));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(events, Does.Contain("delay@18"));
            Assert.That(events, Does.Contain("complete@42"));
        }
        return new Take(frames, events);

        // Record the frame when the callback actually fires, not when the timer was armed.
        // ReSharper disable once AccessToModifiedClosure
        void Mark(string name) => events.Add($"{name}@{step}");

        async Task PlayAsync(TimeProvider time, Layoutable target, CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), time, token);
            Dispatcher.UIThread.VerifyAccess();
            Mark("delay");
            var animation = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(400),
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Layoutable.WidthProperty, 8d) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Layoutable.WidthProperty, 56d) } }
                }
            };
            await animation.RunAsync(target, token);
            Dispatcher.UIThread.VerifyAccess();
            Mark("complete");
        }
    }

    private sealed record Take(List<byte[]> Pixels, List<string> Events);
}
