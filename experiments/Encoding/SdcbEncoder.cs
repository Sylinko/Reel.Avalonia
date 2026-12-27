using System.Runtime.InteropServices;
using Sdcb.FFmpeg.Codecs;
using Sdcb.FFmpeg.Formats;
using Sdcb.FFmpeg.Raw;
using Sdcb.FFmpeg.Utils;

namespace Reel.Avalonia.Experiments.Encoding;

// Use Sdcb's managed wrappers for the codec, frame and muxer.
internal sealed unsafe class SdcbEncoder : INativeEncoder
{
    // av_buffer_create stores a function pointer, not the delegate. Keep it alive for all frames.
    private static readonly av_buffer_create_free ReleaseBorrowed = static (_, _) => { };

    private static readonly av_buffer_create_free ReleasePinned = static (owner, _) => GCHandle.FromIntPtr((nint)owner).Free();

    private readonly FormatContext _format;
    private readonly IOContext _io;
    private readonly MediaStream _stream;
    private readonly CodecContext _encoder;
    private readonly Frame _frame;
    private readonly Frame? _input;
    private readonly Packet _packet;
    private readonly byte*[] _source = new byte*[4];
    private readonly int[] _strides = new int[4];
    private readonly byte*[] _planes = new byte*[4];
    private readonly int[] _lines = new int[4];
    private SwsContext* _scaler;

    public SdcbEncoder(string path, int width, int height, int fps, int scaleThreads = 0, NvencProfile? nvenc = null)
    {
        ffmpeg.av_log_set_level((int)LogLevel.Error);
        var name = nvenc == null ? "libx264" : "h264_nvenc";
        var codec = Codec.FindEncoderByName(name) ?? throw new InvalidOperationException($"Missing {name}.");
        var isDirect = nvenc?.DirectRgba == true;
        try
        {
            _format = FormatContext.AllocOutput(formatName: "mp4", fileName: path);
            _stream = _format.NewStream(codec);
            _encoder = new CodecContext(codec)
            {
                Width = width,
                Height = height,
                PixelFormat = isDirect ? AVPixelFormat.Rgba : AVPixelFormat.Yuv420p,
                Colorspace = isDirect ? AVColorSpace.Bt470bg : AVColorSpace.Bt709,
                TimeBase = new AVRational(1, fps),
                Framerate = new AVRational(fps, 1)
            };
            // Preserve the libx264 defaults (notably closed GOP) when adding the MP4 header flag.
            _encoder.Flags |= AV_CODEC_FLAG.GlobalHeader;
            using var options = new MediaDictionary();
            if (nvenc == null) options.Add("crf", "16");
            else
            {
                _encoder.BitRate = 0;
                _encoder.ColorRange = AVColorRange.Mpeg;
                foreach (var (key, value) in nvenc.Options) options.Add(key, value);
            }
            _encoder.Open(codec, options);
            var parameters = _stream.Codecpar ?? throw new InvalidOperationException("No video stream parameters.");
            parameters.CopyFrom(_encoder);
            _stream.TimeBase = _encoder.TimeBase;
            _stream.AvgFrameRate = _encoder.Framerate;
            _io = IOContext.OpenWrite(path);
            _format.Pb = _io;
            using var mux = new MediaDictionary { { "movflags", "+faststart" } };
            _format.WriteHeader(mux);

            _frame = isDirect ? new Frame() : Frame.CreateVideo(width, height, AVPixelFormat.Yuv420p);
            _packet = new Packet();
            _strides[0] = checked(width * 4);
            if (isDirect) return;
            if (scaleThreads > 0)
            {
                _input = new Frame();
                _scaler = ffmpeg.sws_alloc_context();
                if (_scaler == null) throw new InvalidOperationException("Cannot allocate the RGBA scaler.");
                Set("srcw", width);
                Set("srch", height);
                Set("dstw", width);
                Set("dsth", height);
                Set("src_format", (int)AVPixelFormat.Rgba);
                Set("dst_format", (int)AVPixelFormat.Yuv420p);
                Set("sws_flags", (int)SWS.Bicubic);
                Set("threads", scaleThreads);
                if (ffmpeg.sws_init_context(_scaler, null, null) < 0) throw new InvalidOperationException("Cannot initialize the RGBA scaler.");

                void Set(string name, int value)
                {
                    if (ffmpeg.av_opt_set_int(_scaler, name, value, 0) < 0)
                        throw new InvalidOperationException($"Invalid swscale option: {name}={value}.");
                }
            }
            else
            {
                _scaler = ffmpeg.sws_getContext(width, height, AVPixelFormat.Rgba,
                    width, height, AVPixelFormat.Yuv420p, (int)SWS.Bicubic, null, null, null);
                if (_scaler == null) throw new InvalidOperationException("Cannot create the RGBA scaler.");
            }
            var matrix = ffmpeg.sws_getCoefficients((int)SWS_CS.Itu709);
            if (ffmpeg.sws_setColorspaceDetails(_scaler, matrix, 1, matrix, 0, 0, 1 << 16, 1 << 16) < 0)
                throw new InvalidOperationException("Cannot set the BT.709 matrix.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Write(byte[] rgba, int index)
    {
        if (rgba.Length != checked(_strides[0] * _encoder.Height)) throw new ArgumentException("Unexpected RGBA size.", nameof(rgba));
        if (_scaler == null)
        {
            SendRgba(rgba, index);
            return;
        }

        // A delayed encoder can keep a reference. MakeWritable may replace the backing planes.
        _frame.MakeWritable();
        if (_input == null) ScaleRows(rgba);
        else ScaleFrame(rgba, _input);

        _frame.Pts = index;
        _frame.Duration = 1;
        _encoder.SendFrame(_frame);
        Drain();
    }

    private void SendRgba(byte[] rgba, int index)
    {
        // A codec can retain a reference. The AVBuffer owns the pin until its final release.
        var pin = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        var pixels = (byte*)pin.AddrOfPinnedObject();
        var buffer = ffmpeg.av_buffer_create(pixels, (ulong)rgba.Length, ReleasePinned, (void*)GCHandle.ToIntPtr(pin), ffmpeg.AV_BUFFER_FLAG_READONLY);
        if (buffer == null)
        {
            pin.Free();
            throw new OutOfMemoryException();
        }
        _frame.Buf[0] = (nint)buffer;
        try
        {
            _frame.Data[0] = (nint)pixels;
            _frame.Linesize[0] = _strides[0];
            _frame.Format = (int)AVPixelFormat.Rgba;
            _frame.Width = _encoder.Width;
            _frame.Height = _encoder.Height;
            _frame.Pts = index;
            _frame.Duration = 1;
            _encoder.SendFrame(_frame);
            Drain();
        }
        finally
        {
            _frame.Unref();
        }
    }

    private void ScaleRows(ReadOnlySpan<byte> rgba)
    {
        for (var i = 0; i < 3; i++)
        {
            _planes[i] = (byte*)_frame.Data[i];
            _lines[i] = _frame.Linesize[i];
        }
        fixed (byte* pixels = rgba)
        {
            _source[0] = pixels;
            var lines = ffmpeg.sws_scale(_scaler, _source, _strides, 0, _frame.Height, _planes, _lines);
            _source[0] = null;
            if (lines != _frame.Height) throw new InvalidOperationException($"Incomplete conversion: {lines} lines.");
        }
    }

    private void ScaleFrame(ReadOnlySpan<byte> rgba, Frame input)
    {
        // FFmpeg references a source buffer when distributing slices to workers.
        // sws_scale_frame joins those workers; release our reference before unpinning.
        fixed (byte* pixels = rgba)
        {
            try
            {
                var buffer = ffmpeg.av_buffer_create(pixels, (ulong)rgba.Length, ReleaseBorrowed, null, ffmpeg.AV_BUFFER_FLAG_READONLY);
                if (buffer == null) throw new OutOfMemoryException("Cannot wrap the borrowed RGBA frame.");
                input.Buf[0] = (nint)buffer;
                input.Data[0] = (nint)pixels;
                input.Linesize[0] = _strides[0];
                input.Width = _frame.Width;
                input.Height = _frame.Height;
                input.Format = (int)AVPixelFormat.Rgba;
                if (ffmpeg.sws_scale_frame(_scaler, _frame, input) < 0)
                    throw new InvalidOperationException("Cannot convert the RGBA frame.");
            }
            finally
            {
                input.Unref();
            }
        }
    }

    public void Complete()
    {
        _encoder.SendFrame(null);
        if (Drain() != CodecResult.EOF) throw new InvalidOperationException("Encoder did not flush.");
        _format.WriteTrailer();
    }

    private CodecResult Drain()
    {
        CodecResult result;
        while ((result = _encoder.ReceivePacket(_packet)) == CodecResult.Success)
        {
            _packet.RescaleTimestamp(_encoder.TimeBase, _stream.TimeBase);
            _packet.StreamIndex = _stream.Index;
            _format.InterleavedWritePacket(_packet);
        }
        return result;
    }

    public void Dispose()
    {
        ffmpeg.sws_freeContext(_scaler);
        _scaler = null;
        _packet?.Dispose();
        _input?.Dispose();
        _frame?.Dispose();
        _encoder?.Dispose();
        _io?.Dispose();
        _format?.Dispose();
    }
}
