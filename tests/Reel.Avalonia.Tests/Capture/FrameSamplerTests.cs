using Avalonia;
using Avalonia.Platform;
using Reel.Avalonia.Capture;

namespace Reel.Avalonia.Tests.Capture;

public sealed class FrameSamplerTests
{
    [Test]
    public async Task Sample_WhenCroppingPaddedRows_TracksOnlyLocalChangesButKeepsEveryCapture()
    {
        var sampler = new FrameSampler();
        var motion = new MotionTracker();
        motion.Start("corner", new PixelRect(1, 1, 1, 1), 0, null);
        var frames = new List<FrameSample>();
        var written = new List<BufferedFrame>();
        await using (var writer = SaveFrames(written))
        {
            sampler.Begin([]);
            sampler.SetRegion(new PixelRect(1, 1, 2, 2));
            Observe(sampler, 10);
            frames.Add(sampler.Sample(0, TimeSpan.Zero, writer, motion));
            frames.Add(sampler.Sample(1, TimeSpan.FromMilliseconds(10), writer, motion));
            Observe(sampler, 30, outside: 17);
            frames.Add(sampler.Sample(2, TimeSpan.FromMilliseconds(20), writer, motion));
            Observe(sampler, 40, outside: 17, inside: 42);
            frames.Add(sampler.Sample(3, TimeSpan.FromMilliseconds(30), writer, motion));
            sampler.End();
        }

        byte[] expected = [0, 128, 64, 128, 0, 255, 0, 255, 255, 0, 0, 255, 0, 0, 255, 255];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(frames.Select(f => (f.CaptureIndex, f.Held, f.Changed)), Is.EqualTo([
                (0, false, true), (0, true, false), (1, false, false), (2, false, true)
            ]));
            Assert.That(motion.Complete(frames).Single().ChangedFrames, Is.EqualTo([3]));
            Assert.That(written.Select(f => f.CaptureTimestamp), Is.EqualTo([10L, 10L, 30L, 40L]));
            Assert.That(written.Select(f => f.Size), Is.All.EqualTo(new PixelSize(2, 2)));
            Assert.That(written.Select(f => f.RowBytes), Is.All.EqualTo(8));
            Assert.That(written.Select(f => f.Format), Is.All.EqualTo(PixelFormat.Rgba8888));
            Assert.That(written.Select(f => f.AlphaFormat), Is.All.EqualTo(AlphaFormat.Unpremul));
            Assert.That(written[0].Pixels.ToArray(), Is.EqualTo(expected));
            Assert.That(written[1].Pixels.ToArray(), Is.EqualTo(expected));
            Assert.That(written[2].Pixels.ToArray(), Is.EqualTo(expected));
            expected[^2] = 42;
            Assert.That(written[3].Pixels.ToArray(), Is.EqualTo(expected));
        }
    }

    [Test]
    public async Task Sample_WhenNewTakesShareOneUnlock_PreservesTheFullFrameAndNormalizesOnce()
    {
        var sampler = new FrameSampler();
        Observe(sampler, 10);
        var written = new List<BufferedFrame>();
        await using (var writer = SaveFrames(written))
        {
            foreach (var region in new PixelRect?[] { new(1, 1, 1, 1), null, new(0, 0, 1, 1) })
            {
                sampler.Begin([]);
                if (region is { } crop)
                {
                    sampler.SetRegion(crop);
                }
                var first = sampler.Sample(0, TimeSpan.Zero, writer, new MotionTracker());
                sampler.End();
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(first.Held, Is.False);
                    Assert.That(first.Changed, Is.True);
                    Assert.That(sampler.Size, Is.EqualTo(new PixelSize(3, 3)));
                }
            }
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(written[0].Pixels.ToArray(), Is.EqualTo(new byte[] { 0, 128, 64, 128 }));
            Assert.That(written[1].Size, Is.EqualTo(new PixelSize(3, 3)));
            Assert.That(written[1].Pixels.Length, Is.EqualTo(36));
            Assert.That(written[1].Pixels.Slice(16, 4).ToArray(), Is.EqualTo(written[0].Pixels.ToArray()));
            Assert.That(written[2].Pixels.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 255 }));
        }
    }

    [Test]
    public async Task Sample_WhenRegionOverflowsTheFirstFramebuffer_RejectsItBeforeWriting()
    {
        var sampler = new FrameSampler();
        sampler.Begin([]);
        sampler.SetRegion(new PixelRect(1, 0, int.MaxValue, 1));
        Observe(sampler, 10);
        await using var writer = SaveFrames([]);
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.Sample(0, TimeSpan.Zero, writer, new MotionTracker()));
        Assert.That(writer.Counts.Received, Is.Zero);
    }

    private static FrameQueue SaveFrames(List<BufferedFrame> written)
    {
        // A single slot forces reuse on every submission.
        return new FrameQueue(1, (frame, _) =>
        {
            written.Add(frame with { Pixels = frame.Pixels.ToArray() });
            return ValueTask.CompletedTask;
        });
    }

    private static unsafe void Observe(FrameSampler sampler, long timestamp, byte outside = 1, byte inside = 255)
    {
        // Three BGRA pixels per row followed by four padding bytes.
        byte[] pixels =
        [
            3, 2, outside, 255, 0, 0, 0, 0,     0, 0, 0, 0,     9, 9, 9, 9,
            0, 0, 0, 0,        32, 64, 0, 128, 0, 255, 0, 255, 9, 9, 9, 9,
            0, 0, 0, 0,        0, 0, 255, 255, inside, 0, 0, 255, 9, 9, 9, 9
        ];
        fixed (byte* address = pixels)
        {
            using var buffer = new LockedFramebuffer(
                (nint)address, new PixelSize(3, 3), 16, new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul, static () => { });
            sampler.Observe(new RenderedFrame(buffer, TimeSpan.FromTicks(timestamp), timestamp));
        }
    }
}
