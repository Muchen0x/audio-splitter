using System;

namespace StereoSplitter.Infrastructure
{
    /// <summary>
    /// 批219: 发声实测长跑用的多频扫频音源（纯函数，可自检）。
    /// <para>grouplive213 的捕获端预热流默认挂 SilenceProvider（静音，只为让环回有活动会话）；
    /// 第 10 参 tone=1 时改挂本音源：捕获端实际出声 → 环回捕获到真实波形 →
    /// 分流到各输出 → 蓝牙/有线扬声器都发声，长跑在真实音频负载下暴露时序问题。</para>
    /// <para>频率 440Hz / 1000Hz 每 2 秒交替；幅度 0.08（约 -22dB）；段首尾各 10ms 线性淡入淡出，
    /// 换频点幅度归零，避免咔哒。相位按段内帧计算，段边界处 sin(0)=0。</para>
    /// </summary>
    internal static class ToneSweep
    {
        /// <summary>扫频幅度（float32 归一化，约 -22dB，长时间听不刺耳）。</summary>
        public const float Amplitude = 0.08f;

        /// <summary>每个频率持续的秒数。</summary>
        public const int SegmentSeconds = 2;

        /// <summary>交替的频率序列。</summary>
        public static readonly int[] Frequencies = new int[] { 440, 1000 };

        /// <summary>第 frame 帧（0 起）的浮点样本 [-Amplitude, +Amplitude]；freqHz 回传当前频率。</summary>
        public static float Sample(long frame, int sampleRate, out int freqHz)
        {
            freqHz = 0;
            if (sampleRate <= 0) return 0f;
            long perSeg = (long)sampleRate * SegmentSeconds;
            if (perSeg <= 0) return 0f;
            int seg = (int)((frame / perSeg) % Frequencies.Length);
            long inSeg = frame % perSeg;
            freqHz = Frequencies[seg];
            double phase = 2.0 * Math.PI * freqHz * inSeg / sampleRate;
            double v = Math.Sin(phase);
            long fade = sampleRate / 100;   // 10ms
            if (fade < 1) fade = 1;
            if (fade > perSeg / 4) fade = perSeg / 4;
            long edge = Math.Min(inSeg, perSeg - inSeg);
            if (edge < fade) v *= (double)edge / fade;
            return (float)(v * Amplitude);
        }
    }
}
