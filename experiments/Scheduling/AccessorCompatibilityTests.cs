using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Reel.Avalonia.Experiments.Composition;
using Reel.Avalonia.Timing;

namespace Reel.Avalonia.Experiments.Scheduling;

/// <summary>
/// Compare the production dispatcher pump with cached reflection. Probe optional
/// fields even when absent, but never use an unknown closure as a typed receiver.
/// </summary>
[Explicit("Run in isolated Avalonia Headless hosts")]
public sealed class AccessorCompatibilityTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
#if NET10_0_OR_GREATER
    private const string Closure = "Avalonia.Threading.Dispatcher+<>c__DisplayClass10_1";
#endif

    [AvaloniaTest]
    public void Bind_WhenDispatcherStorageDiffers_ExposesExactlyWhichMemberIsMissing()
    {
        using var shot = new TwoRowShot();
        using var scope = new ManualDispatcherClock(shot.Show());
        var dispatcher = Dispatcher.UIThread;
        var type = typeof(Dispatcher);
        var backend = Backend(dispatcher);
        var provider = Probe("_timeProvider", () => Provider(dispatcher));
        var offset = Probe("_clockOffset", () => Offset(dispatcher));
        TestContext.Out.WriteLine($"Host={type.Assembly.GetName().Version}, runtime={Environment.Version}, sources={scope.SourceCount}");

        if (provider is Func<long> { Target: { } target })
        {
            var watch = ClosureStopwatch(target);
            TestContext.Out.WriteLine($"Closure={target.GetType().FullName}; field={watch.Name}; sameAsBackend={ReferenceEquals(backend, watch.GetValue(target))}");
#if NET10_0_OR_GREATER
            if (target.GetType().FullName == Closure && watch.Name == "st")
            {
                Assert.That(Captured(target), Is.SameAs(watch.GetValue(target)));
                TestContext.Out.WriteLine("Typed closure accessor matched.");
            }
#endif
        }

        // Both sources are stopped. No jobs are dispatched between these reads.
        var start = Now(dispatcher);
        Elapsed(backend) += Stopwatch.Frequency / 10;
        var backendOnly = Now(dispatcher) - start;
        scope.AdvanceTo(TimeSpan.FromMilliseconds(100));
        var together = Now(dispatcher) - start;
        TestContext.Out.WriteLine($"Advance +100 ms: backend alone={backendOnly}, all sources={together}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(backendOnly, Is.EqualTo(scope.SourceCount == 2 ? 0 : 100));
            Assert.That(together, Is.EqualTo(100));
            Assert.That(provider != null || offset != null, Is.True);
        }

        object? Probe(string name, Func<object> read)
        {
            var field = type.GetField(name, Private);
            try
            {
                var actual = read();
                Assert.That(field, Is.Not.Null);
                var reflected = field.GetValue(dispatcher);
                Assert.That(actual, Is.EqualTo(reflected));
                TestContext.Out.WriteLine($"{name}: reflection=found, UnsafeAccessor=matched");
                return actual;
            }
            catch (MissingFieldException)
            {
                Assert.That(field, Is.Null);
                TestContext.Out.WriteLine($"{name}: reflection=absent, UnsafeAccessor=MissingFieldException");
                return null;
            }
        }
    }

    [AvaloniaTest]
    public void Step_WhenReplacingRepeatedFieldAccess_PreservesTimerEventsAndPixels()
    {
        var baseline = Record(useProduction: false);
        var candidate = Record(useProduction: true);
        var different = baseline.Pixels.Zip(candidate.Pixels).Count(pair => !pair.First.AsSpan().SequenceEqual(pair.Second));
        TestContext.Out.WriteLine($"Timer ms: {string.Join(", ", candidate.Ticks)}; different RGBA frames: {different}/{baseline.Pixels.Count}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(candidate.Ticks, Is.EqualTo(Enumerable.Range(1, 8).Select(n => n * 25L)));
            Assert.That(candidate.Ticks, Is.EqualTo(baseline.Ticks));
            Assert.That(different, Is.Zero);
        }
    }

    [AvaloniaTest]
    public void ReadWrite_WhenDeadlineIsPresent_ReportsManagedAllocationForBothPaths()
    {
        using var shot = new TwoRowShot();
        using var scope = new ManualDispatcherClock(shot.Show());
        var dispatcher = Dispatcher.UIThread;
        using var timer = DispatcherTimer.RunOnce(() => { }, TimeSpan.FromMilliseconds(25));
        var due = Due(dispatcher) ?? throw new InvalidOperationException("Expected a pending timer.");
        var field = typeof(Stopwatch).GetField("_elapsed", Private) ?? throw new MissingFieldException("_elapsed");
        var deadline = typeof(Dispatcher).GetField("_dueTimeForTimers", Private) ?? throw new MissingFieldException("_dueTimeForTimers");
        var scratch = new Stopwatch();

        // One stopped Stopwatch write and one non-null deadline read per pair.
        // Exclude discovery, warmup, message pumping and rendering from both paths.
        Measure(true, 4096);
        Measure(false, 4096);
        const int Count = 100_000;
        var viaReflection = Measure(false, Count);
        var viaAccessor = Measure(true, Count);
        TestContext.Out.WriteLine($"Managed bytes for {Count} pairs: cached reflection={viaReflection}, UnsafeAccessor={viaAccessor}");

        long Measure(bool typed, int iterations)
        {
            long total = 0;
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (long i = 0; i < iterations; i++)
            {
                if (typed)
                {
                    Elapsed(scratch) = i;
                    total += Due(dispatcher).GetValueOrDefault();
                }
                else
                {
                    field.SetValue(scratch, i);
                    total += (long?)deadline.GetValue(dispatcher) ?? 0;
                }
                total += scratch.ElapsedTicks;
            }
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(total, Is.EqualTo(due * iterations + (long)iterations * (iterations - 1) / 2));
            return bytes;
        }
    }

    private static (List<long> Ticks, List<byte[]> Pixels) Record(bool useProduction)
    {
        using var shot = new TwoRowShot();
        var compositor = shot.Show();
        using var media = new ManualMediaClock(compositor);
        using var server = new ManualCompositionClock(compositor);
        var dispatcher = Dispatcher.UIThread;
        var now = typeof(Dispatcher).GetProperty("Now", Private)?.GetMethod?.CreateDelegate<Func<long>>(dispatcher)
            ?? throw new MissingMemberException("Dispatcher.Now");
        if (useProduction)
        {
            using var scope = new ManualDispatcherClock(compositor);
            // Capture advances synchronously and never retains the callback beyond the clock scopes.
            // ReSharper disable AccessToDisposedClosure
            return Capture(at => scope.PumpTo(at, media, server));
            // ReSharper restore AccessToDisposedClosure
        }

        // Keep the original cached-reflection pump independent of the production
        // dispatcher's clock discovery, stepping and restoration.
        var deadline = typeof(Dispatcher).GetField("_dueTimeForTimers", Private) ?? throw new MissingFieldException("_dueTimeForTimers");
        var elapsed = typeof(Stopwatch).GetField("_elapsed", Private) ?? throw new MissingFieldException("_elapsed");
        var promote = typeof(Dispatcher).GetMethod("PromoteTimers", Private)?.CreateDelegate<Action>(dispatcher)
            ?? throw new MissingMethodException("Dispatcher.PromoteTimers");
        var backend = Backend(dispatcher);
        var provider = typeof(Dispatcher).GetField("_timeProvider", Private)?.GetValue(dispatcher) as Func<long>;
        var other = provider?.Target is { } target ? (Stopwatch?)ClosureStopwatch(target).GetValue(target) : null;
        backend.Stop();
        other?.Stop();
        try
        {
            var backendOrigin = backend.ElapsedTicks;
            var otherOrigin = other?.ElapsedTicks ?? 0;
            var origin = now();
            return Capture(position =>
            {
                while (deadline.GetValue(dispatcher) is long next && TimeSpan.FromMilliseconds(next - origin) < position)
                {
                    Pump(TimeSpan.FromMilliseconds(next - origin));
                    if (deadline.GetValue(dispatcher) is long after && after <= now())
                    {
                        throw new InvalidOperationException("Deadline did not advance.");
                    }
                }
                Pump(position);
            });

            void Pump(TimeSpan at)
            {
                // Only the synchronous baseline capture calls Pump; neither clock escapes the take.
                // ReSharper disable AccessToDisposedClosure
                media.AdvanceTo(at);
                server.AdvanceTo(at);
                // ReSharper restore AccessToDisposedClosure
                var ms = at.Ticks / TimeSpan.TicksPerMillisecond;
                var delta = (ms * Stopwatch.Frequency + 500) / 1000;
                elapsed.SetValue(backend, backendOrigin + delta);
                if (other != null) elapsed.SetValue(other, otherOrigin + delta);
                Assert.That(now() - origin, Is.EqualTo(ms));
                promote();
                dispatcher.RunJobs();
            }
        }
        finally
        {
            other?.Start();
            backend.Start();
        }

        (List<long>, List<byte[]>) Capture(Action<TimeSpan> advance)
        {
            var start = now();
            var ticks = new List<long>();
            var frames = new List<byte[]>();
            using var timer = DispatcherTimer.Run(() =>
            {
                ticks.Add(now() - start);
                shot.Bottom.Margin = new Thickness(ticks.Count * 6, 0, 0, 0);
                return ticks.Count < 8;
            }, TimeSpan.FromMilliseconds(25));

            for (var i = 0; i <= 12; i++)
            {
                advance(TimeSpan.FromTicks((i * TimeSpan.TicksPerSecond + 30) / 60));
                shot.Pulse();
                Assert.That(shot.Latest.Offset, Is.EqualTo(ticks.Count * 6));
                frames.Add(shot.CopyPixels());
            }
            return (ticks, frames);
        }
    }

    private static Stopwatch Backend(Dispatcher dispatcher)
    {
        var impl = typeof(Dispatcher).GetField("_impl", Private)?.GetValue(dispatcher)
            ?? throw new MissingFieldException("Dispatcher._impl");
        return impl.GetType().GetField("_clock", Private)?.GetValue(impl) as Stopwatch
            ?? throw new MissingFieldException("ManagedDispatcherImpl._clock");
    }

    private static FieldInfo ClosureStopwatch(object target) =>
        target.GetType().GetFields(Private | BindingFlags.Public).Single(f => f.FieldType == typeof(Stopwatch));

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_elapsed")]
    private static extern ref long Elapsed(Stopwatch clock);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_dueTimeForTimers")]
    private static extern ref long? Due(Dispatcher dispatcher);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Now")]
    private static extern long Now(Dispatcher dispatcher);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_timeProvider")]
    private static extern ref Func<long> Provider(Dispatcher dispatcher);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_clockOffset")]
    private static extern ref long Offset(Dispatcher dispatcher);

#if NET10_0_OR_GREATER
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "st")]
    private static extern ref Stopwatch Captured([UnsafeAccessorType(Closure + ", Avalonia.Base")] object target);
#endif
}
