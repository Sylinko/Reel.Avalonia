namespace Reel.Avalonia.Experiments.Diagnostics;

public sealed class StopwatchFlowTests
{
    [Test]
    public void Analyze_WhenLayoutAndRendererShareTimestamps_ConnectsOnlyClockReads()
    {
        var result = StopwatchFlow.Analyze([
            new StopwatchObservation(2, StopwatchOperation.Timestamp, 4, 0, 0, 17),
            new StopwatchObservation(9, StopwatchOperation.Timestamp, 4, 0, 0, 18), // Unrelated commit in the same step.
            new StopwatchObservation(5, StopwatchOperation.Timestamp, 6, 330000, 0, 27),
            new StopwatchObservation(7, StopwatchOperation.ElapsedBetween, 6, 330000, 17, 27),
            new StopwatchObservation(6, StopwatchOperation.ElapsedToNow, 6, 330000, 17, 51)
        ]);

        var group = result.Groups.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(group.Sites, Is.EqualTo([2, 5, 6]));
            Assert.That(group.CrossFrameUses, Is.EqualTo(2));
            Assert.That(group.Links.Single(l => l.Via == 7).ShotMilliseconds, Is.EqualTo(33));
        }
    }

    [Test]
    public void Analyze_WhenInputsAreAmbiguousOrExternal_DoesNotGuessTheOrigin()
    {
        var result = StopwatchFlow.Analyze([
            new StopwatchObservation(3, StopwatchOperation.Timestamp, 0, 0, 0, 100),
            new StopwatchObservation(5, StopwatchOperation.Timestamp, 0, 0, 0, 100),
            new StopwatchObservation(1, StopwatchOperation.ElapsedToNow, 1, 5000, 100, 111),
            new StopwatchObservation(2, StopwatchOperation.ElapsedBetween, 1, 5000, 66, 124),
            new StopwatchObservation(7, StopwatchOperation.Timestamp, 1, 5000, 0, 124)
        ]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Groups, Is.Empty);
            Assert.That(result.AmbiguousOperands, Is.EqualTo(1));
            Assert.That(result.MissingOperands, Is.EqualTo(2));
        }
    }

    [Test]
    public void Analyze_WhenSameFrameTimerIsHot_RanksCrossFrameChainFirst()
    {
        var result = StopwatchFlow.Analyze([
            new StopwatchObservation(0, StopwatchOperation.Timestamp, 0, 0, 0, 100),
            new StopwatchObservation(1, StopwatchOperation.ElapsedToNow, 0, 0, 100, 102),
            new StopwatchObservation(1, StopwatchOperation.ElapsedToNow, 0, 0, 100, 103),
            new StopwatchObservation(2, StopwatchOperation.Timestamp, 0, 0, 0, 104),
            new StopwatchObservation(3, StopwatchOperation.ElapsedToNow, 1, 5000, 104, 111)
        ]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Groups.Select(g => g.CrossFrameUses), Is.EqualTo([1, 0]));
            Assert.That(result.Groups[1].Links.Single().Uses, Is.EqualTo(2));
        }
    }
}
