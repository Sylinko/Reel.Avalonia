using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Reel.Avalonia.Capture;

namespace Reel.Avalonia.Tests.Shots;

public sealed class HeadlessFrameSourceTests
{
    [AvaloniaTest]
    public void Capture_WhenOnlyTheCompositorAnimates_MatchesEveryDrawAndSkipsIdleTicks()
    {
        var stage = new Border { Background = Brushes.Black };
        var window = CreateWindow(stage);
        var frames = new List<Sample>();
        using var source = new HeadlessFrameSource(window, frame => frames.Add(new Sample(frame)));
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Assert.That(frames, Is.Not.Empty);
            frames.Clear();

            // Once attached, the animation advances on compositor ticks alone.
            var animation = new MovingBar();
            var root = ElementComposition.GetElementVisual(stage);
            Assert.That(root, Is.Not.Null);
            var visual = root.Compositor.CreateCustomVisual(animation);
            visual.Size = new Vector(64, 32);
            var start = Stopwatch.GetTimestamp();
            ElementComposition.SetElementChildVisual(stage, visual);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(12);
            var end = Stopwatch.GetTimestamp();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(animation.DrawTimes, Has.Count.EqualTo(8));
                Assert.That(frames.Select(frame => frame.CompositionTime), Is.EqualTo(animation.DrawTimes));
                Assert.That(frames.Select(frame => frame.CaptureTimestamp), Is.Ordered);
            }
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(frame.CaptureTimestamp, Is.InRange(start, end));
                    Assert.That(frame.Size, Is.EqualTo(new PixelSize(64, 32)));
                    Assert.That(frame.Alpha, Is.EqualTo(AlphaFormat.Premul));
                }
                for (var cell = 0; cell < 8; cell++)
                {
                    Assert.That(frame.GreenAt(8 * cell + 4, 16), Is.EqualTo(cell == i ? 255 : 0));
                }
            }

            AvaloniaHeadlessPlatform.ForceRenderTimerTick(5);
            Assert.That(frames, Has.Count.EqualTo(8));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Attach_WhenDetachedBeforeShow_RestoresTheSurfaceForTheNextRecorder()
    {
        var window = CreateWindow(new Border { Background = Brushes.Lime });
        try
        {
            using (new HeadlessFrameSource(window, _ => { }))
            {
                Assert.Throws<InvalidOperationException>(() =>
                {
                    using var duplicate = new HeadlessFrameSource(window, _ => { });
                });
            }

            var frames = new List<Sample>();
            using var source = new HeadlessFrameSource(window, frame => frames.Add(new Sample(frame)));
            window.Show();
            using var published = window.CaptureRenderedFrame();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(published, Is.Not.Null);
                Assert.That(frames, Is.Not.Empty);
            }
            Assert.That(frames[^1].GreenAt(32, 16), Is.EqualTo(255));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Capture_WhenDetached_LeavesTheWindowRenderingWithoutFurtherCallbacks()
    {
        var stage = new Border { Background = Brushes.Black };
        var window = CreateWindow(stage);
        var count = 0;
        try
        {
            using (new HeadlessFrameSource(window, _ => count++))
            {
                window.Show();
                using var initial = window.CaptureRenderedFrame();
                Assert.That(count, Is.Positive);
            }

            var previous = count;
            stage.Background = Brushes.White;
            using var updated = window.CaptureRenderedFrame();
            Assert.That(updated, Is.Not.Null);
            using var buffer = updated.Lock();
            var center = 16 * buffer.RowBytes + 32 * 4;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Marshal.ReadByte(buffer.Address, center + 1), Is.EqualTo(255));
                Assert.That(count, Is.EqualTo(previous));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Capture_WhenWindowHasRenderedAndIsHidden_RejectsLateAttachment()
    {
        var window = CreateWindow(new Border());
        try
        {
            window.Show();
            using var frame = window.CaptureRenderedFrame();
            Assert.That(frame, Is.Not.Null);
            window.Hide();
            Assert.Throws<InvalidOperationException>(() =>
            {
                using var source = new HeadlessFrameSource(window, _ => { });
            });
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Capture_WhenConsumerThrows_PublishesTheBufferAndReportsFailureOnDispose()
    {
        var window = CreateWindow(new Border { Background = Brushes.White });
        var failure = new InvalidOperationException("Sink failed");
        var count = 0;
        using var source = new HeadlessFrameSource(window, _ =>
        {
            count++;
            throw failure;
        });
        try
        {
            window.Show();
            using var published = window.CaptureRenderedFrame();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(published, Is.Not.Null);
                Assert.That(count, Is.EqualTo(1));
            }
            Assert.That(Assert.Throws<InvalidOperationException>(source.Dispose), Is.SameAs(failure));
        }
        finally
        {
            window.Close();
        }
    }

    private static Window CreateWindow(Border stage)
    {
        return new Window
        {
            Width = 64,
            Height = 32,
            WindowDecorations = WindowDecorations.None,
            Content = stage
        };
    }

    private sealed class MovingBar : CompositionCustomVisualHandler
    {
        public List<TimeSpan> DrawTimes { get; } = [];

        public override void OnAnimationFrameUpdate() => Invalidate();

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            drawingContext.FillRectangle(Brushes.White, new Rect(8 * DrawTimes.Count, 0, 8, 32));
            DrawTimes.Add(CompositionNow);
            if (DrawTimes.Count < 8)
            {
                RegisterForNextAnimationFrameUpdate();
            }
        }
    }

    // Copy before returning to the renderer. The tests read the samples only after all
    // draws are complete, including on hosts that recycle their framebuffer storage.
    private sealed class Sample
    {
        public TimeSpan CompositionTime { get; }
        public long CaptureTimestamp { get; }
        public PixelSize Size { get; }
        public AlphaFormat Alpha { get; }

        private readonly byte[] _pixels;
        private readonly int _rowBytes;

        public Sample(RenderedFrame frame)
        {
            CompositionTime = frame.CompositionTime;
            CaptureTimestamp = frame.CaptureTimestamp;
            Size = frame.Size;
            Alpha = frame.AlphaFormat;
            _rowBytes = frame.RowBytes;
            _pixels = [.. frame.Pixels];
        }

        public byte GreenAt(int x, int y) => _pixels[y * _rowBytes + x * 4 + 1];
    }
}
