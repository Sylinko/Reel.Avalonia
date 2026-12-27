using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace Reel.Avalonia.Internals;

// Compile against the 12.0.0 internal API. Only private fields need accessors.
internal static class AvaloniaInternals
{
    public static bool IsUiThreadCompositor(Compositor compositor) =>
        ReferenceEquals(AvaloniaHeadlessPlatform.Compositor, compositor) && !compositor.Loop.RunsInBackground;

    public static Stopwatch CompositionClock(Compositor compositor) => compositor.Server.Clock;

    public static TimeSpan CompositionTime(Compositor compositor) => compositor.Server.ServerNow;

    public static Stopwatch MediaClock() => MediaTime(MediaContext.Instance);

    public static Stopwatch DispatcherClock(Dispatcher dispatcher) =>
        dispatcher.PlatformImpl is ManagedDispatcherImpl impl
            ? BackendClock(impl)
            : throw new NotSupportedException("Expected the managed Headless dispatcher clock.");

    public static long Now(Dispatcher dispatcher) => dispatcher.Now;

    public static long? NextDeadline(Dispatcher dispatcher) => DueTimeForTimers(dispatcher);

    public static void PromoteTimers(Dispatcher dispatcher) => dispatcher.PromoteTimers();

    // The public overload drains the queue with CancellationToken.None. A
    // self-posting job can otherwise prevent even a wall-clock timeout from firing.
    public static void RunJobs(Dispatcher dispatcher, CancellationToken cancellationToken)
    {
        dispatcher.RunJobs(null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public static Stopwatch? FindDeadlineClock(Dispatcher dispatcher)
    {
        // 12.0.0 can capture a second Stopwatch in a compiler-generated closure.
        // 12.2.2 has no provider field: Now reads the backend plus a constant offset.
        // Discover the optional clock once per take, without binding to a closure name.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var provider = typeof(Dispatcher).GetField("_timeProvider", flags)?.GetValue(dispatcher) as Func<long>;
        if (provider?.Target is not { } target)
        {
            return null;
        }

        var field = target.GetType().GetFields(flags | BindingFlags.Public).SingleOrDefault(f => f.FieldType == typeof(Stopwatch));
        return (Stopwatch?)field?.GetValue(target);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_time")]
    private static extern ref Stopwatch MediaTime(MediaContext context);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_clock")]
    private static extern ref Stopwatch BackendClock(ManagedDispatcherImpl impl);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_dueTimeForTimers")]
    private static extern ref long? DueTimeForTimers(Dispatcher dispatcher);
}
