using System;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace StereoSplitter
{
    /// <summary>
    /// 批206 (审查 P1-5): 输出播放流的**唯一配置来源** —— 真实分流输出与校准播放都从这里建 <see cref="WasapiOut"/>。
    ///
    /// <para><b>为什么要有这个类</b>: 校准量的是"这一路到耳朵的真实延迟", 它的读数会被直接写进卡片延迟。
    /// 如果校准用的播放条件与真实输出不同 (回调方式、声道数、缓冲请求、采样类型), 那么链路差异
    /// 会被算进测量值里 —— 用户看到的就是"校准完仍有先后"。旧实现里这两处确实不同:</para>
    /// <list type="bullet">
    /// <item>真实输出用事件回调 (<c>useEventSync=true</c>), 校准用轮询 (<c>false</c>)。</item>
    /// <item>真实输出的声道数是卡片 <c>OutChannels</c>, 校准用的是端点完整 <c>MixFormat.Channels</c>。</item>
    /// <item>真实输出恒为 IEEE float32, 校准跟随端点混音格式 (可能是 24-bit PCM)。</item>
    /// </list>
    ///
    /// <para><b>不能靠"给结果加固定补偿毫秒"绕过去</b>: 不同蓝牙设备、驱动和缓冲周期下的偏差并不恒定。
    /// 所以这里统一的是**播放条件本身**, 不是结果的后处理。</para>
    ///
    /// <para><b>回调模式统一为事件回调</b> (<see cref="UseEventCallback"/> 恒为 true): 它与真实输出同一条路径,
    /// 由音频线程按设备缓冲周期拉数据, 而不是由调用线程轮询。</para>
    /// </summary>
    sealed class RenderStreamSettings
    {
        /// <summary>缓冲请求下限 (毫秒)。低于这个值多数端点会直接拒绝或自动抬高。</summary>
        public const int MinLatencyMs = 5;
        /// <summary>缓冲请求上限 (毫秒)。与校准窗旧的夹取范围保持一致, 避免行为漂移。</summary>
        public const int MaxLatencyMs = 500;

        RenderStreamSettings(int latencyMs, int sampleRate, int channels)
        {
            LatencyMs = latencyMs;
            SampleRate = sampleRate;
            Channels = channels;
        }

        /// <summary>向端点申请的缓冲 (毫秒)。与真实分流用的档位必须一致, 否则两路的缓冲差会被测进读数。</summary>
        public int LatencyMs { get; private set; }

        /// <summary>播放采样率 (Hz)。</summary>
        public int SampleRate { get; private set; }

        /// <summary>播放声道数。真实输出 = 卡片输出声道数; 校准 = 被测那张卡片的输出声道数。</summary>
        public int Channels { get; private set; }

        /// <summary>是否用事件回调。恒为 true: 与真实输出同一条路径, 这里不提供"关掉"的开关。</summary>
        public bool UseEventCallback { get { return true; } }

        /// <summary>
        /// 夹取后的配置。非法输入 (0/负声道、非正采样率、越界延迟) 一律收敛到可用值,
        /// 调用方不必各自再写一遍夹取 —— 两处各写一遍正是旧实现漂移的来源。
        /// </summary>
        public static RenderStreamSettings Create(int latencyMs, int sampleRate, int channels)
        {
            int lat = latencyMs < MinLatencyMs ? MinLatencyMs : (latencyMs > MaxLatencyMs ? MaxLatencyMs : latencyMs);
            int rate = sampleRate <= 0 ? 48000 : sampleRate;
            int ch = channels <= 0 ? 1 : (channels > 32 ? 32 : channels);
            return new RenderStreamSettings(lat, rate, ch);
        }

        /// <summary>播放格式: 恒为 IEEE float32 (WASAPI 共享模式的混音引擎本身就是 float32)。</summary>
        public WaveFormat ToWaveFormat()
        {
            return WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);
        }

        /// <summary>
        /// 从本配置创建播放流。<b>这是项目里唯一允许 new WasapiOut 的地方</b> ——
        /// 只要还有第二处直接 new, 两条路径就可能再次漂移。
        /// </summary>
        public WasapiOut CreatePlayer(MMDevice device)
        {
            if (device == null) throw new ArgumentNullException("device");
            return new WasapiOut(device, AudioClientShareMode.Shared, UseEventCallback, LatencyMs);
        }

        /// <summary>
        /// 批243: 只读探测端点的 WASAPI 硬件周期（默认周期 / 最小周期，单位 ms）。
        /// 用于启动日志观测各设备原生周期能力，不修改端点状态，失败返回 false。
        /// </summary>
        public static bool ProbeDevicePeriodsMs(MMDevice device, out double defaultMs, out double minMs)
        {
            defaultMs = 0.0;
            minMs = 0.0;
            if (device == null) return false;
            try
            {
                AudioClient ac = device.AudioClient;
                if (ac == null) return false;
                defaultMs = ac.DefaultDevicePeriod / 10000.0;
                minMs = ac.MinimumDevicePeriod / 10000.0;
                return defaultMs > 0.0;
            }
            catch { return false; }
        }

        /// <summary>与另一份配置的播放条件是否完全一致 (延迟/采样率/声道/回调)。</summary>
        public bool SameStreamShape(RenderStreamSettings other)
        {
            if (other == null) return false;
            return LatencyMs == other.LatencyMs && SampleRate == other.SampleRate &&
                   Channels == other.Channels && UseEventCallback == other.UseEventCallback;
        }

        /// <summary>日志用的一行描述: 写明这次到底是按什么条件播的。</summary>
        public string Describe()
        {
            return SampleRate + "Hz/" + Channels + "ch/float32/" +
                   (UseEventCallback ? "事件回调" : "轮询") + "/" + LatencyMs + "ms";
        }
    }
}
