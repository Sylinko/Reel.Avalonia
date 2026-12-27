using System.Buffers.Binary;
using System.IO.Compression;
using Avalonia.Media.Imaging;

// Outputs is a source grouping; callers use the same namespace for shots and destinations.
// ReSharper disable once CheckNamespace
namespace Reel.Avalonia;

/// <summary>
/// A lossless sequence of numbered PNG frames, including alpha.
/// </summary>
public static class PngSequence
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>
    /// Writes frame-000000.png, frame-000001.png and so on to a new directory.
    /// The destination must not already exist. Frames are published together when
    /// the take completes, then Reel writes take.reel.json in the same directory.
    /// </summary>
    public static IFrameOutput ToDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return Path.Exists(destination)
            ? throw new IOException($"Use a new directory for the PNG sequence: {destination}")
            : new Output(destination);
    }

    /// <summary>
    /// Draw the selected frames from a completed Reel sequence into take.review.png inside
    /// its directory. Requires an initialized Avalonia renderer. Returns the new file's full path.
    /// </summary>
    public static string SaveContactSheet(Take take, string directory) =>
        SaveContactSheet(ReviewPlan.FromTake(take), directory);

    /// <summary>
    /// Draw a review from a completed sequence without its original recorder. The destination
    /// defaults to take.review.png in the sequence directory. Requires an Avalonia renderer.
    /// </summary>
    public static string SaveContactSheet(ReviewPlan plan, string directory, string? outputPath = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var folder = Path.GetFullPath(directory);
        var path = outputPath == null ? Path.Combine(folder, "take.review.png") : Path.GetFullPath(outputPath);
        using var sheet = new ContactSheet(plan, path);
        foreach (var frame in plan.Review.KeyFrames)
        {
            using var image = new Bitmap(Path.Combine(folder, $"frame-{frame.Index:D6}.png"));
            sheet.Draw(image);
        }
        return sheet.Save();
    }

    private sealed class Output(string destination) : IFrameOutput
    {
        public string ReportPath { get; } = Path.Combine(destination, "take.reel.json");

        private readonly string _staging = $"{destination}.{Guid.NewGuid():N}.partial";
        private readonly MemoryStream _compressed = new();
        private int _count;
        private bool _isClosed;

        public ValueTask WriteAsync(VideoFrame frame, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (frame.Index != _count || frame.Size.Width <= 0 || frame.Size.Height <= 0 ||
                frame.Pixels.Length != checked(frame.Size.Width * frame.Size.Height * 4))
            {
                throw new ArgumentException($"Expected packed RGBA8 pixels for frame {_count}.", nameof(frame));
            }

            // Compress the packed bytes directly: Bitmap.Save can discard RGB
            // under zero alpha, even when handed an unpremultiplied bitmap.
            _compressed.SetLength(0);
            using (var encoder = new ZLibStream(_compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                var stride = frame.Size.Width * 4;
                for (var y = 0; y < frame.Size.Height; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    encoder.WriteByte(0); // No scanline filter.
                    encoder.Write(frame.Pixels.Span.Slice(y * stride, stride));
                }
            }

            if (_count == 0)
            {
                Directory.CreateDirectory(_staging);
            }

            using var file = new FileStream(FramePath(_count), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            _count++;
            file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
            Span<byte> header = stackalloc byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, frame.Size.Width);
            BinaryPrimitives.WriteInt32BigEndian(header[4..], frame.Size.Height);
            header[8] = 8;
            header[9] = 6; // RGBA
            header[10..].Clear();
            WriteChunk(file, "IHDR"u8, header);
            WriteChunk(file, "IDAT"u8, _compressed.GetBuffer().AsSpan(0, (int)_compressed.Length));
            WriteChunk(file, "IEND"u8, []);
            return ValueTask.CompletedTask;
        }

        public ValueTask CompleteAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (_count == 0)
            {
                throw new InvalidOperationException("Cannot publish an empty PNG sequence.");
            }

            Directory.Move(_staging, destination);
            _isClosed = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _compressed.Dispose();
            if (!_isClosed && Directory.Exists(_staging))
            {
                for (var i = 0; i < _count; i++)
                {
                    File.Delete(FramePath(i));
                }
                Directory.Delete(_staging);
            }
            _isClosed = true;
            return ValueTask.CompletedTask;
        }

        private string FramePath(int index) => Path.Combine(_staging, $"frame-{index:D6}.png");

        // PNG CRC-32 covers the type and payload but not the length.
        private static void WriteChunk(Stream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word, payload.Length);
            file.Write(word);
            file.Write(type);
            file.Write(payload);
            var crc = UpdateCrc(UpdateCrc(uint.MaxValue, type), payload);
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            file.Write(word);
        }
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc = CrcTable[(byte)(crc ^ value)] ^ crc >> 8;
        }
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var i = 0; i < table.Length; i++)
        {
            var value = (uint)i;
            for (var bit = 0; bit < 8; bit++)
            {
                var polynomial = (value & 1) == 0 ? 0u : 0xedb88320u;
                value = value >> 1 ^ polynomial;
            }
            table[i] = value;
        }
        return table;
    }
}
