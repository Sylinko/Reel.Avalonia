using FFmpeg.AutoGen;
using Av = FFmpeg.AutoGen.ffmpeg;
using static Reel.Avalonia.NativeCodec;

namespace Reel.Avalonia;

// A single writer owns the codec and muxer. The output publishes the file only after
// Complete closes it; disposing an unfinished encoder never flushes or publishes it.
internal sealed unsafe class NativeEncoder : IDisposable
{
    private readonly AVStream* _stream;
    private readonly int _rowBytes;
    private readonly int _frameBytes;
    private AVFormatContext* _output;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _rgba;
    private AVFrame* _converted;
    private SwsContext* _converter;

    public NativeEncoder(
        string path, int width, int height, int fps, int scaleThreads, VideoSettings settings,
        NativeCodecConfiguration? configureCodec, NativeMuxerConfiguration? configureMuxer)
    {
        NativeCodec.EnsureLoaded();
        _rowBytes = checked(width * 4);
        _frameBytes = checked(_rowBytes * height);
        var encoder = settings.Encoder;
        var codec = Av.avcodec_find_encoder_by_name(encoder.Name);
        if (codec == null || codec->type != AVMediaType.AVMEDIA_TYPE_VIDEO)
        {
            throw new IOException($"FFmpeg video encoder '{encoder.Name}' is unavailable.");
        }

        var format = Av.av_get_pix_fmt(settings.PixelFormat);
        var descriptor = Av.av_pix_fmt_desc_get(format);
        if (descriptor == null || Av.sws_isSupportedOutput(format) == 0)
        {
            throw new ArgumentException($"Unsupported software pixel format '{settings.PixelFormat}'.");
        }
        if (settings.PreserveAlpha && (descriptor->flags & Av.AV_PIX_FMT_FLAG_ALPHA) == 0)
        {
            throw new ArgumentException($"'{settings.PixelFormat}' has no alpha plane.");
        }
        var matrix = settings.Matrix switch
        {
            "rgb" => AVColorSpace.AVCOL_SPC_RGB,
            "bt470bg" => AVColorSpace.AVCOL_SPC_BT470BG,
            _ => AVColorSpace.AVCOL_SPC_BT709
        };
        var range = settings.FullRange ? AVColorRange.AVCOL_RANGE_JPEG : AVColorRange.AVCOL_RANGE_MPEG;
        try
        {
            AVFormatContext* output = null;
            Check(Av.avformat_alloc_output_context2(&output, null, settings.Container, path), $"allocate {settings.Container} muxer");
            _output = output;
            _stream = Av.avformat_new_stream(_output, null);
            _codec = Av.avcodec_alloc_context3(codec);
            _packet = Av.av_packet_alloc();
            if (_stream == null || _codec == null || _packet == null) throw new OutOfMemoryException();

            _codec->width = width;
            _codec->height = height;
            _codec->pix_fmt = format;
            _codec->colorspace = matrix;
            _codec->color_range = range;
            _codec->time_base = new AVRational { num = 1, den = fps };
            _codec->framerate = new AVRational { num = fps, den = 1 };
            var needsHeader = (_output->oformat->flags & Av.AVFMT_GLOBALHEADER) != 0;
            if (needsHeader) _codec->flags |= Av.AV_CODEC_FLAG_GLOBAL_HEADER;
            Open(_codec, codec, encoder.Options, configureCodec);

            // Codec options must not change the layout or the one-tick-per-frame clock.
            if (_codec->width != width || _codec->height != height || _codec->pix_fmt != format ||
                _codec->time_base.num != 1 || _codec->time_base.den != fps ||
                _codec->framerate.num != fps || _codec->framerate.den != 1 ||
                _codec->colorspace != matrix || _codec->color_range != range ||
                needsHeader && (_codec->flags & Av.AV_CODEC_FLAG_GLOBAL_HEADER) == 0)
            {
                throw new InvalidOperationException($"Encoder '{encoder.Name}' changed the required frame layout, timing, color or header settings.");
            }

            _rgba = AllocateFrame(AVPixelFormat.AV_PIX_FMT_RGBA);
            if (format != AVPixelFormat.AV_PIX_FMT_RGBA)
            {
                _converted = AllocateFrame(format);
                InitializeScaler(scaleThreads, matrix, settings.FullRange);
            }

            _stream->time_base = _codec->time_base;
            _stream->avg_frame_rate = _codec->framerate;
            Check(Av.avcodec_parameters_from_context(_stream->codecpar, _codec), "copy video parameters");
            configureMuxer?.Invoke(_output);
            if (_output->nb_streams != 1 || _output->pb != null || (_output->oformat->flags & Av.AVFMT_NOFILE) != 0)
            {
                throw new InvalidOperationException("Reel requires one video stream and owns the single output file.");
            }
            Check(Av.avio_open(&_output->pb, path, Av.AVIO_FLAG_WRITE), "open temporary video");
            WriteHeader(_output, settings.MuxerOptions);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Write(ReadOnlyMemory<byte> rgba, int index)
    {
        ObjectDisposedException.ThrowIf(_output == null, this);
        if (rgba.Length != _frameBytes) throw new ArgumentException("Unexpected packed RGBA frame size.", nameof(rgba));

        // A delayed codec can retain references after Write. Copy the borrowed rows into
        // reusable, aligned FFmpeg storage; the recorder may recycle its pixels immediately.
        Check(Av.av_frame_make_writable(_rgba), "prepare RGBA frame");
        fixed (byte* pixels = rgba.Span)
        {
            Av.av_image_copy_plane(_rgba->data[0], _rgba->linesize[0], pixels, _rowBytes, _rowBytes, _rgba->height);
        }

        var frame = _rgba;
        if (_converter != null)
        {
            Check(Av.av_frame_make_writable(_converted), "prepare YUV frame");
            Check(Av.sws_scale_frame(_converter, _converted, _rgba), "convert RGBA to encoder format");
            frame = _converted;
        }

        // Some encoders (notably ProRes) take color metadata from each AVFrame,
        // not just from AVCodecContext or the container's stream parameters.
        frame->colorspace = _codec->colorspace;
        frame->color_range = _codec->color_range;
        frame->color_primaries = _codec->color_primaries;
        frame->color_trc = _codec->color_trc;
        frame->pts = index;
        frame->duration = 1;
        Encode(frame);
    }

    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_output == null, this);
        Encode(null);
        Check(Av.av_write_trailer(_output), "write video trailer");
        Check(Av.avio_closep(&_output->pb), "close video");
    }

    public void Dispose()
    {
        if (_converter != null) Av.sws_freeContext(_converter);
        _converter = null;
        fixed (AVFrame** rgba = &_rgba) Av.av_frame_free(rgba);
        fixed (AVFrame** yuv = &_converted) Av.av_frame_free(yuv);
        fixed (AVPacket** packet = &_packet) Av.av_packet_free(packet);
        fixed (AVCodecContext** codec = &_codec) Av.avcodec_free_context(codec);
        if (_output == null) return;
        if (_output->pb != null) Av.avio_closep(&_output->pb);
        Av.avformat_free_context(_output);
        _output = null;
    }

    private AVFrame* AllocateFrame(AVPixelFormat format)
    {
        var frame = Av.av_frame_alloc();
        if (frame == null) throw new OutOfMemoryException();
        frame->width = _codec->width;
        frame->height = _codec->height;
        frame->format = (int)format;
        var status = Av.av_frame_get_buffer(frame, 32);
        if (status < 0)
        {
            Av.av_frame_free(&frame);
            Check(status, "allocate video frame");
        }
        return frame;
    }

    private void InitializeScaler(int threads, AVColorSpace space, bool fullRange)
    {
        _converter = Av.sws_alloc_context();
        if (_converter == null) throw new OutOfMemoryException();
        Set("srcw", _rgba->width);
        Set("srch", _rgba->height);
        Set("dstw", _converted->width);
        Set("dsth", _converted->height);
        Set("src_format", _rgba->format);
        Set("dst_format", _converted->format);
        Set("sws_flags", Av.SWS_BICUBIC);
        Set("threads", threads);
        Check(Av.sws_init_context(_converter, null, null), "initialize RGBA converter");
        var coefficients = space == AVColorSpace.AVCOL_SPC_BT470BG ? Av.SWS_CS_ITU601 : Av.SWS_CS_ITU709;
        var matrix = *(int_array4*)Av.sws_getCoefficients(coefficients);
        Check(Av.sws_setColorspaceDetails(_converter, in matrix, 1, in matrix, fullRange ? 1 : 0, 0, 1 << 16, 1 << 16),
            "set video color conversion");

        void Set(string name, int value) => Check(Av.av_opt_set_int(_converter, name, value, 0), $"set scaler {name}");
    }

    private void Encode(AVFrame* frame)
    {
        Check(Av.avcodec_send_frame(_codec, frame), "submit video frame");
        while (true)
        {
            var status = Av.avcodec_receive_packet(_codec, _packet);
            if (frame != null && status == Av.AVERROR(Av.EAGAIN)) return;
            if (frame == null && status == Av.AVERROR_EOF) return;
            Check(status, "receive video packet");
            _packet->stream_index = _stream->index;
            _packet->duration = 1;
            // The muxer may choose a different time base during avformat_write_header.
            Av.av_packet_rescale_ts(_packet, _codec->time_base, _stream->time_base);
            Check(Av.av_interleaved_write_frame(_output, _packet), "write MP4 packet");
        }
    }
}
