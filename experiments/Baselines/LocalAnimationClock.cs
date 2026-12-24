using System.Reflection;
using Avalonia.Animation;

namespace Reel.Avalonia.Experiments.Baselines;

internal static class LocalAnimationClock
{
    /// <summary>
    /// Attach before starting the animation. The first pulse sets the time origin;
    /// subsequent pulses supply absolute times, not deltas.
    /// </summary>
    public static Action<TimeSpan> Attach(Animatable target)
    {
        // Avalonia 12 has no public clock setter. A disconnected ClockBase advances only on Pulse.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(Animatable).Assembly.GetType("Avalonia.Animation.ClockBase", true) ?? throw new TypeLoadException();
        var clock = Activator.CreateInstance(type, nonPublic: true);
        var property = typeof(Animatable).GetProperty("Clock", flags) ?? throw new MissingMemberException("Animatable.Clock");
        property.SetValue(target, clock);
        var pulse = type.GetMethod("Pulse", flags) ?? throw new MissingMethodException("ClockBase.Pulse");
        return pulse.CreateDelegate<Action<TimeSpan>>(clock);
    }
}
