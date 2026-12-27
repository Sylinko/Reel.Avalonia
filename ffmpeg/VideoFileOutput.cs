using Avalonia;
using Avalonia.Media;

namespace Reel.Avalonia;

/// <summary>
/// One constant-rate, single-file writer. Subclasses write only to Temporary and close the
/// file in FinishAsync. Reel validates frames, optionally pads and flattens, publishes
/// without overwriting, and removes abandoned output on disposal.
/// </summary>
public abstract class VideoFileOutput : IFrameOutput
{
    /// <inheritdoc />
    public string ReportPath { get; }

    /// <summary>Private staging path beside the destination, retaining its file extension.</summary>
    protected string Temporary { get; }

    /// <summary>Dimensions of the pixels passed to the writer, including padding.</summary>
    protected PixelSize CodedSize { get; private set; }

    /// <summary>Output rate established on the first write.</summary>
    protected int Fps { get; private set; }

    /// <summary>Number of completed writes, excluding the one in progress.</summary>
    protected int FrameCount { get; private set; }

    private readonly string _destination;
    private readonly Color? _background;
    private readonly bool _padToEven;
    private byte[]? _scratch;
    private PixelSize _sourceSize;
    private bool _isClosed;
    private bool _isStarted;
    private bool _isDisposed;

    /// <summary>
    /// Choose a fresh file. A null background keeps straight alpha; an opaque color
    /// flattens the frame. Optional padding adds at most one column and one row.
    /// </summary>
    protected VideoFileOutput(string path, Color? background = null, bool padToEven = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (background is { A: not 255 })
        {
            throw new ArgumentException("The video background must be opaque.", nameof(background));
        }

        _destination = Path.GetFullPath(path);
        if (Path.Exists(_destination)) throw new IOException($"Refusing to overwrite {_destination}.");
        ReportPath = Path.ChangeExtension(_destination, ".reel.json");
        Temporary = Path.ChangeExtension(_destination, $"{Guid.NewGuid():N}.partial{Path.GetExtension(_destination)}");
        _background = background;
        _padToEven = padToEven;
    }

    /// <inheritdoc />
    public async ValueTask WriteAsync(VideoFrame frame, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isClosed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (frame.Index != FrameCount || frame.Fps <= 0 || frame.Size.Width <= 0 || frame.Size.Height <= 0 ||
            frame.Pixels.Length != checked(frame.Size.Width * frame.Size.Height * 4))
        {
            throw new ArgumentException($"Expected RGBA8 frame {FrameCount} at a positive frame rate.", nameof(frame));
        }

        if (!_isStarted)
        {
            _sourceSize = frame.Size;
            CodedSize = _padToEven
                ? new PixelSize(_sourceSize.Width + _sourceSize.Width % 2, _sourceSize.Height + _sourceSize.Height % 2)
                : _sourceSize;
            Fps = frame.Fps;
            Directory.CreateDirectory(Path.GetDirectoryName(_destination)!);
            _isStarted = true;
        }
        else if (_sourceSize != frame.Size || Fps != frame.Fps)
        {
            throw new ArgumentException("Video size and frame rate must stay constant.", nameof(frame));
        }

        try
        {
            await WriteFrameAsync(Prepare(frame.Pixels), frame.Index, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            FrameCount++;
        }
        catch
        {
            // A failed pipe or codec may already have accepted part of the frame.
            _isClosed = true;
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isClosed, this);
        _isClosed = true;
        cancellationToken.ThrowIfCancellationRequested();
        if (FrameCount == 0) throw new InvalidOperationException("Cannot encode an empty video.");

        await FinishAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(Temporary) || new FileInfo(Temporary).Length == 0)
        {
            throw new IOException("The encoder did not produce a video.");
        }
        File.Move(Temporary, _destination);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _isClosed = true;
        try
        {
            await CloseAsync().ConfigureAwait(false);
        }
        finally
        {
            _scratch = null;
            if (_isStarted) File.Delete(Temporary);
        }
    }

    /// <summary>Borrow one packed RGBA8 frame until the returned operation completes. Do not retain the memory.</summary>
    protected abstract ValueTask WriteFrameAsync(ReadOnlyMemory<byte> pixels, int index, CancellationToken token);

    /// <summary>Drain the stream and close the staging file before publication.</summary>
    protected abstract ValueTask FinishAsync(CancellationToken token);

    /// <summary>Release owned resources on disposal, even if there were no writes or an operation failed.</summary>
    protected abstract ValueTask CloseAsync();

    private ReadOnlyMemory<byte> Prepare(ReadOnlyMemory<byte> pixels)
    {
        // Keep the common even, opaque case allocation-free. Neither a transparent
        // frame nor the padding of an odd one may change the recorder's borrowed bytes.
        var source = pixels.Span;
        var background = _background.GetValueOrDefault();
        var first = _background.HasValue ? 0 : source.Length;
        while (first < source.Length && source[first + 3] == 255)
        {
            first += 4;
        }
        if (first == source.Length && CodedSize == _sourceSize) return pixels;

        var stride = _sourceSize.Width * 4;
        var padded = CodedSize.Width * 4;
        if (_scratch == null)
        {
            _scratch = new byte[checked(padded * CodedSize.Height)];
            // Padding is constant throughout the take. Row copies below never touch it.
            for (var i = 0; i < _scratch.Length; i += 4)
            {
                _scratch[i] = background.R;
                _scratch[i + 1] = background.G;
                _scratch[i + 2] = background.B;
                _scratch[i + 3] = background.A;
            }
        }
        for (var y = 0; y < _sourceSize.Height; y++)
        {
            var row = _scratch.AsSpan(y * padded, stride);
            source.Slice(y * stride, stride).CopyTo(row);
            for (var i = Math.Max(0, first - y * stride); i < row.Length; i += 4)
            {
                var alpha = row[i + 3];
                if (alpha == 255) continue;
                row[i] = Blend(row[i], background.R, alpha);
                row[i + 1] = Blend(row[i + 1], background.G, alpha);
                row[i + 2] = Blend(row[i + 2], background.B, alpha);
                row[i + 3] = 255;
            }
        }
        return _scratch;
    }

    private static byte Blend(byte value, byte matte, byte alpha) =>
        (byte)((value * alpha + matte * (255 - alpha) + 127) / 255);
}
