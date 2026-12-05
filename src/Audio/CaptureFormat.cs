using System;
using NAudio.Wave;

namespace StereoSplitter
{
    enum CaptureSampleKind
    {
        Pcm16,
        Pcm24,
        Pcm32,
        Float32
    }

    /// <summary>
    /// 回环/校准共用的捕获格式识别与样本解码。
    /// WAVE_FORMAT_EXTENSIBLE 必须看 SubFormat，不能只凭 BitsPerSample 猜编码；
    /// 不支持的格式在启动预检与引擎装配处明确失败，不再进入混音后静默填零。
    /// </summary>
    sealed class CaptureFormat
    {
        static readonly Guid PcmSubFormat = new Guid("00000001-0000-0010-8000-00aa00389b71");
        static readonly Guid FloatSubFormat = new Guid("00000003-0000-0010-8000-00aa00389b71");

        CaptureFormat(WaveFormat source, CaptureSampleKind kind)
        {
            Source = source;
            Kind = kind;
        }

        public WaveFormat Source { get; private set; }
        public CaptureSampleKind Kind { get; private set; }
        public int SampleRate { get { return Source.SampleRate; } }
        public int Channels { get { return Source.Channels; } }
        public int BitsPerSample { get { return Source.BitsPerSample; } }
        public int BytesPerSample { get { return BitsPerSample / 8; } }
        public int BlockAlign { get { return Source.BlockAlign; } }
        public bool IsExtensible { get { return Source.Encoding == WaveFormatEncoding.Extensible; } }

        public string Description
        {
            get
            {
                string sample = Kind == CaptureSampleKind.Float32 ? "float32" : "PCM " + BitsPerSample + "bit";
                return SampleRate + "Hz / " + sample + " / " + Channels + "ch" +
                    (IsExtensible ? " / WaveFormatExtensible" : "");
            }
        }

        public static CaptureFormat Parse(WaveFormat format)
        {
            if (format == null) throw new AudioDeviceException("无法读取捕获设备的音频格式");

            WaveFormatEncoding encoding = format.Encoding;
            if (encoding == WaveFormatEncoding.Extensible)
            {
                var extensible = format as WaveFormatExtensible;
                if (extensible == null)
                    throw Unsupported(format, "Extensible 描述缺少 SubFormat");
                if (extensible.SubFormat == PcmSubFormat) encoding = WaveFormatEncoding.Pcm;
                else if (extensible.SubFormat == FloatSubFormat) encoding = WaveFormatEncoding.IeeeFloat;
                else throw Unsupported(format, "SubFormat=" + extensible.SubFormat);
            }

            CaptureSampleKind kind;
            if (encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
                kind = CaptureSampleKind.Float32;
            else if (encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 16)
                kind = CaptureSampleKind.Pcm16;
            else if (encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 24)
                kind = CaptureSampleKind.Pcm24;
            else if (encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 32)
                kind = CaptureSampleKind.Pcm32;
            else
                throw Unsupported(format, "仅支持 PCM 16/24/32bit、float32 及对应的 WaveFormatExtensible");

            if (format.SampleRate <= 0 || format.Channels <= 0)
                throw new AudioDeviceException("捕获格式参数无效: " + SafeDescription(format));
            int expectedAlign = format.Channels * (format.BitsPerSample / 8);
            if (format.BlockAlign != expectedAlign)
                throw new AudioDeviceException("捕获格式的帧对齐无效: " + SafeDescription(format) +
                    "，BlockAlign=" + format.BlockAlign + "，预期=" + expectedAlign);
            return new CaptureFormat(format, kind);
        }

        static AudioDeviceException Unsupported(WaveFormat format, string detail)
        {
            return new AudioDeviceException("不支持的捕获格式: " + SafeDescription(format) + "。" + detail +
                "。请在 Windows 声音设置中把捕获设备改为受支持的格式");
        }

        static string SafeDescription(WaveFormat format)
        {
            if (format == null) return "(未知)";
            return format.SampleRate + "Hz / " + format.Encoding + " / " +
                format.BitsPerSample + "bit / " + format.Channels + "ch";
        }

        /// <summary>把完整的交错帧解码为 [-1,1] 标度的 float；调用前已由 Parse 拒绝其它编码。</summary>
        public void Decode(byte[] data, int offset, int frames, float[] destination)
        {
            if (data == null) throw new ArgumentNullException("data");
            if (destination == null) throw new ArgumentNullException("destination");
            if (offset < 0) throw new ArgumentOutOfRangeException("offset");
            if (frames < 0) throw new ArgumentOutOfRangeException("frames");
            long sampleCountLong = (long)frames * Channels;
            long byteCount = (long)frames * BlockAlign;
            if (sampleCountLong > int.MaxValue || offset > data.Length || byteCount > data.Length - offset)
                throw new ArgumentException("捕获字节块长度与格式不符");
            int sampleCount = (int)sampleCountLong;
            if (destination.Length < sampleCount) throw new ArgumentException("解码目标缓冲不足", "destination");
            if (sampleCount == 0) return;

            if (Kind == CaptureSampleKind.Float32)
            {
                Buffer.BlockCopy(data, offset, destination, 0, sampleCount * 4);
                return;
            }

            int p = offset;
            switch (Kind)
            {
                case CaptureSampleKind.Pcm16:
                    for (int i = 0; i < sampleCount; i++, p += 2)
                        destination[i] = BitConverter.ToInt16(data, p) / 32768f;
                    break;
                case CaptureSampleKind.Pcm24:
                    for (int i = 0; i < sampleCount; i++, p += 3)
                    {
                        int value = data[p] | (data[p + 1] << 8) | (data[p + 2] << 16);
                        value = (value << 8) >> 8;   // 24bit 符号扩展到 Int32，负数不能被当成大声正样本
                        destination[i] = value / 8388608f;
                    }
                    break;
                case CaptureSampleKind.Pcm32:
                    for (int i = 0; i < sampleCount; i++, p += 4)
                        destination[i] = BitConverter.ToInt32(data, p) / 2147483648f;
                    break;
                default:
                    throw new InvalidOperationException("捕获格式尚未规范化");
            }
        }
    }
}
