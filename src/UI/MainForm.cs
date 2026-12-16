using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using NAudio.Wave;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using StereoSplitter.Devices;
using StereoSplitter.Model;

namespace StereoSplitter
{
    partial class MainForm : Form
    {
        RoundedCombo cmbDefault, cmbSpec;
        NoWheelNumeric nudWaterInterval;
        RoundNumericShell nudWaterShell;    // 圆角外壳 (与卡片延迟框同一套)
        // 输出卡片: 每张卡片 = 一台设备 (声道 + 延迟 + 主音量 + 静音; 多声道时另有每行声道与音量)
        readonly List<OutputCardModel> models = new List<OutputCardModel>();   // UI/持久化的权威模型
        readonly List<OutputCardControl> cards = new List<OutputCardControl>();// 控件, 与 models 一一对应
        readonly List<OutputLane> lanes = new List<OutputLane>();              // 内核输入, 由 models 扁平化得到
        bool normalizing;        // 合并/行数校正期间屏蔽卡片事件重入
        BufferedFlowPanel cardHost;
        CardScrollShell cardShell;   // 卡片区壳: 原生竖条裁掉, 右侧留白带自绘细条 (与日志壳同一套)
        FlowLayoutPanel flwSpecChannels;
        RunNoteLabel lblRunState;   // 规格行的运行状态字 (启动中…/运行中/正在停止…/启动失败), 空闲态隐藏;
                                    // 超宽时占满空地滚动 (见 RunNoteLabel)
        bool fittingWidths;      // FitCardWidths 重入保护
        bool syncDictWarned;     // SyncSettingsDict 控件读取失败只提示一次
        int gridLogCols = -1;    // 上次记过日志的列数 (只在列数变化时打, 拖动窗口不刷屏)
        // 上次真正摆过的栅格参数: 完全一致时跳过重排 (缩放窗口时每帧都会被叫到好几次)
        int lastCardCols = -1, lastCardW = -1, lastRightGap = -1, lastCardCount = -1, lastCardPadLeft = -1;
        Size lastLogPanelSize = Size.Empty;   // 日志面板上次的尺寸 (没变就不重摆日志框)
        int lastVolPanelW = -1;              // 音量行上次的面板宽度
        Size lastTopPanelSize = Size.Empty;   // 顶部三行 + 卡片区上次的面板尺寸 (宽或高变都要重排)
        int lastLogHeaderW = -1;             // 日志标题行上次的面板宽度
        int lastSplitH = -1;                 // 分隔容器上次的高度 (判断"窗口在变矮")
        static readonly int[][] LatencyProfiles = new int[][] {
            new int[] { 100, 50 },
            new int[] { 50, 30 },
            new int[] { 25, 20 },
            new int[] { 15, 10 },
            new int[] { 5, 5 },
        };
        /// <summary>档位说明: 只进悬浮提示, 不再塞进选项文字 (选项只留"名字(预估xxms)")。</summary>
        internal static readonly string[] LatencyProfileDesc = {
            "标准：捕获与输出缓冲取平衡值，稳态余量最大。\n适合大多数设备。",
            "低：缓冲比标准更浅，延迟略低。\n设备抖动时可能偶发不稳。",
            "极低：缓冲很浅，延迟更低。\n设备抖动时容易断音。",
            "超低：缓冲极浅，延迟很低。\n对设备抖动敏感，容易断音。",
            "极限：缓冲压到最低，延迟最小。\n频繁断音，只适合链路稳定的场景。",
        };
        System.Windows.Forms.Timer waterTimer;
        System.Windows.Forms.Timer saveDebounce;
        System.Windows.Forms.Timer watchTimer;   // 看门狗: 2 秒一看输出线程活性
        System.Windows.Forms.Timer delayHotTimer; // 延迟热改的合并窗口 (数字框逐位输入只跳一次)
        System.Windows.Forms.Timer powerTimer;   // 唤醒后延迟重建 (端点恢复要几百毫秒)
        System.Windows.Forms.Timer refreshKickTimer;   // 刷新: 等图标转完一圈再开始同步枚举
        System.Windows.Forms.Timer runNoteTimer;       // 运行期事件插播状态字的保留时长 (到点回"运行中")
        System.Windows.Forms.Timer runWaterTimer;      // 批156f: 运行中状态字交替 (水位数值/判定词)
        System.Windows.Forms.Timer repaintKickTimer;   // 批157: 快速缩放/显隐后的整窗补刷 debounce
        int waterShowPhase;                            // 两拍相位: 0=数值 1=判定词 (无水位读数时显示「运行中」)
        List<long> lastWaterUnder;                     // 批156i: 上一拍各路欠载累计计数 (判定用增量)
        /// <summary>
        /// 点击「刷新」到真正开始枚举的间隔 (ms) = 转一圈 + 40ms。
        /// <para><b>必须等一整圈转完</b>: 枚举实测要 0.5~1s 且是同步的, 期间消息泵停摆 ——
        /// 和动画并行的话, 图标会卡在半路, 恢复时那几帧已判超时直接归位, 用户只看到"闪一下"。
        /// 等它转完再枚举, 一圈就是完整、可预期的一圈。</para>
        /// </summary>
        const int RefreshKickMs = GearButton.SpinOnceMs + 40;

        /// <summary>
        /// 批237: 日志标题行右侧组件 (水位壳/徽章/清除日志按钮) 的固定高度, 设计像素 (96 DPI)。
        /// 批237 曾按用户要求缩到 2/3 → 17 (26×2/3)。批238 用户觉得太小、要求放大到现在的
        /// 1.5 倍 → 17×1.5≈26, 回到原尺寸 26。
        /// 这是设计值、不带 Dpi.S —— 由 ScaleForm 在 OnLoad 统一放大一次, 避免 125% 冷启动
        /// 构造期换算一次 + Scale 再乘一次的双重缩放 (旧实现 40 vs 切换路径 32)。
        /// </summary>
        const int LogHeaderControlHeightDesign = 26;
        VolumeSlider volMaster, volGain;
        Label lblVolMaster, lblVolGain;
        // 顶部固定行需要用到的控件 (自适应重排时要改它们的坐标/宽度)
        Label lblLogTitle;
        StartButton btnStart;        // 自绘圆角 + 四态配色 + 动效 (换色渐变 / 过渡态转环 / 运行中呼吸光环)
        GearButton btnRefresh;       // 刷新设备 (圆环箭头图标): 运行中置灰, 链路级; 独立控件 (与下拉不再合成一组)
        RoundButton btnAddOutput;    // 「添加设备」文字按钮; 运行中置灰: 加卡片 = 加设备/改声道形状, 链路级
        Button btnClearLog;

        // ---- 批156: 「日志」右侧筛选徽章 + 行缓存 ----
        // 缓存是筛选与计数的数据源: RichTextBox 无法按类型删行, 筛选 = 清空重填。
        // 三枚徽章装进同一个圆角壳 (用户要求「用一个框」), 段本身不画框。
        LogBadgeShell badgeShell;
        LogBadgeButton btnFilterError, btnFilterWarning, btnFilterHint;
        LogTextBox.LogKind? activeFilter;   // null = 不筛选 (显示全部)
        int cntError, cntWarning, cntHint;  // 与缓存内容同步 (缓存丢最旧行时同步减)
        const int LogCacheMax = 2000;       // 行缓存上限: 重填有界, 也防缓存本身无限涨
        readonly System.Collections.Generic.List<LogCacheEntry> logLines =
            new System.Collections.Generic.List<LogCacheEntry>();

        class LogCacheEntry { public string Text; public LogTextBox.LogKind Kind; }

        // ---- 设置页的入口与选项 ----
        // 这几个控件由主界面创建 (事件绑定 / ApplyUiLock / LoadSettings 读写全在这里), 但**不放进
        // 主面板**, 而是打开"更多"弹层时交给 SettingsFlyout 摆进去、关闭时搬回来 (见 SettingsFlyout)。
        // 声明成 internal 是为了让设置页能直接拿到它们, 不必再维护一份"控件清单"。
        internal Button btnCalibrate;      // 运行中可用: 校准期间临时静音分流, 不拆链路
        internal Label lblLatency;
        internal RoundedCombo cmbLatency;
        internal CheckBox chkMinimizeToTray;
        internal CheckBox chkDrift;
        internal CheckBox chkMuteCapture;
        // R-10: 三个滚轮/焦点路由器。原先直接 AddMessageFilter(new Xxx()) 丢弃引用,
        // 于是关窗时无从 Remove —— 过滤器链是进程级静态表, 会一直留着指向本窗体的委托。
        // 单实例进程退出即回收, 但"隐藏到托盘再真正退出"不该靠这个假设。
        readonly System.Collections.Generic.List<IMessageFilter> msgFilters =
            new System.Collections.Generic.List<IMessageFilter>();
        GearButton btnSettings;            // 标题栏里的齿轮 (在最小化左边)
        GearButton btnLog;                 // 标题栏里的日志面板开关 (在更多按钮左边, 双状态图标)
        GearButton btnTray;                // 标题栏里的收进托盘按钮 (在日志按钮左边, 批101)
        SeamThumbOverlay seamThumb;        // 分隔条中央把手条覆盖层 (批93: 突出于细缝线, 宽 15% 缝带)
        /// <summary>日志面板上次"非收起"的分隔距离 (拖到最下自动收起前记录, 恢复时用)。0 = 没记过。</summary>
        int lastLogDist;
        /// <summary>最近一次"像样" (>=40 设计像素) 的日志面板高度 (物理 px, OnSplitterMoved 记录)。</summary>
        int _lastP2H;
        /// <summary>收起时定格的日志面板高度 (物理 px): 恢复时窗口按它长出日志区。0 = 没记过。</summary>
        int _logRestoreH;
        /// <summary>
        /// 程序化恢复日志面板期间为 true: 抑制 <see cref="OnSplitterMoved"/> 里
        /// "Panel2.Height&lt;=0 → 自动收起" 的守卫。收起态下分隔距离被钳到容器高度,
        /// 展开面板的一瞬间布局仍按旧距离算出 Panel2.Height=0 —— 没有抑制会被误判成
        /// "拖到最底"当场重新收起 (表现: 拖到底收起后首次点日志按钮不展开, 状态与
        /// 图标错位一拍, 探针 LOG-CLICK 暴露)。BeginInvoke 延迟清零, 覆盖排队中的布局回调。
        /// </summary>
        bool _logToggling;
        // 自绘标题栏的三个窗口键。系统标题栏已收掉 (见构造函数), 这三个是它唯一的替代品。
        CaptionButton btnMin, btnMax, btnClose;
        Icon titleBarIcon;                 // 标题栏左侧的小图标 (16px), 由窗体图标缩放而来
        /// <summary>标题栏高度 (设计像素)。实际高度用 <c>Padding.Top</c> —— 它已被 ScaleForm 缩放。</summary>
        const int TitleBarDesignHeight = 32;
        SettingsFlyout settingsFlyout;     // 打开中的"更多"弹层 (null = 未打开)
        /// <summary>批184: 「点外部」消息过滤器读取当前浮层 (快照后交给 DismissFlyouts)。</summary>
        internal SettingsFlyout ActiveFlyout { get { return settingsFlyout; } }
        ToolTip tipTop;                    // 顶部控件提示 (需要随状态刷新设置按钮的文案)
        /// <summary>
        /// 规格行标注的提示文案 (批154/156d)。**显示什么就说明什么** (用户要求): 逐条讲
        /// 画面上实际画的东西 —— 声道名、蓝/灰颜色、右上角数字, 以及运行中被状态字替换。
        /// </summary>
        internal const string SpecBadgeTipText =
            "声道标注：显示当前声道规格下的每个逻辑声道（左/右/…）。\n" +
            "蓝色 = 已有输出卡片接到它，右上角的数字 = 接到它的输出路数；灰色 = 还没有输出接到。\n" +
            "分流运行中这一行会被运行状态字暂时替换，停止后原样回来。";

        /// <summary>
        /// 运行状态字的提示文案 (批154/156l)。轮番 (逐设备水位数值 ↔ 逐设备判定词) 每
        /// 5 秒一跳, **不受「水位 N 秒」间隔影响** (间隔只管往日志写水位行, 日志里的
        /// 周期水位行也不再插播到这里); 「运行中」只在读不到水位 (无输出设备) 或状态
        /// 变化 (启动/停止/事件插播) 时出现。判定词的判据指路到「水位 N 秒」的提示框。
        /// </summary>
        internal const string RunStateTipText =
            "运行状态字：运行中每 5 秒在 逐设备水位数值（如 水位 [1] 79/80ms [0] 80/80ms）与 逐设备判定词（如 [1] 健康(99%)）之间交替显示，不受「水位 N 秒」间隔影响。\n" +
            "判定基于 2.1 秒低通后的平滑水位，不是实时值（滞后约 2 秒）；判定词档口与 % 对齐：" +
            "< 60% 偏低 / 60%–140% 健康 / > 140% 堆积；欠载 = 距上次读数有新增欠载（欠载计数是累计值，只看增量）。\n" +
            "「运行中」只在读不到水位（无输出设备）或状态变化（启动/停止/事件插播）时显示；日志里的水位行与此互不相连，也不再插播到这里。";
        Infrastructure.SessionLog sessionLog;
        SplitContainer splitContainer;
        LogTextBox txtLog;               // 日志正文 (原生控件, 圆角框与自绘滚动条由外壳画)
        RoundLogShell logShell;          // 日志圆角壳: 圆角边框 + 右侧自绘无边框滚动条
        SpeakerButton btnMuteMaster;   // 主音量行的喇叭: 点一下 = 主静音 (原「静音」勾选框)
        NotifyIcon trayIcon;
        EventWaitHandle activateEvent;
        volatile bool exiting = false; // 后台启动线程读 → 需 volatile
        // 后台启动状态 (引擎 Start 含预缓冲等待, 移出UI线程防卡顿)
        volatile bool startAbort = false;
        // 启动完成信号: 替代关闭流程里的 Sleep(20)×100 忙等 (Set = 已结束/空闲)
        readonly ManualResetEventSlim startFinished = new ManualResetEventSlim(true);
        // F-03: 每代链路一个编号, 换引擎/拆引擎时递增。所有后台回调必须先比对编号再改 UI 状态,
        // 否则上一代迟到的单路重建结果会清掉新一代同下标的 sinkRestarting 标记。
        // 读写都走 Interlocked / Volatile, 故意不加 volatile 以免 Interlocked 触发 CS0420 警告。
        int engineGeneration;
        // 在途单路重建任务的完成信号 (Set = 没有在途任务); 关窗时等它们退出。
        readonly ManualResetEventSlim sinkRestartFinished = new ManualResetEventSlim(true);
        int sinkRestartInFlight;
        bool trayTipShown = false;
        bool loadingSettings = true;
        // ini 写盘失败告警限流: 拖动滑条会连续触发 FlushSettings, 不限流会刷屏
        int lastSaveWarnTick;
        float pendingGain = 1.0f;
        int driftMode = 1;      // 1=自适应 0=关闭 2=固定比例
        int fixedPpm = 600;
        CrossoverSettings crossover = CrossoverSettings.Default;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool BringWindowToTop(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SetFocus(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct SCROLLINFO
        {
            public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hWnd, int nBar, ref SCROLLINFO si);
        const int SB_VERT = 1;
        const int SIF_RANGE = 0x1, SIF_PAGE = 0x2, SIF_POS = 0x4;

        /// <summary>日志框现在是不是贴在最后一行 (用户没往上翻看历史)。</summary>
        bool LogAtBottom()
        {
            if (txtLog == null || !txtLog.IsHandleCreated) return true;
            var si = new SCROLLINFO();
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = SIF_RANGE | SIF_PAGE | SIF_POS;
            if (!GetScrollInfo(txtLog.Handle, SB_VERT, ref si)) return true;
            return si.nPos + si.nPage >= si.nMax;
        }

        const int SW_RESTORE = 9;

        // R-07: 状态与迁移表移到 src/Model/AppState.cs (StereoSplitter.Model) —— 状态机是纯逻辑,
        // 必须能被 --selftest 穷举; 放在 MainForm 的嵌套类型里, Infrastructure 层的自检够不到。
        AppState state = AppState.Ready;

        volatile bool volSyncing = false;
        bool loadingDevices = false;
        // 默认输出按“本轮是否真的由本程序改过”取得恢复责任; 未启动/未切换不得恢复。
        readonly DefaultOutputCoordinator defaultOutputCoordinator = new DefaultOutputCoordinator();
        // 系统默认输出监听: 切走→解绑还原, 切回→自动重绑
        DefaultChangeWatcher defaultWatcher;
        string expectCaptureId = null;
        // 运行期间生效的设备ID (拔出识别用: 默认输出切走时 bindings 会解绑但引擎仍在跑, 不能用 bindings 判断)
        // runSinkIds = 本次运行实际打开的全部输出端点 (N 路)
        string runCaptureId;
        readonly List<string> runSinkIds = new List<string>();
        // 本次运行实际下发给内核的路由模型 (热更新前比对用)
        RoutingModel runModel;
        // 已警告过的断开设备 (设备状态事件可能连发, 同一设备只警告一次)
        HashSet<string> warnedLostIds = new HashSet<string>();
        // 启动前 UI 快照 (主音量绑定会回读设备真值覆盖控件, 启动失败时恢复权威值)
        // 卡片音量不走端点回读 (端点由"独占设备"的那张卡负责, 写端点时 UI 本就是权威源), 故无需快照
        int snapM;
        bool snapMm, snapMc;
        bool hasSnap = false;

        // 设备目录: 内部实例仅供展示, 不参与端点操作 (见 DeviceCatalog 注释)
        DeviceCatalog catalog;
        // 捕获源端点 + 各输出设备端点: 各自持有独立 MMDevice, 可安全释放
        ChannelBindingSet bindings;
        // 端点音量不可用的设备 (端点没有音量接口/被独占): 这些设备的卡片退回混音增益
        readonly HashSet<string> noEndpointVolumeDevices = new HashSet<string>();

        // R-05: 端点声道数缓存。读一次要激活音频客户端 (COM, USB/蓝牙端点 10~100ms),
        // 而卡片事件会走"NormalizeModels → EnsureSlots → 每张多声道卡一次"。
        // 只缓存成功值 (>0); 失效点见 EndpointChannels 的注释。
        const int ChannelCacheMs = 30000;
        readonly Dictionary<string, int> chanCache = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, int> chanCacheTick = new Dictionary<string, int>(StringComparer.Ordinal);

        static readonly IReadOnlyList<EndpointInfo> NoDevices = new List<EndpointInfo>();
        IReadOnlyList<EndpointInfo> Devices
        {
            // catalog 在 MainForm_Load 才建, 而 LoadSettings(含输出卡片)在构造期就要读
            get { return catalog == null ? NoDevices : catalog.Endpoints; }
        }

        AudioEngine engine;
        bool running = false;

        // ---- 长期运行看门狗状态 ----
        // 输出线程停摆判定: RenderedSamples 连续 10 秒不涨 → WasapiOut 已不再拉数据。
        // N 路: 下标 = 引擎 sink 下标, 路数变了按需扩容 (旧引擎事件不会写这里, 见 ReferenceEquals 校验)。
        const int WatchdogFreezeMs = 10000;
        long[] watchRendered = new long[0];
        int[] watchRenderedTick = new int[0];
        // 水位失衡判定 v2: 设备消费速率异常 (休眠抖动/驱动重置/端点僵死) 时 RenderedSamples
        // 仍在增长 (数据只是堆积), 停摆检测抓不到, 只有水位与校正暴露问题。三条判据:
        // ① 趋势: 校正触顶(|ppm|>9900) 持续 5 秒且水位比窗口起点净涨 ≥10ms —— 消费过慢的
        //    典型曲线。起播预缓冲放水阶段校正同样触顶, 但水位在下降 → 不会误触发。
        // ② 兜底: 调节水位超过目标水位 2.5 倍持续 10 秒 (正常 ≤1.3 倍), 不要求触顶。
        // ③ 削峰频发: provider 削峰 ≥8 次且每次间隔都在 60 秒内 —— 缓冲被反复顶到目标 2 倍。
        // 为什么要有 ③: USB/驱动的一次瞬间卡顿会把缓冲顶高 100~200ms, 而 ±1% 的校正
        // 每秒只能排 10ms, 5 秒内注定排不完。以前这种情况直接判"链路中断"→ 重建整条链路,
        // 两路一起静音约 1 秒, 用户听到的就是"总是突然没声"。现在 provider 先丢旧数据自愈,
        // 看门狗只在"自愈也压不住"时才动手。实测抖动多在 6~8 秒内自愈, 所以门限取 8 次
        // (持续不对时约 1.2 秒削一次 ≈ 10 秒), 只比自愈窗口多留一点余量。
        const int WatchdogImbalanceMs = 10000;  // 判据② 持续时长
        const int WatchdogTrendMs = 5000;       // 判据① 触顶持续时长
        const int ImbalanceGrowMs = 10;         // 判据① 窗口内最小净涨幅
        const int ClampDetectPpm = 9900;        // 触顶判定线 (随 ClockGroup.MaxRatio ±1% 联动, 留 1% 裕量)
        const int ImbalanceThresholdMs = 200;   // 判据② 水位兜底线 (下限; 实际按目标水位的 2.5 倍放宽)
        // 判据③: provider 自己削峰 (丢旧数据压回目标) 属于可自愈的瞬态 —— 单次不算故障。
        // 但 60 秒内反复削峰, 说明设备消费速率真的不够, 这时才值得拆链路重建。
        const int TrimBurstLimit = 8;           // 削峰次数上限 (持续不对时约 10 秒触达)
        const int TrimWindowMs = 60000;         // F-37: 判据③ 的真实滚动窗口跨度
        const int TrimGraceMs = 15000;          // 削峰后这段时间内不用"触顶+净涨"判死
        // 批180: 共享组同步削峰被"余量不足"阻塞的持续时长阈值。共享时钟组里一路消费偏慢
        // (USB 声卡常见)、一路正常/偏快时, 慢路要削峰、快路无余量 → 同步削峰做不了。
        // 连续阻塞超过 8 秒即提前**提示用户调高延迟档**(治本), 不提前判死 —— 消费慢是
        // 设备物理瓶颈, 提前重建只会把无效循环缩短得更频繁。判死仍走判据②。
        const int TrimBlockedHintMs = 8000;
        long[] watchTrims = new long[0];        // 判据③ 上次看到的削峰计数 (-1 = 未对齐)
        int[] watchTrimBurst = new int[0];      // 当前 60 秒窗口内削峰次数
        // F-37: 这是"窗口起点"而非"上次削峰时刻" —— 只有从起点算起超过 60 秒才滚动重置,
        // 否则 8 次分布在数分钟(相邻间隔都 <60s)也会被误判成"60 秒内 8 次"。
        int[] watchTrimLastTick = new int[0];   // 当前削峰窗口起点 (0 = 未开始)
        int[] watchImbalanceTick = new int[0];  // 判据① 首次触顶时刻
        int[] watchImbalanceReg = new int[0];   // 判据① 首次触顶时的水位
        int[] watchImbFloorTick = new int[0];   // 判据② 越线起始时刻

        /// <summary>
        /// F-37: 削峰滚动窗口判定 (纯函数, 供自检)。返回本次削峰后窗口内次数是否达到触发阈值。
        /// <paramref name="windowStart"/> 是窗口起点(0=未开始), 超时才整窗重置 —— 与"距上次削峰"
        /// 不同, 后者会让相隔数分钟但每次间隔都&lt;60s 的 8 次削峰误触发。unchecked 支持 TickCount 回绕。
        /// </summary>
        internal static bool BurstWindowTick(int now, ref int windowStart, ref int burst)
        {
            if (windowStart == 0 || unchecked(now - windowStart) > TrimWindowMs)
            {
                burst = 0;
                windowStart = now;   // 新窗口从本次削峰开始
            }
            burst++;
            return burst >= TrimBurstLimit;
        }
        int lastSinkProbeTick;                  // 输出端点存活探测 (30 秒一次)
        bool sinkProbeWarned;                   // 探测本身失败只提示一次 (R-13)
        bool captureIdleLogged;      // "捕获源无数据"只提示一次
        int captureIdleSince;
        int lastCaptureCheckTick;    // 空闲期确认捕获设备是否还在 (1 分钟一次)
        int runSinceTick;            // 本次运行起点, 连续健康 5 分钟后清零重建计数
        // 批180: "消费速率持续低于捕获速率"的用户建议只提示一次 (每次运行期)。
        // 这是 USB/蓝牙声卡在低延迟档下的物理瓶颈, 反复弹只会刷屏; 提示后由用户决定是否调档。
        bool slowSinkHintLogged;
        // 自动重建: 设备真的没了时不能无限重启
        const int MaxAutoRestart = 3;
        int autoRestartCount;
        bool restarting;             // 重建进行中

        // 系统空闲待机抑制: 分流运行期间阻止 Modern Standby 挂起 USB 音频端点 (见 SetAppState)
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern uint SetThreadExecutionState(uint esFlags);
        const uint ES_CONTINUOUS = 0x80000000;
        const uint ES_SYSTEM_REQUIRED = 0x00000001;

        // 设备回归自动续播: 因端点消失放弃重建后, 每 5 秒探测一次, 设备全部回归即自动重新开始
        // (2026-11-18: 小米音箱 USB 链路瞬断 ~10 秒自行回归, 旧逻辑直接放弃要人工手点)
        System.Windows.Forms.Timer deviceReturnTimer;
        string returnCaptureId;
        System.Collections.Generic.List<string> returnSinkIds;

        // 单路端点掉线重试: 只等这一路回归 (其它路继续出声), 5 秒试一次
        System.Windows.Forms.Timer sinkRetryTimer;

        public MainForm()
        {
            Text = "音频分流";
            // 图标: 取 exe 内嵌的 app.ico (标题栏/任务栏/托盘共用同一个)
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // —— 自绘标题栏 ——
            // 系统标题栏是一条与内容区分色的横带 (深色主题下甚至是对比极强的黑条), 与下面浅灰的
            // 面板分成两截。用户要"融为一体": 于是把边框收掉、客户区盖满整窗, 标题栏自己画 ——
            // 底色与内容区同一支 SystemColors.Control, 不画分隔线, 看上去就是内容区往上多留了
            // 一条 32px 的顶边。
            // 窗口本身仍可拖动、可缩放、可最大化: 拖动与边缘缩放由 WndProc 的 WM_NCHITTEST 手工给出
            // (HTCAPTION / HTLEFT…), 最大化交给系统的 WindowState (窗口带了 WS_MAXIMIZEBOX)。
            FormBorderStyle = FormBorderStyle.None;
            // 用**设计像素**写, ScaleForm 的 Scale() 会再乘一次因子 —— 这里若也走 Dpi.S 会双倍。
            // 之后一律读 Padding.Top 当标题栏高度。
            Padding = new Padding(0, TitleBarDesignHeight, 0, 0);
            // 窗口尺寸变化时重画标题栏 (否则拉宽后标题栏右侧留一条旧底色)
            SetStyle(ControlStyles.ResizeRedraw, true);

            // 窗体本身双缓冲: 缩放/拖动分隔条时背景不会先刷成白的再画控件 (整窗闪一下的来源)
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            DoubleBuffered = true;
            // DPI 适配: 设计基准 96 DPI。先关掉 WinForms 的自动缩放 (纯代码构建的窗体没有
            // AutoScaleDimensions 的"设计值"可依据, 实测它把两边的尺寸标注拉平后就不再缩放),
            // 改由 OnLoad 里显式 Scale(因子) 一次性放大构造期摆好的全部控件与字体。
            // 运行时重排 (LayoutXxx)、动态创建的卡片、自绘的线宽/圆角另由 Dpi.S() 换算。
            AutoScaleMode = AutoScaleMode.None;
            // 初始窗口尺寸; 不设 MinimumSize/MaximumSize, 长宽完全交给用户自由拖动
            Size = new Size(500, 500);
            Font = new Font("Microsoft YaHei UI", 9F);

            // 滚轮按鼠标位置派发: 系统会把 WM_MOUSEWHEEL 投给**焦点控件**, 于是"焦点留在卡片区、
            // 鼠标却在日志框上滚"时滚的是卡片区 (反之亦然) —— 表现为滚一个区域、另一个区域在动。
            // 这个过滤器只改写**跨面板**的目标; 必须加在 VolumeWheelRouter 之前
            // (MessageFilter 后加的先执行), 让滑条那套规则优先判断。
            AddMessageFilter(new WheelByCursorRouter());
            // 滚轮去向: 卡片列表正在滚的时候, 光标扫过音量条也只滚列表、不改音量
            // (拖着列表往下翻, 音量不能莫名其妙跳 5%); 列表没得滚时滚轮才调音量。
            AddMessageFilter(new VolumeWheelRouter());
            // 点到空白处 (标签/面板/卡片底色) 时把焦点交回整个窗口, 别让它赖在最后那个输入框里
            AddMessageFilter(new FocusParkRouter());
            // 批184: 失焦 (Alt+Tab / 切到别的程序) 与点主窗口任意组件时, 统一收起浮层与下拉
            Deactivate += MainForm_Deactivate;
            AddMessageFilter(new FlyoutOutsideClickRouter(this));

            // 上下可拖动面板: 内容区 | 深色缝隙 | 日志区 (参照 tk.PanedWindow)
            // FixedPanel=Panel2: 窗口变矮时先收缩上面的内容区, 日志区高度保持不变
            // (以前是 Panel1 固定 → 变矮时日志直接被压扁)。
            // Panel1MinSize=Panel2MinSize=0: **两个面板都不设下限**, 分隔条可以任意拖 ——
            // 日志区能一路拉到顶(只看内容)，也能一路压到底(只看日志, 拉到最底自动整体收起)。
            // 窗口整体变矮的情况由 KeepContentOnShrink() 兜底, 不会把内容区缩没。
            // 缝隙宽 6 (设计px): 布局与命中区保持整条 (拖动好抓、收起公式稳定);
            // 批93 起**视觉**只画中间一条 2 物理px 的深色细线 (用户"缩成一条线, 只保留
            // 圆角和中间把手条"), 缝带上下留浅色与面板连成一体。深色滑带通到窗口
            // 两缘、端部在窗口边收圆角 (NoFocusSplitContainer.OnPaint + PaintSplitterBleed)。
            splitContainer = new NoFocusSplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterWidth = Dpi.S(SplitterWidthDesign),
                // 浅色: 容器自己画的分隔条区域 = 面板同支底色, 深带由 OnPaint 显式叠上
                // (旧方案 BackColor=深缝色 + 面板角补丁, 用户改为"滑条端部圆角抵窗口边"后弃用)
                BackColor = SystemColors.Control,
                FixedPanel = FixedPanel.Panel2,
                Panel1MinSize = 0,
                Panel2MinSize = 0,
                Size = new Size(500, 500),
                TabStop = false
            };
            // 显式恢复浅色面板 (与容器底色同一支, 缝隙区的角部露出时才无缝)
            splitContainer.Panel1.BackColor = SystemColors.Control;
            splitContainer.Panel2.BackColor = SystemColors.Control;
            // Panel1 自己不能滚: 否则窗口一缩, 整个内容区先冒出滚动条 (还带横向),
            // 而不是卡片区内部滚动。
            splitContainer.Panel1.AutoScroll = false;
            // 临时值, Load 里按客户区高度反算成"日志区 110 高"
            // (Panel2MinSize=0 之后 WinForms 不再帮着夹取, 硬编码值在 500 高窗口下会把日志区压到 69)
            splitContainer.SplitterDistance = 386;
            // 窗口整体变矮时把内容区拽回来 (分隔条拖动本身不受限, 见 KeepContentOnShrink)
            splitContainer.SizeChanged += (s, e) => KeepContentOnShrink();
            // 分隔条位置变了: 左右那两截"补到边"的分隔线要跟着重画;
            // 拖到最底 (日志面板高度归零) 时整体收起日志面板 (用户指定, 由标题栏日志按钮恢复)
            splitContainer.SplitterMoved += (s, e) => OnSplitterMoved();
            // 拖动结束 (松手落位之后): 把滑带区整条兜底重画一遍 (拖动本身已是实时落位,
            // 原生 XOR 预览不再参与, 见 NoFocusSplitContainer.LiveDrag)
            ((NoFocusSplitContainer)splitContainer).DragFeedbackEnd +=
                (s, e) => { InvalidateSeamZone(); InvalidateSplitterBleed(); };
            Controls.Add(splitContainer);

            // 把手条覆盖层 (批93): 缝带视觉缩成 2 物理px 细线后, 突出的中央把手条由
            // 这个顶层控件画 (WS_CLIPCHILDREN 裁掉容器/窗体对面板区的绘制, 见类注释);
            // HTTRANSPARENT 穿透命中 —— 条上按住照样拖分隔条。跟随 SplitterMoved/缩放。
            seamThumb = new SeamThumbOverlay();
            seamThumb.Visible = false;
            Controls.Add(seamThumb);
            seamThumb.BringToFront();
            splitContainer.SizeChanged += (s2, e2) => UpdateSeamThumb();
            splitContainer.SplitterMoved += (s2, e2) => UpdateSeamThumb();

            // 捕获行: 原来行首有「捕获:」标签, 已删 (用户要求) —— 这一行只有"选哪台设备被抓取"
            // 一件事, 下拉里的设备名自己说明是什么, 再挂一个标签是重复标注。
            // 下拉与刷新曾是"同一圆角壳里的两组" (ComboButtonShell), 现拆成独立控件 (用户指定):
            // 刷新按钮与开始按钮同尺寸 (30 设计像素) 贴左, 下拉水平居中, 位置由 LayoutTopRows 定。
            cmbDefault = new RoundedCombo
            {
                Width = 250,
                Height = 28,
                // 不设 DropDownWidth: 弹层宽度与本体一致 (设备名过长靠行内省略号收尾)
                ItemHeight = 24,
                MaxDropDownItems = 12
            };
            // 「刷新设备」: 圆环箭头图标按钮 (用户指定图形), 无边框 —— 与开始按钮同一套。
            // 点一下重新枚举设备 (插拔 USB/DAC 后用); 点开下拉不再自动刷新 (用户要求撤掉)。
            // 点击后图标转满一圈 (StartSpin): 枚举是同步跑的, 没有这个反馈就像点了没反应。
            // 刷新没有呼吸动效 (用户明确撤掉): 动是"这次点击生效了"的反馈, 静是常态。
            // 尺寸 26: 曾与开始按钮同为 30, 用户要求调小 —— 比下拉 (28) 矮一点, 垂直居中于行。
            btnRefresh = new GearButton
            {
                Glyph = ButtonGlyph.Refresh,
                Size = new Size(26, 26)
            };
            btnRefresh.Click += (s2, e2) => OnRefreshClick();
            // 「更多」入口: 原设置齿轮换成三条横线图标 (用户指定), 点开弹出下拉式弹层,
            // 原设置页的选项全部移入弹层 (见 SettingsFlyout)。放在最小化左边。
            // GlyphScale 不再参与 (More 图形自带标题栏尺寸), 字段保留给螺母等其它实例用。
            // IconScale: 批106 按钮已放大到与系统键同尺寸, 图标几何同步放大 1.25 倍
            // (笔宽不变), 免得 46px 的热区里只画着 26px 时代的小图案。
            btnSettings = new GearButton
            {
                Glyph = ButtonGlyph.More,
                IconScale = 1.25f,
                Size = new Size(26, 26),
                TabStop = true
            };
            btnSettings.Click += (s2, e2) => OpenSettings();

            // 「日志面板」开关: 更多按钮左边 (用户指定), 双状态图标 ——
            // 图标表示**点击后的动作** (用户批84纠正"状态反了"): 显示中 → 窗+斜杠
            // (点了就收起), 已收起 → 窗+文字行 (点了就展开)。点击开合;
            // 把分隔条拉到最底也会直接收起 (OnSplitterMoved, 用户指定)。
            btnLog = new GearButton
            {
                Glyph = ButtonGlyph.LogOff,   // 启动时日志面板显示中 → 图标是"收起"动作
                IconScale = 1.25f,
                Size = new Size(26, 26),
                TabStop = true
            };
            btnLog.Click += (s2, e2) => ToggleLogPanel();

            // 「收进托盘」: 日志按钮左边, 点击把窗口藏到托盘、分流继续 (托盘图标双击/菜单恢复)。
            // 与关闭键 × 同一动作 —— 关闭键也改成收托盘 (批101)。
            btnTray = new GearButton
            {
                Glyph = ButtonGlyph.Tray,
                IconScale = 1.25f,
                Size = new Size(26, 26),
                TabStop = true,
                AccessibleName = "收进托盘"
            };
            btnTray.Click += (s2, e2) => HideToTray();

            // 自绘标题栏的三个窗口键: 自右向左 [×][□][—] | [☰], 「更多」在最小化左边。
            // (系统标题栏里塞不进自定义控件, 所以这一组只能自己画)
            btnMin = new CaptionButton(CaptionGlyph.Minimize) { AccessibleName = "最小化" };
            btnMin.Click += (s2, e2) => WindowState = FormWindowState.Minimized;
            btnMax = new CaptionButton(CaptionGlyph.Maximize) { AccessibleName = "最大化" };
            btnMax.Click += (s2, e2) => ToggleMaximize();
            // 关闭键走正常 Close(): 由 MainForm_FormClosing 按「关闭时收进托盘」决定
            // 收托盘还是真退出 (批141)。批101 曾让 × 直接 HideToTray(), 结果那个设置
            // 对 × 完全无效 —— 不勾选时点 × 仍然收进托盘。显式收托盘仍走旁边的 btnTray。
            btnClose = new CaptionButton(CaptionGlyph.Close) { AccessibleName = "关闭" };
            btnClose.Click += (s2, e2) => Close();

            // 消音 / 缓冲档位 / 时钟校正 / 关闭行为 / 延迟校准 都已移入设置页:
            // 控件照旧在这里创建 (事件与持久化路径全留在 MainForm), 但不加入主面板,
            // 由 SettingsFlyout 打开时搬入、关闭时搬回。位置只是占位, 搬入时会被重设。
            chkMuteCapture = new NoCueCheckBox { Text = "消音", AutoSize = true };
            lblLatency = new Label { Text = "延迟档位:", AutoSize = true };
            cmbLatency = new RoundedCombo { Width = 200, Height = 24, ItemHeight = 24, MaxDropDownItems = 8 };
            chkMinimizeToTray = new NoCueCheckBox { Text = "关闭时最小化到托盘", AutoSize = true };
            chkDrift = new NoCueCheckBox { Text = "校正", AutoSize = true, Checked = true };
            btnCalibrate = new NoCueButton { Text = "延迟校准", Width = 76, Height = 26 };

            // 增益独占一行 (主音量上方)。自绘滑条轨道垂直居中, 图标 Top 比滑条低 1px 时
            // 中心正好落在轨道线上。滑条宽度不写死, 由 LayoutVolumeRows() 按面板宽度自适应
            // (和卡片里的音量条一样, 窗口拉宽就跟着变长)。
            // 行首用「推子」图标顶掉「增益:」文字: 与下面一行的喇叭看成同一列图标, 两条滑条
            // 靠"上面那个是推子、下面是喇叭"区分。增益没有开关语义, 所以这个图标是静态的。
            var icoGain = new GainGlyph { Location = new Point(15, 51) };
            volGain = new VolumeSlider { Location = new Point(78, 52), Width = 300, Minimum = 0, Maximum = 300, Value = 100, SmallChange = 5, LargeChange = 5 };
            lblVolGain = new Label { Text = "100%", AutoSize = false, Width = 46, Height = 20, TextAlign = ContentAlignment.MiddleLeft };

            // 主音量独占一行 (增益下方)。SmallChange/LargeChange=5: 点击/方向键/滚轮每次 5%, 与输出卡片一致
            // 行首放喇叭图标而不是「主音量:」文字: 图标本身就是静音开关, 原来右侧那个
            // 独立的「静音」勾选框因此删掉 (点喇叭 = 勾/取消), 滑条右端多出 ~66px。
            btnMuteMaster = new SpeakerButton { Location = new Point(15, 85) };
            volMaster = new VolumeSlider { Location = new Point(78, 86), Width = 300, Minimum = 0, Maximum = 100, Value = 100, SmallChange = 5, LargeChange = 5 };
            lblVolMaster = new Label { Text = "100%", AutoSize = false, Width = 46, Height = 20, TextAlign = ContentAlignment.MiddleLeft };

            // 主操作 + 规格行。
            // 「规格:」标签已删 —— 下拉里显示的就是规格, 再挂一个"规格:"是重复标注; 空出来的
            // 横向空间让给右对齐的下拉。
            // 行序 (上面还有捕获行 y6~32、增益 y52、主音量 y86 三行, 位置由各自的块硬编码):
            //   y=6:   [刷新] …… [捕获下拉] …… [开始分流]   同一行 (用户指定):
            //          刷新贴左 (30 设计像素, 与开始按钮同尺寸), 开始贴右,
            //          下拉吃掉两者之间的全部空地 (最宽且自适应), 两侧缝等宽
            //   y=114: [规格下拉]   ……   [声道标注]   ……   [＋]
            //          三者同一行: 规格贴左 (当行首读), 加号贴右, 标注在两者之间居中
            //          (标注居中范围由 CenterSpecBadges 按两侧控件的位置收窄)
            //   y=148: 卡片区 (比主按钮独占一行时高出一截 —— 那一行让给了捕获行)
            //
            // 规格下拉与加号同为 76×30 圆角 6。宽度 76 不是随手取的: 下拉本体文字区 =
            // 宽 - 8 (左内缩) - 22 (箭头区), 而「立体声」在 9pt 下要 44px —— 60 宽只剩 30px,
            // 三个字会全被省略成"立…"。44 + 8 + 22 = 74 是下限, 取 76 留两像素。
            // 改小之前先跑 `uidump`, 看 COMBO[...] 行里的 selW / textRoom。
            // 主按钮走图标样式 (用户指定): 与刷新齿轮同一套无边框图标交互, 图形随状态切换
            // 并带动效 (见 StartButton) —— ▶ 可以开始 / 转环进行中 / ■+呼吸光环 运行中。
            // 本体 30 设计像素, 比行高 (26) 大一圈, LayoutTopRows 里垂直居中于行;
            // 语义由悬停提示与日志承载。
            btnStart = new StartButton
            {
                Text = "开始分流",
                Location = new Point(500, 4),
                Size = new Size(30, 30),
                TabStop = true
            };
            cmbSpec = new RoundedCombo
            {
                Location = new Point(15, 114),
                Width = 76,
                Height = 30,
                ItemHeight = 24,
                MaxDropDownItems = 6
            };
            cmbSpec.Items.AddRange(new object[] { "单声道", "立体声", "2.1", "四声道", "5.1" });
            cmbSpec.SelectedIndex = 1;
            // 运行状态字 (用户指定: 开始分流后状态显示在声道标注那一行): 规格下拉右侧,
            // 只有链路在动作 (启动中/运行中/正在停止/启动失败) 时才出现 —— 按钮图标化了,
            // "现在是什么状态"这半句话由这行字补上, 颜色与按钮图形同一支 (见 UpdateRunStateLabel)。
            // 自绘控件 (RunNoteLabel): 放得下居中, 放不下占满空地滚动 —— Label 只有截断。
            // 位置由 LayoutTopRows 重算 (跟规格下拉的右缘走), 标注的居中范围也让给它 (CenterSpecBadges)。
            lblRunState = new RunNoteLabel { Text = "运行中" };
            // 「添加设备」: 文字按钮, 大小与规格下拉一致 (76×30), 同一套描边样式 ——
            // 点开后选设备/负责声道再建卡片 (卡片构造即带默认选择), 按钮本身只负责加。
            // 贴右缘, 具体 Left 由 LayoutTopRows 按面板宽度重算 (这里只是构造期初值)。
            btnAddOutput = new RoundButton
            {
                Text = "添加设备",
                Location = new Point(482, 114),
                Size = new Size(cmbSpec.Width, cmbSpec.Height),
                Outline = true,
                FillColor = Color.White,
                BorderColor = OutputCardControl.BorderColor,     // 与下拉/延迟/卡片同一套浅灰框
                TextColor = Color.FromArgb(64, 64, 64)
            };

            // 声道名 + 输出路数上标: 与「规格」「＋」同一行, 在两者之间居中
            // (宽度由 CenterSpecBadges 按内容算; 高度必须容得下 Label 的字框 + 上边距 ——
            //  原来给 20 就比 9pt 的字框(17) 加 Margin.Top(5) 小, 文字底部被裁一条)
            flwSpecChannels = new FlowLayoutPanel
            {
                Location = new Point(166, 116),
                Size = new Size(310, 26),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoScroll = false
            };

            // 输出卡片区 (可增删, 内容超出时只有纵向滚动)
            // 宽度顶到面板右缘 (与「添加输出」右边缘对齐), 竖滚动条才会贴着右边显示。
            // 布局: 从左到右铺卡片, 铺满换行 —— 列数按「卡片基准宽度」的整数倍跳档
            // (见 ComputeCardGrid), 所以窗口变宽是"多一列", 而不是把单张卡片拉成一根长条。
            cardHost = new BufferedFlowPanel
            {
                Location = new Point(15, 148),
                Size = new Size(559, 166),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoScroll = true,
                Padding = new Padding(0, 4, 0, 6),
                // 宽度和高度都由 LayoutTopRows() 按面板实际尺寸算 (左 15 / 右 10 / 下 4)。
                // 不能用 Anchor.Right/Bottom: 初始 559x166 是按 600x600 窗口写的, 构造期父面板
                // 只有约 484x345, 算出的右边距/底边距是**负数**, 之后卡片区尺寸就锁死了,
                // 右边和下边都会切出可视区 (卡片右缘被切、最后一张卡被压掉一半)。
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            // 卡片壳包住卡片区: 原生滚动条被窗口区域裁掉 (用户批85 "输出卡片的滑动条也和
            // 日志内容区域的做一样"), 右侧留白带由壳自绘细条; 左右留白对称、卡片栅格居中
            // (壳的摆位在 LayoutTopRows 里, 与卡片区旧位置相同)。
            cardShell = new CardScrollShell(cardHost) { Location = cardHost.Location };
            // 卡片增删会改滚动范围 → 滑条立刻重画 (拖动/滚轮路径走 Inner.ScrollChanged)
            cardHost.ControlAdded += (s2, e2) => cardShell.RefreshBar();
            cardHost.ControlRemoved += (s2, e2) => cardShell.RefreshBar();

            // 该下拉决定"预缓冲深度 + WASAPI 输出缓冲"整套组合, 直接影响稳态延迟, 不是启动耗时。
            // 选项文字只留"名字(预估xxms)" —— 说明与断音警告移到悬浮提示 (LatencyProfileDesc),
            // 免得短名被提醒文字挤宽; 数字由 LatencyProfiles 现算, 改参数时文案自动跟随。
            // 控件本身摆在"更多"弹层 (见 SettingsFlyout), 这里只把选项填进去。
            string[] latNames = { "标准", "低", "极低", "超低", "极限" };
            for (int i = 0; i < LatencyProfiles.Length; i++)
                cmbLatency.Items.Add(latNames[i] + "(预估" +
                    AudioEngine.EstimatedTotalMs(LatencyProfiles[i][0], LatencyProfiles[i][1]) + "ms)");
            cmbLatency.SelectedIndex = 0;

            // 卡片宽度跟随容器可视宽度。AutoScroll 的竖滚动条出现/消失只改
            // ClientSize 不改 Size (不触发 Resize), 所以两个事件都要挂:
            // 否则卡片的宽度会取决于创建那一刻滚动条在不在 (差 17px 对不齐)。
            cardHost.Resize += (s2, e2) => FitCardWidths();
            cardHost.ClientSizeChanged += (s2, e2) => FitCardWidths();
            // 壳几何 (ContentWidth) 定型后的补算: cardHost.Resize 是在壳 Recalc 的
            // Inner.SetBounds **过程中**触发的, 那一刻 textEnd 还是上一轮的旧值 ——
            // 只靠它 Fit 会永远滞后一代 (窗口拉宽后卡片停在旧宽度, 实测 900 宽时
            // 卡片仍 561)。BeginInvoke 排到 Recalc 完成之后, 用新几何再算一遍。
            cardShell.SizeChanged += (s2, e2) =>
            {
                if (IsHandleCreated) BeginInvoke((Action)FitCardWidths);
            };
            btnAddOutput.Click += (s2, e2) => AddOutputViaDialog();
            btnCalibrate.Click += (s2, e2) => OpenLatencyCalibration();
            cmbSpec.SelectedIndexChanged += (s2, e2) =>
            {
                if (loadingSettings) return;
                ReassignLanesToSpec(true);
                RebuildCards();
                RefreshSpecBadges();
                SaveSettings();
                Log("[规格] " + SpecText() + " → " + SpecChannelNames());
            };

            // 水位监控组: 日志面板标题行右侧, 清除日志按钮左边 (间隔0=关闭监控)。
            // 整组包进与卡片「延迟」框同一套的圆角壳: [水位][N][秒] —— 用户要求视觉风格
            // 与延迟模块一致, 原来的「水位监控:」+「间隔」两个散标签按"更简单的描述"并入
            // 壳内文字, 不再单独占位。
            // 壳的数字区按最大值量宽 (用户要求"两位数就行, 缩短一点"): 最大收到 99, 壳宽随之变短。
            // 旧上限 3600 是四位数, 把整组拉得很长; 水位监控常用 30 秒, 两位数足够。
            nudWaterInterval = new NoWheelNumeric { Location = new Point(397, 5), Minimum = 0, Maximum = 99, Value = 30 };
            nudWaterShell = new RoundNumericShell(nudWaterInterval, "水位", "秒") { Location = new Point(397, 5) };
            // 批237: 日志行右侧整组缩到 2/3 (17px); 批238: 用户觉得太小, 放大到 1.5 倍 →
            // 17×1.5≈26, 即回到原尺寸 26。仍用设计常量 + ScaleForm 单次缩放, 保留批237 修掉的
            // 双重缩放: 100%→26、125% 冷启/切换都→32 (旧 RowControlHeight 路径冷启会变 40)。
            // 字号回到标准的 9F (不再启用紧凑), 徽章与按钮在下面各自恢复原尺寸。
            nudWaterShell.FixedHeight = LogHeaderControlHeightDesign;
            // 批238: 紧凑系数撤除 (0 = 标准模式) —— 数字/单位字号回到继承的 9F、箭头区回 20px。
            nudWaterShell.CompactScale = 0f;

            // 「日志」标题加大一号 (用户要求); 批156c 放大 1.5 倍 (11F→16.5F), 批156d 缩到
            // 0.9 → 14.85F, 批156e 用户要求再缩到 0.8 → 11.88F。位置由 AlignLogHeaderRow()
            // 摆 (左缘与内容框对齐, 在标题行内垂直居中), 这里的 Location 只是初始占位。
            lblLogTitle = new Label { Text = "日志", Location = new Point(15, 8), AutoSize = true, Font = new Font("Microsoft YaHei UI", 11.88F) };
            // 「清除日志」: 原先用系统 Button (系统灰边 + 系统圆角), 与旁边的下拉/添加设备
            // 并排时框色明显不是一套; 换成自绘描边按钮, 同一套浅灰框 (与输出卡片一致)。
            btnClearLog = new RoundButton
            {
                Text = "清除日志",
                Location = new Point(489, 4),
                Width = 85,                                    // 批238: 恢复原宽 (批237 曾 85×2/3≈57)
                Height = 22,
                Font = new Font("Microsoft YaHei UI", 9F),     // 批238: 恢复原字号 (批237 曾 6F)
                Outline = true,
                FillColor = Color.White,
                BorderColor = OutputCardControl.BorderColor,
                TextColor = Color.FromArgb(64, 64, 64)
                // 右缘由 LayoutLogHeader() 按面板实际宽度摆放, 高度/垂直位置由 AlignLogHeaderRow() 对齐
            };
            // 批156: 「日志」右侧三枚筛选徽章 (用户给的样式: ⊗ 0 / ⚠ 0): 显示错误/警告/提示
            // 行数, 点击筛选对应类型 (互斥), 再点已选中的恢复全部。图标为自绘矢量 (批156b,
            // 统一线宽), 选中 = 段内图标/数字翻语义色; 提示框见下面 tipTop 三行 (批156c)。
            btnFilterError = MakeLogBadge("⊗", LogTextBox.ErrorColor);
            btnFilterWarning = MakeLogBadge("⚠", LogTextBox.WarningColor);
            btnFilterHint = MakeLogBadge("ⓘ", LogTextBox.HintColor);
            badgeShell = new LogBadgeShell { Location = new Point(200, 4) };
            badgeShell.Controls.AddRange(new Control[] { btnFilterError, btnFilterWarning, btnFilterHint });
            btnFilterError.Click += (s, e) => ToggleLogFilter(LogTextBox.LogKind.Error);
            btnFilterWarning.Click += (s, e) => ToggleLogFilter(LogTextBox.LogKind.Warning);
            btnFilterHint.Click += (s, e) => ToggleLogFilter(LogTextBox.LogKind.Hint);
            // 水位壳重排 (字体定型/句柄创建后的 Recalc) 会改变壳高 → 标题行重新对齐
            // (用户要求水位壳与清除日志按钮视觉等高, 标题字号加大后也要保持垂直居中)。
            nudWaterShell.SizeChanged += (s, e) => AlignLogHeaderRow();

            txtLog = new LogTextBox
            {
                Location = new Point(15, 30),
                // 尺寸由 LayoutLogPanel() 按面板实际大小算 (摆的是外壳, 日志框嵌在壳内):
                // 右缘距面板边 10px, 下缘留 8px。以前用固定 Size + Anchor, 初始面板高度
                // 和设计值不同, 底部被裁掉一截。
                Size = new Size(559, 90),
                Multiline = true,
                ReadOnly = true,
                BackColor = Color.FromArgb(250, 250, 250),
                Font = new Font("Consolas", 9F)
            };
            // 圆角壳 (用户要求日志内容区为圆角矩形): 边框与延迟壳同一套浅灰, 右侧滚动条
            // 改为壳自绘的无边框 4px 圆头细条 (原生滚动条被壳裁掉)。
            logShell = new RoundLogShell(txtLog) { Location = new Point(15, 30), Size = new Size(559, 90) };
            var cmsLog = new ContextMenuStrip();
            cmsLog.Items.Add("复制", null, (s, e) => txtLog.Copy());
            cmsLog.Items.Add(new ToolStripSeparator());
            cmsLog.Items.Add("全选", null, (s, e) => txtLog.SelectAll());
            txtLog.ContextMenuStrip = cmsLog;

            // 主面板只放高频控件; 缓冲档位 / 时钟校正 / 捕获消音 / 关闭行为 / 延迟校准
            // 都在"更多"弹层里 (控件由本类持有, 由 SettingsFlyout 搬入搬出)。
            splitContainer.Panel1.Controls.AddRange(new Control[] { cmbDefault, btnRefresh, btnMuteMaster, volMaster, lblVolMaster, icoGain, volGain, lblVolGain, btnStart, cmbSpec, lblRunState, flwSpecChannels, btnAddOutput, cardShell });
            splitContainer.Panel2.Controls.AddRange(new Control[] { lblLogTitle, badgeShell, nudWaterShell, btnClearLog, logShell });
            // 面板自身重绘双缓冲 (DoubleBuffered 是 protected, 反射开): 实时拖动 (批77) 时
            // 面板每步变高, 不缓冲的话"擦背景(浅) → 子控件重绘"交错出闪帧 (批78 用户报告)。
            // 容器自身已在其 ctor 里开双缓冲; 原生 TextBox 只能靠拖动期间的 WS_EX_COMPOSITED 覆盖。
            var dbProp = typeof(Control).GetProperty("DoubleBuffered",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (dbProp != null)
            {
                dbProp.SetValue(splitContainer.Panel1, true, null);
                dbProp.SetValue(splitContainer.Panel2, true, null);
            }

            // 提示文案统一说明"运行中能不能改", 置灰时不至于让人以为坏了。
            // 必须放在所有控件都建好之后（水位监控那几个是后面才 new 的）。
            // 已迁入设置页的选项由设置页自己的说明文字负责解释, 这里不再挂提示。
            tipTop = new RoundedToolTip();
            tipTop.SetToolTip(cmbDefault, "把哪台虚拟声卡的输出抓过来。\n运行中不可改（要重开捕获端点），需先停止分流。");
            tipTop.SetToolTip(btnRefresh, "重新枚举输出设备（插拔 USB/DAC 后用）。\n运行中不可刷新（会改动卡片与链路），需先停止分流。");
            tipTop.SetToolTip(btnStart, "开始分流（运行中点击 = 停止）。\n图形即状态: ▶+三角光环 可以开始 · 转环 进行中 · ■+光环呼吸 运行中。");
            tipTop.SetToolTip(cmbSpec, "可用的逻辑声道清单（单声道…5.1）。\n运行中不可改（会改变矩阵与每路声道数），需先停止分流。");
            tipTop.SetToolTip(btnAddOutput, "新增一张输出卡片（一台设备）：先选设备和负责声道，确认后添加。\n运行中不可加卡（会改变链路），需先停止分流。");
            tipTop.SetToolTip(icoGain, "总增益（100% = 原样，>100% 放大）。\n作用在采样层，与「主音量」是两条独立的滑条。\n运行中可调。");
            tipTop.SetToolTip(volGain, "总增益，作用在采样层。\n运行中可调。");
            tipTop.SetToolTip(volMaster, "总音量，作用在采样层。\n运行中可调。");
            tipTop.SetToolTip(btnMuteMaster, "点击静音 / 取消静音（总静音，作用在采样层，不写设备端点）。\n音量拖到 0 会自动静音，拖回去自动恢复。\n运行中可调。");
            tipTop.SetToolTip(btnLog, LogTip());   // 文案随状态换 (显示中/已收起), SetLogPanelVisible 里同步
            tipTop.SetToolTip(btnTray, "收进托盘（分流继续，双击托盘图标或右键菜单恢复）");
            // 批156f: 水位提示框整体替换为「好坏判据标尺」简写 (用户提供, 判据与代码阈值
            // 逐一核对无误: 低通 2.1s / 偏低 30% 进 60% 恢复 / 堆积 2.0 倍压回 1.3 倍 /
            // 档位目标 100/80/65/60/60, 见 AudioEngine.DriftTargetMs 与
            // DriftCorrectingProvider 的 GateEnter/WarnLow/TrimOverfill)。
            tipTop.SetToolTip(nudWaterInterval,
                "水位监控的刷新间隔（秒，1~99；0 = 关闭监控）。\n" +
                "水位看日志里的「调节 L/R」：2.1 秒低通后的平滑水位，告警和校正环盯的都是它；\n" +
                "「瞬时」按音频块粒度锯齿跳动（健康时 22–36ms），不拿来判好坏。\n" +
                "目标 Nms 由「延迟」档位决定（标准 100 / 低延迟 80 / 极低 45 / 超低 30 / 极限 22ms，含蓝牙自动保底 80ms），\n" +
                "用「调节 ÷ 目标」对照标尺：\n" +
                "· 健康：60%–140% 目标，且欠载 = 0 → 无告警，不用管\n" +
                "· 偏低：< 30% 目标 → [警告] 缓冲水位偏低…日志末尾带改善建议：非标准档先调高到「标准 100ms」，" +
                "已是标准档查 USB/蓝牙链路；回到 60% 以上会打 [状态] 缓冲水位已恢复；偶发一次可忽略\n" +
                "· 堆积：> 200% 目标 → [提示] 缓冲堆积到 Nms，丢最旧一截压回 1.3 倍；共享组若被其它路余量挡住" +
                "会打 [警告] 共享组水位失衡并附同样建议；偶发是自愈，频繁出现查蓝牙/USB 链路\n" +
                "· 欠载：欠载 L/R > 0 → 样本被静音顶替，听感「咔」→ 最硬的坏信号，优先处理");
            // 批156c: 三枚筛选徽章各挂各的提示框 (用户要求), 讲清数字含义 + 点击行为。
            tipTop.SetToolTip(btnFilterError, "错误日志条数。点击只显示错误行（红色），再点已选中恢复全部；与另两枚互斥。");
            tipTop.SetToolTip(btnFilterWarning, "警告日志条数。点击只显示警告行，再点已选中恢复全部；与另两枚互斥。");
            tipTop.SetToolTip(btnFilterHint, "提示日志条数。点击只显示提示行，再点已选中恢复全部；与另两枚互斥。");
            // 批154: 规格行标注与运行状态字各挂各的提示 —— 标注只讲角标 (未分流时在场,
            // 没有水位可讲), 状态字只讲水位监控 (分流后替换标注)。批153 两者共用一份文案
            // 导致标注描述掺了水位、水位描述掺了标注, 已拆开。
            tipTop.SetToolTip(flwSpecChannels, SpecBadgeTipText);
            tipTop.SetToolTip(lblRunState, RunStateTipText);
            RefreshSettingsTip();
            // 增益/主音量两行的滑条宽度跟面板宽度走 (窗口拉宽自动变长);
            // 顶部三行与日志标题行同理, 窗口变窄时右侧控件贴右缘, 不会越界截断
            splitContainer.Panel1.ClientSizeChanged += (s, e) => { LayoutTopRows(); LayoutVolumeRows(); };
            LayoutTopRows();
            LayoutVolumeRows();
            // 日志框按面板实时尺寸摆放 (拖分隔条/改窗口都要跟), 竖滚动条才会一直贴着右边
            splitContainer.Panel2.Resize += (s, e) => { LayoutLogPanel(); LayoutLogHeader(); };
            LayoutLogPanel();
            LayoutLogHeader();

            btnStart.Click += BtnStart_Click;
            btnClearLog.Click += (s, e) =>
            {
                txtLog.Clear();
                // 批156: 行缓存/计数/筛选态一并复位 —— 徽章归零, 恢复显示全部 (清空后即全部)
                logLines.Clear();
                cntError = cntWarning = cntHint = 0;
                UpdateLogBadges();
                activeFilter = null;
                UpdateLogFilterBadges();
                if (sessionLog != null) sessionLog.Clear();
            };
            chkMinimizeToTray.CheckedChanged += (s, e) => { SaveSettings(); RefreshSettingsTip(); };
            chkDrift.CheckedChanged += (s, e) =>
            {
                driftMode = chkDrift.Checked ? 1 : 0;
                if (loadingSettings) return;
                SaveSettings();
                RefreshSettingsTip();   // 齿轮提示里要跟着显示"自动时钟校正: 开/关"
                if (running && engine != null)
                {
                    try
                    {
                        engine.SetDriftMode(driftMode, fixedPpm);
                        Log("[设置] 时钟校正: " + (driftMode == 1 ? "开" : "关"));
                    }
                    catch (Exception ex) { Log("[错误] 切换时钟校正失败: " + ex.Message); }
                }
            };
            // 这两项的状态只反映在齿轮提示里, 改完顺手刷新 (挂载期间 loadingSettings 为真, 不会刷)
            cmbLatency.SelectedIndexChanged += (s, e) =>
            {
                if (loadingSettings) return;
                SaveSettings();
                RefreshSettingsTip();
            };
            nudWaterInterval.ValueChanged += (s, e) =>
            {
                // 间隔只要 > 0 就照用: 1~4 秒也允许 (以前强制抬到 5 秒, 想看短间隔反而改不动)
                SyncWaterTimer();
                if (!loadingSettings) SaveSettings();
            };
            cmbDefault.SelectedIndexChanged += (s, e) => { if (!loadingDevices) SaveSettings(); };
            volMaster.Scroll += (s, e) =>
            {
                lblVolMaster.Text = volMaster.Value + "%";
                ApplyVolumes();
                // 音量到0自动静音; 拖离0取消 (捕获消音锁定不受拖动影响)
                if (btnMuteMaster.Muted != (volMaster.Value == 0)) btnMuteMaster.Muted = volMaster.Value == 0;
                // 双向同步: 写入当前默认输出设备的端点音量 (不改捕获消音状态)
                if (!volSyncing && bindings != null && bindings.Master != null)
                    bindings.Master.WriteVolume(volMaster.Value / 100f);
                SaveSettings();
            };
            // 图标三态之一 (音量 0 = 裸喇叭) 跟着滑条走; ValueChanged (含程序赋值) 比
            // Scroll (仅用户拖动) 全 —— 设置回填 / 设备同步改音量时图标同样要变
            volMaster.ValueChanged += (s, e) => btnMuteMaster.VolumeValue = volMaster.Value;
            btnMuteMaster.MutedChanged += (s, e) =>
            {
                // 主静音仅采样层(左右分流), 不写捕获设备端点 Mute
                ApplyVolumes();
                SaveSettings();
            };
            chkMuteCapture.CheckedChanged += (s, e) =>
            {
                // 捕获消音仅端点 Mute(直出), 不碰采样层与主音量绑定
                if (!volSyncing && bindings != null && bindings.Master != null)
                    bindings.Master.WriteMute(chkMuteCapture.Checked);
                SaveSettings();
            };
            volGain.Scroll += (s, e) =>
            {
                lblVolGain.Text = volGain.Value + "%";
                pendingGain = volGain.Value / 100f;
                if (engine != null) engine.SetGain(pendingGain);
                SaveSettings();
            };

            settings = new Infrastructure.SettingsStore(IniPath);
            InitSpecProfiles();
            LoadSettings();
            InitTray();
            RefreshSettingsTip();   // 读盘后把"缓冲档位/校正状态"写进齿轮提示

            // 会话日志文件: 每会话一个 session 文件, UI + 文件双写
            // R-04: 目录由 AppPaths 决定 (便携优先, exe 目录不可写则退 LOCALAPPDATA)
            // 批207 (审查 P2-13): 三个候选目录全部不可写时不再硬建文件 —— 那是"反复写已知
            // 不可写的目录"; 改为只读降级, 日志只留在界面里并给出可见提示。
            if (Infrastructure.AppPaths.ReadOnly)
            {
                sessionLog = null;
                Log("[警告] 运行期目录全部不可写，已进入只读降级模式：本次运行不写会话日志与配置。");
            }
            else
            {
                try { sessionLog = new Infrastructure.SessionLog(Infrastructure.AppPaths.LogDir); }
                catch { sessionLog = null; }
            }

            // 落位说明: 便携模式下为空 (老行为, 不刷日志); 发生回退/迁移时提示一次,
            // 并明确写出 ini 与 log 的真实位置 —— 否则用户找不到自己的配置,
            // 也说不清"为什么设置没保住"。
            string pathNote = Infrastructure.AppPaths.ResolveNote;
            if (!string.IsNullOrEmpty(pathNote)) Log("[提示] " + pathNote);
            Log("[环境] 配置: " + IniPath + " / 日志: " + Infrastructure.AppPaths.LogDir);
            // R-04(b): 同目录 NAudio dll 与内嵌副本不一致 → 明确告警 (CLR 会优先用同目录那份)
            string dllNote = Program.AudioDllWarning;
            if (!string.IsNullOrEmpty(dllNote)) Log("[警告] " + dllNote);

            waterTimer = new System.Windows.Forms.Timer
            {
                Interval = Math.Max(1, (int)nudWaterInterval.Value) * 1000
            };
            waterTimer.Tick += (s, e) =>
            {
                if (running && engine != null && (int)nudWaterInterval.Value > 0) Log("[状态] 缓冲水位 " + engine.BufferStatus());
            };
            // 初始不启动: Ready 状态下不跑, 由 SetAppState 按状态启停

            // 运行期事件在规格行状态字上的保留时长: 到点回到"运行中" (见 ShowRunStateNote)。
            // 6s: 水位监控默认 30s 一条, 事件类 (捕获源静默/恢复) 都是偶发 —— 足够读完。
            runNoteTimer = new System.Windows.Forms.Timer { Interval = 6000 };
            runNoteTimer.Tick += (s, e) =>
            {
                runNoteTimer.Stop();
                // 只有仍然运行中才回"运行中": 期间状态若已迁移 (停止/失败), UpdateRunStateLabel 自己会摆
                if (state == AppState.Running) UpdateRunStateLabel(AppState.Running);
            };

            // 批156f: 运行中状态字交替显示 (用户要求"水位数值显示改为数值和状态交替显示",
            // 位置=规格行状态字; 判定词只写判定词)。批156g: 改每 5 秒一跳 (用户要求) ——
            // 判定基于 2.1s 低通平滑水位, 本身就不是实时的, 3s 一拍太赶。批156j: 有水位
            // 读数就只在「数值 → 判定词」两拍间交替, 不再显示「运行中」一拍 (用户要求
            // "有水位的情况下不显示状态"); 读不到水位才显示「运行中」。Running 时由
            // UpdateRunStateLabel 启停。
            runWaterTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            runWaterTimer.Tick += (s, e) => AdvanceWaterCaption();

            // 批157: 连续缩放/显隐后合成位常开的主窗会漏画一小块父窗背景 (标题栏一条或
            // 整片空白透出后面的程序)。停手 90ms 后补刷一次整窗, 既覆盖突发几何变化,
            // 又不会在每一帧缩放里反复摘挂合成位。
            repaintKickTimer = new System.Windows.Forms.Timer { Interval = 90 };
            repaintKickTimer.Tick += (s, e) =>
            {
                repaintKickTimer.Stop();
                ForceRestoreRepaint();
            };

            // ini 写盘 debounce (SaveSettings 同步字典后排队, 300ms 无新变更才落盘)
            saveDebounce = new System.Windows.Forms.Timer { Interval = 300 };
            saveDebounce.Tick += (s, e) =>
            {
                saveDebounce.Stop();
                FlushSettings();
            };

            // 看门狗: 只在运行时判定 (引擎为空/未运行直接返回, 不空转)
            watchTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            watchTimer.Tick += (s, e) => WatchdogTick();

            // 延迟热改的合并窗口: 第一下立即生效 (点箭头要马上听到), 窗口内后续改动攒到
            // 到点用最终值再应用一次 —— 数字框每敲一位都会 ValueChanged, 逐位跳会连成一串"咔"。
            delayHotTimer = new System.Windows.Forms.Timer { Interval = 180 };
            delayHotTimer.Tick += (s, e) =>
            {
                delayHotTimer.Stop();
                // 值已经和链路一致就不必再跑一遍 (前沿那次已经应用过); 这样只点一下箭头
                // 只产生一条日志, 不会多出一条"路由已热更新"。
                if (running && DelayDiffersFromRunning()) ApplyRoutingHot("延迟", false);
            };

            // 休眠唤醒: 等端点恢复再重建, 太早重建大概率失败
            powerTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            powerTimer.Tick += (s, e) =>
            {
                powerTimer.Stop();
                if (!running || exiting) return;
                Log("[恢复] 系统已从休眠唤醒 → 重建音频流");
                RestartEngine();
            };

            // 设备回归监听: 端点消失放弃重建后, 等设备全部回来再自动续播
            deviceReturnTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            deviceReturnTimer.Tick += (s, e) => DeviceReturnTick();

            // 单路端点掉线重试: 整条链路继续跑, 只反复尝试把掉线的那一路装回来
            sinkRetryTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            sinkRetryTimer.Tick += (s, e) => SinkRetryTick();

            // —— 标题栏的五个键挂在窗体上 (不在任何面板里): 它们的坐标系是窗体客户区 ——
            // 最后加 = z-order 最上, 不会被 Dock Fill 的 splitContainer 盖住。
            Controls.AddRange(new Control[] { btnMin, btnMax, btnClose, btnSettings, btnLog, btnTray });

            // 标题栏左侧的小图标: 由窗体图标缩到 16 设计像素 (DrawIcon 不缩放, 得自己生成一个尺寸)
            try
            {
                if (Icon != null) titleBarIcon = new Icon(Icon, Dpi.S(16), Dpi.S(16));
            }
            catch { }

            Load += MainForm_Load;
            FormClosing += MainForm_FormClosing;
        }

        /// <summary>
        /// DPI 放大: 构造期所有控件都按 96 DPI 的设计值摆好, 这里一次性乘上系统缩放系数
        /// (125% → 1.25), 之后的首次布局就按放大后的尺寸算。
        /// <para><b>为什么不用 AutoScaleMode.Dpi</b>: 纯代码构建的窗体没有设计器写入的
        /// AutoScaleDimensions, WinForms 首次布局时会把"设计尺寸"与"当前 DPI"标成同一个值,
        /// 结果一像素都不缩放 (实测: AutoScaleDimensions 被改成 120, 控件仍是 96 的像素值)。</para>
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            Dpi.ScaleForm(this);
            // Form.Scale 会把 SplitContainer.SplitterWidth 再乘一遍系数 (它是属性不是
            // bounds, 没有布局代码事后重设, 只有它被二次放大 —— 实测 1.25 下
            // Dpi.S(6)=8 被乘成 10)。这里在缩放后把设计值重新钉回去。
            splitContainer.SplitterWidth = Dpi.S(SplitterWidthDesign);
            base.OnLoad(e);
            // 缩放之后才知道标题栏的实际高度与按钮尺寸 —— 位置按当前客户区排一次
            // 顺便把最外一圈让给窗体自己 (见下), 两件事都要用缩放后的数值。
            ReserveResizeBorder();
            LayoutCaption();
            SyncCaptionState();
        }

        /// <summary>缩放边框的宽度 (设计像素)。与 <see cref="HitTestCaption"/> 里的 grip 同一支数。</summary>
        const int ResizeBorderDesign = 6;
        /// <summary>分隔条滑带宽度 (设计px)。OnLoad 里 ScaleForm 之后会重新钉一次 ——
        /// SplitterWidth 是属性, 会被 Form.Scale 二次放大 (见 OnLoad 注释)。</summary>
        const int SplitterWidthDesign = 6;   // 布局/命中/收起公式用的缝带宽 (8 物理px) ——
                                             // 批93 起**视觉**只画中间一条细线 (见 OnPaint),
                                             // 缝带上下留浅色; 命中区仍整条 8px, 拖动好抓

        /// <summary>
        /// 把窗口最外一圈让给窗体自己: 拖边缘缩放、Aero Snap、缩放光标全靠它。
        ///
        /// <para><b>为什么必须让出来</b>: 鼠标落在哪个窗口上是由系统按"最深的那层子窗口"判定的。
        /// 内容区 (SplitContainer) 一旦铺满客户区, 边缘那几像素上就是它在接鼠标 —— 它回 HTCLIENT,
        /// 点击便落在内容上, 窗体那套 HitTestCaption 从头到尾没被问过一次 (实测: 边缘按下滑 80px,
        /// 宽度一个像素都不动; 内容内缩 8px 后同一位置立刻拉宽 77px)。</para>
        ///
        /// <para>所以 Padding 不只留标题栏, 左/右/下各再让出一圈。这圈底色与两个面板同为
        /// SystemColors.Control, 看不出接缝; 只有横贯的分隔条会短一截, 由
        /// <see cref="PaintSplitterBleed"/> 补到边。</para>
        /// </summary>
        void ReserveResizeBorder()
        {
            int grip = Dpi.S(ResizeBorderDesign);
            Padding = new Padding(grip, Padding.Top, grip, grip);
        }

        /// <summary>
        /// 批224: DPI 变化后重排主窗口。Dpi.OnDpiChanged 已经把窗体与子控件按 ratio 放大,
        /// 这里把"运行时按 Dpi.S 摆"的那几处用新系数重算 —— 顺序与 OnLoad / MainForm_Load
        /// 一致: 边框 → 分隔条宽度 → 标题栏 → 顶行 → 日志 → 卡片栅格。缓存尺寸要清掉,
        /// 否则 LayoutXxx 以为尺寸没变会跳过。
        /// </summary>
        void OnDpiScaled()
        {
            if (!IsHandleCreated) return;
            splitContainer.SplitterWidth = Dpi.S(SplitterWidthDesign);
            ReserveResizeBorder();
            LayoutCaption();
            SyncCaptionState();
            lastTopPanelSize = Size.Empty;
            lastLogHeaderW = -1;
            LayoutTopRows();
            LayoutLogHeader();
            LayoutLogPanel();
            // 卡片是动态创建的, 内部几何在构造期定死; 按新尺寸整批重建最干净
            // (RebuildCards 内部会再 FitCardWidths 一次)。
            if (cards != null && cards.Count > 0) RebuildCards();
            Invalidate(true);
        }

        /// <summary>
        /// 把分隔条滑带补进左右那一圈让出去的 ResizeBorder 空隙 —— 滑带是上下两块圆角
        /// 矩形面板之间的**缝**, 两端沿窗口边缘外扩成喇叭口 (用户参考图, "圆角弧度跟随
        /// 窗口")。
        /// <para>左右让边里: 先铺浅色底 (面板同支, 覆盖喇叭口外扩的整个高度 —— 拖动后
        /// 旧位置的弧痕也要盖掉), 再用与 NoFocusSplitContainer.OnPaint **同一条**路径
        /// (<see cref="NoFocusSplitContainer.BuildSeamPath"/>, 窗体坐标) 画深带, 裁剪到
        /// 两块让边 —— 只有喇叭口在让边里的部分实际可见, 容器界内的部分由容器自己重画
        /// 盖掉。位置取 Panel1 的下缘, 拖动时跟着走 (SplitterMoved 重画)。</para>
        /// <para>日志面板整体收起后没有滑带, 不再补。</para>
        /// </summary>
        void PaintSplitterBleed(Graphics g)
        {
            if (splitContainer == null || splitContainer.Panel2Collapsed) return;
            int grip = Padding.Left;
            if (grip <= 0) return;

            int y = splitContainer.Top + splitContainer.Panel1.Bottom;
            int h = splitContainer.SplitterWidth;
            float r = NoFocusSplitContainer.SeamRadiusPx;
            int pad = (int)r + 2;               // 喇叭口在带子上/下各外扩 r, 浅底多留 2px 余量
            // 批93: 视觉细线 = 缝带中间 2 物理px (与 NoFocusSplitContainer.OnPaint 同参)
            int linePad = (h - 2) / 2;

            using (var light = new SolidBrush(SystemColors.Control))
            {
                g.FillRectangle(light, 0, y - pad, grip, h + pad * 2);          // 左让边浅底
                g.FillRectangle(light, splitContainer.Right, y - pad, grip, h + pad * 2); // 右让边浅底
            }

            // 缝线路径 (整条, 窗体客户区坐标), 只让左右让边可见:
            // 裁剪矩形在 x=grip / rx 处是硬切 (不走 AA), 容器在自己的 x=0 处接着画同一条
            // 曲线 —— 两侧同色相接, 接缝落在像素边界上不会露缝
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            using (var clip = new Region(new Rectangle(0, y - pad, grip, h + pad * 2)))
            {
                clip.Union(new Rectangle(splitContainer.Right, y - pad, grip, h + pad * 2));
                System.Drawing.Region oldClip = g.Clip;   // 保存绘制区裁剪, 用完还原
                g.Clip = clip;
                using (var path = NoFocusSplitContainer.BuildSeamPath(
                    0f, ClientSize.Width - 1, y + linePad, y + h - linePad, r))
                using (var line = new SolidBrush(NoFocusSplitContainer.SeamLine))
                    g.FillPath(line, path);
                g.Clip = oldClip;
                oldClip.Dispose();
            }
        }

        /// <summary>
        /// 分隔条位置变化的三件事: 补边重画 / 记住日志区"像样"的档位 / 拖到最底直接收起。
        /// <para>拖到最底 = Panel2 高度归零 (Panel2MinSize=0, 分隔条可以一路压到底) ——
        /// 此时按用户要求<b>整体收起</b>日志面板 (Panel2Collapsed, 连同深色缝隙一起消失),
        /// 由标题栏的日志按钮恢复。收起前的档位记在 <see cref="lastLogDist"/>, 恢复时还原。</para>
        /// </summary>
        void OnSplitterMoved()
        {
            InvalidateBleedBand();          // 拖动路径专用: 只失效滑带附近的让边小段 (批79)
            InvalidateSeamZone();
            if (splitContainer == null || splitContainer.Panel2Collapsed) return;
            if (splitContainer.Panel2.Height > Dpi.S(40))
            {
                lastLogDist = splitContainer.SplitterDistance;   // 只记"像样"的档位 (拖动途中 >=40px 的最后一站)
                _lastP2H = splitContainer.Panel2.Height;
            }
            else if (splitContainer.Panel2.Height <= 0 && !_logToggling)
                SetLogPanelVisible(false);                       // 拖到最底 = 日志面板整体隐藏
        }

        /// <summary>日志按钮标题栏提示 (随状态换文案)。</summary>
        string LogTip()
        {
            bool shown = splitContainer != null && !splitContainer.Panel2Collapsed;
            return shown
                ? "隐藏日志面板。\n把分隔条拉到最底也会直接收起。"
                : "显示日志面板。";
        }

        /// <summary>
        /// 日志面板整体开合 (标题栏日志按钮 / 分隔条拉到最底)。
        /// <para>收起用 <see cref="SplitContainer.Panel2Collapsed"/>: 面板与分隔条一起消失。
        /// 窗口跟着开合缩放 (用户批84要求): 收起 → 窗口下缘缩掉日志区+缝隙, 只保留分隔条
        /// 上面的部分 (不含分隔条, 批88补充); 展开 → 在当前窗口高度下方接上分隔条+日志区
        /// (收起期间用户缩放过窗口就以缩放后的尺寸为准, 不强行还原隐藏前大小 —— 批88);
        /// 最大化状态下高度不归我们管, 只收放面板。
        /// 恢复时按收起前定格的日志高度长出面板再落位分隔距离 (没记过就长出默认
        /// "日志区 110 高"), 图标表示<b>点击后的动作</b> (显示中 → 斜杠窗, 收起 → 文字行窗)。</para>
        /// </summary>
        void SetLogPanelVisible(bool show)
        {
            if (splitContainer == null || btnLog == null) return;
            if (show == !splitContainer.Panel2Collapsed)
            {
                btnLog.Glyph = show ? ButtonGlyph.LogOff : ButtonGlyph.LogOn;   // 幂等: 只同步图标 (图标=动作)
                if (tipTop != null) tipTop.SetToolTip(btnLog, LogTip());
                return;
            }
            int sw = splitContainer.SplitterWidth;
            bool canResize = WindowState == FormWindowState.Normal;
            if (!show)
            {
                // 定格要恢复的日志高度: 当前面板像样就用当前值, 否则用最近像样档 (拖到最底
                // 收起时面板已归零, 只能靠 OnSplitterMoved 一路记下的 _lastP2H)
                _logRestoreH = splitContainer.Panel2.Height > Dpi.S(20)
                    ? splitContainer.Panel2.Height
                    : (_lastP2H > 0 ? _lastP2H : Dpi.S(110));
                // **面板高度必须在收起前定格**: Panel2Collapsed=true 后 Panel2.Height
                // 归零, 再读就只有缝隙宽了。(窗口高度不用定格: 展开时按"当前高度 +
                // 日志区+缝隙+底部让边"在下方接上, 见展开分支 —— 收起期间用户没动窗口时
                // 数学上正好还原回收起前高度; 动过就以缩放后的为准, 批88。)
                // 高度用 **Size** 赋值, 不能用 ClientSize: 本窗体是 WS_THICKFRAME +
                // WM_NCCALCSIZE 抹边框的自绘窗体 (客户区恒等于窗口矩形), ClientSize
                // 赋值会按"客户+边框"反算窗口矩形, 真实窗口凭空大 16px, NCCALCSIZE
                // 又把客户区撑满整窗 → 多出的底带/右带没人重绘, 留着缩窗前的旧像素
                // (用户看到的"窗口异常且有残留"), 分隔距离也被钳位漂移 16px
                // 批92: shrink 里加上 **Padding.Bottom** —— 用户量出隐藏后窗口比
                // "分隔条上缘以上的部分"多 ~8px: 那是窗体底部让边 (喇叭口绘制区),
                // 隐藏日志后它不该留在窗口里 (用户: "保留分隔条上面的部分")
                // 批94: 底缘再向下延长到**深色细线的上缘** —— 用户量尺 493 vs 497:
                // 显示态量到的"分隔条"是深色线, 它画在缝带 sr.Top+(sw-2)/2 处 (容器
                // OnPaint 同一公式), 不在缝带最顶上; 原来底缘=缝带上缘, 视觉上差 4px。
                // 少收 lineOff 让窗口底缘正好落在深线上缘 —— 深线以上的浅色间隙属于
                // "分隔条上面的部分", 深线本身仍不包含 (批92 要求不变)。
                int lineOff = (sw - 2) / 2;
                // 批96: 底部让边临时缩到 lineOff —— 窗口底缘=深线上缘 (批94) 时容器高 =
                // winH - padTop - lineOff 才能装下**完整**的 Panel1 (dist)。原来底部让边
                // (8px) 还在, Panel1 被钳到 dist-(padBot-lineOff), 卡片区壳跟着矮 5px,
                // 卡片下方留白比显示态少了一截 (用户量尺 24 vs 20)。收起态缝带/喇叭口
                // 不画, 底部让边没有存在意义; 展开分支原样还回。
                int padBot = Padding.Bottom;                 // 全额让边 (改之前取)
                int p2h0 = splitContainer.Panel2.Height;     // 面板高 (让边一改布局就会重排, 先定格)
                if (canResize)
                    Padding = new Padding(Padding.Left, Padding.Top, Padding.Right, lineOff);
                int shrink = p2h0 + sw + padBot - lineOff;
                splitContainer.Panel2Collapsed = true;
                if (canResize)
                    Size = new Size(Size.Width,
                        Math.Max(Dpi.S(100), Size.Height - shrink));
            }
            else
            {
                // 程序化恢复期间抑制"Panel2.Height<=0 → 自动收起"守卫 (见 _logToggling 注释)
                _logToggling = true;
                try
                {
                    // 窗口在**当前**高度下方接上"分隔条+日志区+底部让边" (面板还收着 →
                    // 布局回调被抑制), 再展开面板、落位分隔距离。收起时窗口缩到了
                    // "深色细线上缘以上" (批92 缩掉底部让边; 批94 少收 lineOff 让底缘
                    // 落在深线上缘), 展开要对称加回同一串, 否则还原后窗口矮一截、
                    // 日志区被压。收起期间用户缩放过窗口就以缩放后的尺寸为准, 不强行
                    // 还原隐藏前大小 (批88); 没动过窗口时数学上正好原样还原。
                    // 用 Size 赋值 (理由见收起分支注释 —— ClientSize 会反算出 +16 边框)
                    int p2h = _logRestoreH > 0 ? _logRestoreH : Dpi.S(110);
                    // 批96: 先把底部让边还回全额 (收起分支临时缩到了 lineOff) —— 展开公式
                    // 按全额让边加回, 缝带/喇叭口的底部绘制区也回来了。收起期间用户缩放过
                    // 窗口同样成立 (让边与窗口大小无关)。
                    int grip = Dpi.S(ResizeBorderDesign);
                    if (Padding.Bottom != grip)
                        Padding = new Padding(Padding.Left, Padding.Top, Padding.Right, grip);
                    if (canResize)
                        Size = new Size(Size.Width,
                            Size.Height + p2h + sw + Padding.Bottom - (sw - 2) / 2);
                    splitContainer.Panel2Collapsed = false;
                    int maxDist = splitContainer.Height - sw - splitContainer.Panel2MinSize;
                    int want = lastLogDist > 0 && lastLogDist <= maxDist
                        ? lastLogDist
                        : Math.Max(0, splitContainer.Height - p2h - sw);
                    try { splitContainer.SplitterDistance = want; } catch { }
                }
                finally
                {
                    if (IsHandleCreated) BeginInvoke((Action)(() => _logToggling = false));
                    else _logToggling = false;
                }
            }
            // 左右让边是窗体自己的绘制区 (喇叭口弧画在那里), 容器收放不会自动失效它:
            // 收起时旧弧没人擦 → 残留; 恢复时若 SplitterDistance 没变 (SplitterMoved
            // 不触发) 没人画 → 圆弧缺失。整条让边失效, 收起由背景填充擦净、恢复由
            // PaintSplitterBleed 重画弧 (用户报告的两个 bug 同根)。
            InvalidateSplitterBleed();
            InvalidateSeamZone();
            UpdateSeamThumb();                      // 批93: 收起藏把手条, 展开摆回缝带中心
            btnLog.Glyph = show ? ButtonGlyph.LogOff : ButtonGlyph.LogOn;
            if (tipTop != null) tipTop.SetToolTip(btnLog, LogTip());
        }

        /// <summary>
        /// 摆分隔条把手条覆盖层 (批93; 批94 改几何): 覆盖层矩形 = **整条缝带段** ——
        /// 高 = SplitterWidth, 宽 = 把手条可视宽 (15%) + 左右抗锯齿余量。它自己复刻
        /// 底下的缝带像素再画抗锯齿胶囊 (见 SeamThumbOverlay)。日志面板收起时整条隐藏。
        /// SplitterMoved / 缩放 / 日志开合都会走到这里。
        /// </summary>
        void UpdateSeamThumb()
        {
            if (seamThumb == null || splitContainer == null) return;
            bool show = !splitContainer.Panel2Collapsed && splitContainer.Panel1.Height > 0
                && splitContainer.Width > 0 && splitContainer.Height > 0;
            seamThumb.Visible = show;
            if (!show) return;
            int sw = splitContainer.SplitterWidth;
            int bw = Math.Max(20, splitContainer.Width * 15 / 100);     // 把手条可视宽 (15%, 不含 AA 余量)
            int x = splitContainer.Left + (splitContainer.Width - bw) / 2 - SeamThumbOverlay.AaMargin;
            int y = splitContainer.Top + splitContainer.Panel1.Bottom;  // 缝带上缘 (覆盖层=整条缝带段)
            int w = bw + 2 * SeamThumbOverlay.AaMargin;
            if (seamThumb.Left != x || seamThumb.Top != y || seamThumb.Width != w || seamThumb.Height != sw)
                seamThumb.SetBounds(x, y, w, sw);
        }

        void ToggleLogPanel()
        {
            if (splitContainer == null) return;
            SetLogPanelVisible(splitContainer.Panel2Collapsed);
        }

        void InvalidateSplitterBleed()
        {
            if (splitContainer == null || !IsHandleCreated) return;
            int grip = Padding.Left;
            if (grip <= 0) return;
            // **必须带 invalidateChildren:true**: 窗口失效是逐 HWND 的, 不带的话只失效窗体
            // 自己的表面, 容器 (子窗口) 根本不重画 —— 而滑带正是容器画的。
            Invalidate(new Rectangle(0, 0, grip, ClientSize.Height), true);
            Invalidate(new Rectangle(ClientSize.Width - grip, 0, grip, ClientSize.Height), true);
        }

        int _bleedY = -1;                   // 上次失效的让边滑带 y (客户区); -1 = 未知

        /// <summary>
        /// 让边 (左右两圈) 里只有喇叭口会变, 而**只在滑带附近**: 整高竖带失效会让窗体
        /// 每帧连标题栏、右缘按钮都一起重画 (实时拖动每步一次, 纯浪费还拖慢上屏)。
        /// 这里只失效两圈与"旧∪新滑带横带"的交集 (两小段), 拖动路径专用;
        /// 收起/恢复与松手兜底仍走整高的 <see cref="InvalidateSplitterBleed"/>。
        /// </summary>
        void InvalidateBleedBand()
        {
            if (splitContainer == null || !IsHandleCreated || splitContainer.Panel2Collapsed)
            {
                _bleedY = -1;
                return;
            }
            int grip = Padding.Left;
            if (grip <= 0) return;
            int y = splitContainer.Top + splitContainer.Panel1.Bottom;
            int h = splitContainer.SplitterWidth;
            int pad = (int)NoFocusSplitContainer.SeamRadiusPx + 2;
            int top = _bleedY >= 0 ? Math.Min(_bleedY, y) : y;
            int bottom = _bleedY >= 0 ? Math.Max(_bleedY, y) : y;
            Invalidate(new Rectangle(0, top - pad, grip, bottom - top + h + pad * 2), true);
            Invalidate(new Rectangle(ClientSize.Width - grip, top - pad, grip, bottom - top + h + pad * 2), true);
            _bleedY = y;
        }

        int _seamY = -1;                    // 上次记录的滑带上缘 (客户区 y); -1 = 未知

        /// <summary>
        /// 把滑带经过的整条横带 (旧位置 ∪ 新位置, 含喇叭口外扩) 整体失效。
        /// <para>拖动已是实时落位 (NoFocusSplitContainer.LiveDrag, 原生 XOR 反色预览条
        /// 不再参与), 每次落位靠这里把新旧两站之间的滑带整条重画; DragFeedbackEnd
        /// (松手兜底) 也走这里。</para>
        /// </summary>
        void InvalidateSeamZone()
        {
            if (splitContainer == null || !IsHandleCreated || splitContainer.Panel2Collapsed)
            {
                _seamY = -1;
                return;
            }
            int y1 = splitContainer.Top + splitContainer.Panel1.Bottom;
            int h = splitContainer.SplitterWidth;
            int pad = (int)NoFocusSplitContainer.SeamRadiusPx + 2;
            int top = _seamY >= 0 ? Math.Min(_seamY, y1) : y1;
            int bottom = _seamY >= 0 ? Math.Max(_seamY, y1) : y1;
            // invalidateChildren:true —— 滑带画在容器 (子窗口) 表面上, 窗体级失效不传下去
            // 容器就不重画; SplitContainer 拖动的 XOR 半色调预览条残迹 (25→230, 140→115)
            // 正是靠这里整条盖掉 (详见 Controls.cs DragFeedbackEnd 注释)。
            Invalidate(new Rectangle(0, top - pad, ClientSize.Width, bottom - top + h + pad * 2), true);
            _seamY = y1;
        }

        // ================= 自绘标题栏 =================
        //
        // 系统标题栏已收掉 (FormBorderStyle.None + WM_NCCALCSIZE 返回 0), 下面这组方法接管了它:
        // 画底与标题、摆四个键、把"拖窗口 / 双击最大化 / 边缘缩放"还给系统。

        /// <summary>
        /// 按客户区宽度摆标题栏的键, 自右向左: [×] [□] [—] | [☰] [日志] [托盘]。
        /// <para>「更多」图标 (原设置齿轮, 用户指定替换) 在最小化**左边**, 它与窗口键组之间
        /// 画一条竖线分隔 (用户指定) —— 功能键与系统键是两类东西。「日志面板」开关在更多
        /// 左边 (用户指定),「收进托盘」再在日志左边 (批101)。系统标题栏里塞不进自定义
        /// 控件, 这也是必须自绘标题栏的原因之一。</para>
        /// </summary>
        void LayoutCaption()
        {
            if (btnClose == null || btnMin == null || btnMax == null || btnSettings == null
                || btnLog == null || btnTray == null) return;

            int h = Padding.Top;                 // 已缩放过的真实高度
            if (h <= 0) return;
            int w = ClientSize.Width;
            int bw = Dpi.S(46);                  // 窗口键宽 (46@96dpi)
            // 批104: 用户要求「收托盘/日志/更多」大小看齐「最小化/最大化/关闭」——
            // 三个功能键不再用 26 设计px 的小方块, 与系统键同宽 bw、同高 h(整条标题栏),
            // 图标仍按各自几何居中绘制, 不会跟着拉变形。
            int sw = bw;
            int gap = Dpi.S(14);                 // 图标与最小化之间的缝, 正中画竖线分隔 (原 6px 无分隔线)

            // 整组从右往左排, 左端用 max(0) 兜底: 窗口被拖到比这组键还窄时, 键退成贴左,
            // 至少图标与最小化还在窗内 (拖动、缩放、关闭都还能用), 而不是整组飘到窗口外。
            int need = sw * 3 + gap + bw * 3;
            int left = Math.Max(0, w - need);

            btnTray.SetBounds(left, 0, sw, h);
            btnLog.SetBounds(left + sw, 0, sw, h);
            btnSettings.SetBounds(left + sw * 2, 0, sw, h);
            btnMin.SetBounds(left + sw * 3 + gap, 0, bw, h);
            btnMax.SetBounds(left + sw * 3 + gap + bw, 0, bw, h);
            btnClose.SetBounds(left + sw * 3 + gap + bw * 2, 0, bw, h);
        }

        /// <summary>画标题栏: 底色与内容区同色、无分隔线, 左边图标 + 标题文字。</summary>
        void PaintCaption(Graphics g)
        {
            int h = Padding.Top;
            if (h <= 0) return;

            // 用窗体自己的底色 (默认 SystemColors.Control, 与两个面板一致): 系统换主题/高对比度时
            // 标题栏与内容区仍是一块颜色, 不会一边 Control 一边 Window。
            using (var b = new SolidBrush(BackColor))
                g.FillRectangle(b, 0, 0, ClientSize.Width, h);

            int x = Dpi.S(12);
            if (titleBarIcon != null)
            {
                int isz = Dpi.S(16);
                g.DrawIcon(titleBarIcon, new Rectangle(x, (h - isz) / 2, isz, isz));
                x += isz + Dpi.S(8);
            }

            // 文字止于最左边的那个键 (更多图标) 之前: 窗口拉窄时标题先省略, 不会钻到按钮底下
            int limit = btnSettings != null ? btnSettings.Left - Dpi.S(8) : ClientSize.Width - Dpi.S(8);
            var rect = new Rectangle(x, 0, Math.Max(0, limit - x), h);
            TextRenderer.DrawText(g, Text, Font, rect, Color.FromArgb(32, 32, 32),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // 「更多」图标与窗口键组之间的竖线分隔 (用户指定): 画在两者之间那道缝的正中。
            // 高度取标题栏的约四成, 上下都不顶到边 —— 是"分隔符"不是"分栏线"。
            if (btnSettings != null && btnMin != null && btnSettings.Right < btnMin.Left)
            {
                int dx = (btnSettings.Right + btnMin.Left) / 2;
                int dh = Dpi.S(14);
                using (var pen = new Pen(Color.FromArgb(203, 203, 200), 1f))
                    g.DrawLine(pen, dx, (h - dh) / 2, dx, (h + dh) / 2);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            PaintCaption(e.Graphics);
            PaintSplitterBleed(e.Graphics);
        }

        // —— 还原尺寸的一次性钳制 ——
        // 系统在"最大化 → 还原"时按"窗口带边框"的假设反算窗口矩形, 每次多加 16px (125% 下),
        // 最大化还原两轮就能看出窗口一圈圈变大。这里记住离开正常态时的矩形, 还原时摆回去。
        Rectangle normalBounds = Rectangle.Empty;
        FormWindowState lastWindowState = FormWindowState.Normal;
        bool clampingBounds;            // 防重入: 自己在 OnResize 里改尺寸会再触发一次 OnResize
        // 批113: 从最小化恢复后 1 秒内的"补算观察窗"起始 tick (-1 = 关闭)。恢复后系统/
        // WinForms 还会异步补一次边框尺寸 (+16), 那一跳晚一拍才来 (探针实测 ~50ms),
        // 在 WM_WINDOWPOSCHANGING 里按观察窗拦下 (见 WndProc), DWM 合成前就归位。
        int watchRestoreTicks = -1;

        // 批131: 缩放防闪合成开关的诊断计数 (探针读)。
        internal int resizeGuardBegins, resizeGuardEnds;
        internal int resizeDepth;   // 批132: ENTER/EXIT 配对深度 (EXIT 后可能紧接新一轮 ENTER)
        internal int restoreRepaints;  // 批152: 最小化恢复强刷次数 (探针读)
        internal bool ResizeComposited { get { return IsHandleCreated && ResizeFlickerGuard.IsComposited(Handle); } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampRestoredBounds();
            LayoutCaption();
            SyncCaptionState();
            KickRepaint();   // 批157: 连续缩放停手后补一帧整窗背景
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) ForceRestoreRepaint();   // 批157: 显隐切换当帧补背景, 不等 debounce
        }

        void KickRepaint()
        {
            if (repaintKickTimer == null) return;
            repaintKickTimer.Stop();
            repaintKickTimer.Start();
        }

        /// <summary>
        /// 从最大化/最小化回到正常态时, 把窗口尺寸按记下的矩形摆正。
        /// <para>时序是这里唯一要注意的: 还原时<b>先</b>按正确尺寸给我们一次 WM_SIZE (875x1000),
        /// <b>随后</b> WinForms 又照"窗口带边框"反算了一遍, 再加 16px (125% 下) 补一次
        /// —— 那一跳在我们的 OnResize 之后。所以校正必须排到下一轮消息里做, 否则改了也被盖掉。</para>
        /// <para>用户后来自己拖边缘时不会触发这段: 那时 <c>lastWindowState</c> 早已是 Normal。</para>
        /// </summary>
        void ClampRestoredBounds()
        {
            FormWindowState st = WindowState;
            if (st == FormWindowState.Normal && !clampingBounds)
            {
                if (lastWindowState != FormWindowState.Normal && !normalBounds.IsEmpty)
                {
                    // 恢复瞬间: 批157 —— 最小化/最大化还原都开观察窗拦系统补算的 +16px。
                    // 最大化还原原来只走下面的 BeginInvoke 下一轮改回, 但 1511 行那句
                    // "连续记录 normalBounds" 会把补算的 +16 跳当成新基准记下来, 下一轮
                    // 还原的 target 就带上了它 —— 探针实测每轮 max/restore 尺寸 +16 累积
                    // (868→884→900)。统一开观察窗, 在 WM_WINDOWPOSCHANGING 落地前拦掉。
                    bool fromMin = lastWindowState == FormWindowState.Minimized;
                    watchRestoreTicks = Environment.TickCount;
                    // 批152: 常开 WS_EX_COMPOSITED 时恢复那一帧只有子控件重画, 父窗口/容器
                    // 背景的 WM_PAINT 没来 → 窗口空白处透出后面的程序。排队强刷整窗一次。
                    if (fromMin)
                    {
                        ForceRestoreRepaint();
                    }
                    Size target = normalBounds.Size;
                    if (Bounds.Size != target)
                    {
                        if (lastWindowState == FormWindowState.Minimized)
                        {
                            // 首拍尺寸就错的平台兜底: 同步改回 (与补算同处一轮消息)。
                            clampingBounds = true;
                            try { Bounds = new Rectangle(Bounds.Location, target); }
                            finally { clampingBounds = false; }
                        }
                        else
                        {
                            // 最大化还原: 补算发生在我们 OnResize **之后的同一流程里**,
                            // 同步改会被盖掉, 只能排下一轮消息再做 (原有行为)。
                            try
                            {
                                BeginInvoke((Action)(() =>
                                {
                                    if (WindowState != FormWindowState.Normal || clampingBounds) return;
                                    if (Bounds.Size == target) return;
                                    clampingBounds = true;
                                    try { Bounds = new Rectangle(Bounds.Location, target); }
                                    finally { clampingBounds = false; }
                                    normalBounds = Bounds;
                                }));
                            }
                            catch (InvalidOperationException) { }   // 句柄已销毁 (正在关窗): 无所谓
                        }
                    }
                }
                else if (watchRestoreTicks >= 0 && Environment.TickCount - watchRestoreTicks > 1000)
                {
                    watchRestoreTicks = -1;   // 观察窗超时关闭: 之后用户手动改尺寸不再受干预
                }
                // 连续记录: 用户拖动边缘时这里一直在更新。但还原观察窗内系统还会补一次
                // +16px 的边框尺寸, 那一跳不是用户意图, 记下来就成了下一轮还原的错误基准
                // (批157 尺寸漂移的根因)。观察窗内交给 WM_WINDOWPOSCHANGING 拦 + 下面
                // BeginInvoke 改回, 这里不记。
                if (watchRestoreTicks < 0) normalBounds = Bounds;
            }
            else
            {
                watchRestoreTicks = -1;     // 离开正常态: 观察窗关闭
            }
            lastWindowState = st;
        }

        /// <summary>
        /// 恢复显示后的整窗补刷 (批152 最小化恢复 / 批157 托盘恢复共用)。
        /// 合成位常开时恢复帧只合成子控件、父窗背景的 WM_PAINT 被 DWM 跳过, 窗口空白处
        /// 就会透出后面的程序。短暂摘掉合成位走一次普通逐 HWND 绘制, 再挂回去 ——
        /// 批134 "动态改不生效" 指的是缩放防闪, 这里只用一次强刷, 不依赖它持续生效。
        /// </summary>
        internal void ForceRestoreRepaint()
        {
            if (!IsHandleCreated || IsDisposed) return;
            if (repaintKickTimer != null) repaintKickTimer.Stop();   // 立即补过了, 不再排队重复的一帧
            restoreRepaints++;
            BeginInvoke((Action)(() =>
            {
                try
                {
                    if (IsDisposed || WindowState != FormWindowState.Normal) return;
                    ResizeFlickerGuard.ForceFullRepaint(Handle);
                }
                catch { }
            }));
        }

        /// <summary>最大化/还原键的字形与可访问名跟着窗口状态走; 顺带更新圆角偏好。</summary>
        void SyncCaptionState()
        {
            if (btnMax == null) return;
            bool max = WindowState == FormWindowState.Maximized;
            btnMax.Glyph = max ? CaptionGlyph.Restore : CaptionGlyph.Maximize;
            btnMax.AccessibleName = max ? "向下还原" : "最大化";
            if (tipTop != null)
                tipTop.SetToolTip(btnMax, max ? "向下还原" : "最大化");
            ApplyWindowFrame();
        }

        void ToggleMaximize()
        {
            WindowState = WindowState == FormWindowState.Maximized
                ? FormWindowState.Normal
                : FormWindowState.Maximized;
        }

        /// <summary>
        /// 最大化边界与 Win11 圆角。
        /// <para><b>最大化边界</b>由 WM_GETMINMAXINFO 直接接管 (见 WndProc): 那里拿到的是
        /// "系统打算给多大"的第一手数值, 不再走 MaximizedBounds 这条 WinForms 的中间层。</para>
        /// <para>圆角: 常态圆角、最大化方角 —— 最大化时若还圆角, 四角会透出桌面。</para>
        /// </summary>
        void ApplyWindowFrame()
        {
            if (!IsHandleCreated) return;

            // DWMWA_WINDOW_CORNER_PREFERENCE = 33; 1 = 不要圆角, 2 = 圆角
            try
            {
                int pref = WindowState == FormWindowState.Maximized ? 1 : 2;
                DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
            }
            catch { }   // Windows 10 没有这个属性: 调用失败即可, 窗口保持方角

            // 保留 WS_THICKFRAME 之后, 系统会给窗口描一圈 1px 的边线 (颜色随主题/强调色变,
            // 深浅还不一致)。它与卡片描边不是同一支色, 看着像"窗口外框是别人画的"。
            // DWMWA_BORDER_COLOR = 34: 按设计里的卡片描边 (203,208,216) 指定, 边缘才同一套。
            try
            {
                int line = unchecked((int)0x00D8D0CB);   // COLORREF = 0x00BBGGRR
                DwmSetWindowAttribute(Handle, 34, ref line, sizeof(int));
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);


        // —— 第 998 行起: 窗口几何的三处接管 ——
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct POINT { public int x, y; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MINMAXINFO
        {
            public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int left, top, right, bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor, rcWork;
            public int dwFlags;
        }

        // 批113: 最小化恢复后的补算跳变要在 SetWindowPos 落地前拦下 (WM_WINDOWPOSCHANGING)
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct WINDOWPOS
        {
            public IntPtr hwnd, hwndInsertAfter;
            public int x, y, cx, cy, flags;
        }
        const int SWP_NOSIZE = 0x0001;
        const int WM_WINDOWPOSCHANGING = 0x0046;
        const int WM_ENTERSIZEMOVE = 0x0231;

        // 批152: 最小化恢复后的整窗强制重绘所需的 RedrawWindow 标志。
        // 常开 WS_EX_COMPOSITED 时恢复那一帧 DWM 只合成子控件, 父窗口/容器背景的
        // WM_PAINT 被跳过 —— 窗口空白处就会透出后面的程序 (见 ClampRestoredBounds)。
        const uint RDW_INVALIDATE = 0x0001;
        const uint RDW_ERASE = 0x0004;
        const uint RDW_ALLCHILDREN = 0x0080;
        const uint RDW_UPDATENOW = 0x0100;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        const int MONITOR_DEFAULTTONEAREST = 2;

        // 窗口样式位 (Win32 常量, 只在本文件用)
        const int WS_CAPTION = 0x00C00000;
        const int WS_THICKFRAME = 0x00040000;
        const int WS_MINIMIZEBOX = 0x00020000;
        const int WS_MAXIMIZEBOX = 0x00010000;
        const int WS_SYSMENU = 0x00080000;

        const int WM_NCCALCSIZE = 0x0083;
        const int WM_GETMINMAXINFO = 0x0024;
        const int WM_NCHITTEST = 0x0084;
        const int WM_NCACTIVATE = 0x0086;
        const int WM_NCPAINT = 0x0085;

        const int HTCLIENT = 1;
        const int HTCAPTION = 2;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTBOTTOM = 15;
        const int HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // 边框样式位**必须留着** (WS_CAPTION | WS_THICKFRAME): 它们不只是"画一条框",
                // 还是系统计算窗口几何的依据 —— 最大化矩形 = 工作区 + 两侧边框、还原尺寸同一条公式、
                // 边缘缩放与 Aero Snap 的热区。以前把这两个删掉, 系统那些算法就全部失配
                // (最大化多 18px、还原大一圈), 只能靠手写 hit-test 与尺寸补偿去追 —— 追不平。
                //
                // 现在的分工是 QQ 音乐/Chrome 那套: **边框留着, 只是不画**。客户区照旧盖满整窗
                // (见 WM_NCCALCSIZE), 那条 8px 边框被我们的绘制吃掉, 用户看不到; 但系统算几何时
                // 它依然存在, 于是最大化的客户区正好等于工作区, 边框落在屏幕外。
                // 只留 WS_THICKFRAME, 不要 WS_CAPTION:
                // THICKFRAME 是"窗口几何按边框算"的那一位 (最大化矩形 = 工作区 + 边框、Snap 热区、
                // 边缘缩放), 必须留着; CAPTION 则会让系统在最大化时**多减一条标题栏高度** ——
                // 实测客户区比工作区矮 29px。标题栏由我们自己画, 不需要系统那一位。
                cp.Style |= WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
                // 批134: 创建时开合成双缓冲 —— 缩放时日志/列表/滑条仍逐帧实时重绘,
                // 只是整窗合成后一次上屏; 替代批133 的 WM_SETREDRAW 冻结 (已撤销)。
                cp.ExStyle |= ResizeFlickerGuard.WS_EX_COMPOSITED;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            // 批224: 运行中改缩放 / 跨不同缩放的显示器 → 系统给每个顶层窗口发 WM_DPICHANGED。
            // 先更新全局系数 + 增量缩放窗体, 再重排所有按 Dpi.S 摆的运行时布局。
            if (Dpi.HandleDpiChanged(this, ref m, OnDpiScaled)) return;

            // 客户区盖满整个窗口, 标题栏与边框一条都不留 —— 全部由 PaintCaption 自己画。
            // wParam=0 的那次是"算窗口矩形"的询问, 必须照常走 (返回 0 会破坏坐标)。
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                m.Result = IntPtr.Zero;
                return;
            }

            // NC 区的绘制一律不让系统动手。
            //
            // <para><b>为什么必须拦</b>: 窗口一旦失去激活 (打开设置页这类模态框、切到别的程序),
            // 系统会照"这窗口有标题栏"的老规矩把标题条画一遍 —— Aero 的浅蓝渐变 + 三个带方框的
            // 系统键, 直接盖在我们的自绘标题栏上, 而且**不会自己消失** (它画在窗口表面, 我们这边
            // 没人再重绘那一条)。用户看到的就是"打开设置后标题栏变了"。</para>
            //
            // 自绘边框的窗口都这么处理: WM_NCACTIVATE 回 TRUE 表示"激活状态我收到了, 但别画",
            // WM_NCPAINT 回 0 表示"NC 区没有要画的东西"。标题栏仍由 PaintCaption 画 —— 顺便
            // 重绘一次, 把上次可能残留的痕迹盖掉。
            if (m.Msg == WM_NCACTIVATE)
            {
                m.Result = (IntPtr)1;
                Invalidate(new Rectangle(0, 0, ClientSize.Width, Padding.Top));
                return;
            }
            if (m.Msg == WM_NCPAINT)
            {
                m.Result = IntPtr.Zero;
                return;
            }

            // 批113: 从最小化恢复后的 1 秒观察窗里, 拦下 WinForms/系统补算的边框尺寸 (+16) ——
            // 在 SetWindowPos 落地前把 cx/cy 改回记下的正常矩形, DWM 不会合成到错误尺寸,
            // 恢复时不再"先弹大再缩回"地闪。用户一旦开始拖动/缩放 (ENTERSIZEMOVE) 立即放行。
            if (m.Msg == WM_WINDOWPOSCHANGING && watchRestoreTicks >= 0
                && WindowState == FormWindowState.Normal && !normalBounds.IsEmpty)
            {
                var wp = (WINDOWPOS)System.Runtime.InteropServices.Marshal.PtrToStructure(
                    m.LParam, typeof(WINDOWPOS));
                if ((wp.flags & SWP_NOSIZE) == 0
                    && (wp.cx != normalBounds.Width || wp.cy != normalBounds.Height))
                {
                    wp.cx = normalBounds.Width;
                    wp.cy = normalBounds.Height;
                    System.Runtime.InteropServices.Marshal.StructureToPtr(wp, m.LParam, false);
                }
            }
            if (m.Msg == WM_ENTERSIZEMOVE)
            {
                watchRestoreTicks = -1;     // 用户手动拖动/缩放开始: 关观察窗
                resizeDepth++;
                ResizeFlickerGuard.Begin(Handle);   // 批131/134: 合成常开, 仅计数
                resizeGuardBegins++;
            }
            bool exitResize = m.Msg == 0x0232 /* WM_EXITSIZEMOVE */;
            if (exitResize)
            {
                resizeGuardEnds++;
                if (resizeDepth > 0) resizeDepth--;
            }

            // "最大化能占多大"由我们说了算: 系统默认给的是**工作区 + 两侧边框**
            // (那是留给不可见边框的位置), 而我们的边框已经被绘制吃掉, 照单全收就会
            // 比屏幕大一圈、底边压住任务栏。这里直接把它按到工作区上。
            //
            // 这一句是"保留 WS_THICKFRAME"的全部代价 —— 换成上一版删掉边框的做法,
            // 这笔账确实不用付, 但 Snap / Win+方向键 / 系统阴影也就一起没了。
            if (m.Msg == WM_GETMINMAXINFO)
            {
                base.WndProc(ref m);
                var mmi = (MINMAXINFO)System.Runtime.InteropServices.Marshal.PtrToStructure(
                    m.LParam, typeof(MINMAXINFO));
                var mi = new MONITORINFO
                {
                    cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO))
                };
                IntPtr mon = MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST);
                if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
                {
                    mmi.ptMaxPosition.x = mi.rcWork.left;
                    mmi.ptMaxPosition.y = mi.rcWork.top;
                    mmi.ptMaxSize.x = mi.rcWork.right - mi.rcWork.left;
                    mmi.ptMaxSize.y = mi.rcWork.bottom - mi.rcWork.top;
                    System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, m.LParam, false);
                }
                return;
            }

            base.WndProc(ref m);

            // 批131/134: EXIT 后补一次整窗重画, 排在 WM_SIZE 派发的布局回调之后
            // (Recalc/FitCardWidths/FireSettled 都是 BeginInvoke)。合成位创建时常开,
            // 不再撤销; 子控件也不再被 WM_SETREDRAW 冻结, 全程实时渲染。
            if (exitResize && IsHandleCreated)
            {
                BeginInvoke((Action)(() =>
                {
                    try
                    {
                        if (IsDisposed || resizeDepth > 0) return;
                        ResizeFlickerGuard.End(Handle);
                        Invalidate(true);
                    }
                    catch { }
                }));
            }

            // 系统在 NC 区缺失时把所有点都当客户区。这里把它掰回来:
            // 边缘 → 缩放热区, 标题栏空白 → 可拖动 (双击自动最大化、右键系统菜单一并回来)。
            if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT)
            {
                var cursor = new Point((short)(m.LParam.ToInt64() & 0xFFFF),
                                       (short)((m.LParam.ToInt64() >> 16) & 0xFFFF));
                m.Result = (IntPtr)HitTestCaption(PointToClient(cursor));
            }
        }

        /// <summary>窗口左上角起算的点 → 命中码。按钮区域返回 HTCLIENT, 让控件自己收点击。</summary>
        int HitTestCaption(Point p)
        {
            int w = ClientSize.Width, h = ClientSize.Height;

            // 边缘缩放: 最大化时不该有 (那时没有"边框"可拖)
            if (WindowState != FormWindowState.Maximized)
            {
                int grip = Dpi.S(6);
                bool left = p.X < grip, right = p.X >= w - grip;
                bool top = p.Y < grip, bottom = p.Y >= h - grip;
                if (top && left) return HTTOPLEFT;
                if (top && right) return HTTOPRIGHT;
                if (bottom && left) return HTBOTTOMLEFT;
                if (bottom && right) return HTBOTTOMRIGHT;
                if (left) return HTLEFT;
                if (right) return HTRIGHT;
                if (top) return HTTOP;
                if (bottom) return HTBOTTOM;
            }

            if (p.Y < Padding.Top)
            {
                // 落在键上就交还给控件 (否则 HTCAPTION 会把点击吞掉, 键按不动)
                foreach (var c in new Control[] { btnMin, btnMax, btnClose, btnSettings, btnLog, btnTray })
                    if (c != null && c.Visible && c.Bounds.Contains(p)) return HTCLIENT;
                return HTCAPTION;
            }

            return HTCLIENT;
        }

        void SetAppState(AppState s)
        {
            // R-07: 四条恢复路径 (整链路重建 / 单路重建 / 端点回归轮询 / 看门狗) 都从这里改状态,
            // 但"哪些迁移允许"从来没有集中表达过。这里只判不拦 —— 越界说明两套恢复逻辑同时对同一条
            // 链路动手, 记下来供排查; 真去拦的代价 (恢复路径被冻住、界面卡在"启动中") 比记错大得多。
            AppState prev = state;
            if (!AppStateMachine.CanTransition(prev, s))
                Log("[警告] 状态迁移越界: " + AppStateMachine.Text(prev) + " → " + AppStateMachine.Text(s) +
                    "（不在允许集合内；通常意味着两条恢复路径同时对同一条链路动手）");
            state = s;

            // 分流运行期间阻止系统空闲待机 (Modern Standby / S0 低功耗):
            // 分流器在源静音时渲染的是静音, 系统不会因此阻止待机 → 整机挂起时 USB 音频端点
            // 一并挂起, 唤醒后端点病态 (水位堆积震荡/僵尸无声), 且 Modern Standby 的部分挂起
            // 不触发 PowerModes.Resume, "唤醒重建"逻辑抓不到。进程退出会自动清除该状态。
            if (s == AppState.Running) SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
            else SetThreadExecutionState(ES_CONTINUOUS);

            string txt;
            switch (s)
            {
                case AppState.Starting: txt = "启动中..."; break;
                case AppState.Running: txt = "运行中"; break;
                case AppState.Stopping: txt = "正在停止..."; break;
                case AppState.Stopped: txt = "已停止"; break;
                case AppState.Failed: txt = "启动失败(见日志)"; break;
                default: txt = "就绪"; break;
            }
            // 状态不再常驻在按钮旁 (那一行已让给规格行)。改为"变化时写一条日志":
            // 只在真正的迁移时记 —— 四条恢复路径会反复 SetAppState 同一个状态, 无条件写会刷屏。
            // 点击「开始分流」后日志第一行就是 [状态] 启动中..., 信息量与原标签相同且可回溯。
            if (prev != s) Log("[状态] " + txt);

            running = (s == AppState.Running);
            UpdateStartButton(s);
            UpdateRunStateLabel(s);
            ApplyUiLock();

            // 数值标签: 仅分流运行中(双向绑定生效)为黑, 其余灰色表示无效
            SetVolumeBindVisual(running);

            if (trayIcon != null) trayIcon.Text = "音频分流 - " + txt;

            // 水位监控仅运行时按间隔跑, Ready/Stopped 或间隔0=不跑 (防空转)
            SyncWaterTimer();
        }

        /// <summary>
        /// 「开始分流」图标按钮的图形与配色。四个状态各一套 (图形与文字色一起读出链路在干什么)：
        /// <list type="bullet">
        /// <item>默认 (Ready/Stopped/Failed): 蓝 ▶ —— 可以开始</item>
        /// <item>启动中 (Starting): 蓝灰转环 —— 正在建链路，不可点</item>
        /// <item>运行中 (Running): 红 ■ + 呼吸光环 —— 点击即停止</item>
        /// <item>正在停止 (Stopping): 浅红转环 —— 正在拆链路，不可点</item>
        /// </list>
        /// <para>Text 仍随状态更新: 控件不再画文字, 但屏幕阅读器 / 探针 / 无障碍语义靠它。
        /// 颜色过渡由 <see cref="StartButton.BeginTint"/> 做 220ms 渐变; 过渡态被
        /// <see cref="ApplyUiLock"/> 置为不可点, 图标自动混白 30% —— "变淡 = 不可点"。</para>
        /// </summary>
        void UpdateStartButton(AppState s)
        {
            switch (s)
            {
                case AppState.Starting:
                    btnStart.Text = "启动中…";
                    // 比默认蓝更深更灰: 过渡态会被自动淡化 30%, 基准色太浅的话淡完就快看不见了
                    SetStartTint(Color.FromArgb(0x47, 0x68, 0x8C));
                    btnStart.Mode = StartButtonMode.Working;
                    break;
                case AppState.Stopping:
                    btnStart.Text = "正在停止…";
                    // 比运行中的红浅一档: 运行中全饱和 + 可点, 停止中淡化 + 不可点, 两者叠加后
                    // 明度差已经够大, 不必再换图形语言
                    SetStartTint(Color.FromArgb(0xB4, 0x50, 0x4A));
                    btnStart.Mode = StartButtonMode.Working;
                    break;
                case AppState.Running:
                    btnStart.Text = "停止分流";
                    SetStartTint(Color.FromArgb(0xC4, 0x2B, 0x1C));
                    btnStart.Mode = StartButtonMode.Pulse;
                    break;
                default:
                    btnStart.Text = "开始分流";
                    SetStartTint(Color.FromArgb(0x00, 0x78, 0xD7));
                    btnStart.Mode = StartButtonMode.Idle;
                    break;
            }
            btnStart.Invalidate();
        }

        /// <summary>图标按钮的唯一着色入口: 图标色与悬停垫色同源 (<see cref="StartButton"/>),
        /// 由 BeginTint 渐变过去 (220ms) —— 状态切换的反馈多一层"颜色在流动"的动效。</summary>
        void SetStartTint(Color c)
        {
            btnStart.BeginTint(c);
        }

        /// <summary>
        /// 规格行的运行状态字 (用户指定: 开始分流后**替换掉**声道标注)。链路在途时声道标注
        /// 整个让位 —— 那一行的信息重点变成了"链路现在在干什么", 标注在停止后原样回来
        /// (FlowLayoutPanel 只是隐藏, 内容不重建)。四个在途状态各一行, 颜色与按钮图形同一支:
        /// <list type="bullet">
        /// <item>启动中… / 正在停止…: 蓝灰 / 浅红 (与图标同色)</item>
        /// <item>运行中: 红 —— 与 ■ 图标呼应</item>
        /// <item>启动失败: 浅红 + 指路日志 (按钮此刻已回到蓝色可点态)</item>
        /// </list>
        /// 空闲态 (就绪/已停止) 隐藏状态字、恢复标注。
        /// <para>这是状态字的**唯一权威入口**: 状态迁移时它收回 <see cref="ShowRunStateNote"/>
        /// 的插播 (停掉保留计时器), 事件插播只允许改文字/颜色, 不允许改"谁在场"。</para>
        /// </summary>
        void UpdateRunStateLabel(AppState s)
        {
            if (lblRunState == null) return;
            if (runNoteTimer != null) runNoteTimer.Stop();   // 新的权威文案到场, 插播作废
            string txt; Color c; bool show = true;
            switch (s)
            {
                case AppState.Starting: txt = "启动中…"; c = Color.FromArgb(0x47, 0x68, 0x8C); break;
                case AppState.Running: txt = "运行中"; c = Color.FromArgb(0xC4, 0x2B, 0x1C); break;
                case AppState.Stopping: txt = "正在停止…"; c = Color.FromArgb(0xB4, 0x50, 0x4A); break;
                case AppState.Failed: txt = "启动失败（见日志）"; c = Color.FromArgb(0xB4, 0x50, 0x4A); break;
                default: show = false; txt = ""; c = Color.Gray; break;
            }
            if (!show)
            {
                if (lblRunState.Visible)
                {
                    lblRunState.Visible = false;
                    if (flwSpecChannels != null) flwSpecChannels.Visible = true;   // 标注原样回来 (内容一直都在, 只是藏了)
                }
                if (runWaterTimer != null) runWaterTimer.Stop();   // 非运行态, 交替退场
                return;
            }
            // 批156f: 交替只在 Running 跑。批156l: 相位预置 1 —— 下一拍 (0+1)%2=0
            // 落**数值拍**, 轮番从数值开始; 权威文案落盘后再立即推进 (见函数末尾)。
            if (runWaterTimer != null)
            {
                runWaterTimer.Stop();
                if (s == AppState.Running) { waterShowPhase = 1; runWaterTimer.Start(); }
            }
            lblRunState.Text = txt;
            lblRunState.ForeColor = c;
            if (flwSpecChannels != null && flwSpecChannels.Visible) flwSpecChannels.Visible = false;
            if (!lblRunState.Visible) lblRunState.Visible = true;
            PlaceRunStateLabel();   // 与声道标注同一个居中规则: 换的只是内容, 位置语言不变
            // 批156l: 状态变化 (启动/插播回收) 回到 Running 时**立即推进一拍** ——
            // 有水位读数马上切数值拍, 读不到才落「运行中」兜底, 不再驻留 5 秒红字
            // (用户要求"轮番时不显示运行状态")。插播回收时 runNoteTimer 已停, 让位检查放行。
            if (s == AppState.Running) AdvanceWaterCaption();
        }

        /// <summary>状态字落位: 交给 <see cref="RunNoteLabel.PlaceIn"/> —— 放得下按文字宽
        /// 居中于空地 (与声道标注同一条居中语言), 放不下占满整块空地滚动。窗口缩放时
        /// LayoutTopRows 也会调它 —— 标注和状态字用的是同一块空地, 谁在场谁占。</summary>
        void PlaceRunStateLabel()
        {
            if (lblRunState == null) return;
            int lb = cmbSpec.Right + Dpi.S(8);
            int rb = btnAddOutput.Left - Dpi.S(8);
            lblRunState.PlaceIn(new Rectangle(lb, cmbSpec.Top, Math.Max(0, rb - lb), cmbSpec.Height));
        }

        // 运行期事件插播的两档配色: 事件是"过程信息"不是"状态", 都比"运行中"的红退一档,
        // 眼睛读到的是"运行中, 但有件事值得知道"。
        static readonly Color RunNoteInfo = Color.FromArgb(0x47, 0x68, 0x8C);   // 蓝灰: 与"启动中"同支
        static readonly Color RunNoteWarn = Color.FromArgb(0xB4, 0x7A, 0x28);   // 琥珀: 注意但不报警

        /// <summary>
        /// 运行期事件插播 (用户指定: 日志里的状态也简单显示到声道标注处)。只改状态字的
        /// 文字/颜色, "谁在场"的规则不动 —— 插播时声道标注本来就因 Running 而隐藏;
        /// <see cref="runNoteTimer"/> 到点把它收回"运行中", 状态迁移时 UpdateRunStateLabel
        /// 会立即停掉这个计时器 (权威文案到场, 插播作废)。
        /// </summary>
        void ShowRunStateNote(string txt, Color c)
        {
            if (lblRunState == null || !running || lblRunState.IsDisposed) return;
            if (runWaterTimer != null) runWaterTimer.Stop();   // 批156f: 插播在场, 交替让位 (回收后 UpdateRunStateLabel 重启)
            lblRunState.Text = txt;
            lblRunState.ForeColor = c;
            if (flwSpecChannels != null && flwSpecChannels.Visible) flwSpecChannels.Visible = false;
            if (!lblRunState.Visible) lblRunState.Visible = true;
            PlaceRunStateLabel();
            runNoteTimer.Stop();
            runNoteTimer.Start();
        }

        // ---- 批156f: 状态字交替显示的判定与文案 (静态: 判据与日志告警同源, 探针可直接反射断言) ----

        /// <summary>
        /// 水位判定词 (单路) —— % 档口来自显示标尺 (批156h, 词与 % 必须自洽):
        /// &lt; 60% 偏低 / 60%–140% 健康 / &gt; 140% 堆积; underrun 参数传**距上一拍的
        /// 新增欠载** (批156i: 累计计数只增不减, 直接判会让「欠载(100%)」永久挂着),
        /// 新增 &gt; 0 → 欠载。静态: 探针可直接反射断言阈值。
        /// </summary>
        internal static string WaterVerdict(int regMs, int targetMs, long underrun)
        {
            if (targetMs <= 0) return "健康";
            if (underrun > 0) return "欠载";
            if ((long)regMs * 10 < (long)targetMs * 6) return "偏低";     // < 60%
            if ((long)regMs * 10 > (long)targetMs * 14) return "堆积";    // > 140%
            return "健康";                                                // 60%–140%
        }

        static string WaterPct(int regMs, int targetMs)
        {
            return targetMs <= 0 ? "--" : ((int)Math.Round(regMs * 100.0 / targetMs)).ToString();
        }

        /// <summary>批156g→i: 水位数值拍**单路**条目 (用户要求去掉占比): 79/80ms。</summary>
        internal static string WaterValueItem(int regMs, int targetMs)
        {
            return targetMs <= 0 ? "--" : regMs + "/" + targetMs + "ms";
        }

        /// <summary>批156g: 水位判定词拍**单路**条目: 健康(60%) —— 判定词 + 占比。</summary>
        internal static string WaterVerdictItem(int regMs, int targetMs, long underrun)
        {
            return WaterVerdict(regMs, targetMs, underrun) + "(" + WaterPct(regMs, targetMs) + "%)";
        }

        /// <summary>
        /// 两拍交替推进 (runWaterTimer.Tick, 5s 一拍): 有水位读数时在 水位数值 (蓝灰,
        /// 逐设备: 水位 [1] 79/80ms [0] 80/80ms) → 判定词 (逐设备: [1] 健康(99%);
        /// 颜色按最差一路: 欠载红 / 偏低·堆积琥珀 / 健康蓝灰) 之间交替 —— **不再显示
        /// 「运行中」一拍** (批156j, 用户要求"有水位的情况下不显示状态")。引擎读不到
        /// 读数 (无设备/链路拆除) 才显示「运行中」。欠载按**增量**判 (批156i, 用户指出
        /// 累计计数让「欠载(100%)」永久挂着跟 % 对不上): 距上一拍有新增欠载才算欠载
        /// 一拍, 否则按 % 档口判。插播在场时让位。日志里的水位行与此互不相连。
        /// </summary>
        void AdvanceWaterCaption()
        {
            if (lblRunState == null || lblRunState.IsDisposed) return;
            if (state != AppState.Running || engine == null) return;         // 计时器应已停, 双保险
            if (runNoteTimer != null && runNoteTimer.Enabled) return;        // 插播在场, 让位
            string txt; Color c;
            List<AudioEngine.WaterReading> readings;
            if (!engine.TryWaterReadings(out readings) || readings.Count == 0)
            {
                waterShowPhase = 0;
                txt = "运行中"; c = Color.FromArgb(0xC4, 0x2B, 0x1C);
            }
            else
            {
                waterShowPhase = (waterShowPhase + 1) % 2;   // 0=数值 1=判定词
                // 每路欠载增量: provider 的 UnderrunSamples 是累计值 (只增不减), 直接拿它
                // 判会让一次历史毛刺永久显示「欠载」。首拍只挂账不判; 链路重建计数清零时归零重挂。
                if (lastWaterUnder == null || lastWaterUnder.Count != readings.Count)
                {
                    lastWaterUnder = new List<long>(readings.Count);
                    for (int i = 0; i < readings.Count; i++) lastWaterUnder.Add(readings[i].Underrun);
                }
                long[] underDelta = new long[readings.Count];
                for (int i = 0; i < readings.Count; i++)
                {
                    long cur = readings[i].Underrun;
                    underDelta[i] = cur >= lastWaterUnder[i] ? cur - lastWaterUnder[i] : 0;
                    lastWaterUnder[i] = cur;
                }
                if (waterShowPhase == 0)
                {
                    var parts = new System.Text.StringBuilder("水位");
                    for (int i = 0; i < readings.Count; i++)
                        parts.Append(' ').Append(readings[i].Label).Append(' ')
                             .Append(WaterValueItem(readings[i].RegMs, readings[i].TargetMs));
                    txt = parts.ToString();
                    c = RunNoteInfo;
                }
                else   // waterShowPhase == 1: 判定词拍
                {
                    var parts = new System.Text.StringBuilder("水位");
                    int worst = 0;   // 0=健康 1=偏低/堆积 2=欠载 —— 颜色按最差一路
                    for (int i = 0; i < readings.Count; i++)
                    {
                        string v = WaterVerdict(readings[i].RegMs, readings[i].TargetMs, underDelta[i]);
                        parts.Append(' ').Append(readings[i].Label).Append(' ')
                             .Append(WaterVerdictItem(readings[i].RegMs, readings[i].TargetMs, underDelta[i]));
                        if (v == "欠载") worst = Math.Max(worst, 2);
                        else if (v == "偏低" || v == "堆积") worst = Math.Max(worst, 1);
                    }
                    txt = parts.ToString();
                    c = worst == 2 ? Color.FromArgb(0xC4, 0x2B, 0x1C)
                      : worst == 1 ? RunNoteWarn
                      : RunNoteInfo;
                }
            }
            lblRunState.Text = txt;
            lblRunState.ForeColor = c;
            PlaceRunStateLabel();
        }

        /// <summary>
        /// 日志 → 状态字的插播桥 (在 <see cref="Log"/> 里对 <c>[状态]</c> 条目调用)。
        /// 状态机迁移的那六条不插 —— UpdateRunStateLabel 是它们的唯一入口, 这里再插一遍
        /// 只会跟权威文案打架; 只补**运行期事件**: 捕获源静默/恢复、水位恢复。周期水位行
        /// (批156l) 不插播 —— 它有独立的水位间隔, 不能去打断状态字自己的 5 秒轮番。
        /// </summary>
        void MirrorRunStateEvent(string body)
        {
            string txt; Color c;
            if (body.StartsWith("捕获源暂无数据"))
            {
                txt = "捕获源暂无数据，输出待命"; c = RunNoteWarn;
            }
            else if (body.StartsWith("捕获源恢复数据"))
            {
                // "捕获源恢复数据（此前静默约 12 秒）" → 保住时长, 它是唯一有信息量的部分
                txt = "捕获源已恢复（静默" + After(body, "约 ", " ") + "秒）";
                c = RunNoteInfo;
            }
            else if (body.StartsWith("缓冲水位已恢复"))
            {
                // "缓冲水位已恢复: 62ms / 目标 120ms" → "水位已恢复 62ms"
                txt = "水位已恢复 " + FirstMs(body); c = RunNoteInfo;
            }
            // 批156l: 周期性水位行 ("缓冲水位 调节…") **不再插播** —— waterTimer 每 N 秒
            // 写一条, 间隔小时会把规格行状态字的数值↔判定词轮番打得七零八落 (用户要求
            // "水位间隔不要影响标注那里的水位")。水位数值/判定轮番走自己的 5 秒拍,
            // 与水位间隔彻底无关; 状态字只认事件性变化 (上面"已恢复"/捕获源静默等)。
            else return;
            ShowRunStateNote(txt, c);
        }

        /// <summary>取字符串里第一个 "Nms"。</summary>
        static string FirstMs(string s)
        {
            int i = s.IndexOf("ms", StringComparison.Ordinal);
            while (i > 0 && (i < 1 || !char.IsDigit(s[i - 1]))) 
            {
                i = s.IndexOf("ms", i + 1, StringComparison.Ordinal);
                if (i < 0) break;
            }
            if (i <= 0) return "";
            int j = i - 1;
            while (j > 0 && (char.IsDigit(s[j - 1]) || s[j - 1] == '.')) j--;
            return s.Substring(j, i - j) + "ms";
        }

        /// <summary>取 a 与 b 之间的子串 (找不到返回空串)。</summary>
        static string After(string s, string a, string b)
        {
            int i = s.IndexOf(a, StringComparison.Ordinal);
            if (i < 0) return "";
            i += a.Length;
            int j = s.IndexOf(b, i, StringComparison.Ordinal);
            return j < 0 ? s.Substring(i) : s.Substring(i, j - i);
        }

        /// <summary>
        /// 按当前状态统一切换控件的可用性。分三档，与内核能力严格对齐
        /// （<see cref="AudioEngine.SetRouting"/> 只能换矩阵，声道数/设备/延迟都换不了）：
        /// <list type="bullet">
        /// <item>链路级：捕获设备 / 刷新设备 / 延迟档位 / 规格 / 加卡 / 卡片设备 / 移除卡片
        ///       —— 运行中置灰</item>
        /// <item>延迟级：卡片延迟 —— 只有启动中置灰；运行中改的是本路延迟线深度，就地生效
        ///       （设备与声道数定死，但延迟只是一个 FIFO 深度）</item>
        /// <item>矩阵级：卡片声道 / 多声道行声道 —— 运行中可改（热替换矩阵）</item>
        /// <item>形态级：单 ↔ 多声道 —— 会改设备物理声道数，运行中把「多声道」画灰并拦下</item>
        /// <item>采样级 / 监控级：音量、静音、消音、校正、水位间隔、最小化 —— 始终可动</item>
        /// </list>
        /// 卡片是动态建的，所以这里既在状态切换时调用，也在重建卡片后调用。
        /// </summary>
        void ApplyUiLock()
        {
            // 过渡态 (启动中 / 正在停止) 一律锁死: 链路正在建或正在拆, 这时改任何链路级参数
            // 都是在跟后台线程抢设备。顺带也挡住了重复点击 —— 按钮不可点, 点击事件根本不会发。
            bool busy = (state == AppState.Starting || state == AppState.Stopping);
            bool run = (state == AppState.Running);

            cmbDefault.Enabled = !busy && !run;
            btnRefresh.Enabled = !busy && !run;
            cmbLatency.Enabled = !busy && !run;
            cmbSpec.Enabled = !busy && !run;
            btnAddOutput.Enabled = !busy && !run && models.Count < Infrastructure.LaneSettingsCodec.MaxOutputCards;  // F-24: 达上限禁用
            // 校准运行中可用: 测试音叠在正在播放的音频上, 不必停止再开始, 也不静音。
            // 启动中仍置灰 —— 链路正在建, 端点还没稳, 这时放扫频没有意义。
            btnCalibrate.Enabled = !busy;

            volMaster.Enabled = !busy;
            volGain.Enabled = !busy;
            btnMuteMaster.Enabled = !busy;
            chkMuteCapture.Enabled = !busy;
            chkMinimizeToTray.Enabled = !busy;
            chkDrift.Enabled = !busy;
            nudWaterInterval.Enabled = !busy;
            btnStart.Enabled = !busy;

            for (int ci = 0; ci < cards.Count; ci++)
            {
                cards[ci].SetStructuralLock(busy || run);   // 设备 / 移除
                cards[ci].SetDelayLock(busy);               // 延迟: 运行中可改 (只换延迟线深度)
                cards[ci].SetChannelLock(busy);             // 声道 / 行声道
                cards[ci].SetShapeLock(busy || run);        // 单 ↔ 多声道形态
                cards[ci].SetVolumeLock(busy);              // 主音量(端点) / 静音 / 行音量
            }

            // 「配置」行镜像停止态 (与 cmbLatency 同规则); 「低音分频」仅在启动/停止过渡态置灰
            if (settingsFlyout != null && !settingsFlyout.IsDisposed)
            {
                settingsFlyout.RefreshConfigEnabled();
                settingsFlyout.RefreshCrossoverEnabled();
            }
        }

        // 水位 timer 启停与间隔统一入口 (SetAppState / 间隔变更时调用)
        void SyncWaterTimer()
        {
            if (waterTimer == null) return;
            if (running && (int)nudWaterInterval.Value > 0)
            {
                waterTimer.Interval = Math.Max(1, (int)nudWaterInterval.Value) * 1000;
                waterTimer.Start();
            }
            else
            {
                waterTimer.Stop();
            }
            // 看门狗独立于水位日志间隔: 只要在跑就 2 秒一看 (间隔设 0 也不能停看门狗)
            if (watchTimer != null)
            {
                if (running) watchTimer.Start();
                else watchTimer.Stop();
            }
        }

        void MainForm_Load(object sender, EventArgs e)
        {
            try
            {
                catalog = new DeviceCatalog();
                bindings = new ChannelBindingSet(catalog, Log);
                // 监听系统默认输出变化: 绑定期间被切走→解绑还原, 切回→自动重绑; 设备断开→日志警告
                defaultWatcher = new DefaultChangeWatcher(OnSystemDefaultChanged, OnDeviceLost, InvalidateChannelCache);
                try { catalog.Enumerator.RegisterEndpointNotificationCallback(defaultWatcher); }
                catch (Exception ex) { Log("[警告] 注册默认输出监听失败: " + ex.Message); }
                RefreshDevices();
                ApplyIniVolumeOverrides();
                // 初始分割位置: 让日志区保持 110 高 (与去掉 Panel2MinSize 之前的默认观感一致)。
                // 现在两个面板都没有下限, WinForms 不会帮着夹取, 必须按真实客户区高度反算一次;
                // 之后完全由用户拖动决定, 不再有任何限制。
                splitContainer.SplitterDistance =
                    Math.Max(0, splitContainer.Height - Dpi.S(110) - splitContainer.SplitterWidth);
                // 高DPI下 AutoSize 宽度在构造后才最终确定 → Load 时强制重排一次顶部三行、卡片区与日志标题行
                // (重置缓存尺寸, 否则 LayoutTopRows/LayoutLogHeader 会以为尺寸没变而跳过)
                lastTopPanelSize = Size.Empty;
                lastLogHeaderW = -1;
                LayoutTopRows();
                LayoutLogHeader();
                // 日志框统一由 LayoutLogPanel() 按面板实际尺寸摆放 (以前这里还手工算一次高度,
                // 与 LayoutLogPanel 的边距不一致, 先设一个值又被覆盖)
                LayoutLogPanel();
                // 批228: 卡片在构造期(LoadSettings→LoadLanes→RebuildCards, 构造函数第903行)
                // 就已建好, 那时 Dpi.Factor 已是 1.25, 控件按 Dpi.S 换算成 32px。随后 OnLoad 的
                // Dpi.ScaleForm 又对整窗 Scale(1.25), 把这张已存在的卡片再乘一遍 → 40px
                // (设计 26 × 1.25²)。"调整一下缩放就恢复"是因为那条路径走 OnDpiScaled→
                // RebuildCards, 卡片在缩放完成后才构造, 只换算一次 → 32px。
                // 这里在缩放与设备枚举/选择恢复都完成后无条件重建一次, 让冷启动与调整缩放
                // 走同一条"缩放后构造"路径, 整排控件回到 32px (不再需要一个去迁就 40px 的
                // FixedHeight 补丁)。RefreshDevices 已把设备 ID 写回 models, 重建时按 model
                // 重新填充, 设备选择与车道绑定不受影响。
                if (cards != null && cards.Count > 0) RebuildCards();
                SetAppState(AppState.Ready);
                RegisterActivateHandler();
                // 休眠唤醒后 WASAPI 端点已失效且不会自己回来 → 主动重建 (SystemEvents 需消息泵, 放 Load 里注册)
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
                Log("[初始化] 就绪。在「捕获(虚拟)」选择虚拟设备(如 CABLE Input)，点「开始分流」时自动完成配置。");
                Log("[初始化] 提示: 捕获输出不能与左右目标相同，否则会回环。");
            }
            catch (Exception ex)
            {
                SetAppState(AppState.Failed);
                Log("[错误] 初始化失败: " + ex.Message);
            }
            finally
            {
                loadingSettings = false;
            }
        }

        // 系统默认输出变化 (COM回调线程) → 回UI线程处理
        void OnSystemDefaultChanged(DataFlow flow, Role role, string newId)
        {
            if (flow != DataFlow.Render) return; // 只关心输出设备
            // 通信角色(eCommunications)与音乐/视频播放无关, 且语音软件/系统策略会自动改写它。
            // 不过滤的话会被误判成"默认输出被切走" → 解绑音量 → 一两秒后又重绑:
            // 实测 21:50/21:51/21:53 各抖动一次, 每次捕获源短暂无数据 → 缓冲抽空到 0ms → 断音。
            if (role == Role.Communications) return;
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(delegate { HandleDefaultChanged(newId, role); })); }
            catch { }
        }

        // 运行设备断开/停用 (COM回调线程) → 回UI线程记警告 (仅警告, 不停止分流)
        void OnDeviceLost(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(delegate { HandleDeviceLost(id); })); }
            catch { }
        }

        void HandleDeviceLost(string id)
        {
            // R-05: 先失效, 且要放在下面三个提前 return 之前 —— 设备断开与"是否在本次运行
            // 的输出集合里"无关 (未运行时用户也可能拔设备), 缓存该丢就得丢。
            InvalidateChannelCache(id);
            if (state != AppState.Starting && state != AppState.Running) return;
            if (id != runCaptureId && !runSinkIds.Contains(id)) return;
            if (!warnedLostIds.Add(id)) return;
            string role = id == runCaptureId ? "捕获" : "输出设备";
            Log("[警告] " + role + "已断开: " + FindNameById(id) +
                " → 看门狗会在检测到断流后尝试自动重建；若设备已彻底移除则自动停止分流");
        }

        void HandleDefaultChanged(string newId, Role role)
        {
            if (newId == null || bindings == null) return;

            if (bindings.Master == null)
            {
                // 已解绑状态: 分流仍在跑 + 切回期望的捕获设备 → 自动重绑
                if ((state == AppState.Starting || state == AppState.Running)
                    && expectCaptureId != null && newId == expectCaptureId)
                    RebindAfterDefaultRestored();
                return; // 切到第三方设备 → 保持解绑, 不动作
            }

            if (newId == bindings.Master.DeviceId) return; // 我们自己切的(启动配置/退出恢复) → 忽略

            // 外部切走 → 先停双向绑定 + 还原原音量, 分流不停
            // 日志必须写清"切到哪个设备/哪个角色": 只有这样才能判断是谁在改默认设备
            Log("[恢复] 检测到默认输出被切换 → " + FindNameById(newId) + "（" + RoleName(role) + "）；" +
                "已解除双向音量绑定(含捕获消音锁定)并还原原音量，应用声音不再进入捕获源，输出将无声，切回原设备可自动恢复");
            expectCaptureId = bindings.Master.DeviceId; // 记住期望捕获设备, 供"切回"识别
            UnbindAllVolumeSync();        // 解绑通知 + 还原三端点原音量 + 还原已改静音
            SetVolumeBindVisual(false);   // 数值标签变灰(绑定已失效)
        }

        static string RoleName(Role role)
        {
            switch (role)
            {
                case Role.Console: return "控制台角色";
                case Role.Multimedia: return "多媒体角色";
                default: return "通信角色";
            }
        }

        // 默认输出切回捕获设备 → 自动重绑双向音量 (引擎未停, UI仍为权威源)
        void RebindAfterDefaultRestored()
        {
            try
            {
                Log("[恢复] 默认输出已切回捕获设备 → 自动重新绑定音量");

                // 捕获主音量 UI 当前值 (Bind 回读会用设备值覆盖)
                int uiM = volMaster.Value;
                bool uiMm = btnMuteMaster.Muted, uiMc = chkMuteCapture.Checked;

                BindDefaultVolumeSync("[恢复]");
                bool ok = BindEndpointVolumeSync("[恢复]");
                RestoreUIValues(uiM, uiMm, uiMc); // UI 覆盖回来
                SetVolumeBindVisual(bindings.Master != null && ok);
                WriteUIValuesToDevice(); // 恢复后的 UI 值写回设备
                Log("[恢复] 重绑完成: 主=" + DevInfo(bindings.Master) + SinkSummary());
            }
            catch (Exception ex)
            {
                Log("[错误] 自动重绑失败: " + ex.Message);
                SetVolumeBindVisual(false);
            }
        }

        // Bind 回读会用设备值覆盖控件 → 恢复 UI 权威值 (volSyncing 包裹防写端点)
        void RestoreUIValues(int uiM, bool uiMm, bool uiMc)
        {
            volSyncing = true;
            volMaster.Value = uiM;
            lblVolMaster.Text = uiM + "%";
            btnMuteMaster.Muted = uiMm;
            chkMuteCapture.Checked = uiMc;
            volSyncing = false;
        }

        void BindDefaultVolumeSync(string stage)
        {
            try
            {
                // 主音量绑定「默认输出」下拉选中项, 不是系统当前默认
                if (cmbDefault.SelectedIndex < 0 || cmbDefault.SelectedIndex >= Devices.Count) return;
                var def = Devices[cmbDefault.SelectedIndex];

                var b = bindings.BindMaster(def.ID, SyncVol_OnVolumeNotification);
                if (b == null)
                {
                    Log("[错误] " + stage + " 主音量绑定失败: 无法打开端点 " + def.FriendlyName + " (建议刷新设备)");
                    return;
                }
                b.Invalidated -= OnBindingInvalidated;
                b.Invalidated += OnBindingInvalidated;

                // 勾选跟人走: 换绑后的新设备立即消音 (旧设备的静音已在 BindMaster 内按 applied 恢复)
                if (chkMuteCapture.Checked && !b.ReadMuted()) b.WriteMute(true);

                volSyncing = true;
                int v = (int)Math.Round(b.ReadVolume() * 100);
                volMaster.Value = Math.Max(0, Math.Min(100, v));
                lblVolMaster.Text = volMaster.Value + "%";
                bool muted = b.ReadMuted();
                volSyncing = false;

                Log(stage + " 主音量绑定 → [" + FindIdxById(def.ID) + "] " + def.FriendlyName +
                    " (设备值 " + v + "%" + (muted ? ", 消音" : "") + "，启动时按 UI 值写入)");
            }
            catch (Exception ex)
            {
                volSyncing = false;
                Log("[错误] " + stage + " 主音量同步失败: " + AudioErrors.Describe(ex));
            }
        }

        int FindIdxById(string id)
        {
            return catalog.IndexOf(id);
        }

        string DevInfo(EndpointVolumeBinding b)
        {
            if (b == null || !b.IsValid) return "(未绑定)";
            return "[" + FindIdxById(b.DeviceId) + "] " + b.DeviceName;
        }

        string FindNameById(string id)
        {
            return catalog == null ? "" : catalog.NameOf(id);
        }

        // 端点绑定失效 (设备拔出/端点被拆) → 回退到混音增益: 该设备音量不再写端点,
        // 改由卡片音量乘进矩阵, 否则卡片滑条/静音全部失效 (端点对象已废, 写进去没反应)。
        // 不停止分流 (与原"仅警告"策略一致)。
        void OnBindingInvalidated(EndpointVolumeBinding b)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed) return;
                    SetVolumeBindVisual(false);
                    string devId = b == null ? null : b.DeviceId;
                    if (!string.IsNullOrEmpty(devId) && noEndpointVolumeDevices.Add(devId))
                    {
                        RebuildLanes();   // 该设备音量改走矩阵增益
                        if (running) ApplyRoutingHot("端点失效，回退混音增益");
                    }
                    Log("[警告] 「" + (b == null ? "?" : b.Role) + "」端点绑定已失效 (" +
                        (b == null ? "?" : b.DeviceName) +
                        ")，该设备音量已改由混音增益承载，请停止分流并刷新设备");
                }));
            }
            catch { }
        }

        void SyncVol_OnVolumeNotification(AudioVolumeNotificationData data)
        {
            // Windows 侧音量变化 → 更新 UI (双向同步)
            try
            {
                BeginInvoke(new Action(() =>
                {
                    var b = bindings == null ? null : bindings.Master;
                    if (volSyncing || b == null || !b.IsValid) return;
                    volSyncing = true;
                    try
                    {
                        int v = Math.Max(0, Math.Min(100, (int)Math.Round(data.MasterVolume * 100)));
                        bool valueChanged = (volMaster.Value != v);
                        if (valueChanged)
                        {
                            volMaster.Value = v;
                            lblVolMaster.Text = v + "%";
                            ApplyVolumes();
                            SaveSettings();
                        }
                        // 端点静音基线: 与 data.Muted 不等 = 外部(系统声音设置)对捕获设备点静音/解除
                        bool muteExternal = (data.Muted != b.LastMuteWeWrote);
                        b.LastMuteWeWrote = data.Muted;
                        // 双向跟随仅运行中; 捕获消音锁开启时 mute 位归锁管, 主静音不跟
                        bool follow = running && !chkMuteCapture.Checked;
                        if (valueChanged || (follow && muteExternal))
                        {
                            // 不变式: 值0=静音; 外部静音→主静音跟勾, 外部解除→跟取消 (音量0时保持勾选)
                            bool want = (v == 0) || (follow && data.Muted);
                            if (btnMuteMaster.Muted != want) btnMuteMaster.Muted = want;
                        }
                        if (chkMuteCapture.Checked && !data.Muted)
                        {
                            // 消音锁定: 任何外部(系统音量条/快捷键/驱动)取消静音 → 静默恢复, 直到用户取消勾选
                            b.WriteMute(true);
                        }
                    }
                    finally { volSyncing = false; }
                }));
            }
            catch { }
        }

        /// <summary>
        /// 绑定各输出设备的端点音量 (音量/静音双向同步 + 停止时还原)。
        /// <para>一张卡片 = 一台设备 → 卡片主音量就是该设备的端点音量;
        /// 多声道卡片的各行音量是混音增益, 不碰端点 (端点音量是设备级单值, 分不了声道)。</para>
        /// </summary>
        /// <param name="incremental">
        /// true = 运行中设备集合刚变过, **只还原并释放离开集合的端点**, 留下的原样保留。
        /// false (默认) = 启动 / 从"外部切默认输出"恢复 / 睡眠唤醒后重绑, 端点可能已整体失效,
        /// 必须全量重来。
        /// <para>为什么不让所有调用方都走 incremental: 睡眠唤醒与切默认输出之后,
        /// <c>EndpointVolumeBinding</c> 里的 COM 对象可能"看起来还有效"但指向的已不是同一个端点,
        /// 只有全量 Dispose + 重新 <c>catalog.Open</c> 才能保证拿到当前的真实端点。</para>
        /// </param>
        bool BindEndpointVolumeSync(string stage, bool incremental = false)
        {
            SyncLanesFromCards();
            noEndpointVolumeDevices.Clear();

            // 设备集合可能已变 (换设备/删卡) → 先按旧基线还原并释放, 再按新集合重绑;
            // 同一设备仍在 → BindSink 复用原对象, 还原基线不会被冲掉
            if (incremental)
            {
                var wanted = new List<string>(models.Count);
                for (int i = 0; i < models.Count; i++)
                {
                    string d = models[i].DeviceId;
                    if (!string.IsNullOrEmpty(d) && !wanted.Contains(d)) wanted.Add(d);
                }
                bindings.RetainSinks(wanted, true);
            }
            else
            {
                bindings.UnbindSinks(true);
            }

            for (int i = 0; i < models.Count; i++)
            {
                OutputCardModel m = models[i];
                if (string.IsNullOrEmpty(m.DeviceId)) continue;
                string role = CardRole(m);
                var b = bindings.BindSink(m.DeviceId, role, SinkNotify(m.DeviceId));
                if (b == null)
                {
                    // 端点打不开(端点无音量接口/被独占)不该拖垮整个启动: 这张卡片退回混音增益,
                    // 音量照常可调, 只是不写设备端点、停止时也无需还原
                    noEndpointVolumeDevices.Add(m.DeviceId);
                    Log("[警告] " + stage + " " + role + " 端点音量不可用: " + FindNameById(m.DeviceId) +
                        " (该卡片音量改在混音层生效，不写设备端点)");
                    continue;
                }
                b.Invalidated -= OnBindingInvalidated;
                b.Invalidated += OnBindingInvalidated;

                int v = (int)Math.Round(b.ReadVolume() * 100);
                Log(stage + " " + role + " 音量绑定 → [" + FindIdxById(m.DeviceId) + "] " + b.DeviceName +
                    " (设备值 " + v + "%" + (b.ReadMuted() ? ", 静音" : "") + "，启动时按 UI 值写入，停止时还原回此值)");
            }

            // 端点可用性可能刚变化 (有的绑不上) → 重新扁平化: 那些设备的音量改走矩阵增益
            RebuildLanes();
            return true;
        }

        /// <summary>给某设备端点挂通知: 设备音量变化 → 回填该设备那张卡片的滑条。</summary>
        Action<AudioVolumeNotificationData> SinkNotify(string deviceId)
        {
            return delegate(AudioVolumeNotificationData data)
            {
                try { BeginInvoke(new Action(delegate { HandleSinkVolumeNotification(deviceId, data); })); }
                catch { }
            };
        }

        // 设备值 → 卡片 UI (仅 UI, volSyncing 内不写端点)
        void HandleSinkVolumeNotification(string deviceId, AudioVolumeNotificationData data)
        {
            if (volSyncing || bindings == null) return;
            var b = bindings.SinkOf(deviceId);
            if (b == null || !b.IsValid) return;
            OutputCardControl card = CardOfDevice(deviceId);
            if (card == null) return;

            volSyncing = true;
            try
            {
                int v = Math.Max(0, Math.Min(100, (int)Math.Round(data.MasterVolume * 100)));
                if (card.volTrack.Value != v)
                {
                    card.volTrack.Value = v;
                    card.lblVol.Text = v + "%";
                }
                // 与主音量同构: 音量0=静音不变式 + 外部静音跟随 (仅 UI, volSyncing 内不写端点)
                bool want = (v == 0) || data.Muted;
                if (card.btnMute.Muted != want) card.btnMute.Muted = want;
                SyncLanesFromCards();
                SaveSettings();
            }
            finally { volSyncing = false; }
        }

        /// <summary>某设备上那张卡 (一张卡片一台设备 → 唯一; 未找到 → null)。</summary>
        OutputCardControl CardOfDevice(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return null;
            for (int i = 0; i < cards.Count && i < models.Count; i++)
                if ((models[i].DeviceId ?? "") == deviceId) return cards[i];
            return null;
        }

        /// <summary>某卡片对应的模型 (控件与 models 一一对应)。</summary>
        OutputCardModel ModelOf(OutputCardControl card)
        {
            int i = cards.IndexOf(card);
            return (i >= 0 && i < models.Count) ? models[i] : null;
        }

        /// <summary>各输出设备端点绑定的摘要 (日志用)。</summary>
        string SinkSummary()
        {
            if (bindings == null) return "";
            var parts = new List<string>();
            foreach (var b in bindings.Sinks()) parts.Add(b.Role + "=" + DevInfo(b));
            return parts.Count == 0 ? " / 输出=(未绑定)" : " / " + string.Join(" / ", parts.ToArray());
        }

        /// <summary>AutoConfigure 最近一次失败的原因 (面向用户的单句, 弹窗直接展示, null = 无)。</summary>
        string autoCfgFailReason;

        bool AutoConfigure()
        {
            autoCfgFailReason = null;
            if (cmbDefault.SelectedIndex < 0) return false;

            var dev = Devices[cmbDefault.SelectedIndex];
            try
            {
                // 1. 设为系统默认输出 (已经是默认就跳过: 每次重设都会让系统音频重新协商一次)
                string beforeDefaultId = catalog.DefaultRenderId();
                if (beforeDefaultId == dev.ID)
                {
                    Log("[配置] 1/4 已是系统默认输出，跳过切换 → [" + cmbDefault.SelectedIndex + "] " + dev.FriendlyName);
                }
                else
                {
                    string setErr;
                    bool commSwitched;
                    if (!SystemDefaultPolicy.TrySetDefault(dev.ID, out setErr, out commSwitched))
                    {
                        Log("[错误] 配置 1/4 设置系统默认输出 → [" + cmbDefault.SelectedIndex + "] " +
                            dev.FriendlyName + " 失败: " + setErr);
                        autoCfgFailReason = "无法把 [" + cmbDefault.SelectedIndex + "] " + dev.FriendlyName +
                            " 设为系统默认输出" + (string.IsNullOrEmpty(setErr) ? "" : ": " + setErr);
                        int idx1 = catalog.IndexOf(catalog.DefaultRenderId());
                        if (idx1 >= 0) cmbDefault.SelectedIndex = idx1;
                        return false;
                    }
                    // TrySetDefault 已回读确认 Console/Multimedia 均为目标, 此刻才取得恢复责任。
                    defaultOutputCoordinator.RecordApplied(beforeDefaultId, dev.ID);
                    // R-12: 通信角色是系统级副作用 (通话/会议走哪台), 必须让用户在日志里看见
                    Log("[配置] 1/4 设置系统默认输出 → [" + cmbDefault.SelectedIndex + "] " + dev.FriendlyName + " 成功" +
                        (commSwitched ? "（通信设备一并切换：通话/会议声音也会走这台）" : "（通信设备未跟着切换）"));
                }

                int defIdx = cmbDefault.SelectedIndex;

                // 2. 重绑主音量同步到新默认设备
                BindDefaultVolumeSync("[配置] 2/4");

                // 3. 输出目标: 只在"未选/失效"时补默认。
                //    用户已选的设备一律不动 —— 静默改选会让人以为"选好的设备自己变了"。
                //    设备不够时允许复用同一台: 复用后两张卡片会合并成一张多声道卡片
                //    (内核每台端点只开一条 WasapiOut, 这是唯一合法形态)。
                if (cards.Count == 0 || models.Count == 0)
                {
                    Log("[错误] 配置 3/4 没有输出卡片。");
                    autoCfgFailReason = "没有输出卡片，请先点「添加设备」至少建一张。";
                    return false;
                }
                var cand = new List<int>();
                for (int i = 0; i < Devices.Count; i++) if (i != defIdx && !Devices[i].IsVirtual) cand.Add(i);
                for (int i = 0; i < Devices.Count; i++) if (i != defIdx && Devices[i].IsVirtual) cand.Add(i);
                if (cand.Count == 0)
                {
                    Log("[错误] 配置 3/4 除捕获设备外没有任何可用输出端点。");
                    autoCfgFailReason = "除捕获设备 [" + defIdx + "] " + dev.FriendlyName + " 外，没有其它可用输出端点。";
                    return false;
                }
                var usedIdx = new HashSet<int>();
                for (int i = 0; i < cards.Count; i++)
                {
                    int si = cards[i].cmbDevice.SelectedIndex;
                    if (si >= 0 && si < Devices.Count) usedIdx.Add(si);   // F-07: 占位项不算已选
                }

                int filled = 0;
                for (int i = 0; i < cards.Count && i < models.Count; i++)
                {
                    int si = cards[i].cmbDevice.SelectedIndex;
                    if (si >= 0 && si < Devices.Count) continue;   // F-07: 占位项(缺失设备)交给下面重选
                    int chosen = -1;
                    for (int k = 0; k < cand.Count; k++)
                    {
                        int c = cand[(filled + k) % cand.Count];
                        if (!usedIdx.Contains(c)) { chosen = c; break; }
                    }
                    if (chosen < 0) chosen = cand[filled % cand.Count];   // 设备不够 → 复用 (随后合并)
                    cards[i].SetDeviceIndex(chosen);
                    models[i].DeviceId = DeviceIdAt(chosen);
                    usedIdx.Add(chosen);
                    filled++;
                    Log("[配置] 3/4 输出目标: 第 " + (i + 1) + " 张卡片（" + CardRole(models[i]) + "）未选择 → 自动补选 [" +
                        chosen + "] " + Devices[chosen].FriendlyName);
                }
                // 复用同一台设备会让卡片合并, 界面要跟着重建
                if (filled > 0 && NormalizeModels()) { RebuildCards(); SyncLanesFromCards(); }
                if (filled == 0)
                    Log("[配置] 3/4 输出目标: 保持手动选择 (" + LaneSummary() + ")");

                // 4. 重绑各输出设备的端点音量 (独占设备的卡片才绑, 见 BindEndpointVolumeSync)
                if (!BindEndpointVolumeSync("[配置] 4/4"))
                {
                    Log("[错误] 配置 4/4 输出音量绑定失败，中止启动。");
                    autoCfgFailReason = "输出端点音量绑定失败（哪一台绑定不上，见日志 [错误] 行）。";
                    return false;
                }

                // 回环检查 (只报错, 不改用户的选择): 指向捕获设备都会采到自己的输出
                int badLane = -1;
                for (int i = 0; i < cards.Count; i++)
                    if (cards[i].cmbDevice.SelectedIndex == defIdx) { badLane = i; break; }
                if (badLane >= 0)
                {
                    Log("[错误] 回环检查未通过: 第 " + (badLane + 1) + " 张卡片（" +
                        (badLane < models.Count ? CardRole(models[badLane]) : "?") + "）与捕获设备相同 [" + defIdx + "] " +
                        dev.FriendlyName + "，请改选输出设备 (程序不会替你改)。");
                    autoCfgFailReason = "第 " + (badLane + 1) + " 张卡片（" +
                        (badLane < models.Count ? CardRole(models[badLane]) : "?") + "）与捕获设备相同 [" + defIdx + "] " +
                        dev.FriendlyName + " —— 会造成回环，请改选输出设备。";
                    return false;
                }
                Log("[配置] 回环检查通过 (捕获输出与 " + cards.Count + " 张输出卡片无冲突)");

                return true;
            }
            catch (Exception ex)
            {
                Log("[错误] 自动配置失败: " + ex.Message);
                autoCfgFailReason = ex.Message;
                return false;
            }
        }

        // 解除全部音量双向绑定 (停止分流/启动失败/退出/外部切默认时统一调用)
        // 还原端点音量与静音的逻辑收敛在 ChannelBindingSet.UnbindAll(restore:true)
        void UnbindAllVolumeSync()
        {
            if (bindings == null || !bindings.AnyBound) return;
            bindings.UnbindAll(true);
            // 中性措辞: 本方法被停止/启动失败/外部切默认三处共用, "[停止]" 会误导外部切换场景
            Log("[解绑] 双向音量绑定已解除");
            if (bindings.PendingRestoreCount > 0)
                Log(PendingRestoreWarning(bindings.PendingRestoreCount, bindings.PendingRestoreDetails));
        }

        /// <summary>
        /// 解绑还原失败的汇总警告。**必须写明具体是哪一台设备** —— 只报数量的话用户无法定位,
        /// 只能去翻上面的 [还原] 明细行。明细为空 (残留基线来自更早的尝试, 本轮没走到那台设备)
        /// 时退回只报数量。抽成独立方法便于探针直接断言文案。
        /// </summary>
        internal static string PendingRestoreWarning(int count, IList<string> details)
        {
            string who = details != null && details.Count > 0
                ? string.Join("；", details)
                : "（本轮未取到设备明细）";
            return "[警告] 有 " + count + " 台设备的音量未能还原（设备未接受该写入）: " + who +
                "。基线已保留，下次启动分流并再次停止时会重试";
        }

        /// <summary>
        /// 运行中输出设备集合变了 (卡片换设备 / 加卡 / 删卡): 立即还原被弃设备的音量并绑定新设备。
        /// <para>不这么做的话, 换设备前那台设备会永久停在分流的音量上 —— 没人再还原它。</para>
        /// </summary>
        void SyncEndpointBindingsWhileRunning()
        {
            if (bindings == null || volSyncing) return;
            SyncLanesFromCards();

            // 期望集合 = 各卡片的设备; 已绑集合 = bindings 里的端点。双向比对
            var wanted = new List<string>();
            for (int i = 0; i < models.Count; i++)
            {
                string d = models[i].DeviceId ?? "";
                if (d.Length > 0 && !wanted.Contains(d)) wanted.Add(d);
            }
            bool same = true;
            int boundCount = 0;
            foreach (var b in bindings.Sinks())
            {
                boundCount++;
                if (!wanted.Contains(b.DeviceId)) { same = false; break; }
            }
            if (same && boundCount != wanted.Count) same = false;
            if (same) return;

            Log("[变更] 输出设备已变，同步端点绑定（被弃设备的音量立即还原）");
            // incremental: 只动离开集合的那几台, 留下的端点不还原、不 Dispose、不重新订阅
            BindEndpointVolumeSync("[变更]", true);
            WriteUIValuesToDevice();
            SetVolumeBindVisual(true);
        }

        // 数值标签有效/无效视觉: 深色 = 音量由设备端点承载(双向绑定生效), 灰色 = 走混音增益/未绑定
        void SetVolumeBindVisual(bool bound)
        {
            for (int i = 0; i < cards.Count && i < models.Count; i++)
            {
                if (cards[i].lblVol == null) continue;
                var b = bindings != null ? bindings.SinkOf(models[i].DeviceId) : null;
                bool ep = bound && b != null && b.IsValid;
                cards[i].lblVol.ForeColor = ep ? SystemColors.ControlText : SystemColors.GrayText;
            }
            if (lblVolMaster != null) lblVolMaster.ForeColor = bound ? SystemColors.ControlText : SystemColors.GrayText;
        }

        // 启动失败: 回滚系统默认输出 + 解绑(含恢复捕获静音) + Failed 状态
        void StartFailed()
        {
            // 启动失败 → 恢复启动前 UI 权威快照 (Bind 回填的设备真值不留在控件/ini 里)
            if (hasSnap)
            {
                RestoreUIValues(snapM, snapMm, snapMc);
                SaveSettings();
                hasSnap = false;
            }
            RollbackDefaultIfChanged();
            UnbindAllVolumeSync();
            ClearRunState();
            expectCaptureId = null;
            SetAppState(AppState.Failed);
        }

        // 启动流程中默认输出被 AutoConfigure 改走 → 失败时恢复到点开始时的默认
        void RollbackDefaultIfChanged()
        {
            RestoreDefaultOutput("启动失败");
        }

        /// <summary>停止、启动失败和退出共用的默认输出恢复入口。</summary>
        void RestoreDefaultOutput(string reason)
        {
            if (catalog == null)
            {
                defaultOutputCoordinator.EndSession();
                return;
            }
            try { RestoreDefaultOutput(reason, catalog.DefaultRenderId(), SystemDefaultPolicy.TrySetDefault); }
            catch (Exception ex)
            {
                defaultOutputCoordinator.EndSession();
                Log("[错误] 恢复默认输出异常(" + reason + "): " + AudioErrors.Describe(ex));
            }
        }

        internal delegate bool DefaultSetHandler(string deviceId, out string error, out bool commRoleSwitched);

        /// <summary>
        /// 可注入设备读取/写入的恢复核心。无论是否恢复，调用结束都关闭本轮所有权，
        /// 防止停止、失败、关窗重复恢复，或下一轮启动继承陈旧快照。
        /// </summary>
        internal DefaultRestoreAction RestoreDefaultOutput(
            string reason, string currentId, DefaultSetHandler setDefault)
        {
            try
            {
                bool hadOwnership = defaultOutputCoordinator.HasOwnership;
                string appliedId = defaultOutputCoordinator.AppliedId;
                string target;
                DefaultRestoreAction action = defaultOutputCoordinator.EvaluateRestore(currentId, out target);
                if (action == DefaultRestoreAction.None)
                {
                    if (hadOwnership && !string.Equals(currentId, appliedId, StringComparison.OrdinalIgnoreCase))
                        Log("[恢复] " + reason + "：默认输出已被外部切换，放弃自动恢复");
                    return DefaultRestoreAction.None;
                }

                string err = null;
                bool commSwitched = false;
                if (setDefault != null && setDefault(target, out err, out commSwitched))
                {
                    string name = FindNameById(target);
                    Log("[恢复] " + reason + "，默认输出 → " + (string.IsNullOrEmpty(name) ? target : name));
                }
                else
                {
                    Log("[错误] 恢复默认输出失败(" + reason + "): " +
                        (setDefault == null ? "设备写入接口不可用" : err));
                }
                return DefaultRestoreAction.Restore;
            }
            catch (Exception ex)
            {
                Log("[错误] 恢复默认输出异常(" + reason + "): " + AudioErrors.Describe(ex));
                return DefaultRestoreAction.None;
            }
            finally
            {
                defaultOutputCoordinator.EndSession();
            }
        }

        // 把 UI 当前音量值写入已绑定端点 (点开始分流时, UI 为唯一权威源)
        /// <summary>
        /// 端点写入失败 → 该设备音量改走混音增益 (F-06)。写失败通常由 binding 内部的 Fail() 顺带
        /// 触发 Invalidated → OnBindingInvalidated 已完成回退；这里再判一次返回值，覆盖
        /// "写入静默失败但事件没送到 UI" 的竞态，避免卡片音量/静音完全失效。
        /// </summary>
        void FallbackEndpointToMix(string deviceId, string what)
        {
            if (string.IsNullOrEmpty(deviceId) || !noEndpointVolumeDevices.Add(deviceId)) return;
            RebuildLanes();
            if (running) ApplyRoutingHot("端点" + what + "失败，回退混音增益");
            Log("[警告] " + DevNameFor(deviceId) + " 端点" + what + "失败，该设备音量已改由混音增益承载");
        }

        void WriteUIValuesToDevice()
        {
            volSyncing = true;
            try
            {
                SyncLanesFromCards();
                bindings.WriteMaster(volMaster.Value, chkMuteCapture.Checked);

                var parts = new List<string>();
                parts.Add("主=" + volMaster.Value + "%");
                // 批254 (审查 B2): 同设备多卡片只按最后一张卡片写一次端点，避免重复 COM 写入并与校准口径一致
                var lastIdxByDev = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < models.Count; i++)
                    if (!string.IsNullOrEmpty(models[i].DeviceId))
                        lastIdxByDev[models[i].DeviceId] = i;
                for (int i = 0; i < models.Count; i++)
                {
                    OutputCardModel m = models[i];
                    if (string.IsNullOrEmpty(m.DeviceId)) continue;
                    if (lastIdxByDev[m.DeviceId] != i) continue;
                    string role = CardRole(m);
                    var b = bindings.SinkOf(m.DeviceId);
                    if (b == null || !b.IsValid) { FallbackEndpointToMix(m.DeviceId, "未绑定"); parts.Add(role + "=(混音增益)"); continue; }
                    int vol = Math.Max(0, Math.Min(100, m.Volume));
                    bool volOk = b.WriteVolume(vol / 100f);
                    bool muteOk = !b.IsValid || b.ReadMuted() == m.Mute || b.WriteMute(m.Mute);
                    if (!volOk || !muteOk) { FallbackEndpointToMix(m.DeviceId, "写入"); parts.Add(role + "=" + vol + "%(混音增益)"); continue; }
                    parts.Add(role + "=" + vol + "%" + (m.Mute ? "(静音)" : ""));
                }
                Log("[启动] 按UI值写入端点: " + string.Join(" ", parts.ToArray()) +
                    " (捕获消音=" + (chkMuteCapture.Checked ? "是" : "否") + ")");
            }
            finally { volSyncing = false; }
        }

        /// <summary>
        /// 「刷新设备」按钮: 重新枚举设备并重建下拉/卡片 (设备被拔掉等场景)。
        /// 与下拉展开解耦 —— 点开下拉不再自动刷新 (用户要求撤掉), 刷新只走这个按钮。
        /// </summary>
        /// <summary>
        /// 刷新按钮的点击: 图标先转满一圈, 转完再跑枚举。
        /// <para>枚举 (<c>catalog.Refresh</c> + 重建卡片) 是**同步**的, 一进来就把消息泵堵死 ——
        /// 实测要 0.5~1 秒, 期间动画一帧都画不出来。所以不能在 Click 里直接跑, 也不能和动画并行:
        /// 并行的话图标转到一半就被冻住, 等枚举结束早已过了 560ms, 那几帧直接归位 ——
        /// 看到的是"卡住然后突然归位", 比不转还怪。</para>
        /// <para>顺序改成: 转一圈 (560ms) → 枚举。转完再干, 用户看到的就是完整的一圈。</para>
        /// </summary>
        void OnRefreshClick()
        {
            if (btnRefresh.IsSpinning) return;      // 这一圈还没转完: 忽略连点, 免得动画被打断重来
            btnRefresh.StartSpin();

            if (refreshKickTimer == null)
            {
                refreshKickTimer = new System.Windows.Forms.Timer { Interval = RefreshKickMs };
                refreshKickTimer.Tick += (s, e) =>
                {
                    refreshKickTimer.Stop();
                    RefreshDevicesClick();
                };
            }
            refreshKickTimer.Start();
        }

        void RefreshDevicesClick()
        {
            Log("[刷新] 重新枚举设备...");

            // 释放旧 MMDevice/端点绑定 (未分流时通常未绑定, 幂等 no-op)
            UnbindAllVolumeSync();

            RefreshDevices();
            SaveSettings();
            Log("[刷新] 完成, 共 " + Devices.Count + " 个设备");
        }

        void RefreshDevices()
        {
            warnedLostIds.Clear(); // 列表重建, 断开警告去重一并复位
            // R-05: 设备集合真的重新枚举了, 端点声道数全部视为陈旧
            InvalidateChannelCache(null);
            loadingDevices = true;
            try
            {
                // 重建目录: 展示用实例由 catalog 自行释放 (端点绑定用的是独立实例, 不受影响)
                catalog.Refresh();
                cmbDefault.Items.Clear();

                var devTexts = new List<string>();
                for (int i = 0; i < Devices.Count; i++)
                {
                    string text = "[" + i + "] " + Devices[i].FriendlyName;
                    devTexts.Add(text);
                    cmbDefault.Items.Add(text);
                }

                int defIdx = catalog.IndexOf(catalog.DefaultRenderId());
                string defName = catalog.DefaultRenderName();
                if (cmbDefault.Items.Count > 0) cmbDefault.SelectedIndex = defIdx >= 0 ? defIdx : 0;

                // 恢复 ini 保存的设备选择 (按设备 ID, 找不到则保留上面的默认)
                RestoreDeviceSelection("DeviceDefault", cmbDefault, "捕获输出");

                // 输出卡片: 逐张填充设备下拉并按模型的 DeviceId 恢复
                for (int ci = 0; ci < cards.Count && ci < models.Count; ci++)
                {
                    int idx = catalog.IndexOf(models[ci].DeviceId);
                    if (idx < 0 && string.IsNullOrEmpty(models[ci].DeviceId) && devTexts.Count > 0)
                    {
                        // 仅"配置原本为空"才按旧版自动分配前两张卡 (明确的新建行为)
                        idx = ci < 2 ? ci : 0;
                        if (idx >= devTexts.Count) idx = 0;
                        models[ci].DeviceId = DeviceIdAt(idx);
                    }
                    else if (idx < 0)
                    {
                        // F-07: 保存的 ID 当前没枚举到 → 保留，不做破坏性替换
                        Log("[初始化] 输出 " + (ci + 1) + " 已保存的设备当前不可用: " + models[ci].DeviceId +
                            "（保留原配置，等该设备出现后刷新即可恢复）");
                    }
                    SetCardDeviceSelection(cards[ci], models[ci], devTexts);
                }
                // 刷新后设备列表变了 → 可能有两张卡片落到同一台设备, 合并掉。
                // 注意: 缺失设备的卡片保留了各自的原 ID, 不会落到同一台真实设备被误合并 (F-07)。
                if (cards.Count > 0 && NormalizeModels()) { RebuildCards(); SyncLanesFromCards(); }

                Log("[初始化] 发现 " + Devices.Count + " 个输出设备，默认输出: [" + defIdx + "] " + defName);
            }
            finally
            {
                loadingDevices = false;
            }
        }

        void ApplyVolumes()
        {
            if (engine == null) return;
            // 左右音量/静音走设备端点(已双向绑定)，主音量走采样层；
            // 其余各路音量已乘进混音矩阵 (LaneRouting 的绑定增益), 这里不用管
            engine.SetMaster(CurrentMaster());
        }

        /// <summary>清空"本次运行"的设备/模型记录 (停止、失败、放弃三条路径共用)。</summary>
        void ClearRunState()
        {
            runCaptureId = null;
            runSinkIds.Clear();
            runModel = null;
            // 单路重建状态随之作废: 引擎已拆, 在途重建会因 closed/引用不符自行退出
            sinkRestartCount = new int[0];
            sinkRestartTick = new int[0];
            sinkRestarting = new bool[0];
            DisarmSinkRetry();
        }

        /// <summary>
        /// 批184/185: 主窗体失焦时收起浮层 / 子菜单 / 气泡与所有下拉。
        /// <para>批185 修正: 浮层、子菜单、条目气泡和下拉都是**本进程的顶层窗口**, 它们弹出/交互时
        /// 主窗体也会收到 Deactivate —— 无条件收起会让"子菜单刚弹出就被关 / 浮窗里的开关点不着"。
        /// 延后一拍看前台窗口是否还属于本进程: 是 → 内部焦点转移, 不收; 否 → 真 Alt+Tab 切走, 收起。
        /// 探针可注入 <see cref="ForegroundWindowPid"/> 模拟切走/内部切换。</para>
        /// </summary>
        void MainForm_Deactivate(object sender, EventArgs e)
        {
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    uint pid;
                    if (ForegroundWindowPid != null) pid = ForegroundWindowPid();
                    else
                    {
                        IntPtr fg = GetForegroundWindow();
                        if (fg == IntPtr.Zero) pid = 0;
                        else GetWindowThreadProcessId(fg, out pid);
                    }
                    uint self = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                    // 取不到前台窗口 (pid=0) 时按"切走"保守收起, 避免残留; 同进程则不动
                    if (pid == 0 || pid != self) DismissFlyouts(null);
                }));
            }
            catch { DismissFlyouts(null); }
        }

        /// <summary>探针注入点: 返回当前前台窗口所在进程 id (null = 用真实 GetForegroundWindow)。</summary>
        internal Func<uint> ForegroundWindowPid = null;

        /// <summary>
        /// 批184: 浮层收起的统一收口。<paramref name="only"/> = 点击发生瞬间快照的弹层,
        /// 避免延后一拍后误关用户随即新开的那一个。
        /// </summary>
        internal void DismissFlyouts(SettingsFlyout only)
        {
            SettingsFlyout f = only ?? settingsFlyout;
            if (f != null && !f.IsDisposed) f.Dismiss();
            if (cmbDefault != null) cmbDefault.CloseDropDown();
            if (cmbLatency != null) cmbLatency.CloseDropDown();
            if (cmbSpec != null) cmbSpec.CloseDropDown();
            for (int i = 0; i < cards.Count; i++)
                if (cards[i] != null && cards[i].cmbDevice != null) cards[i].cmbDevice.CloseDropDown();
        }

        /// <summary>注册进程级消息过滤器并留住引用 (R-10: 关窗时按它逐个摘除)。</summary>
        void AddMessageFilter(IMessageFilter f)
        {
            if (f == null) return;
            Application.AddMessageFilter(f);
            msgFilters.Add(f);
        }

        void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            // 用户点×且勾选「关闭时最小化到托盘」→ 藏到托盘, 分流继续 (关机等系统关闭不拦截)
            if (!exiting && chkMinimizeToTray.Checked && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            exiting = true; // 真正关闭: 阻止后台启动完成回调再碰UI

            // 后台启动进行中 → 请求中止并等它退出 (引擎等待循环每20ms检查一次中止位)
            if (!startFinished.IsSet)
            {
                startAbort = true;
                startFinished.Wait(2000); // 超时也不继续等: 后台回调自带 IsDisposed/exiting 保护
            }

            StopEngine();

            // F-03: 单路重建是线程池任务, 可能正卡在 RestartSink 的生命周期锁上。
            // TearDownEngine 已置取消标志并同步释放引擎, 这里再等所有任务真正退出,
            // 避免它们的回调在窗体销毁途中碰到已重置的 UI 状态。超时不阻塞关窗。
            if (!sinkRestartFinished.IsSet) sinkRestartFinished.Wait(2000);

            // 与停止/启动失败共用同一所有权判断; 未由本程序切换或用户已切走时不得恢复。
            RestoreDefaultOutput("退出");

            SaveSettings();
            FlushSettings(); // 退出前立即落最后一次 (debounce 不再等)
            ReleaseRuntimeResources();
        }

        /// <summary>
        /// 关窗时的运行时资源释放 (R-10)。
        /// <para>原先这一段散在 <see cref="MainForm_FormClosing"/> 里, 逐个 if-null 手写, 漏了
        /// `deviceReturnTimer` / `sinkRetryTimer` / 两个 `ManualResetEventSlim` / 设置页 /
        /// 顶部 ToolTip / 三个消息过滤器。收成一处, 以后加东西只有这里要改。</para>
        /// <para>幂等: 每个字段释放后置 null, 重复调用安全。调用前提见调用点 ——
        /// 两个 ManualResetEventSlim 在这里**释放**, 所以调用前必须已经 Wait 完在途任务
        /// (否则 Wait 会抛 ObjectDisposedException)。</para>
        /// </summary>
        void ReleaseRuntimeResources()
        {
            // 消息过滤器先摘: 它们会在任意控件的消息循环里跑, 留着就可能碰到已经 Dispose 的控件
            for (int i = 0; i < msgFilters.Count; i++)
            {
                try { Application.RemoveMessageFilter(msgFilters[i]); } catch { }
            }
            msgFilters.Clear();

            // 定时器: 一律先 Stop 再 Dispose —— 只 Dispose 的话, 已排进消息队列的 Tick
            // 仍可能在下一个消息循环里回调到已释放的窗体上。
            DisposeTimer(ref waterTimer);
            DisposeTimer(ref saveDebounce);
            DisposeTimer(ref watchTimer);
            DisposeTimer(ref powerTimer);
            DisposeTimer(ref delayHotTimer);
            DisposeTimer(ref deviceReturnTimer);   // R-10 补
            DisposeTimer(ref sinkRetryTimer);      // R-10 补
            DisposeTimer(ref refreshKickTimer);    // 刷新动画的延迟启动
            DisposeTimer(ref runNoteTimer);        // 运行期事件插播状态字的保留时长
            DisposeTimer(ref runWaterTimer);       // 批156l: 状态字水位轮番 (补漏, 与 runNoteTimer 同批)
            DisposeTimer(ref repaintKickTimer);    // 批157: 快速缩放/显隐补刷

            // 标题栏图标: 由窗体图标缩放生成的一份副本 (Icon 每 new 一次都要自己释放)
            if (titleBarIcon != null)
            {
                try { titleBarIcon.Dispose(); } catch { }
                titleBarIcon = null;
            }

            try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }

            if (activateEvent != null)
            {
                try { activateEvent.Close(); } catch { }
                activateEvent = null;
            }
            // 注销默认输出监听 (须在枚举器释放前)
            if (defaultWatcher != null && catalog != null)
            {
                try { catalog.Enumerator.UnregisterEndpointNotificationCallback(defaultWatcher); } catch { }
                defaultWatcher = null;
            }
            if (sessionLog != null)
            {
                try { sessionLog.Dispose(); } catch { }
                sessionLog = null;
            }
            // 释放端点绑定 + 设备目录 (引擎已停, 设备不再被引用)
            if (bindings != null)
            {
                try { bindings.Dispose(); } catch { }
                bindings = null;
            }
            if (catalog != null)
            {
                try { catalog.Dispose(); } catch { }
                catalog = null;
            }
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
                trayIcon = null;
            }
            // R-10 补: "更多"弹层正常路径上已被关闭; 但 AppState 切换失败等
            // 异常路径可能留下一个未释放的实例 (Dispose 里会先归还借去的控件)。
            if (settingsFlyout != null)
            {
                try { if (!settingsFlyout.IsDisposed) settingsFlyout.Dispose(); } catch { }
                settingsFlyout = null;
            }
            // R-10 补: 顶部 ToolTip 持有一个 TOOLTIPS_CLASS 原生窗口 (与 R-02 同一类资源)
            if (tipTop != null)
            {
                try { tipTop.RemoveAll(); } catch { }
                try { tipTop.Dispose(); } catch { }
                tipTop = null;
            }
            // R-10 补: 两个 ManualResetEventSlim 内部各持一个 WaitHandle, 但**只在确认没有
            // 在途任务时才释放**。释放是有代价的: 上面 Wait(2000) 超时后, 后台线程仍可能走到
            // finally { startFinished.Set() } (MainForm.Engine.cs:405) 或
            // sinkRestartFinished.Set() (:864), 那会抛 ObjectDisposedException —— 而且是在
            // finally 里抛, 线程池上没人接 = 崩进程。IsSet=true 的语义就是"已结束/空闲",
            // 此时不会有在途的 Set; 没等到就让进程退出时由 OS 回收。
            // 外面再包一层 try: 万一本方法被重复调用, 对已释放的对象读 IsSet 也不该抛。
            try { if (startFinished.IsSet) startFinished.Dispose(); } catch { }
            try { if (sinkRestartFinished.IsSet) sinkRestartFinished.Dispose(); } catch { }
        }

        /// <summary>
        /// R-10 补: 把 <see cref="ReleaseRuntimeResources"/> 也接到 <c>Dispose</c> 上。
        ///
        /// <para>原先清理**只**挂在 <see cref="MainForm_FormClosing"/> 里, 等于假设"窗体一定是被用户
        /// 点 X 关掉的"。但 <c>Dispose</c> 是 IDisposable 契约里的正规退出路径: 程序里任何一处
        /// <c>using</c>/显式 Dispose、以及以后若加"切换主窗口"之类的逻辑, 都会绕过 FormClosing 直接
        /// 走这里, 那时 <c>bindings</c> / <c>catalog</c> / <c>activateEvent</c> 一个都放不掉 ——
        /// 分析器把这几项逐条报出来 (CA2213) 是有道理的, 只是它看不到 FormClosing 这条间接路径。</para>
        ///
        /// <para>幂等性由 <see cref="ReleaseRuntimeResources"/> 保证 (每项释放后置 null), 所以
        /// "FormClosing 已调过、Dispose 再调一次"是安全的。顺序上必须先于 <c>base.Dispose</c>:
        /// 那一步会销毁子控件, 而定时器 Tick / 消息过滤器可能还在碰它们。</para>
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseRuntimeResources();
            base.Dispose(disposing);
        }

        /// <summary>Stop + Dispose + 置 null; 重复调用安全。</summary>
        static void DisposeTimer(ref System.Windows.Forms.Timer t)
        {
            if (t == null) return;
            try { t.Stop(); } catch { }
            try { t.Dispose(); } catch { }
            t = null;
        }

        /// <summary>
        /// 批207 (审查 P2-13): 只写会话日志文件, 不碰任何控件。
        /// 供"日志框不可用"与"跨线程投递失败"两条路径共用 —— 这两种情况下都不能把行丢掉。
        /// SessionLog.Write 全程持锁, 任意线程可调用; 会话日志已释放时它自己静默返回。
        /// </summary>
        void WriteLogFileOnly(string msg)
        {
            Infrastructure.SessionLog log = sessionLog;
            if (log == null) return;
            try
            {
                log.Write(DateTime.Now.ToString("HH:mm:ss.fff"),
                    Infrastructure.SessionLog.Classify(msg), msg);
            }
            catch { }
        }

        delegate void LogDelegate(string msg);
        void Log(string msg)
        {
            // 卡片栅格的日志可能早于日志框建成 (或晚于它被释放) —— 那时只写文件
            if (txtLog == null || txtLog.IsDisposed)
            {
                WriteLogFileOnly(msg);
                return;
            }
            if (txtLog.InvokeRequired)
            {
                try { BeginInvoke(new LogDelegate(Log), msg); }
                catch
                {
                    // 批207 (审查 P2-13): BeginInvoke 失败 (句柄已销毁 / 窗体正在关闭 / 跨线程
                    // 投递被拒) 时旧实现直接吞掉这一行 —— 而崩溃前最后几行往往正是排障关键。
                    // SessionLog.Write 全程持锁, 任意线程可直写, 这里补写文件不再丢行。
                    WriteLogFileOnly(msg);
                }
                return;
            }

            // 运行期事件插播到规格行状态字 (用户指定: 日志里的状态也显示到声道标注处)。
            // 站在 Log 里搭桥的好处: 四类来源 (水位定时器 / 引擎看门狗 / 校正 provider 的
            // 音频线程 Report) 走的都是这一个漏斗, 一处接管全覆盖; 到这里必在 UI 线程。
            if (running && msg.StartsWith("[状态] ", StringComparison.Ordinal))
                MirrorRunStateEvent(msg.Substring(5).TrimEnd());

            // 格式: HH:mm:ss [LEVEL] [阶段] 内容 (批156: 界面到秒; 文件日志保留毫秒排查时序)
            Infrastructure.LogLevel level = Infrastructure.SessionLog.Classify(msg);
            // UI 与文件各取各的时间戳: 界面到秒 (用户要求清爽), 文件保留毫秒便于排查时序
            string stamp = DateTime.Now.ToString("HH:mm:ss");
            string fileStamp = DateTime.Now.ToString("HH:mm:ss.fff");
            string line = stamp + " [" + Infrastructure.SessionLog.Tag(level) + "] " + msg;

            // UI: 单条 8192 截断 + 条目间空行 + 自动滚底
            string ui = line;
            if (ui.Length > 8192) ui = ui.Substring(0, 8192) + "\n...(日志过长已截断)";
            // 批156: 行缓存入列 + 徽章计数 (缓存存截断后的 ui 文本, 与界面显示一致)。
            // 筛选态下类型不匹配的行不追加到界面 —— 缓存照记, 解除/切换筛选时重填回来。
            LogTextBox.LogKind kind = LogTextBox.KindFor(msg);
            AddLogCache(ui, kind);
            if (activeFilter == null || activeFilter == kind)
            {
                // 先看用户在不在底部: 正在往上翻历史时不要每次都把他拽回末尾
                // (ScrollToCaret 是整块重排 + 重画, 日志刷得快时也是主要开销之一)
                bool atBottom = LogAtBottom();
                // 批155: 按语义分组整行染色 (错误红/警告橙/提示蓝/状态·恢复绿/其余灰)。
                // 用行首方括号标签判定, 与文件落盘用的 Classify 分级互不干扰。
                txtLog.AppendColored(ui + "\r\n\r\n", LogTextBox.ColorOf(kind));
                // 总量上限: 超 30 万字符截到 15 万, 防长时间运行文本无限增长 (文件不截断)
                int total = txtLog.TextLength;
                bool trimmed = false;
                if (total > 300000)
                {
                    // 直接删除头部超量字符, 避免 txtLog.Text 整串复制+Substring 的两次大分配
                    txtLog.Select(0, total - 150000);
                    txtLog.SelectedText = "";
                    trimmed = true;
                }
                if (atBottom || trimmed)
                {
                    txtLog.SelectionStart = txtLog.TextLength;
                    txtLog.ScrollToCaret();
                }
            }

            // 文件持久化 (写原文, 不截断; 批156: 文件时间戳保留毫秒)
            if (sessionLog != null) sessionLog.Write(fileStamp, level, msg);
        }
    }
}
