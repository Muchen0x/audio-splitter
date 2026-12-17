using System;
using System.Globalization;
using System.Threading;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace StereoSplitter
{
    /// <summary>
    /// 一路输出的运行时: 捕获原始字节 → 延迟线 → 矩阵混音 → 缓冲 → 校正 provider → 端点。
    ///
    /// 与旧实现的差别只有一处: 混音不再写死"取第 0/1 声道", 而是查该路的
    /// [outCh, srcCh] 矩阵。矩阵由 RoutingModel.Compile() 折叠出来, 所以逻辑声道层
    /// (可读、可视化) 不进逐样本循环 —— 运行时开销与旧版一致。
    ///
    /// 每路独立持有 PcmRingBuffer / DelayLine / DriftCorrectingProvider / WasapiOut:
    /// 延迟、水位、时钟环、端点音量都互不干扰; 互相同步只由 ClockGroup 决定。
    /// </summary>
    sealed class SinkRuntime : IDisposable
    {
        readonly Action<string> log;
        readonly WaveFormat captureFormat;
        readonly CaptureFormat captureDecoder;
        readonly int srcCh, srcFrame;
        readonly string label;

        // ---- 重建管线所需的原始参数: 单路重建时按原样重新装配, 不再向引擎/UI 要 ----
        readonly int driftTargetSamples, fillTargetSamples, outLatencyMs, memberId;
        /// <summary>
        /// 批206 (审查 P1-5): 本路输出流的播放配置。真实分流输出与麦克风校准共用同一个配置类型,
        /// 这样"回调方式/声道数/缓冲请求/采样类型"不会在两条路径上各写一遍又慢慢漂开。
        /// </summary>
        readonly RenderStreamSettings renderSettings;
        // F-10: 漂移设置用不可变快照整体替换, 保证 SetMode 后重建拿到的是"新模式+新 ppm",
        // 不会读到"新模式+旧 ppm"的撕裂组合 (mode 与 ppm 必须同生共死)。
        sealed class DriftSnapshot
        {
            public readonly int Mode;
            public readonly int Ppm;
            public DriftSnapshot(int mode, int ppm) { Mode = mode; Ppm = ppm; }
        }
        volatile DriftSnapshot drift;
        readonly ClockGroup group;
        // 捕获线程与本类的重建互斥: Feed 持锁写延迟线, Rebuild 先在 paused 置位后抢同一把锁,
        // 保证拆卸瞬间没有在途 Write (否则会往已释放的缓冲里 memcpy)。
        readonly object feedSync = new object();
        // F-03: 重建 / 端点挂起 / Dispose 共用同一把生命周期锁。RebuildCore 全程持锁,
        // Dispose 取不到这把锁就不会拆公开字段, 于是"新管线刚建一半就被释放"的时序不再可能。
        readonly LifecycleGate lifecycle = new LifecycleGate();
        volatile bool paused;
        volatile bool closed;

        /// <summary>
        /// 一条管线的全部可变部件。先在局部构建(BuildPipeline), 成功且未被取消才一次提交
        /// (CommitPipeline); 失败时只回收这个局部容器, 绝不把半成品挂到公开字段上。
        /// </summary>
        sealed class Pipeline
        {
            public MMDevice Device;
            public PcmRingBuffer Buffer;
            public DriftCorrectingProvider Provider;
            public WasapiOut Output;
            public DelayLine Line;
        }
        // 音量/主音量/静默等待态记录在本类: 重建出的 provider 是全新对象, 必须把当前值重新灌回去
        volatile float gainNow = 1f, masterNow = 1f;
        volatile bool awaitingAudio;

        /// <summary>输出线程停止 (设备休眠/被独占/拔出)。重建期间自身触发的不上报。</summary>
        public event Action<SinkRuntime, StoppedEventArgs> OutputStopped;

        /// <summary>
        /// 批203: 延迟线下游 (混音 → 缓冲) 连续投递失败达到阈值。
        /// 在捕获线程触发, 订阅方须自行回 UI 线程; 上层据此走单路恢复。
        /// </summary>
        public event Action<SinkRuntime, Exception> LineFaulted;

        public SinkSpec Spec { get; private set; }
        public MMDevice Device { get; private set; }
        public WaveFormat OutFormat { get; private set; }
        public PcmRingBuffer Buffer { get; private set; }
        public DelayLine Line { get; private set; }
        /// <summary>
        /// 当前代 provider。批205: 换新代 / 拆掉 / 热更新全部经 <see cref="providerSlot"/> 收口,
        /// 外部只读这里, 内部不再直接赋值 (消除"判空后被另一线程置 null"的空引用窗口)。
        /// </summary>
        public DriftCorrectingProvider Provider { get { return providerSlot.Current; } }
        /// <summary>
        /// 批205 (审查 P1-7): 当前代对象的槽位 —— Publish (重建提交) / Clear (拆管线) /
        /// 热更新 (增益/主音量/漂移模式) 共用同一把锁, 因此热更新要么落到当前代、要么明确
        /// 报告"当前没有对象", 不再有检查后被清空的空引用窗口, 也不会悄悄写进旧代。
        /// </summary>
        readonly HotUpdateSlot<DriftCorrectingProvider> providerSlot =
            new HotUpdateSlot<DriftCorrectingProvider>();
        public WasapiOut Output { get; private set; }
        // 运行中热更新: 引擎 Compile 出新矩阵后整体替换引用, 混音线程每块取一次本地副本。
        // volatile 保证替换立刻对音频线程可见 (矩阵本身不可变, 换引用即"原子提交")。
        volatile float[,] matrix;
        // R-16: 热路径另存一份"行数组"表示。`float[,]` 的每次访问都要算 p*cols+s 再做一次
        // 二维边界检查, 内层循环 (每帧 × 每输出声道 × 每源声道) 上这点开销会累积; 拆成
        // `float[][]` 后每行是连续数组, 内层只做一维索引。矩阵不可变, 换引用即原子提交,
        // 所以这两份引用总是一起换, 音频线程读到的不会新旧混搭。
        volatile float[][] matrixRows;
        public float[,] Matrix
        {
            get { return matrix; }
            set
            {
                matrix = value;
                matrixRows = ToRows(value);
            }
        }

        static float[][] ToRows(float[,] m)
        {
            if (m == null) return null;
            int rows = m.GetLength(0), cols = m.GetLength(1);
            var r = new float[rows][];
            for (int p = 0; p < rows; p++)
            {
                var row = new float[cols];
                for (int s = 0; s < cols; s++) row[s] = m[p, s];
                r[p] = row;
            }
            return r;
        }
        public int OutCh { get; private set; }
        public int FillBytes { get; private set; }
        /// <summary>本路延迟（单位 0.1 ms，范围 0..20000）。</summary>
        public int DelayTenthMs { get; private set; }
        public int DelayMs { get { return (int)Math.Round(DelayTenthMs / 10.0); } }
        public double DelayMsExact { get { return DelayTenthMs / 10.0; } }
        /// <summary>本路所属时钟组 (独立组也是一个只含自己的组, 不会为 null)。</summary>
        public ClockGroup Group { get { return group; } }
        /// <summary>本路在组内的成员编号, 供组级停用/激活使用。</summary>
        public int MemberId { get { return memberId; } }
        /// <summary>时钟环稳态目标 (帧)。方案B 单路重建后的对齐补偿用它算安全下限。</summary>
        internal int DriftTargetFrames { get { return driftTargetSamples; } }
        public bool ReachedFill { get { return Buffer != null && Buffer.BufferedBytes >= FillBytes; } }

        // 混音复用缓冲: 只在捕获线程访问 (DelayLine.emit 同步调用), 无并发
        float[] srcF, mixed;
        byte[] outBytes;
        // 2.1/多声道低音分频滤波器组 (批241): 仅在 feedSync 内读写 (Feed→Consume 与 SetFilterConfig 互斥)。
        // 配置不变时复用同实例保留内部 z1/z2 状态，热改分频/反相时借 seamPending 做 3ms 余弦淡化消除爆音。
        SinkFilterBank filterBank;

        // 运行中减延迟的接缝淡化: 减延迟 = 丢掉最旧的一小段, 声画在时间轴上往前跳一格。
        // 若直接放出, 接缝两侧是两段互不相关的波形, 电平差一步到位 → 一声"咔"。
        // 这里把**切断前的最后 ~3ms** 留成尾巴, 与**切断后的头 3ms** 余弦交叉,
        // 接缝处就变成一段平滑过渡 (等同专业工具的 crossfade 编辑点)。
        // 加延迟不需要它: 那边是"下游数据断供", DriftCorrectingProvider 本来就带
        // 3ms 软收尾 + 恢复淡入, 接缝已经被遮住了。
        int seamFade;            // 交叉淡化帧数 (约 3ms)
        float[] seamTail;        // 上一块的最后 seamFade 帧 (交错 OutCh)
        int seamTailFrames;      // 尾巴里已有多少帧 (首块不满时不淡化)
        bool seamPending;        // 下一块开头要做交叉淡化

        public SinkRuntime(SinkSpec spec, MMDevice device, WaveFormat captureFormat, int driftTargetSamples,
            int fillTargetSamples, int outLatencyMs, int driftMode, int fixedPpm,
            int memberId, ClockGroup group, Action<string> log)
        {
            this.Spec = spec;
            this.Device = device;
            this.log = log;
            this.label = spec.Label;
            this.captureFormat = captureFormat;
            this.captureDecoder = CaptureFormat.Parse(captureFormat);
            this.srcCh = captureDecoder.Channels;
            this.srcFrame = captureDecoder.BlockAlign;
            this.OutCh = Math.Max(1, spec.OutChannels);
            this.DelayTenthMs = spec.DelayTenthMs;
            this.driftTargetSamples = Math.Max(1, driftTargetSamples);
            this.fillTargetSamples = fillTargetSamples;
            this.outLatencyMs = outLatencyMs;
            this.drift = new DriftSnapshot(driftMode, fixedPpm);
            this.memberId = memberId;
            this.group = group;

            renderSettings = RenderStreamSettings.Create(outLatencyMs, captureFormat.SampleRate, OutCh);
            OutFormat = renderSettings.ToWaveFormat();
            FillBytes = fillTargetSamples * OutCh * 4;
            seamFade = Math.Max(1, Math.Min(4096, captureFormat.SampleRate * 3 / 1000));
            CommitPipeline(BuildPipeline(device));
        }

        /// <summary>
        /// 把一条完整管线装配到局部容器, 不碰任何公开字段。首次构造与单路重建共用,
        /// 保证两条路径装出来的链路完全一致。装配中途抛异常时, 已创建的对象在这里就地回收
        /// (F-03: 原来的 CreatePipeline 边建边写公开字段, 失败分支只调 TeardownPipeline,
        /// 看不到尚未提交的 WasapiOut / MMDevice, 于是端点句柄一次次叠加)。
        /// </summary>
        Pipeline BuildPipeline(MMDevice device)
        {
            var p = new Pipeline();
            try
            {
                p.Device = device;
                // 1000ms 容量: 远大于稳态目标 (≤100ms), 给"堆积→削峰"留出可丢的余量;
                // 封装层保证三线程 (捕获写 / 输出读 / UI 修剪) 不撕裂。
                p.Buffer = new PcmRingBuffer(OutFormat, 1000);
                var d = drift;   // 一次读取快照, mode/ppm 必配对
                p.Provider = new DriftCorrectingProvider(p.Buffer, driftTargetSamples, OutCh, d.Mode, d.Ppm,
                    log, label, memberId, group);
                p.Provider.Gain = gainNow;
                p.Provider.Master = masterNow;
                p.Provider.SetAwaitingAudio(awaitingAudio);

                var output = renderSettings.CreatePlayer(device);
                p.Output = output;         // 先挂进局部容器: Init 失败时也能找到它
                output.PlaybackStopped += OnPlaybackStopped;
                output.Init(p.Provider);

                // 延迟线: 输入是交错多声道原始字节, 按 blockAlign(整帧) 算目标字节才天然对齐 (批242: 0.1ms 亚毫秒刻度)
                // 批203: 下游连续失败要能上报到引擎 (走现有单路恢复), 不能只在音频线程里静默丢块
                p.Line = new DelayLine(BytesOfTenthMs(captureFormat, DelayTenthMs), Consume, OnLineFaulted, LogLineError);
                return p;
            }
            catch
            {
                ReleasePipelineParts(p);
                throw;
            }
        }

        /// <summary>生命周期锁内一次提交: 外部线程只会看到完整旧管或完整新管, 不会看到半新半旧。</summary>
        void CommitPipeline(Pipeline p)
        {
            Device = p.Device;
            Buffer = p.Buffer;
            // 批205: 提交新代时在槽位锁内把最新记录值重灌一遍 —— 装配期间若发生过热更新,
            // 新 provider 拿到的就是最新值, 而不是装配那一刻读到的旧值。
            providerSlot.Publish(p.Provider, PrimeProvider);
            Output = p.Output;
            Line = p.Line;
        }

        /// <summary>把本路当前记录的热更新值 (增益 / 主音量 / 漂移模式 / 静默等待态) 灌进一个 provider。</summary>
        void PrimeProvider(DriftCorrectingProvider provider)
        {
            if (provider == null) return;
            provider.Gain = gainNow;
            provider.Master = masterNow;
            var d = drift;
            provider.SetMode(d.Mode, d.Ppm);
            provider.SetAwaitingAudio(awaitingAudio);
        }

        /// <summary>回收一个尚未提交的局部管线 (不含端点: 端点由调用方按所有权规则释放)。</summary>
        void ReleasePipelineParts(Pipeline p)
        {
            if (p == null) return;
            var output = p.Output;
            p.Output = null; p.Buffer = null; p.Provider = null; p.Line = null; p.Device = null;
            if (output == null) return;
            try { output.PlaybackStopped -= OnPlaybackStopped; } catch { }
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
        }

        static void ReleaseDevice(MMDevice device)
        {
            if (device == null) return;
            try { device.Dispose(); } catch { }
        }

        void OnPlaybackStopped(object sender, StoppedEventArgs e)
        {
            // 重建/停止时是我们自己拆的, 不能让上层再当故障处理 (否则会连锁触发重建)。
            // 用引用比对而不是标志位: NAudio 的 PlaybackStopped 可能在拆除之后才异步送达,
            // 那时 paused 已经复位, 只有 "sender 已不是当前 Output" 能可靠识别迟到事件。
            if (closed || !ReferenceEquals(sender, Output)) return;
            var h = OutputStopped;
            if (h == null) return;
            try { h(this, e); } catch { }
        }

        /// <summary>
        /// 批203: 延迟线判定"下游连续失败"后的上报入口 (捕获线程)。
        /// 双重拦截: 重建/停止期间 (paused/closed) 不报; 旧管线的迟到故障用引用比对识别 ——
        /// 与 <see cref="OnPlaybackStopped"/> 同一套判据, 避免拆掉的管线误触发新链路重建。
        /// </summary>
        void OnLineFaulted(DelayLine line, Exception ex)
        {
            if (closed || paused) return;
            if (!ReferenceEquals(line, Line)) return;
            var h = LineFaulted;
            if (h == null) return;
            try { h(this, ex); } catch { }
        }

        void LogLineError(string msg)
        {
            if (log == null) return;
            try { log("[警告] " + label + " " + msg); } catch { }
        }

        /// <summary>
        /// 捕获线程入口: 原始字节投进本路延迟线。
        /// 重建期间直接跳过 (该路本来就在重启, 丢几十毫秒数据没有意义), 锁保证不会写进已释放的缓冲。
        /// </summary>
        public void Feed(byte[] data, int bytes)
        {
            if (bytes <= 0 || paused) return;
            lock (feedSync)
            {
                if (paused) return;
                var line = Line;
                if (line == null) return;
                line.Write(data, bytes);
            }
        }

        /// <summary>
        /// 就地重建本路 (只换这一路的缓冲/provider/端点, 其它路继续出声)。
        /// 顺序: 暂停写入 → 等在途 Feed 退出 → 拆旧管线 → 建新管线 → 等预缓冲 → 起播。
        /// 返回 false = 重建失败 (设备打不开/被独占), 调用方应升级为整链路重建。
        /// <para>与首次启动的差别: 不重新枚举/校验全部设备, 只碰这一路; 失败时快速返回, 不弹框。</para>
        /// </summary>
        public bool Rebuild(MMDevice device, Func<bool> cancelled)
        {
            // device 的所有权已由调用方转移: 无论成功、装配失败、被取消, 还是引擎已关闭导致
            // Run 直接走 rejected, 本方法都负责把这个端点完整回收, 调用方不再碰它。
            return lifecycle.Run(
                delegate { return RebuildCore(device, cancelled); },
                delegate { ReleaseDevice(device); return false; });
        }

        bool RebuildCore(MMDevice device, Func<bool> cancelled)
        {
            if (device == null || closed || lifecycle.IsShutdown)
            {
                ReleaseDevice(device);
                return false;
            }

            paused = true;
            lock (feedSync) { if (filterBank != null) filterBank.Reset(); }   // 等在途 Feed 退出并清滤波器状态
            var oldDevice = TeardownPipeline();   // 先断引用再 Stop/Dispose: 旧管的迟到事件会被识别
            // 拆掉的那一路可能正处于 holding: 不清掉的话组内其它路会一直被联动降 6dB
            if (group != null) { try { group.NotifyHolding(memberId, false); } catch { } }

            Pipeline fresh = null;
            bool committed = false;
            bool success = false;
            try
            {
                try { fresh = BuildPipeline(device); }
                catch { return false; }     // 半成品已由 BuildPipeline 局部回收

                // 提交前最后一次取消检查: 关窗可能就发生在装配这几毫秒里。此时新端点还只是
                // 局部变量, 由 finally 就地释放, 绝不会挂到一台正在被 Dispose 的引擎上。
                if (closed || lifecycle.IsShutdown || (cancelled != null && cancelled())) return false;

                CommitPipeline(fresh);      // 生命周期锁内一次提交
                committed = true;
                paused = false;             // 恢复灌数据, 下面等它攒到填充目标

                // 等进行: 延迟线要先攒够 DelayMs 才会往下游放, 再加上缓冲填充目标,
                // 这段时间该路本来就是静音 (它正在重启), 起播时水位已足 → 不会有起播欠载。
                int sr = Math.Max(1, OutFormat.SampleRate);
                int fillMs = (int)((long)fillTargetSamples * 1000 / sr);
                int waitMs = Math.Min(5000, DelayMs + fillMs + 1200);
                int t0 = Environment.TickCount;
                while (!closed && !lifecycle.IsShutdown && (cancelled == null || !cancelled()))
                {
                    var buf = Buffer;
                    if (buf == null || buf.BufferedBytes >= FillBytes) break;
                    if (unchecked(Environment.TickCount - t0) >= waitMs) break;
                    Thread.Sleep(5);
                }

                if (closed || lifecycle.IsShutdown || (cancelled != null && cancelled())) return false;

                var outNow = Output;
                if (outNow == null) return false;
                outNow.Play();

                // 端点回归/重建起播后重新参与共享校正 (清掉停用期间可能残留的旧 err/holding)
                if (group != null) { try { group.ActivateMember(memberId); } catch { } }
                success = true;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (!success)
                {
                    // 已提交 → 把整条新管(含 Device)从公开字段摘下并释放;
                    // 未提交 → 只回收局部作用域, 公开字段保持"旧管已拆"的空状态。
                    var leftover = TeardownPipeline();
                    if (leftover != null) ReleaseDevice(leftover);
                    if (!committed)
                    {
                        if (fresh != null) ReleasePipelineParts(fresh);
                        ReleaseDevice(device);
                    }
                    paused = false;
                }
                // 旧端点统一在退出时释放: 与原来的"新管起播后才放旧端点"时机一致,
                // 同时补齐原实现在所有失败分支都不释放旧端点的漏洞。
                if (oldDevice != null && !ReferenceEquals(oldDevice, device)) ReleaseDevice(oldDevice);
            }
        }

        /// <summary>
        /// F-04: 确认端点已不在活动列表 / 共享组即将整组重建时调用。
        /// 原先 RestartSink 在 Rebuild 之前直接返回, 于是捕获回调继续对一条死管线做
        /// 延迟/混音/写缓冲, 旧 WasapiOut 一直挂着, 故障前的 holding 与 err 残留在组里
        /// (健康成员被永久压低 6dB、共享 ratio 被离线旧误差带偏)。
        /// 这里: 暂停 Feed 并等在途写入退出 → 拆掉无效输出管线 → 把成员摘出共享校正。
        /// paused 保持 true, 直到 Rebuild 成功才复位; 重建失败重试时会再次调用本方法。
        /// </summary>
        public void SuspendForMissingEndpoint()
        {
            lifecycle.Run(delegate
            {
                if (closed) return;
                paused = true;
                lock (feedSync) { }             // 等在途 Feed 退出
                var dev = TeardownPipeline();   // 先断引用再 Stop/Dispose: 迟到事件会被识别
                if (dev != null) ReleaseDevice(dev);
                if (group != null)
                {
                    try
                    {
                        group.NotifyHolding(memberId, false);
                        group.DeactivateMember(memberId);
                    }
                    catch { }
                }
            });
        }

        /// <summary>
        /// 拆掉当前管线 (幂等), 供重建失败 / 端点挂起 / Dispose 复用。
        /// 返回摘下来的端点对象, 由调用方按所有权规则决定何时释放 —— 重建时旧端点要留到
        /// 新管起播后才放 (原行为), 失败或关闭时则立即放。F-03: 原实现只清 Output 不清
        /// Device, 于是被拆掉的端点 RCW 一直挂在公开字段上没人释放。
        /// </summary>
        MMDevice TeardownPipeline()
        {
            var output = Output;
            var device = Device;
            Output = null;
            providerSlot.Clear();
            Buffer = null;
            Line = null;
            Device = null;
            if (output != null)
            {
                try { output.PlaybackStopped -= OnPlaybackStopped; } catch { }
                try { output.Stop(); } catch { }
                try { output.Dispose(); } catch { }
            }
            return device;
        }

        /// <summary>延迟后的原始字节 → 混音 → 加入本路缓冲。</summary>
        void Consume(byte[] data, int offset, int bytes)
        {
            if (bytes < srcFrame || srcFrame <= 0) return;
            int frames = bytes / srcFrame;
            int total = frames * srcCh;
            if (srcF == null || srcF.Length < total) srcF = new float[total];
            captureDecoder.Decode(data, offset, frames, srcF);

            int oc = OutCh;
            int need = frames * oc;
            if (mixed == null || mixed.Length < need) mixed = new float[need];
            if (outBytes == null || outBytes.Length < need * 4) outBytes = new byte[need * 4];

            var rows = matrixRows;
            // 声道数变了但还没重建 (热替换挡不住的边界): 宁可直通也不要越界
            if (rows != null && rows.Length != oc) rows = null;
            if (rows == null)
            {
                // 未装配矩阵 (理论上不会发生): 直通前 N 个源声道, 保证不静音
                for (int f = 0; f < frames; f++)
                    for (int p = 0; p < oc; p++)
                        mixed[f * oc + p] = srcF[f * srcCh + (p < srcCh ? p : 0)];
            }
            else
            {
                int sc = rows[0].Length;
                int useCh = sc < srcCh ? sc : srcCh;
                for (int f = 0; f < frames; f++)
                {
                    int sb = f * srcCh;
                    int db = f * oc;
                    for (int p = 0; p < oc; p++)
                    {
                        float[] row = rows[p];
                        float acc = 0f;
                        for (int s = 0; s < useCh; s++)
                        {
                            float k = row[s];
                            if (k != 0f) acc += k * srcF[sb + s];
                        }
                        mixed[db + p] = acc;
                    }
                }
                // 批232: 这里**不再 clamp**。旧实现在混音求和后立刻 clamp 到 ±1, 但增益/主音量/
                // 联动增益 (gm) 在下游的 DriftCorrectingProvider 才乘 —— 只要 gm<1, 这里削掉的
                // 就是"输出端本来还有余量"的峰值: 12-11 实机会话 gm=0.90×0.08=0.072, 源峰值 1.13
                // 在这里被削成 1.00 再乘 0.072 → 最终输出 0.072, 离满幅还有 22dB, 削掉的那 13%
                // 是纯损失, 却刷了 441 条告警 (占日志 72.5%)。
                // 限幅改在 DriftCorrectingProvider 乘完 gm 之后做 —— 那里是唯一知道 gm 的地方,
                // 也只有那里的 clamp 才真正决定输出端有没有削顶; 归因也因此能分清
                // "源自身超满幅"与"增益把峰值推过了 1"两种处置。
                // 中间链路承载 >1 的值是安全的: mixed / outBytes / PcmRingBuffer / provider 的
                // ring 全是 float32, 输出格式恒为 IEEE float32 (RenderStreamSettings.ToWaveFormat),
                // 没有任何一环假定 |x|≤1 —— 未装配矩阵的直通分支本来就不 clamp, 一直如此。
            }

            if (filterBank != null && filterBank.HasActiveFilter)
                filterBank.ProcessInterleaved(mixed, frames, oc);

            ApplySeamFade(mixed, frames, oc);
            System.Buffer.BlockCopy(mixed, 0, outBytes, 0, need * 4);
            // 输出缓冲已满 → DiscardOnBufferOverflow 会整块静默丢弃 (听起来是断音), 限流记一条
            if (Buffer.BufferedBytes + need * 4 > Buffer.BufferLength && WarnOverflow())
                log("[警告] 输出缓冲已满 (" + label + " " + Buffer.BufferedBytes + "/" + Buffer.BufferLength +
                    " 字节)，本块已丢弃；输出设备可能卡顿或时钟校正跟不上");
            Buffer.AddSamples(outBytes, 0, need * 4);
        }

        /// <summary>
        /// 运行中减延迟的接缝交叉淡化 + 维护尾巴。
        /// <para>只在 <see cref="SetDelayMs"/> 判为"变小"时触发一次: 把切断前的最后几毫秒与
        /// 切断后的头几毫秒按余弦权重交叉, 让跳变处的电平连续过渡 (直接切是一步到位的阶跃,
        /// 宽带能量全在一条竖线上, 听起来就是"咔")。</para>
        /// <para>权重用 0.5−0.5·cos(π·t), 两端斜率为 0 —— 等功率交叉在两侧相关时会鼓包,
        /// 余弦交叉不会。尾巴取的是**本块最后几帧**的副本, 所以每块都要更新,
        /// 不能只在接缝时才记 (那时旧内容已经被丢掉了)。</para>
        /// </summary>
        void ApplySeamFade(float[] buf, int frames, int oc)
        {
            if (frames <= 0 || oc <= 0) return;
            int n = seamFade;
            if (n < 1) return;

            if (seamPending)
            {
                seamPending = false;
                // 尾巴不足 n 帧 (刚起播) 时按实际拥有的帧数淡化, 至少要有 1 帧
                int have = seamTailFrames < n ? seamTailFrames : n;
                if (have > 0 && seamTail != null) CosineCrossfade(buf, frames, oc, seamTail, have);
            }

            if (seamTail == null || seamTail.Length < n * oc)
            {
                seamTail = new float[n * oc];
                seamTailFrames = 0;
            }
            if (frames >= n)
            {
                System.Buffer.BlockCopy(buf, (frames - n) * oc * 4, seamTail, 0, n * oc * 4);
                seamTailFrames = n;
            }
            else
            {
                // 块比交叉窗还短 (极少见): 先左移丢掉最旧的, 再追加本块, 保证有效帧
                // 始终从下标 0 连续排布 (与上面的整块路径一致, 交叉时用 have − k 对齐)。
                int have = seamTailFrames;
                int keep = have + frames > n ? n - frames : have;
                if (keep < 0) keep = 0;
                if (keep > 0 && keep < have)
                    System.Buffer.BlockCopy(seamTail, (have - keep) * oc * 4, seamTail, 0, keep * oc * 4);
                System.Buffer.BlockCopy(buf, 0, seamTail, keep * oc * 4, frames * oc * 4);
                seamTailFrames = keep + frames;
            }
        }

        /// <summary>
        /// 余弦交叉淡化的纯计算: 用 <paramref name="tail"/> 的最后 min(frames, have) 帧，
        /// 按权重 w = 0.5 − 0.5·cos(π·t) 与 <paramref name="buf"/> 的开头若干帧混合。
        /// <para>权重两端斜率为 0 (不像线性淡化在两个接点各留一个折角), 中间也不像等功率
        /// 淡化那样在两侧相关时鼓包 —— 3ms 的窗口里听感是一段平滑过渡。</para>
        /// <para>抽成静态是为了自检能直接喂阶跃信号验证"不得再有单步跳变"。</para>
        /// </summary>
        internal static void CosineCrossfade(float[] buf, int frames, int ch, float[] tail, int have)
        {
            if (buf == null || tail == null || ch <= 0 || frames <= 0 || have <= 0) return;
            int k = frames < have ? frames : have;
            int baseIdx = have - k;      // 尾巴末尾与新区块头部对齐
            for (int f = 0; f < k; f++)
            {
                float w = CosineWeight(f, k);
                int tb = (baseIdx + f) * ch;
                int bb = f * ch;
                for (int p = 0; p < ch; p++)
                    buf[bb + p] = tail[tb + p] * (1f - w) + buf[bb + p] * w;
            }
        }

        /// <summary>
        /// 余弦交叉权重 (批198 抽出共用): w = 0.5 − 0.5·cos(π·(f+1)/(k+1)), f ∈ [0,k) 时
        /// w 从 ≈0 平滑到 ≈1、两端斜率为 0。削峰接缝 (DriftCorrectingProvider) 与减延迟接缝
        /// 共用同一函数, 两处听感一致。
        /// </summary>
        internal static float CosineWeight(int f, int k)
        {
            return 0.5f - 0.5f * (float)Math.Cos(Math.PI * (f + 1) / (k + 1));
        }

        int lastOverflowWarnTick;
        bool WarnOverflow()
        {
            int now = Environment.TickCount;
            if (lastOverflowWarnTick != 0 && now - lastOverflowWarnTick < 60000) return false;
            lastOverflowWarnTick = now;
            return true;
        }

        /// <summary>
        /// 批231: 限幅告警的最小间隔。限幅是持续性事件 (58 分钟实机会话里 441 条、占日志 72.5%),
        /// 10 秒一条仍把真正的事件 (低水位、欠载、丢弃) 淹没。首次立即报, 之后 60 秒一条;
        /// 累计样本数不丢, 下一条里能看到这段时间一共削了多少。
        /// <para>批232: 限幅点迁到 DriftCorrectingProvider 之后, 限流与计数都由 provider 持有,
        /// 这个常量只作为两边共用的口径。</para>
        /// </summary>
        internal const int ClipWarnIntervalMs = 60000;

        /// <summary>
        /// 本路累计被限幅的样本数 (UI 可据此判断是否该降增益)。
        /// <para>批232: 转发 provider 的计数 —— 限幅现在发生在乘完 gm 之后, 那里的计数才有
        /// 参考价值 (旧实现统计的是混音后那一次 clamp, gm&lt;1 时削的是纯损失)。</para>
        /// </summary>
        public long ClippedSamples
        {
            get { var p = Provider; return p == null ? 0 : p.ClippedSamples; }
        }

        /// <summary>限幅归因: 0=源信号自身超满幅(播放端), 1=增益把峰值推过了 1(音量条/主音量)。</summary>
        internal static int ClassifyClipCause(float srcPeak)
        {
            return srcPeak > 1f ? 0 : 1;
        }

        /// <summary>
        /// 批231: 峰值的显示格式。归因阈值是**严格大于 1**, 文案若按固定两位小数四舍五入,
        /// 落在 (1.0, 1.005) 的峰值会被显示成 "1.00 &gt; 1.0" —— 自己说自己不成立
        /// (12-11 实机会话 441 条限幅告警里 327 条如此)。精度自适应: 从 2 位起逐级加位,
        /// 直到格式化结果**解析回来仍严格大于 1**, 保证显示口径与归因口径永远一致。
        /// </summary>
        internal static string FormatPeak(float peak)
        {
            if (peak <= 1f) return peak.ToString("0.00", CultureInfo.InvariantCulture);
            for (int d = 2; d <= 7; d++)
            {
                string s = peak.ToString("0." + new string('0', d), CultureInfo.InvariantCulture);
                double back;
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out back) && back > 1.0)
                    return s;
            }
            return peak.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 限幅告警全文 (批230, 批232 改口径)。两类归因为不同的可操作建议; 前缀 "[警告] " 不变,
        /// 不影响分级与去重键。文案不做数值开关, 便于自检/探针直接断言。
        /// <para>批232: 限幅点移到乘完 gm 之后, 所以**主音量与音量条现在都在限幅之前生效**,
        /// 调它们都能把峰值压回满幅内 —— 旧文案"主音量在限幅之后生效, 调它无效"已不再成立。
        /// label 传 null 表示由 provider 的 Report 统一加路标记。</para>
        /// </summary>
        internal static string ClipMessage(string label, int cause, int blockSamples, long total, float srcPeak)
        {
            string head = "[警告] " + (label == null ? "" : label + " ") + "峰值被限幅 (本块 " + blockSamples +
                " 样本, 本路累计 " + total + " 样本)。";
            if (cause == 0)
                return head + "原因是捕获源信号自身超过满幅 (源峰值 " + FormatPeak(srcPeak) +
                    " > 1.0)，请调低播放器音量或关闭响度增强、均衡器等音效；" +
                    "本程序主音量与该路音量条在限幅之前生效，调低它们同样能消除削波";
            return head + "原因是本路输出增益偏大 (源峰值 " + FormatPeak(srcPeak) +
                " 未超幅，是增益×主音量把峰值推过了满幅)，请调低主音量，或展开该设备卡片调低对应声道的音量条";
        }

        /// <summary>延迟线的目标字节数 (0.1 ms 刻度, 四舍五入到最近整帧字节)。48kHz 下 0.1ms ≈ 5 帧。</summary>
        internal static int BytesOfTenthMs(WaveFormat wf, int tenthMs)
        {
            if (wf == null || tenthMs <= 0) return 0;
            int blockAlign = Math.Max(1, wf.BlockAlign);
            long frames = ((long)wf.SampleRate * tenthMs + 5000) / 10000;
            long bytes = frames * blockAlign;
            return (int)Math.Min(int.MaxValue, bytes);
        }

        /// <summary>延迟线的目标字节数 (整毫秒兼容入口)。</summary>
        static int BytesOf(WaveFormat wf, int ms)
        {
            return BytesOfTenthMs(wf, ms * 10);
        }

        public int BufferedBytes { get { return Buffer == null ? 0 : Buffer.BufferedBytes; } }

        /// <summary>批247 (P0-2): 当前停留在延迟线内的源帧数。</summary>
        public long DelayBufferedFrames
        {
            get
            {
                var line = Line;
                return (line != null && srcFrame > 0) ? line.BufferedBytes / srcFrame : 0;
            }
        }

        /// <summary>批247 (P0-2): 本路配置的延迟目标对应的源帧数。</summary>
        public long TargetDelayFrames
        {
            get
            {
                return srcFrame > 0 ? BytesOfTenthMs(captureFormat, DelayTenthMs) / srcFrame : 0;
            }
        }

        /// <summary>
        /// 批247 (P0-2): 计算本路当前输出队头对应的「延迟归一化源捕获帧序号」：
        /// <c>(captureFramesTotal - DelayBufferedFrames - Provider.BufferedFrames) + TargetDelayFrames</c>。
        /// <para>同组各路在理想对齐状态下，该值严格相等 —— 即使某路刚重建完成、延迟线尚未完全攒满，
        /// 仍能准确反映真实的相对时间轴偏移，避免仅比对 <c>PcmRingBuffer</c> 造成的静态错位。</para>
        /// </summary>
        public long NormalizedHeadFrame(long captureFramesTotal)
        {
            var p = Provider;
            long provBuf = p != null ? p.BufferedFrames : 0;
            return (captureFramesTotal - DelayBufferedFrames - provBuf) + TargetDelayFrames;
        }

        /// <summary>修剪快路多攒的水位: 等待以慢路为终点时, 无延迟的快路会多攒数据,
        /// 抵消延迟线的时差。统一修剪到填充阈值后, 净声道差 = 延迟线的差。</summary>
        public void TrimToFill()
        {
            // 与重建/Dispose 互斥: 否则关窗与启动重叠时, Buffer 可能在循环中途被置 null。
            // 批245 (偏音审查): 统一走 PcmRingBuffer.Discard（内含整帧 BlockAlign 对齐与线程锁），
            // 避免 3ch/6ch 下 4096 字节分块造成半帧截断与声道错位。
            lifecycle.Run(delegate
            {
                if (Buffer == null) return;
                int align = Math.Max(1, OutFormat != null ? OutFormat.BlockAlign : 4 * OutCh);
                int excess = Buffer.BufferedBytes - FillBytes;
                excess -= excess % align;
                if (excess <= 0) return;
                Buffer.Discard(excess);
            });
        }

        /// <summary>
        /// 运行中改本路增益。批205: 记录值与对当前代 provider 的写入在同一临界区内完成 ——
        /// 既没有"判空后被重建线程置 null"的空引用窗口, 也不会把值写进已被拆掉的旧代。
        /// </summary>
        public void SetGain(float g)
        {
            providerSlot.RecordAndApply(
                delegate { gainNow = g; },
                delegate(DriftCorrectingProvider p) { p.Gain = g; });
        }

        /// <summary>运行中改主音量 (与 <see cref="SetGain"/> 同一套热更新语义)。</summary>
        public void SetMaster(float m)
        {
            providerSlot.RecordAndApply(
                delegate { masterNow = m; },
                delegate(DriftCorrectingProvider p) { p.Master = m; });
        }

        /// <summary>运行中改本路延迟 (0.1 ms 刻度, 0..20000)。</summary>
        public bool SetDelayTenthMs(int tenthMs)
        {
            int target = Model.DelayUnits.ClampTenthMs(tenthMs);
            int want = BytesOfTenthMs(captureFormat, target);
            // 与 Feed / Rebuild 互斥: Rebuild 会先 paused 再抢这把锁再拆管线,
            // 拿锁期间延迟线一定还是"当前这一代", 不会写进已废弃的对象。
            lock (feedSync)
            {
                var line = Line;
                if (line == null || closed || lifecycle.IsShutdown) return false;
                // 减小 → 下一块的开头是新内容, 接缝在下一个 Consume 处
                if (want < line.TargetBytes) seamPending = true;
                line.SetTarget(want);
                DelayTenthMs = target;
            }
            return true;
        }

        /// <summary>
        /// 运行中改本路延迟 (整毫秒兼容入口, 委托至 <see cref="SetDelayTenthMs"/>)。
        /// </summary>
        public bool SetDelayMs(int ms)
        {
            return SetDelayTenthMs(ms * 10);
        }

        /// <summary>
        /// 批205: 预校验用的只读探针 —— 本路现在能不能改延迟 (不改任何状态)。
        /// <para>与 <see cref="SetDelayTenthMs"/> 同一套判据, 但不碰延迟线: 供
        /// <see cref="DelayBatch"/> 在提交前对所有路做全量校验, 避免"前几路已改、
        /// 后面才发现某路不可改"的半套状态。</para>
        /// </summary>
        public bool CanRetargetDelay()
        {
            lock (feedSync)
            {
                return Line != null && !closed && !lifecycle.IsShutdown;
            }
        }

        /// <summary>本路当前运行中的延迟 (整毫秒兼容属性)。</summary>
        public int CurrentDelayMs { get { return DelayMs; } }
        /// <summary>本路当前运行中的延迟 (0.1 ms 刻度)。</summary>
        public int CurrentDelayTenthMs { get { return DelayTenthMs; } }

        /// <summary>批259: 当前是否处于静默启动等待有效捕获数据的状态。</summary>
        public bool AwaitingAudio { get { return awaitingAudio; } }

        /// <summary>批259: 设置本路是否处于静默启动等待态（经槽位原子收口，单路重建后会继承该状态）。</summary>
        public void SetAwaitingAudio(bool awaiting)
        {
            providerSlot.RecordAndApply(
                delegate { awaitingAudio = awaiting; },
                delegate(DriftCorrectingProvider p) { p.SetAwaitingAudio(awaiting); });
        }

        public void SetDriftMode(int mode, int ppm)
        {
            // F-10: 先整体替换快照(重建读它), 再应用到当前 provider。顺序保证:
            // 之后任何时刻重建都拿到刚设的 mode+ppm, 不会因为只读了旧字段而悄悄恢复启动模式。
            // 批205: 记录与生效放进槽位同一临界区 —— 重建提交时会用最新快照重灌 (PrimeProvider),
            // 所以"装配期间改了模式"不会让新管线带着旧模式上线。
            var snapshot = new DriftSnapshot(mode, ppm);
            providerSlot.RecordAndApply(
                delegate { drift = snapshot; },
                delegate(DriftCorrectingProvider p) { p.SetMode(mode, ppm); });
        }

        /// <summary>
        /// 更新本路的逐物理声道分频滤波器配置（启动及运行态热更新共用）。
        /// <para>若采样率、各声道角色与分频参数均未变化，则保留现有滤波器实例及其状态（零瞬态、零爆音）；
        /// 确实发生变化且已有活动滤波状态时置 <c>seamPending=true</c>，由 3ms 余弦交叉掩盖切换瞬间。</para>
        /// </summary>
        public void SetFilterConfig(ChannelFilterRole[] roles, CrossoverSettings settings, bool[] nativeLfe = null)
        {
            lock (feedSync)
            {
                if (filterBank != null && filterBank.SameConfig(captureFormat.SampleRate, roles, settings, nativeLfe))
                    return;
                var next = new SinkFilterBank(captureFormat.SampleRate, roles, settings, nativeLfe);
                if (filterBank != null && (filterBank.HasActiveFilter || next.HasActiveFilter))
                    seamPending = true;
                filterBank = next;
            }
        }

        public void Start() { if (Output != null) Output.Play(); }

        public void Stop()
        {
            if (Output != null) { try { Output.Stop(); } catch { } }
            if (Line != null) { try { Line.Clear(); } catch { } }
        }

        public void Dispose()
        {
            // F-03: 先在锁外置位, 让在途 RebuildCore 的取消检查下一拍就生效; 再由
            // LifecycleGate 原子认领唯一一次释放 —— 重复 Dispose 不会再碰 COM 端点,
            // 而 Shutdown 取到锁即证明在途重建已经离开临界区, 拆公开字段不会与它交错。
            closed = true;
            paused = true;
            lifecycle.Shutdown(delegate
            {
                lock (feedSync) { }             // 等在途 Feed 退出, 别拆掉它正在写的缓冲
                var dev = TeardownPipeline();
                if (dev != null) ReleaseDevice(dev);
            });
        }
    }
}
