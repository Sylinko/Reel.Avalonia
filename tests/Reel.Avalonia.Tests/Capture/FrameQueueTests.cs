using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Reel.Avalonia.Capture;

namespace Reel.Avalonia.Tests.Capture;

public sealed class FrameQueueTests
{
    [Test]
    public async Task Capture_WhenFull_DrainsAcceptedPrefixThenFailsAtTheFirstMissingFrame()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new List<long>();
        var queue = new FrameQueue(2, async (frame, token) =>
        {
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            written.Add(frame.Number);
        });

        Capture(queue, 3);
        Capture(queue, 17);
        Capture(queue, 21);
        Capture(queue, 36);
        var stop = queue.DisposeAsync().AsTask();
        release.SetResult();

        var failure = await Assert.ThrowsAsync<FrameOverflowException>(async () => await stop);
        Assert.That(failure, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(failure.FrameNumber, Is.EqualTo(3));
            Assert.That(failure.CompositionTime, Is.EqualTo(TimeSpan.FromMilliseconds(21)));
            Assert.That(written, Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(3, 2, 1)));
        }
    }

    [Test]
    public async Task Capture_WhenReusingASmallerFrame_ExposesOnlyItsCurrentBytesAndMetadata()
    {
        var samples = new List<(long Number, int Width, int Stride, int Length, byte Pixel)>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new FrameQueue(2, async (frame, token) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            samples.Add((frame.Number, frame.Size.Width, frame.RowBytes, frame.Pixels.Length, frame.Pixels.Span[0]));
        }, FrameOverflow.DropOldest);

        await using (queue)
        {
            Capture(queue, 1, 64);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Capture(queue, 2, 64);
            Capture(queue, 3, 2);
            release.SetResult();
        }

        (long, int, int, int, byte)[] expected = [(1, 64, 256, 256, 1), (3, 2, 8, 8, 3)];
        Assert.That(samples, Is.EqualTo(expected));
    }

    [Test]
    public async Task Capture_WhenWriterFails_StopsIntakeAndPropagatesTheOriginalError()
    {
        var fault = new IOException("Output stream closed.");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new List<long>();
        var queue = new FrameQueue(2, async (frame, token) =>
        {
            attempts.Add(frame.Number);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            throw fault;
        });

        Capture(queue, 0);
        Capture(queue, 5);
        release.SetResult();
        var error = await Assert.ThrowsAsync<IOException>(async () => await queue.Completion);
        Assert.That(error, Is.SameAs(fault));
        Capture(queue, 14);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Assert.ThrowsAsync<IOException>(async () => await queue.DisposeAsync()), Is.SameAs(fault));
            Assert.That(attempts, Is.EqualTo(new long[] { 1 }));
            Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(2, 0, 0)));
        }
    }

    [Test]
    public async Task Capture_WhenCancelled_CancelsTheWriterAndAbandonsPendingFrames()
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new List<long>();
        var queue = new FrameQueue(2, async (frame, token) =>
        {
            attempts.Add(frame.Number);
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, cancellationToken: cancellation.Token);

        Capture(queue, 1);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation.Token);
        Capture(queue, 2);
        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(async () => await queue.DisposeAsync());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(queue.Completion.IsCanceled, Is.True);
            Assert.That(attempts, Is.EqualTo(new long[] { 1 }));
            Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(2, 0, 0)));
        }
    }

    [Test]
    public async Task Capture_WhenWriterCannotCancelImmediately_StopsAcceptingNewFrames()
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new FrameQueue(1, async (_, _) =>
        {
            started.SetResult();
            // This writer deliberately ignores cancellation until the test releases it.
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        }, cancellationToken: cancellation.Token);

        Capture(queue, 1);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation.Token);
        await cancellation.CancelAsync();
        Capture(queue, 2);
        var stop = queue.DisposeAsync().AsTask();
        Assert.That(stop.IsCompleted, Is.False);
        release.SetResult();

        await Assert.CatchAsync<OperationCanceledException>(async () => await stop);
        Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(1, 1, 0)));
    }

    // A one-row framebuffer with a deliberately irregular composition timestamp.
    private static void Capture(FrameQueue queue, byte time, int width = 1)
    {
        var stride = width * 4;
        var pointer = Marshal.AllocHGlobal(stride);
        using var buffer = new LockedFramebuffer(
            pointer, new PixelSize(width, 1), stride, new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul, () => Marshal.FreeHGlobal(pointer));
        var row = new byte[stride];
        Array.Fill(row, time);
        Marshal.Copy(row, 0, pointer, stride);
        queue.Capture(new RenderedFrame(buffer, TimeSpan.FromMilliseconds(time), time));
    }
}
