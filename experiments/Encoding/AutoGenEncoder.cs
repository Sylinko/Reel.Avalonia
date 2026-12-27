using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Av = FFmpeg.AutoGen.ffmpeg;

namespace Reel.Avalonia.Experiments.Encoding;

// Single-owner, synchronous probe. The experiment supplies fixed even dimensions and opaque RGBA8.
// Load from the Sdcb runtime asset folder, never the FFmpeg installation on PATH.
internal sealed unsafe class AutoGenEncoder : INativeEncoder
{
    // Keep the delegate alive while libavutil holds a reference; the GC owns the bytes.
    private static readonly av_buffer_create_free ReleaseBorrowed = static (_, _) => { };

    private static readonly av_buffer_create_free ReleasePinned = static (owner, _) => GCHandle.FromIntPtr((nint)owner).Free();

    private readonly byte*[] _source = new byte*[4];
    private readonly int[] _stride = new int[4];
    private readonly byte*[] _planes = new byte*[4];
    private readonly int[] _lines = new int[4];
    private AVFormatContext* _output;
    private AVCodecContext* _codec;
    private AVStream* _stream;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private AVFrame* _input;
    private SwsContext* _converter;

    public AutoGenEncoder(string path, int width, int height, int fps, int scaleThreads, NvencProfile? nvenc = null)
    {
        Av.RootPath = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");
        Av.av_log_set_level(Av.AV_LOG_ERROR);
        try
        {
            AVFormatContext* output = null;
            Check(Av.avformat_alloc_output_context2(&output, null, "mp4", path));
            _output = output;
            var name = nvenc == null ? "libx264" : "h264_nvenc";
            var encoder = Av.avcodec_find_encoder_by_name(name);
            if (encoder == null) throw new InvalidOperationException($"Missing {name}.");
            _stream = Av.avformat_new_stream(_output, null);
            _codec = Av.avcodec_alloc_context3(encoder);
            _packet = Av.av_packet_alloc();
            _frame = Av.av_frame_alloc();
            if (_stream == null || _codec == null || _packet == null || _frame == null) throw new OutOfMemoryException();

            _codec->width = width;
            _codec->height = height;
            var isDirect = nvenc?.DirectRgba == true;
            _codec->pix_fmt = isDirect ? AVPixelFormat.AV_PIX_FMT_RGBA : AVPixelFormat.AV_PIX_FMT_YUV420P;
            _codec->colorspace = isDirect ? AVColorSpace.AVCOL_SPC_BT470BG : AVColorSpace.AVCOL_SPC_BT709;
            _codec->time_base = new AVRational { num = 1, den = fps };
            _codec->framerate = new AVRational { num = fps, den = 1 };
            _codec->flags |= Av.AV_CODEC_FLAG_GLOBAL_HEADER;
            if (nvenc == null) Check(Av.av_opt_set(_codec->priv_data, "crf", "16", 0));
            else
            {
                _codec->bit_rate = 0;
                _codec->color_range = AVColorRange.AVCOL_RANGE_MPEG;
                foreach (var (key, value) in nvenc.Options)
                    Check(Av.av_opt_set(_codec->priv_data, key, value, 0));
            }
            Check(Av.avcodec_open2(_codec, encoder, null));
            _stream->time_base = _codec->time_base;
            _stream->avg_frame_rate = _codec->framerate;
            Check(Av.avcodec_parameters_from_context(_stream->codecpar, _codec));

            Check(Av.avio_open(&_output->pb, path, Av.AVIO_FLAG_WRITE));
            Check(Av.av_opt_set(_output->priv_data, "movflags", "+faststart", 0));
            Check(Av.avformat_write_header(_output, null));
            _stride[0] = checked(width * 4);
            if (isDirect) return;

            _frame->width = width;
            _frame->height = height;
            _frame->format = (int)_codec->pix_fmt;
            Check(Av.av_frame_get_buffer(_frame, 32));
            if (scaleThreads == 0)
            {
                _converter = Av.sws_getContext(width, height, AVPixelFormat.AV_PIX_FMT_RGBA, width, height,
                    _codec->pix_fmt, Av.SWS_BICUBIC, null, null, null);
                if (_converter == null) throw new InvalidOperationException("Cannot create RGBA to YUV converter.");
            }
            else
            {
                _input = Av.av_frame_alloc();
                _converter = Av.sws_alloc_context();
                if (_input == null || _converter == null) throw new OutOfMemoryException();
                Set("srcw", width);
                Set("srch", height);
                Set("dstw", width);
                Set("dsth", height);
                Set("src_format", (int)AVPixelFormat.AV_PIX_FMT_RGBA);
                Set("dst_format", (int)_codec->pix_fmt);
                Set("sws_flags", Av.SWS_BICUBIC);
                Set("threads", scaleThreads);
                Check(Av.sws_init_context(_converter, null, null));

                void Set(string name, int value) => Check(Av.av_opt_set_int(_converter, name, value, 0));
            }
            var matrix = *(int_array4*)Av.sws_getCoefficients(Av.SWS_CS_ITU709);
            Check(Av.sws_setColorspaceDetails(_converter, in matrix, 1, in matrix, 0, 0, 1 << 16, 1 << 16));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Write(byte[] rgba, int index)
    {
        if (rgba.Length != checked(_stride[0] * _codec->height)) throw new ArgumentException("Unexpected RGBA size.", nameof(rgba));
        if (_converter == null)
        {
            SendRgba(rgba, index);
            return;
        }
        Check(Av.av_frame_make_writable(_frame));
        fixed (byte* pixels = rgba)
        {
            if (_input == null)
            {
                for (var i = 0u; i < 3; i++)
                {
                    _planes[i] = _frame->data[i];
                    _lines[i] = _frame->linesize[i];
                }
                _source[0] = pixels;
                var rows = Av.sws_scale(_converter, _source, _stride, 0, _frame->height, _planes, _lines);
                _source[0] = null;
                if (rows != _frame->height) throw new InvalidOperationException($"Converted {rows} rows.");
            }
            else
            {
                // sws_scale_frame joins its slice workers before returning. Release the
                // borrowed frame while the source is still pinned, including on failure.
                var buffer = Av.av_buffer_create(pixels, (ulong)rgba.Length, ReleaseBorrowed, null, Av.AV_BUFFER_FLAG_READONLY);
                if (buffer == null) throw new OutOfMemoryException();
                _input->buf[0] = buffer;
                try
                {
                    _input->data[0] = pixels;
                    _input->linesize[0] = _stride[0];
                    _input->format = (int)AVPixelFormat.AV_PIX_FMT_RGBA;
                    _input->width = _frame->width;
                    _input->height = _frame->height;
                    Check(Av.sws_scale_frame(_converter, _frame, _input));
                }
                finally
                {
                    Av.av_frame_unref(_input);
                }
            }
        }
        _frame->pts = index;
        _frame->duration = 1;
        Encode(_frame);
    }

    private void SendRgba(byte[] rgba, int index)
    {
        // The fixture is immutable. Transfer the pin to the buffer so a delayed
        // encoder may keep the reference after Write returns. This is not a GPU texture.
        var pin = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        var pixels = (byte*)pin.AddrOfPinnedObject();
        var buffer = Av.av_buffer_create(pixels, (ulong)rgba.Length, ReleasePinned, (void*)GCHandle.ToIntPtr(pin), Av.AV_BUFFER_FLAG_READONLY);
        if (buffer == null)
        {
            pin.Free();
            throw new OutOfMemoryException();
        }
        _frame->buf[0] = buffer;
        try
        {
            _frame->data[0] = pixels;
            _frame->linesize[0] = _stride[0];
            _frame->width = _codec->width;
            _frame->height = _codec->height;
            _frame->format = (int)_codec->pix_fmt;
            _frame->pts = index;
            _frame->duration = 1;
            Encode(_frame);
        }
        finally
        {
            Av.av_frame_unref(_frame);
        }
    }

    public void Complete()
    {
        Encode(null);
        Check(Av.av_write_trailer(_output));
        Check(Av.avio_closep(&_output->pb));
    }

    private void Encode(AVFrame* frame)
    {
        Check(Av.avcodec_send_frame(_codec, frame));
        while (true)
        {
            var result = Av.avcodec_receive_packet(_codec, _packet);
            if (frame != null && result == Av.AVERROR(Av.EAGAIN)) return;
            if (frame == null && result == Av.AVERROR_EOF) return;
            Check(result);
            _packet->stream_index = _stream->index;
            _packet->duration = 1;
            // The MP4 muxer can choose a different time base while writing the header.
            Av.av_packet_rescale_ts(_packet, _codec->time_base, _stream->time_base);
            Check(Av.av_interleaved_write_frame(_output, _packet));
        }
    }

    public void Dispose()
    {
        if (_converter != null) Av.sws_freeContext(_converter);
        _converter = null;
        fixed (AVFrame** p = &_input) Av.av_frame_free(p);
        fixed (AVFrame** p = &_frame) Av.av_frame_free(p);
        fixed (AVPacket** p = &_packet) Av.av_packet_free(p);
        fixed (AVCodecContext** p = &_codec) Av.avcodec_free_context(p);
        if (_output == null) return;
        if (_output->pb != null) Av.avio_closep(&_output->pb);
        Av.avformat_free_context(_output);
        _output = null;
    }

    private static void Check(int status)
    {
        if (status >= 0) return;
        var error = stackalloc byte[256];
        Av.av_strerror(status, error, 256);
        throw new InvalidOperationException($"FFmpeg {status}: {new string((sbyte*)error)}");
    }
}
