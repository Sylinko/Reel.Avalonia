using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Reel.Avalonia.Internals;

namespace Reel.Avalonia.Capture;

/// <summary>
/// Observes one headless window from before its first Show. The renderer still draws
/// into the platform's own framebuffer and the platform still publishes it on unlock.
/// Use Skia with UseHeadlessDrawing = false. Attach and dispose on the UI thread.
/// Consumers run synchronously under the framebuffer lock and must not wait for the UI thread.
/// </summary>
internal sealed class HeadlessFrameSource : IDisposable
{
    public Compositor Compositor => _surface.Compositor;

    private readonly HeadlessSurface _surface;
#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private FrameConsumer? _consumer;
    private ExceptionDispatchInfo? _failure;
    private bool _hasReportedFailure;

    public HeadlessFrameSource(Window window, FrameConsumer consumer)
    {
        Dispatcher.UIThread.VerifyAccess();
        _consumer = consumer;
        _surface = new HeadlessSurface(window, ObserveLock);
    }

    // A consumer failure stops capture. Never let a failed observation look
    // like a legitimate sequence of unchanged frames in a fixed-step shot.
    public void ThrowIfFailed()
    {
        lock (_gate)
        {
            if (_failure == null) return;
            if (_hasReportedFailure)
            {
                throw new InvalidOperationException(
                    "Framebuffer capture stopped after a previous error. Attach a new recorder to a new window.",
                    _failure.SourceException);
            }
            _hasReportedFailure = true;
            _failure.Throw();
        }
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        _surface.Dispose();

        // A cached target may outlive the subscription. Wait for an in-flight callback
        // and drop its reference even if that target is never recreated.
        lock (_gate)
        {
            _consumer = null;
            if (_hasReportedFailure) return;
            _hasReportedFailure = true;
            _failure?.Throw();
        }
    }

    private ILockedFramebuffer ObserveLock(ILockedFramebuffer buffer) =>
        Volatile.Read(ref _consumer) == null ? buffer : new ObservedLock(buffer, this);

    private void Observe(ILockedFramebuffer buffer)
    {
        var timestamp = Stopwatch.GetTimestamp();
        lock (_gate)
        {
            try
            {
                _consumer?.Invoke(new RenderedFrame(buffer, AvaloniaInternals.CompositionTime(Compositor), timestamp));
            }
            catch (Exception error)
            {
                // Never let a failed sink interrupt Avalonia's render loop or prevent publication.
                _failure = ExceptionDispatchInfo.Capture(error);
                _consumer = null;
            }
        }
    }

    private sealed class ObservedLock(ILockedFramebuffer buffer, HeadlessFrameSource source) : ILockedFramebuffer
    {
        public IntPtr Address => buffer.Address;
        public PixelSize Size => buffer.Size;
        public int RowBytes => buffer.RowBytes;
        public Vector Dpi => buffer.Dpi;
        public PixelFormat Format => buffer.Format;
        public AlphaFormat AlphaFormat => buffer.AlphaFormat;

        private bool _isDisposed;

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            try
            {
                source.Observe(buffer);
            }
            finally
            {
                buffer.Dispose();
            }
        }
    }
}
