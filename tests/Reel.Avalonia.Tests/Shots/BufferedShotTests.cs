using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Reel.Avalonia.Capture;

namespace Reel.Avalonia.Tests.Shots;

public sealed class BufferedShotTests
{
    [AvaloniaTest]
    public async Task Capture_WhenPreviewWriterStalls_KeepsTheActiveFrameAndNewestTwo()
    {
        var stage = new Border { Background = Brushes.Black };
        var window = new Window
        {
            Width = 64,
            Height = 32,
            WindowDecorations = WindowDecorations.None,
            Content = stage
        };
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var originals = new List<(TimeSpan Time, long Timestamp, byte Green)>();
        var delivered = new List<(long Number, TimeSpan Time, long Timestamp, byte Green)>();

        async ValueTask WriteAsync(BufferedFrame frame, CancellationToken token)
        {
            started.TrySetResult(Dispatcher.UIThread.CheckAccess());
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token);

            // Read after the window closes, well past the lifetime of the platform lock.
            var center = 16 * frame.RowBytes + 32 * 4;
            delivered.Add((frame.Number, frame.CompositionTime, frame.CaptureTimestamp, frame.Pixels.Span[center + 1]));
        }

        var queue = new FrameQueue(3, WriteAsync, FrameOverflow.DropOldest);
        await using (queue)
        {
            try
            {
                using var source = new HeadlessFrameSource(window, frame =>
                {
                    var center = 16 * frame.RowBytes + 32 * 4;
                    originals.Add((frame.CompositionTime, frame.CaptureTimestamp, frame.Pixels[center + 1]));
                    queue.Capture(frame);
                });

                window.Show();
                Draw();
                var isWritingOnUiThread = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.That(isWritingOnUiThread, Is.False);

                for (byte step = 1; step <= 5; step++)
                {
                    var green = (byte)(step * 40);
                    stage.Background = new SolidColorBrush(Color.FromRgb(0, green, 0));
                    Draw();
                    Assert.That(originals[^1].Green, Is.EqualTo(green));
                }

                Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(originals.Count, 0, originals.Count - 3)));
            }
            finally
            {
                window.Close();
                release.TrySetResult();
            }
        }

        var last = originals.Count;
        Assert.That(delivered.Select(sample => sample.Number), Is.EqualTo(new long[] { 1, last - 1, last }));
        foreach (var sample in delivered)
        {
            Assert.That((sample.Time, sample.Timestamp, sample.Green), Is.EqualTo(originals[(int)sample.Number - 1]));
        }

        Assert.That(queue.Counts, Is.EqualTo(new FrameCounts(last, 3, last - 3)));
    }

    private static void Draw()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }
}
