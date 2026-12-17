using System;
using System.Collections.Generic;

namespace StereoSplitter
{
    /// <summary>2.1 分频段响度测量结果（批244）。</summary>
    sealed class BandLoudnessResult
    {
        public bool Ok;
        /// <summary>该声道在其实际工作频段内的传递增益 (dB = 20·log10(micBandRms / refBandRms))。</summary>
        public double LevelDb = double.NaN;
        /// <summary>带内信噪比 (dB = 信号窗 RMS − 前导底噪窗 RMS)。低于 <see cref="BandLoudnessProbe.MinSnrDb"/> 拒判。</summary>
        public double SnrDb;
        /// <summary>录音信号窗是否发生硬削顶（峰值 ≥ <see cref="MicLatencyProbe.RecordingClipPeak"/>）。</summary>
        public bool Clipped;
        /// <summary>说明/拒判原因（正常为 null）。</summary>
        public string Note;
    }

    /// <summary>批247 (P2-5): 2.1 分频区低音极性 (0° vs 180°) 自动判定结果。</summary>
    sealed class PolarityProbeResult
    {
        public bool Ok;
        /// <summary>两档差值达到 <see cref="BandLoudnessProbe.MinPolarityMarginDb"/>，可明确给出推荐。</summary>
        public bool Conclusive;
        /// <summary>true = 建议开启「低音反相 180°」；false = 建议保持 0° 正常极性。</summary>
        public bool RecommendInvert;
        public double NormalDb = double.NaN;
        public double InvertedDb = double.NaN;
        /// <summary><see cref="InvertedDb"/> − <see cref="NormalDb"/>（正值表示 180° 更饱满）。</summary>
        public double DiffDb;
        public string Note;
    }

    /// <summary>批268 (O8): 多点麦克风响度测量聚合结果（剥离每轮摆位距离公共偏移并削弱房间驻波）。</summary>
    sealed class MultiPointLoudnessResult
    {
        public int PointCount;
        public double[] AggregatedDb;
        public int[] PerLanePointCount;
        public double[] PerLaneSpreadDb;
        public double MaxSpreadDb;
    }

    /// <summary>
    /// 2.1 分频段粉红噪声响度测量纯算法（批244）。
    /// <para><b>为什么普通全频箱当低音端必须分频段测响度</b>：400~4000Hz 宽带扫频测出的是全频箱的
    /// 中高频灵敏度，启用 100Hz LR4 低通后该箱只工作在 40~100Hz —— 若按宽带扫频调平，实际低音量感会系统性偏差。</para>
    /// <para><b>为什么用「带内传递增益」而非裸 RMS</b>：粉红噪声每倍频程等能量，40~100Hz 只有 1.32 个倍频程、
    /// 100~2000Hz 有 4.32 个倍频程；将麦克风带通 RMS 除以同款数字模板的带通 RMS，带宽差异在数学上精确抵消，
    /// 灵敏度一致的主箱与低音箱读数严格相等（0.0 dB 差）。</para>
    /// </summary>
    static class BandLoudnessProbe
    {
        public const double NoiseFloorSeconds = 0.35;
        public const double SignalSeconds = 1.00;
        public const double MainUpperLimitHz = 2000.0;
        public const double MinSnrDb = 6.0;
        public const float PlayRmsTarget = 0.22f;
        /// <summary>批248: 经分频带通滤波后重归一化到目标 RMS（上限峰压 0.90 防削顶），
        /// 消除低音带通 (40~150Hz) 滤除高频能量后测试电平掉 ~8dB 导致 SNR 不足的问题。</summary>
        public const float BandPlayRmsTarget = 0.25f;
        public const float BandPlayPeakCap = 0.90f;
        public const double PolaritySegmentSeconds = 0.85;
        public const double MinPolarityMarginDb = 1.5;

        /// <summary>
        /// Paul Kellet 精确粉红噪声生成器（固定种子确定性序列，归一化到 <see cref="PlayRmsTarget"/>，
        /// 首尾各 20ms 余弦淡入淡出防咔哒）。
        /// </summary>
        public static float[] BuildPinkNoise(int sampleRate, double seconds, int seed = 244)
        {
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            int n = Math.Max(64, (int)Math.Round(seconds * sr));
            var buf = new float[n];
            // 确定性 LCG（避免不同 .NET 实现的 Random 差异）
            uint state = (uint)(seed == 0 ? 244 : seed);
            double b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0, b5 = 0, b6 = 0;
            double sumSq = 0;

            for (int i = 0; i < n; i++)
            {
                state = unchecked(state * 1664525u + 1013904223u);
                double white = (state / (double)uint.MaxValue) * 2.0 - 1.0;
                b0 = 0.99886 * b0 + white * 0.0555179;
                b1 = 0.99332 * b1 + white * 0.0750759;
                b2 = 0.96900 * b2 + white * 0.1538520;
                b3 = 0.86650 * b3 + white * 0.3104856;
                b4 = 0.55000 * b4 + white * 0.5329522;
                b5 = -0.7616 * b5 - white * 0.0168980;
                double pink = b0 + b1 + b2 + b3 + b4 + b5 + b6 + white * 0.5362;
                b6 = white * 0.115926;
                buf[i] = (float)pink;
                sumSq += pink * pink;
            }

            double rms = Math.Sqrt(sumSq / n);
            float scale = rms > 1e-9 ? (float)(PlayRmsTarget / rms) : 0f;
            int fade = Math.Min(n / 4, Math.Max(1, sr * 20 / 1000));
            for (int i = 0; i < n; i++)
            {
                float v = buf[i] * scale;
                if (i < fade)
                    v *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * (i + 1) / (fade + 1)));
                else if (i >= n - fade)
                    v *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * (n - i) / (fade + 1)));
                if (v > 0.95f) v = 0.95f;
                else if (v < -0.95f) v = -0.95f;
                buf[i] = v;
            }
            return buf;
        }

        /// <summary>
        /// 按声道分频角色构造工作频段滤波器（用于播放激励与麦克风带内分析）：
        /// SubLpf 走实际 LR4 低通 + 可选 40Hz 保护；MainHpf/Bypass 走实际 LR4 高通 + 2kHz 上限低通
        /// （避开高音指向性与房间高频吸收波动，专注中低频声压平衡）。
        /// </summary>
        public static float[] FilterForBand(float[] input, int sampleRate, ChannelFilterRole role,
            CrossoverSettings crossover)
        {
            if (input == null) return new float[0];
            int n = input.Length;
            var dst = new float[n];
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            CrossoverSettings cfg = crossover ?? CrossoverSettings.Default;

            if (role == ChannelFilterRole.SubLpf)
            {
                // 批245: 校准测的是音箱在工作频段内的纯声学灵敏度，剥离播放期低音增益补偿 (SubGainDb=0)
                var unityCfg = new CrossoverSettings(cfg.Enabled, cfg.CutoffHz, cfg.MainHpf,
                    cfg.SubsonicHpf, cfg.InvertSubPolarity, 0);
                var subFlt = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, unityCfg);
                for (int i = 0; i < n; i++) dst[i] = subFlt.Process(input[i]);
                return dst;
            }

            // 主声道: 实际 LR4 高通 (开启 MainHpf 时) + 2kHz 2阶低通限制测量带宽
            ChannelCrossover mainFlt = (cfg.Enabled && cfg.MainHpf)
                ? new ChannelCrossover(ChannelFilterRole.MainHpf, sr, cfg)
                : null;
            BiquadSection upperLpf = BiquadSection.ButterworthLowPass(sr, MainUpperLimitHz);
            for (int i = 0; i < n; i++)
            {
                float v = mainFlt != null ? mainFlt.Process(input[i]) : input[i];
                dst[i] = (float)upperLpf.Process(v);
            }
            return dst;
        }

        /// <summary>
        /// 生成带内粉红噪声测试信号，同时返回经分析滤波器二次通带后的稳态参考 RMS。
        /// <para>参考 RMS 走与录音分析侧完全相同的 <see cref="FilterForBand"/> 二次滤波：
        /// 播出的已是 <c>H(pink)</c>，录音分析侧再滤一次得 <c>G·H(H(pink))</c>，因此参考也取
        /// <c>H(H(pink))</c> 的 RMS，使平直增益 <c>G</c> 的实测传递增益在任意分频点与带宽下严格为 0.0 dB 零偏置。</para>
        /// </summary>
        public static float[] BuildBandTestSignal(int sampleRate, double seconds, ChannelFilterRole role,
            CrossoverSettings crossover, out double refRms)
        {
            float[] pink = BuildPinkNoise(sampleRate, seconds);
            float[] filtered = FilterForBand(pink, sampleRate, role, crossover);
            // 取中间 60% 稳态段算参考/归一化 RMS，避开首尾淡入淡出与滤波器起振瞬态
            int lo = filtered.Length / 5;
            int hi = filtered.Length - lo;

            // 批248: 滤波后线性重归一化到 BandPlayRmsTarget（受 BandPlayPeakCap 峰值上限保护，
            // 绝不硬削顶），之后再对归一化结果做二次分析滤波求 refRms —— 线性缩放常数在
            // RMS(H(G·s·H(pink))) / RMS(H(s·H(pink))) = G 中精确抵消，保持 0.00 dB 零偏置，
            // 同时把低音 40~150Hz 测试信号信噪比抬升 ~8 dB。
            double midRms = ComputeRms(filtered, lo, hi - lo);
            float peak = 0f;
            for (int i = 0; i < filtered.Length; i++)
            {
                float a = Math.Abs(filtered[i]);
                if (a > peak) peak = a;
            }
            if (midRms > 1e-7 && peak > 1e-7f)
            {
                double scale = BandPlayRmsTarget / midRms;
                double maxScale = BandPlayPeakCap / peak;
                if (scale > maxScale) scale = maxScale;
                if (Math.Abs(scale - 1.0) > 1e-4)
                {
                    float fs = (float)scale;
                    for (int i = 0; i < filtered.Length; i++) filtered[i] *= fs;
                }
            }

            float[] refDual = FilterForBand(filtered, sampleRate, role, crossover);
            refRms = ComputeRms(refDual, lo, hi - lo);
            return filtered;
        }

        /// <summary>
        /// 分析麦克风录得的前导底噪段 + 带内信号段，计算带内传递增益（dB）与 SNR。
        /// 两侧走完全相同的 <see cref="FilterForBand"/>，有效压制带外环境噪声。
        /// </summary>
        public static BandLoudnessResult AnalyzeBandRecording(float[] noiseClip, float[] signalClip,
            int micSampleRate, ChannelFilterRole role, CrossoverSettings crossover, double refRms)
        {
            var res = new BandLoudnessResult();
            if (signalClip == null || signalClip.Length < 64 || refRms <= 1e-7)
            {
                res.Note = "带内响度测量样本不足";
                return res;
            }

            float rawPeak = 0f;
            for (int i = 0; i < signalClip.Length; i++)
            {
                float a = Math.Abs(signalClip[i]);
                if (a > rawPeak) rawPeak = a;
            }
            res.Clipped = rawPeak >= MicLatencyProbe.RecordingClipPeak;

            float[] sigBand = FilterForBand(signalClip, micSampleRate, role, crossover);
            int sLo = sigBand.Length / 5;
            int sHi = sigBand.Length - sLo;
            double sigRms = ComputeRms(sigBand, sLo, sHi - sLo);
            if (sigRms <= 1e-7)
            {
                res.Note = "未录到有效带内信号";
                return res;
            }

            double noiseRms = 1e-7;
            if (noiseClip != null && noiseClip.Length >= 64)
            {
                float[] noiseBand = FilterForBand(noiseClip, micSampleRate, role, crossover);
                int nLo = noiseBand.Length / 5;
                int nHi = noiseBand.Length - nLo;
                double nr = ComputeRms(noiseBand, nLo, nHi - nLo);
                if (nr > noiseRms) noiseRms = nr;
            }

            double snrDb = 20.0 * Math.Log10(sigRms / noiseRms);
            res.SnrDb = snrDb;
            if (snrDb < MinSnrDb)
            {
                res.Note = "带内信噪比偏低 (" + snrDb.ToString("0.0") + " dB < " + MinSnrDb.ToString("0") + " dB)";
                return res;
            }

            // 扣除底噪能量 (sig² − noise²)，提高中等噪声房间下的读数精度
            double netPower = Math.Max(sigRms * sigRms - noiseRms * noiseRms, sigRms * sigRms * 0.25);
            double netRms = Math.Sqrt(netPower);
            res.LevelDb = 20.0 * Math.Log10(netRms / refRms);
            res.Ok = true;
            return res;
        }

        /// <summary>
        /// 批247 (P2-5): 生成 2.1 分频过渡带（0.70·fc ~ 1.35·fc）主箱与低音箱同播测试信号。
        /// 在过渡带内主箱高通与低音低通能量最接近，同相叠加 (+6dB) 与反相抵消的声压差最显著。
        /// </summary>
        public static void BuildPolarityTestSignals(int sampleRate, double seconds,
            CrossoverSettings crossover, out float[] mainSig, out float[] subSig)
        {
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            CrossoverSettings cfg = crossover ?? CrossoverSettings.Default;
            double fc = cfg.CutoffHz;
            float[] pink = BuildPinkNoise(sr, seconds, 247);
            float[] band = FilterCrossoverZone(pink, sr, fc);

            var unity = new CrossoverSettings(true, cfg.CutoffHz, cfg.MainHpf, cfg.SubsonicHpf, false, 0);
            mainSig = new float[band.Length];
            subSig = new float[band.Length];
            ChannelCrossover mainFlt = cfg.MainHpf
                ? new ChannelCrossover(ChannelFilterRole.MainHpf, sr, unity)
                : null;
            var subFlt = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, unity);
            for (int i = 0; i < band.Length; i++)
            {
                mainSig[i] = mainFlt != null ? mainFlt.Process(band[i]) : band[i];
                subSig[i] = subFlt.Process(band[i]);
            }
        }

        /// <summary>
        /// 批247 (P2-5): 分析「0° 正常」与「180° 低音反相」两段同播录音的分频区带内能量差，
        /// 选出低频叠加更饱满的一档；差值小于 <see cref="MinPolarityMarginDb"/> 时判为不显著。
        /// </summary>
        public static PolarityProbeResult EvaluatePolarityPair(float[] recNormal, float[] recInverted,
            int micSampleRate, CrossoverSettings crossover)
        {
            var res = new PolarityProbeResult();
            if (recNormal == null || recInverted == null || recNormal.Length < 64 || recInverted.Length < 64)
            {
                res.Note = "相位测试录音样本不足";
                return res;
            }
            int sr = micSampleRate > 1000 ? micSampleRate : 48000;
            double fc = (crossover ?? CrossoverSettings.Default).CutoffHz;

            float[] bNorm = FilterCrossoverZone(recNormal, sr, fc);
            float[] bInv = FilterCrossoverZone(recInverted, sr, fc);
            int loN = bNorm.Length / 5, hiN = bNorm.Length - loN;
            int loI = bInv.Length / 5, hiI = bInv.Length - loI;
            double rmsN = ComputeRms(bNorm, loN, hiN - loN);
            double rmsI = ComputeRms(bInv, loI, hiI - loI);
            if (rmsN <= 1e-7 || rmsI <= 1e-7)
            {
                res.Note = "未录到有效分频区叠加信号";
                return res;
            }
            res.NormalDb = 20.0 * Math.Log10(rmsN);
            res.InvertedDb = 20.0 * Math.Log10(rmsI);
            res.DiffDb = res.InvertedDb - res.NormalDb;
            res.Ok = true;
            res.Conclusive = Math.Abs(res.DiffDb) >= MinPolarityMarginDb;
            res.RecommendInvert = res.DiffDb >= MinPolarityMarginDb;
            return res;
        }

        static float[] FilterCrossoverZone(float[] input, int sr, double fc)
        {
            double loHz = Math.Max(35.0, fc * 0.70);
            double hiHz = Math.Min(350.0, fc * 1.35);
            BiquadSection hpf = BiquadSection.ButterworthHighPass(sr, loHz);
            BiquadSection lpf = BiquadSection.ButterworthLowPass(sr, hiHz);
            var dst = new float[input.Length];
            for (int i = 0; i < input.Length; i++)
                dst[i] = (float)lpf.Process(hpf.Process(input[i]));
            return dst;
        }

        /// <summary>
        /// 批268 (O8): 聚合多轮不同麦克风位置测得的各路有效响度 (dB)。
        /// <para>算法：每轮先对全部有效路求均值并中心化（<c>Δ_{i,k} = L_{i,k} - mean_k</c>），
        /// 精确剥离麦克风挪位带来的全局距离/增益偏移；再对每路跨点聚合（1 点直取、2 点均值、
        /// ≥3 点中位数以免疫单点房间低频驻波深谷），最后加回参考均值还原为 dB 尺度。</para>
        /// </summary>
        public static MultiPointLoudnessResult AggregateMultiPointLevels(IList<double[]> roundLevelsDb)
        {
            var res = new MultiPointLoudnessResult();
            if (roundLevelsDb == null || roundLevelsDb.Count == 0) return res;
            int lanes = 0;
            for (int r = 0; r < roundLevelsDb.Count; r++)
                if (roundLevelsDb[r] != null && roundLevelsDb[r].Length > lanes) lanes = roundLevelsDb[r].Length;
            if (lanes <= 0) return res;

            var perLaneDeltas = new List<double>[lanes];
            for (int i = 0; i < lanes; i++) perLaneDeltas[i] = new List<double>();

            double refMeanSum = 0.0;
            int validRounds = 0;
            for (int r = 0; r < roundLevelsDb.Count; r++)
            {
                double[] row = roundLevelsDb[r];
                if (row == null || row.Length == 0) continue;
                double sum = 0.0;
                int cnt = 0;
                for (int i = 0; i < row.Length; i++)
                {
                    double v = row[i];
                    if (!double.IsNaN(v) && !double.IsInfinity(v)) { sum += v; cnt++; }
                }
                if (cnt < 2) continue;
                double mean = sum / cnt;
                refMeanSum += mean;
                validRounds++;
                for (int i = 0; i < row.Length; i++)
                {
                    double v = row[i];
                    if (!double.IsNaN(v) && !double.IsInfinity(v)) perLaneDeltas[i].Add(v - mean);
                }
            }

            res.PointCount = validRounds;
            res.AggregatedDb = new double[lanes];
            res.PerLanePointCount = new int[lanes];
            res.PerLaneSpreadDb = new double[lanes];
            if (validRounds == 0)
            {
                for (int i = 0; i < lanes; i++) res.AggregatedDb[i] = double.NaN;
                return res;
            }

            double refMean = refMeanSum / validRounds;
            double maxSpread = 0.0;
            for (int i = 0; i < lanes; i++)
            {
                List<double> ds = perLaneDeltas[i];
                res.PerLanePointCount[i] = ds.Count;
                if (ds.Count == 0)
                {
                    res.AggregatedDb[i] = double.NaN;
                    continue;
                }
                ds.Sort();
                double spread = ds[ds.Count - 1] - ds[0];
                res.PerLaneSpreadDb[i] = spread;
                if (spread > maxSpread) maxSpread = spread;

                double aggDelta;
                if (ds.Count == 1) aggDelta = ds[0];
                else if (ds.Count == 2) aggDelta = 0.5 * (ds[0] + ds[1]);
                else if (ds.Count % 2 == 1) aggDelta = ds[ds.Count / 2];
                else aggDelta = 0.5 * (ds[ds.Count / 2 - 1] + ds[ds.Count / 2]);
                res.AggregatedDb[i] = refMean + aggDelta;
            }
            res.MaxSpreadDb = maxSpread;
            return res;
        }

        static double ComputeRms(float[] buf, int start, int count)
        {
            if (buf == null || count <= 0) return 0.0;
            int end = Math.Min(buf.Length, start + count);
            int lo = Math.Max(0, start);
            int n = end - lo;
            if (n <= 0) return 0.0;
            double sum = 0.0;
            for (int i = lo; i < end; i++) { double v = buf[i]; sum += v * v; }
            return Math.Sqrt(sum / n);
        }
    }
}
