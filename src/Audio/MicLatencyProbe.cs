using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace StereoSplitter
{
    /// <summary>一个可供校准使用的录音端点 (麦克风 / 线路输入 / 立体声混音)。</summary>
    sealed class MicDeviceInfo
    {
        public string Id = "";
        public string Name = "";
    }

    /// <summary>单路的测量结果。</summary>
    sealed class LaneMeasurement
    {
        /// <summary>端到端延迟 (毫秒): 从软件开始送样本, 到麦克风"听到"扫频起点, 已扣除前导静音。</summary>
        public double LatencyMs;
        /// <summary>相关系数 (0~1)。只用于排除"完全不像扫频"的东西, 低于 <see cref="MicLatencyProbe.MinScore"/> 会被判为失败。</summary>
        public double Confidence;
        /// <summary>多次测量之间的极差 (毫秒)。大 = 环境不稳或回声重, 建议重测。</summary>
        public double SpreadMs;
        /// <summary>各段峰显著度里最差的一个。它决定"音乐有没有盖过扫频", 是可信度的主判据。</summary>
        public double Psr;
        public int Takes;
        /// <summary>本次每一段的实测值 (毫秒), 供界面逐条打印, 便于判断是整体偏还是单段离群。</summary>
        public readonly List<double> Samples = new List<double>();
        /// <summary>
        /// 批233: 麦克风处**扫频自身**的相对电平 (dB, 采用窗口内各段取中位数); NaN = 没测到。
        /// <para>它只用于**路间比较**: 每路放的是同一个模板、同一个数字增益、同一支麦克风,
        /// 所以各路差值 = 设备增益 + 声学路径的差。绝对值没有意义 (含麦克风灵敏度与摆位),
        /// 界面只显示"相对某路多少 dB"。</para>
        /// <para>不能用整段峰值: 音乐正在放时那个峰值是音乐, 与"这一路多响"无关。</para>
        /// </summary>
        public double ChirpDb = double.NaN;
        /// <summary>批233: 采用窗口内各段 <see cref="ChirpDb"/> 的极差 (dB)。大 = 该路响度读数不稳。</summary>
        public double SpreadDb;
        /// <summary>
        /// 批233: 扫频幅度已贴近满幅 (≥ <see cref="MicLatencyProbe.ClippedAmplitude"/>), 可能削顶。
        /// <para>削顶会把幅度压低 —— 这一路会被误判成"比实际更安静", 于是别人被无谓衰减。
        /// 这种情况宁可不给音量建议。</para>
        /// </summary>
        public bool Clipped;
        /// <summary>
        /// 批211: 离散度守卫丢弃的前导段数 (预热残留)。0 = 一段没丢。
        /// </summary>
        public int DroppedWarmup;
        /// <summary>
        /// 批211: 离散度守卫判定的"采用窗口起始下标" (在 <see cref="Samples"/> 里)。
        /// </summary>
        public int UsedFrom;
        /// <summary>批211: 采用窗口的段数 (正常 = 请求的 takes; 段数不足时更少)。</summary>
        public int UsedCount;
        /// <summary>
        /// 批211: 是否已收敛到可信窗口。false = 预热不足, 链路仍在收敛, 读数不可信 ——
        /// 调用方必须拒判 (不生成建议值), 不能只看 <see cref="LatencyMs"/>。
        /// </summary>
        public bool Converged = true;
        /// <summary>批211: 守卫看到的"首段偏慢量" (毫秒)。</summary>
        public double DriftMs;
        /// <summary>批265 (O9): 是否因检测到冷启动收敛残留而自动补测了 1 轮。</summary>
        public bool ColdStartRetried;
        /// <summary>
        /// 批211: 守卫说明。null = 正常; Converged=true 时是"丢了前几段"的提示,
        /// false 时是拒判原因。
        /// </summary>
        public string DispersionNote;
        /// <summary>
        /// 批206: 本次播放实际用的条件 (一行描述)。写进校准日志, 便于和真实输出的配置逐项对照。
        /// </summary>
        public string RenderUsed = "";
        /// <summary>
        /// 批206: 本次测量与"真实输出条件"存在差异时的说明 (null = 完全一致)。
        /// <para>差异一旦出现, 这一路的读数就不能与真实输出的延迟直接视为同一基准 ——
        /// 旧实现把这类差异悄悄吞掉, 用户只会看到"校准完仍有先后"却无从排查。</para>
        /// </summary>
        public string RenderNote;
        /// <summary>批256 (P1-5): true = 宽带扫频未检出，已对低音路回退至 40~fc 低频扫频测得。</summary>
        public bool LowFreqFallback;
        /// <summary>批256 (P1-5): 低频回退时使用的扫频频段描述（如 "40~100Hz"）。</summary>
        public string ChirpBandLabel = "";
    }

    /// <summary>
    /// 批256 (P1-5): 区分「扫频未检出 / PSR 或相似度不足」与「设备打开失败 / 采集异常」，
    /// 供 <see cref="LatencyCalibrationForm"/> 仅在信号未检出时对低音路回退低频扫频。
    /// </summary>
    sealed class ChirpNotDetectedException : InvalidOperationException
    {
        public ChirpNotDetectedException(string message) : base(message) { }
    }

    /// <summary>
    /// 麦克风声学延迟测量。
    ///
    /// <para><b>为什么能做到</b>: 每台输出设备的真实延迟绝大部分在设备内部 (蓝牙编码、DSP、功放),
    /// Windows 只能报告链路缓冲 (往往为 0), 驱动层拿不到准确值。唯一可靠的办法是让声音真的跑一遍:
    /// 向该端点放一段扫频 (chirp) → 麦克风录下来 → 找出它到达的时刻。</para>
    ///
    /// <para><b>为什么测"差值"就够</b>: 测量里含有麦克风采集侧的固定延迟 (采集缓冲 + A/D),
    /// 它是一个与输出设备无关的常数, 两路相减时正好抵消。剩下的差就是"两路声音到达耳朵的时间差",
    /// 也正是需要补偿的量 —— 注意它**天然包含了两只音箱到麦克风的距离差**, 所以麦克风应摆在
    /// 实际听音位置, 而不是随便放在桌上。</para>
    ///
    /// <para><b>为什么用扫频而不是脉冲</b>: 单频/短脉冲与音乐、噪声容易混淆, 包络峰值也容易被
    /// 回声拖偏; 扫频在互相关中会收敛成一个很尖的峰, 且对房间反射不敏感 (反射能量被时间上摊开)。</para>
    ///
    /// <para><b>为什么不用先把音乐停掉</b>: 分流正在放音乐时, 扫频是**叠在音乐上**出去的。
    /// 这要求定位算法放弃"先猜声音从哪儿开始"的捷径 (包络峰值会锁在音乐最响处), 改在整段上
    /// 做一次匹配滤波 —— 见 <see cref="ChirpMatch"/>。代价是每段多十几毫秒的计算, 换来的是
    /// "放着音乐就能校准", 不必打断听感、也不必拆链路。</para>
    ///
    /// <para><b>线程模型</b>: <see cref="Start"/> 打开采集并开始累积; 之后可在任意线程调用
    /// <see cref="MeasureLane"/> (内部会阻塞 ~1 秒)。采集回调在 WASAPI 线程上只做拷贝, 与测量互斥。</para>
    /// </summary>
    sealed class MicLatencyProbe : IDisposable
    {
        // ---------- 信号参数 ----------
        /// <summary>扫频起始/结束频率。覆盖人声与小型音箱的主要频段, 又不至于太高被房间吸收。</summary>
        public const double ChirpStartHz = 400;
        public const double ChirpEndHz = 4000;
        /// <summary>批256 (P1-5): 有源低音炮低频扫频回退的起始/默认/保底截止频率与时长。</summary>
        public const double LowChirpStartHz = 40.0;
        public const double LowChirpMinEndHz = 80.0;
        public const double LowChirpDefaultEndHz = 100.0;
        public const double LowChirpSeconds = 0.250;
        /// <summary>
        /// 批256 (P1-5): 低频回退扫频 (40~fc, 250ms) 的峰显著度与相关系数下限。
        /// <para>低频带宽 (40~100Hz 仅 60Hz) 远小于宽带 (3600Hz)，主瓣更宽、时间带宽积更小，
        /// 因此在对称带通滤波 (30Hz~1.25×fc) 后使用专门标定的门槛，兼顾真低音炮检出与纯噪声拒判。</para>
        /// </summary>
        public const double LowMinPsr = 4.5;
        public const double LowMinScore = 0.20;
        /// <summary>
        /// 扫频时长。
        /// <para>为什么是 120ms 而不是更短的 60ms: 校准允许在音乐播放中进行, 扫频要和音乐抢信噪比。
        /// 匹配滤波的处理增益 = 10·log10(时间带宽积) = 10·log10(T × 3600Hz), 60→120ms 直接多 3dB,
        /// 而且主瓣更窄、旁瓣更低。代价是听得更明显一点 —— 一声 120ms 的"啾"。</para>
        /// </summary>
        public const double ChirpSeconds = 0.120;
        /// <summary>
        /// 播放增益。0.35 ≈ -9dBFS。
        /// <para>要往音乐里"扎"进去, 所以比安静环境所需的更响; 不敢再高 —— 扫频叠在满幅音乐上
        /// 会让端点输出越过 0dBFS, 削顶产生的谐波会摊宽相关峰, 反而更不准。</para>
        /// </summary>
        const float PlayGain = 0.35f;
        /// <summary>
        /// 批233: 录音里扫频幅度达到这个值就认为"已贴满幅, 可能削顶"。
        /// <para>为什么要判: 削顶是非线性的, 会把估出来的幅度压回去 —— 这一路看起来比实际安静,
        /// 平衡音量的结论就会去衰减别路。宁可这一路不给建议。</para>
        /// </summary>
        internal const double ClippedAmplitude = 0.90;
        /// <summary>
        /// 批244 (审查 B3): 录音样本真实硬削顶判定阈值 (≥ 0.99 ≈ -0.09 dBFS)。
        /// <para>仅有 <see cref="ClippedAmplitude"/> (按匹配滤波模板相对幅度判) 在重度削顶时会漏判 ——
        /// 波形被削平后匹配滤波幅度反而被压低到 0.90 以下。因此额外检查录音窗内原始样本峰值。</para>
        /// </summary>
        internal const float RecordingClipPeak = 0.99f;
        /// <summary>
        /// 扫频之前的静音: 让 WASAPI 缓冲先排满, 保证 Play() 到出声的路径是稳态。
        /// <para>100ms 而不是更长: 前面已有 <see cref="WarmupSegments"/> 段预热, 端点早就是稳态了, 前导在这里只剩
        /// "给扫频让出一点位置"的作用, 缩短它直接换成可测延迟量程。</para>
        /// </summary>
        const double LeadInSeconds = 0.100;
        /// <summary>
        /// 每段的固定周期 (秒)。同一段内 = 前导静音 + 扫频 + 余量, 段与段首尾相接。
        /// <para>这么做是为了**一个播放流里连测多次**: 蓝牙端点每次新建流都要重新激活 A2DP 链路,
        /// 冷启动开销可达上百毫秒且每次不同, 逐次新建流等于在测"冷启动延迟"。
        /// 流内分段则是稳态 —— 与分流运行时的情形一致。</para>
        /// </summary>
        const double SegmentSeconds = 1.0;
        /// <summary>
        /// 可测延迟上限 (秒)。
        /// <para>扫频尾部必须落在"段末前 50ms"以内, 否则会抓到**下一段**的扫频, 结果被算成"延迟 = 段长"。
        /// 最后的 +50ms 是容差: 扫频被窗边截掉一小截时, 峰值位置仍在窗内, 结果依然可用。</para>
        /// </summary>
        const double MaxMeasurableSeconds = SegmentSeconds - 0.05 - LeadInSeconds - ChirpSeconds + 0.05;
        /// <summary>
        /// 正式测量前的预热段数。
        /// <para>批211: 2 段 → 3 段。批210 实机测到蓝牙端点从休眠唤醒后首轮给出 560~650ms 的假读数,
        /// 热链路才回到约 300ms —— 2 秒预热覆盖不了 A2DP 建链。3 段只是把"猜的预热"加长一档,
        /// 真正兜底的是 <see cref="CalibrationDispersionGuard"/>: 预热够不够由读数本身判定。</para>
        /// <para>提为 public 是因为校准窗的文案/耗时估算过去把 "2" 硬编码了 6 处, 与这里各写各的 ——
        /// 改一处忘另一处就出现"日志说预热 2 段、实际跑 3 段"这种对不上的说明。</para>
        /// </summary>
        public const int WarmupSegments = 3;
        /// <summary>
        /// 批211: 测量段之后**同一个播放流里**再多播的备用段数。
        /// <para>为什么需要: 守卫判定"前几段仍在预热"时, 只能把窗口往后滑 —— 滑出去的格位得真有
        /// 测量段可读, 否则守卫只能拒判。备用段在同一次播放里早就播完了, 分析是纯计算, 不需要重新
        /// 开流 (重开流等于重新冷启动, 正是要避免的事)。</para>
        /// <para>代价是每路多响 2 秒; 换来的是"预热差一口气"能从拒判变成正确读数。</para>
        /// </summary>
        public const int ReserveSegments = 2;

        /// <summary>
        /// 批213 (审查 H2): 校准播放采样率的合理范围 (Hz)。
        /// <para>超出即视为"没提供有效值", 退回被测端点的混音格式 —— 真实捕获端的采样率只会落在
        /// 8k~192k 之间 (44.1k/48k/88.2k/96k/176.4k/192k), 传进一个离谱的值只会让 payload 变得
        /// 巨大或让整轮测量变成"未收到音", 不如明确退回并在结果里说明。</para>
        /// </summary>
        public const int MinRenderRate = 8000;
        /// <summary>见 <see cref="MinRenderRate"/>。</summary>
        public const int MaxRenderRate = 192000;

        /// <summary>
        /// 批213 (审查 H2): 校准播放的采样率该用哪个 —— **以真实分流为准**。
        ///
        /// <para><b>为什么以真实分流为准</b>: 校准量的是"这一路到耳朵的真实延迟", 读数会被直接写进
        /// 卡片延迟, 所以播放条件必须与真实分流输出完全一致 (批206 已统一回调方式/声道数/缓冲/float32,
        /// 漏了采样率这一维)。而真实分流用捕获端采样率是**必须的** —— 分流是把捕获端的 PCM 送到输出端,
        /// 改输出端采样率意味着要在分流内部插重采样 (额外 CPU + 额外延迟 + 新的失效点)。反过来,
        /// 校准改用捕获端采样率没有副作用: 批212 <c>fmtprobe212</c> 实测异采样率 <c>Init</c> 12/12 成功
        /// (AUTOCONVERT 兜底), 批213 <c>rateconv213</c> 实测它不引入可测的额外延迟 (差 0.3ms, 噪声内)。</para>
        ///
        /// <para><b>为什么必须是纯函数</b>: 这一步决定"读数里的链路条件对不对", 却夹在要开真实端点的
        /// <see cref="PlayRun"/> 里, 不抽出来就没法在无声卡的 CI 上钉死它的边界。</para>
        /// </summary>
        /// <param name="requestedRate">真实分流当前捕获端的采样率; 0 = 不知道 (分流没在跑)。</param>
        /// <param name="endpointRate">被测输出端点 <c>MixFormat.SampleRate</c> (旧行为的取值)。</param>
        /// <param name="note">需要告诉用户的条件差异; 正常对齐时为 null。</param>
        /// <returns>实际用于播放的采样率 (Hz)。</returns>
        internal static int ResolveRenderRate(int requestedRate, int endpointRate, out string note)
        {
            note = null;
            int fallback = endpointRate > 0 ? endpointRate : 48000;
            if (requestedRate <= 0)
            {
                note = "未提供分流采样率, 按被测端点混音格式 " + fallback +
                    "Hz 播放 (与真实分流输出采样率可能不同)";
                return fallback;
            }
            if (requestedRate < MinRenderRate || requestedRate > MaxRenderRate)
            {
                note = "分流采样率 " + requestedRate + "Hz 不在合理范围 (" + MinRenderRate + "~" +
                    MaxRenderRate + "Hz), 已按被测端点混音格式 " + fallback +
                    "Hz 播放 (与真实分流输出采样率可能不同)";
                return fallback;
            }
            // 拿到有效值: 即使与端点混音格式不同也不写 note —— 那正是真实分流的做法, 不算差异
            // (与 outChannels 的口径一致: 卡片声道数与端点不同是正常的)。
            return requestedRate;
        }

        /// <summary>把若干条条件差异说明并成一句; 一条都没有时返回 null (表示"本次无差异")。</summary>
        static string JoinNotes(List<string> notes)
        {
            if (notes == null || notes.Count == 0) return null;
            return string.Join("; ", notes.ToArray());
        }

        /// <summary>一路总共要播几段 (预热 + 测量 + 备用)。校准窗的耗时估算与它同源。</summary>
        public static int TotalSegments(int takes)
        {
            if (takes < 1) takes = 1;
            return WarmupSegments + takes + ReserveSegments;
        }

        /// <summary>一路要分析几段 (测量 + 备用; 预热段不参与统计)。</summary>
        public static int MeasurementSegments(int takes)
        {
            if (takes < 1) takes = 1;
            return takes + ReserveSegments;
        }

        /// <summary>
        /// 峰显著度下限 (主峰 / 相关序列均方根)。
        /// <para>相关系数只回答"这段波形像不像扫频", 不回答"它是不是这一段里最突出的东西"。
        /// 音乐很长、扫频很短, 相关系数可能被一两处巧合推到 0.4 以上; 而 PSR 要求峰比整段的
        /// 平均起伏高出一个数量级, 巧合做不到。两者是互补的: 前者防"没收到声", 后者防"被音乐骗"。</para>
        /// <para>这个数是自检里量出来的 (见 CaseMicChirpMatch): 类音乐噪声下真实扫频的 PSR
        /// 与纯噪声的最大 PSR 之间取对数中点, 并留一倍余量。</para>
        /// </summary>
        public const double MinPsr = 9.0;

        /// <summary>
        /// 相关系数下限。
        /// <para>它只用来排除"完全不像扫频"的东西 (纯音乐实测 0.06~0.07), 不是用来判可信度的 ——
        /// 归一化相关系数的分母是"窗内总能量", 音乐一直在响, 分母里绝大部分是音乐,
        /// 于是被系统性压低: 实测音乐 −10dB 时真扫频只到 0.31, −2dB 时只有 0.21,
        /// 而定位误差仍不到半个采样。拿 0.35 去卡它, 等于把能用的结果全判死。</para>
        /// <para>真正的判断交给 <see cref="MinPsr"/> —— 它是尺度无关的, 与音乐多响无关。</para>
        /// </summary>
        public const double MinScore = 0.12;

        /// <summary>可测延迟上限 (毫秒)。超过它扫频会落进下一段, 无法与本段区分。</summary>
        public static double MaxMeasurableMs { get { return MaxMeasurableSeconds * 1000.0; } }

        /// <summary>批256 (P1-5): 给定扫频时长对应的可测延迟上限 (毫秒)。</summary>
        public static double MaxMeasurableMsFor(double chirpSeconds)
        {
            double sec = SegmentSeconds - 0.05 - LeadInSeconds - chirpSeconds + 0.05;
            return Math.Max(0.0, sec * 1000.0);
        }

        /// <summary>批256 (P1-5): 解析低音路回退扫频的上限频率 (Hz)，保底 80Hz、上限 250Hz。</summary>
        internal static double ResolveLowChirpEndHz(CrossoverSettings crossover)
        {
            int fc = (crossover != null && crossover.CutoffHz > 0)
                ? crossover.CutoffHz
                : (int)LowChirpDefaultEndHz;
            if (fc < LowChirpMinEndHz) return LowChirpMinEndHz;
            if (fc > CrossoverSettings.MaxCutoffHz) return CrossoverSettings.MaxCutoffHz;
            return fc;
        }

        enum SampleKind { Unsupported, Float32, Pcm16, Pcm24, Pcm32 }

        // ---------- 采集状态 ----------
        readonly MMDeviceEnumerator enumerator = new MMDeviceEnumerator();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly object gate = new object();
        readonly List<float[]> blocks = new List<float[]>();
        readonly List<double> blockStart = new List<double>();
        readonly List<int> blockIndex = new List<int>();

        MMDevice mic;
        WasapiCapture capture;
        WaveFormat captureFormat;
        SampleKind captureKind;
        int rate;
        int channels;
        int totalSamples;
        volatile bool stopping;
        volatile bool captureFailed;
        Exception captureError;
        string captureDeviceId = "";

        int outLatencyMs = 60;
        /// <summary>
        /// 播放测试音时向端点申请的缓冲 (毫秒)。
        /// <para>必须与实际分流时用的「延迟」档位一致: 不同端点对同一个缓冲请求的实际分配不同
        /// (USB 声卡基本照给, 蓝牙/A2DP 有自己的下限), 所以请求值不同 → 两路的缓冲差跟着变 →
        /// 测出来的**差值**就偏了。这正是"校准完仍有先后"的主因, 所以它由上层按当前档位传入。</para>
        /// </summary>
        public int OutLatencyMs
        {
            get { return outLatencyMs; }
            set { outLatencyMs = Math.Max(5, Math.Min(500, value)); }
        }

        /// <summary>
        /// 外部取消钩子: 返回 true 表示"立刻停下"。
        /// <para>为什么要传进来而不是只在上层两路之间检查: 一路要放 预热 + 测量 + 备用 ≈ 8 秒,
        /// 只在外层检查的话点「停止」后还要再响 5 秒才停, 用户会以为没反应。
        /// 这里在播放等待 (50ms 一片) 和分析逐段之间都会问一次, 停下来的延迟 ≈ 50ms。</para>
        /// <para>它只做"中止", 不做清理 —— 清理仍在 <see cref="Stop"/>/<see cref="Dispose"/>。</para>
        /// </summary>
        public Func<bool> ShouldCancel;

        bool Canceled { get { Func<bool> f = ShouldCancel; return f != null && f(); } }

        public string CaptureDeviceName { get { return mic == null ? "(未打开)" : Devices.DeviceCatalog.SafeName(mic); } }
        public int CaptureRate { get { return rate; } }
        /// <summary>最近一次分析窗内的峰值电平 (dBFS)。用来在失败时告诉用户"麦克风到底听见了多响"，比笼统的"没收到声"好定位。</summary>
        public double LastPeakDb { get; private set; }
        /// <summary>最近一次分析的主峰显著度 (仅不静音模式计算; 静音模式为 0)。</summary>
        public double LastPsr { get; private set; }

        // ==================== 设备枚举 ====================

        /// <summary>列出活动的录音端点。失败返回空表 (没有麦克风/权限被拒都走这里)。</summary>
        public static List<MicDeviceInfo> ListDevices()
        {
            var list = new List<MicDeviceInfo>();
            MMDeviceEnumerator en = null;
            MMDeviceCollection coll = null;
            try
            {
                en = new MMDeviceEnumerator();
                coll = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                for (int i = 0; i < coll.Count; i++)
                {
                    MMDevice d = null;
                    try
                    {
                        d = coll[i];
                        list.Add(new MicDeviceInfo { Id = d.ID, Name = Devices.DeviceCatalog.SafeName(d) });
                    }
                    catch { }
                    finally { if (d != null) { try { d.Dispose(); } catch { } } }
                }
            }
            catch { }
            finally
            {
                // MMDeviceCollection 没有实现 IDisposable (RCW 由 GC 回收), 只释放枚举器
                if (en != null) { try { en.Dispose(); } catch { } }
            }
            return list;
        }

        // ==================== 采集 ====================

        /// <summary>打开录音端点并开始累积。抛异常表示麦克风不可用 (被占用/被隐私设置禁用/设备已移除)。</summary>
        public void Start(string deviceId)
        {
            if (capture != null) throw new InvalidOperationException("采集已启动");
            captureDeviceId = deviceId ?? "";
            try { mic = enumerator.GetDevice(captureDeviceId); }
            catch (Exception ex) { throw new InvalidOperationException("打不开麦克风: " + ex.Message, ex); }
            if (mic == null) throw new InvalidOperationException("麦克风不存在或已拔出");

            capture = new WasapiCapture(mic, false, 100);
            captureFormat = capture.WaveFormat;
            captureKind = KindOf(captureFormat);
            if (captureKind == SampleKind.Unsupported)
                throw new InvalidOperationException("麦克风格式不支持: " + captureFormat);
            rate = captureFormat.SampleRate;
            channels = captureFormat.Channels;

            capture.DataAvailable += OnData;
            capture.RecordingStopped += OnStopped;
            capture.StartRecording();

            // 让采集先跑起来再清空: 丢掉设备刚启动时的那段瞬态 (有些驱动会先吐一段乱码/爆音)
            Thread.Sleep(150);
            lock (gate)
            {
                blocks.Clear();
                blockStart.Clear();
                blockIndex.Clear();
                totalSamples = 0;
                stopping = false;
                captureFailed = false;
                captureError = null;
            }
        }

        void OnStopped(object sender, StoppedEventArgs e)
        {
            if (e != null && e.Exception != null)
            {
                captureError = e.Exception;
                captureFailed = true;
            }
        }

        void OnData(object sender, WaveInEventArgs e)
        {
            if (e == null || e.Buffer == null || e.BytesRecorded <= 0) return;
            try
            {
                double now = clock.Elapsed.TotalSeconds;
                float[] mono = ToMono(e.Buffer, e.BytesRecorded);
                if (mono.Length == 0) return;
                double dur = (double)mono.Length / rate;
                lock (gate)
                {
                    // 这一块数据的"起点时刻" ≈ 收到它的时刻 − 它自身的时长。
                    // 采集侧那段固定延迟 (缓冲 + A/D) 未知但恒定, 两路相减时抵消, 所以不必校准。
                    blockStart.Add(now - dur);
                    blockIndex.Add(totalSamples);
                    blocks.Add(mono);
                    totalSamples += mono.Length;
                }
            }
            catch
            {
                // 单块解析失败不该打断整次校准; 丢一块而已 (后续块的时间戳仍然是自洽的)
            }
        }

        // ==================== 测量 ====================

        /// <summary>
        /// 测量某一路输出设备的端到端延迟。
        /// <para>一次打开播放流, 里面连续走「<see cref="WarmupSegments"/> 段预热 + <paramref name="takes"/> 段测量
        /// + <see cref="ReserveSegments"/> 段备用」。预热段不参与统计, 只用来把端点从空闲推到稳态
        /// (蓝牙要建链、功放要退待机); 测量段由 <see cref="CalibrationDispersionGuard"/> 选窗后取中位数,
        /// 极差反映稳定性。</para>
        /// <para>批206: <paramref name="outChannels"/> = 被测那张卡片的输出声道数 (与真实分流一致)。
        /// 传 0 = 不知道卡片声道数, 退回端点完整 <c>MixFormat</c> 声道数, 并在结果里记下这处差异。</para>
        /// <para>批213: <paramref name="renderSampleRate"/> = 真实分流当前捕获端的采样率 (与真实分流一致)。
        /// 传 0 = 不知道 (分流没在跑), 退回被测端点 <c>MixFormat</c> 采样率, 同样在结果里记下这处差异;
        /// 取值规则见 <see cref="ResolveRenderRate"/>。</para>
        /// </summary>
        public LaneMeasurement MeasureLane(string renderDeviceId, int takes, int outChannels = 0,
            int renderSampleRate = 0)
        {
            return MeasureLaneCore(renderDeviceId, takes, outChannels, renderSampleRate,
                ChirpSeconds, ChirpStartHz, ChirpEndHz, false);
        }

        /// <summary>
        /// 批256 (P1-5): 低音炮专用低频扫频延迟测量（40~<paramref name="endHz"/> Hz, 250ms）。
        /// <para>当内部带 80~120Hz 硬件低通的有源低音炮导致默认宽带扫频 (400~4000Hz) 被衰减至
        /// PSR 不达标时回退调用。回退读数会标记 <see cref="LaneMeasurement.LowFreqFallback"/> = true
        /// 并置空 <see cref="LaneMeasurement.ChirpDb"/>，避免与宽带主声道混比响度（2.1 响度平衡由
        /// <see cref="MeasureBandLevel"/> 的分频段粉红噪声承担）。</para>
        /// </summary>
        public LaneMeasurement MeasureLaneLowFreq(string renderDeviceId, int takes, double endHz,
            int outChannels = 0, int renderSampleRate = 0)
        {
            double hi = endHz < LowChirpMinEndHz ? LowChirpMinEndHz
                : (endHz > CrossoverSettings.MaxCutoffHz ? CrossoverSettings.MaxCutoffHz : endHz);
            LaneMeasurement m = MeasureLaneCore(renderDeviceId, takes, outChannels, renderSampleRate,
                LowChirpSeconds, LowChirpStartHz, hi, true);
            m.LowFreqFallback = true;
            m.ChirpBandLabel = ((int)Math.Round(LowChirpStartHz)) + "~" + ((int)Math.Round(hi)) + "Hz";
            // 不同模板幅度不可与宽带主声道直接比较；2.1 响度平衡由后续分频段粉红噪声承担。
            m.ChirpDb = double.NaN;
            m.SpreadDb = 0;
            return m;
        }

        LaneMeasurement MeasureLaneCore(string renderDeviceId, int takes, int outChannels,
            int renderSampleRate, double chirpSeconds, double startHz, double endHz, bool lowFreqMode)
        {
            if (capture == null) throw new InvalidOperationException("采集尚未启动");
            if (captureFailed) throw new InvalidOperationException("麦克风采集中断: " + (captureError == null ? "未知原因" : captureError.Message));
            if (string.IsNullOrEmpty(renderDeviceId)) throw new InvalidOperationException("该输出卡片没有绑定设备");
            if (Canceled) throw new OperationCanceledException();
            if (takes < 1) takes = 1;
            if (takes > 4) takes = 4;

            MMDevice dev = null;
            try
            {
                try { dev = enumerator.GetDevice(renderDeviceId); }
                catch (Exception ex) { throw new InvalidOperationException("打不开输出设备: " + ex.Message, ex); }
                if (dev == null) throw new InvalidOperationException("输出设备已不在 (被拔出或禁用)");

                List<double> latencies, confidences, psrs, amps;
                List<bool> recClips;
                List<string> errors;
                bool notDetectedOnly;
                string renderUsed, renderNote;
                PlayRun(dev, takes, outChannels, renderSampleRate, chirpSeconds, startHz, endHz, lowFreqMode,
                    out latencies, out confidences, out psrs,
                    out amps, out recClips, out errors, out notDetectedOnly, out renderUsed, out renderNote);
                LaneMeasurement m = FinishMeasurement(latencies, confidences, psrs, amps, recClips, errors, takes, notDetectedOnly);
                m.RenderUsed = renderUsed ?? "";
                m.RenderNote = renderNote;

                // 批265 (O9): 蓝牙/休眠端点冷启动自动补测 1 轮 —— 首轮未收敛且首段显著偏慢时，
                // 复用已唤醒的端点链路自动重测一次，避免用户手动反复重测。严格最多补测 1 轮。
                bool isBt = false;
                try { isBt = Devices.DeviceCatalog.IsBluetooth(dev.FriendlyName); } catch { }
                var firstVerdict = new DispersionVerdict
                {
                    Start = m.UsedFrom,
                    Count = m.UsedCount,
                    LatencyMs = m.LatencyMs,
                    SpreadMs = m.SpreadMs,
                    DriftMs = m.DriftMs,
                    Converged = m.Converged,
                    Note = m.DispersionNote
                };
                if (!Canceled && CalibrationDispersionGuard.ShouldAutoRetryColdStart(firstVerdict, isBt))
                {
                    List<double> lat2, conf2, psr2, amp2;
                    List<bool> clip2;
                    List<string> err2;
                    bool nd2;
                    string used2, note2;
                    PlayRun(dev, takes, outChannels, renderSampleRate, chirpSeconds, startHz, endHz, lowFreqMode,
                        out lat2, out conf2, out psr2,
                        out amp2, out clip2, out err2, out nd2, out used2, out note2);
                    LaneMeasurement m2 = FinishMeasurement(lat2, conf2, psr2, amp2, clip2, err2, takes, nd2);
                    m2.RenderUsed = used2 ?? m.RenderUsed;
                    m2.RenderNote = note2 ?? m.RenderNote;
                    m2.ColdStartRetried = true;
                    var secondVerdict = new DispersionVerdict
                    {
                        Start = m2.UsedFrom,
                        Count = m2.UsedCount,
                        LatencyMs = m2.LatencyMs,
                        SpreadMs = m2.SpreadMs,
                        DriftMs = m2.DriftMs,
                        Converged = m2.Converged,
                        Note = m2.DispersionNote
                    };
                    m2.DispersionNote = CalibrationDispersionGuard.FormatColdStartRetryNote(m.DriftMs, secondVerdict);
                    return m2;
                }
                return m;
            }
            finally { if (dev != null) { try { dev.Dispose(); } catch { } } }
        }

        /// <summary>
        /// 批244: 2.1 分频段粉红噪声响度测量 —— 在该输出设备的实际工作频段（主箱 100~2000Hz / 低音箱 40~100Hz）
        /// 播放带限粉红噪声并从麦克风录音测得带内传递增益（dB），解决普通全频箱当低音时宽带扫频响度与低频实际量感脱节的问题。
        /// </summary>
        public BandLoudnessResult MeasureBandLevel(string renderDeviceId, ChannelFilterRole role,
            CrossoverSettings crossover, double estimatedLatencyMs, int outChannels = 0,
            int renderSampleRate = 0)
        {
            if (capture == null) return new BandLoudnessResult { Note = "采集尚未启动" };
            if (captureFailed) return new BandLoudnessResult { Note = "麦克风采集中断" };
            if (string.IsNullOrEmpty(renderDeviceId)) return new BandLoudnessResult { Note = "未绑定输出设备" };
            if (Canceled) throw new OperationCanceledException();

            MMDevice dev = null;
            try
            {
                try { dev = enumerator.GetDevice(renderDeviceId); }
                catch (Exception ex) { return new BandLoudnessResult { Note = "打不开输出设备: " + ex.Message }; }
                if (dev == null) return new BandLoudnessResult { Note = "输出设备已不在" };

                WaveFormat fmt = dev.AudioClient.MixFormat;
                SampleKind kind = KindOf(fmt);
                if (kind == SampleKind.Unsupported)
                    return new BandLoudnessResult { Note = "输出设备格式不支持" };

                int wantChannels = outChannels > 0 ? outChannels : fmt.Channels;
                string rateNote;
                int renderRate = ResolveRenderRate(renderSampleRate, fmt.SampleRate, out rateNote);
                RenderStreamSettings settings = RenderStreamSettings.Create(outLatencyMs, renderRate, wantChannels);

                double latSec = (double.IsNaN(estimatedLatencyMs) || estimatedLatencyMs < 0)
                    ? 0.0
                    : Math.Min(1.2, estimatedLatencyMs / 1000.0);
                const double settleSec = 0.15;
                double leadSec = settleSec + BandLoudnessProbe.NoiseFloorSeconds + 0.10;
                double tailSec = Math.Max(0.45, latSec + 0.35);

                double refRms;
                float[] mono = BandLoudnessProbe.BuildBandTestSignal(
                    settings.SampleRate, BandLoudnessProbe.SignalSeconds, role, crossover, out refRms);
                byte[] payload = BuildMonoPayload(settings.SampleRate, settings.Channels, SampleKind.Float32,
                    leadSec, mono, tailSec);

                double t0;
                int waitMs = (int)Math.Round((leadSec + BandLoudnessProbe.SignalSeconds + tailSec) * 1000.0) + 150;
                using (var player = settings.CreatePlayer(dev))
                {
                    try
                    {
                        player.Init(new PayloadProvider(settings.ToWaveFormat(), payload));
                    }
                    catch
                    {
                        mono = BandLoudnessProbe.BuildBandTestSignal(
                            fmt.SampleRate, BandLoudnessProbe.SignalSeconds, role, crossover, out refRms);
                        payload = BuildMonoPayload(fmt.SampleRate, fmt.Channels, kind, leadSec, mono, tailSec);
                        player.Init(new PayloadProvider(fmt, payload));
                    }
                    t0 = clock.Elapsed.TotalSeconds;
                    player.Play();
                    for (int waited = 0; waited < waitMs; waited += 50)
                    {
                        if (Canceled || stopping) break;
                        Thread.Sleep(Math.Min(50, waitMs - waited));
                    }
                    try { player.Stop(); } catch { }
                }

                if (Canceled || stopping) throw new OperationCanceledException();

                double dummyOrigin;
                int dummyS0;
                float[] noiseClip = ExtractRecordedWindow(
                    t0 + settleSec, t0 + settleSec + BandLoudnessProbe.NoiseFloorSeconds,
                    out dummyOrigin, out dummyS0);
                float[] signalClip = ExtractRecordedWindow(
                    t0 + leadSec + latSec, t0 + leadSec + latSec + BandLoudnessProbe.SignalSeconds,
                    out dummyOrigin, out dummyS0);

                return BandLoudnessProbe.AnalyzeBandRecording(
                    noiseClip, signalClip, rate, role, crossover, refRms);
            }
            finally { if (dev != null) { try { dev.Dispose(); } catch { } } }
        }

        /// <summary>
        /// 批247 (P2-5): 2.1 分频区相位自动判定 —— 按各路已测延迟补偿同步播放两段分频过渡带粉红噪声
        ///（A 段低音 0°、B 段低音 180° 反相），比较麦克风处叠加响度并推荐低频更饱满的一档。
        /// 所有播放器严格经 <see cref="RenderStreamSettings.CreatePlayer"/> 构造。
        /// </summary>
        public PolarityProbeResult MeasureSubPolarity(IList<CalibLane> mainLanes, CalibLane subLane,
            CrossoverSettings crossover, int renderSampleRate = 0)
        {
            if (capture == null || captureFailed)
                return new PolarityProbeResult { Note = "麦克风采集不可用" };
            if (mainLanes == null || mainLanes.Count == 0 || subLane == null || string.IsNullOrEmpty(subLane.DeviceId))
                return new PolarityProbeResult { Note = "缺少主声道或低音通道" };
            if (Canceled || stopping) throw new OperationCanceledException();

            var all = new List<CalibLane>(mainLanes.Count + 1);
            var isSub = new List<bool>(mainLanes.Count + 1);
            double maxMeasuredMs = 0.0;
            for (int i = 0; i < mainLanes.Count; i++)
            {
                if (mainLanes[i] == null || string.IsNullOrEmpty(mainLanes[i].DeviceId)) continue;
                all.Add(mainLanes[i]);
                isSub.Add(false);
                if (!double.IsNaN(mainLanes[i].MeasuredMs) && mainLanes[i].MeasuredMs > maxMeasuredMs)
                    maxMeasuredMs = mainLanes[i].MeasuredMs;
            }
            if (all.Count == 0) return new PolarityProbeResult { Note = "无有效主声道" };
            all.Add(subLane);
            isSub.Add(true);
            if (!double.IsNaN(subLane.MeasuredMs) && subLane.MeasuredMs > maxMeasuredMs)
                maxMeasuredMs = subLane.MeasuredMs;

            var devs = new List<MMDevice>(all.Count);
            var players = new List<WasapiOut>(all.Count);
            try
            {
                const double baseLeadSec = 0.25;
                const double gapSec = 0.35;
                double segSec = BandLoudnessProbe.PolaritySegmentSeconds;
                double maxLatSec = Math.Min(1.2, Math.Max(0.0, maxMeasuredMs / 1000.0));
                double tailSec = Math.Max(0.45, maxLatSec + 0.35);

                for (int i = 0; i < all.Count; i++)
                {
                    CalibLane lane = all[i];
                    MMDevice dev = enumerator.GetDevice(lane.DeviceId);
                    if (dev == null) return new PolarityProbeResult { Note = "输出设备不可用: " + lane.Display };
                    devs.Add(dev);

                    WaveFormat fmt = dev.AudioClient.MixFormat;
                    SampleKind kind = KindOf(fmt);
                    if (kind == SampleKind.Unsupported)
                        return new PolarityProbeResult { Note = "输出设备格式不支持: " + lane.Display };

                    int wantCh = lane.OutChannels > 0 ? lane.OutChannels : fmt.Channels;
                    string rateNote;
                    int renderRate = ResolveRenderRate(renderSampleRate, fmt.SampleRate, out rateNote);
                    RenderStreamSettings settings = RenderStreamSettings.Create(outLatencyMs, renderRate, wantCh);

                    double laneDelaySec = lane.HasSuggestion
                        ? lane.SuggestedTenthMs / 10000.0
                        : Math.Max(0.0, (maxMeasuredMs - (double.IsNaN(lane.MeasuredMs) ? maxMeasuredMs : lane.MeasuredMs)) / 1000.0);
                    double leadA = baseLeadSec + laneDelaySec;

                    float[] mainSig, subSig;
                    BandLoudnessProbe.BuildPolarityTestSignals(settings.SampleRate, segSec, crossover, out mainSig, out subSig);
                    float[] segA = isSub[i] ? subSig : mainSig;
                    float[] segB = isSub[i] ? NegateCopy(subSig) : mainSig;
                    byte[] payload = BuildDualSegmentPayload(settings.SampleRate, settings.Channels, SampleKind.Float32,
                        leadA, segA, gapSec, segB, tailSec);

                    WasapiOut player = settings.CreatePlayer(dev);
                    players.Add(player);
                    try
                    {
                        player.Init(new PayloadProvider(settings.ToWaveFormat(), payload));
                    }
                    catch
                    {
                        BandLoudnessProbe.BuildPolarityTestSignals(fmt.SampleRate, segSec, crossover, out mainSig, out subSig);
                        segA = isSub[i] ? subSig : mainSig;
                        segB = isSub[i] ? NegateCopy(subSig) : mainSig;
                        payload = BuildDualSegmentPayload(fmt.SampleRate, fmt.Channels, kind,
                            leadA, segA, gapSec, segB, tailSec);
                        player.Init(new PayloadProvider(fmt, payload));
                    }
                }

                // 屏障并行起播所有参与路，确保 0°/180° 两段中主箱与低音箱按各自补偿延迟同刻到达麦克风
                int n = players.Count;
                var ready = new CountdownEvent(n);
                var go = new ManualResetEventSlim(false);
                var threads = new Thread[n];
                for (int i = 0; i < n; i++)
                {
                    int idx = i;
                    var t = new Thread(delegate ()
                    {
                        try
                        {
                            ready.Signal();
                            go.Wait();
                            players[idx].Play();
                        }
                        catch { }
                    }) { IsBackground = true, Name = "PolarityPlay-" + idx };
                    threads[i] = t;
                    t.Start();
                }
                ready.Wait(1000);
                double t0 = clock.Elapsed.TotalSeconds;
                go.Set();
                for (int i = 0; i < n; i++) threads[i].Join(2000);
                ready.Dispose();
                go.Dispose();

                double totalSec = baseLeadSec + maxLatSec + segSec + gapSec + segSec + tailSec;
                int waitMs = (int)Math.Round(totalSec * 1000.0) + 150;
                for (int waited = 0; waited < waitMs; waited += 50)
                {
                    if (Canceled || stopping) break;
                    Thread.Sleep(Math.Min(50, waitMs - waited));
                }
                for (int i = 0; i < players.Count; i++) { try { players[i].Stop(); } catch { } }
                if (Canceled || stopping) throw new OperationCanceledException();

                double dummyOrigin;
                int dummyS0;
                double arrA = t0 + baseLeadSec + maxLatSec;
                double arrB = arrA + segSec + gapSec;
                float[] recNormal = ExtractRecordedWindow(arrA, arrA + segSec, out dummyOrigin, out dummyS0);
                float[] recInverted = ExtractRecordedWindow(arrB, arrB + segSec, out dummyOrigin, out dummyS0);
                return BandLoudnessProbe.EvaluatePolarityPair(recNormal, recInverted, rate, crossover);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return new PolarityProbeResult { Note = "相位同步测量失败: " + ex.Message };
            }
            finally
            {
                for (int i = 0; i < players.Count; i++) { try { players[i].Dispose(); } catch { } }
                for (int i = 0; i < devs.Count; i++) { try { devs[i].Dispose(); } catch { } }
            }
        }

        static float[] NegateCopy(float[] src)
        {
            var dst = new float[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = -src[i];
            return dst;
        }

        static byte[] BuildDualSegmentPayload(int playRate, int ch, SampleKind kind,
            double leadA, float[] segA, double gapSec, float[] segB, double tailSec)
        {
            int bytesPer = kind == SampleKind.Pcm16 ? 2 : (kind == SampleKind.Pcm24 ? 3 : 4);
            int fLead = Math.Max(0, (int)Math.Round(leadA * playRate));
            int fGap = Math.Max(0, (int)Math.Round(gapSec * playRate));
            int fTail = Math.Max(0, (int)Math.Round(tailSec * playRate));
            int lenA = segA != null ? segA.Length : 0;
            int lenB = segB != null ? segB.Length : 0;
            long totalFrames = (long)fLead + lenA + fGap + lenB + fTail;
            var buf = new byte[totalFrames * ch * bytesPer];
            for (int i = 0; i < lenA; i++)
            {
                float v = segA[i];
                int at = (fLead + i) * ch;
                for (int c = 0; c < ch; c++) WriteSample(buf, (at + c) * bytesPer, kind, v);
            }
            int startB = fLead + lenA + fGap;
            for (int i = 0; i < lenB; i++)
            {
                float v = segB[i];
                int at = (startB + i) * ch;
                for (int c = 0; c < ch; c++) WriteSample(buf, (at + c) * bytesPer, kind, v);
            }
            return buf;
        }

        /// <summary>
        /// 各段读数 → 单路结果: 取最差 PSR、最大相关, 再由离散度守卫选窗取中位数与极差。
        /// <para>批211: 读数不再"全段取中位数"。守卫先判前导段是否仍在预热 (首段明显偏慢),
        /// 是就把窗口往后滑; 滑不动 (预热不足) 时 <see cref="LaneMeasurement.Converged"/> = false,
        /// 由上层拒判 —— 这正是批210 实测到的蓝牙冷启动假读数 (560~650ms vs 热链路 300ms) 的兜底。</para>
        /// </summary>
        static LaneMeasurement FinishMeasurement(List<double> latencies, List<double> confidences,
            List<double> psrs, List<double> amps, List<bool> recClips, List<string> errors, int takes,
            bool notDetectedOnly = false)
        {
            var result = new LaneMeasurement { Takes = takes, LatencyMs = double.NaN, Confidence = 0 };
            for (int i = 0; i < latencies.Count; i++)
            {
                result.Samples.Add(latencies[i]);
                if (i < confidences.Count && confidences[i] > result.Confidence)
                    result.Confidence = confidences[i];
            }
            // 取最差的一段: 三千里有一段被音乐盖住, 这一路就该被质疑, 不能拿最好的那段交差。
            result.Psr = double.MaxValue;
            for (int i = 0; i < psrs.Count; i++) if (psrs[i] < result.Psr) result.Psr = psrs[i];
            if (result.Psr == double.MaxValue) result.Psr = 0;
            if (result.Samples.Count == 0)
            {
                if (errors != null && errors.Count > 0)
                {
                    if (notDetectedOnly) throw new ChirpNotDetectedException(errors[0]);
                    throw new InvalidOperationException(errors[0]);
                }
                throw new ChirpNotDetectedException("测量失败 (未取到有效样本)");
            }

            // 批211: 离散度守卫选窗。Samples 保留**全部**实测段 (含被丢弃的预热残留), 便于界面逐条打印。
            DispersionVerdict verdict = CalibrationDispersionGuard.Evaluate(result.Samples, takes);
            result.UsedFrom = verdict.Start;
            result.UsedCount = verdict.Count;
            result.DroppedWarmup = verdict.Start;
            result.Converged = verdict.Converged;
            result.DriftMs = verdict.DriftMs;
            result.DispersionNote = verdict.Note;
            result.LatencyMs = verdict.LatencyMs;
            result.SpreadMs = verdict.SpreadMs;
            result.Takes = result.Samples.Count;
            // 批233: 响度与延迟必须同源 —— 同一个采用窗口, 否则守卫丢掉前几段时两边基准不一致。
            // 批244 (审查 B3): 同时传入各段原始录音窗硬削顶标志。
            double chirpDb, chirpSpread;
            bool chirpClipped;
            SummarizeChirpDb(amps, verdict.Start, verdict.Count,
                out chirpDb, out chirpSpread, out chirpClipped, recClips);
            result.ChirpDb = chirpDb;
            result.SpreadDb = chirpSpread;
            result.Clipped = chirpClipped;
            return result;
        }

        /// <summary>
        /// 批233: 各段扫频幅度 → 单路响度读数 (dB 中位数 + 极差 + 削顶标志)。
        /// <para>只在离散度守卫的采用窗口里统计: 窗口外要么是预热残留 (蓝牙冷启动那几段幅度也不同),
        /// 要么已被守卫判掉, 混进来会把"这一路有多响"拉偏。</para>
        /// <para>中位数而不是平均: 音乐在某一段特别响时那一段的幅度会被抬高, 平均会被它拖走。</para>
        /// </summary>
        internal static void SummarizeChirpDb(IList<double> amps, int from, int count,
            out double chirpDb, out double spreadDb, out bool clipped)
        {
            SummarizeChirpDb(amps, from, count, out chirpDb, out spreadDb, out clipped, null);
        }

        /// <summary>
        /// 批244 (审查 B3): 同上，但额外检查采用窗口内各段原始录音峰值是否触发硬削顶 (<see cref="RecordingClipPeak"/>)。
        /// </summary>
        internal static void SummarizeChirpDb(IList<double> amps, int from, int count,
            out double chirpDb, out double spreadDb, out bool clipped, IList<bool> recClips)
        {
            chirpDb = double.NaN;
            spreadDb = 0;
            clipped = false;
            if (amps == null || amps.Count == 0) return;

            int lo = Math.Max(0, from), hi = Math.Min(amps.Count, from + count);
            if (hi <= lo) { lo = 0; hi = amps.Count; }   // 守卫没给出窗口 (拒判) → 统计全部段

            var db = new List<double>(Math.Max(1, hi - lo));
            double peak = 0;
            bool anyRecClip = false;
            for (int i = lo; i < hi; i++)
            {
                double a = amps[i];
                if (double.IsNaN(a) || double.IsInfinity(a) || a <= 1e-7) continue;
                db.Add(20.0 * Math.Log10(a));
                if (a > peak) peak = a;
                if (recClips != null && i < recClips.Count && recClips[i]) anyRecClip = true;
            }
            if (db.Count == 0) return;

            db.Sort();
            chirpDb = db.Count % 2 == 1
                ? db[db.Count / 2]
                : 0.5 * (db[db.Count / 2 - 1] + db[db.Count / 2]);
            spreadDb = db[db.Count - 1] - db[0];
            clipped = peak >= ClippedAmplitude || anyRecClip;
        }

        /// <summary>批244 (审查 B3): 计算命中扫频时间窗内的原始录音最大绝对值。</summary>
        internal static float WindowPeak(float[] seg, double offset, int length)
        {
            if (seg == null || seg.Length == 0 || length <= 0) return 0f;
            int start = Math.Max(0, (int)Math.Floor(offset));
            int end = Math.Min(seg.Length, (int)Math.Ceiling(offset) + length);
            float peak = 0f;
            for (int i = start; i < end; i++)
            {
                float a = Math.Abs(seg[i]);
                if (a > peak) peak = a;
            }
            return peak;
        }

        /// <summary>
        /// 在**同一个播放流**里连播 预热段 + 测量段 + 备用段, 再逐段定位扫频。
        ///
        /// <para><b>为什么要一个流</b>: 每次新建 WasapiOut 都会让端点重新激活 —— 蓝牙 A2DP 建链、
        /// USB 声卡退出省电, 首包要晚几十到几百毫秒, 而且每次都不同。逐次新建流测出来的是
        /// "冷启动延迟", 与分流运行时的持续流不是一回事, 差值也因此被放大/压缩。
        /// 流内分段则从第二段起就是稳态。</para>
        ///
        /// <para><b>时基</b>: 流内段间隔精确等于 <see cref="SegmentSeconds"/> (由设备时钟驱动),
        /// 所以第 k 段的起点 = t0 + (预热段数 + k) × 段长。t0 是调用 Play() 的时刻, 它到真正出声
        /// 还有一段固定延迟 (预填充 + 端点缓冲), 这段被算进结果里 —— 这正是运行时分流也要付的成本,
        /// 而且两路同源可比。</para>
        ///
        /// <para>批211: 测量段之后多播 <see cref="ReserveSegments"/> 段备用 —— 播放是一次性排好的,
        /// 守卫要把窗口往后滑时直接分析这些段即可, 不必重开流。</para>
        /// <para>批213: <paramref name="renderSampleRate"/> 由 <see cref="ResolveRenderRate"/> 决定实际播放采样率;
        /// 扫频按绝对时间生成 (频率轨迹与采样率无关), 所以播放采样率与采集采样率不同也仍然能相关出尖峰。</para>
        /// </summary>
        void PlayRun(MMDevice dev, int takes, int outChannels, int renderSampleRate,
            double chirpSeconds, double startHz, double endHz, bool lowFreqMode,
            out List<double> latencies, out List<double> confidences,
            out List<double> psrs, out List<double> amps, out List<bool> recClips,
            out List<string> errors, out bool notDetectedOnly, out string renderUsed, out string renderNote)
        {
            latencies = new List<double>();
            confidences = new List<double>();
            psrs = new List<double>();
            amps = new List<double>();
            recClips = new List<bool>();
            errors = new List<string>();
            notDetectedOnly = false;
            renderUsed = "";
            renderNote = null;

            WaveFormat fmt = dev.AudioClient.MixFormat;
            SampleKind kind = KindOf(fmt);
            if (kind == SampleKind.Unsupported)
                throw new InvalidOperationException("输出设备格式不支持: " + fmt);

            int segments = TotalSegments(takes);
            int measureSegments = MeasurementSegments(takes);

            // 批206: 与真实分流输出走同一个配置对象 —— 事件回调 + 卡片输出声道数 + 同一个缓冲请求 + float32。
            // 旧实现这里用轮询回调和端点完整 MixFormat, 链路差异会被直接算进读数。
            // 批213: 采样率这一维也统一 —— 以真实分流的捕获端采样率为准 (分流没在跑时退回端点格式)。
            int wantChannels = outChannels > 0 ? outChannels : fmt.Channels;
            string rateNote;
            int renderRate = ResolveRenderRate(renderSampleRate, fmt.SampleRate, out rateNote);
            RenderStreamSettings settings = RenderStreamSettings.Create(outLatencyMs, renderRate, wantChannels);
            byte[] payload = lowFreqMode
                ? BuildPayload(settings.SampleRate, settings.Channels, SampleKind.Float32, segments, chirpSeconds, startHz, endHz)
                : BuildPayload(settings.SampleRate, settings.Channels, SampleKind.Float32, segments);
            renderUsed = settings.Describe();

            // 校准必须知道"这次和真实输出是不是同一套条件": 卡片声道数/分流采样率未知时只能退回端点格式,
            // 这时读数里混进了与真实输出不同的链路差异, 必须明说, 不能悄悄算进去。
            // 反过来, 卡片声道数或采样率与端点 MixFormat 不同是**正常**的 —— 那正是真实输出的做法, 不算差异。
            // 两条说明可能同时成立 (分流没在跑 + 卡片声道数未知), 所以并成一句而不是互相覆盖。
            var notes = new List<string>();
            if (outChannels <= 0)
                notes.Add("未提供卡片输出声道数, 按端点混音格式 " + fmt.Channels + "ch 播放 (与真实分流输出声道数可能不同)");
            if (rateNote != null) notes.Add(rateNote);
            renderNote = JoinNotes(notes);

            double t0;
            int waitMs = (int)Math.Round(segments * SegmentSeconds * 1000) + 400;
            using (var player = settings.CreatePlayer(dev))
            {
                try
                {
                    player.Init(new PayloadProvider(settings.ToWaveFormat(), payload));
                }
                catch (Exception ex)
                {
                    // 设备拒绝这个格式 (例如卡片声道数超过端点实际声道数, 或端点不肯为该采样率开 AUTOCONVERT)
                    // → 退回端点混音格式, payload 必须跟着重新生成 —— 两种格式的字节布局不同, 混用会直接播出噪声。
                    if (lowFreqMode)
                        payload = BuildPayload(fmt.SampleRate, fmt.Channels, kind, segments, chirpSeconds, startHz, endHz);
                    else
                        payload = BuildPayload(fmt.SampleRate, fmt.Channels, kind, segments);
                    player.Init(new PayloadProvider(fmt, payload));
                    renderUsed = fmt.SampleRate + "Hz/" + fmt.Channels + "ch/" + kind + "/事件回调/" + settings.LatencyMs + "ms";
                    notes.Add("目标格式 (" + settings.Describe() + ") 被设备拒绝 (" + ex.Message +
                        "), 已退回端点混音格式; 本次读数与真实分流输出不在同一条件下");
                    renderNote = JoinNotes(notes);
                }
                t0 = clock.Elapsed.TotalSeconds;
                player.Play();
                // 等待这段播完。切成 50ms 一片是为了让「停止」能马上生效:
                // 一觉睡 8 秒的话, 用户点了停止还要听满 8 秒的扫频。
                for (int waited = 0; waited < waitMs; waited += 50)
                {
                    if (Canceled) break;
                    int slice = Math.Min(50, waitMs - waited);
                    Thread.Sleep(slice);
                }
                try { player.Stop(); } catch { }
            }

            if (Canceled) return;
            int notDetectedErrors = 0;
            for (int k = 0; k < measureSegments; k++)
            {
                if (stopping || Canceled) return;
                double segT0 = t0 + (WarmupSegments + k) * SegmentSeconds;
                try
                {
                    double ms, conf, psr, amp;
                    bool recClipped;
                    Analyze(segT0, chirpSeconds, startHz, endHz, lowFreqMode,
                        out ms, out conf, out psr, out amp, out recClipped);
                    latencies.Add(ms);
                    confidences.Add(conf);
                    psrs.Add(psr);
                    // 幅度与硬削顶标志只在成功的那一段才有值: 失败段不塞入, 列表恒等长。
                    amps.Add(amp);
                    recClips.Add(recClipped);
                }
                catch (ChirpNotDetectedException ex)
                {
                    // 单段失败不放弃整路: 取其余段的中位数仍然可用
                    notDetectedErrors++;
                    errors.Add(ex.Message);
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                }
            }
            notDetectedOnly = errors.Count > 0 && notDetectedErrors == errors.Count;
        }

        /// <summary>从连续采集缓冲中按单原点时基提取 <c>[winStart, winEnd)</c> 对应的录音样本。</summary>
        float[] ExtractRecordedWindow(double winStart, double winEnd, out double origin, out int s0)
        {
            origin = 0;
            s0 = 0;
            int n = (int)Math.Round((winEnd - winStart) * rate);
            if (n <= 0) return null;

            int[] absIdx;
            float[][] datas;
            lock (gate)
            {
                if (blocks.Count == 0) return null;
                double lo = winStart - 0.25, hi = winEnd + 0.25;
                var near = new List<double>();
                for (int b = 0; b < blocks.Count; b++)
                {
                    double t = blockStart[b];
                    if (t + (double)blocks[b].Length / rate < lo || t > hi) continue;
                    near.Add(t - (double)blockIndex[b] / rate);
                }
                if (near.Count < 3)
                {
                    near.Clear();
                    for (int b = 0; b < blocks.Count; b++)
                        near.Add(blockStart[b] - (double)blockIndex[b] / rate);
                }
                near.Sort();
                origin = near[near.Count / 2];
                datas = blocks.ToArray();
                absIdx = blockIndex.ToArray();
            }

            s0 = (int)Math.Round((winStart - origin) * rate);
            var seg = new float[n];
            for (int b = 0; b < datas.Length; b++)
            {
                int abs = absIdx[b];
                int len = datas[b].Length;
                if (abs + len <= s0 || abs >= s0 + n) continue;
                int from = Math.Max(0, s0 - abs);
                int to = Math.Min(len, s0 + n - abs);
                int dst = abs + from - s0;
                for (int i = from; i < to; i++) seg[dst + (i - from)] = datas[b][i];
            }
            return seg;
        }

        /// <summary>在已录到的样本里定位本段扫频的起点。<paramref name="segT0"/> = 该段在时间轴上的起点。</summary>
        void Analyze(double segT0, double chirpSeconds, double startHz, double endHz, bool lowFreqMode,
            out double latencyMs, out double confidence, out double psr,
            out double amplitude, out bool recClipped)
        {
            psr = 0;
            amplitude = 0;
            recClipped = false;
            LastPsr = 0;
            // 分析窗卡死在本段内: 往前留 50ms 兜住时基误差, 往后留到段末前 50ms —— 再往后就可能
            // 抓到**下一段**的扫频 (流内分段是首尾相接的), 那会把结果算成"延迟 = 段长"。
            const double preRoll = 0.05;
            double segStart = segT0 - preRoll;
            double segEnd = segT0 + SegmentSeconds - 0.05;

            double origin;
            int s0;
            float[] seg = ExtractRecordedWindow(segStart, segEnd, out origin, out s0);
            if (seg == null) { latencyMs = double.NaN; confidence = 0; psr = 0; return; }
            int n = seg.Length;

            float peak = 0;
            for (int i = 0; i < n; i++) { float a = Math.Abs(seg[i]); if (a > peak) peak = a; }
            LastPeakDb = peak <= 0 ? -120.0 : 20.0 * Math.Log10(peak);

            // 唯一的定位路径: 整段匹配滤波 (见 ChirpMatch)。没有"先粗定位再窄窗互相关"那一步,
            // 因为那一步的前提是"段里只有扫频" —— 音乐正在放的时候不成立。
            // 批256 (P1-5): 低频回退模式对 seg 与 tmpl 施加相同带通滤波，消除中高频噪声压制且保持 0 群延迟偏置。
            double minScore = lowFreqMode ? LowMinScore : MinScore;
            double minPsr = lowFreqMode ? LowMinPsr : MinPsr;
            double maxMs = lowFreqMode ? MaxMeasurableMsFor(chirpSeconds) : MaxMeasurableMs;
            int tmplLen = Math.Max(32, (int)Math.Round(chirpSeconds * rate));

            string fail = null;
            FullChirpHit hit = LocateChirp(seg, rate, chirpSeconds, startHz, endHz, lowFreqMode);
            confidence = hit.Score;
            psr = hit.Psr;
            LastPsr = hit.Psr;
            double offset = hit.Offset;

            if (!hit.Found)
            {
                fail = "麦克风没有收到测试音 (峰值 " + LastPeakDb.ToString("0") + " dBFS)。" +
                    "请确认麦克风没被静音/禁用、选的是正确的录音设备、该路音量不是 0。";
            }
            else if (hit.Score < minScore)
            {
                fail = "测试音被环境声盖住了 (波形相似度 " + hit.Score.ToString("0.00") + " < " +
                    minScore.ToString("0.00") + "，峰值 " + LastPeakDb.ToString("0") + " dBFS)。" +
                    "请调高该路音量、把麦克风挪近一些, 再重试一次。";
            }
            else if (hit.Psr < minPsr)
            {
                // 最关键的保护: 音乐响到一定程度, 相关序列的底噪被抬高, 真峰与假峰的差距缩小,
                // 此时**给一个数不如不给** —— 一个偏了几十毫秒的延迟会让声场比不校准更歪,
                // 而用户没法从界面上看出它是错的。
                fail = "测试音被音乐盖住了 (峰显著度 " + hit.Psr.ToString("0.0") + " < " +
                    minPsr.ToString("0.0") + "，峰值 " + LastPeakDb.ToString("0") + " dBFS)。" +
                    "请调高该路音量或暂时把音乐音量调小, 再重试一次。";
            }

            if (fail != null)
            {
                latencyMs = double.NaN;
                throw new ChirpNotDetectedException(fail);
            }

            double arrival = origin + (s0 + offset) / rate;
            latencyMs = (arrival - segT0 - LeadInSeconds) * 1000.0;
            // 批233: 扫频自身的幅度 (相对模板)。只在成功路径上赋值 —— 失败段不该参与响度统计。
            amplitude = hit.Amplitude;
            // 批244 (审查 B3): 检查命中扫频时间窗内的原始录音峰值，防止重度硬削顶把幅度压低造成漏判。
            recClipped = WindowPeak(seg, hit.Offset, tmplLen) >= RecordingClipPeak;

            // 超量程: 说明"扫频"其实是被本段窗口边缘截到的下一段 (或者端点延迟异常大)。
            // 报错而不是给一个假值 —— 一个偏了整整一段的数字会让补偿方向都错。
            if (latencyMs < -20 || latencyMs > maxMs)
            {
                double bad = latencyMs;
                latencyMs = double.NaN;
                throw new InvalidOperationException(
                    "测得的延迟 " + bad.ToString("0") + " ms 超出量程 (0~" +
                    maxMs.ToString("0") + " ms)。" +
                    "多半是该端点延迟异常大, 或麦克风先听到了别的声源 (另一只音箱/回声)。");
            }
        }

        public void Stop()
        {
            stopping = true;
            if (capture != null)
            {
                try { capture.StopRecording(); } catch { }
                try { capture.Dispose(); } catch { }
                capture = null;
            }
            if (mic != null) { try { mic.Dispose(); } catch { } mic = null; }
            lock (gate)
            {
                blocks.Clear();
                blockStart.Clear();
                blockIndex.Clear();
                totalSamples = 0;
            }
        }

        public void Dispose()
        {
            try { Stop(); } catch { }
            try { enumerator.Dispose(); } catch { }
        }

        // ==================== 信号与算法 ====================

        /// <summary>
        /// 生成扫频模板 (单声道, 汉宁包络)。播放与互相关用的是**同一个函数、同一段时长**,
        /// 只是采样率可能不同 (输出 48k / 麦克风 44.1k), 频率随绝对时间的变化轨迹一致,
        /// 所以互相关的峰仍然尖锐。
        /// </summary>
        public static float[] BuildChirp(int sampleRate)
        {
            return BuildChirp(sampleRate, ChirpSeconds);
        }

        /// <summary>
        /// 指定时长的扫频模板。播放侧与相关侧必须用**同一个时长**, 否则模板和录音对不上, 峰会糊掉。
        /// </summary>
        public static float[] BuildChirp(int sampleRate, double seconds)
        {
            return BuildChirp(sampleRate, seconds, ChirpStartHz, ChirpEndHz);
        }

        /// <summary>
        /// 批256 (P1-5): 指定时长与起止频率的线性扫频模板 (汉宁窗包络)。
        /// </summary>
        public static float[] BuildChirp(int sampleRate, double seconds, double startHz, double endHz)
        {
            int n = (int)Math.Round(seconds * sampleRate);
            if (n < 32) n = 32;
            var s = new float[n];
            double dt = 1.0 / sampleRate;
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double frac = (double)i / (n - 1);                       // 0..1
                double f = startHz + (endHz - startHz) * frac;
                double env = 0.5 - 0.5 * Math.Cos(2 * Math.PI * frac);  // 汉宁窗: 两端归零, 边界不留咔哒声
                s[i] = (float)(Math.Sin(phase) * env);
                phase += 2 * Math.PI * f * dt;
            }
            return s;
        }

        /// <summary>
        /// 批256 (P1-5): 低频回退匹配前的对称带通预处理 (30Hz HPF + 4 阶 1.25×fc LPF)。
        /// <para>对录音段与模板施加完全相同的 LTI 滤波器，群延迟在互相关中精确抵消（0 ms 偏置），
        /// 同时滤除中高频音乐/环境噪底对归一化相关分母的压制。</para>
        /// </summary>
        internal static float[] ApplyLowBandFilter(float[] samples, int sampleRate, double endHz)
        {
            if (samples == null || samples.Length == 0) return samples;
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            double loHz = 30.0;
            double hiHz = Math.Min(sr * 0.40, Math.Max(endHz * 1.25, 100.0));
            BiquadSection hpf = BiquadSection.ButterworthHighPass(sr, loHz);
            BiquadSection lpf1 = BiquadSection.ButterworthLowPass(sr, hiHz);
            BiquadSection lpf2 = BiquadSection.ButterworthLowPass(sr, hiHz);
            var outBuf = new float[samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                double v = hpf.Process(samples[i]);
                v = lpf1.Process(v);
                v = lpf2.Process(v);
                outBuf[i] = (float)v;
            }
            return outBuf;
        }

        /// <summary>
        /// 批256 (P1-5): 在录音段内定位指定频段的扫频（宽带直通；低频回退启用对称带通预处理）。
        /// </summary>
        internal static FullChirpHit LocateChirp(float[] seg, int sampleRate, double seconds,
            double startHz, double endHz, bool lowBandFilter)
        {
            float[] tmpl = BuildChirp(sampleRate, seconds, startHz, endHz);
            if (!lowBandFilter) return ChirpMatch.Locate(seg, tmpl);
            float[] segF = ApplyLowBandFilter(seg, sampleRate, endHz);
            float[] tmplF = ApplyLowBandFilter(tmpl, sampleRate, endHz);
            // 批256 (P1-5): 低频窄带扫频的自相关主瓣与载波旁瓣宽达 ±20ms，必须关闭 PickDirect
            // （PickDirect 假设主瓣仅 ±0.3ms，用于宽带分离直达/反射，在低频会误跳到前置自相关旁瓣）。
            return ChirpMatch.Locate(segF, tmplF, false);
        }

        // ==================== 采样格式转换 ====================

        static SampleKind KindOf(WaveFormat f)
        {
            // 与主分流共用格式门: 尤其不能只取 Extensible.SubFormat.Data1 就放行，
            // 必须同时核对标准 PCM/IEEE-float GUID 的完整值与帧对齐。
            try
            {
                switch (CaptureFormat.Parse(f).Kind)
                {
                    case CaptureSampleKind.Float32: return SampleKind.Float32;
                    case CaptureSampleKind.Pcm16: return SampleKind.Pcm16;
                    case CaptureSampleKind.Pcm24: return SampleKind.Pcm24;
                    case CaptureSampleKind.Pcm32: return SampleKind.Pcm32;
                    default: return SampleKind.Unsupported;
                }
            }
            catch { return SampleKind.Unsupported; }
        }

        /// <summary>
        /// 按目标格式生成整段播放缓冲: <paramref name="segments"/> 个首尾相接的等长段,
        /// 每段 = 前导静音 + 扫频 + 余量 (所有声道同相)。
        /// <para>批206: 参数从"端点格式"改成显式的 采样率/声道数/采样类型 ——
        /// 校准要按卡片的输出声道数播放, 不能再被端点 <c>MixFormat</c> 绑死。</para>
        /// </summary>
        byte[] BuildPayload(int rate, int channels, SampleKind kind, int segments)
        {
            return BuildPayload(rate, channels, kind, segments, ChirpSeconds, ChirpStartHz, ChirpEndHz);
        }

        byte[] BuildPayload(int rate, int channels, SampleKind kind, int segments,
            double chirpSeconds, double startHz, double endHz)
        {
            if (segments < 1) segments = 1;
            int r = rate;
            int ch = channels;
            int bytesPer = kind == SampleKind.Pcm16 ? 2 : (kind == SampleKind.Pcm24 ? 3 : 4);
            int segLen = (int)Math.Round(SegmentSeconds * r);
            int lead = (int)Math.Round(LeadInSeconds * r);
            float[] chirp = BuildChirp(r, chirpSeconds, startHz, endHz);
            long total = (long)segLen * segments;
            var buf = new byte[total * ch * bytesPer];
            for (int s = 0; s < segments; s++)
            {
                int segStartFrame = s * segLen;
                for (int i = 0; i < chirp.Length; i++)
                {
                    int frame = lead + i;
                    if (frame >= segLen) break;          // 段长被削到放不下扫频时截断 (正常人不会)
                    float v = chirp[i] * PlayGain;
                    int at = (segStartFrame + frame) * ch;
                    for (int c = 0; c < ch; c++)
                        WriteSample(buf, (at + c) * bytesPer, kind, v);
                }
            }
            return buf;
        }

        /// <summary>批244: 将单声道带限粉红噪声按前导静音 + 信号 + 尾部静音封装为多声道 PCM/Float32 缓冲。</summary>
        static byte[] BuildMonoPayload(int playRate, int ch, SampleKind kind,
            double leadSec, float[] mono, double tailSec)
        {
            int bytesPer = kind == SampleKind.Pcm16 ? 2 : (kind == SampleKind.Pcm24 ? 3 : 4);
            int leadFrames = Math.Max(0, (int)Math.Round(leadSec * playRate));
            int tailFrames = Math.Max(0, (int)Math.Round(tailSec * playRate));
            int sigFrames = mono != null ? mono.Length : 0;
            long totalFrames = (long)leadFrames + sigFrames + tailFrames;
            var buf = new byte[totalFrames * ch * bytesPer];
            for (int i = 0; i < sigFrames; i++)
            {
                float v = mono[i];
                int at = (leadFrames + i) * ch;
                for (int c = 0; c < ch; c++)
                    WriteSample(buf, (at + c) * bytesPer, kind, v);
            }
            return buf;
        }

        static void WriteSample(byte[] b, int off, SampleKind kind, float v)
        {
            if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
            switch (kind)
            {
                case SampleKind.Float32:
                    {
                        byte[] t = BitConverter.GetBytes(v);
                        b[off] = t[0]; b[off + 1] = t[1]; b[off + 2] = t[2]; b[off + 3] = t[3];
                        break;
                    }
                case SampleKind.Pcm16:
                    {
                        short s = (short)Math.Round(v * 32767f);
                        b[off] = (byte)(s & 0xFF);
                        b[off + 1] = (byte)((s >> 8) & 0xFF);
                        break;
                    }
                case SampleKind.Pcm24:
                    {
                        int i32 = (int)Math.Round(v * 8388607f);
                        b[off] = (byte)(i32 & 0xFF);
                        b[off + 1] = (byte)((i32 >> 8) & 0xFF);
                        b[off + 2] = (byte)((i32 >> 16) & 0xFF);
                        break;
                    }
                case SampleKind.Pcm32:
                    {
                        int i32 = (int)Math.Round(v * 2147483647.0);
                        b[off] = (byte)(i32 & 0xFF);
                        b[off + 1] = (byte)((i32 >> 8) & 0xFF);
                        b[off + 2] = (byte)((i32 >> 16) & 0xFF);
                        b[off + 3] = (byte)((i32 >> 24) & 0xFF);
                        break;
                    }
            }
        }

        float ReadSample(byte[] b, int off)
        {
            switch (captureKind)
            {
                case SampleKind.Float32:
                    return BitConverter.ToSingle(b, off);
                case SampleKind.Pcm16:
                    return (short)(b[off] | (b[off + 1] << 8)) / 32768f;
                case SampleKind.Pcm24:
                    {
                        int i32 = b[off] | (b[off + 1] << 8) | (b[off + 2] << 16);
                        if ((i32 & 0x800000) != 0) i32 |= unchecked((int)0xFF000000);
                        return i32 / 8388608f;
                    }
                case SampleKind.Pcm32:
                    return BitConverter.ToInt32(b, off) / 2147483648f;
                default:
                    return 0f;
            }
        }

        /// <summary>多声道交错 → 单声道 (取各声道平均: 麦克风只接了单边也能收到, 且降低单声道噪声)。</summary>
        float[] ToMono(byte[] buf, int bytes)
        {
            int bytesPer = captureFormat.BitsPerSample / 8;
            int frame = bytesPer * channels;
            if (frame <= 0) return new float[0];
            int frames = bytes / frame;
            if (frames <= 0) return new float[0];
            var mono = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                int baseOff = i * frame;
                float sum = 0;
                for (int c = 0; c < channels; c++) sum += ReadSample(buf, baseOff + c * bytesPer);
                mono[i] = sum / channels;
            }
            return mono;
        }

        /// <summary>把一段预生成的字节流喂给 WasapiOut; 读完之后补零 (不断流, 避免驱动报欠载)。</summary>
        sealed class PayloadProvider : IWaveProvider
        {
            readonly WaveFormat format;
            readonly byte[] data;
            int pos;

            public PayloadProvider(WaveFormat format, byte[] data)
            {
                this.format = format;
                this.data = data ?? new byte[0];
            }

            public WaveFormat WaveFormat { get { return format; } }

            public int Read(byte[] buffer, int offset, int count)
            {
                int n = 0;
                if (pos < data.Length)
                {
                    n = Math.Min(count, data.Length - pos);
                    Buffer.BlockCopy(data, pos, buffer, offset, n);
                    pos += n;
                }
                for (int i = offset + n; i < offset + count; i++) buffer[i] = 0;
                return count;
            }
        }
    }
}
