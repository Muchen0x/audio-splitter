using System;
using System.Threading;

namespace StereoSplitter
{
    /// <summary>
    /// 一组共享同一个校正比例 (ratio) 的输出路。
    ///
    /// 为什么需要共享: 同一对相关声对(如左/右分离模式下的 L 与 R)分居两台设备时,
    /// 各自独立算 ratio 会让两侧 ratio 不等, 而 Catmull-Rom 的增益取决于**是否插值**
    /// (ratio 恰为 1.0 时走直通、增益 0dB; 一旦偏离 1.0 就插值, 10kHz 约 -0.27dB),
    /// **与偏离方向无关** —— 批212 实测 (cubicbias212): ratio=1.0003 与 0.9997 的输出
    /// 逐位相同, 都是 -0.2726dB。所以真正的风险不是"一侧上采样一侧下采样",
    /// 而是"一路 ratio 恰好停在 1.0、另一路在插值" → 两侧高频增益差 → 听感偏音。
    /// 共享后 err 取组内平均, ratio / fastGain / kpNow 全部共享, 两侧要么都不插值、
    /// 要么按同一个 ratio 插值, 增益差不会出现。
    ///
    /// 分组策略见 docs/多路内核移植.md「时钟组」:
    ///   - 相关声对跨设备 (mono-left/mono-right) -> 必须同组
    ///   - 拼装环绕 (每台设备各持一对) -> 每路独立组, 否则个体水位发散会让设备间
    ///     对齐随时间漂移 (水位即延迟)
    ///
    /// 线程安全: 各组员在各自采样线程调用 Update, 内部用锁保护。锁开销可忽略
    /// (每约 21ms 一次的短临界区)。
    ///
    /// 组级对齐 (F-01/F-04): 所有成员读的是同一条捕获流, 因此任何"只动一路"的操作
    /// 都会永久破坏声道时间轴 —— 单路削峰丢掉 47ms 旧数据后, 共享 ratio 只能让两路
    /// 此后同速消费, 补不回已有的相对跳变。所以组里要么一起丢相同帧数, 要么谁都别丢;
    /// 端点缺失的成员还要从共享平均里摘出去, 免得它的旧误差带偏 ratio、旧 holding
    /// 把健康成员一直压低 6dB。
    /// </summary>
    class ClockGroup
    {
        /// <summary>
        /// 单组最大成员数。R-03: 这个数被 err/holding/active/trimTargets 四个定长数组
        /// 写死, 越界的成员会被静默丢弃 (不进平均、不联动、却被组级削峰漏掉) ——
        /// 所以它是**硬约束**, 分组逻辑必须按它切分, 不能只在构造处夹一下。
        /// 公开出来是为了让分组方 (LaneRouting) 与配置校验引用同一个常量, 而不是各写一个 8。
        /// </summary>
        public const int MaxMembers = 8;
        const double KpSteady = 0.02;
        const double KpFill = 0.004;
        // 批264 (U3): 主环 PI 共模积分 —— 消除纯 P 主环在源端/目标端持续共模偏移（如 CABLE Input -3600ppm）
        // 下的静态水位下陷（约 18~20ms），保留充足抗抖动与差模余量；带 Clamping Anti-Windup 与 ±5000ppm 硬上限。
        const double KiCommon = 0.00002;
        internal const double MaxCommonInt = 0.005; // ±5000 ppm，为比例项预留 ±5000 ppm 瞬态纠偏余量
        const double GainEnterErr = 0.20;   // 误差降到 20% 以下 -> 切稳态增益
        const double GainExitErr = 0.50;    // 误差回升到 50% 以上 -> 退回填充增益
        const double MaxRatio = 0.01;        // ±1% (2026-11-18: 原 ±0.5%, 收窄触顶重建频率; 1%=17音分, 背景听音无感)
        const int WarnIntervalMs = 60000;

        // 以下三个常量都是"每个成员"的基准值, 运行时按活跃成员数归一:
        //   - 切换阈值: N 个成员各 21ms 调一次, 累计速度是 1 个成员的 N 倍 -> 阈值乘 N
        //   - 触顶告警: 同理乘 N
        //   - kp 过渡系数: 调用频率乘 N -> 系数除 N (保持约 1 秒过渡)
        // N=2 时得到 12000 / 1000 / 0.01, 与共享 ratio 改造完成时的取值逐值相同。
        const int SwitchAfterBase = 6000;   // 约 128 秒 (6000 * 21ms)
        const int ClampWarnBase = 500;      // 约 10.7 秒
        const double KpTransitionBase = 0.02;
        // 批246/247 (P0-1 偏音根治): 共享组「公共基准 + 逐成员有界微调」。
        // 实机日志证实两台 USB 音箱 (或蓝牙+USB) 同组时存在几十~数百 ppm 相对速率差，
        // 仅靠单一共享 ratio 会让左右水位差在数分钟内漂移 9~60ms（产生严重偏音或锯齿波欠载）。
        // 批244 升级 8-tap Kaiser Sinc 后 10kHz 波动仅 -0.002dB（彻底消除旧 Catmull-Rom 0.27dB 高频差），
        // 因此可安全引入 ±500ppm (0.87音分，人耳不可闻) 零和 PI 差模微调，锁定起播稳态基线且消除长期相对漂移。
        // 批262 (实机探针 probe-grouplive213 差模饱和根治):
        // 旧参数 KpDiff=0.015 / KiDiff=3e-5 无抗饱和冻结，突发性 USB 抖动或单路短暂漂移会把 memberInt
        // 顶满 ±500ppm；水位差回零后积分仍强制输出 1000ppm 差模，诱发 ±25~48ms 过冲与单路连续欠载。
        // 改为: 适度下调增益 (KpDiff=0.012 / KiDiff=1e-5，兼顾 200ppm 稳态 <1ms 与 2.1s LPF 相位裕度)、
        // 条件积分抗饱和 (输出触顶同向冻结积分)、memberInt 强制零和 (防多路不对称饱和引起共模漂移)，
        // 并增加差模连续触顶 20 秒限流告警。
        internal const double MaxDiffTrim = 0.0005;            // 常态 ±500 ppm / 成员（两路 1000 ppm = 1.0 ms/s）
        // 批263/264: 异构设备持续超 1000ppm 速率差防排空 —— 仅在连续触顶且偏移超阈时放宽比例输出上限至 ±1500ppm
        // (memberInt 仍严守 ±500ppm 且抗饱和锚定常态上限，兼顾零过冲与防单路排空)。
        // 批264 升级为「快进慢退」: 触发等待由 5.1s 缩至 2.05s、上扩提速至 ~300ppm/s（3.3s 满幅），
        // 需求回落后先保持 60s 防止连续漂移波峰间过早回缩，再以 ~100ppm/s 平滑回缩至 ±500ppm。
        internal const double MaxDiffTrimEmergency = 0.0015;   // 应急 ±1500 ppm / 成员（两路 3000 ppm = 3.0 ms/s）
        const double EmergencyEnterDiffErr = 0.05;             // 单侧相对水位偏移 ≥5% 允许触发应急扩容
        const double EmergencyExitDiffErr = 0.03;              // 回落至 ≤3% 且需求 <85% 常态上限时平滑回缩
        const int EmergencyEnterUpdatesBase = 96;              // 连续触顶约 2.05 秒即扩容（仍过滤 1s 短时抖动）
        const int EmergencyHoldUpdatesBase = 2800;             // 应急上限保持约 60 秒无压后才开始回缩
        const double DiffLimitRampUpPerUpdateBase = 0.0000064; // 上扩斜率约 300 ppm/s（500->1500 约 3.3s）
        const double DiffLimitRampDownPerUpdateBase = 0.0000021; // 回缩斜率约 100 ppm/s，无音高跳变
        const double KpDiff = 0.012;
        const double KiDiff = 0.00001;
        const int BaselineLockUpdatesBase = 100;               // 约 2.1 秒稳态后锁定每路相对基线（保留异构驱动缓冲差）
        const int DiffClampWarnBase = 1000;                    // 约 21.3 秒连续差模触顶告警阈值

        readonly object sync = new object();
        // 组级削峰用独立的锁: TrimGroup 持它期间会调用各成员的 GroupTrim (各自持自己的
        // smoothSync 和缓冲锁), 绝不能同时持 sync —— 否则与 UpdateRatio 的
        // smoothSync -> sync 顺序形成环。active[] 用 Volatile 读, 就是为了让这里不碰 sync。
        readonly object trimSync = new object();
        readonly double targetSamples;
        readonly int sampleRate;
        readonly Action<string> log;

        readonly double[] err = new double[MaxMembers];
        // holding 状态跨线程读写: volatile 数组元素不能直接声明, 用 lock 已足够
        // (写入极稀疏, 读取在采样线程)
        readonly bool[] holding = new bool[MaxMembers];
        // 批223 呈现门: holdReadyTick[i] != 0 表示成员 i "正在 holding 且水位已补够";
        // 0 = 未就绪。**未 holding 的成员不需要标记** —— 它本来就在正常出声, 不存在
        // "只剩单声道"的窗口, CanReleaseHold 直接跳过它 (复核 P0-1: 漏掉这条会让
        // "一路 holding、一路健康" 时恢复路白等满超时)。
        readonly int[] holdReadyTick = new int[MaxMembers];
        /// <summary>呈现门等待上限的绝对上限 (ms)。实际取值还要按目标档位收窄, 见 PresentationWaitMs。</summary>
        public const int PresentationWaitMaxMs = 200;
        readonly int presentationWaitMs;
        /// <summary>测试钩子: &gt;0 时覆盖按档位算出的等待上限 (与 BeforeGroupTrimDrop 同款, 生产恒 0)。</summary>
        internal int PresentationWaitMsOverride;
        // 1 = 参与共享平均与组级削峰, 0 = 端点缺失/已停用。用 int 是为了能对数组元素
        // 做 Volatile.Read/Write, 使 TrimGroup 无需持有 sync。
        readonly int[] active = new int[MaxMembers];
        // 批255 (P1-3): 1 = 仅差模成员（参与共享平均与零和差模微调，但跳过呈现门、联动降 6dB 与组级同步削峰）。
        readonly int[] diffOnly = new int[MaxMembers];
        // 各成员执行组级削峰的 provider; 单路重建出全新 provider 后覆盖注册。
        readonly DriftCorrectingProvider[] trimTargets = new DriftCorrectingProvider[MaxMembers];
        int members = 1;
        int overWarned;      // R-03: 成员越界告警只打一次

        bool fastGain;
        double kpNow = KpFill;
        double commonInt;    // 批264 (U3): 主环共模积分态（±MaxCommonInt，sync 内读写）
        int updates;
        double ratio = 1.0;
        volatile float ratioOut = 1f;
        // 批246/247 (P0-1): 逐成员相对基线差模微调状态 (全部在 sync 内更新; ratioOutFor 供音频线程无锁读)
        readonly double[] baseOffset = new double[MaxMembers];
        readonly double[] memberInt = new double[MaxMembers];
        readonly double[] memberTrim = new double[MaxMembers];
        readonly float[] ratioOutFor = new float[MaxMembers];
        bool baselineLocked;
        // 批257 (P2-2): 单路重建后为该成员单独重捕相对基线，防止原异构驱动缓冲差被当成差模误差拉偏时间轴。
        readonly bool[] needsRebase = new bool[MaxMembers];
        readonly int[] rebaseUpdates = new int[MaxMembers];

        int clampStreak;
        double clampStartAvgTotal;
        int lastClampWarnTick;
        // 批262: 差模微调连续触顶诊断计数与限流时刻
        int diffClampStreak;
        int lastDiffClampWarnTick;
        // 批263/264: 分级差模上限状态（全部在 sync 内读写）
        double diffTrimLimit = MaxDiffTrim;
        int diffEmergencyStreak;
        int diffEmergencyHoldRem;
        bool diffEmergencyActive;

        // 组级同步削峰被"最保守成员余量不足"挡住时的诊断 (批180): 共享组里一路消费偏慢、
        // 一路正常/偏快时, 慢路要削峰、快路却无余量可削 → 同步削峰物理上做不了, 只能眼看
        // 慢路水位失控。这里记录"连续阻塞时长"暴露给看门狗, 用于**提前提示用户调高延迟档**
        // (判死仍走原有判据, 不因这个信号提前重建 —— USB 声卡消费慢是物理瓶颈, 提前重建
        // 只会让无效重建更频繁)。
        // 时效性: 水位回落到 2 倍以下时 TrimOverfill 直接返回、不再调 TrimGroup, 所以必须
        // 用"最近一次拒绝"判定阻塞是否仍在持续, 否则起始时刻会卡住造成"恢复后仍误报"。
        int trimBlockedStart;     // 本轮连续阻塞的起始时刻 (0 = 从未阻塞)
        int trimBlockedLast;      // 最近一次"余量不足拒绝削峰"的时刻 (用于判定阻塞是否仍在持续)
        int lastTrimBlockedWarnTick;
        const int BlockedFreshMs = 2000;   // 超过此值无新拒绝 = 阻塞已消退, 信号归零
        int lastTrimSkewWarnTick; // 批197: 等量化失败的告警限流

        /// <summary>
        /// 批197: 测试钩子 —— 在 GroupTrim 真正丢弃**之前**调用 (参数 = 成员编号), 供 selftest
        /// 在"测完余量、丢弃之前"注入并发消费, 复现输出线程并行抢数据的竞态。与
        /// MainForm 的 ForegroundWindowPid 同款测试缝, 生产路径恒为 null。
        /// </summary>
        internal Action<int> BeforeGroupTrimDrop;

        public ClockGroup(double targetSamples, int sampleRate, Action<string> log)
        {
            this.targetSamples = Math.Max(1, targetSamples);
            this.sampleRate = sampleRate;
            this.log = log;
            for (int i = 0; i < MaxMembers; i++)
            {
                Volatile.Write(ref active[i], 1);
                ratioOutFor[i] = 1f;
            }
            // 批223: 呈现门等待上限 = min(200ms, 1.05 × 目标档位)。
            // 1.05 的来历: 先 ready 的那一路从 95% 恢复阈值起涨、等待期间不消费, 涨到
            // OverfillTrigRatio(2.0) 削峰线需要 (2.0 - 0.95) = 1.05 × 目标。在这个上限内
            // **结构上不可能触发组级同步削峰**, 也就不会累加 provider.trims 去污染看门狗
            // 判据③ (60 秒窗口削峰 ≥8 次 → 整链路重建)。60/80/100ms 档分别得到 63/84/105ms,
            // 仍覆盖实机 2~51ms 的路间静态偏移。
            int tMs = this.sampleRate > 0 ? (int)(this.targetSamples * 1000 / this.sampleRate) : 0;
            int w = (int)(tMs * 1.05);
            if (w > PresentationWaitMaxMs) w = PresentationWaitMaxMs;
            if (w < 1) w = 1;
            presentationWaitMs = w;
        }

        /// <summary>呈现门实际等待上限 (ms) = min(200, 1.05 × 目标档位); 测试钩子可覆盖。</summary>
        public int PresentationWaitMs
        {
            get { int o = PresentationWaitMsOverride; return o > 0 ? o : presentationWaitMs; }
        }

        /// <summary>组内成员数 (0 表示本组无成员, 供引擎判定是否独立组)。</summary>
        public int MemberCount
        {
            get { lock (sync) return members; }
            set
            {
                int n = value < 0 ? 0 : (value > MaxMembers ? MaxMembers : value);
                lock (sync) { if (members != n) members = n; }
            }
        }

        /// <summary>当前参与共享校正的成员数 (端点缺失的成员不计入)。</summary>
        public int ActiveCount
        {
            get
            {
                lock (sync)
                {
                    int m = members < 1 ? 1 : members;
                    int c = 0;
                    for (int i = 0; i < m; i++) if (Volatile.Read(ref active[i]) != 0) c++;
                    return c;
                }
            }
        }

        /// <summary>是否需要走组级路径 (至少两个活跃成员)。单成员组保留原单路行为。</summary>
        public bool SharedGroupActive { get { return ActiveCount > 1; } }

        /// <summary>批255 (P1-3): 设置指定成员是否为"仅差模"成员（参与差模微调，但跳过呈现门/联动降 6dB/组级同步削峰）。</summary>
        public void SetMemberDiffOnly(int memberId, bool isDiffOnly)
        {
            if (memberId < 0 || memberId >= MaxMembers) return;
            Volatile.Write(ref diffOnly[memberId], isDiffOnly ? 1 : 0);
        }

        /// <summary>批255 (P1-3): 指定成员是否为"仅差模"成员。</summary>
        public bool IsMemberDiffOnly(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return false;
            return Volatile.Read(ref diffOnly[memberId]) != 0;
        }

        /// <summary>批255 (P1-3): 指定成员是否应走组级强同步削峰（自身非 diffOnly 且组内至少有 2 个非 diffOnly 活跃成员）。</summary>
        public bool ShouldUseGroupTrim(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return false;
            if (Volatile.Read(ref diffOnly[memberId]) != 0) return false;
            int m;
            lock (sync) m = members < 1 ? 1 : (members > MaxMembers ? MaxMembers : members);
            int coupled = 0;
            for (int i = 0; i < m; i++)
                if (Volatile.Read(ref active[i]) != 0 && Volatile.Read(ref diffOnly[i]) == 0) coupled++;
            return coupled >= 2;
        }

        /// <summary>provider 构造/单路重建后登记自己。重建会用新 provider 覆盖旧引用。</summary>
        public void RegisterMember(int memberId, DriftCorrectingProvider provider)
        {
            if (provider == null) return;
            if (memberId < 0 || memberId >= MaxMembers)
            {
                // R-03: 越界以前是直接 return, 完全无声。后果并不对称:
                //   - 自己的水位误差不进共享平均 (不会带偏别人, 属于"幸运的失败方向")
                //   - 自己欠载时 NotifyHolding 被丢 → 组内健康成员不会被联动降 6dB (单向失效)
                //   - OtherHolding 却按 0..7 的状态回答 → 别人 holding 时自己会被无理由压低 6dB
                //   - TrimGroup 只削 0..7, 自己不跟着丢帧 → 与组内其它路的相对时间轴永久错位
                // 分组修正 (LaneRouting) 之后正常路径不该再走到这里; 保留这条一次性告警,
                // 是为了将来新增调用方时能立刻看见, 而不是靠听感猜。
                if (Interlocked.Exchange(ref overWarned, 1) == 0 && log != null)
                {
                    try { log("[警告] 时钟组成员超过上限 " + MaxMembers + "，第 " + (memberId + 1) + " 路不参与共享校正"); }
                    catch { }
                }
                return;
            }
            lock (sync)
            {
                trimTargets[memberId] = provider;
                Volatile.Write(ref active[memberId], 1);
                err[memberId] = 0;
                holding[memberId] = false;
                holdReadyTick[memberId] = 0;   // 批223: 新 provider 不继承旧的就绪标记
                memberInt[memberId] = 0;
                memberTrim[memberId] = 0;
                baseOffset[memberId] = 0;
                diffClampStreak = 0;
                if (baselineLocked) { needsRebase[memberId] = true; rebaseUpdates[memberId] = 0; }
                ratioOutFor[memberId] = ratioOut;
            }
        }

        /// <summary>
        /// 端点缺失/输出停止: 把成员摘出共享校正。清 holding (否则健康成员被联动永久压低
        /// 6dB)、把旧 err 归零并排除出平均 (否则最后一次误差会长期带偏 ratio)。
        /// 重建起播后由 ActivateMember 恢复。
        /// </summary>
        public void DeactivateMember(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return;
            lock (sync)
            {
                Volatile.Write(ref active[memberId], 0);
                holding[memberId] = false;
                err[memberId] = 0;
                clampStreak = 0;
                diffClampStreak = 0;
                diffEmergencyStreak = 0;
                holdReadyTick[memberId] = 0;   // 批223: 离线成员不得阻塞其它路放行
                memberInt[memberId] = 0;
                memberTrim[memberId] = 0;
                baseOffset[memberId] = 0;
                needsRebase[memberId] = false;
                rebaseUpdates[memberId] = 0;
                ratioOutFor[memberId] = ratioOut;
                int m = members < 1 ? 1 : (members > MaxMembers ? MaxMembers : members);
                int activeLeft = 0;
                for (int i = 0; i < m; i++) if (Volatile.Read(ref active[i]) != 0) activeLeft++;
                if (activeLeft < 2)
                {   // 活跃不足 2 路时复位应急扩容态
                    diffTrimLimit = MaxDiffTrim;
                    diffEmergencyActive = false;
                    diffEmergencyHoldRem = 0;
                }
                if (activeLeft == 0) commonInt = 0;
            }
        }

        public void ActivateMember(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return;
            lock (sync)
            {
                Volatile.Write(ref active[memberId], 1);
                err[memberId] = 0;
                holding[memberId] = false;
                clampStreak = 0;
                diffClampStreak = 0;
                holdReadyTick[memberId] = 0;   // 批223: 重新起播要重新攒就绪
                memberInt[memberId] = 0;
                memberTrim[memberId] = 0;
                baseOffset[memberId] = 0;
                if (baselineLocked) { needsRebase[memberId] = true; rebaseUpdates[memberId] = 0; }
                ratioOutFor[memberId] = ratioOut;
            }
        }

        /// <summary>批257 (P2-2): 查询指定成员是否处于单路重建后的基线重捕窗口。</summary>
        internal bool IsMemberRebasing(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return false;
            lock (sync) return needsRebase[memberId];
        }

        /// <summary>批257 (P2-2): 读取指定成员当前锁定的相对水位基线偏移（供自检验证）。</summary>
        internal double GetMemberBaseOffset(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return 0;
            lock (sync) return baseOffset[memberId];
        }

        /// <summary>由某个成员调用: 提交自己的平滑水位(帧), 重算共享 ratio。</summary>
        public void Update(int memberId, double mySmoothedTotal)
        {
            if (memberId < 0 || memberId >= MaxMembers) return;
            double myErr = (mySmoothedTotal - targetSamples) / targetSamples;
            lock (sync)
            {
                // 离线成员既不写 err, 也不该驱动控制器 (否则它的旧值仍会以 n 的形式参与归一)
                if (Volatile.Read(ref active[memberId]) == 0) return;
                err[memberId] = myErr;
                int m = members < 1 ? 1 : members;
                int n = 0;
                double sum = 0;
                for (int i = 0; i < m; i++)
                    if (Volatile.Read(ref active[i]) != 0) { sum += err[i]; n++; }
                if (n < 1) n = 1;
                double avgErr = sum / n;

                bool anyHold = false;
                for (int i = 0; i < m; i++)
                    if (Volatile.Read(ref active[i]) != 0 && holding[i]) { anyHold = true; break; }

                updates++;
                int switchAfter = SwitchAfterBase * n;
                if (!fastGain && (Math.Abs(avgErr) < GainEnterErr || updates > switchAfter)) fastGain = true;
                else if (fastGain && Math.Abs(avgErr) > GainExitErr) fastGain = false;
                double kpTarget = fastGain ? KpSteady : KpFill;
                kpNow += (kpTarget - kpNow) * (KpTransitionBase / n);

                // 批264 (U3): 主环 PI + Clamping Anti-Windup（仅稳态且无成员 holding 时积分，
                // 输出或积分触顶且误差同向推外时冻结，避免起播大误差或断流积分饱和）
                double lo = 1.0 - MaxRatio, hi = 1.0 + MaxRatio;
                double rawR = 1.0 + kpNow * avgErr + commonInt;
                bool commonWindupSat = (rawR >= hi && avgErr > 0)
                    || (rawR <= lo && avgErr < 0)
                    || (commonInt >= MaxCommonInt && avgErr > 0)
                    || (commonInt <= -MaxCommonInt && avgErr < 0);
                if (fastGain && !anyHold && !commonWindupSat)
                {
                    double nextCommonInt = commonInt + (KiCommon / n) * avgErr;
                    if (nextCommonInt < -MaxCommonInt) nextCommonInt = -MaxCommonInt;
                    else if (nextCommonInt > MaxCommonInt) nextCommonInt = MaxCommonInt;
                    commonInt = nextCommonInt;
                }

                double r = 1.0 + kpNow * avgErr + commonInt;
                bool clamped = (r < lo) || (r > hi);
                if (r < lo) r = lo;
                else if (r > hi) r = hi;
                ratio = r;
                ratioOut = (float)r;

                // 批246/247 (P0-1): 共享组逐成员差模微调 —— 锁定稳态相对基线，吸收组内设备间相对速率差，
                // 且强制零和（各活跃成员 trim 均值恒为 0），不干扰公共 ratio 对组平均水位的调节。
                if (n >= 2)
                {

                    if (!baselineLocked && !anyHold && updates >= BaselineLockUpdatesBase * n && Math.Abs(avgErr) < 0.25)
                    {
                        baselineLocked = true;
                        for (int i = 0; i < m; i++)
                        {
                            if (Volatile.Read(ref active[i]) == 0) continue;
                            double off = err[i] - avgErr;
                            if (off < -0.5) off = -0.5;
                            else if (off > 0.5) off = 0.5;
                            baseOffset[i] = off;
                            memberInt[i] = 0;
                            memberTrim[i] = 0;
                        }
                    }

                    if (baselineLocked && !anyHold)
                    {
                        // 批257 (P2-2): 单路重建后等待该成员稳态达到 BaselineLockUpdatesBase 次再重捕其相对基线
                        if (needsRebase[memberId])
                        {
                            rebaseUpdates[memberId]++;
                            if (rebaseUpdates[memberId] >= BaselineLockUpdatesBase && Math.Abs(avgErr) < 0.25)
                            {
                                double off = err[memberId] - avgErr;
                                if (off < -0.5) off = -0.5;
                                else if (off > 0.5) off = 0.5;
                                baseOffset[memberId] = off;
                                memberInt[memberId] = 0;
                                memberTrim[memberId] = 0;
                                needsRebase[memberId] = false;
                                rebaseUpdates[memberId] = 0;
                            }
                        }

                        double sumInt = 0;
                        int trimmedCount = 0;
                        for (int i = 0; i < m; i++)
                        {
                            if (Volatile.Read(ref active[i]) == 0 || needsRebase[i]) continue;
                            double diffErr = (err[i] - avgErr) - baseOffset[i];
                            // 批262: 条件积分抗饱和 (Clamping Anti-Windup) —— 输出已触顶且误差仍推向同向时冻结积分，
                            // 避免突发抖动或瞬时漂移把 memberInt 顶死在 ±500ppm 造成回零后大幅过冲。
                            double rawTr = KpDiff * diffErr + memberInt[i];
                            bool windupSat = (rawTr >= MaxDiffTrim && diffErr > 0)
                                || (rawTr <= -MaxDiffTrim && diffErr < 0);
                            if (!windupSat)
                            {
                                double nextInt = memberInt[i] + (KiDiff / n) * diffErr;
                                if (nextInt < -MaxDiffTrim) nextInt = -MaxDiffTrim;
                                else if (nextInt > MaxDiffTrim) nextInt = MaxDiffTrim;
                                memberInt[i] = nextInt;
                            }
                            sumInt += memberInt[i];
                            trimmedCount++;
                        }
                        // 批262: 积分项自身也做零和投影，防止 3+ 路或单边饱和时积分态累积共模直流偏移
                        double meanInt = trimmedCount >= 2 ? (sumInt / trimmedCount) : 0;
                        double maxAbsDiffErr = 0;
                        double maxAbsRawTr = 0;
                        bool anyNormalSaturated = false;
                        for (int i = 0; i < m; i++)
                        {
                            if (Volatile.Read(ref active[i]) == 0 || needsRebase[i]) continue;
                            double adjInt = trimmedCount >= 2 ? (memberInt[i] - meanInt) : 0;
                            if (adjInt < -MaxDiffTrim) adjInt = -MaxDiffTrim;
                            else if (adjInt > MaxDiffTrim) adjInt = MaxDiffTrim;
                            memberInt[i] = adjInt;
                            double diffErr = (err[i] - avgErr) - baseOffset[i];
                            double rawTr = KpDiff * diffErr + adjInt;
                            double absErr = Math.Abs(diffErr);
                            double absRaw = Math.Abs(rawTr);
                            if (absErr > maxAbsDiffErr) maxAbsDiffErr = absErr;
                            if (absRaw > maxAbsRawTr) maxAbsRawTr = absRaw;
                            if (trimmedCount >= 2 && absRaw >= MaxDiffTrim - 1e-9) anyNormalSaturated = true;
                        }

                        // 批263/264: 分级差模上限（快进慢退）—— 常态严守 ±500ppm，连续触顶 ≥2.05s 且偏移 ≥5% 时以 ~300ppm/s
                        // 快速扩容至 ±1500ppm 防排空；需求回落至常态 85% 且偏移 ≤3% 后先保持 60s 防止连续波峰间过早回缩，
                        // 再以 ~100ppm/s 平滑回缩至 ±500ppm。
                        if (trimmedCount >= 2)
                        {
                            double rampUp = DiffLimitRampUpPerUpdateBase / n;
                            double rampDown = DiffLimitRampDownPerUpdateBase / n;
                            int holdUpdates = EmergencyHoldUpdatesBase * n;
                            if (anyNormalSaturated && maxAbsDiffErr >= EmergencyEnterDiffErr)
                            {
                                if (diffEmergencyActive)
                                {
                                    diffEmergencyHoldRem = holdUpdates;
                                    diffTrimLimit += rampUp;
                                    if (diffTrimLimit > MaxDiffTrimEmergency) diffTrimLimit = MaxDiffTrimEmergency;
                                }
                                else if (++diffEmergencyStreak >= EmergencyEnterUpdatesBase * n)
                                {
                                    diffEmergencyActive = true;
                                    diffEmergencyHoldRem = holdUpdates;
                                    diffTrimLimit += rampUp;
                                    if (diffTrimLimit > MaxDiffTrimEmergency) diffTrimLimit = MaxDiffTrimEmergency;
                                }
                            }
                            else
                            {
                                diffEmergencyStreak = 0;
                                if (diffEmergencyActive)
                                {
                                    if (anyNormalSaturated || maxAbsDiffErr > EmergencyExitDiffErr)
                                    {
                                        diffEmergencyHoldRem = holdUpdates;
                                    }
                                    else if (maxAbsRawTr < MaxDiffTrim * 0.85 && maxAbsDiffErr <= EmergencyExitDiffErr)
                                    {
                                        if (diffEmergencyHoldRem > 0)
                                        {
                                            diffEmergencyHoldRem--;
                                        }
                                        else
                                        {
                                            diffTrimLimit -= rampDown;
                                            if (diffTrimLimit <= MaxDiffTrim)
                                            {
                                                diffTrimLimit = MaxDiffTrim;
                                                diffEmergencyActive = false;
                                                diffEmergencyHoldRem = 0;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        else
                        {
                            diffEmergencyStreak = 0;
                            diffEmergencyHoldRem = 0;
                            diffEmergencyActive = false;
                            diffTrimLimit = MaxDiffTrim;
                        }

                        double curLimit = diffTrimLimit;
                        double sumTrim = 0;
                        bool anyDiffSaturated = false;
                        for (int i = 0; i < m; i++)
                        {
                            if (Volatile.Read(ref active[i]) == 0 || needsRebase[i]) continue;
                            double diffErr = (err[i] - avgErr) - baseOffset[i];
                            double tr = KpDiff * diffErr + memberInt[i];
                            if (tr < -curLimit) tr = -curLimit;
                            else if (tr > curLimit) tr = curLimit;
                            memberTrim[i] = tr;
                            sumTrim += tr;
                        }
                        double meanTrim = trimmedCount > 0 ? sumTrim / trimmedCount : 0;
                        for (int i = 0; i < m; i++)
                        {
                            if (Volatile.Read(ref active[i]) == 0 || needsRebase[i])
                            {
                                memberTrim[i] = 0;
                                ratioOutFor[i] = ratioOut;
                                continue;
                            }
                            double tr = trimmedCount >= 2 ? (memberTrim[i] - meanTrim) : 0;
                            if (tr < -curLimit) tr = -curLimit;
                            else if (tr > curLimit) tr = curLimit;
                            memberTrim[i] = tr;
                            if (trimmedCount >= 2 && Math.Abs(tr) >= MaxDiffTrim - 1e-9) anyDiffSaturated = true;
                            double rm = r + tr;
                            if (rm < lo) rm = lo;
                            else if (rm > hi) rm = hi;
                            ratioOutFor[i] = (float)rm;
                        }
                        if (anyDiffSaturated && fastGain)
                        {
                            diffClampStreak++;
                            if (diffClampStreak >= DiffClampWarnBase * n)
                            {
                                diffClampStreak = 0;
                                if (WarnAllowed(ref lastDiffClampWarnTick))
                                {
                                    string extra = curLimit > MaxDiffTrim + 1e-9
                                        ? "（已平滑扩容至 ±" + (curLimit * 1e6).ToString("0") + " ppm 保底不断音）"
                                        : "";
                                    Report("[警告] 共享时钟组差模微调已触顶 ±" + (MaxDiffTrim * 1e6).ToString("0") +
                                        " ppm 超过 20 秒，组内设备相对时钟差或抖动超出微调范围" + extra);
                                }
                            }
                        }
                        else diffClampStreak = 0;
                    }
                    else
                    {
                        diffClampStreak = 0;
                        diffEmergencyStreak = 0;
                        for (int i = 0; i < m; i++) ratioOutFor[i] = ratioOut;
                    }
                }
                else
                {
                    diffClampStreak = 0;
                    diffEmergencyStreak = 0;
                    diffEmergencyHoldRem = 0;
                    diffEmergencyActive = false;
                    diffTrimLimit = MaxDiffTrim;
                    for (int i = 0; i < m; i++)
                    {
                        memberTrim[i] = 0;
                        ratioOutFor[i] = ratioOut;
                    }
                }

                // 触顶诊断 (只报负向): 触顶不一定是故障 -- 回补段会触顶且水位很低。
                // 真正的失配是触顶持续 10 秒以上且水位未回升。正向触顶是在排水, 属自愈。
                if (clamped && fastGain && avgErr < 0)
                {
                    double avgTotal = avgErr * targetSamples + targetSamples;
                    if (clampStreak == 0) clampStartAvgTotal = avgTotal;
                    clampStreak++;
                    if (clampStreak >= ClampWarnBase * n)
                    {
                        bool recovering = avgTotal - clampStartAvgTotal > targetSamples * 0.1;
                        clampStreak = 0;
                        if (!recovering && WarnAllowed(ref lastClampWarnTick))
                            Report("[警告] 时钟校正已触顶 " + PpmOf(r) + " 超过 10 秒且水位未回升 (平均调节水位 " +
                                MsOf(avgTotal) + "ms / 目标 " + MsOf(targetSamples) + "ms)，各设备速率差超出可修正范围");
                    }
                }
                else clampStreak = 0;
            }
        }

        public float Ratio { get { return ratioOut; } }

        /// <summary>批246/247 (P0-1): 指定成员的实际校正比例（公共基准 + 零和差模微调，独立组恒等于 <see cref="Ratio"/>）。</summary>
        public float RatioFor(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return ratioOut;
            return Volatile.Read(ref ratioOutFor[memberId]);
        }

        public double RatioPpm
        {
            get { double r; lock (sync) r = ratio; return (r - 1.0) * 1e6; }
        }

        /// <summary>批246/247 (P0-1): 指定成员的实际校正量 (ppm)，供状态行与诊断观测。</summary>
        public double RatioPpmFor(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return RatioPpm;
            double r;
            lock (sync)
            {
                r = ratio + memberTrim[memberId];
                double lo = 1.0 - MaxRatio, hi = 1.0 + MaxRatio;
                if (r < lo) r = lo;
                else if (r > hi) r = hi;
            }
            return (r - 1.0) * 1e6;
        }

        /// <summary>相对基线是否已锁定（自检/探针观测用）。</summary>
        internal bool BaselineLocked { get { lock (sync) return baselineLocked; } }

        /// <summary>批262: 读取指定成员当前差模积分态 (ppm)，供自检验证抗饱和与零和约束。</summary>
        internal double GetMemberIntPpm(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return 0;
            lock (sync) return memberInt[memberId] * 1e6;
        }

        /// <summary>批263: 读取当前生效的差模微调上限 (ppm)，供自检验证分级扩容与平滑回缩。</summary>
        internal double CurrentDiffTrimLimitPpm
        {
            get { lock (sync) return diffTrimLimit * 1e6; }
        }

        /// <summary>批264 (U3): 读取主环共模积分态 (ppm)，供自检验证无静差与抗饱和。</summary>
        internal double CommonIntPpm
        {   get { lock (sync) return commonInt * 1e6; } }

        /// <summary>某成员 holding 状态变化时通知本组。</summary>
        public void NotifyHolding(int memberId, bool isHolding)
        {
            if (memberId < 0 || memberId >= MaxMembers) return;
            lock (sync)
            {
                bool wasHolding = holding[memberId];
                holding[memberId] = isHolding;
                // 批223: 进出 holding 都要清就绪标记 —— 重新 holding 时撤销上一次的 ready,
                // 解除 holding 后不留陈旧标记 (否则下次组内等待会把它误当成"已就绪")。
                holdReadyTick[memberId] = 0;
                // 批263/264: 欠载进入 holding 时对近饱和的差模/共模积分做一次性减半退避，
                // 避免恢复起播后把欠载前顶死的积分立刻拍回输出端诱发连续排空（不改 baseOffset）。
                if (!wasHolding && isHolding)
                {
                    diffClampStreak = 0;
                    diffEmergencyStreak = 0;
                    if (Math.Abs(commonInt) >= MaxCommonInt * 0.8)
                        commonInt *= 0.5;
                    int m = members < 1 ? 1 : (members > MaxMembers ? MaxMembers : members);
                    bool anyNearSat = false;
                    int activeCnt = 0;
                    for (int i = 0; i < m; i++)
                    {
                        if (Volatile.Read(ref active[i]) == 0 || needsRebase[i]) continue;
                        activeCnt++;
                        if (Math.Abs(memberInt[i]) >= MaxDiffTrim * 0.8) anyNearSat = true;
                    }
                    if (anyNearSat && activeCnt >= 2)
                    {
                        double sumInt = 0;
                        for (int i = 0; i < m; i++)
                        {
                            if (Volatile.Read(ref active[i]) == 0 || needsRebase[i]) continue;
                            memberInt[i] *= 0.5;
                            sumInt += memberInt[i];
                        }
                        double meanInt = sumInt / activeCnt;
                        for (int i = 0; i < m; i++)
                        {
                            if (Volatile.Read(ref active[i]) == 0 || needsRebase[i]) continue;
                            double adj = memberInt[i] - meanInt;
                            if (adj < -MaxDiffTrim) adj = -MaxDiffTrim;
                            else if (adj > MaxDiffTrim) adj = MaxDiffTrim;
                            memberInt[i] = adj;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 批223 呈现门: 本路水位已达恢复阈值, 询问是否可解除 holding 进入呈现。
        /// <para>背景 (12-08 实测): 捕获源断流 → 两路缓冲同时探底 → 各自 holding; 恢复时
        /// 先补到 95% 的那一路立即单独淡入 → 瞬时只剩单声道 → 声像偏向先恢复那侧 (方向随机)。
        /// 呈现门让先恢复的路等组内其它活跃成员也 ready, 两路一起淡入, 偏音窗口从数百 ms 压到
        /// 一个音频块以内。</para>
        /// <para>F-01 合规: holding 期间 provider 不消费、head 不动, 本方法只延长先恢复那一路
        /// head 的停留时间; 两路 head 停在同一捕获起点, 一起放行时内容对齐。不调用任何 Discard、
        /// 不改 ratio、不碰健康路缓冲 —— 只延迟先到的, 绝不削健康路。</para>
        /// <para>放行条件: 组内其它活跃成员**要么没在 holding (本来就在正常出声)、要么也已 ready**;
        /// 或本路已等待超过 <see cref="PresentationWaitMs"/> (兜底, 防止一路永久慢把另一路拖死)。</para>
        /// <para>为什么不能简化成 <c>!OtherHolding(memberId)</c>: 两路都 holding 且都 ready 时
        /// OtherHolding 互相为真 → 双方互等 → 只能靠超时同时放行, 等于每次断流恢复都固定静音满上限。
        /// holdReadyTick 区分"holding 但还没补够水"与"holding 且已 ready", 才能"都 ready 就立刻一起放行"。</para>
        /// <para>线程: 由各路音频线程在 StepStarved 里**每帧**调用, 临界区仅数次数组读。</para>
        /// </summary>
        /// <param name="myLevelOk">本路水位是否已达恢复阈值 (false = 撤销就绪标记)。</param>
        public bool CanReleaseHold(int memberId, bool myLevelOk)
        {
            if (memberId < 0 || memberId >= MaxMembers) return myLevelOk;
            // 批255 (P1-3): 仅差模成员不参与呈现门，水位达标即刻放行，也不被别人拖住。
            if (Volatile.Read(ref diffOnly[memberId]) != 0)
            {
                lock (sync) holdReadyTick[memberId] = 0;
                return myLevelOk;
            }
            int now = Environment.TickCount;
            int limit = PresentationWaitMs;
            lock (sync)
            {
                if (!myLevelOk) { holdReadyTick[memberId] = 0; return false; }
                // TickCount 可能恰好为 0 (每约 24.9 天回绕一次), 用 1 占位表示"已就绪"
                if (holdReadyTick[memberId] == 0) holdReadyTick[memberId] = now == 0 ? 1 : now;

                int m = members < 1 ? 1 : members;
                if (m > MaxMembers) m = MaxMembers;
                for (int i = 0; i < m; i++)
                {
                    if (i == memberId || Volatile.Read(ref active[i]) == 0) continue; // 离线不阻塞
                    if (Volatile.Read(ref diffOnly[i]) != 0) continue;                 // 批255 (P1-3): 仅差模成员不阻塞呈现门
                    // 未 holding = 已在正常出声, 不存在单声道窗口 → 视为已就绪 (复核 P0-1)
                    if (!holding[i]) continue;
                    if (holdReadyTick[i] == 0)
                        return unchecked(now - holdReadyTick[memberId]) >= limit;   // 还在补水的同伴 → 等 (或超时)
                }
                return true;
            }
        }

        /// <summary>组内**其他活跃成员**是否有在 holding — 本成员是否应降低联动增益。
        /// 注意查询范围必须限组内: 独立组恒为 false, 拼装拓扑下别的设备欠载不会把本路降 6dB。</summary>
        public bool OtherHolding(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return false;
            // 批255 (P1-3): 仅差模成员不因其它路欠载被联动压低 6dB。
            if (Volatile.Read(ref diffOnly[memberId]) != 0) return false;
            lock (sync)
            {
                int m = members < 1 ? 1 : members;
                for (int i = 0; i < m; i++)
                    if (i != memberId && Volatile.Read(ref active[i]) != 0
                        && Volatile.Read(ref diffOnly[i]) == 0 && holding[i]) return true;
                return false;
            }
        }

        /// <summary>
        /// 组级同步削峰 (F-01): 所有活跃成员丢弃**相同帧数**, 保住同一捕获时间轴的相对关系。
        /// 统一量夹到"最保守成员"的可用余量 —— 只要有一路会被削到 keep 以下, 全组就都不削,
        /// 宁可留给看门狗判重建, 也不能把健康路削空或只削一部分。
        /// 返回统一丢弃帧数 (0 = 未削)。调用方只在 SharedGroupActive 时进来。
        /// </summary>
        public int TrimGroup(int dropFrames, int keepFrames)
        {
            if (dropFrames <= 0) return 0;
            lock (trimSync)
            {
                int m = members < 1 ? 1 : members;
                if (m > MaxMembers) m = MaxMembers;
                var ids = new int[m];
                int cnt = 0;
                for (int i = 0; i < m; i++)
                {
                    if (Volatile.Read(ref active[i]) == 0) continue;
                    // 批255 (P1-3): 仅差模成员不参与组级同步削峰，既不被强行削帧也不挡住强耦合成员的同步削峰
                    if (Volatile.Read(ref diffOnly[i]) != 0) continue;
                    // 成员尚未注册 provider (构造窗口): 宁可整组不削, 也不能只削一部分
                    if (trimTargets[i] == null) return 0;
                    ids[cnt++] = i;
                }
                if (cnt < 2) return 0;

                int d = dropFrames;
                for (int k = 0; k < cnt; k++)
                {
                    int canDrop = trimTargets[ids[k]].BufferedFrames - keepFrames;
                    if (canDrop < d) d = canDrop;
                }
                if (d <= 0)
                {
                    // 批180: 同步削峰被最保守成员的余量挡住 —— 这是"组内水位失衡"(慢路堆积、
                    // 快路偏空)。每帧刷新 trimBlockedLast; 起始时刻仅在阻塞重新出现时置位,
                    // 供看门狗读取连续阻塞时长来提前提示用户。
                    int now = Environment.TickCount;
                    if (trimBlockedLast == 0 || unchecked(now - trimBlockedLast) > BlockedFreshMs)
                        trimBlockedStart = now;
                    trimBlockedLast = now;
                    if (WarnAllowed(ref lastTrimBlockedWarnTick))
                        Report(GroupImbalanceMessage(MsOf(targetSamples)));
                    return 0;
                }
                trimBlockedStart = 0; trimBlockedLast = 0;   // 成功削峰即清除阻塞记录

                // 批197 (P2-1): 第一遍逐成员丢 d, 收集**实际**丢弃量。测量与丢弃之间各成员的
                // 输出线程在并行消费, trim 线程被抢占时实丢会小于 d —— 必须靠第二遍等量化补齐,
                // 只丢一部分就走会让该成员与其它成员的相对时间轴永久错位 (F-01 要防的事)。
                var dropped = new int[cnt];
                for (int k = 0; k < cnt; k++)
                {
                    var hook = BeforeGroupTrimDrop;
                    if (hook != null) hook(ids[k]);
                    dropped[k] = trimTargets[ids[k]].GroupTrim(d);
                }
                return CompensateTrim(ids, dropped, cnt);
            }
        }

        /// <summary>
        /// 批266 (O5): 仅差模成员（如 2.1 低音路）缓冲堆积时的安全跨组同步削峰。
        /// <para>若组内所有活跃成员（含主声道）当前均有富余（高于 <paramref name="keepFrames"/>），
        /// 则全组同步丢弃相同帧数（取最保守成员的可用余量，不超过 <paramref name="dropFrames"/>），
        /// 保住主/低分频区的时间轴对齐；若任一成员余量不足，绝不连累主声道也不置位阻塞诊断，
        /// 直接返回 0 让调用方安全回退单路削峰。</para>
        /// </summary>
        public int TrySyncTrimForDiffOnly(int callerMemberId, int dropFrames, int keepFrames)
        {
            if (dropFrames <= 0 || callerMemberId < 0 || callerMemberId >= MaxMembers) return 0;
            if (Volatile.Read(ref diffOnly[callerMemberId]) == 0) return 0;
            lock (trimSync)
            {
                int m = members < 1 ? 1 : members;
                if (m > MaxMembers) m = MaxMembers;
                var ids = new int[m];
                int cnt = 0;
                for (int i = 0; i < m; i++)
                {
                    if (Volatile.Read(ref active[i]) == 0) continue;
                    if (trimTargets[i] == null) return 0;
                    ids[cnt++] = i;
                }
                if (cnt < 2) return 0;

                int d = dropFrames;
                for (int k = 0; k < cnt; k++)
                {
                    int canDrop = trimTargets[ids[k]].BufferedFrames - keepFrames;
                    if (canDrop < d) d = canDrop;
                }
                if (d <= 0) return 0;

                var dropped = new int[cnt];
                for (int k = 0; k < cnt; k++)
                {
                    var hook = BeforeGroupTrimDrop;
                    if (hook != null) hook(ids[k]);
                    dropped[k] = trimTargets[ids[k]].GroupTrim(d);
                }
                return CompensateTrim(ids, dropped, cnt);
            }
        }

        /// <summary>
        /// 批266 (O5): 仅差模成员因主声道余量不足回退单路削峰后，清零其差模积分并触发基线重捕，
        /// 防止削峰后新水位被旧 <c>baseOffset</c> 误当成差模误差拉偏其它路。
        /// </summary>
        public void NotifySingleTrim(int memberId)
        {
            if (memberId < 0 || memberId >= MaxMembers) return;
            lock (sync)
            {
                memberInt[memberId] = 0;
                memberTrim[memberId] = 0;
                diffClampStreak = 0;
                if (baselineLocked)
                {
                    needsRebase[memberId] = true;
                    rebaseUpdates[memberId] = 0;
                }
                ratioOutFor[memberId] = ratioOut;
            }
        }

        /// <summary>
        /// 批197 (P2-1): 组级削峰第二遍 —— 把各成员实际丢弃量等量化, 强制"丢相同帧数"不变量。
        /// 对丢得少的成员在其缓冲允许范围内补丢差额 (补丢宁可越过 keep: 等量化优先于余量,
        /// 错位不可恢复而余量可以再涨); 缓冲确实空了补不上时保留偏差并打 WARNING 留痕 ——
        /// 静默错位比错位本身更危险。返回等量化后的共同丢弃帧数 (每个成员都至少丢了这么多;
        /// 0 = 全没丢成)。只在持有 trimSync 时调用 (直接由 selftest 调用时单线程即可)。
        /// </summary>
        /// <summary>
        /// 方案B (批216): 共享组内**单路重建**后的组级对齐补偿 —— 纯计算, 不碰任何缓冲, 便于自检。
        /// <para>背景: F-02 原本禁止共享组单路重建, 理由是"新路预缓冲含 PrePullGuardMs、健康旧路已在
        /// 低水位稳态, 两路共享同一 ratio → 水位差没有独立控制量能消除"。实测 (2026-12-07) 证明这个
        /// 理由只对"不补偿"成立: 重建后新路水位 = 填充目标 (目标+PrePullGuardMs), 而健康路在 ≈目标,
        /// 差值是可算的常量, **一次性的对齐削帧就能消掉**, 不需要独立控制量。</para>
        /// <para>方向只有一种: **只削刚重建的那一路**, 绝不碰健康路 —— F-01 禁止的是"只动一路导致
        /// 相对时间轴永久错位", 而这里削的正是错位本身 (把新路拉回到与健康路同一条捕获时间轴)。</para>
        /// <para>参数: <paramref name="mineFrames"/> = 刚重建那一路的当前帧数;
        /// <paramref name="othersMinFrames"/> = 组内其它**活跃**成员的最低帧数 (0/负 = 没有可参考的成员);
        /// <paramref name="floorFrames"/> = 安全下限, 不把刚起播的这一路削到可能欠载。</para>
        /// <para>返回应丢弃的帧数 (0 = 不削)。</para>
        /// </summary>
        /// <summary>
        /// 批242: 起播一次性帧级齐步 —— 纯计算，不碰任何缓冲，便于自检。
        /// <para>背景 (12-07 实测 §3.3): <c>AudioEngine</c> 顺序调用各路 <c>WasapiOut.Play()</c>，
        /// 各端点首包拉取时机不同，会在启动瞬间固化 2~9ms 的静态水位差（该差值不在校准读数里，
        /// 共享时钟组也无法靠公共 ratio 消除）。在起播稳定后对水位偏高的路做一次等量齐步削帧，
        /// 可把起播随机错位压到 1ms 以内。</para>
        /// <para>返回每路应丢弃的帧数 (0 = 不削)。只对超过 <paramref name="minTriggerFrames"/> 的偏高路削帧，
        /// 且严格受 <paramref name="floorFrames"/> 安全下限保护。</para>
        /// </summary>
        public static int[] ComputeStartupAlignDrops(int[] bufferedFrames, int floorFrames, int minTriggerFrames)
        {
            if (bufferedFrames == null || bufferedFrames.Length == 0) return new int[0];
            var drops = new int[bufferedFrames.Length];
            int minFrames = int.MaxValue;
            int valid = 0;
            for (int i = 0; i < bufferedFrames.Length; i++)
            {
                if (bufferedFrames[i] > 0)
                {
                    valid++;
                    if (bufferedFrames[i] < minFrames) minFrames = bufferedFrames[i];
                }
            }
            if (valid < 2 || minFrames == int.MaxValue) return drops;

            int trigger = minTriggerFrames < 1 ? 1 : minTriggerFrames;
            for (int i = 0; i < bufferedFrames.Length; i++)
            {
                int mine = bufferedFrames[i];
                if (mine <= 0) continue;
                if (mine - minFrames < trigger) continue;
                drops[i] = ComputeRebuildAlignDrop(mine, minFrames, floorFrames);
            }
            return drops;
        }

        /// <summary>
        /// 批247 (P0-2): 基于延迟归一化源捕获帧序号的单路重建对齐计算。
        /// <para><paramref name="mineNormHead"/> 落后于组内健康成员 <paramref name="othersMaxNormHead"/>
        /// 时，返回应从刚重建路丢弃的帧数（严格受 <paramref name="floorFrames"/> 安全下限保护）。
        /// 当延迟线均已攒满时等价于 <see cref="ComputeRebuildAlignDrop"/>，但延迟线未满或异构延迟时更精确。</para>
        /// </summary>
        public static int ComputeFrameSeqRebuildDrop(long mineNormHead, long othersMaxNormHead,
            int mineBufferedFrames, int floorFrames)
        {
            if (mineBufferedFrames <= 0) return 0;
            long lag = othersMaxNormHead - mineNormHead;
            if (lag <= 0) return 0;
            int drop = lag > int.MaxValue ? int.MaxValue : (int)lag;
            if (floorFrames > 0 && mineBufferedFrames - drop < floorFrames)
            {
                drop = mineBufferedFrames - floorFrames;
                if (drop <= 0) return 0;
            }
            return drop;
        }

        public static int ComputeRebuildAlignDrop(int mineFrames, int othersMinFrames, int floorFrames)
        {
            // 没有可参考的成员 (其它路都停用/挂起) → 无从对齐, 宁可留着偏差也不能瞎削。
            if (othersMinFrames <= 0) return 0;
            if (mineFrames <= 0) return 0;
            int drop = mineFrames - othersMinFrames;
            if (drop <= 0) return 0;                 // 新路本来就比健康路低 → 只能等它自己涨, 不削
            if (floorFrames > 0 && mineFrames - drop < floorFrames)
            {
                drop = mineFrames - floorFrames;     // 夹到安全下限, 残留偏差由调用方记日志
                if (drop <= 0) return 0;
            }
            return drop;
        }

        internal int CompensateTrim(int[] ids, int[] dropped, int cnt)
        {
            if (ids == null || dropped == null || cnt <= 0) return 0;
            for (int pass = 0; pass < 2; pass++)
            {
                int maxD = 0;
                for (int k = 0; k < cnt; k++) if (dropped[k] > maxD) maxD = dropped[k];
                if (maxD <= 0) return 0;   // 谁都没丢成 = 没有错位, 不必告警
                bool progressed = false;
                for (int k = 0; k < cnt; k++)
                {
                    if (dropped[k] >= maxD) continue;
                    var hook = BeforeGroupTrimDrop;
                    if (hook != null) hook(ids[k]);
                    int more = trimTargets[ids[k]].GroupTrim(maxD - dropped[k]);
                    if (more > 0) { dropped[k] += more; progressed = true; }
                }
                if (!progressed) break;
            }
            int minD = int.MaxValue, maxD2 = 0;
            for (int k = 0; k < cnt; k++)
            {
                if (dropped[k] < minD) minD = dropped[k];
                if (dropped[k] > maxD2) maxD2 = dropped[k];
            }
            if (minD == int.MaxValue) return 0;
            if (minD != maxD2 && WarnAllowed(ref lastTrimSkewWarnTick))
                Report(TrimSkewMessage(MsOf(maxD2 - minD)));
            return minD;
        }

        /// <summary>
        /// 批197: 同步削峰未能完全等量 (成员间丢弃帧数不同 → 相对时间轴已错位) 的留痕文案。
        /// "错了多少报多少" —— 前缀 [警告] 保持分级与去重键不变。
        /// </summary>
        internal static string TrimSkewMessage(int skewMs)
        {
            return "[警告] 共享组同步削峰未能完全等量: 成员间丢弃量相差 " + skewMs +
                "ms, 声道相对时间轴可能已错位 (声像会偏)；建议停止后重新开始分流；" +
                "该现象多出现于系统繁忙或设备消费不均时, 频繁出现请调高「延迟」档位";
        }

        bool WarnAllowed(ref int lastTick)
        {
            int now = Environment.TickCount;
            if (lastTick != 0 && unchecked(now - lastTick) < WarnIntervalMs) return false;
            lastTick = now;
            return true;
        }

        /// <summary>
        /// 组级同步削峰被"最保守成员余量不足"阻塞的连续毫秒数 (0 = 当前未阻塞)。
        /// 供看门狗读取以提前提示用户调高延迟档; 只作提示用, 不用于提前判死/重建。
        /// 超过 BlockedFreshMs 没有新的阻塞请求即视为已消退 (水位回落后 TrimOverfill 不再调
        /// TrimGroup, 没有这条时效检查起始时刻会卡住, 造成恢复后仍误报)。
        /// </summary>
        public int TrimBlockedMs
        {
            get
            {
                int last = trimBlockedLast;
                if (last == 0) return 0;
                int sinceLast = unchecked(Environment.TickCount - last);
                if (sinceLast < 0 || sinceLast > BlockedFreshMs) return 0;
                int span = unchecked(Environment.TickCount - trimBlockedStart);
                // 阻塞中至少返回 1ms: 刚被拒的同一时刻 span=0, 返回 0 会让调用方分不清
                // "从未阻塞" 与 "刚开始阻塞" (看门狗据此判断信号是否激活)。
                return span < 0 ? 0 : (span == 0 ? 1 : span);
            }
        }

        /// <summary>
        /// 批183: 组级削峰被拒的告警与"缓冲水位偏低"是同一个根因(设备消费速率跟不上捕获速率),
        /// 必须给出同样的可操作建议。复用 DriftCorrectingProvider 的分档文案, 避免两处口径漂移。
        /// 前缀 "[警告] 共享组水位失衡:" 不变, 不影响分级与去重。
        /// </summary>
        internal static string GroupImbalanceMessage(int targetMs)
        {
            return "[警告] 共享组水位失衡: 有成员缓冲堆积需要削峰, 但其它成员余量不足无法同步丢弃 —— "
                + "该设备消费速率可能持续低于捕获速率；改善建议：" + DriftCorrectingProvider.LowWaterAdvice(targetMs)
                + "；偶发一次可忽略，反复出现或伴随欠载再处理";
        }

        void Report(string msg) { try { if (log != null) log(msg); } catch { } }

        int MsOf(double frames) { return sampleRate > 0 ? (int)(frames * 1000 / sampleRate) : 0; }

        static string PpmOf(double r) { return ((r - 1.0) * 1e6).ToString("+0;-0;0") + "ppm"; }
    }
}
