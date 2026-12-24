using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Reel.Avalonia.Capture;
using SkiaSharp;

namespace Reel.Avalonia.Tests.Shots;

public sealed class WindowRecorderTests
{
    [AvaloniaTest]
    public async Task RecordAsync_WhenColorChangesAtCue_PreservesFirstFrameAndExactCut()
    {
        var tile = new Border { Background = Brushes.Red };
        var window = CreateWindow(tile);
        var output = new PixelLog();
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var take = await recorder.RecordAsync(output, 60, shot =>
            {
                shot.AdvanceTo(TimeSpan.FromMilliseconds(100));
                shot.Mark("switch");
                tile.Background = Brushes.Blue;
                shot.AdvanceFrames(2);
                shot.AdvanceBy(TimeSpan.FromMilliseconds(100));
                return shot.CutAfterFrames(4);
            });

            using (Assert.EnterMultipleScope())
            {
                Assert.That(take.FrameCount, Is.EqualTo(18));
                Assert.That(take.Duration, Is.EqualTo(TimeSpan.FromMilliseconds(300)));
                Assert.That(take.Markers.Single(), Is.EqualTo(new ShotMarker("switch", 6, 1_000_000)));
                Assert.That(take.HeldFrames, Is.Positive);
                Assert.That(take.DroppedFrames, Is.Zero);
                Assert.That(take.Diagnostics.LastChangedFrame, Is.EqualTo(6));
                Assert.That(take.Diagnostics.LongestHeldRun, Is.InRange(1, take.HeldFrames));
                Assert.That(take.Diagnostics.TotalWriterWaitMs, Is.EqualTo(TimeSpan.FromTicks(take.Frames.Sum(f => f.WriterWaitTicks)).TotalMilliseconds));
                Assert.That(output.IsDisposed, Is.True);
                Assert.That(output.IsComplete, Is.True);
                Assert.That(output.Colors, Is.EqualTo(Enumerable.Repeat(Colors.Red, 6).Concat(Enumerable.Repeat(Colors.Blue, 12))));
                int[] expectedChanges = [0, 6];
                Assert.That(take.Frames.Where(x => x.Changed).Select(x => x.Index), Is.EqualTo(expectedChanges));
                Assert.That(take.Captures.Select(x => x.Timestamp), Is.Ordered);
            }
            foreach (var frame in take.Frames)
            {
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(frame.PositionTicks, Is.EqualTo((frame.Index * 10_000_000L + 30) / 60));
                    Assert.That(frame.Held, Is.EqualTo(frame.Index > 0 && frame.CaptureIndex == take.Frames[frame.Index - 1].CaptureIndex));
                    var capture = take.Captures[frame.CaptureIndex];
                    Assert.That(capture.CompositionTicks - take.CompositionOriginTicks, Is.LessThanOrEqualTo(frame.PositionTicks + 1));
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task RunUntil_WhenTimerFinishesBetweenFrames_RecordsTailAndJson()
    {
        var root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"cue-{Guid.NewGuid():N}");
        var tile = new Border { Background = Brushes.Black };
        var window = CreateWindow(tile);
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var take = await recorder.RecordAsync(PngSequence.ToDirectory(root), 60, shot =>
            {
                using var timer = DispatcherTimer.RunOnce(() =>
                {
                    tile.Background = Brushes.Lime;
                    finished.SetResult();
                }, TimeSpan.FromMilliseconds(25));

                shot.RunUntil(finished.Task, maxFrames: 2);
                shot.Mark("ready");
                shot.RunUntil(() => finished.Task.IsCompleted, maxFrames: 0);
                return shot.CutAtFrame(5);
            });

            using (Assert.EnterMultipleScope())
            {
                Assert.That(take.Markers.Single().Frame, Is.EqualTo(2));
                Assert.That(take.FrameCount, Is.EqualTo(5));
            }
            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "take.reel.json")));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(json.RootElement.GetProperty("Frames").GetArrayLength(), Is.EqualTo(5));
                Assert.That(json.RootElement.GetProperty("Markers")[0].GetProperty("Name").GetString(), Is.EqualTo("ready"));
            }
            for (var i = 0; i < 5; i++)
            {
                using var picture = SKBitmap.Decode(Path.Combine(root, $"frame-{i:D6}.png"));
                Assert.That(picture.GetPixel(16, 8).Green, Is.EqualTo(i < 2 ? 0 : 255));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task RecordAsync_WhenScriptOrWriterFails_PropagatesAndRestoresClocks()
    {
        var window = CreateWindow(new Border { Background = Brushes.Lime });
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            var late = new PixelLog();
            var error = await FailureAsync<TimeoutException>(() => recorder.RecordAsync(late, 30, shot =>
            {
                shot.RunUntil(() => false, maxFrames: 2);
                return shot.CutAtFrame(4);
            }));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(error.Message, Does.Contain("frame 2"));
                Assert.That(late.IsDisposed, Is.True);
                Assert.That(late.IsComplete, Is.False);
            }

            var fault = new IOException("encoder stopped");
            var broken = new PixelLog { OnWrite = _ => ValueTask.FromException(fault) };
            var actual = await FailureAsync<IOException>(() => recorder.RecordAsync(broken, 30, s => s.CutAtFrame(32)));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(actual, Is.SameAs(fault));
                Assert.That(broken.IsDisposed, Is.True);
                Assert.That(broken.IsComplete, Is.False);
            }

            var cancelled = Task.FromCanceled(new CancellationToken(true));
            await FailureAsync<OperationCanceledException>(() => recorder.RecordAsync(new PixelLog(), 30, shot =>
            {
                shot.RunUntil(cancelled, 1);
                return shot.CutAtFrame(1);
            }));
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var timer = DispatcherTimer.RunOnce(resumed.SetResult, TimeSpan.FromMilliseconds(25));
            await resumed.Task.WaitAsync(TimeSpan.FromSeconds(3));

            var good = new PixelLog();
            var next = await recorder.RecordAsync(good, 30, s => s.CutAtFrame(1));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(next.FrameCount, Is.EqualTo(1));
                Assert.That(good.Colors.Single(), Is.EqualTo(Colors.Lime));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task RecordAsync_WhenWriterBacksUp_CancellationUnblocksProducerAndAbandonsOutput()
    {
        var window = CreateWindow(new Border());
        using var recorder = WindowRecorder.Attach(window);
        using var cancel = new CancellationTokenSource();
        var output = new PixelLog
        {
            OnWrite = async token =>
            {
                // RecordAsync awaits the writer before this test disposes the token source.
                // ReSharper disable once AccessToDisposedClosure
                await cancel.CancelAsync();
                await Task.Delay(Timeout.Infinite, token);
            }
        };
        try
        {
            window.Show();
            await FailureAsync<OperationCanceledException>(() => recorder.RecordAsync(output, 60,
                s => s.CutAtFrame(60), cancel.Token, TimeSpan.FromSeconds(5)));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(output.IsDisposed, Is.True);
                Assert.That(output.IsComplete, Is.False);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Normalize_WhenInputIsPremultipliedBgra_PreservesAlphaAndRestoresStraightColor()
    {
        byte[] pixels = [32, 64, 0, 128, 255, 128, 0, 255, 0, 0, 0, 0];
        FrameSampler.Normalize(pixels, PixelFormat.Bgra8888, AlphaFormat.Premul);
        Assert.That(pixels, Is.EqualTo(new byte[] { 0, 128, 64, 128, 0, 128, 255, 255, 0, 0, 0, 0 }));
    }

    private static Window CreateWindow(Border tile) => new()
    {
        Width = 32, Height = 16, Content = tile, WindowDecorations = WindowDecorations.None
    };

    // Do not nest a synchronous NUnit message loop around the UI thread.
    private static async Task<T> FailureAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T error)
        {
            return error;
        }
        throw new AssertionException($"Expected {typeof(T).Name}.");
    }

    private sealed class PixelLog : IFrameOutput
    {
        public string? ReportPath => null;
        public List<Color> Colors { get; } = [];
        public bool IsComplete { get; private set; }
        public bool IsDisposed { get; private set; }
        public Func<CancellationToken, ValueTask>? OnWrite { get; init; }

        public async ValueTask WriteAsync(VideoFrame frame, CancellationToken cancellationToken)
        {
            if (OnWrite != null)
            {
                await OnWrite(cancellationToken);
            }
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Dispatcher.UIThread.CheckAccess(), Is.False);
                Assert.That(frame.Index, Is.EqualTo(Colors.Count));
            }
            var pixel = (8 * frame.Size.Width + 16) * 4;
            var span = frame.Pixels.Span;
            Colors.Add(Color.FromArgb(span[pixel + 3], span[pixel], span[pixel + 1], span[pixel + 2]));
        }

        public ValueTask CompleteAsync(CancellationToken cancellationToken)
        {
            IsComplete = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
