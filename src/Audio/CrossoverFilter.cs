using System;

namespace StereoSplitter
{
    /// <summary>
    /// 单个物理输出声道的分频角色。由 <see cref="RoutingModel.Compile"/> 按绑定声道语义决定，
    /// 运行期只读，不进逻辑声道查表。
    /// </summary>
    enum ChannelFilterRole
    {
        /// <summary>直通（无 LFE 绑定、分频关闭、或同一物理声道混入了主声道+低音）。</summary>
        Bypass = 0,
        /// <summary>主声道高通（FL/FR）：4 阶 Linkwitz-Riley HPF（24 dB/oct），与 SubLpf 同相叠加。</summary>
        MainHpf = 1,
        /// <summary>低音通道（LFE）：4 阶 Linkwitz-Riley LPF（24 dB/oct）+ 可选 40 Hz 次声波高通 + 可选 180° 反相。</summary>
        SubLpf = 2
    }

    /// <summary>
    /// 2.1 / 多声道低音管理与分频器配置（不可变快照，线程安全热替换）。
    /// <para>只在路由中实际存在「已绑定到启用设备且未静音的 LFE 声道」时生效；
    /// 单声道 / 立体声 / 四声道下所有通道均为 <see cref="ChannelFilterRole.Bypass"/>，零额外开销。</para>
    /// </summary>
    sealed class CrossoverSettings
    {
        public const int DefaultCutoffHz = 100;
        public const int MinCutoffHz = 40;
        public const int MaxCutoffHz = 250;
        public const double SubsonicCutoffHz = 40.0;
        /// <summary>
        /// 批245: 低音通道默认增益补偿 +3 dB（抵消立体声上混 0.35L+0.35R = 0.70 / -3.1 dB 的历史衰减，
        /// 令开启 2.1 分频后低音端电平回到 0 dB 满幅基准；小全频音箱可进一步调至 +6/+9 dB）。
        /// </summary>
        public const int DefaultSubGainDb = 3;
        public const int MinSubGainDb = 0;
        public const int MaxSubGainDb = 12;
        public static readonly int[] PresetCutoffs = { 80, 100, 120, 150 };
        public static readonly int[] PresetSubGains = { 0, 3, 6, 9 };

        public static readonly CrossoverSettings Default = new CrossoverSettings(
            enabled: true,
            cutoffHz: DefaultCutoffHz,
            mainHpf: true,
            subsonicHpf: true,
            invertSubPolarity: false,
            subGainDb: DefaultSubGainDb);

        public static readonly CrossoverSettings Disabled = new CrossoverSettings(
            enabled: false,
            cutoffHz: DefaultCutoffHz,
            mainHpf: true,
            subsonicHpf: true,
            invertSubPolarity: false,
            subGainDb: 0);

        public readonly bool Enabled;
        public readonly int CutoffHz;
        public readonly bool MainHpf;
        public readonly bool SubsonicHpf;
        public readonly bool InvertSubPolarity;
        public readonly int SubGainDb;

        public CrossoverSettings(bool enabled, int cutoffHz, bool mainHpf, bool subsonicHpf,
            bool invertSubPolarity, int subGainDb = 0)
        {
            Enabled = enabled;
            CutoffHz = ClampCutoff(cutoffHz);
            MainHpf = mainHpf;
            SubsonicHpf = subsonicHpf;
            InvertSubPolarity = invertSubPolarity;
            SubGainDb = ClampSubGain(subGainDb);
        }

        public static int ClampCutoff(int hz)
        {
            if (hz < MinCutoffHz) return MinCutoffHz;
            if (hz > MaxCutoffHz) return MaxCutoffHz;
            return hz;
        }

        public static int ClampSubGain(int db)
        {
            if (db < MinSubGainDb) return MinSubGainDb;
            if (db > MaxSubGainDb) return MaxSubGainDb;
            return db;
        }

        public bool SameAs(CrossoverSettings other)
        {
            if (other == null) return false;
            return Enabled == other.Enabled
                && CutoffHz == other.CutoffHz
                && MainHpf == other.MainHpf
                && SubsonicHpf == other.SubsonicHpf
                && InvertSubPolarity == other.InvertSubPolarity
                && SubGainDb == other.SubGainDb;
        }

        /// <summary>菜单右侧短摘要（如 "100Hz +3dB" / "150Hz +6dB 反相" / "关闭"）。</summary>
        public string ShortText()
        {
            if (!Enabled) return "关闭";
            string s = CutoffHz + "Hz";
            if (SubGainDb > 0) s += " +" + SubGainDb + "dB";
            if (InvertSubPolarity) s += " 反相";
            return s;
        }

        /// <summary>日志用的完整描述。</summary>
        public string Describe()
        {
            if (!Enabled) return "关闭";
            return CutoffHz + "Hz LR4"
                + " (主声道高通=" + (MainHpf ? "开" : "关")
                + ", 40Hz保护=" + (SubsonicHpf ? "开" : "关")
                + ", 低音增益=+" + SubGainDb + "dB"
                + ", 低音反相=" + (InvertSubPolarity ? "180°" : "0°") + ")";
        }
    }

    /// <summary>
    /// 2 阶双二阶滤波器（Direct Form II Transposed，双精度系数与状态）。
    /// <para>使用 double 状态变量避免低分频点（40~100Hz @ 48~192kHz）在 float32 下的极限环与量化底噪。</para>
    /// </summary>
    struct BiquadSection
    {
        readonly double b0, b1, b2, a1, a2;
        double z1, z2;

        BiquadSection(double b0, double b1, double b2, double a1, double a2)
        {
            this.b0 = b0;
            this.b1 = b1;
            this.b2 = b2;
            this.a1 = a1;
            this.a2 = a2;
            z1 = 0.0;
            z2 = 0.0;
        }

        /// <summary>2 阶 Butterworth 低通滤波器（Q = 1/√2）。两级串联构成 4 阶 Linkwitz-Riley (LR4)。</summary>
        public static BiquadSection ButterworthLowPass(int sampleRate, double cutoffHz)
        {
            double fc = ClampFrequency(sampleRate, cutoffHz);
            double w0 = 2.0 * Math.PI * fc / sampleRate;
            double cosW = Math.Cos(w0);
            double sinW = Math.Sin(w0);
            // Q = 1/sqrt(2) => alpha = sin(w0) / (2*Q) = sin(w0) / sqrt(2)
            double alpha = sinW * 0.7071067811865475244;
            double a0 = 1.0 + alpha;
            double b0 = ((1.0 - cosW) * 0.5) / a0;
            double b1 = (1.0 - cosW) / a0;
            double b2 = b0;
            double a1 = (-2.0 * cosW) / a0;
            double a2 = (1.0 - alpha) / a0;
            return new BiquadSection(b0, b1, b2, a1, a2);
        }

        /// <summary>2 阶 Butterworth 高通滤波器（Q = 1/√2）。两级串联构成 4 阶 Linkwitz-Riley (LR4)。</summary>
        public static BiquadSection ButterworthHighPass(int sampleRate, double cutoffHz)
        {
            double fc = ClampFrequency(sampleRate, cutoffHz);
            double w0 = 2.0 * Math.PI * fc / sampleRate;
            double cosW = Math.Cos(w0);
            double sinW = Math.Sin(w0);
            double alpha = sinW * 0.7071067811865475244;
            double a0 = 1.0 + alpha;
            double b0 = ((1.0 + cosW) * 0.5) / a0;
            double b1 = -(1.0 + cosW) / a0;
            double b2 = b0;
            double a1 = (-2.0 * cosW) / a0;
            double a2 = (1.0 - alpha) / a0;
            return new BiquadSection(b0, b1, b2, a1, a2);
        }

        static double ClampFrequency(int sampleRate, double cutoffHz)
        {
            double sr = sampleRate > 1000 ? sampleRate : 48000;
            double hi = sr * 0.45;
            if (cutoffHz < 10.0) return 10.0;
            if (cutoffHz > hi) return hi;
            return cutoffHz;
        }

        public double Process(double x)
        {
            double y = b0 * x + z1;
            double nz1 = b1 * x - a1 * y + z2;
            double nz2 = b2 * x - a2 * y;
            // 抑制非规格化浮点（denormal），避免静音段 CPU 异常升高
            if (nz1 > -1e-24 && nz1 < 1e-24) nz1 = 0.0;
            if (nz2 > -1e-24 && nz2 < 1e-24) nz2 = 0.0;
            z1 = nz1;
            z2 = nz2;
            return y;
        }

        public void Reset()
        {
            z1 = 0.0;
            z2 = 0.0;
        }

        /// <summary>
        /// 批261 (O3): 计算本二阶节在指定频率处的精确群延迟（单位：样本）。
        /// 依据 τ_g(ω) = Re(j·B'(ω)/B(ω)) - Re(j·A'(ω)/A(ω))。
        /// </summary>
        public double GroupDelaySamples(double freqHz, int sampleRate)
        {
            double sr = sampleRate > 1000 ? sampleRate : 48000;
            double w = 2.0 * Math.PI * ClampFrequency((int)sr, freqHz) / sr;
            double c1 = Math.Cos(w), s1 = -Math.Sin(w);
            double c2 = Math.Cos(2.0 * w), s2 = -Math.Sin(2.0 * w);

            double bRe = b0 + b1 * c1 + b2 * c2;
            double bIm = b1 * s1 + b2 * s2;
            double jbRe = b1 * c1 + 2.0 * b2 * c2;
            double jbIm = b1 * s1 + 2.0 * b2 * s2;
            double bMag2 = bRe * bRe + bIm * bIm;

            double aRe = 1.0 + a1 * c1 + a2 * c2;
            double aIm = a1 * s1 + a2 * s2;
            double jaRe = a1 * c1 + 2.0 * a2 * c2;
            double jaIm = a1 * s1 + 2.0 * a2 * s2;
            double aMag2 = aRe * aRe + aIm * aIm;

            if (bMag2 < 1e-24 || aMag2 < 1e-24) return 0.0;
            double numTerm = (jbRe * bRe + jbIm * bIm) / bMag2;
            double denTerm = (jaRe * aRe + jaIm * aIm) / aMag2;
            return numTerm - denTerm;
        }
    }

    /// <summary>
    /// 单物理声道的分频处理器。
    /// <para>LR4 的关键性质：同分频点下 LPF 与 HPF 拥有完全相同的分母多项式，因此全频段相位与群延迟一致、
    /// 声学叠加幅频平坦（0 dB）—— 使用宽带扫频校准直连硬件延迟后，启用分频不会产生分频点相位错位。</para>
    /// </summary>
    sealed class ChannelCrossover
    {
        public readonly ChannelFilterRole Role;
        /// <summary>批257 (P2-1): 是否为真 LFE 源直通（非立体声上混），用于扣除默认 +3dB 上混补偿。</summary>
        public readonly bool NativeLfe;
        BiquadSection stage1;
        BiquadSection stage2;
        readonly bool useSubsonic;
        BiquadSection subsonic;
        readonly double subScale;

        public ChannelCrossover(ChannelFilterRole role, int sampleRate, CrossoverSettings settings, bool nativeLfe = false)
        {
            Role = role;
            NativeLfe = nativeLfe;
            CrossoverSettings cfg = settings ?? CrossoverSettings.Disabled;
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            double fc = cfg.CutoffHz;
            subScale = 1.0;
            useSubsonic = false;

            if (role == ChannelFilterRole.MainHpf)
            {
                stage1 = BiquadSection.ButterworthHighPass(sr, fc);
                stage2 = BiquadSection.ButterworthHighPass(sr, fc);
            }
            else if (role == ChannelFilterRole.SubLpf)
            {
                stage1 = BiquadSection.ButterworthLowPass(sr, fc);
                stage2 = BiquadSection.ButterworthLowPass(sr, fc);
                // 批257 (P2-1): DefaultSubGainDb (+3dB) 是为抵消立体声 0.35L+0.35R 上混衰减；
                // 真 LFE 源本身已是 1.0 直通，扣除基准 +3dB 补偿，同时保留用户手动 +6/+9dB 的额外增益。
                int effectiveDb = nativeLfe
                    ? Math.Max(0, cfg.SubGainDb - CrossoverSettings.DefaultSubGainDb)
                    : cfg.SubGainDb;
                double gainLin = effectiveDb > 0 ? Math.Pow(10.0, effectiveDb / 20.0) : 1.0;
                subScale = (cfg.InvertSubPolarity ? -1.0 : 1.0) * gainLin;
            }

            // 批254 (P1-4): 次声波 40Hz 高通同时加在 MainHpf 与 SubLpf 两侧，保证分频点处同相 0dB 平坦叠加
            // 仅当分频点高于次声波保护频率时启用，防止 40Hz 处把通带完全吃掉
            if ((role == ChannelFilterRole.MainHpf || role == ChannelFilterRole.SubLpf)
                && cfg.SubsonicHpf && fc > CrossoverSettings.SubsonicCutoffHz + 5.0)
            {
                useSubsonic = true;
                subsonic = BiquadSection.ButterworthHighPass(sr, CrossoverSettings.SubsonicCutoffHz);
            }
        }

        public bool IsActive { get { return Role != ChannelFilterRole.Bypass; } }

        /// <summary>
        /// 批261 (O3): 按与运行时完全一致的滤波器链，计算指定角色在 <paramref name="freqHz"/> 处的群延迟（ms）。
        /// </summary>
        public static double EstimateGroupDelayMs(ChannelFilterRole role, int sampleRate,
            CrossoverSettings settings, double freqHz)
        {
            CrossoverSettings cfg = settings ?? CrossoverSettings.Disabled;
            if (!cfg.Enabled || role == ChannelFilterRole.Bypass) return 0.0;
            if (role == ChannelFilterRole.MainHpf && !cfg.MainHpf) return 0.0;
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            double fc = cfg.CutoffHz;
            double samples = 0.0;
            if (role == ChannelFilterRole.MainHpf)
            {
                samples += 2.0 * BiquadSection.ButterworthHighPass(sr, fc).GroupDelaySamples(freqHz, sr);
            }
            else if (role == ChannelFilterRole.SubLpf)
            {
                samples += 2.0 * BiquadSection.ButterworthLowPass(sr, fc).GroupDelaySamples(freqHz, sr);
            }
            if ((role == ChannelFilterRole.MainHpf || role == ChannelFilterRole.SubLpf)
                && cfg.SubsonicHpf && fc > CrossoverSettings.SubsonicCutoffHz + 5.0)
            {
                samples += BiquadSection.ButterworthHighPass(sr, CrossoverSettings.SubsonicCutoffHz)
                    .GroupDelaySamples(freqHz, sr);
            }
            return samples * 1000.0 / sr;
        }

        public float Process(float x)
        {
            if (Role == ChannelFilterRole.Bypass) return x;
            double y = stage2.Process(stage1.Process(x));
            if (useSubsonic) y = subsonic.Process(y);
            return (float)(y * subScale);
        }

        public void Reset()
        {
            stage1.Reset();
            stage2.Reset();
            if (useSubsonic) subsonic.Reset();
        }
    }

    /// <summary>
    /// 一路输出设备（<see cref="SinkRuntime"/>）的物理声道分频滤波器组。
    /// 只在捕获线程 <see cref="SinkRuntime.Consume"/> 内访问，配置变更通过整体换实例 + 接缝淡化实现无锁无爆音热切换。
    /// </summary>
    sealed class SinkFilterBank
    {
        public readonly int SampleRate;
        public readonly CrossoverSettings Settings;
        public readonly ChannelFilterRole[] Roles;
        public readonly bool[] NativeLfe;
        public readonly bool HasActiveFilter;
        readonly ChannelCrossover[] filters;

        public SinkFilterBank(int sampleRate, ChannelFilterRole[] roles, CrossoverSettings settings, bool[] nativeLfe = null)
        {
            SampleRate = sampleRate > 1000 ? sampleRate : 48000;
            Settings = settings ?? CrossoverSettings.Disabled;
            int n = roles == null ? 0 : roles.Length;
            Roles = new ChannelFilterRole[n];
            NativeLfe = new bool[n];
            filters = new ChannelCrossover[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                ChannelFilterRole r = Settings.Enabled ? roles[i] : ChannelFilterRole.Bypass;
                bool isNative = nativeLfe != null && i < nativeLfe.Length && nativeLfe[i];
                Roles[i] = r;
                NativeLfe[i] = isNative;
                filters[i] = new ChannelCrossover(r, SampleRate, Settings, isNative);
                if (r != ChannelFilterRole.Bypass) any = true;
            }
            HasActiveFilter = any;
        }

        /// <summary>参数与声道角色完全一致时返回 true —— 热更新非分频改动（如调音量）时保留滤波器状态，零爆音。</summary>
        public bool SameConfig(int sampleRate, ChannelFilterRole[] roles, CrossoverSettings settings, bool[] nativeLfe = null)
        {
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            if (SampleRate != sr) return false;
            CrossoverSettings cfg = settings ?? CrossoverSettings.Disabled;
            if (!Settings.SameAs(cfg)) return false;
            int n = roles == null ? 0 : roles.Length;
            if (Roles.Length != n) return false;
            for (int i = 0; i < n; i++)
            {
                ChannelFilterRole want = cfg.Enabled ? roles[i] : ChannelFilterRole.Bypass;
                if (Roles[i] != want) return false;
                bool wantNative = nativeLfe != null && i < nativeLfe.Length && nativeLfe[i];
                if (NativeLfe[i] != wantNative) return false;
            }
            return true;
        }

        /// <summary>对交错浮点缓冲就地滤波（零分配）。</summary>
        public void ProcessInterleaved(float[] buf, int frames, int outCh)
        {
            if (!HasActiveFilter || buf == null || frames <= 0 || outCh <= 0) return;
            int chCount = outCh < filters.Length ? outCh : filters.Length;
            for (int p = 0; p < chCount; p++)
            {
                ChannelCrossover flt = filters[p];
                if (!flt.IsActive) continue;
                int idx = p;
                for (int f = 0; f < frames; f++, idx += outCh)
                    buf[idx] = flt.Process(buf[idx]);
            }
        }

        public void Reset()
        {
            for (int i = 0; i < filters.Length; i++) filters[i].Reset();
        }
    }
}
