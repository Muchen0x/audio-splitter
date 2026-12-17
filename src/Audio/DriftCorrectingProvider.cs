using System;
using System.Diagnostics;
using System.Threading;
using NAudio.Wave;

namespace StereoSplitter
{
    /// <summary>
    /// 时钟校正 + 欠载保护 + 音量/联动增益的单路输出 provider。
    ///
    /// 多声道支持 (P1 起): 输入是**交错**采样流 (L,R,L,R…), 因此全部算法必须按**帧**
    /// 推进。若沿用"每输出一个样本就 phase += ratio"的单声道写法, phase 落在两个样本
    /// 之间时 Catmull-Rom 会在 L 与 R 之间插值 → 左右互相漏音 (ratio≠1 时持续存在,
    /// 听感是声场塌陷、人声发闷)。按帧推进后, 同一帧的所有通道共用一个 phase, 跨通道
    /// 相位天然一致 —— 相关声对放在同一台设备上时不可能出现偏音。
    ///
    /// 水位口径同理: BufferedBytes 是**字节**, 一帧 = 4 × channels 字节。旧实现直接
    /// 用 `/4` (等于样本数) 当水位, 2ch 时会把水位算成 2 倍 → 校正环把实际延迟拉到
    /// 目标的一半。
    /// </summary>
    class DriftCorrectingProvider : ISampleProvider
    {
        const int RingSize = 64;          // 小环深度 (帧)
        const int UpdateSamples = 1024;   // 每 1024 **帧** 评估一次 (48kHz 约 21ms)
        // 补水位闸门的进入阈值(占目标的比例)。健康会话的瞬时水位会在 22-36ms 徘徊(块粒度锯齿),
        // 阈值必须压到它以下; 真断流时水位只剩小环里那 1ms, 任何合理阈值都能在一个块内触发。
        const double GateEnterRatio = 0.15;
        const int WarnIntervalMs = 60000;
        // 缓冲堆积削峰: 水位涨到目标的 2 倍, 就认定"设备这一小段没消费"(USB 等时调度抖动、
        // 端点被选择性挂起、驱动重同步), 直接丢掉最旧的一截数据压回 1.3 倍。
        // 为什么不用"加大 ratio 慢慢排": ratio 上限 ±1% 每秒只能排 10ms, 堆 150ms 要 15 秒,
        // 而看门狗 5 秒就判链路中断 → 整条链路重建、两路静音约 1 秒。
        // 丢 40ms 旧音频只是"跳一下", 重建是"没声了"。
        const double OverfillTrigRatio = 2.0;
        const double OverfillKeepRatio = 1.3;

        readonly PcmRingBuffer src;
        readonly int targetSamples;       // 单位: 帧
        readonly int channels;
        readonly Action<string> log;
        readonly string tag;              // 路标识: 多路会报出内容相同的告警, 不带标识分不清是哪路
        readonly int memberId;            // 本路在时钟组内的成员编号
        readonly ClockGroup group;        // 共享校正决策 (ratio/fastGain/kpNow)
        volatile int mode;                // 1=自适应 0=关闭 2=固定比例
        double fixedRatio;

        readonly byte[] tmp;              // 读字节暂存 (RingSize 帧)
        readonly float[] tmpF;            // 读浮点暂存
        readonly float[] ring;            // channels × RingSize, 按通道分段存
        readonly float[] hist0;           // 每通道 x[-1] (8-tap Sinc 左侧历史)
        readonly float[] hist1;           // 每通道 x[-2]
        readonly float[] hist2;           // 每通道 x[-3]
        int head;
        volatile int count;               // 小环中的帧数
        double phase;                     // 帧小数相位, 每帧推进一次
        double smoothedTotal;
        volatile int smoothedMs;
        // 组级削峰会在**另一成员的音频线程**调用 GroupTrim 并写 smoothedTotal/smoothedMs。
        // double 在 32 位 CLR 上不是原子读写的, 必须锁住这一对值 (约 21ms 一次, 开销可忽略)。
        readonly object smoothSync = new object();
        int updateCounter;                // 帧计数
        int minTotalSinceStatus = int.MaxValue;
        long underrunSamples;
        volatile float gain = 1.0f;
        volatile float master = 1.0f;
        volatile float ratio = 1.0f;
        // 欠载软收尾: 直接输出 0 是从任意电平硬切, 听感就是一声"咔";
        // 改为把最后一次输出按 3ms 指数衰减到 0, 恢复时再 3ms 淡入。按通道各存一份,
        // 否则左右会被衰减成同一个值 → 断流瞬间声像塌到中间。
        readonly float[] lastOut;
        float fadeIn = 1f;
        float fadeStep;
        float decayCoef;
        // 批198 (P3-1): 削峰丢弃的接缝淡化。削峰 (TrimOverfill/GroupTrim 的 Discard) 与减延迟
        // 一样是时间轴跳变, 原来只有小环 Cubic 的硬过渡 → 可闻"咔"。复用减延迟接缝的同一套
        // 余弦交叉 (SinkRuntime.CosineWeight): 输出侧维护最近 seamK 帧的环形尾巴, Fill 检测到
        // 丢弃后的首个数据块时开 seamK 帧淡化窗, 窗内第 f 帧与"第 f 帧之前 seamK 帧"按余弦
        // 权重混合 (与 SinkRuntime 的 tail[have-k+f] 配对同约定, 两处接缝听感一致)。
        readonly int seamK;               // 交叉窗帧数 (≈3ms, 同欠载软收尾)
        readonly float[] seamTail;        // 环形尾巴: seamK 帧 × ch 交错; 只在输出线程访问
        int seamTw;                       // 尾巴写槽 (下一帧写入的帧槽; 槽深恰为 seamK)
        int seamFilled;                   // 尾巴已填帧数 (未满 seamK 前不做交叉)
        int seamRemaining;                // 当前淡化窗剩余帧数 (输出线程)
        // 不加 volatile 关键字: 访问一律走 Volatile/Interlocked (CS0420: volatile 字段的
        // ref 引用在本项目当错误), 与 ClockGroup.active[] 同款。
        int seamMarkCount;                // 丢弃后还需开淡化窗的 Fill 次数 (GroupTrim 跨线程置位)
        // 联动增益: 组内其他成员 holding 时本路降到 0.5 (-6dB), 保持声像居中而非偏到一侧。
        float linkGain = 1f;
        float linkGainTarget = 1f;
        // 欠载后的"补水位"闸门: 断粮即停止消费, 等水位回到目标 95% 再恢复。
        bool holding;
        int starveStreak;
        bool lowWarned;
        int lastLowWarnTick;
        // 批259: 静默启动且尚未收到有效捕获数据前的等待态 —— 期间仅输出静音，
        // 暂停平滑水位衰减、低水位告警、时钟校正与欠载计数，避免无音源起播误报 USB 链路警告与虚增欠载。
        volatile bool awaitingAudio;
        bool resumeHoldPending;
        long renderedSamples;
        long trims;                       // 累计削峰次数 (看门狗据此区分"偶发抖动"与"设备真的跟不上")
        int lastTrimTick;
        int lastTrimWarnTick;
        // 批232: 限幅统计与告警从 SinkRuntime.Consume (混音后立刻 clamp) 迁到这里 ——
        // 这里才是唯一知道 gm=增益×主音量×联动 的地方, 也只有这里的 clamp 才真正决定
        // 输出端有没有削顶。旧位置在 gm<1 时削掉的是"本来还有余量"的峰值 (纯损失)。
        long clippedSamples;
        int lastClipWarnTick;
        // 输出线程时序诊断: 我们的水位计数只能看见"我们给不出数据", 看不见
        // "WasapiOut 没按时来取" —— 后者会让设备侧自己欠载, 听感同样是"咔"。
        long lastReadTs;
        int lateReads, slowReads;
        double maxGapMs, maxDurMs;
        int lastTimingWarnTick;
        // 批243: 记录已申请过 MMCSS Pro Audio 提权的渲染线程 ID (每条新输出线程只申请一次)
        int mmcssBoostedThreadId;

        public DriftCorrectingProvider(PcmRingBuffer src, int targetSamples, int channels, int mode, int fixedPpm,
            Action<string> log, string tag, int memberId, ClockGroup group)
        {
            this.src = src;
            this.log = log;
            this.tag = tag;
            this.memberId = memberId;
            this.group = group;
            this.channels = Math.Max(1, channels);
            this.targetSamples = Math.Max(1, targetSamples);
            this.mode = mode;
            int ch = this.channels;
            tmp = new byte[RingSize * 4 * ch];
            tmpF = new float[RingSize * ch];
            ring = new float[RingSize * ch];
            hist0 = new float[ch];
            hist1 = new float[ch];
            hist2 = new float[ch];
            lastOut = new float[ch];
            this.smoothedTotal = this.targetSamples;
            this.smoothedMs = targetSamples * 1000 / Math.Max(1, src.WaveFormat.SampleRate);
            // 3ms 收尾/淡入: 48kHz 下约 144 帧
            float fadeFrames = Math.Max(1f, 0.003f * src.WaveFormat.SampleRate);
            fadeStep = 1f / fadeFrames;
            decayCoef = (float)Math.Exp(-1.0 / fadeFrames);
            // 批198: 接缝淡化窗与软收尾同为 3ms
            seamK = Math.Max(1, (int)fadeFrames);
            seamTail = new float[seamK * ch];
            if (mode == 0) fixedRatio = 1.0;
            else if (mode == 2)
            {
                int ppm = Math.Max(-10000, Math.Min(10000, fixedPpm));
                fixedRatio = 1.0 + ppm / 1000000.0;
            }
            else fixedRatio = 1.0;
            ratio = (float)fixedRatio;
            // 登记到共享组, 组级削峰才能找到本路; 单路重建出的新 provider 会覆盖旧引用。
            if (group != null) group.RegisterMember(memberId, this);
        }

        public void SetMode(int newMode, int fixedPpm)
        {
            if (newMode == 2)
            {
                int ppm = Math.Max(-10000, Math.Min(10000, fixedPpm));
                fixedRatio = 1.0 + ppm / 1000000.0;
                ratio = (float)fixedRatio;
            }
            else if (newMode == 0)
            {
                fixedRatio = 1.0;
                ratio = 1f;
            }
            // 切回自适应(mode==1)时不重置 smoothedTotal: 关闭期间 UpdateRatio 仍在跟踪
            // 实际水位, 它是准的; 重置成 targetSamples 会让控制器"假装水位正常"约 1.5 秒不排水。
            mode = newMode;
        }

        public float Gain { get { return gain; } set { gain = value; } }

        public float Master { get { return master; } set { master = value; } }

        public WaveFormat WaveFormat { get { return src.WaveFormat; } }

        /// <summary>本路输出声道数。</summary>
        public int Channels { get { return channels; } }

        /// <summary>本路在时钟组内的成员编号。</summary>
        public int MemberId { get { return memberId; } }

        int FramesBuffered
        {
            get
            {
                int c = count;
                if (c < 0) c = 0;
                else if (c > RingSize) c = RingSize;
                return src.BufferedBytes / (4 * channels) + c;
            }
        }

        /// <summary>小环 + 上游缓冲的真实总帧数, 供组级削峰计算各成员的可用余量。</summary>
        internal int BufferedFrames { get { return FramesBuffered; } }

        /// <summary>时钟环稳态目标 (ms)。看门狗用它算相对阈值, 而不是比一个写死的毫秒数。</summary>
        public int TargetMs { get { return MsOf(targetSamples, src.WaveFormat.SampleRate); } }

        /// <summary>累计削峰次数 (只增不减)。</summary>
        public long TrimCount { get { return System.Threading.Interlocked.Read(ref trims); } }

        /// <summary>距上次削峰的毫秒数 (从未削峰视为很久以前)。</summary>
        public int SinceLastTrimMs
        {
            get
            {
                int t = lastTrimTick;
                if (t == 0) return int.MaxValue;
                int d = unchecked(Environment.TickCount - t);
                return d < 0 ? int.MaxValue : d;
            }
        }

        public int BufferedMs
        {
            get
            {
                int sr = src.WaveFormat.SampleRate;
                return sr > 0 ? (int)((long)FramesBuffered * 1000 / sr) : 0;
            }
        }

        public double RatioPpm
        {
            get
            {
                if (group != null && mode == 1) return group.RatioPpmFor(memberId);
                return ((double)ratio - 1.0) * 1e6;
            }
        }

        /// <summary>调节水位: 校正环实际调节的那个量 (2.1s 低通后的水位, 单位 ms)。</summary>
        public int RegulatedMs { get { return smoothedMs; } }

        /// <summary>批259: 是否处于静默启动且尚未收到有效捕获数据的等待态。</summary>
        public bool AwaitingAudio { get { return awaitingAudio; } }

        /// <summary>批259: 切换静默启动等待态（音频线程在 Read/UpdateRatio 中无锁读取）。</summary>
        public void SetAwaitingAudio(bool awaiting)
        {
            awaitingAudio = awaiting;
        }

        /// <summary>共享组同步削峰被"余量不足"阻塞的持续毫秒数 (0 = 未阻塞 / 独立组恒 0)。
        /// 看门狗据此识别"消费速率失衡"(一路慢一路快), 提前整组重建。</summary>
        public int TrimBlockedMs { get { return group != null ? group.TrimBlockedMs : 0; } }

        public long UnderrunSamples { get { return System.Threading.Interlocked.Read(ref underrunSamples); } }

        /// <summary>
        /// 批232: 本路累计被限幅的样本数 (输出线程口径, 已含增益/主音量/联动)。
        /// 旧实现统计的是 SinkRuntime 混音后那一次 clamp —— 那时还没乘 gm, gm&lt;1 时削掉的
        /// 是"输出端本来还有余量"的峰值, 属于纯损失, 计数也没有参考价值。
        /// </summary>
        public long ClippedSamples { get { return System.Threading.Interlocked.Read(ref clippedSamples); } }

        /// <summary>
        /// 批232: 限幅告警。逐块统计, 块末统一上报一次 (逐样本写日志会拖垮音频线程)。
        /// <para>归因口径变了: 这里的 rawPeak 是**乘 gm 之前**的峰值, 所以
        /// rawPeak&gt;1 = 源自身超满幅 (调播放器); rawPeak≤1 而 raw×gm&gt;1 = 增益把峰值推过了 1
        /// (调本路音量条**或主音量** —— 限幅点移到 gm 之后, 主音量现在在限幅之前生效, 调它有效)。</para>
        /// <para>注意 raw 是 Cubic 插值后的值: 漂移校正关闭时 phase 恒 0、插值退化为取样,
        /// 不产生额外峰值; 开启校正时插值可能略微过冲, 归因按过冲后的值算, 偏保守。</para>
        /// </summary>
        void OnClipped(int n, float rawPeak)
        {
            System.Threading.Interlocked.Add(ref clippedSamples, n);
            int now = Environment.TickCount;
            if (lastClipWarnTick != 0 && unchecked(now - lastClipWarnTick) < SinkRuntime.ClipWarnIntervalMs) return;
            lastClipWarnTick = now;
            Report(SinkRuntime.ClipMessage(null,
                SinkRuntime.ClassifyClipCause(rawPeak), n, ClippedSamples, rawPeak));
        }

        /// <summary>累计渲染样本数 (只增不减), 看门狗用它判定输出线程是否还在跑。</summary>
        public long RenderedSamples { get { return Interlocked.Read(ref renderedSamples); } }

        /// <summary>输出线程累计迟到次数。长跑探针按相邻样本求增量，定位水位阶跃是否与取数重排同刻。</summary>
        public int LateReadCount { get { return lateReads; } }

        /// <summary>输出线程相邻两次 Read 的最大间隔 (ms)，只增不减；0 = 尚未观测到迟到。</summary>
        public double MaxReadGapMs { get { return maxGapMs; } }

        public string TimingInfo
        {
            get
            {
                if (lateReads == 0 && slowReads == 0) return null;
                return "迟到 " + lateReads + "次/最大 " + maxGapMs.ToString("0") + "ms" +
                       " 卡顿 " + slowReads + "次/最大 " + maxDurMs.ToString("0") + "ms";
            }
        }

        public int TakeMinBufferedMs()
        {
            int v = System.Threading.Interlocked.Exchange(ref minTotalSinceStatus, int.MaxValue);
            int frames = v == int.MaxValue ? FramesBuffered : v;
            int sr = src.WaveFormat.SampleRate;
            return sr > 0 ? (int)((long)frames * 1000 / sr) : 0;
        }

        // ---- 输出电平 (RMS): 诊断"程序写的是真音频还是静音" ----
        readonly object rmsSync = new object();
        long rmsSumSq;      // 输出样本平方和 ×1e9 (定点累加, 避免跨线程 double 撕裂)
        long rmsCount;

        /// <summary>
        /// 取自上次调用以来的输出 RMS (0~1, 已含增益/主音量/联动), 同时清零重计。
        /// 返回 -1 = 统计窗口内没有写入任何样本 (流未跑)。
        /// </summary>
        public double TakeLevelRms()
        {
            long sq, n;
            lock (rmsSync) { sq = rmsSumSq; n = rmsCount; rmsSumSq = 0; rmsCount = 0; }
            if (n == 0) return -1;
            return Math.Sqrt(sq / (double)n / 1e9);
        }

        public int Read(float[] samples, int offset, int countRequested)
        {
            int tid = Thread.CurrentThread.ManagedThreadId;
            if (mmcssBoostedThreadId != tid)
            {
                mmcssBoostedThreadId = tid;
                MmcssThreadBoost.TryBoostCurrentThread();
            }
            long t0 = Stopwatch.GetTimestamp();
            // 活性计数: 只要被调用就说明输出线程还活着。看门狗跨线程读它, 与同文件的
            // underrunSamples 保持同一套 Interlocked 语义 (R-20: 原来是裸 long 读, 无内存屏障)
            Interlocked.Add(ref renderedSamples, countRequested);
            int ch = channels;
            int frames = countRequested / ch;
            if (frames <= 0) return countRequested;

            // 时序诊断①: 两次调用间隔远大于块时长 → WasapiOut 没按时来取, 设备侧会自己欠载
            int sr = src.WaveFormat.SampleRate;
            int expMs = sr > 0 ? frames * 1000 / sr : 0;
            if (lastReadTs != 0)
            {
                double gapMs = (t0 - lastReadTs) * 1000.0 / Stopwatch.Frequency;
                if (gapMs > expMs * 1.5 + 15)
                {
                    lateReads++;
                    if (gapMs > maxGapMs) maxGapMs = gapMs;
                    if (WarnAllowed(ref lastTimingWarnTick))
                        Report("[警告] 输出线程取数据迟到 " + gapMs.ToString("0") + "ms (期望约 " + expMs +
                            "ms)，设备侧可能已欠载断音；若频繁出现请调高「延迟」档位或改用有线输出");
                }
            }
            lastReadTs = t0;
            float g = gain;
            float m = master;
            double sqAcc = 0;   // 本块输出样本平方和 (RMS 诊断)
            int nAcc = 0;
            // 批232: 本块限幅统计。clipRawPeak 记的是**乘 gm 之前**的峰值 —— 归因要靠它
            // 区分"源自身就超满幅"与"源没超幅、是增益把峰值推过了 1"。
            int clipBlock = 0;
            float clipRawPeak = 0f;

            for (int f = 0; f < frames; f++)
            {
                // 联动增益平滑跟踪: 组内其他成员 holding 时本路降到 -6dB, 约 3ms 过渡
                if (linkGainTarget != linkGain)
                {
                    if (linkGainTarget > linkGain) { linkGain += fadeStep; if (linkGain > linkGainTarget) linkGain = linkGainTarget; }
                    else { linkGain -= fadeStep; if (linkGain < linkGainTarget) linkGain = linkGainTarget; }
                }
                float gm = g * m * linkGain;
                int baseIdx = offset + f * ch;

                // 批259: 静默启动且尚未收到有效捕获数据前 —— 仅输出静音（保持输出线程活性计数），
                // 暂停欠载计数、平滑水位衰减、低水位告警与时钟校正。
                if (awaitingAudio)
                {
                    resumeHoldPending = true;
                    fadeIn = 0f;
                    for (int c = 0; c < ch; c++)
                    {
                        float lo = lastOut[c] * decayCoef;
                        if (lo > -1e-5f && lo < 1e-5f) lo = 0f;
                        lastOut[c] = lo;
                        samples[baseIdx + c] = lo;
                        sqAcc += lo * lo; nAcc++;
                    }
                    continue;
                }
                if (resumeHoldPending)
                {
                    resumeHoldPending = false;
                    if (count < 5) Fill();
                    // 刚结束静默等待时若缓冲尚未攒到 95%，进入标准 holding + 呈现门等待齐步，
                    // 避免首包 30ms 被立刻啃空触发开头卡顿；若已 ≥95% 则直接无欠载起播。
                    if (!holding && FramesBuffered < targetSamples * 0.95)
                    {
                        holding = true;
                        starveStreak = 0;
                        if (group != null) group.NotifyHolding(memberId, true);
                    }
                }

                if (count < 5 || holding)
                {
                    if (StepStarved() || count <= 0)
                    {
                        System.Threading.Interlocked.Increment(ref underrunSamples);
                        // 软收尾: 把最后一次输出按 3ms 指数衰减到 0, 代替从任意电平硬切
                        fadeIn = 0f;
                        for (int c = 0; c < ch; c++)
                        {
                            float lo = lastOut[c] * decayCoef;
                            if (lo > -1e-5f && lo < 1e-5f) lo = 0f;
                            lastOut[c] = lo;
                            samples[baseIdx + c] = lo;
                            sqAcc += lo * lo; nAcc++;
                        }
                        if (++updateCounter >= UpdateSamples) { updateCounter = 0; UpdateRatio(); }
                        continue;
                    }
                }

                // 批245 (偏音审查): 若 Fill 后仍 count<5 (进入 holding 前的临界 1 帧)，夹紧右侧抽头
                // 下标到有效帧尾，避免 8-tap Sinc 读到 60 帧前的陈旧环形残余。
                int avail = count;
                int i0 = head;
                int i1 = i0 + (avail > 1 ? 1 : 0); if (i1 >= RingSize) i1 -= RingSize;
                int i2 = i0 + (avail > 2 ? 2 : avail - 1); if (i2 >= RingSize) i2 -= RingSize;
                int i3 = i0 + (avail > 3 ? 3 : avail - 1); if (i3 >= RingSize) i3 -= RingSize;
                int i4 = i0 + (avail > 4 ? 4 : avail - 1); if (i4 >= RingSize) i4 -= RingSize;
                // 批198: 淡化窗权重按帧算一次、全通道共用 (与相位同理, 通道间不得错开)。
                // 尾巴槽深恰为 seamK → 待覆写槽就是"seamK 帧前"那一帧, 与 SinkRuntime 的
                // tail[have-k+f] 配对同约定。尾巴未满 (起播头 3ms) 不交叉, 直接放行。
                bool seamNow = seamRemaining > 0 && seamFilled >= seamK;
                float seamW = 0f;
                int seamOldSlot = 0;
                if (seamNow)
                {
                    seamW = SinkRuntime.CosineWeight(seamK - seamRemaining, seamK);
                    seamOldSlot = seamTw;
                }
                for (int c = 0; c < ch; c++)
                {
                    int cb = c * RingSize;
                    float raw = SincResampler.Interpolate(
                        hist2[c], hist1[c], hist0[c], ring[cb + i0],
                        ring[cb + i1], ring[cb + i2], ring[cb + i3], ring[cb + i4],
                        phase);
                    if (seamNow)
                        raw = seamTail[seamOldSlot * ch + c] * (1f - seamW) + raw * seamW;
                    seamTail[seamTw * ch + c] = raw;
                    float v = raw * gm;
                    if (v > 1f) { v = 1f; clipBlock++; if (raw > clipRawPeak) clipRawPeak = raw; }
                    else if (v < -1f) { v = -1f; clipBlock++; if (-raw > clipRawPeak) clipRawPeak = -raw; }
                    if (fadeIn < 1f) v *= fadeIn;   // 欠载恢复淡入: 与 lastOut 的衰减对称
                    lastOut[c] = v;
                    samples[baseIdx + c] = v;
                    sqAcc += v * v; nAcc++;
                }
                if (++seamTw >= seamK) seamTw = 0;
                if (seamFilled < seamK) seamFilled++;
                if (seamRemaining > 0) seamRemaining--;
                if (fadeIn < 1f)
                {
                    fadeIn += fadeStep;
                    if (fadeIn > 1f) fadeIn = 1f;
                }

                // ratio 的作用对象是**帧**: 同一帧所有通道共用 phase
                phase += ratio;
                while (phase >= 1.0)
                {
                    // count 保护: 帧首 phase 恒 <1, 但 ratio>1 时一帧最多扣 2 帧; 若这一帧
                    // 正好把环里最后一帧吃掉 (捕获瞬断 / 欠载那一下), 不判空就会把 count 扣成
                    // -1 → 下次 Fill 的 wantFrames 变 RingSize+1, 越界写坏 tmp/tmpF, 或
                    // idx=head-1 撞 ring[-1] 写坏相邻通道。相位归零等下一轮 Fill 补齐。
                    if (count <= 0) { phase = 0.0; break; }
                    for (int c = 0; c < ch; c++)
                    {
                        hist2[c] = hist1[c];
                        hist1[c] = hist0[c];
                        hist0[c] = ring[c * RingSize + head];
                    }
                    head++;
                    if (head >= RingSize) head = 0;
                    count--;
                    phase -= 1.0;
                }

                if (++updateCounter >= UpdateSamples) { updateCounter = 0; UpdateRatio(); }
            }
            // 批232: 限幅统计与告警在本块全部处理完后统一上报一次 (不在逐样本循环里写日志)。
            if (clipBlock > 0) OnClipped(clipBlock, clipRawPeak);
            // 时序诊断②: 单次 Read 耗时超过 4ms 说明音频线程被抢占/卡住
            double durMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (durMs > 4)
            {
                slowReads++;
                if (durMs > maxDurMs) maxDurMs = durMs;
            }
            if (nAcc > 0)
                lock (rmsSync) { rmsSumSq += (long)(sqAcc * 1e9); rmsCount += nAcc; }
            return countRequested;
        }

        /// <summary>欠载处理: 返回 true 表示本帧输出静音且不消费。
        /// holding 闸门是关键 —— 断粮后不再"有多少吃多少", 而是补到目标 95% 才恢复,
        /// 否则输出端会贴着 0 水位啃零头, 听感是长时间断音。</summary>
        bool StepStarved()
        {
            // count<5 只表示"这一环该续数据了", 与"源没有数据"无关。
            if (count < 5) Fill();
            int total = FramesBuffered;

            if (holding)
            {
                bool levelOk = total >= targetSamples * 0.95;
                // 批223 呈现门: 先补够水的路要等组内其它活跃成员也 ready (或超时) 才一起淡入。
                // 否则先恢复的那一路单独出声 = 瞬时只剩单声道 = 声像偏向先恢复侧 (12-08 实测,
                // 方向随链路时序随机)。水位又掉下去时 levelOk=false, 顺带撤销就绪标记。
                // 只延长本路 head 的停留时间, 不碰任何缓冲/ratio —— F-01 合规。
                if (group != null && !group.CanReleaseHold(memberId, levelOk)) return true;
                if (levelOk)
                {
                    holding = false;
                    starveStreak = 0;
                    if (group != null) group.NotifyHolding(memberId, false);
                    return false;
                }
            }
            // 只看真实水位, 阈值压到 15%。真断流时 total 只剩小环里那几帧, 仍会在一个块内触发;
            // 健康会话的锯齿谷底(22ms)碰不到。
            else if (total < targetSamples * GateEnterRatio)
            {
                // 连续两次都在阈值下才认, 单次采样恰好撞上谷底不算
                if (++starveStreak >= 2)
                {
                    holding = true;
                    if (group != null) group.NotifyHolding(memberId, true);
                }
            }
            else starveStreak = 0;
            return holding;
        }

        void Fill()
        {
            // 批198: 丢弃后的数据块从这里开始是新内容 —— 开接缝淡化窗 (见 MarkSeam)。
            // 进行中的窗**不重启**: 重启会把渐变中段的混合值突然拽回旧内容 → 新的阶跃。
            TryOpenSeam();

            int ch = channels;
            // 小环计数夹到 [0, RingSize]: 无论上游怎么抖, wantFrames 都不该越界
            if (count < 0) count = 0;
            else if (count > RingSize) count = RingSize;
            int wantFrames = RingSize - count;
            if (wantFrames <= 0) return;
            int got = src.Read(tmp, 0, wantFrames * 4 * ch);
            int n = got / (4 * ch);
            if (n <= 0) return;
            Buffer.BlockCopy(tmp, 0, tmpF, 0, n * ch * 4);
            int idx = head + count;
            for (int f = 0; f < n; f++)
            {
                if (idx >= RingSize) idx -= RingSize;
                int sb = f * ch;
                for (int c = 0; c < ch; c++) ring[c * RingSize + idx] = tmpF[sb + c];
                idx++;
            }
            count += n;
            // 入口检查之后、Read 之前 Discard 才落定的交错: 本次拿到的已是丢弃后的新数据,
            // 真接缝就在本次数据开头 —— 就地补开窗 (见 MarkSeam 的时序说明)。
            TryOpenSeam();
        }

        /// <summary>有丢弃标记则清掉并开窗; 进行中的窗不重启。</summary>
        void TryOpenSeam()
        {
            if (Volatile.Read(ref seamMarkCount) > 0)
            {
                Volatile.Write(ref seamMarkCount, 0);
                if (seamRemaining <= 0) seamRemaining = seamK;
            }
        }

        void UpdateRatio()
        {
            // 批259: 静默启动等待有效捕获数据期间暂停平滑水位衰减、低水位告警与时钟校正。
            if (awaitingAudio) return;

            // 堆积过深 → 先就地削峰, 再把削峰后的真实水位喂给校正环。
            // 这条路径取代了以往"等看门狗判定链路中断 → 重建整条链路"的处理:
            // 设备短暂不消费属于可自愈的瞬态, 不该用 1 秒静音去换。
            TrimOverfill(FramesBuffered);

            int total = FramesBuffered;
            if (total < minTotalSinceStatus) minTotalSinceStatus = total;

            int sr = src.WaveFormat.SampleRate;

            // 平滑值所有模式都更新: 日志与告警统一用"调节水位"这个量。
            // 取本地副本 st, 后面不再直接读字段 (组级削峰可能从别的线程改它)。
            double st;
            lock (smoothSync)
            {
                smoothedTotal += 0.01 * (total - smoothedTotal);
                smoothedMs = MsOf(smoothedTotal, sr);
                st = smoothedTotal;
            }

            // 事件型诊断①: 水位掉到目标 30% 以下 (与校正模式无关)
            if (st < targetSamples * 0.3)
            {
                if (!lowWarned && WarnAllowed(ref lastLowWarnTick))
                {
                    lowWarned = true;
                    Report(LowWaterMessage(smoothedMs, MsOf(targetSamples, sr)));
                }
            }
            else if (lowWarned && st >= targetSamples * 0.6)
            {
                lowWarned = false;
                Report("[状态] 缓冲水位已恢复: " + smoothedMs + "ms / 目标 " + MsOf(targetSamples, sr) + "ms");
            }

            // 联动增益与校正模式无关: 即使关闭校正, holding 联动仍需工作
            if (group != null)
                linkGainTarget = group.OtherHolding(memberId) ? 0.5f : 1.0f;

            if (mode != 1) return;

            // 校正决策委托给组: 公共 ratio 控组平均水位，叠加有界 ±500ppm 零和差模微调
            // 消除同组异构设备间的相对漂移（8-tap Sinc 保证 10kHz 波动 < 0.002dB，无高频偏音）。
            if (group != null)
            {
                group.Update(memberId, st);
                ratio = group.RatioFor(memberId);
            }
        }

        static int MsOf(double frames, int sr)
        {
            return sr > 0 ? (int)(frames * 1000 / sr) : 0;
        }

        /// <summary>
        /// 批182: 低水位告警只说"偏低"不够 —— 用户实证 23ms/目标80ms 仍不知道该怎么办。
        /// 按目标 ms 反推当前档位 (标准100/低80/极低65/超低·极限60, 见 AudioEngine.DriftTargetMs),
        /// 给出**下一步具体动作**: 非标准档先调高档位给缓冲留余量, 已是标准档则查设备链路。
        /// 批183: 共享组削峰被拒(组级水位失衡)同属设备消费慢, 也复用这份文案, 保持口径一致。
        /// 文案集中在静态函数里, selftest / 探针可直接断言, 不用打开音频端点。
        /// </summary>
        internal static string LowWaterAdvice(int targetMs)
        {
            const string wired = "USB/蓝牙声卡优先换有线输出";
            if (targetMs >= 100)
                return "已是最稳的「标准 100ms」档，请检查 USB/蓝牙链路：" + wired
                    + "，避开同一 USB 总线上的高占用设备";
            if (targetMs >= 80)
                return "把「设置 → 延迟档位」从「低」调高到「标准 100ms」；" + wired;
            if (targetMs >= 65)
                return "把「设置 → 延迟档位」从「极低」调高到「低 80ms」或「标准 100ms」；" + wired;
            return "把「设置 → 延迟档位」调高到「低 80ms」或「标准 100ms」；" + wired;
        }

        /// <summary>低水位告警全文。前缀保持 "[警告] …:" 不变, 不影响分级与去重键。</summary>
        internal static string LowWaterMessage(int smoothedMs, int targetMs)
        {
            return "[警告] 缓冲水位偏低: 调节水位 " + smoothedMs + "ms / 目标 " + targetMs +
                "ms (低于 30%)，可能出现欠载断音；改善建议：" + LowWaterAdvice(targetMs) +
                "；偶发一次可忽略，反复出现或伴随欠载再处理";
        }

        /// <summary>
        /// 水位超过目标的 2 倍时丢弃最旧的数据压回 1.3 倍, 返回削掉的帧数 (0 = 未触发)。
        /// 代价是时间轴跳过一小段 (听感"跳一下"), 换来的是链路不重建。
        /// </summary>
        int TrimOverfill(int total)
        {
            int trig = (int)(targetSamples * OverfillTrigRatio);
            if (total <= trig) return 0;

            int keep = (int)(targetSamples * OverfillKeepRatio);
            int dropFrames = total - keep;
            if (dropFrames <= 0) return 0;

            int sr = src.WaveFormat.SampleRate;

            // F-01: 共享时钟组禁止独立削峰。只丢一路会让同组相关声对产生不可恢复的
            // 相对跳变 (共享 ratio 只能保证此后同速, 补不回已经丢掉的那段时间)。
            // 改由组统一决定丢弃量, 所有活跃成员一起丢同样帧数; 独立组(或组内只剩
            // 自己)仍走下面的单路削峰, 行为完全不变。
            if (group != null && group.SharedGroupActive && group.ShouldUseGroupTrim(memberId))
            {
                int unified = group.TrimGroup(dropFrames, keep);
                if (unified <= 0) return 0;
                if (WarnAllowed(ref lastTrimWarnTick))
                    Report("[提示] 共享组缓冲堆积到 " + MsOf(total, sr) + "ms (目标 " + MsOf(targetSamples, sr) +
                        "ms)，全组同步丢弃 " + MsOf(unified, sr) + "ms 最旧数据以保住声道时间对齐");
                return unified;
            }
            // 批266 (O5): 仅差模成员（2.1 低音 / 多声道从路）堆积时，优先尝试在全组均有余量前提下
            // 同步等量削峰以保住分频区相位对齐；主声道余量不足时返回 0 优雅回退单路削峰，绝不连累主声道。
            if (group != null && group.SharedGroupActive && group.IsMemberDiffOnly(memberId))
            {
                int synced = group.TrySyncTrimForDiffOnly(memberId, dropFrames, keep);
                if (synced > 0)
                {
                    if (WarnAllowed(ref lastTrimWarnTick))
                        Report("[提示] 低音/仅差模路缓冲堆积到 " + MsOf(total, sr) + "ms (目标 " + MsOf(targetSamples, sr) +
                            "ms)，全组均有余量已同步丢弃 " + MsOf(synced, sr) + "ms 以保住跨设备时间对齐");
                    return synced;
                }
            }

            int dropped = src.Discard(dropFrames * 4 * channels) / (4 * channels);
            if (dropped <= 0) return 0;
            MarkSeam();

            System.Threading.Interlocked.Increment(ref trims);
            lastTrimTick = Environment.TickCount;

            // 平滑水位直接对齐到削峰后的真值: 否则它还要约 2 秒才跟上, 期间 ratio 一直贴在
            // +1% 上限, 看门狗的"触顶 + 净涨"判据会把这次自愈当成设备故障再拆一次链路。
            lock (smoothSync)
            {
                smoothedTotal = keep;
                smoothedMs = MsOf(smoothedTotal, sr);
            }
            if (group != null && group.IsMemberDiffOnly(memberId))
                group.NotifySingleTrim(memberId);

            if (WarnAllowed(ref lastTrimWarnTick))
                Report("[提示] 缓冲堆积到 " + MsOf(total, sr) + "ms (目标 " + MsOf(targetSamples, sr) +
                    "ms)，已丢弃 " + MsOf(dropped, sr) + "ms 最旧数据压回 " + MsOf(keep, sr) +
                    "ms；该路与其它设备的时间对齐已错位，建议停止后重新开始分流（频繁出现请调高「延迟」档位）");
            return dropped;
        }

        /// <summary>
        /// 批198: 削峰丢弃后标记"下个数据块开头要做接缝淡化"。丢弃完成才置标记。Fill 的
        /// **入口与 Read 后各查一次**: 与 Discard 并发交错时 (GroupTrim 来自别的线程),
        /// 标记可能落在入口检查之后、Read 拿到的却已是新数据 —— 此时真接缝就在本次数据
        /// 开头, 必须就地补开窗。两处都没看到的交错留给下一次 Fill (真接缝在两次 Fill 的
        /// 数据交界上, 恰是下一 Fill 开头) —— 三种时序都有对应窗口, 宁多勿漏。
        /// </summary>
        void MarkSeam()
        {
            System.Threading.Interlocked.Exchange(ref seamMarkCount, 1);
        }

        /// <summary>
        /// 由 ClockGroup.TrimGroup / CompensateTrim 调用 (可能来自**另一个成员**的音频线程), 所以只碰自己的
        /// 缓冲, 且 smoothedTotal/smoothedMs 必须在 smoothSync 内改。各成员丢的帧数相同,
        /// 才不会破坏同一条捕获流的相对时间轴。
        /// <para>批197 (P2-1): 返回**实际**丢弃帧数 —— 请求量可能因输出线程并行消费而缩水,
        /// 调用方 (CompensateTrim) 据此做等量化补偿, 不再假设丢弃一定足额。</para>
        /// </summary>
        /// <summary>
        /// 由 ClockGroup.TrimGroup / CompensateTrim / 起播与单路重建对齐调用，只碰自己的缓冲。
        /// <paramref name="countAsTrim"/> = true（默认，堆积削峰）时累加 <see cref="TrimCount"/> 供看门狗判据③；
        /// false（起播齐步 / 重建对齐）只做接缝淡化与平滑水位对齐，不污染过载看门狗。
        /// </summary>
        internal int GroupTrim(int frames, bool countAsTrim = true)
        {
            if (frames <= 0) return 0;
            int dropped = src.Discard(frames * 4 * channels) / (4 * channels);
            if (dropped <= 0) return 0;
            MarkSeam();

            if (countAsTrim)
            {
                System.Threading.Interlocked.Increment(ref trims);
                lastTrimTick = Environment.TickCount;
            }
            int sr = src.WaveFormat.SampleRate;
            lock (smoothSync)
            {
                // 对齐到本路削峰后的真实水位, 而不是发起者算出的 keep: 各成员堆积量不同,
                // 用各自的真值才不会让看门狗把"自愈"误判成"触顶 + 净涨"的设备故障。
                smoothedTotal = FramesBuffered;
                smoothedMs = MsOf(smoothedTotal, sr);
            }
            return dropped;
        }

        bool WarnAllowed(ref int lastTick)
        {
            int now = Environment.TickCount;
            if (lastTick != 0 && now - lastTick < WarnIntervalMs) return false;
            lastTick = now;
            return true;
        }

        void Report(string msg)
        {
            if (log == null) return;
            try { log(tag == null ? msg : "[" + tag + "] " + msg); } catch { }
        }
    }
}
