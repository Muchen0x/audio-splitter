using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace StereoSplitter
{
    /// <summary>
    /// 批240 (审查 C1 + A1): 把一路的音量建议写回, **并读回校验**。
    /// <para><b>为什么不再是 <c>Action&lt;string,int&gt;</c></b>: 旧回调是 void, 只有抛异常才算失败 ——
    /// 卡片被删、端点写不进、承载者被悄悄改成混音增益, 界面都照样显示"已写入"。现在写完必须
    /// 读回实际值核对, 不一致就返回 -1, 由校准窗如实显示"写入失败"。</para>
    /// <para><b>端点承载为什么要传目标电平</b>: 端点"百分比 ↔ dB"没有可靠的通用换算 (批239 实测
    /// 按量程线性换算偏差 14~52dB), 所以由主窗口对设备做闭环 —— 写候选百分比 → 读回真实 dB →
    /// 按差值修正, 直到落进容差; <paramref name="percent"/> 只是它的起点/估算值。</para>
    /// </summary>
    /// <param name="deviceId">输出设备 ID。</param>
    /// <param name="endpointCarrier">true = 音量由设备端点承载; false = 混音增益 (百分比即精确解)。</param>
    /// <param name="percent">估算的百分比 (0~100)。混音增益以它为准。</param>
    /// <param name="targetLevelDb">端点要落到的目标电平 (dB, 绝对值); 混音增益传 NaN。</param>
    /// <returns>实际写入并读回确认的百分比 (0~100); 失败 = -1。</returns>
    delegate int CalibVolumeWriter(string deviceId, bool endpointCarrier, int percent, double targetLevelDb);

    /// <summary>
    /// 批240: 校准期间的端点音量上下文 (批235 <c>EnterCalibVolumeContext</c> 的返回值)。
    /// <para>把"还原动作"和"读端点真实电平"放在一起: 测量前主窗口把端点写成与运行期同条件,
    /// 测量与算建议时都要以**那一刻的真实电平**为准 —— 端点电平在进入上下文之后才等于卡片值,
    /// 开窗时读到的那个值作废。</para>
    /// </summary>
    sealed class CalibVolumeContext
    {
        /// <summary>幂等的还原动作 (测完/失败/关窗都会调, 重复调用不重复写设备)。</summary>
        public Action Exit;
        /// <summary>
        /// 读某设备端点的真实电平: 返回 <c>[当前电平 dB, 上限电平 dB]</c>, 读不到返回 null。
        /// </summary>
        public Func<string, double[]> ReadLevel;
    }

    /// <summary>一路待校准的输出 (一台设备)。</summary>
    sealed class CalibLane
    {
        public string DeviceId = "";
        public string Display = "";        // 设备友好名
        int currentDelayTenthMs;
        /// <summary>卡片上当前的延迟值（0.1 ms 刻度，批242）。</summary>
        public int CurrentDelayTenthMs
        {
            get { return currentDelayTenthMs; }
            set { currentDelayTenthMs = Model.DelayUnits.ClampTenthMs(value); }
        }
        /// <summary>卡片上当前的延迟值（整毫秒兼容属性）。</summary>
        public int CurrentDelayMs
        {
            get { return (int)Math.Round(currentDelayTenthMs / 10.0); }
            set { currentDelayTenthMs = Model.DelayUnits.ClampTenthMs(value * 10); }
        }
        /// <summary>
        /// 批206: 绑到这台设备上的卡片实际输出声道数 (真实分流时 SinkSpec.OutChannels)。
        /// <para>校准必须按这个声道数播放 —— 旧实现用端点完整 MixFormat 声道数, 与真实输出不同,
        /// 链路差异会被算进读数。0 = 未知 (探针自造的路), 此时退回端点格式并在结果里注明。</para>
        /// </summary>
        public int OutChannels;
        public double MeasuredMs = double.NaN;
        public double Confidence;
        public double SpreadMs;
        int suggestedTenthMs;
        /// <summary>建议延迟（0.1 ms 刻度，批242）。</summary>
        public int SuggestedTenthMs
        {
            get { return suggestedTenthMs; }
            set { suggestedTenthMs = Model.DelayUnits.ClampTenthMs(value); }
        }
        /// <summary>建议延迟（整毫秒兼容属性）。</summary>
        public int SuggestedMs
        {
            get { return (int)Math.Round(suggestedTenthMs / 10.0); }
            set { suggestedTenthMs = Model.DelayUnits.ClampTenthMs(value * 10); }
        }
        public bool HasSuggestion;
        /// <summary>
        /// 批199 (审查P3-2): 质量门判定的"读数不稳"说明 (null = 可信)。不稳的路不参与
        /// 基准取 max、不生成建议值 —— 基准路若读数抖, 其余各路的建议会全部继承它的误差。
        /// </summary>
        public string QualityNote;
        /// <summary>
        /// 批211: 离散度守卫是否判定这一路已收敛 (false = 预热不足, 链路仍在收敛, 读数不可信)。
        /// 不收敛的路不参与基准取 max、不生成建议值 —— 蓝牙冷启动的假读数正是靠它拦下的。
        /// </summary>
        public bool Converged = true;
        /// <summary>批211: 守卫说明 (null = 正常)。丢弃过预热残留段时是提示, 不收敛时是拒判原因。</summary>
        public string DispersionNote;
        /// <summary>批166: 这一路测过但没收到有效音 (如被音乐盖住/设备无声) —— 状态列据此写"未收到音"。</summary>
        public bool NoSignal;
        /// <summary>每次采到的延迟 (毫秒)。多轮取中位数, 单次抖动不左右结果。</summary>
        public readonly List<double> Samples = new List<double>();

        // ---- 批233: 平衡音量 (与延迟同一次测量得到, 不额外发声) ----
        /// <summary>卡片上当前的音量百分比 (0~100), 由主窗口填。</summary>
        public int CurrentVolumePercent = 100;
        /// <summary>
        /// 这一路的卡片主音量是否由**设备端点**承载 (主窗口按 EndpointVolumeAvailable 填)。
        /// <para>为什么这件事决定算法: 校准是把扫频**直接**送进端点, 绕过了路由矩阵 ——
        /// 端点音量在读数里, 混音增益不在。承载者是混音增益时必须按 20·log10(pct/100)
        /// 把这一段的衰减解析补回去, 否则这一路会显得比实际安静。</para>
        /// </summary>
        public bool VolumeIsEndpoint;
        /// <summary>
        /// 端点当前音量的**真实电平** (dB, <c>MasterVolumeLevel</c>)。混音增益承载时为 NaN。
        /// <para>批240: 百分比 ↔ dB 的换算一律以它为准 —— 批239 实测"标量在 VolumeRange 内按 dB
        /// 线性"是错的, 用量程换算会系统性偏差十几到几十 dB。</para>
        /// </summary>
        public double VolumeCurrentDb = double.NaN;
        /// <summary>端点音量拉满时的电平 (dB)。余量 = 它 − <see cref="VolumeCurrentDb"/>, 不需要模型。</summary>
        public double VolumeMaxDb = 0;
        /// <summary>端点标量→dB 曲线的幂律系数 (由当前点拟合); 混音增益承载时为 NaN。</summary>
        public double VolumeCurveK = double.NaN;
        /// <summary>true = 读不到当前点, <see cref="VolumeCurveK"/> 用的是经验默认值 (估算值不可靠)。</summary>
        public bool VolumeCurveAssumed;

        /// <summary>本路扫频在麦克风处的相对电平 (dB, 中位数); NaN = 没测到。</summary>
        public double MeasuredDb = double.NaN;
        /// <summary>本路各段 dB 的极差。大 = 响度读数不稳。</summary>
        public double SpreadDb;
        /// <summary>扫频幅度贴满幅 → 可能削顶, 不给音量建议。</summary>
        public bool Clipped;
        /// <summary>批246 (P1-3): 本路当前生效的数字残差细调 (dB, ∈ [-6, 0])，用于二次校准对齐基线。</summary>
        public double FineTrimDb;
        /// <summary>批260 (审查 D6): 多声道卡片各有效声道行的一致行增益百分比 (0~100; 单声道卡恒为 100)。</summary>
        public int RowGainPercent = 100;
        /// <summary>批260 (审查 D6): 同设备多声道卡片的有效声道行增益互不一致，设备级主音量无法同时平衡。</summary>
        public bool RowGainInconsistent;
        /// <summary>批244 (审查 C3): 卡片当前是否已静音 —— 已静音的路不参与响度平衡基准、不被自动解除静音。</summary>
        public bool Muted;
        /// <summary>批244: 该路在 2.1/多声道低音管理中的分频角色 (Bypass / MainHpf / SubLpf)。</summary>
        public ChannelFilterRole FilterRole;
        /// <summary>批244: 2.1 分频段粉红噪声测得的带内传递增益 (dB); NaN = 未测或未启用分频。</summary>
        public double BandLevelDb = double.NaN;

        /// <summary>建议音量百分比 (估算值); 只在 HasVolumeSuggestion 为 true 时有效。</summary>
        public int SuggestedVolumePercent;
        /// <summary>
        /// 建议的调整量 (dB, 负=衰减)。<b>这才是建议的权威表达</b> —— 百分比只是按曲线估出来的,
        /// 端点承载时真正写入哪个百分比由写回时的闭环决定 (可能与估算差一两个百分点)。
        /// </summary>
        public double VolumeDeltaDb;
        /// <summary>
        /// 端点要落到的**目标电平** (dB, 绝对值)。写回时闭环就是拿它去逼近; 混音增益承载时为 NaN。
        /// <para>用绝对电平而不是"当前 + 增量", 是因为写回时端点可能已经不在测量时的那个值上
        /// (停止态的端点音量会被还原), 绝对目标才仍然成立。</para>
        /// </summary>
        public double VolumeTargetLevelDb = double.NaN;
        /// <summary>这一路是否生成了音量建议。</summary>
        public bool HasVolumeSuggestion;
        /// <summary>不给建议的原因, 或"已按上限截断"/"音量格太粗"的说明 (null = 正常)。</summary>
        public string VolumeNote;
        /// <summary>批240 (审查 C1): 写回失败 (找不到卡片/端点写不进/读回不一致)。</summary>
        public bool VolumeWriteFailed;
        /// <summary>
        /// 批240: 这一路**已经写成功** (逐路记, 不共用窗口级的 <c>volumeApplied</c>)。
        /// <para>部分路写失败时, 成功的那几路仍要如实显示"已写入" —— 共用一个标志会让它们
        /// 退回显示建议值, 看起来像全都没写。</para>
        /// </summary>
        public bool VolumeApplied;
    }

    /// <summary>
    /// 延迟校准窗口: 让麦克风"听"每一路, 测出它们到耳朵的真实延迟差, 再把差值补到快的那一路上。
    ///
    /// <para><b>为什么要人参与</b>: 蓝牙/声卡的真实延迟藏在设备内部, 驱动报不出来;
    /// 唯一可靠的办法是放一段声音、用麦克风录下来量。麦克风要摆在**实际听音位置**,
    /// 这样量到的差值天然包含两只音箱的距离差, 补出来的声场才是对齐的。</para>
    ///
    /// <para><b>测量期间不需要停音乐</b>: 扫频是叠在正在播放的音乐上出去的, 定位靠
    /// <see cref="ChirpMatch"/> 的全段匹配滤波 + 峰显著度 (PSR), 不靠"先猜声音从哪儿开始"。
    /// 音乐盖过扫频时**报错而不是给一个数** —— 一个偏掉的延迟会让声场比不校准更歪。
    /// 分流在跑时链路照常运行 (端点不动、缓冲不断流), 校准只是多开一个播放流。</para>
    /// </summary>
    sealed class LatencyCalibrationForm : Form
    {
        /// <summary>
        /// 窗体基准字体。R-02 的同类问题: 原先每次校准都 <c>new Font(...)</c>, 而
        /// <c>Control.Dispose</c> 不释放 Font (只释放它缓存的 HFONT), 于是每开一次校准窗
        /// 就漏一个 GDI 字体句柄。改成进程内唯一实例 —— 校准窗可能开很多次, 字体只需一份。
        /// </summary>
        static readonly Font BaseFont = new Font("Microsoft YaHei UI", 9F);

        /// <summary>标题栏高度 (设计像素), 与主窗口同一支; ScaleForm 会再乘一次 DPI。</summary>
        const int TitleBarDesignHeight = 32;

        // 批251: 动作按钮行 —— 四个按钮统一宽 115 设计px, 整行 5 段留白 (左端 + 3 个中缝 + 右端)
        // 严格等宽, 与「添加设备」弹窗的「留白-取消-留白-添加-留白」同一手法。
        // 默认 600 设计宽: 4×115 + 5×28 = 600。
        const int ActionBtnWDesign = 115;
        const int ActionBtnGapMinDesign = 8;

        // 批105: 与主窗口同款自绘标题栏 —— 系统键只留一个关闭, 左上角小图标由窗体图标缩放。
        // 批236: 补最小化键 (与主窗口 btnMin 同款, 排在关闭键左边)。
        CaptionButton titleClose;
        CaptionButton titleMin;
        // 批118: 标题栏不再画应用图标 (与添加设备弹窗同批115的处理), 也没有 titleBarIcon 字段了。

        /// <summary>
        /// 每一路测几段。这些段在**同一个播放流**里连着走 (前面另有预热段、后面另有备用段, 都不计),
        /// 取中位数。不再按"轮次 × 路"交替: 交替意味着每测一次就要重开一次流,
        /// 而蓝牙端点每次重开都要重新建链, 那是在测冷启动延迟。
        /// <para>批211: 预热/备用段数统一读 <see cref="MicLatencyProbe"/> 的常量, 不在这里另写一份 ——
        /// 过去"2 段预热"在窗体里硬编码了 6 处, 与探针各写各的。</para>
        /// </summary>
        const int Takes = 3;

        /// <summary>批166: 分隔条上下各留的空白 (设计px) —— 缝条不与表格/日志壳贴住。</summary>
        const int SeamGapDesign = 8;

        readonly IList<CalibLane> lanes;
        /// <summary>
        /// 批165: 「刷新」时重新枚举输出设备的回调 (主窗口给)。校准窗是非模态的, 用户可能
        /// 在主窗口改了卡片延迟或增删了卡片 —— 点刷新时表格必须跟着一起刷新, 不能只重扫
        /// 麦克风。空 = 调用方没给回源 (探针直接 new 的场景), 此时只重绘现有表格。
        /// </summary>
        readonly Func<IList<CalibLane>> rescanLanes;
        readonly Action<string, int> applyDelay;   // (deviceId, delayMs) → 写回卡片并保存 (整毫秒兼容)
        readonly Action<string, int> applyDelayTenth;   // 批242: (deviceId, delayTenthMs) → 0.1ms 精度写回
        /// <summary>批233: (deviceId, 音量%) → 写回卡片音量并保存。null = 该入口不支持写回音量。</summary>
        readonly CalibVolumeWriter applyVolume;
        /// <summary>
        /// 批235 (审查 L2-1): 测量前"临时把端点音量写成与运行期同条件"的入口, 返回值是
        /// "测完还原"的动作 (null = 不需要/进入失败)。null 委托 = 调用方不支持 (探针直接 new 的场景)。
        /// <para><b>为什么非要有它</b>: 分流停止后 <c>UnbindAll(restore:true)</c> 已把端点音量还原成
        /// 启动前的值, 而停止态拖卡片音量只存盘、不写端点 —— 于是「卡片 40% / 端点 100%」长期并存。
        /// 校准的扫频是**直接送进端点**的 (绕过路由矩阵), 读数里带的是端点真值; 算法若按卡片值
        /// 认定"端点承载 ⇒ 读数已含这级衰减", 就会把 100% 下的读数当成 40% 下的读数 ——
        /// 各路端点都被还原成同一值时读数全相等, 会误报"各路响度本来就一致" (假阴性);
        /// 只有部分端点被改过时, 建议方向甚至可能是反的。</para>
        /// </summary>
        readonly Func<CalibVolumeContext> enterVolumeContext;
        /// <summary>批235: 当前还没收尾的"端点音量上下文"。幂等收尾, 正常/异常/关窗三处共用。</summary>
        CalibVolumeContext volumeContext;
        /// <summary>实际分流用的输出缓冲档位 (毫秒)。测量必须用同一个值, 否则两路的缓冲差测不准。</summary>
        readonly int outLatencyMs;
        /// <summary>
        /// 分流当前是否正在运行。只影响提示文案与「应用后是否立即生效」的说明 ——
        /// 测量本身不再需要上层静音, 运行与停止两种状态下走的是同一条路。
        /// </summary>
        readonly bool hostRunning;
        /// <summary>
        /// 主窗口外框 (物理像素)。批151: 校准窗开在主窗口正中央 —— 仍不挂 owner
        /// (批128: owned 窗会永远压在主窗口上面), 只借它的几何做定位。
        /// 空 = 调用方没给 (探针直接 new 的场景), 退回主屏居中。
        /// </summary>
        readonly Rectangle parentBounds;
        /// <summary>
        /// 批159: 分流正在捕获的回环源设备 ID。「测分流总延迟」把扫频送回这个设备, 由分流链路
        /// 自己送到各路; 空 = 分流没跑/拿不到源设备, 该模式不可用。
        /// </summary>
        readonly string captureDeviceId;
        /// <summary>
        /// 批167: 运行期回环源查询回调 (主窗口给)。校准窗是非模态的 —— 先开窗口再启动分流
        /// 是正常用法, 打开时快照到的 captureDeviceId 不能当真。每次按下「测分流总延迟」
        /// 都现查一次; 返回 null/空 = 分流当前没在跑。回调优先于构造时快照 (探针仍可只传快照)。
        /// </summary>
        readonly Func<string> currentCaptureId;
        /// <summary>
        /// 批213 (审查 H2): 运行期捕获端采样率查询回调 (主窗口给)。校准播放必须与真实分流输出
        /// 用同一个采样率来源, 否则链路差异会被算进读数。返回 0 = 分流没在跑/拿不到,
        /// 探针退回"按被测端点混音格式播放"并在结果里写明这处差异。
        /// </summary>
        readonly Func<int> currentCaptureRate;
        /// <summary>批244: 当前 2.1 低音分频配置回调（用于直连校准后追加分频段粉红噪声响度测量）。</summary>
        readonly Func<CrossoverSettings> currentCrossover;
        /// <summary>批244 (审查 L6-1): 将校准窗口日志同步转发到主会话日志，避免关窗后丢失排查记录。</summary>
        readonly Action<string> hostLog;
        /// <summary>批247 (P2-5): 应用 2.1 低音极性建议的回调（仅用户点「应用延迟建议」时触发）。</summary>
        readonly Action<bool> applySubInvert;
        /// <summary>批244: 本轮音量平衡是否采用了 2.1 分频段粉红噪声读数。</summary>
        bool usedBandLoudness;
        /// <summary>批247 (P2-5): 本轮 2.1 分频区 0°/180° 相位自动判定结果。</summary>
        PolarityProbeResult polarityResult;

        readonly Label lblMic = new Label();   // 批128: 提升为字段, 缩放时随布局走
        readonly RoundedCombo cmbMic = new RoundedCombo { Height = 24, ItemHeight = 24, MaxDropDownItems = 10 };
        // 批268 (O8): 多点麦克风平均开关 —— 放在顶部麦克风行刷新键左侧，不改变下方 4 按钮动作行等距排布
        readonly CheckBox chkMultiPoint = new CheckBox { Text = "多点平均", AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        readonly List<double[]> multiPointRounds = new List<double[]>();
        int multiPointCount;
        double multiPointMaxSpreadDb;
        readonly RoundButton btnRescan = new RoundButton { Text = "刷新" };
        readonly ScrollListView lv = new ScrollListView();   // 批121: 会汇报滚动, 供壳画自绘细滑条
        /// <summary>批120: 列表圆角壳 (与日志壳同一套观感)。在 BuildUi 里赋值, 不能 readonly。</summary>
        RoundListShell listShell;
        /// <summary>批165: 表格与日志之间的分隔条 —— 与主窗口分隔条同一套观感 (不可拖)。</summary>
        readonly SeamBar seamBar = new SeamBar();
        readonly Label lblState = new Label();
        readonly RoundButton btnStart = new RoundButton { Text = "开始校准" };
        readonly RoundButton btnApply = new RoundButton { Text = "应用延迟建议" };
        /// <summary>
        /// 批163: 「测分流总延迟」不再是一个"模式选项", 而是一个**动作按钮** —— 按下就直接开始
        /// 测分流链路的延迟 (不需要先选模式再点开始)。左边「开始校准」仍然是原来的直连设备校准。
        /// </summary>
        readonly RoundButton btnSplit = new RoundButton { Text = "测分流总延迟" };
        /// <summary>
        /// 批233: 「平衡音量」—— 与「应用延迟建议」并列的第二个应用动作。分开放的理由与延迟一样:
        /// 用户可能只想改其中一项, 而延迟改的是链路参数、音量改的是设备端点, 混在一个按钮里没法反悔。
        /// </summary>
        readonly RoundButton btnBalance = new RoundButton { Text = "平衡音量" };
        // 批129: 底部「关闭」按钮去掉 —— 标题栏 × 是唯一关闭入口 (Alt+F4 亦可用)。
        readonly LogTextBox txtLog = new LogTextBox();
        /// <summary>批119: 日志圆角壳 (与主窗口同一套): 圆角浅灰框 + 左右对称内衬 + 自绘细滚动条。
        /// 在 BuildUi 里赋值, 不能 readonly。</summary>
        RoundLogShell logShell;

        List<MicDeviceInfo> mics = new List<MicDeviceInfo>();
        Thread worker;
        volatile bool cancel;
        bool measuring;
        /// <summary>
        /// 批167: 每轮测量一个生成号。快速「开始→停止→再开始」时, 旧线程的 UI 回投会
        /// 晚到并覆盖新一轮的状态 (卡在"测量中…")。所有回投带号, 过时的直接丢弃。
        /// </summary>
        int runGen;
        bool applied;
        /// <summary>批233: 音量建议是否已写回卡片 (与延迟的 <see cref="applied"/> 分开记)。</summary>
        bool volumeApplied;
        /// <summary>批159: 本轮测量用的模式。建议值公式按它选, 测量中不会被改动。</summary>
        bool measuredThroughSplitter;
        /// <summary>
        /// 批163: 测分流总延迟的一次合测结果 (ms)。该模式下所有路一起发声, 麦克风听到的是
        /// 整条链路的声音, 只能给出一个总延迟 —— 不再逐路读数, 所以单独存一个值。
        /// </summary>
        double chainMeasuredMs = double.NaN;
        /// <summary>批165: 合测读数的置信度与极差 —— 写进「分流总延迟」行的状态列。</summary>
        double chainConfidence, chainSpreadMs;
        /// <summary>批211: 合测读数是否已收敛 (预热不足时为 false) 与守卫说明。</summary>
        bool chainConverged = true;
        string chainDispersionNote;
        /// <summary>批199: 建议值未生成的原因 (null = 正常生成或尚未测); 供 ReportSuggestions 说明。</summary>
        string suggestSkipNote;
        /// <summary>批233: 音量建议未生成的原因 (null = 正常)。供 ReportVolumeSuggestions 说明。</summary>
        string volumeSkipNote;
        /// <summary>批233: 本轮音量平衡的目标电平 (dB, 只用于报告与"还差多少"的说明)。</summary>
        double volumeTargetDb = double.NaN;
        /// <summary>批165: 表格里「分流总延迟」那一行的下标 (只在合测轮次存在), -1 = 没有该行。</summary>
        int chainRow = -1;
        /// <summary>
        /// 批167: 用户拖分隔条后表格的**像素高度**; -1 = 还没拖过, 用默认 140 设计px。
        /// 存像素而非比例 —— 窗口缩放时上版高度不动, 增减的高度全由日志面板吸收
        /// (用户明确要求"缩放窗口时不动上面版"; 批174 起没拖过也按这个规矩走)。
        /// </summary>
        int listHeight = -1;
        /// <summary>测量中点了关闭: 先停止, 等线程收尾后再真正关窗 (不让声音留在半空)。</summary>
        bool closeAfterStop;

        /// <summary>
        /// 测分流总延迟是否具备运行条件 (分流在跑 + 拿得到回环源)。
        /// <para>批160: 它不再控制按钮 Enabled —— 按钮随时可点; 按下时用它校验,
        /// 不具备条件就明确提示, 不静默退回直连。</para>
        /// <para>批163: 不再要求「能逐路静音」—— 合测模式不碰任何路的静音状态。</para>
        /// </summary>
        internal bool ThroughModeAvailable
        {
            get { return !string.IsNullOrEmpty(CaptureIdNow()); }
        }

        /// <summary>现取当前的回环源设备 ID: 有运行期回调以它为准, 否则退回构造快照。</summary>
        string CaptureIdNow()
        {
            if (currentCaptureId != null)
            {
                try { return currentCaptureId() ?? ""; } catch { return ""; }
            }
            return captureDeviceId ?? "";
        }
        /// <summary>
        /// 批213: 现取真实分流当前捕获端的采样率; 0 = 不知道 (分流没在跑 / 调用方没给回调)。
        /// 回调抛异常一律按"不知道"处理 —— 校准不能因为主窗口这一次查询失败而整轮不测。
        /// </summary>
        int CaptureRateNow()
        {
            if (currentCaptureRate == null) return 0;
            try { return currentCaptureRate(); } catch { return 0; }
        }
        /// <summary>批244: 现取当前低音分频配置；回调未提供或异常时退回禁用状态。</summary>
        CrossoverSettings CrossoverNow()
        {
            if (currentCrossover == null) return CrossoverSettings.Disabled;
            try { return currentCrossover() ?? CrossoverSettings.Disabled; }
            catch { return CrossoverSettings.Disabled; }
        }
        /// <summary>本轮测量是否走了分流链路 (探针读)。</summary>
        internal bool MeasuredThroughSplitter { get { return measuredThroughSplitter; } }

        public LatencyCalibrationForm(IList<CalibLane> lanes, int outLatencyMs, Action<string, int> applyDelay,
            bool hostRunning = false, Rectangle parentBounds = default(Rectangle), string captureDeviceId = null,
            Func<IList<CalibLane>> rescanLanes = null, Func<string> currentCaptureId = null,
            Func<int> currentCaptureRate = null, CalibVolumeWriter applyVolume = null,
            Func<CalibVolumeContext> enterVolumeContext = null, Action<string, int> applyDelayTenth = null,
            Func<CrossoverSettings> currentCrossover = null, Action<string> hostLog = null,
            Action<bool> applySubInvert = null)
        {
            if (lanes == null) throw new ArgumentNullException("lanes");
            this.lanes = lanes;
            this.rescanLanes = rescanLanes;
            this.applyDelay = applyDelay;
            this.applyDelayTenth = applyDelayTenth;
            this.applyVolume = applyVolume;
            this.enterVolumeContext = enterVolumeContext;
            this.outLatencyMs = Math.Max(5, Math.Min(500, outLatencyMs));
            this.hostRunning = hostRunning;
            this.parentBounds = parentBounds;
            this.captureDeviceId = captureDeviceId;
            this.currentCaptureId = currentCaptureId;
            this.currentCaptureRate = currentCaptureRate;
            this.currentCrossover = currentCrossover;
            this.hostLog = hostLog;
            this.applySubInvert = applySubInvert;

            Text = "延迟校准";
            // 批128: 窗口不再挂在 MainForm 之下 —— 主窗口获得焦点时可以盖住校准窗,
            // 不会永远浮在最上面。独立任务栏按钮让它被盖住后仍能一键切回来。
            // 批151: 用户要求"在主窗口中间打开"。无 owner 时 CenterParent 会退化成屏幕
            // 居中, 所以改 Manual + Load 里按主窗口 Bounds 自己算中心 (见 CenterOverParent)。
            StartPosition = FormStartPosition.Manual;
            // 批105: 同步主窗口风格 —— 收掉系统标题栏, 自己画同色标题栏 + 圆角边框。
            // 保留 WS_THICKFRAME 让 DWM 给出 Win11 圆角与边框几何 (与主窗口同一手法);
            // 批128: 边缘缩放热区由 WM_NCHITTEST 手工给出 (与主窗口 HitTestCaption 同一套),
            // 现在窗口可以自由拉大拉小, 内部控件由 LayoutBody 跟随。
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.AllPaintingInWmPaint, true);
            DoubleBuffered = true;
            // 用设计像素写, Load 里的 Dpi.ScaleForm 会再乘一次因子 (与主窗口一致)。
            Padding = new Padding(0, TitleBarDesignHeight, 0, 0);
            // 批135: 默认 400x400 (设计px, Load 时随 DPI 缩放)。400 总高含标题栏,
            // LayoutBody 的 baseH=Dpi.S(399) 只余 1px 增量, 列表/日志布局几乎不变。
            // 批233: 宽度 400 → 600 —— 新增「音量」列后, 5 列时代的 400 宽会把「状态」「音量」
            // 两列一起挤到最小宽 (列总宽 = 输出设备 + 3×84 + 120 + 108), 表头文字放不下。
            // 高度不变: 上版 140 设计px 与日志面板的布局都没动。
            ClientSize = new Size(600, 400);
            Font = BaseFont;
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // 批116: 关闭键悬浮效果对齐输出卡片 × (圆角浅灰底), 不用 Windows 红底约定
            titleClose = new CaptionButton(CaptionGlyph.Close) { AccessibleName = "关闭", NeutralClose = true };
            titleClose.Click += (s, e) => Close();
            // 批236: 最小化键 —— 与关闭键同一支弹窗风格 (NeutralClose 圆角浅灰底),
            // 点击走 WindowState (与主窗口 btnMin 同法)。FormBorderStyle.None 下系统不画窗口键,
            // 自绘的这一组是唯一入口, 补上后校准窗可以收起来而不必关掉 (测量状态得以保留)。
            titleMin = new CaptionButton(CaptionGlyph.Minimize) { AccessibleName = "最小化", NeutralClose = true };
            titleMin.Click += (s, e) => WindowState = FormWindowState.Minimized;

            BuildUi();
            ReloadMics();
            FillLanes();
            // 批130: 说明文字移到日志, 打开窗口即显示 (不再占 lblTip 的独立区域)。
            AppendIntro();
            RefreshState();
        }

        // ==================== 界面 ====================

        void BuildUi()
        {
            // 内容整体让出一条自绘标题栏 (设计像素; Load 里 ScaleForm 会统一乘 DPI)。
            int top = TitleBarDesignHeight;
            lblMic.Text = "麦克风:";
            lblMic.Location = new Point(12, 15 + top);
            lblMic.AutoSize = true;

            cmbMic.Location = new Point(72, 12 + top);
            cmbMic.Width = 400;
            // 批151: 弹窗里的下拉不画蓝色焦点框 (与添加设备弹窗的 cmbDevice/cmbChannel 一致)。
            // 窗口打开时 WinForms 自动把焦点给第一个可 Tab 控件, keyboardFocusCues 默认 true,
            // 不关掉的话麦克风下拉一圈蓝边就挂在刚打开的窗口上。
            cmbMic.FocusCueEnabled = false;
            // 弹层宽度跟着本体走 (RoundedCombo.DropDownWidth 默认 0 = 同宽): 比本体宽出来的那一截,
            // 视觉上就是两个错开的框。名字太长时靠行内省略号收尾。

            chkMultiPoint.Location = new Point(396, 12 + top);
            chkMultiPoint.Size = new Size(78, 22);
            chkMultiPoint.CheckedChanged += (s, e) => OnMultiPointToggled();

            btnRescan.Location = new Point(480, 11 + top);
            btnRescan.Width = 88;
            btnRescan.Height = 24;
            // 批165: 刷新 = 重扫麦克风 **连带表格一起刷新** (用户原话)。表格里的「当前延迟」
            // 是打开窗口时从卡片抄来的快照, 非模态下主窗口改了延迟/加减了卡片, 只重扫麦克风
            // 表格就会停在旧值上 —— 所以统一走 RescanAll。
            btnRescan.Click += (s, e) => RescanAll();

            // 批130: 说明文字移进日志, lblTip 占位撤掉 —— 列表上移到它的位置 (44+top)。

            lv.Location = new Point(12, 44 + top);
            lv.Size = new Size(556, 140);
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.GridLines = true;
            lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            lv.MultiSelect = false;
            lv.HideSelection = true;
            // 列宽 (设计px): 数值列加宽到 84 —— 原来 66 放不下 "87.1 ms" 这类值 (125% 下必截断);
            // 「输出设备」列不写死, LayoutListCols 按列表实际宽度把剩余宽度全给它 (批120:
            // 原来列总宽 536 < 列表 556, 尾部多一条无主空白列)。
            // 批126: 全部居左 (数值列原来右对齐, 用户要求网格文字统一居左)。
            lv.Columns.Add("输出设备", 226);
            lv.Columns.Add("当前延迟", 84);
            lv.Columns.Add("实测", 84);
            lv.Columns.Add("建议", 84);
            // 批236: 「音量」紧跟「建议」(用户要求), 状态列挪到最后一列。
            lv.Columns.Add("音量", 108);
            lv.Columns.Add("状态", 120);
            LayoutListCols();
            lv.Resize += (s, e) => LayoutListCols();
            // 竖向滚动条出现/消失会改客户区宽 (列总宽没跟着变就会挤出原生横向条 —— 截图里的
            // 那条就是它)。客户区一变就重排列宽, 横向永远刚好放满, 原生横条从此没理由出现。
            // 批125: 只看**宽度** —— 底部横向滑条带出现/消失会改客户区"高度", 不能因此把
            // 用户手动列宽洗掉回自动对齐。
            int lastClientW = -1;
            lv.ClientSizeChanged += (s, e) =>
            {
                if (lv.ClientSize.Width != lastClientW)
                {
                    lastClientW = lv.ClientSize.Width;
                    colsUser = false;
                    LayoutListCols();
                }
            };
            // 批123: LV 每次自己重排完布局 (WM_SIZE/重绘/竖条翻转/滚动) 都把列宽重新对齐
            // 到它排出来的列头宽 —— 列/列头/行三方恒一致, 横向滚动与悬空分隔线失去存在理由。
            lv.LayoutSettled += (s, e) => LayoutListCols();
            lv.Scrolled += (s, e) => LayoutListCols();
            // 批124: 分隔条拖动保留 —— 用户拖动后的列宽被尊重, 自动对齐让位;
            // 系统级事件 (窗口缩放/数据重填) 才回到自动分配。
            // 批126: 拖动中做两件事 —— 最小宽限制 (标题放不下就拦) + 实时补差 (弹性列吸收
            // 差值, 列总宽恒等于列头宽: 悬空分隔线/幽灵拖点/行区细线从几何上消失)。
            // 注意: ColumnWidthChanging 只在真实拖动时触发 (实测程序化设宽不发, 只有
            // ColumnWidthChanged) —— 所以最小宽钳位与补差以 Changed 为可靠兜底,
            // Changing 的 cancel 只是真实拖动的提前拦截 (分隔条停在最小宽, 不回弹)。
            lv.ColumnWidthChanging += (s, e) =>
            {
                if (initializing || colsAdjusting || colsBalancing) return;
                if (e.NewWidth < ColMinWidth(e.ColumnIndex)) e.Cancel = true;
                else { colsUser = true; BalanceCols(e.ColumnIndex, e.NewWidth); }
            };
            lv.ColumnWidthChanged += (s, e) =>
            {
                if (initializing || colsAdjusting || colsBalancing) return;
                colsUser = true;
                if (e.ColumnIndex < 0 || e.ColumnIndex >= lv.Columns.Count) return;
                // 兜底: 某些路径不发 Changing (实测程序化设宽只有 Changed) —— 最小宽钳位
                // 和补差都在这里做一遍; 真实拖动时 Changing 已做过, 这里算出来差值为 0, 幂等。
                colsBalancing = true;
                try
                {
                    if (lv.Columns[e.ColumnIndex].Width < ColMinWidth(e.ColumnIndex))
                        lv.Columns[e.ColumnIndex].Width = ColMinWidth(e.ColumnIndex);
                    BalanceCols(e.ColumnIndex, lv.Columns[e.ColumnIndex].Width);
                }
                finally { colsBalancing = false; }
            };

            // 批120: 列表也包进圆角壳 (与日志壳同一套): 圆角浅灰描边, 系统 3D 边框藏掉。
            // 注意 Location/Size 必须用字面量 (与下面 logShell 同理) —— 构造函数里 Size 赋值
            // 会触发 Recalc 把 lv 挪到 (1,1), 引用 lv 的现值就会把壳摆错位置 (批120 实测踩坑)。
            // 批165: 表格下移到状态行+按钮行之下 (顺序: 麦克风 → 状态 → 按钮 → 表格 | 日志)。
            listShell = new RoundListShell(lv)
            {
                Location = new Point(12, 106 + top),
                Size = new Size(556, 140)
            };

            // 批165: 状态行上移到麦克风行下面 (用户: 「这个部分放到这个下面」)。
            lblState.Location = new Point(12, 44 + top);
            lblState.Size = new Size(556, 20);
            lblState.ForeColor = Color.FromArgb(90, 96, 106);
            // 批135: 默认 400 宽下状态行放不下整句 —— 单行省略号截断, 拉宽窗口即完整显示。
            lblState.AutoEllipsis = true;

            // 批251: 初始摆位与 LayoutBody 同构 (设计像素): 112→115 统一宽, 五段等宽留白 28。
            btnStart.Location = new Point(28, 68 + top);
            btnStart.Size = new Size(ActionBtnWDesign, 28);
            btnStart.Click += (s, e) => ToggleMeasure();

            btnApply.Location = new Point(171, 68 + top);
            btnApply.Size = new Size(ActionBtnWDesign, 28);
            btnApply.Click += (s, e) => ApplySuggestions();

            // 批233: 音量建议与延迟建议分开应用 —— 延迟改链路、音量改设备端点, 混一起没法反悔。
            // 批251: 「平衡音量」移到「应用延迟建议」右边 (紧邻两个应用动作)。
            btnBalance.Location = new Point(314, 68 + top);
            btnBalance.Size = new Size(ActionBtnWDesign, 28);
            btnBalance.Click += (s, e) => ApplyVolumes();

            // 批163: 「测分流总延迟」是一个动作按钮 —— 按下直接开始测分流链路, 不用先选模式。
            // 批251: 移到最右, 与前三项 (直连校准 + 两个应用动作) 分开。
            btnSplit.Location = new Point(457, 68 + top);
            btnSplit.Size = new Size(ActionBtnWDesign, 28);
            btnSplit.Click += (s, e) => ToggleSplitMeasure();

            // 批129: 底部「关闭」键移除, 只留标题栏 × (右上角)。

            // 批119: 日志显示对齐主窗口风格 —— 同一款 LogTextBox + RoundLogShell 圆角壳
            // (圆角浅灰框 + 左右 10 设计px 对称内衬 + 自绘 4px 圆头细滚动条), 字体/底色也同款。
            // 位置尺寸沿用原裸 TextBox 的摆位; BorderStyle/ScrollBars 由壳的构造统一接管。
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.BackColor = Color.FromArgb(250, 250, 250);   // 主窗口日志同款底色
            txtLog.Font = new Font("Consolas", 9F);             // 主窗口日志同款等宽字体
            txtLog.WordWrap = true;
            // 批165: 表格与日志之间放一条与主窗口同款的分隔条 (中间细线 + 两端喇叭口圆角 +
            // 中央把手)。缝条本身与主窗口缝带同高 (6), 紧贴表格下缘与日志上缘 ——
            // 最终位置/尺寸一律由 LayoutBody 在 Load 里按 DPI 重算, 这里只是缩放前的初值,
            // 必须与 LayoutBody 的「紧贴」摆位一致 (探针 CALIB-SEAM 断言的就是这个)。
            seamBar.Location = new Point(12, 246 + top);
            seamBar.Size = new Size(556, SeamBar.DesignHeight);
            logShell = new RoundLogShell(txtLog)
            {
                Location = new Point(12, 246 + SeamBar.DesignHeight + top),
                // 批129: 日志框高度减半 —— 202 → 101 设计px。
                Size = new Size(556, 101)
            };
            txtLog.ContextMenuStrip = BuildLogMenu();

            // 按钮换成主窗口同款自绘圆角描边按钮 (白底 + 同一支浅灰边框 + 深灰字)
            foreach (var b in new[] { btnRescan, btnStart, btnApply, btnBalance, btnSplit })
            {
                b.Outline = true;
                b.FillColor = Color.White;
                b.BorderColor = OutputCardControl.BorderColor;
                b.TextColor = Color.FromArgb(64, 64, 64);
            }

            // 批166/167: 分隔条可拖动 —— 拖到新位置后按新 Top 反算表格高度, 再走 LayoutBody
            // 重排。存**像素高度**: 之后窗口缩放时上版保持这个高度, 多出来的高度全给日志。
            seamBar.SplitMoved = delegate(int newTop)
            {
                int bodyTop = listShell.Top, bodyH = ClientSize.Height - bodyTop - Padding.Bottom;
                int seamZone = SeamBar.DesignHeight + 2 * Dpi.S(SeamGapDesign);
                int want = newTop - bodyTop - Dpi.S(SeamGapDesign);
                int max = bodyH - seamZone - Dpi.S(70);
                if (max < Dpi.S(90)) return;
                listHeight = Math.Max(Dpi.S(90), Math.Min(want, max));
                LayoutBody();
            };

            Controls.AddRange(new Control[]
            {
                lblMic, cmbMic, chkMultiPoint, btnRescan, lblState,
                btnStart, btnApply, btnBalance, btnSplit, listShell, seamBar, logShell, titleClose, titleMin
            });
            // 与主窗口同一套 DPI 放大 + 圆角边框 (控件都按 96 DPI 摆好后, Load 里整体乘一次)
            Load += (s2, e2) =>
            {
                Dpi.ScaleForm(this);
                // 批165: 主体三件贴边的左右/底部让边 (主窗口 ReserveResizeBorder 同款):
                // 6 设计px 缩放边 —— 表格/分隔条/日志贴在它内缘, 缝带两端的喇叭口弧
                // 补画在这条让边里 (主窗口 PaintSplitterBleed 同款)。
                Padding = new Padding(Dpi.S(6), Padding.Top, Dpi.S(6), Dpi.S(6));
                // 批129: 取消缩放最小限制 —— 想缩多小就缩多小, 控件由 LayoutBody 尽量跟随,
                // 极小尺寸下部分控件会被裁掉/压扁, 但不再被 Windows 拦住无法缩小。
                LayoutBody();
                // DPI 缩放会重设 ListView 列宽 → 发 ColumnWidthChanged, 被批126 的兜底当成
                // "用户拖动" 触发级联补差 (实测把「建议」压到最小宽)。初始化完成后清掉这个
                // 误记, 按最终视口宽重新铺满 —— 之后用户真拖动才置 colsUser。
                initializing = false;
                colsUser = false;
                LayoutListCols();
                ApplyWindowFrame();
                CenterOverParent();
            };
            // 批128: 用户拖边缘改大小 → 所有控件按当前客户区重新摆 (水平跟随, 列表/日志分高度)
            ClientSizeChanged += (s2, e2) => { if (IsHandleCreated) LayoutBody(); };
        }

        /// <summary>
        /// 批151: 把窗口摆到主窗口正中央。Load 里 Dpi.ScaleForm 已经把 Size 放大到物理像素,
        /// 这里的 Width/Height 与 parentBounds 同坐标系。夹到主窗口所在显示器的工作区:
        /// 主窗口贴边时校准窗不能被切到屏幕外 (多屏不同 DPI 时也靠这里挑对显示器)。
        /// </summary>
        void CenterOverParent()
        {
            Rectangle anchor = parentBounds.IsEmpty
                ? Screen.PrimaryScreen.WorkingArea : parentBounds;
            Rectangle work = Screen.FromRectangle(anchor).WorkingArea;
            int x = anchor.Left + (anchor.Width - Width) / 2;
            int y = anchor.Top + (anchor.Height - Height) / 2;
            Location = new Point(Math.Max(work.Left, Math.Min(x, work.Right - Width)),
                                 Math.Max(work.Top, Math.Min(y, work.Bottom - Height)));
        }

        /// <summary>
        /// 批128: 窗口可缩放后的统一布局。所有位置都由「设计像素 × DPI + 当前客户区」算出,
        /// 与 BuildUi 的初值同构 (100% DPI、初始尺寸下逐项相等)。多出来的宽度给横向铺满的
        /// 控件 (提示/列表/状态/日志), 多出来的高度按 2:3 分给列表与日志。
        /// </summary>
        /// <summary>
        /// 批251: 动作按钮行的等距布局 (纯计算, 自检/探针直接调)。4 个按钮按
        /// 「留白-按钮-留白-按钮-留白-按钮-留白-按钮-留白」排满整行, 5 段留白严格相等;
        /// 余数 (0~4px) 摊给前几个按钮 (每个 +1px), 留白与左右端仍完全一致。
        /// 行宽不够放下最小留白时夹到 minGap, 按钮保持 buttonW 不缩小 (由窗口裁切, 批129)。
        /// </summary>
        internal static void LayoutActionRow(int rowWidth, int buttonW, int minGap,
            out int[] xs, out int[] widths, out int gap)
        {
            xs = new int[4];
            widths = new int[4];
            int g = (rowWidth - buttonW * 4) / 5;
            int extra = 0;
            if (g < minGap)
            {
                g = minGap;
            }
            else
            {
                extra = Math.Max(0, rowWidth - g * 5 - buttonW * 4);
            }
            gap = g;
            int x = g;
            for (int i = 0; i < 4; i++)
            {
                int w1 = buttonW + (i < extra ? 1 : 0);
                xs[i] = x;
                widths[i] = w1;
                x += w1 + g;
            }
        }

        void LayoutBody()
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            int m = Dpi.S(12), top = Padding.Top;
            if (w <= 0 || h <= 0 || cmbMic == null || logShell == null) return;
            // 批165: 主体三件 (表格 | 分隔条 | 日志) 用主窗口同款「让边 + 贴边」结构 ——
            // 窗口左右各让一条缩放边 (6 设计px, 与主窗口 ResizeBorderDesign 同数, Load 里
            // 写进 Padding), 三件贴在让边内缘、日志壳底边顶到下让边。缝带两端的喇叭口弧
            // 由 OnPaint 补画进让边 (主窗口 PaintSplitterBleed 同款), 整条缝从窗口左缘
            // 连续通到右缘 —— 整个窗口读成上下两个圆角矩形。顶部控件 (麦克风/状态/按钮)
            // 不属于两块面板, 仍用 12 设计px 边距。
            int grip = Padding.Left;

            // 顶部麦克风行: 刷新键贴右, 「多点平均」复选框紧贴其左, 下拉框吃掉剩余宽度
            btnRescan.SetBounds(w - m - Dpi.S(88), top + Dpi.S(11), Dpi.S(88), Dpi.S(24));
            int mpW = Dpi.S(78);
            chkMultiPoint.SetBounds(btnRescan.Left - Dpi.S(6) - mpW, top + Dpi.S(12), mpW, Dpi.S(22));
            cmbMic.SetBounds(Dpi.S(72), top + Dpi.S(12),
                Math.Max(Dpi.S(100), chkMultiPoint.Left - Dpi.S(72) - Dpi.S(6)), Dpi.S(24));
            lblMic.Location = new Point(m, top + Dpi.S(15));

            // 批165: 布局顺序改为 麦克风 → 状态行 → 按钮行 → 表格 | 分隔条 | 日志。
            // 状态行与按钮行上移到麦克风行下面 (用户要求); 表格与日志分掉余下的高度,
            // 表格拿增量 2/5, 日志吃剩下的, 两者之间是那条与主窗口同款的分隔条。
            int topW = Math.Max(0, w - 2 * m);
            lblState.SetBounds(m, top + Dpi.S(44), topW, Dpi.S(20));
            int btnY = lblState.Bottom + Dpi.S(4);
            // 批251: 动作按钮行 —— 开始校准｜应用延迟建议｜平衡音量｜测分流总延迟, 四个等宽按钮
            // 与 5 段等宽留白 (左端、3 个中缝、右端)。默认 600 设计宽正好 4×115 + 5×28; 拉宽窗口
            // 时留白一起等距变宽 (余数 ≤1px 摊给按钮宽度, 保证五段留白严格相等); 缩窄到留白低于
            // 最小值时夹紧留白、按钮保持最小可读宽, 超出部分照旧由窗口裁掉 (批129 不设最小窗宽)。
            int[] rowX, rowW;
            int btnGap;
            LayoutActionRow(w, Dpi.S(ActionBtnWDesign), Dpi.S(ActionBtnGapMinDesign),
                out rowX, out rowW, out btnGap);
            RoundButton[] actionRow = { btnStart, btnApply, btnBalance, btnSplit };
            for (int i = 0; i < actionRow.Length; i++)
                actionRow[i].SetBounds(rowX[i], btnY, rowW[i], Dpi.S(28));

            int bodyTop = btnY + Dpi.S(28) + Dpi.S(10);
            int bodyH = Math.Max(Dpi.S(120), h - bodyTop - Padding.Bottom);
            int bodyW = Math.Max(0, w - 2 * grip);
            int seamH = SeamBar.DesignHeight;
            // 批166: 分隔条上下各留一段空白 (设计px), 不贴住两块壳 —— 缝条读作"缝",
            // 上下留白与面板底色连成一体, 看着更松弛, 也和主窗口缝带两侧的留白一致。
            int seamGap = Dpi.S(SeamGapDesign);
            int seamZone = seamH + 2 * seamGap;
            // 批174: 上版默认高度固定 140 设计px —— **没拖过分隔条之前**缩放窗口也不再按
            // 2:5 比例把增量分给表格 (用户: "未拖动分隔条前窗口缩放上下面板还是比例缩放,
            // 而不是只缩放下面板")。窗口增减的高度全部由日志面板吸收, 与拖过之后的行为一致。
            int listH = Dpi.S(140);
            // 批167: 拖过分隔条就用用户当前那一步确定的像素高度 —— 缩放窗口时上版不动。
            if (listHeight >= 0)
                listH = listHeight;
            // 夹取: 表格至少 90 设计px, 日志至少 70 (再少就只看得见一两行), 中间扣掉分隔条与留白。
            listH = Math.Max(Dpi.S(90), Math.Min(listH, bodyH - seamZone - Dpi.S(70)));
            int logH = Math.Max(Dpi.S(24), bodyH - seamZone - listH);
            int oldSeamTop = seamBar.Top;
            listShell.SetBounds(grip, bodyTop, bodyW, listH);
            seamBar.SetBounds(grip, listShell.Bottom + seamGap, bodyW, seamH);
            logShell.SetBounds(grip, seamBar.Bottom + seamGap, bodyW, logH);
            // 批174: 缝条挪位后, **旧位置**那一段也要失效 —— 之前只失效新位置的喇叭口弧
            // (InvalidateSeamBleed), 旧位置留在左右让边里的弧、以及缝条自身画过的细线/把手
            // 都没人擦, 拖动时就留下一道道"残影"。这里按旧/新两段的并集整条失效 (含让边),
            // 一块重画。子控件区域由各自的 SetBounds 自行重绘, 窗体的 WS_CLIPCHILDREN 会裁掉。
            if (seamBar.Top != oldSeamTop)
            {
                int arcPad = (int)NoFocusSplitContainer.SeamRadiusPx + 2;
                int bandTop = Math.Min(oldSeamTop, seamBar.Top) - arcPad;
                int bandBottom = Math.Max(oldSeamTop, seamBar.Top) + seamH + arcPad;
                Invalidate(new Rectangle(0, bandTop, ClientSize.Width, bandBottom - bandTop));
                // 批174: 两块壳每步都在改高度, 里面的 ListView / RichTextBox 是新露一行就要补
                // 一行的原生控件 —— 只靠父窗体失效不够, 新露出来的那几行/壳的圆角常留着上一帧
                // 的像素 (用户看到的"边缘圆角残影")。拖动时连子控件一起标脏, 这一帧整块重画。
                // 只在缝条真的挪了才做: 单纯改窗口大小时两块壳自己会因 ResizeRedraw 重画。
                listShell.Invalidate(true);
                logShell.Invalidate(true);
            }
            // 分隔条挪动后, 让边里的喇叭口弧要跟着重画 (缩放已触发整窗重画, 这里兜底其余路径)
            InvalidateSeamBleed();

            LayoutTitleBar();
        }

        /// <summary>批165: 失效左右让边里那两段喇叭口弧 (窗体 OnPaint 负责重画)。</summary>
        void InvalidateSeamBleed()
        {
            if (seamBar == null || Padding.Left <= 0) return;
            int pad = (int)NoFocusSplitContainer.SeamRadiusPx + 2;
            Invalidate(new Rectangle(0, seamBar.Top - pad, Padding.Left, seamBar.Height + pad * 2));
            Invalidate(new Rectangle(ClientSize.Width - Padding.Left, seamBar.Top - pad,
                Padding.Left, seamBar.Height + pad * 2));
        }

        /// <summary>标题栏右端的窗口键 [—][×]: 各与主窗口窗口键同宽 (46 设计px), 高 = 标题栏高。</summary>
        void LayoutTitleBar()
        {
            if (titleClose == null) return;
            int bw = Dpi.S(46);
            // 批236: 从右往左 [×][—] —— 关闭键贴右缘, 最小化紧挨其左。
            titleClose.SetBounds(ClientSize.Width - bw, 0, bw, Padding.Top);
            if (titleMin != null) titleMin.SetBounds(ClientSize.Width - bw * 2, 0, bw, Padding.Top);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int h = Padding.Top;
            if (h <= 0) return;
            // 与主窗口 PaintCaption 同一支底色: 标题栏与内容区融为一体, 不画分隔线。
            using (var b = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(b, 0, 0, ClientSize.Width, h);

            // 批118: 标题栏不画应用图标, 标题文字直接从左留白起
            // 批236: 标题让开最左的窗口键 —— 有最小化键时以它为准, 否则回退到关闭键。
            int x = Dpi.S(12);
            Control leftKey = titleMin ?? (Control)titleClose;
            int limit = leftKey != null ? leftKey.Left - Dpi.S(8) : ClientSize.Width - Dpi.S(8);
            TextRenderer.DrawText(e.Graphics, Text, Font,
                new Rectangle(x, 0, Math.Max(0, limit - x), h), Color.FromArgb(32, 32, 32),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // 批165: 让边里的喇叭口弧 (画在标题栏之下、左右让边之上)
            PaintSeamBleed(e.Graphics);
        }

        /// <summary>
        /// 批165: 分隔条滑带补进左右让边 (主窗口 <c>PaintSplitterBleed</c> 同款) —— 缝带是
        /// 上下两块圆角面板之间的**缝**, 两端沿窗口边缘外扩成喇叭口 (弧线就是上下面板朝缝
        /// 那侧的圆角轮廓, 半径与主窗口同一支 <see cref="NoFocusSplitContainer.SeamRadiusPx"/>)。
        /// <para>SeamBar 界内只画得到中段直边与喇叭口靠内的一截, 落在让边里的部分在这里用
        /// **同一条** <see cref="NoFocusSplitContainer.BuildSeamPath"/> 路径补齐 —— 两边同一套
        /// 数学, 接缝落在像素边界上, 整条缝从窗口左缘连续通到右缘。</para>
        /// </summary>
        void PaintSeamBleed(Graphics g)
        {
            if (seamBar == null || !seamBar.Visible || Padding.Left <= 0) return;
            int gw = Padding.Left;
            int sy = seamBar.Top, sh = seamBar.Height;
            int linePad = (sh - 2) / 2;
            float r = NoFocusSplitContainer.SeamRadiusPx;
            int pad = (int)r + 2;
            using (var light = new SolidBrush(BackColor))
            {
                g.FillRectangle(light, 0, sy - pad, gw, sh + pad * 2);                            // 左让边浅底
                g.FillRectangle(light, ClientSize.Width - gw, sy - pad, gw, sh + pad * 2);        // 右让边浅底
            }
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            using (var clip = new Region(new Rectangle(0, sy - pad, gw, sh + pad * 2)))
            {
                clip.Union(new Rectangle(ClientSize.Width - gw, sy - pad, gw, sh + pad * 2));
                System.Drawing.Region oldClip = g.Clip;
                g.Clip = clip;
                using (var path = NoFocusSplitContainer.BuildSeamPath(
                    0f, ClientSize.Width - 1, sy + linePad, sy + sh - linePad, r))
                using (var line = new SolidBrush(NoFocusSplitContainer.SeamLine))
                    g.FillPath(line, path);
                g.Clip = oldClip;
                oldClip.Dispose();
            }
        }

        /// <summary>Win11 圆角 + 边框色, 与主窗口完全一致 (批105)。</summary>
        void ApplyWindowFrame()
        {
            if (!IsHandleCreated) return;
            try
            {
                int round = 2;   // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
                int line = unchecked((int)0x00D8D0CB);
                DwmSetWindowAttribute(Handle, 34, ref line, sizeof(int));
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        const int WS_THICKFRAME = 0x00040000;
        const int WS_SYSMENU = 0x00080000;
        const int WM_NCCALCSIZE = 0x0083;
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
                // 与主窗口同一手法: 保留 THICKFRAME 让 DWM 给圆角/边框几何, 但客户区盖满整窗,
                // 那条框由 DWM 按指定颜色画, 系统标题栏一律不画 (下面拦 NC 消息)。
                cp.Style |= WS_THICKFRAME | WS_SYSMENU;
                // 批134: 创建时开合成双缓冲 —— 子控件逐帧实时绘制, 但整窗合成一帧再上屏。
                // 运行时 SetWindowLong 置位不会让 DWM 重建合成管线 (批131 的教训)。
                cp.ExStyle |= ResizeFlickerGuard.WS_EX_COMPOSITED;
                return cp;
            }
        }

        // 批131: 缩放防闪合成开关的诊断计数 (探针读)。
        internal int resizeGuardBegins, resizeGuardEnds;
        internal bool resizeEndAfter, resizeBeginAfter;
        internal int resizeDepth;   // 批132: ENTER/EXIT 配对深度 (EXIT 后可能紧接新一轮 ENTER)
        internal bool ResizeComposited { get { return IsHandleCreated && ResizeFlickerGuard.IsComposited(Handle); } }

        // 批157: 显隐/激活回来时合成位常开会漏画一块父窗背景 (主窗同款问题)。
        // 排在 Show 的消息之后补一帧整窗, 不做逐帧缩放干预。
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible || !IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (!IsDisposed && IsHandleCreated) ResizeFlickerGuard.ForceFullRepaint(Handle);
                }));
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            // 批224: 缩放变化/跨屏后按新 DPI 增量缩放并重排 (与 Load 同一套动作)。
            if (Dpi.HandleDpiChanged(this, ref m, () =>
            {
                Padding = new Padding(Dpi.S(6), Padding.Top, Dpi.S(6), Dpi.S(6));
                LayoutBody();
                initializing = false;
                colsUser = false;
                LayoutListCols();
                ApplyWindowFrame();
                CenterOverParent();
            })) return;

            // 批131/134: 整窗合成双缓冲在创建时常开, 缩放期间内容仍逐帧实时重绘。
            if (m.Msg == 0x0231 /* WM_ENTERSIZEMOVE */)
            {
                resizeDepth++;
                ResizeFlickerGuard.Begin(Handle);
                resizeGuardBegins++;
                resizeBeginAfter = ResizeFlickerGuard.IsComposited(Handle);
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == 0x0232 /* WM_EXITSIZEMOVE */)
            {
                resizeGuardEnds++;
                // 先让 WinForms 自己处理 EXIT, 再排收尾重刷 (批131 的次序教训)。
                base.WndProc(ref m);
                if (resizeDepth > 0) resizeDepth--;
                // 批132/134: 收尾重刷排队到本轮 WM_SIZE 派发的布局回调之后 (Recalc/
                // FitCardWidths/FireSettled 都是 BeginInvoke)。合成位常开, 不再撤销,
                // 也不冻结子控件 —— 松手后仍是逐帧实时渲染, 只补一次整窗重画。
                if (IsHandleCreated) BeginInvoke((Action)(() =>
                {
                    try
                    {
                        if (IsDisposed || resizeDepth > 0) return;
                        ResizeFlickerGuard.End(Handle);
                        Invalidate(true);
                        resizeEndAfter = ResizeFlickerGuard.IsComposited(Handle);
                    }
                    catch { }
                }));
                return;
            }
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                m.Result = IntPtr.Zero;
                return;
            }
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
            base.WndProc(ref m);
            // 自绘标题栏: 边缘 → 缩放热区, 标题空白 → 可拖动 (批128 起与主窗口同款)。
            if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT)
            {
                var cursor = new Point((short)(m.LParam.ToInt64() & 0xFFFF),
                                       (short)((m.LParam.ToInt64() >> 16) & 0xFFFF));
                m.Result = (IntPtr)HitTestBody(PointToClient(cursor));
            }
        }

        /// <summary>窗口左上角起算的点 → 命中码; 边缘是缩放热区, 标题栏空白可拖动。</summary>
        int HitTestBody(Point p)
        {
            int w = ClientSize.Width, h = ClientSize.Height;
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

            if (p.Y >= 0 && p.Y < Padding.Top)
            {
                // 窗口键是子控件, 命中它们要交还 HTCLIENT 才按得动 (批236: 最小化键同理)
                if (titleClose != null && titleClose.Visible && titleClose.Bounds.Contains(p))
                    return HTCLIENT;
                if (titleMin != null && titleMin.Visible && titleMin.Bounds.Contains(p))
                    return HTCLIENT;
                return HTCAPTION;
            }
            return HTCLIENT;
        }

        /// <summary>日志右键菜单 (批119): 与主窗口日志同一套 (复制 / 全选)。</summary>
        ContextMenuStrip BuildLogMenu()
        {
            var cms = new ContextMenuStrip();
            cms.Items.Add("复制", null, (s, e) => txtLog.Copy());
            cms.Items.Add(new ToolStripSeparator());
            cms.Items.Add("全选", null, (s, e) => txtLog.SelectAll());
            return cms;
        }

        bool initializing = true; // 批128: Dpi.ScaleForm 重设列宽期间屏蔽 Changed, 别误记成用户拖动
        bool colsUser;          // 批124: 用户拖过分隔条 → 自动对齐让位, 系统级事件才回到自动
        bool colsAdjusting;     // LayoutListCols 自己设宽也触发 ColumnWidthChanged, 别误记成用户拖动
        bool colsBalancing;     // 批126: 钳位设宽是嵌套触发, 别再进来递归/误记
        bool colsBalanceQueued; // 批126: 补差已排队 (每像素拖动只排一次, 最新差值覆盖)
        /// <summary>批233: 列表列数 (输出设备 / 当前延迟 / 实测 / 建议 / 音量 / 状态)。
        /// 原本 5 这个字面量散落在补差与列宽分配里 8 处, 加一列时逐处改容易漏 —— 统一提到这里。</summary>
        const int ColCount = 6;
        // 批236 (用户要求): 「音量」挪到「建议」右边, 状态列成为最后一列 —— 表里读起来是
        // 「测得多少 → 建议改成多少 → 音量建议多少 → 这一路什么状态」一条线。
        // 批233 曾把音量追加在状态之后以保住 SubItems[4]=状态 这个契约; 现在契约本身改了,
        // 所以把列下标也提成常量, 免得下次再靠"第几列"的记忆改代码。
        internal const int ColDevice = 0;
        internal const int ColDelay = 1;
        internal const int ColMeasured = 2;
        internal const int ColSuggest = 3;
        internal const int ColVolume = 4;
        internal const int ColState = 5;
        readonly int[] balanceWidths = new int[ColCount];   // 批127: 排队的补差目标 (每列; -1=不变, 级联分配)

        /// <summary>
        /// 列最小宽 (批126, 用户: 拖动要有最小限制, 不要遮挡标题) —— 列头文字放得下再
        /// 加一点内衬。拖动越过这条线就 cancel (分隔条停在最小宽), 补差钳位也用它。
        /// </summary>
        int ColMinWidth(int col)
        {
            if (col < 0 || col >= lv.Columns.Count) return Dpi.S(36);
            int tw = TextRenderer.MeasureText(lv.Columns[col].Text, lv.Font).Width;
            return Math.Max(tw + Dpi.S(14), Dpi.S(36));
        }

        /// <summary>
        /// 拖动实时补差 (批126): 列总宽必须恒等于列头宽, 否则列头结尾分隔线悬在 x=总宽
        /// —— 挖洞 Region 只挖掉了列头带那一小段, 行区细线还在, 而且那个位置的原生
        /// 分隔条照样能拖 (列头子窗口的 hit-test 不吃 Region 挖洞, 实测)。根除办法是
        /// 不让空隙出现: 拖某列时差值由**弹性列**实时吸收。批127 修正弹性列的选择 ——
        /// 必须是被拖列的**右邻列**: 分隔条的位置 = 它左边各列宽之和, 只有让右邻列反向
        /// 伸缩, 分隔条才会跟着鼠标走 (批126 错用左邻/固定「输出设备」, 被拖列 +N 与
        /// 左邻 -N 在分隔条位置上相互抵消, 分隔条纹丝不动 = 用户报告的"拖动异常")。
        /// 右邻反向伸缩还保证再右边的列整体不动 (它们的左边界 = 右邻右缘, 恒定)。
        /// 最后一列没有右邻时用左邻兜底; 弹性列顶到最小宽后剩余差值溢出, 交给底部
        /// 横向滑条 (批125)。自动对齐模式 (colsUser=false) 不走这里。
        /// <para>**必须在通知处理外设宽**: 在 HDN_ITEMCHANGED 处理里改列宽, LV 的横向
        /// 量程不会重算 (实测 range 卡在旧值, 原生横条 style 位不掉, 滑条翻转乱套) ——
        /// 所以这里只把目标算好排队, BeginInvoke 出栈到消息队列再真正落宽度。</para>
        /// </summary>
        /// <summary>级联补差: 让列 i 吸收差值 d (负=收缩), 钳到最小宽, 返回没吸收完的余量。</summary>
        int GiveToCol(int i, int d)
        {
            int cur = lv.Columns[i].Width;
            int nw = Math.Max(ColMinWidth(i), cur + d);
            balanceWidths[i] = nw;
            return d - (nw - cur);            // 收缩不够的部分继续传给下一列
        }

        void BalanceCols(int changedIdx, int changedNewWidth)
        {
            if (lv.Columns.Count < ColCount) return;
            // 目标宽 = 视口宽 (原生竖条在时再让一条)。**不能用 HeaderWidthPx**: 横滚激活时
            // LV 把列头子窗口拉宽到与列总宽一致 (跟内容一起滚), 读回来的不再是视口宽,
            // 补差会算出天差值 (实测 dev 多加 +400)。
            int W = lv.ClientSize.Width;
            if (lv.VBarVisible) W -= SystemInformation.VerticalScrollBarWidth;
            if (W <= 0) return;
            int total = 0;
            for (int i = 0; i < ColCount; i++)
                total += (i == changedIdx ? changedNewWidth : lv.Columns[i].Width);
            int delta = W - total;            // >0 = 有空隙要填, <0 = 超宽要收
            if (delta == 0) return;
            // 批127 级联分配: 从被拖列的**右邻**开始向右找有空间的列吸收差值 —— 右邻
            // 顶到最小宽后继续吃下一列 (用户选择"级联吃后面列"), 全部顶到最小才溢出。
            // 末列没有右邻, 改为向左级联。分隔条位置只依赖被拖列左缘, 故右侧列怎么分配
            // 都不影响分隔条跟鼠标走。
            for (int i = 0; i < balanceWidths.Length; i++) balanceWidths[i] = -1;
            int remain = delta;
            if (changedIdx < ColCount - 1)
            {
                for (int i = changedIdx + 1; i < ColCount && remain != 0; i++)
                    remain = GiveToCol(i, remain);
            }
            else
            {
                for (int i = ColCount - 2; i >= 0 && remain != 0; i--)
                    remain = GiveToCol(i, remain);
            }
            if (colsBalanceQueued) return;    // 已有排队在先, 只更新目标 (最新差值覆盖)
            colsBalanceQueued = true;
            BeginInvoke((Action)(() =>
            {
                colsBalanceQueued = false;
                if (IsDisposed) return;
                colsAdjusting = true;         // 自己落宽度: 不当作用户拖动, 也不再触发补差
                try
                {
                    for (int i = 0; i < balanceWidths.Length && i < lv.Columns.Count; i++)
                        if (balanceWidths[i] >= 0) lv.Columns[i].Width = balanceWidths[i];
                }
                catch (ObjectDisposedException) { }
                finally { colsAdjusting = false; }
            }));
        }

        /// <summary>
        /// 列宽分配 (批120; 批123 目标宽换权威): 数值列按 DPI 设物理宽 (ListView 列宽不随
        /// ScaleForm 缩放), 「输出设备」列吃掉剩余全部宽度。
        /// <para>批123: 目标宽从 ClientSize.Width 换成 <see cref="ScrollListView.HeaderWidthPx"/>
        /// —— LV 有原生竖条留位时内部布局宽比 client 窄一条条宽, 列总宽必须对齐它:
        /// 对齐 client 反而多出一条竖条宽 → LV 以为要横滚 (行动了列头不动, 错位);
        /// 对齐列头则列/列头/行三方恒等, 横滚与悬空分隔线都失去存在理由。列头量不到时
        /// (句柄未建) 退回 ClientSize.Width。</para>
        /// <para>批124: 用户拖过分隔条 (colsUser) 就不再自动重排 —— 拖动是保留的功能,
        /// 手动列宽被尊重; 窗口缩放/数据重填等系统级事件才回到自动分配。</para>
        /// </summary>
        void LayoutListCols()
        {
            if (colsUser) return;
            if (lv.Columns.Count < ColCount || lv.ClientSize.Width <= 0) return;
            // 批130: 用 LV 内部布局宽 (client - 竖条) 做权威 —— 不能用 HeaderWidthPx: 横滚
            // 激活后列头跟着内容滚, 它返回的是列总宽, 窗口再放大时列宽会卡在极限放不回来。
            int target = lv.ClientSize.Width;
            if (lv.VBarVisible) target -= SystemInformation.VerticalScrollBarWidth;
            if (target <= 0) return;

            // 期望宽: 输出设备吃剩余, 数值列 84/84/84, 音量 108, 状态 120。
            int[] pref = { 0, Dpi.S(84), Dpi.S(84), Dpi.S(84), Dpi.S(108), Dpi.S(120) };
            int[] minW = new int[ColCount];
            for (int i = 0; i < ColCount; i++) minW[i] = ColMinWidth(i);
            minW[0] = Math.Max(minW[0], Dpi.S(80));   // 输出设备保留原来的最小宽
            // 批233: 固定列总宽按列数循环累加 —— 原来写死 pref[1..4], 加一列后这里少算 108px,
            // 「输出设备」会把那 108px 吃进自己, 新列被压成 0 宽。
            int fixedW = 0;
            for (int i = 1; i < ColCount; i++) fixedW += pref[i];
            pref[0] = Math.Max(minW[0], target - fixedW);

            int sumPref = 0, sumMin = 0;
            for (int i = 0; i < ColCount; i++) { sumPref += pref[i]; sumMin += minW[i]; }
            int[] w = new int[ColCount];

            if (target >= sumPref)
            {
                // 窗口够宽: 输出设备吃全部剩余, 其余按基准。
                w[0] = target - fixedW;
                for (int i = 1; i < ColCount; i++) w[i] = pref[i];
            }
            else if (target <= sumMin)
            {
                // 批130: 连最小宽都放不下 —— 所有列压到极限 (分隔条推到底), 列总宽 > 视口
                // 才交给横向滚动条。即"先缩分隔条到极限, 再用横滚"。
                for (int i = 0; i < ColCount; i++) w[i] = minW[i];
            }
            else
            {
                // 窗口变窄但还没到极限: 按各列可压空间等比例分摊压缩量, 钳到最小宽;
                // 一轮里压到极限的列退出, 剩余的压缩量下一轮分给别的列。
                for (int i = 0; i < ColCount; i++) w[i] = pref[i];
                int remain = sumPref - target;
                for (int pass = 0; pass < ColCount && remain > 0; pass++)
                {
                    int pool = 0;
                    for (int i = 0; i < ColCount; i++) if (w[i] > minW[i]) pool += w[i] - minW[i];
                    if (pool <= 0) break;
                    int eaten = 0;
                    for (int i = 0; i < ColCount; i++)
                    {
                        if (w[i] <= minW[i]) continue;
                        int share = (int)Math.Round((double)(w[i] - minW[i]) * remain / pool);
                        if (share < 0) share = 0;
                        if (share > w[i] - minW[i]) share = w[i] - minW[i];
                        w[i] -= share;
                        eaten += share;
                    }
                    remain -= eaten;
                    if (eaten == 0) break;
                }
                // 批233: 每列按四舍五入分摊, 残差会留下一两个像素 —— 6 列时实测多出 5px,
                // 列总宽仍超视口, 原生横向滚动条于是"本该没有却出现"(HFLIP 探针抓到的正是它)。
                // 把残差再从"可压空间最大的列"身上一点点扣掉, 保证列总宽精确等于视口。
                for (int guard = 0; guard < ColCount * 4 && remain > 0; guard++)
                {
                    int pick = -1;
                    for (int i = 0; i < ColCount; i++)
                        if (w[i] > minW[i] && (pick < 0 || w[i] - minW[i] > w[pick] - minW[pick])) pick = i;
                    if (pick < 0) break;
                    w[pick]--;
                    remain--;
                }
            }
            colsAdjusting = true;
            try
            {
                for (int i = 0; i < ColCount; i++) lv.Columns[i].Width = w[i];
            }
            finally { colsAdjusting = false; }
        }

        protected override void Dispose(bool disposing)
        {
            // 批118: 标题栏不再画应用图标, 没有需要释放的 titleBarIcon 了。
            // 批235: 没走 OnFormClosing 就直接释放的路径 (探针的 using / 异常) 也要还原端点音量,
            // 否则"测量用的那个音量"会留在设备上。
            if (disposing) ExitVolumeContext();
            base.Dispose(disposing);
        }

        /// <summary>
        /// 批130: 原 lblTip 的说明文字移到日志, 打开窗口即作为第一段显示。
        /// 日志里所有段落都不带前置空格 (用户要求)。
        /// </summary>
        void AppendIntro()
        {
            Append("把麦克风放在你实际听音的位置（两只音箱中间）。程序会逐路播放 120ms 测试音" +
                "（每路预热 " + MicLatencyProbe.WarmupSegments + " 秒后测 " + Takes + " 次，另有 " +
                MicLatencyProbe.ReserveSegments + " 段备用），测出每一路「声音到达耳朵」的时间差，再把差值补到较快的那一路。" +
                "缓冲按当前「延迟」档位测量；测试音会叠在正在播放的音乐上，不必停音乐，" +
                "但音乐太响时会测不准（程序会直接报错，不会给一个错的值）。" +
                "若某一路刚被唤醒、读数还在收敛，程序会直接判「预热不足」并要求重测，不会把假读数算进去。", false);
            Append("按钮各管一件事：「开始校准」逐路直接向目标设备放测试音（就是上面说的校准），" +
                "测完给出建议值，点「应用延迟建议」写入；「平衡音量」把各路响度调到一致；" +
                "「测分流总延迟」按下去就直接测 —— 把测试音送回环源、走真实分流链路，" +
                "所有路一起发声一次测完，只报整条链路的到达总延迟（纯测量，不生成建议值、" +
                "不改任何设置，也不会临时静音任何一路）。「测分流总延迟」需要分流正在运行，否则按下会提示。", false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            cancel = true;       // 测量线程是后台线程, 让它自己发现取消并退出
            // 测量中直接销毁窗口会把还在响的播放流丢在半空: 转成"停止", 线程收尾后自己关。
            // 批167: 停止会把 measuring 立刻清掉, 但采集线程可能还在收尾 —— 用线程存活
            // 一起判断, 否则"点了停止马上关窗"会正好撞上播放流还没释放。
            // 只拦用户关闭 (Alt+F4 / 关闭按钮); 系统关机等其它原因照常放行, 免得拖住系统。
            bool busy = measuring || (worker != null && worker.IsAlive);
            if (busy && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None))
            {
                closeAfterStop = true;
                e.Cancel = true;
                if (measuring) StopMeasure();
                // 兜底: 线程已经退出 (或下一轮消息循环里退出) 时由这里关窗; 与线程 finally
                // 里的关闭共用 closeAfterStop 标志, 只会关一次。
                BeginInvoke((Action)(() =>
                {
                    if (!closeAfterStop || IsDisposed) return;
                    if (worker != null && worker.IsAlive) return;
                    closeAfterStop = false;
                    Close();
                }));
                return;
            }
            // 批235 (审查 L2-1): 关窗兜底还原端点音量 —— 测量中关窗走的是"先停后关",
            // 由线程 finally 还原; 这里覆盖"本轮早已结束但还原动作没跑掉"的边角情况。
            ExitVolumeContext();
            base.OnFormClosing(e);
        }

        // ==================== 数据填充 ====================

        /// <summary>
        /// 批165: 「刷新」= 重扫麦克风 **连带表格一起刷新**。测量中按钮本来就禁用,
        /// 这里再守一道, 免得外部直接调 RescanAll 时把测量中的表格清空。
        /// </summary>
        void ClearMultiPointHistory()
        {
            multiPointRounds.Clear();
            multiPointCount = 0;
            multiPointMaxSpreadDb = 0;
        }

        void OnMultiPointToggled()
        {
            ClearMultiPointHistory();
            if (chkMultiPoint.Checked)
                Append("[多点平均] 已开启多点响度平均：请在主听音位及左右偏移 20~40cm 的 2~3 个位置连续点「开始校准」，系统将自动剥离摆位距离差并聚合降驻波。");
            else
                Append("[多点平均] 已切回单点校准并清空已累积测点。");
        }

        void RescanAll()
        {
            ReloadMics();
            if (measuring) return;
            ClearMultiPointHistory();
            ReloadLanes();
        }

        /// <summary>重取输出设备快照并重建表格; 已测出的读数按设备 ID 保留, 不因刷新丢掉。</summary>
        void ReloadLanes()
        {
            if (rescanLanes != null)
            {
                IList<CalibLane> fresh = null;
                try { fresh = rescanLanes(); } catch { }
                if (fresh != null && fresh.Count > 0 && !lanes.IsReadOnly)
                {
                    CarryMeasurements(fresh, lanes);
                    lanes.Clear();
                    for (int i = 0; i < fresh.Count; i++) lanes.Add(fresh[i]);
                }
            }
            // 批244 (审查 C5): 刷新后卡片当前音量/静音状态可能已变更，重置 volumeApplied 并基于保留的
            // 响度实测重算建议，避免「保留延迟却丢掉音量建议」或旧 volumeApplied 锁死按钮。
            volumeApplied = false;
            volumeSkipNote = null;
            volumeTargetDb = double.NaN;
            if (!measuredThroughSplitter)
            {
                bool anyMeasuredDb = false;
                for (int i = 0; i < lanes.Count; i++)
                {
                    if (!double.IsNaN(lanes[i].MeasuredDb)) { anyMeasuredDb = true; break; }
                }
                if (anyMeasuredDb) ComputeVolumeSuggestions();
            }
            FillLanes();                 // 行集/列宽/滑条全部按新快照重算
            // 恢复本轮已测读数: 直连轮次逐路写回; 合测轮次各路「合测不分路」+ 表尾链行。
            if (measuredThroughSplitter) MarkAggregateRows();
            else for (int i = 0; i < lanes.Count; i++) UpdateRow(i);
            RefreshState();
        }

        /// <summary>
        /// 按设备 ID 把旧快照的测量结果搬到新快照 —— 刷新只更新「当前延迟/当前音量/静音/设备列表」,
        /// 不动已经测出来的延迟与响度实测。抽成静态方法供自检/探针直测。
        /// </summary>
        internal static void CarryMeasurements(IList<CalibLane> fresh, IList<CalibLane> old)
        {
            if (fresh == null || old == null) return;
            for (int i = 0; i < fresh.Count; i++)
            {
                CalibLane f = fresh[i];
                for (int j = 0; j < old.Count; j++)
                {
                    CalibLane o = old[j];
                    if (f.DeviceId != o.DeviceId) continue;
                    f.MeasuredMs = o.MeasuredMs;
                    f.Confidence = o.Confidence;
                    f.SpreadMs = o.SpreadMs;
                    f.SuggestedTenthMs = o.SuggestedTenthMs;
                    f.HasSuggestion = o.HasSuggestion;
                    f.QualityNote = o.QualityNote;
                    f.Converged = o.Converged;
                    f.DispersionNote = o.DispersionNote;
                    // 批244 (审查 C5): 保留响度实测事实，供 ReloadLanes 按新音量/静音快照重算音量建议。
                    f.MeasuredDb = o.MeasuredDb;
                    f.SpreadDb = o.SpreadDb;
                    f.Clipped = o.Clipped;
                    f.BandLevelDb = o.BandLevelDb;
                    f.Samples.Clear();
                    for (int k = 0; k < o.Samples.Count; k++) f.Samples.Add(o.Samples[k]);
                    break;
                }
            }
        }

        void ReloadMics()
        {
            // 批165: 刷新按钮要"连带下拉框一起刷新" —— 重扫设备后按设备 ID 找回原来的选择,
            // 找不到才退回第一项。否则每点一次刷新, 已选麦克风就被重置成列表第一项,
            // 看起来像"下拉框没跟着刷新/被清了"。
            string keepId = null;
            int sel = cmbMic.SelectedIndex;
            if (sel >= 0 && sel < mics.Count) keepId = mics[sel].Id;

            mics = MicLatencyProbe.ListDevices();
            cmbMic.BeginUpdate();
            try
            {
                cmbMic.Items.Clear();
                for (int i = 0; i < mics.Count; i++) cmbMic.Items.Add(mics[i].Name);
            }
            finally { cmbMic.EndUpdate(); }

            if (mics.Count == 0)
            {
                lblState.Text = "没有找到可用的麦克风/录音设备 —— 请插上麦克风并确认系统「隐私 › 麦克风」已允许桌面应用访问。";
                btnStart.Enabled = false;
                return;
            }
            int next = FindMicIndex(mics, keepId);
            cmbMic.SelectedIndex = next;
            cmbMic.Refresh();   // 自绘控件: 让新列表的文字/箭头当场重画, 不等下一帧
            RefreshState();
        }

        /// <summary>
        /// 批165: 刷新后该选第几项 —— 按设备 ID 找回原来的选择, 找不到退回第一项。
        /// <para>抽成静态方法是为了能在自检/探针里直接验证 (真实刷新要枚举设备, 不可控)。</para>
        /// </summary>
        internal static int FindMicIndex(IList<MicDeviceInfo> list, string keepId)
        {
            if (list == null || list.Count == 0) return -1;
            if (!string.IsNullOrEmpty(keepId))
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Id == keepId) return i;
            return 0;
        }

        /// <summary>批165: 合测轮次在表格末尾追加的那一行 —— 输出设备列写这个名字。</summary>
        internal const string ChainRowName = "分流总延迟";

        void FillLanes()
        {
            lv.BeginUpdate();
            try
            {
                lv.Items.Clear();
                chainRow = -1;
                for (int i = 0; i < lanes.Count; i++)
                {
                    CalibLane l = lanes[i];
                    var it = new ListViewItem(l.Display);
                    it.SubItems.Add(Model.DelayUnits.Format(l.CurrentDelayTenthMs) + " ms");
                    it.SubItems.Add("-");
                    it.SubItems.Add("-");
                    // 批233: 音量列。合测模式所有路一起发声, 分不出单路 → 不给音量建议。
                    // 批236: 它在状态列之前 (SubItems 顺序必须与列头顺序一致)。
                    it.SubItems.Add(measuredThroughSplitter ? "合测不分路" : "-");
                    // 批165: 合测轮次各路不单独出声, 状态直接写明 (原来统一"见日志(合计)")。
                    it.SubItems.Add(measuredThroughSplitter ? "合测不分路" : "待测");
                    lv.Items.Add(it);
                }
                // 批165: 合测轮次在表尾加一行「分流总延迟」—— 链路总延迟落到表格的「实测」列,
                // 不用再从日志里找。
                if (measuredThroughSplitter)
                {
                    var it = new ListViewItem(ChainRowName);
                    it.SubItems.Add("-");
                    it.SubItems.Add("-");
                    it.SubItems.Add("-");
                    it.SubItems.Add("-");        // 批233/236: 音量列
                    it.SubItems.Add("待测");
                    lv.Items.Add(it);
                    chainRow = lv.Items.Count - 1;
                }
            }
            finally { lv.EndUpdate(); }
            // 行数变化会改滚动量程: 重摆窗口并重画自绘滑条 (放得下时不画 —— 批121)。
            // 数据换了一轮, 手动列宽多半不再适配新内容: 回到自动分配 (批124)。
            colsUser = false;
            LayoutListCols();
            if (listShell != null) listShell.SyncBar();
        }

        void UpdateRow(int i)
        {
            if (i < 0 || i >= lv.Items.Count || i >= lanes.Count) return;
            CalibLane l = lanes[i];
            ListViewItem it = lv.Items[i];
            it.SubItems[ColDelay].Text = Model.DelayUnits.Format(l.CurrentDelayTenthMs) + " ms";
            it.SubItems[ColMeasured].Text = double.IsNaN(l.MeasuredMs) ? "-" : l.MeasuredMs.ToString("0.0") + " ms";
            it.SubItems[ColSuggest].Text = l.HasSuggestion ? (Model.DelayUnits.Format(l.SuggestedTenthMs) + " ms")
                : (l.QualityNote != null ? "不稳·重测" : "-");
            // 批236: 音量在状态之前。
            if (it.SubItems.Count > ColVolume) it.SubItems[ColVolume].Text = VolumeCellText(l);
            it.SubItems[ColState].Text = RowStateText(l);
        }

        /// <summary>
        /// 批233: 音量列的文字。列只有 108 设计px, 只放结论 —— 原因、残余误差、换算比例都写日志。
        /// </summary>
        string VolumeCellText(CalibLane l)
        {
            if (!l.HasVolumeSuggestion) return l.VolumeNote ?? "—";
            // 批240: 失败要如实显示 —— 旧实现写完无条件显示"已写入"。
            if (l.VolumeWriteFailed) return "写入失败";
            if (l.VolumeApplied) return l.CurrentVolumePercent + "% 已写入";
            if (l.VolumeDeltaDb == 0) return "已平衡";
            // dB 是权威建议, 百分比只是按曲线估的 (端点由写回时的闭环实测确定)。
            return l.VolumeDeltaDb.ToString("+0.0;-0.0") + "dB ≈" + l.SuggestedVolumePercent + "%" +
                (l.VolumeNote != null ? "*" : "");
        }

        /// <summary>
        /// 批165: 状态列写**具体结论**。此前只写 "r=0.93" 或统一 "见日志（合计）",
        /// 用户要"细致一点" —— 于是把这一路当前到底什么情况直接摆在格子里:
        /// 待测 / 测量中 / 不稳(极差) / r 值 + 需调多少 / 已对齐 / 已应用。
        /// </summary>
        string RowStateText(CalibLane l)
        {
            if (applied && l.HasSuggestion) return "已应用";
            // 批166: 测过但没收到有效音 —— 和"还没测"要分开, 否则用户以为这一路漏了。
            if (l.NoSignal) return "未收到音";
            if (double.IsNaN(l.MeasuredMs)) return "待测";
            // 批211: 预热不足先说 —— 这时候读数本身是假的 (蓝牙冷启动能偏 250ms 以上),
            // 再谈极差没有意义。文案保持短: 默认 400 宽下状态列只有 80~90px。
            if (!l.Converged) return "预热不足";
            // 极差门槛 10ms: 音乐环境下本来就比纯扫频环境抖, 若放到 18ms,
            // "三段各偏一点、中位数看着正常"的情况会被当成好数据收下。
            // 文案保持短: 默认 400 宽下状态列只有 80~90px, 长句会被省略号吃掉。
            if (l.SpreadMs > MaxSuggestSpreadMs) return "不稳 " + l.SpreadMs.ToString("0") + "ms";
            if (!l.HasSuggestion) return "r=" + l.Confidence.ToString("0.00");
            int diffT = l.SuggestedTenthMs - l.CurrentDelayTenthMs;
            if (diffT == 0) return "已对齐";
            string sign = diffT > 0 ? "+" : "-";
            return "需 " + sign + Model.DelayUnits.Format(Math.Abs(diffT)) + "ms";
        }

        /// <summary>
        /// 批165: 合测轮次的行状态 —— 各路「合测不分路」(它们没有单路读数),
        /// 表尾那行写链路总延迟的置信度/极差。
        /// </summary>
        void MarkAggregateRows()
        {
            for (int i = 0; i < lv.Items.Count && i < lanes.Count; i++)
                lv.Items[i].SubItems[ColState].Text = double.IsNaN(chainMeasuredMs) ? "待测" : "合测不分路";
            UpdateChainRow(null);
        }

        /// <summary>刷新表尾「分流总延迟」那一行: 实测列 = 链路总延迟, 状态列 = 置信度/极差。</summary>
        void UpdateChainRow(string state)
        {
            if (chainRow < 0 || chainRow >= lv.Items.Count) return;
            ListViewItem it = lv.Items[chainRow];
            it.SubItems[2].Text = double.IsNaN(chainMeasuredMs) ? "-" : chainMeasuredMs.ToString("0.0") + " ms";
            it.SubItems[ColState].Text = state ?? ChainStateText();
        }

        string ChainStateText()
        {
            if (double.IsNaN(chainMeasuredMs)) return "待测";
            if (!chainConverged) return "预热不足";
            if (chainSpreadMs > MaxSuggestSpreadMs) return "不稳 " + chainSpreadMs.ToString("0") + "ms";
            return "r=" + chainConfidence.ToString("0.00");
        }

        void RefreshState()
        {
            if (measuring) { if (btnBalance != null) btnBalance.Enabled = false; return; }
            if (mics.Count == 0) { if (btnBalance != null) btnBalance.Enabled = false; return; }
            int valid = 0;
            for (int i = 0; i < lanes.Count; i++) if (!double.IsNaN(lanes[i].MeasuredMs)) valid++;
            // 批162: 测分流总延迟是纯测量 —— 只报链路实测总延迟, 不算建议值、也不让应用。
            // 批163: 用 measuredThroughSplitter 判断"这一轮测的是不是分流链路" (没有模式选择器了)。
            bool pureMeasure = measuredThroughSplitter && !double.IsNaN(chainMeasuredMs);
            if (pureMeasure)
            {
                // 合测没有单路读数, 只有一个链路总延迟 —— 状态行把它连同可信度一起写上。
                lblState.Text = "链路总延迟 " + chainMeasuredMs.ToString("0.0") + " ms｜r=" +
                    chainConfidence.ToString("0.00") + "｜极差 " + chainSpreadMs.ToString("0.0") +
                    " ms（纯测量，不生成建议值）。";
                btnApply.Enabled = false;
            }
            else if (valid == lanes.Count && lanes.Count > 0)
            {
                int changes = 0;
                for (int i = 0; i < lanes.Count; i++)
                    if (lanes[i].HasSuggestion && lanes[i].SuggestedTenthMs != lanes[i].CurrentDelayTenthMs) changes++;
                lblState.Text = applied
                    ? (hostRunning
                        ? "已写入卡片，新的延迟已生效（分流无需重启）。"
                        : "已写入卡片。点右上角 × 关闭后即可开始分流。")
                    : (changes == 0 ? "各路已对齐（测了 " + valid + " 路），无需改动。" :
                       (hostRunning
                        ? "已算出建议值，点「应用延迟建议」写入卡片（分流运行中，立即生效）。"
                        : "已算出建议值，点「应用延迟建议」写入卡片（改的是卡片上的延迟，停止状态下才会生效）。"));
                btnApply.Enabled = !applied && changes > 0;
                // 批233: 音量建议也在这句状态里点一下数量 —— 不然用户只看到延迟"无需改动",
                // 不会注意到右边还有一个待应用的音量建议。
                // 批240: 数量按 dB 建议算 (估算百分比可能恰好等于当前值), 且已写成功的路不再算待办。
                int volChanges = 0, volPending = 0;
                for (int i = 0; i < lanes.Count; i++)
                {
                    if (!lanes[i].HasVolumeSuggestion || lanes[i].VolumeDeltaDb == 0) continue;
                    volChanges++;
                    if (!lanes[i].VolumeApplied) volPending++;
                }
                if (volPending > 0)
                    lblState.Text += " 音量建议调整 " + volPending + " 路。";
                else if (volChanges > 0)
                    lblState.Text += " 音量建议已写入。";
            }
            else
            {
                // 每路 = 预热 + Takes 段测量 + 备用, 每段 1 秒, 再加开流/分析开销
                lblState.Text = "「开始校准」逐路测直连延迟并给建议值（约 " +
                    (int)Math.Ceiling(lanes.Count * (MicLatencyProbe.TotalSegments(Takes) + 0.5)) + " 秒）；" +
                    "「测分流总延迟」按一次直接测整条分流链路的总延迟（需分流运行）。";
                btnApply.Enabled = false;
            }
            btnStart.Enabled = mics.Count > 0;
            btnSplit.Enabled = true;
            // 批233: 「平衡音量」的可用性由"有没有待调的路"决定, 与延迟建议互不影响。
            RefreshBalanceButton();
        }

        void Append(string line, bool mirrorToHost = true)
        {
            if (txtLog.IsDisposed) return;
            // 批129: 每条日志之间空一行 (段间距), 缩小一半的日志框里更易读。
            // 批155: 与主窗口日志同一套语义配色 (现在基类是 RichTextBox, 支持逐行染色)。
            txtLog.AppendColored(line + Environment.NewLine + Environment.NewLine,
                LogTextBox.ColorFor(line));
            // 批165: 与主窗口日志一致 —— 有新内容就把视图带到末尾。校准日志是本地短日志,
            // 用户要看的就是"最新一条"; 控件在 EM_SCROLLCARET 时会通知壳重画滑条。
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.SelectionLength = 0;
            txtLog.ScrollToCaret();
            // 批244 (审查 L6-1): 同步落到主会话日志，关闭校准窗后仍可追溯完整测量数据与拒判原因。
            if (mirrorToHost && hostLog != null && !string.IsNullOrEmpty(line))
            {
                try { hostLog("[校准] " + line); } catch { }
            }
        }

        void Post(Action a)
        {
            if (a == null || IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(a);
                else a();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        // ==================== 测量流程 ====================

        /// <summary>「开始校准」= 原来的直连设备校准 (逐路测 + 建议值); 测量中变停止。</summary>
        void ToggleMeasure()
        {
            if (measuring) StopMeasure();
            else StartMeasure(false);
        }

        /// <summary>
        /// 「测分流总延迟」= 直接开始测分流链路的延迟 (纯测量, 只报总延迟)。
        /// 批163: 它不是模式开关, 按下去就测; 测量中变停止。
        /// </summary>
        void ToggleSplitMeasure()
        {
            if (measuring) StopMeasure();
            else StartMeasure(true);
        }

        /// <summary>
        /// 请求停止。真正的收尾 (按钮复位、状态文案) 在线程的 finally 里做 ——
        /// 这里只负责让线程**尽快**发现, 并立刻给出"正在停止"的反馈, 免得用户以为点了没反应。
        /// 批163: 暂停/停止的反馈落在**当初按下的那个按钮**上。
        /// </summary>
        void StopMeasure()
        {
            if (!measuring) return;
            cancel = true;
            // 立刻收尾 UI, 不等采集线程跑完 (它可能还卡在一段扫频里好几秒)。
            // 生成号 +1 让旧线程后面投递的所有"测量中…"变成废票, 不会再盖回来。
            runGen++;
            measuring = false;
            SetMeasuringUi(false);
            // 批235: 与失败/正常收尾共用同一份行状态逻辑 (没测到的行写"已停止")。
            FinishAbortedRows("已停止", null);
            lblState.Text = "已停止测量，未应用任何改动。";
            Append("[已停止] 校准被手动停止。");
        }

        /// <summary>只投递属于当前这一轮的 UI 回投 (批167: 快速重启时旧轮的回投必须作废)。</summary>
        void PostRun(int gen, Action a)
        {
            Post(delegate { if (gen == runGen) a(); });
        }

        /// <summary>
        /// 测量期间锁住输入: 换麦克风/刷新/应用都会和采集线程打架。
        /// 批163: 两个入口按钮各自把守自己的模式 —— 当前模式那个变「停止…」, 另一个禁用。
        /// </summary>
        void SetMeasuringUi(bool on)
        {
            bool split = measuredThroughSplitter;
            btnStart.Text = !on || split ? "开始校准" : "停止校准";
            btnStart.Enabled = on ? !split : mics.Count > 0;
            btnSplit.Text = on && split ? "停止测量" : "测分流总延迟";
            btnSplit.Enabled = on ? split : true;
            cmbMic.Enabled = !on;
            chkMultiPoint.Enabled = !on;
            btnRescan.Enabled = !on;
            if (on) btnApply.Enabled = false;
            // 批233: 测量期间不能写回音量 (会和采集线程打架, 与延迟同一条规矩)。
            if (on && btnBalance != null) btnBalance.Enabled = false;
        }

        /// <summary>
        /// 批235 (审查 L4-1): 每轮开测前把一路的测量结果清干净。
        /// <para><b>为什么要抽成静态方法</b>: 旧实现手写在这个循环里, 漏了 <c>NoSignal</c> ——
        /// 某路失败过一次之后 <c>NoSignal=true</c> 就永久留在对象上 (只有点「刷新」换掉
        /// <see cref="CalibLane"/> 实例时才丢)。于是下一轮测成功时「实测」列有值、「建议」列有值,
        /// 「状态」列却仍写「未收到音」, 而状态行按"有实测值"统计说"已算出建议值" —— 同一行自相矛盾,
        /// 用户会以为这一路没测到、反复重测。抽出来的目的就是让自检能直接钉住这件事。</para>
        /// </summary>
        internal static void ResetLaneForRun(CalibLane l)
        {
            if (l == null) return;
            l.MeasuredMs = double.NaN;
            l.HasSuggestion = false;
            l.SuggestedMs = l.CurrentDelayMs;
            l.Confidence = 0;
            l.SpreadMs = 0;
            l.QualityNote = null;
            l.Converged = true;
            l.DispersionNote = null;
            l.Samples.Clear();
            // 批233: 音量建议与延迟建议同源, 每轮一起清。
            l.MeasuredDb = double.NaN;
            l.BandLevelDb = double.NaN;
            l.SpreadDb = 0;
            l.Clipped = false;
            l.HasVolumeSuggestion = false;
            l.SuggestedVolumePercent = l.CurrentVolumePercent;
            l.VolumeDeltaDb = 0;
            l.VolumeTargetLevelDb = double.NaN;
            l.VolumeNote = null;
            l.VolumeWriteFailed = false;
            l.VolumeApplied = false;
            // 批235: 这一条就是上面说的那个漏 —— 失败标记必须随每轮复位。
            l.NoSignal = false;
        }

        /// <summary>
        /// 批235 (审查 L2-1): 进入"测量与运行同条件"的音量上下文 —— 让主窗口按卡片值把各端点
        /// 音量写一遍, 使校准读数与真实分流时的条件一致。只直连模式需要: 合测所有路一起发声,
        /// 分不出单路音量, 也就不生成音量建议。
        /// <para>批240: 进入之后**必须重读各路的端点真实电平** —— 开窗时读到的那个值是进入前的,
        /// 停止态下它根本不等于卡片值; 平衡音量的余量、容差、目标电平全都要以此刻的电平为准。</para>
        /// </summary>
        void EnterVolumeContext()
        {
            ExitVolumeContext();     // 上一轮若没收尾 (异常/换代), 先还原掉, 别把两次改动叠在一起
            if (enterVolumeContext == null) return;
            CalibVolumeContext ctx = null;
            try { ctx = enterVolumeContext(); }
            catch (Exception ex)
            {
                Append("[注意] 测量前写入端点音量失败: " + ex.Message +
                    "；本轮读数按端点当前值, 平衡建议可能偏（请先在主窗口调整音量后重测）。");
                return;
            }
            if (ctx == null) return;
            volumeContext = ctx;
            RefreshEndpointLevels(ctx);
        }

        /// <summary>
        /// 批240: 按当前上下文重读各路端点的真实电平与上限电平。
        /// 读不到的保持 NaN —— 后续一律按"未知"处理 (不许提升、百分比标为待实测), 不猜。
        /// </summary>
        void RefreshEndpointLevels(CalibVolumeContext ctx)
        {
            if (ctx == null || ctx.ReadLevel == null) return;
            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                if (!l.VolumeIsEndpoint) continue;
                double[] lv = null;
                try { lv = ctx.ReadLevel(l.DeviceId); }
                catch { lv = null; }
                if (lv == null || lv.Length < 2)
                {
                    l.VolumeCurrentDb = double.NaN;
                    l.VolumeMaxDb = 0;
                    continue;
                }
                l.VolumeCurrentDb = lv[0];
                l.VolumeMaxDb = lv[1];
            }
        }

        /// <summary>
        /// 批235: 还原测量前改过的端点音量。**幂等** —— 正常收尾、异常收尾、关窗兜底三处都会调,
        /// 重复调用不重复写设备。
        /// </summary>
        void ExitVolumeContext()
        {
            CalibVolumeContext ctx = volumeContext;
            volumeContext = null;
            if (ctx == null || ctx.Exit == null) return;
            try { ctx.Exit(); } catch { /* 还原失败不该影响收尾; 端点绑定自己会把原因写进日志 */ }
        }

        void StartMeasure(bool split)
        {
            if (measuring) StopMeasure();
            int idx = cmbMic.SelectedIndex;
            if (idx < 0 || idx >= mics.Count) { Append("[跳过] 请先选择一个麦克风。"); return; }

            // 批163/167: 模式由按下的按钮决定 (「开始校准」=直连, 「测分流总延迟」=合测)。
            // 回环源现查现用 —— 先开校准窗、后启动分流是正常用法, 打开时的快照不作数。
            string capId = split ? CaptureIdNow() : "";
            if (split && string.IsNullOrEmpty(capId))
            {
                Append("[跳过] 测分流总延迟需要分流正在运行，且要能拿到回环源。" +
                    "请先启动分流，再点此按钮（不必重开校准窗）。");
                return;
            }
            measuredThroughSplitter = split;
            chainMeasuredMs = double.NaN;
            chainConfidence = 0;
            chainSpreadMs = 0;
            chainConverged = true;
            chainDispersionNote = null;

            for (int i = 0; i < lanes.Count; i++)
            {
                // 批235 (审查 L4-1): 逐路复位统一走静态方法 —— 旧实现手写在这里, 漏了 NoSignal,
                // 一次失败后「未收到音」会永久粘住。方法体见 ResetLaneForRun。
                ResetLaneForRun(lanes[i]);
            }
            applied = false;
            volumeApplied = false;
            volumeSkipNote = null;
            polarityResult = null;
            FillLanes();

            runGen++;
            int gen = runGen;
            measuring = true;
            cancel = false;
            closeAfterStop = false;
            SetMeasuringUi(true);
            txtLog.Clear();
            lblState.Text = "正在打开麦克风…";
            // 批235 (审查 L2-1): 直连测量前把端点音量临时写成与运行期一致 —— 校准的扫频直接送进
            // 端点, 读数带的是端点真值; 按卡片值判断"这级衰减在不在读数里"会得到反向的平衡结论。
            // 放在 txtLog.Clear() 之后, 让这条说明落在本轮日志的第一行。
            if (!split) EnterVolumeContext();

            string micId = mics[idx].Id;
            string micName = mics[idx].Name;
            worker = new Thread(delegate () { Worker(micId, micName, capId, gen); });
            worker.IsBackground = true;
            worker.Name = "LatencyCalibration";
            worker.Start();
        }

        void Worker(string micId, string micName, string capId, int gen)
        {
            MicLatencyProbe probe = null;
            // 已有结果的路数: 中途停止时用它告诉用户"停在哪", 也是"这半套数据不能用"的依据。
            int measured = 0;
            // 批235 (审查 L4-2): 失败文案要跨到 finally 里用 —— 最后那段 Post 会调 RefreshState(),
            // 它把状态行重写成通用提示, 失败原因必须在这之后再盖回去。
            string failText = null;
            try
            {
                PostRun(gen, delegate { lblState.Text = "正在打开麦克风…"; Append("麦克风: " + micName); });
                probe = new MicLatencyProbe();
                probe.OutLatencyMs = outLatencyMs;
                probe.ShouldCancel = delegate { return cancel; };
                probe.Start(micId);
                // 批213: 播放采样率以真实分流为准 —— 每次开测现取 (分流可能刚启动/刚停)。
                int captureRate = CaptureRateNow();
                PostRun(gen, delegate
                {
                    Append("采集采样率 " + probe.CaptureRate + " Hz；按 " + outLatencyMs + "ms 缓冲测量 (" +
                        Takes + " 段/路, 预热 " + MicLatencyProbe.WarmupSegments + " 段, 备用 " +
                        MicLatencyProbe.ReserveSegments + " 段)。");
                    Append(captureRate > 0
                        ? "播放采样率 " + captureRate + " Hz（与真实分流输出的捕获端一致）。"
                        : "播放采样率: 未取到分流捕获端采样率，按被测端点混音格式播放（与真实分流输出可能不同）。");
                    Append("扫频 " + (MicLatencyProbe.ChirpSeconds * 1000).ToString("0") +
                        "ms, 可测上限 " + MicLatencyProbe.MaxMeasurableMs.ToString("0") + "ms；" +
                        "测试音叠在正在播放的音乐上。");
                    Append(measuredThroughSplitter
                        ? "模式: 测分流总延迟（纯测量，不生成建议值）—— 扫频送回环源, 所有路一起发声, 一次测出整条链路的总延迟; 不改动任何路的静音。"
                        : "模式: 直连设备校准 —— 扫频逐路直接送到目标输出设备。");
                });
                if (cancel) return;

                // 一份读数落到行上: 停止可能恰好落在测量返回之后, 那一整轮都丢弃 ——
                // 半路的数据会被算进建议值, 补出来的延迟是歪的。
                Action<int, LaneMeasurement> consume = delegate (int i, LaneMeasurement m)
                {
                    if (cancel) return;
                    CalibLane lane = lanes[i];
                    int row = i;
                    lane.MeasuredMs = m.LatencyMs;
                    lane.Confidence = m.Confidence;
                    lane.SpreadMs = m.SpreadMs;
                    lane.Converged = m.Converged;
                    lane.DispersionNote = m.DispersionNote;
                    lane.Samples.Clear();
                    lane.Samples.AddRange(m.Samples);
                    // 批233: 响度读数 (与延迟同一次发声得到的, 不额外播放)。
                    lane.MeasuredDb = m.ChirpDb;
                    lane.SpreadDb = m.SpreadDb;
                    lane.Clipped = m.Clipped;
                    measured++;
                    PostRun(gen, delegate
                    {
                        UpdateRow(row);
                        string bandTag = m.LowFreqFallback && !string.IsNullOrEmpty(m.ChirpBandLabel)
                            ? " [低频回退 " + m.ChirpBandLabel + "]"
                            : "";
                        Append(string.Format("{0}: {1:0.0} ms  (r={2:0.00}, PSR {3:0.0}, 极差 {4:0.0}ms, {5} 段){6}",
                            lane.Display, m.LatencyMs, m.Confidence,
                            m.Psr, m.SpreadMs, m.Takes, bandTag));
                        Append("各段: " + JoinMs(m.Samples));
                        // 批211: 守卫丢弃了前导预热残留段时必须说清楚 —— 否则"各段"里前几段
                        // 明显偏大, 用户会以为是程序算错了。
                        if (m.DroppedWarmup > 0 && m.Converged)
                            Append("采用第 " + (m.UsedFrom + 1) + "~" + (m.UsedFrom + m.UsedCount) +
                                " 段；" + m.DispersionNote);
                        if (!m.Converged)
                            Append("[预热不足] " + lane.Display + ": " + m.DispersionNote);
                        // 批233: 响度读数一并打印 (只报相对量, 绝对值含麦克风灵敏度, 没有意义)。
                        if (!double.IsNaN(m.ChirpDb))
                        {
                            Append("响度: " + m.ChirpDb.ToString("0.0") + " dB (各段极差 " +
                                m.SpreadDb.ToString("0.0") + " dB)" + (m.Clipped ? "；扫频贴近满幅，可能削顶" : ""));
                        }
                        // 批206: 播放条件必须写进日志 —— 校准读数只有在"与真实输出同一条件"下才可直接采用。
                        if (!string.IsNullOrEmpty(m.RenderUsed)) Append("播放条件: " + m.RenderUsed);
                        if (!string.IsNullOrEmpty(m.RenderNote))
                            Append("[注意] " + m.RenderNote + " —— 本路读数与真实分流输出不在同一条件下");
                    });
                };

                if (measuredThroughSplitter)
                {
                    // 批163: 一次合测 —— 扫频送进回环源后分流会把同一段送到所有路, 麦克风听到的是
                    // 整条链路的声音。不静音任何路 (用户明确要求), 因此也分不出单路, 只报总延迟。
                    PostRun(gen, delegate
                    {
                        lblState.Text = "测分流总延迟中…（所有路一起发声，" + Takes + " 段，约 " +
                            MicLatencyProbe.TotalSegments(Takes) + " 秒）";
                        for (int i = 0; i < lv.Items.Count && i < lanes.Count; i++)
                            lv.Items[i].SubItems[ColState].Text = "测量中…";
                        UpdateChainRow("测量中…");
                    });
                    // 批206: 合测送的是回环源设备 (不是某张卡片), 没有"卡片输出声道数"可言,
                    // 所以按端点格式播放; 这里只记播放条件, 不把"未提供声道数"当成差异告警。
                    LaneMeasurement m = probe.MeasureLane(capId, Takes, 0, captureRate);
                    if (!cancel && m != null)
                    {
                        chainMeasuredMs = m.LatencyMs;
                        chainConfidence = m.Confidence;
                        chainSpreadMs = m.SpreadMs;
                        chainConverged = m.Converged;
                        chainDispersionNote = m.DispersionNote;
                        measured = 1;
                        PostRun(gen, delegate
                        {
                        Append(string.Format("分流链路总延迟: {0:0.0} ms  (r={1:0.00}, PSR {2:0.0}, 极差 {3:0.0}ms, {4} 段)",
                            m.LatencyMs, m.Confidence, m.Psr, m.SpreadMs, m.Takes));
                        Append("各段: " + JoinMs(m.Samples));
                        if (m.DroppedWarmup > 0 && m.Converged)
                            Append("采用第 " + (m.UsedFrom + 1) + "~" + (m.UsedFrom + m.UsedCount) +
                                " 段；" + m.DispersionNote);
                        if (!m.Converged)
                            Append("[预热不足] 分流链路: " + m.DispersionNote);
                        if (!string.IsNullOrEmpty(m.RenderUsed)) Append("播放条件: " + m.RenderUsed);
                        });
                    }
                    else if (!cancel)
                    {
                        // 批166: 合测没收到音 (MeasureLane 返回空) —— 不能让状态行停在"测量中…"。
                        PostRun(gen, delegate
                        {
                            Append("[未收到音] 分流链路测量没有取到有效样本，未生成任何读数。");
                            UpdateChainRow("未收到音");
                            lblState.Text = "未收到音：分流链路测量没有取到有效样本（可重试，或改用「开始校准」测直连）。";
                        });
                    }
                }
                else
                {
                    CrossoverSettings xoForSub = CrossoverNow();
                    for (int i = 0; i < lanes.Count; i++)
                    {
                        if (cancel) return;
                        CalibLane lane = lanes[i];
                        int row = i;
                        PostRun(gen, delegate
                        {
                            lblState.Text = "测量中… 第 " + (row + 1) + "/" + lanes.Count + " 路：" +
                                lane.Display + "（预热 " + MicLatencyProbe.WarmupSegments + "s + 测 " + Takes + " 次）";
                            if (row < lv.Items.Count) lv.Items[row].SubItems[ColState].Text = "测量中…";
                        });

                        try
                        {
                            LaneMeasurement m;
                            try
                            {
                                m = probe.MeasureLane(lane.DeviceId, Takes, lane.OutChannels, captureRate);
                            }
                            catch (ChirpNotDetectedException exWide)
                            {
                                // 批256 (P1-5): 仅对 SubLpf 低音路在宽带扫频未检出时自动回退 40~fc 低频扫频，
                                // 解决内置 80~120Hz 硬件低通的有源低音炮无法通过 400~4000Hz 扫频测得延迟的问题。
                                if (cancel || lane.FilterRole != ChannelFilterRole.SubLpf) throw;
                                double lowEndHz = MicLatencyProbe.ResolveLowChirpEndHz(xoForSub);
                                string bandText = ((int)Math.Round(MicLatencyProbe.LowChirpStartHz)) + "~" +
                                    ((int)Math.Round(lowEndHz)) + "Hz";
                                PostRun(gen, delegate
                                {
                                    Append(lane.Display + ": 宽带扫频未检出（" + exWide.Message +
                                        "），低音路自动回退至 " + bandText + " 低频扫频重测…");
                                    lblState.Text = "低频回退测量… 第 " + (row + 1) + "/" + lanes.Count + " 路：" +
                                        lane.Display + "（" + bandText + "）";
                                    if (row < lv.Items.Count) lv.Items[row].SubItems[ColState].Text = "低频重测…";
                                });
                                m = probe.MeasureLaneLowFreq(lane.DeviceId, Takes, lowEndHz, lane.OutChannels, captureRate);
                            }
                            consume(i, m);
                        }
                        catch (Exception ex)
                        {
                            if (cancel) return;
                            // 批166: 没收到音要给明确状态 —— 只写日志的话, 行停在"测量中…"、
                            // 状态行回到默认介绍, 用户看不出这一路到底测没测到。
                            lane.NoSignal = true;
                            PostRun(gen, delegate
                            {
                                Append(lane.Display + ": 未收到音 — " + ex.Message);
                                if (row < lv.Items.Count) lv.Items[row].SubItems[ColState].Text = "未收到音";
                                lblState.Text = "第 " + (row + 1) + "/" + lanes.Count + " 路未收到音：" +
                                    lane.Display + "（" + ex.Message + "）。继续测其余路…";
                            });
                        }
                    }
                }

                // 批162: 测分流总延迟 = 纯测量 —— 只报各路到达延迟, 不算建议值、不写任何设置。
                // 批233: 音量建议同样只在直连模式生成 (合测所有路一起发声, 分不出单路)。
                if (!measuredThroughSplitter)
                {
                    // 批244: 2.1 分频开启且存在 LFE 低音路时，追加分频段粉红噪声响度测量，
                    // 解决普通全频音箱当低音时「宽带扫频响度 ≠ 40~100Hz 实际低音量感」的系统误差。
                    CrossoverSettings xo = CrossoverNow();
                    if (xo != null && xo.Enabled && HasActiveSubLane(lanes))
                    {
                        PostRun(gen, delegate
                        {
                            Append("已开启 2.1 低音分频（" + xo.CutoffHz +
                                "Hz）：追加分频段粉红噪声响度测量，按各路实际工作频段对齐响度…");
                        });
                        for (int i = 0; i < lanes.Count; i++)
                        {
                            if (cancel) return;
                            CalibLane lane = lanes[i];
                            if (lane.Muted || lane.NoSignal || double.IsNaN(lane.MeasuredMs)) continue;
                            int row = i;
                            string roleLabel = lane.FilterRole == ChannelFilterRole.SubLpf
                                ? "低音 " + (xo.SubsonicHpf ? "40~" : "20~") + xo.CutoffHz + "Hz"
                                : "主声道 " + (xo.MainHpf ? xo.CutoffHz.ToString() : "20") + "~2000Hz";
                            PostRun(gen, delegate
                            {
                                lblState.Text = "分频段响度测量… 第 " + (row + 1) + "/" + lanes.Count + " 路：" +
                                    lane.Display + "（" + roleLabel + "）";
                            });
                            try
                            {
                                BandLoudnessResult br = probe.MeasureBandLevel(
                                    lane.DeviceId, lane.FilterRole, xo, lane.MeasuredMs,
                                    lane.OutChannels, captureRate);
                                if (cancel) return;
                                if (br != null && br.Ok)
                                {
                                    lane.BandLevelDb = br.LevelDb;
                                    if (br.Clipped) lane.Clipped = true;
                                    PostRun(gen, delegate
                                    {
                                        Append(string.Format("[分频响度] {0} ({1}): {2:0.0} dB (SNR {3:0.0} dB){4}",
                                            lane.Display, roleLabel, br.LevelDb, br.SnrDb,
                                            br.Clipped ? "；录音削顶" : ""));
                                    });
                                }
                                else
                                {
                                    string why = (br != null && !string.IsNullOrEmpty(br.Note)) ? br.Note : "未测到有效信号";
                                    PostRun(gen, delegate
                                    {
                                        Append("[分频响度] " + lane.Display + " (" + roleLabel + "): 跳过 — " + why +
                                            "（本路不参与分频平衡；其余有效路仍按分频响度平衡）");
                                    });
                                }
                            }
                            catch (OperationCanceledException) { return; }
                            catch (Exception ex)
                            {
                                if (cancel) return;
                                PostRun(gen, delegate
                                {
                                    Append("[分频响度] " + lane.Display + ": 失败 — " + ex.Message +
                                        "（本路不参与分频平衡；其余有效路仍按分频响度平衡）");
                                });
                            }
                        }
                    }

                    ComputeSuggestions();
                    ComputeVolumeSuggestions(true);

                    // 批247 (P2-5): 2.1 分频开启且延迟建议就绪时，自动同播对比 0° 与 180° 分频区叠加响度
                    if (!cancel && xo != null && xo.Enabled && HasActiveSubLane(lanes))
                    {
                        var mainList = new List<CalibLane>();
                        CalibLane subLane = null;
                        for (int i = 0; i < lanes.Count; i++)
                        {
                            CalibLane l = lanes[i];
                            if (l.Muted || l.NoSignal || double.IsNaN(l.MeasuredMs)) continue;
                            if (l.FilterRole == ChannelFilterRole.SubLpf) { if (subLane == null) subLane = l; }
                            else mainList.Add(l);
                        }
                        if (subLane != null && mainList.Count > 0)
                        {
                            PostRun(gen, delegate
                            {
                                lblState.Text = "2.1 分频区相位自动判定中（对比 0° 与 180° 低音反相）…";
                            });
                            PolarityProbeResult pr = probe.MeasureSubPolarity(mainList, subLane, xo, captureRate);
                            if (!cancel && pr != null)
                            {
                                polarityResult = pr;
                                PostRun(gen, delegate
                                {
                                    if (pr.Ok)
                                    {
                                        string verdict = pr.Conclusive
                                            ? (pr.RecommendInvert ? "建议开启「低音反相 180°」" : "建议保持「0° 正常极性」")
                                            : "两档接近（差 < " + BandLoudnessProbe.MinPolarityMarginDb.ToString("0.0") + " dB），保持当前即可";
                                        Append(string.Format("[分频相位] 0° 正常={0:0.0} dB vs 180° 反相={1:0.0} dB (差 {2:+0.0;-0.0} dB) → {3}",
                                            pr.NormalDb, pr.InvertedDb, pr.DiffDb, verdict));
                                    }
                                    else if (!string.IsNullOrEmpty(pr.Note))
                                    {
                                        Append("[分频相位] 跳过 — " + pr.Note);
                                    }
                                });
                            }
                        }
                    }
                }

                PostRun(gen, delegate
                {
                    for (int i = 0; i < lanes.Count; i++) UpdateRow(i);
                    if (measuredThroughSplitter)
                    {
                        MarkAggregateRows();
                        ReportThroughMeasurement();
                    }
                    else
                    {
                        ReportSuggestions();
                        ReportVolumeSuggestions();
                    }
                    RefreshState();
                });
            }
            catch (Exception ex)
            {
                if (cancel) return;      // 停止引起的异常不进"失败"分支, 由 finally 统一收尾
                string msg = ex == null ? "(未知错误)" : ex.Message;
                // 分流在跑时最常见的失败原因: 该系统的驱动不允许同一端点被两个共享流同时打开
                string hint = measuredThroughSplitter
                    ? " — 测分流总延迟要求分流持续运行、回环源设备不变；可改用「开始校准」测直连延迟"
                    : (hostRunning
                        ? " — 若提示「打不开输出设备/被占用」，说明该设备不允许与分流同时打开，请停止分流后重测"
                        : "");
                failText = "校准失败: " + msg;
                // 批235 (审查 L4-2): 失败也要收尾各行状态。旧实现只改状态行, 而行/「分流总延迟」行
                // 停在「测量中…」—— 按钮已复位, 用户以为还在测, 再点一次又提示"正在收尾"。
                PostRun(gen, delegate
                {
                    Append("[失败] " + msg + hint);
                    lblState.Text = failText;
                    FinishAbortedRows("待测", "测量失败");
                });
            }
            finally
            {
                try { if (probe != null) probe.Dispose(); } catch { }
                bool stopped = cancel;
                int done = measured;
                Post(delegate
                {
                    // 批235 (审查 L2-1): 先还原测量前改过的端点音量 —— 这步与"关窗/换代"判断无关,
                    // 必须无条件执行, 否则端点会停在测量用的那个值上。
                    ExitVolumeContext();
                    // 测量中点了关闭: 停稳了才真正关窗 (此时播放流已释放, 不会有残响)。
                    // 这条不受生成号约束 —— StopMeasure 已经让本轮换代, 但关窗请求仍有效。
                    if (closeAfterStop)
                    {
                        closeAfterStop = false;
                        Close();
                        return;
                    }
                    // 快速「停止→再开始」时旧线程的收尾回投已经过期, 绝不能把新的一轮复位掉。
                    if (gen != runGen) return;
                    measuring = false;
                    SetMeasuringUi(false);
                    if (stopped)
                    {
                        // 已测到的行保留 (方便判断是不是某台设备有问题), 但不出建议值:
                        // 只测了一部分就补延迟, 结果是按"残缺的基准"算的。
                        btnApply.Enabled = false;
                        lblState.Text = done == 0
                            ? "已停止校准，未测到有效数据。"
                            : (measuredThroughSplitter
                                ? "已停止校准，未应用任何改动。"
                                : "已停止校准（测到 " + done + "/" + lanes.Count + " 路），未应用任何改动。");
                        Append(done == 0
                            ? "[已停止] 校准被手动停止。"
                            : (measuredThroughSplitter
                                ? "[已停止] 校准被手动停止，该模式只报整条链路的总延迟，未测完就没有读数。"
                                : "[已停止] 校准被手动停止，已测到的结果保留在表里，但不生成建议值 —— 需要完整测完才能算差值。"));
                        // 批166: 停止后各行不能停在"测量中…" —— 已测到的按结果写状态,
                        // 没测到的写"已停止"(区别于"待测"=还没开始)。
                        // 批235: 与失败收尾共用 FinishAbortedRows, 两条路径不再各写一份。
                        FinishAbortedRows("已停止", null);
                    }
                    else if (!applied)
                    {
                        RefreshState();
                        // 批235: RefreshState 会把状态行改写成通用提示 —— 失败原因在这里盖回去。
                        if (failText != null) lblState.Text = failText;
                    }
                });
            }
        }

        /// <summary>
        /// 批235 (审查 L4-2): 测量异常/手动停止后的行状态收尾。
        /// <para>为什么必须有: 直连模式每测一路都先把该行置「测量中…」; 合测模式先把**所有**行
        /// 置「测量中…」再调 <c>MeasureLane</c>, 而那条调用没有逐行 catch —— 一旦抛异常
        /// (回环源失效/端点被独占/超量程), 外层 catch 只写日志与状态行, 各行与「分流总延迟」行
        /// 就永久停在「测量中…」。所以"停止"和"失败"两条收尾路径都走这里。</para>
        /// </summary>
        /// <param name="notMeasured">没读到值的行写什么: 停止 = "已停止", 失败 = "待测"。</param>
        /// <param name="chainState">合测轮次「分流总延迟」行的状态; null = 按已有读数自动写。</param>
        void FinishAbortedRows(string notMeasured, string chainState)
        {
            for (int i = 0; i < lanes.Count && i < lv.Items.Count; i++)
            {
                CalibLane l = lanes[i];
                lv.Items[i].SubItems[ColState].Text = double.IsNaN(l.MeasuredMs)
                    ? (l.NoSignal ? "未收到音" : notMeasured) : RowStateText(l);
            }
            if (measuredThroughSplitter) UpdateChainRow(chainState);
        }

        /// <summary>把各段读数拼成一行, 便于一眼看出是整体偏还是单段离群。</summary>
        static string JoinMs(IList<double> values)
        {
            if (values == null || values.Count == 0) return "-";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0) sb.Append(" / ");
                sb.Append(values[i].ToString("0.0"));
            }
            return sb.ToString() + " ms";
        }

        /// <summary>
        /// 单路建议值 (直连模式): reference = 各路实测最大值, 建议 = 最大值 − 本路实测
        /// (最慢路归零, 总延迟下限)。
        /// <para>批162: 「测分流总延迟」是纯测量模式, 不再有经分流的建议值公式 ——
        /// 那个公式曾把实测里已含的 DelayLine 补偿扣掉再算, 现在该模式只报实测、不写设置。</para>        /// </summary>
        internal static int SuggestedDelay(double measured, double reference)
        {
            const int MaxDelay = 2000;   // 与卡片延迟框的上限一致
            int ms = (int)Math.Round(reference - measured);
            if (ms < 0) ms = 0;          // 浮点抖动 (基准路自己)
            if (ms > MaxDelay) ms = MaxDelay;
            return ms;
        }

        /// <summary>批242: 0.1 ms 亚毫秒精度的建议延迟 (单位 0.1 ms, 范围 0..20000)。</summary>
        internal static int SuggestedDelayTenthMs(double measured, double reference)
        {
            return Model.DelayUnits.FromMsExact(reference - measured);
        }

        // ---- 批199 (审查P3-2): 建议值质量门 ----
        // 建议值的基准是"实测最慢的一路"; 若那一路读数抖 (相关低/极差大), 其余各路的
        // 建议会全部继承它的误差 —— 比不校准更歪, 而界面此前只把 r/极差显示出来不参与判定。
        /// <summary>建议值采信的最低相关系数 (测量自身的失败线是 MinScore=0.12, 这里更严)。</summary>
        internal const double MinSuggestConfidence = 0.30;
        /// <summary>
        /// 建议值采信的最大极差 (多段读数彼此差太多 = 该路测量环境不稳)。
        /// 取 10ms 与状态列批165 的"不稳"门槛一致 —— 两个门槛不同会让"状态说不稳、
        /// 建议却给了值"的自相矛盾出现在同一行里。
        /// </summary>
        internal const double MaxSuggestSpreadMs = 10.0;

        // ---- 批233: 平衡音量 ----
        /// <summary>
        /// 典型 Windows 端点音量标尺: 0 → 100% 约 65.25dB。拿不到设备自己的量程时按它换算,
        /// 并在日志里注明 —— 换算比例直接决定"−3dB 到底走几个百分点", 不能悄悄猜。
        /// </summary>
        /// <summary>
        /// 端点音量"标量 → dB"曲线的幂律系数 (<c>dB ≈ k·log10(标量)</c>)。
        /// <para>批239 实测本机 10 个渲染端点, 系数落在 32.9~34.9 (中位 ≈ 34.5), 且**与设备
        /// VolumeRange 跨度基本无关**。这里只是**估算与初值**: 真正的百分比由写回时的
        /// "写候选 → 读回真实 dB → 修正" 闭环决定, 曲线形式错了也照样收敛。</para>
        /// <para>读得到当前点时按该点拟合 (<see cref="FitEndpointCurveK"/>), 读不到才用这个默认值。</para>
        /// </summary>
        internal const double DefaultEndpointCurveK = 34.5;
        /// <summary>路间响度差超过这个值就不给建议: 多半是某路音量设得太低, 或读数不可信。</summary>
        internal const double MaxVolumeSpreadDb = 24.0;
        /// <summary>单次调整上限 (dB)。防止一条坏读数把某一路直接摁到 0%。</summary>
        internal const double MaxVolumeTrimDb = 12.0;
        /// <summary>本路各段 dB 极差门槛: 超过它说明响度读数本身不稳, 不给建议。</summary>
        internal const double MaxVolumeTakeSpreadDb = 3.0;
        /// <summary>
        /// 小于这个差就算"已平衡"的下限 (dB)。
        /// <para>批240 (审查 A2): 实际容差取 <c>max(这个值, 该路当前点 1 个百分点的真实步长)</c> ——
        /// 低音量区 1% 可达 1.5dB (10% 处), 固定 0.5dB 会让那一路每轮都来回抖; 高音量区 1% 只有
        /// 0.19dB (80% 处), 固定 0.5dB 又相当于"三步以内都不动"。</para>
        /// </summary>
        internal const double VolumeMatchToleranceDb = 0.5;

        /// <summary>
        /// 批240: 由端点当前的 (标量, 真实 dB) 拟合幂律系数 <c>k = dB / log10(标量)</c>。
        /// <para>要求标量在 (0,1) 内且 dB 为负 —— 100% 时 dB=0、log10 也为 0, 这一点拟合不出系数,
        /// 返回 false 由调用方退回经验默认值 (并在界面上标明"按经验曲线估算")。</para>
        /// <para>这个拟合只用于**估算百分比与容差**; 真正写回时走"写候选 → 读回真实 dB → 修正"的
        /// 闭环, 所以曲线形式与真实驱动不一致也不会让结果算错。</para>
        /// </summary>
        internal static bool FitEndpointCurveK(double scalar, double db, out double k)
        {
            k = 0;
            if (double.IsNaN(scalar) || double.IsNaN(db)) return false;
            if (scalar <= 0.0 || scalar >= 1.0) return false;
            if (db >= 0.0 || double.IsInfinity(db)) return false;
            double lg = Math.Log10(scalar);
            if (lg > -1e-9) return false;            // 贴着 100% 时 log10→0, 系数无意义
            double v = db / lg;
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 5.0 || v > 200.0) return false;
            k = v;
            return true;
        }

        /// <summary>
        /// 这一路的"实际相对电平"。
        /// <para>端点承载时校准播放里已经含了它, 读数直接可用; 混音增益则**不在**读数里
        /// (扫频直接送进端点, 绕过了路由矩阵), 必须按 20·log10(pct/100) 补回来 ——
        /// 否则"卡片音量 50%"的那一路会被当成比实际响 6dB。</para>
        /// </summary>
        /// <summary>
        /// 批246 (P1-3): 计算端点闭环落格后的数字残差细调 (dB, ∈ [-6, 0])。
        /// <para>当端点实际电平 <paramref name="achievedDb"/> 高于目标 <paramref name="targetDb"/> 超过 0.25dB 时，
        /// 用纯浮点数字衰减精确吸收该残差，使粗步进蓝牙/USB 端点也能达到 ±0.1dB 级听感平衡。</para>
        /// </summary>
        internal static double ComputeResidualTrimDb(double achievedDb, double targetDb)
        {
            if (double.IsNaN(achievedDb) || double.IsNaN(targetDb)
                || double.IsInfinity(achievedDb) || double.IsInfinity(targetDb))
                return 0.0;
            double over = achievedDb - targetDb;
            if (over <= 0.25) return 0.0;
            double trim = -over;
            if (trim < -6.0) trim = -6.0;
            return Math.Round(trim, 2);
        }

        internal static double EffectiveDb(double measuredDb, int volPercent, bool endpointCarrier)
        {
            return EffectiveDb(measuredDb, volPercent, endpointCarrier, 0.0);
        }

        internal static double EffectiveDb(double measuredDb, int volPercent, bool endpointCarrier, double fineTrimDb)
        {
            return EffectiveDb(measuredDb, volPercent, endpointCarrier, fineTrimDb, 100);
        }

        /// <summary>批260 (审查 D6): 计入一致行增益 (<paramref name="rowGainPercent"/>) 的有效响度。</summary>
        internal static double EffectiveDb(double measuredDb, int volPercent, bool endpointCarrier,
            double fineTrimDb, int rowGainPercent)
        {
            if (double.IsNaN(measuredDb) || double.IsInfinity(measuredDb)) return double.NaN;
            double trim = Infrastructure.LaneSettingsCodec.ClampFineTrimDb(fineTrimDb);
            int rg = Math.Max(1, Math.Min(100, rowGainPercent));
            double rowDb = rg < 100 ? 20.0 * Math.Log10(rg / 100.0) : 0.0;
            if (endpointCarrier) return measuredDb + rowDb + trim;
            double g = Math.Max(1, Math.Min(100, volPercent)) / 100.0;
            return measuredDb + 20.0 * Math.Log10(g) + rowDb + trim;
        }

        /// <summary>
        /// 该路从当前音量还能往上加多少 dB。
        /// <para>端点: <b>不需要任何模型</b> —— 余量 = 端点上限电平 − 当前真实电平, 两个都是读出来的。
        /// 读不到当前电平时返回 0 (保守: 那一路不许被提升, 免得目标定得根本达不到)。</para>
        /// <para>混音增益: 线性幅度, 精确。</para>
        /// </summary>
        internal static double HeadroomDb(int volPercent, bool endpointCarrier, double currentDb, double maxDb)
        {
            int p = Math.Max(0, Math.Min(100, volPercent));
            if (p >= 100) return 0;
            if (!endpointCarrier) return 20.0 * Math.Log10(100.0 / Math.Max(1, p));
            if (double.IsNaN(currentDb) || double.IsNaN(maxDb)) return 0;
            double h = maxDb - currentDb;
            return h > 0 ? h : 0;
        }

        /// <summary>
        /// 把 dB 调整落到百分比上 (<see cref="HeadroomDb"/> 的逆运算)。<b>这是估算值。</b>
        /// <para>混音增益按线性幅度换算, 精确; 端点按 <paramref name="curveK"/> 那条幂律曲线估算,
        /// 真正的值由写回时的闭环决定 —— 两者可能差一两个百分点, 界面与日志以闭环结果为准。</para>
        /// <para>返回 -1 = 估算不出来 (端点读不到当前电平/系数无效), 调用方必须显式说明,
        /// 不能当成 0% 或 100%。</para>
        /// </summary>
        internal static int ApplyVolumeTrim(int volPercent, double currentDb, double deltaDb,
            bool endpointCarrier, double curveK)
        {
            int p = Math.Max(0, Math.Min(100, volPercent));
            double np;
            if (!endpointCarrier)
            {
                np = Math.Max(1, p) * Math.Pow(10.0, deltaDb / 20.0);
            }
            else
            {
                if (double.IsNaN(currentDb) || double.IsNaN(curveK) || curveK <= 0) return -1;
                np = Math.Pow(10.0, (currentDb + deltaDb) / curveK) * 100.0;
            }
            if (double.IsNaN(np) || double.IsInfinity(np)) return -1;
            int r = (int)Math.Round(np);
            if (r < 0) r = 0;
            if (r > 100) r = 100;
            return r;
        }

        /// <summary>
        /// 批240 (审查 A2): 该路当前点上, **一个百分点等于多少 dB**。
        /// <para>端点按幂律曲线算 (10% 处约 1.5dB、80% 处约 0.19dB), 混音增益按线性幅度算。
        /// 容差取 <c>max(VolumeMatchToleranceDb, 这个值)</c> —— 否则低音量区永远达不到容差、
        /// 每轮来回抖一格, 高音量区又"三步以内都不动"。</para>
        /// </summary>
        internal static double StepDbAt(int volPercent, bool endpointCarrier, double curveK)
        {
            int p = Math.Max(0, Math.Min(100, volPercent));
            if (!endpointCarrier)
            {
                int a = Math.Max(1, Math.Min(99, p));
                return 20.0 * Math.Log10((a + 1) / (double)a);
            }
            if (double.IsNaN(curveK) || curveK <= 0) return VolumeMatchToleranceDb;
            double s = Math.Max(0.01, p / 100.0);
            double step = curveK * Math.Abs(Math.Log10((s + 0.01) / s));
            if (double.IsNaN(step) || double.IsInfinity(step) || step <= 0) return VolumeMatchToleranceDb;
            return step;
        }

        /// <summary>
        /// 这一路的容差: 至少 <see cref="VolumeMatchToleranceDb"/>, 但不小于该路一个百分点的真实步长。
        /// </summary>
        internal static double VolumeToleranceDb(int volPercent, bool endpointCarrier, double curveK)
        {
            double step = StepDbAt(volPercent, endpointCarrier, curveK);
            return step > VolumeMatchToleranceDb ? step : VolumeMatchToleranceDb;
        }

        /// <summary>
        /// 平衡音量: 给出每一路**要调多少 dB**。返回 false 时 <paramref name="note"/> 说明为什么不做。
        ///
        /// <para><b>批240: 建议的权威表达是 dB, 不是百分比。</b> 百分比要靠"标量 ↔ dB"的换算,
        /// 而端点那一侧实测并不存在一个可靠的通用换算 (批239: 按量程线性换算偏差 14~52dB)。
        /// 所以这里只在 dB 域做决策, 百分比由调用方按曲线估算、写回时再由闭环实测确定。</para>
        ///
        /// <para><b>基准为什么取中位数、再被"提升上限"夹一次</b>: 只以"最安静的一路"为基准,
        /// 等于把所有路都往下压, 整体白白变轻; 只以"最响的一路"为基准, 又要给安静的那几路
        /// 提升, 可能撞 100% 上限。取中位数两头都有, 再被"任一路还能加到的上限"夹住 ——
        /// 目标一降, 其余路的提升需求只会更小, 所以夹一次就收敛, 不需要迭代。</para>
        ///
        /// <para><b>为什么给提升不加防削顶</b>: 各路放的是同一份内容, 被提升的那一路最多提到
        /// 与当前最响那一路同电平, 不构成新的削顶风险。真正该防的是**读数**削顶, 那由
        /// <c>CalibLane.Clipped</c> 在输入端拦住。</para>
        ///
        /// <para><paramref name="effectiveDb"/> 里 NaN = 这一路不参与 (读数不稳/未测到);
        /// <paramref name="headroomDb"/> 是该路还能往上加多少 dB (读不到时给 0 = 不许提升);
        /// <paramref name="toleranceDb"/> 是该路"算已平衡"的容差 (见 <see cref="VolumeToleranceDb"/>)。</para>
        /// </summary>
        internal static bool BalanceVolumes(double[] effectiveDb, int[] percent, bool[] endpointCarrier,
            double[] headroomDb, double[] toleranceDb,
            out double[] deltaDb, out double targetDb, out string note)
        {
            deltaDb = null;
            targetDb = double.NaN;
            note = null;
            if (effectiveDb == null || percent == null || endpointCarrier == null
                || headroomDb == null || toleranceDb == null)
            {
                note = "内部数据缺失，未生成音量建议。";
                return false;
            }

            int n = Math.Min(Math.Min(Math.Min(effectiveDb.Length, percent.Length),
                Math.Min(endpointCarrier.Length, headroomDb.Length)), toleranceDb.Length);
            var idx = new List<int>(n);
            for (int i = 0; i < n; i++)
            {
                if (double.IsNaN(effectiveDb[i]) || double.IsInfinity(effectiveDb[i])) continue;
                if (percent[i] <= 0) continue;      // 音量 0% = 这一路根本没声, 无从平衡
                idx.Add(i);
            }
            if (idx.Count < 2)
            {
                note = "可信读数不足 2 路 (" + idx.Count + " 路), 无法互相比对音量。";
                return false;
            }

            double lo = double.MaxValue, hi = double.MinValue;
            for (int k = 0; k < idx.Count; k++)
            {
                double v = effectiveDb[idx[k]];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            if (hi - lo > MaxVolumeSpreadDb)
            {
                note = "各路响度差 " + (hi - lo).ToString("0.0") + " dB，超过 " +
                    MaxVolumeSpreadDb.ToString("0") + " dB：多半是某一路音量设得太低，或某一路读数不可信。" +
                    "请先把各路音量大致调平再校准。";
                return false;
            }

            // 基准 = 中位数; 再被"任一路还能加到的上限"夹住 (只需要考虑要提升的那几路)。
            var sorted = new double[idx.Count];
            for (int k = 0; k < idx.Count; k++) sorted[k] = effectiveDb[idx[k]];
            Array.Sort(sorted);
            double med = sorted.Length % 2 == 1
                ? sorted[sorted.Length / 2]
                : 0.5 * (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]);
            double cap = double.MaxValue;
            for (int k = 0; k < idx.Count; k++)
            {
                int i = idx[k];
                double h = headroomDb[i];
                if (double.IsNaN(h) || double.IsInfinity(h) || h < 0) h = 0;   // 读不到 = 不许提升
                double maxReachable = effectiveDb[i] + h;
                if (maxReachable < cap) cap = maxReachable;
            }
            targetDb = Math.Min(med, cap);

            var outp = new double[n];
            for (int k = 0; k < idx.Count; k++)
            {
                int i = idx[k];
                double d = targetDb - effectiveDb[i];
                if (d > MaxVolumeTrimDb) d = MaxVolumeTrimDb;
                else if (d < -MaxVolumeTrimDb) d = -MaxVolumeTrimDb;
                // 批240 (A2): 容差按该路自己的量化步长取 —— 低音量区一格 1.5dB, 固定 0.5dB 会每轮抖。
                double tol = toleranceDb[i];
                if (double.IsNaN(tol) || tol < VolumeMatchToleranceDb) tol = VolumeMatchToleranceDb;
                if (Math.Abs(d) < tol) continue;      // 0 = 这一路不动
                outp[i] = d;
            }
            deltaDb = outp;
            return true;
        }

        /// <summary>质量门: 该路读数是否可信到能生成建议值/参与基准。NaN 一律不可信。</summary>
        internal static bool SuggestionQualityOk(double confidence, double spreadMs)
        {
            return SuggestionQualityOk(confidence, spreadMs, true);
        }

        /// <summary>
        /// 批211: 带上离散度守卫的收敛判定。<paramref name="converged"/> = false (预热不足) 时
        /// 一律不可信 —— 这时读数本身是假的, r 与极差再漂亮也不能采信。
        /// </summary>
        internal static bool SuggestionQualityOk(double confidence, double spreadMs, bool converged)
        {
            if (!converged) return false;
            if (double.IsNaN(confidence) || double.IsNaN(spreadMs)) return false;
            return confidence >= MinSuggestConfidence && spreadMs <= MaxSuggestSpreadMs;
        }

        /// <summary>读数不稳的说明文案 (写进状态列与日志, 静态化供 selftest/探针直断)。</summary>
        internal static string SuggestionQualityNote(double confidence, double spreadMs)
        {
            if (double.IsNaN(confidence) || double.IsNaN(spreadMs) || confidence < MinSuggestConfidence)
                return "读数不稳 (r=" + confidence.ToString("0.00") + " 偏低)，建议重测";
            return "读数不稳 (极差 " + spreadMs.ToString("0.0") + "ms 偏大)，建议重测";
        }

        /// <summary>
        /// 建议值未生成时的说明 (批199, 静态化供探针直断)。<paramref name="measured"/> = 有读数的路数,
        /// <paramref name="flaky"/> = 其中读数不稳的路数。单路与"全不稳"要分开说 —— 前者是
        /// 没得比, 后者是该重测; 此前统一写"本来就一致"是误报。
        /// </summary>
        internal static string SuggestSkipNoteText(int measured, int flaky)
        {
            return measured < 2
                ? "有效读数不足 2 路，无法互相比对生成建议值。"
                : "可信读数不足 2 路 (其余 " + flaky + " 路读数不稳)，无法生成建议值；建议把不稳的路重测后再应用。";
        }

        /// <summary>
        /// 算出建议延迟: **以实测延迟最大的那一路为基准, 它的延迟设 0**, 其余各路补到与它对齐
        /// (建议值 = 最大值 − 本路实测)。
        /// <para>为什么基准归零而不是"统一抬到某个总量": 补延迟只会增加延迟, 不会减少。
        /// 把基准抬起来等于给所有路白白叠加一层的等待时间; 让最慢的那一路保持 0,
        /// 总延迟就是"最慢那台的延迟", 这是这套方案能达到的下限。</para>
        /// <para>基准由**实测**决定, 与卡片上原有的手动值无关 —— 原有延迟会被覆盖 (日志里会写明)。
        /// 只对直连模式调用; 「测分流总延迟」是纯测量, 不产建议值。</para>
        /// <para>批199: 先过质量门 —— r 偏低或极差过大的路不参与基准取 max 也不生成建议,
        /// 标"读数不稳, 建议重测"; 可信路不足 2 条时不产建议, 原因写进报告 (不再说
        /// "本来就一致")。</para>
        /// </summary>
        /// <summary>
        /// 批267 (D5/O3): 计算指定声道在 2.1 分频运行态下的确定性滤波器群延迟 (ms)。
        /// 默认开启主声道高通时主/低相等自动抵消；关闭主声道高通时低音路多出 ~4.5~5.5ms，
        /// 将其计入等效到达延迟可使建议值自动补齐分频点运行态时间对齐。
        /// </summary>
        internal static double RuntimeGroupDelayMsForLane(ChannelFilterRole role, CrossoverSettings xo, int sampleRate)
        {
            if (xo == null || !xo.Enabled) return 0.0;
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            if (role == ChannelFilterRole.SubLpf)
                return ChannelCrossover.EstimateGroupDelayMs(ChannelFilterRole.SubLpf, sr, xo, xo.CutoffHz);
            if (role == ChannelFilterRole.MainHpf && xo.MainHpf)
                return ChannelCrossover.EstimateGroupDelayMs(ChannelFilterRole.MainHpf, sr, xo, xo.CutoffHz);
            return 0.0;
        }

        /// <summary>批267 (D5/O3): 纯函数计算叠加分频器运行态群延迟后的建议延迟数组 (0.1ms)，供自检断言。</summary>
        internal static int[] ComputeGroupDelayCompensatedSuggestionsTenthMs(IList<double> measuredMs,
            IList<ChannelFilterRole> roles, CrossoverSettings xo, int sampleRate)
        {
            int n = measuredMs != null ? measuredMs.Count : 0;
            var outTenth = new int[n];
            if (n < 2 || roles == null || roles.Count != n) return outTenth;
            bool hasSub = false;
            for (int i = 0; i < n; i++) if (roles[i] == ChannelFilterRole.SubLpf) { hasSub = true; break; }
            bool applyGd = xo != null && xo.Enabled && hasSub;
            var eff = new double[n];
            double maxRef = double.MinValue;
            for (int i = 0; i < n; i++)
            {
                eff[i] = measuredMs[i] + (applyGd ? RuntimeGroupDelayMsForLane(roles[i], xo, sampleRate) : 0.0);
                if (eff[i] > maxRef) maxRef = eff[i];
            }
            for (int i = 0; i < n; i++) outTenth[i] = SuggestedDelayTenthMs(eff[i], maxRef);
            return outTenth;
        }

        void ComputeSuggestions()
        {
            CrossoverSettings xoCur = currentCrossover != null ? currentCrossover() : null;
            int srCur = currentCaptureRate != null ? currentCaptureRate() : 0;
            if (srCur <= 1000) srCur = 48000;
            bool applyGd = xoCur != null && xoCur.Enabled && HasActiveSubLane(lanes);

            double maxRef = double.MinValue;
            int valid = 0, flaky = 0, measured = 0;
            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                if (double.IsNaN(l.MeasuredMs)) continue;
                measured++;
                if (!SuggestionQualityOk(l.Confidence, l.SpreadMs, l.Converged))
                {
                    // 批211: 预热不足时用守卫给的原因 (它说清了"链路还在收敛"和怎么补救),
                    // 其余情况仍按 r/极差给原因。
                    l.QualityNote = (!l.Converged && !string.IsNullOrEmpty(l.DispersionNote))
                        ? l.DispersionNote
                        : SuggestionQualityNote(l.Confidence, l.SpreadMs);
                    flaky++;
                    continue;
                }
                l.QualityNote = null;
                valid++;
                double effMs = l.MeasuredMs + (applyGd ? RuntimeGroupDelayMsForLane(l.FilterRole, xoCur, srCur) : 0.0);
                if (effMs > maxRef) maxRef = effMs;
            }
            suggestSkipNote = null;
            if (valid < 2)
            {
                suggestSkipNote = SuggestSkipNoteText(measured, flaky);
                return;
            }

            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                if (double.IsNaN(l.MeasuredMs) || l.QualityNote != null) continue;
                double effMs = l.MeasuredMs + (applyGd ? RuntimeGroupDelayMsForLane(l.FilterRole, xoCur, srCur) : 0.0);
                l.SuggestedTenthMs = SuggestedDelayTenthMs(effMs, maxRef);
                l.HasSuggestion = true;
                // 夹取提示: 补偿超上限时残余错位必须说出来 (按当前量程不可达, 防将来放大量程)
                double raw = maxRef - effMs;
                if (raw > 2000)
                    l.QualityNote = "超出可补偿范围 (需补 " + raw.ToString("0") + "ms), 仍有 " +
                        (raw - 2000).ToString("0") + "ms 错位";
            }
        }

        /// <summary>
        /// 批162: 「测分流总延迟」纯测量报告。批163 起该模式是整条链路的一次合测 (所有路一起发声,
        /// 不静音任何路), 所以只有一个总延迟, 没有单路读数。
        /// </summary>
        void ReportThroughMeasurement()
        {
            Append("测分流总延迟完成：以下为整条分流链路的到达总延迟（回环捕获 + 分流处理 + 延迟补偿 + 设备端到端）。");
            if (double.IsNaN(chainMeasuredMs))
            {
                Append("未取到有效读数。");
                return;
            }
            Append(string.Format("链路总延迟: {0:0.0} ms（r={1:0.00}, 极差 {2:0.0}ms；所有路一起发声合测，不分单路）。",
                chainMeasuredMs, chainConfidence, chainSpreadMs));
            Append("分流总延迟 " + chainMeasuredMs.ToString("0.0") + " ms，已写入表格末尾「" +
                ChainRowName + "」一行的「实测」列。");
            // 批211: 预热不足时这个数不能当结论用 —— 明确写出来, 免得被当成可信读数抄走。
            if (!chainConverged)
                Append("[预热不足] " + (chainDispersionNote ?? "链路仍在收敛") +
                    " —— 上面的数字偏大, 不可采信; 请先让分流出声活动几十秒后重测。");
            Append("本模式为纯测量，不生成建议值、不改动任何卡片设置，也不会临时静音任何一路。" +
                "若要调整各路延迟，请用「开始校准」测直连延迟并点「应用延迟建议」。");
        }

        /// <summary>
        /// 批233: 用本轮的延迟测量顺手算出音量建议。
        ///
        /// <para><b>为什么可以"顺手"</b>: 校准对每一路放的是**同一个模板、同一个数字增益**,
        /// 麦克风也在同一位置, 所以各路扫频幅度的比值就是"设备增益 × 声学路径"的比值 ——
        /// 正是要平衡的量。不额外发声, 不多花时间, 也不用再吵一次。</para>
        ///
        /// <para><b>为什么音量 0%、削顶、读数不稳的路连基准都不能参与</b>: 一个偏低的读数会被
        /// 判成"这一路很安静", 目标电平随之被拉低, 结果是其余健康的那些路被冤枉衰减。</para>
        /// </summary>
        /// <summary>批244: 是否存在至少一路未静音的 LFE 低音通道且整体有效路数 ≥ 2（需要 2.1 分频段响度测量）。</summary>
        internal static bool HasActiveSubLane(IList<CalibLane> list)
        {
            if (list == null) return false;
            bool hasSub = false;
            int valid = 0;
            for (int i = 0; i < list.Count; i++)
            {
                CalibLane l = list[i];
                if (l == null || l.Muted || l.NoSignal || double.IsNaN(l.MeasuredMs)) continue;
                valid++;
                if (l.FilterRole == ChannelFilterRole.SubLpf) hasSub = true;
            }
            return hasSub && valid >= 2;
        }

        /// <summary>批244 (审查 C3): 判断一路是否可参与响度平衡，不可参与时返回说明。</summary>
        internal static bool LaneEligibleForVolume(CalibLane l, out string skipReason)
        {
            skipReason = null;
            if (l == null) { skipReason = "未测到"; return false; }
            if (l.Muted) { skipReason = "已静音"; return false; }
            if (double.IsNaN(l.MeasuredDb)) { skipReason = "未测到"; return false; }
            if (!l.Converged) { skipReason = "预热不足"; return false; }
            if (!SuggestionQualityOk(l.Confidence, l.SpreadMs, l.Converged)) { skipReason = "读数不稳"; return false; }
            if (l.SpreadDb > MaxVolumeTakeSpreadDb) { skipReason = "响度不稳"; return false; }
            if (l.Clipped) { skipReason = "扫频削顶"; return false; }
            if (l.CurrentVolumePercent <= 0) { skipReason = "音量为0%"; return false; }
            if (l.RowGainInconsistent) { skipReason = "各声道行增益不一致"; return false; }
            if (l.RowGainPercent <= 0) { skipReason = "行增益为0%"; return false; }
            return true;
        }

        /// <summary>批244/248: 存在未静音的低音端且至少 2 路可参与平衡的路具备 2.1 分频段响度时，
        /// 采用分频段读数；单路（如低音箱 40~150Hz 滚降过大导致 SNR 不足）未测得有效分频响度时，
        /// 仅跳过该路，不再拖垮其余主声道退回宽带扫频。</summary>
        internal static bool ShouldUseBandLoudness(IList<CalibLane> list)
        {
            if (list == null) return false;
            int bandValid = 0;
            bool hasSubLane = false;
            for (int i = 0; i < list.Count; i++)
            {
                CalibLane l = list[i];
                if (l == null) continue;
                if (l.FilterRole == ChannelFilterRole.SubLpf && !l.Muted) hasSubLane = true;
                string why;
                if (!LaneEligibleForVolume(l, out why)) continue;
                if (double.IsNaN(l.BandLevelDb) || double.IsInfinity(l.BandLevelDb)) continue;
                bandValid++;
            }
            return hasSubLane && bandValid >= 2;
        }

        void ComputeVolumeSuggestions(bool recordMultiPoint = false)
        {
            int n = lanes.Count;
            var db = new double[n];
            var pct = new int[n];
            var ep = new bool[n];
            var head = new double[n];
            var tol = new double[n];
            usedBandLoudness = ShouldUseBandLoudness(lanes);
            for (int i = 0; i < n; i++)
            {
                CalibLane l = lanes[i];
                l.HasVolumeSuggestion = false;
                l.SuggestedVolumePercent = l.CurrentVolumePercent;
                l.VolumeDeltaDb = 0;
                l.VolumeTargetLevelDb = double.NaN;
                l.VolumeNote = null;
                l.VolumeWriteFailed = false;
                l.VolumeApplied = false;
                db[i] = double.NaN;
                pct[i] = Math.Max(0, Math.Min(100, l.CurrentVolumePercent));
                ep[i] = l.VolumeIsEndpoint;

                // 批240: 端点这一侧不再用"量程 ÷ 100"当尺子 —— 先把当前点拟合成幂律系数,
                // 余量则直接用"上限电平 − 当前真实电平" (两个都是读出来的, 没有模型)。
                if (l.VolumeIsEndpoint)
                {
                    double k;
                    if (FitEndpointCurveK(pct[i] / 100.0, l.VolumeCurrentDb, out k))
                    {
                        l.VolumeCurveK = k;
                        l.VolumeCurveAssumed = false;
                    }
                    else
                    {
                        l.VolumeCurveK = DefaultEndpointCurveK;
                        l.VolumeCurveAssumed = true;
                    }
                }
                else
                {
                    l.VolumeCurveK = double.NaN;
                    l.VolumeCurveAssumed = false;
                }
                head[i] = HeadroomDb(pct[i], l.VolumeIsEndpoint, l.VolumeCurrentDb, l.VolumeMaxDb);
                tol[i] = VolumeToleranceDb(pct[i], l.VolumeIsEndpoint, l.VolumeCurveK);

                string skipReason;
                if (!LaneEligibleForVolume(l, out skipReason))
                {
                    l.VolumeNote = skipReason;
                    continue;
                }

                // 批248: 启用 2.1 分频响度时，个别路若未测得有效分频读数，仅跳过该路而非回退全局
                if (usedBandLoudness && (double.IsNaN(l.BandLevelDb) || double.IsInfinity(l.BandLevelDb)))
                {
                    l.VolumeNote = "分频段响度未通过，未参与平衡";
                    continue;
                }

                double rawLevelDb = usedBandLoudness ? l.BandLevelDb : l.MeasuredDb;
                db[i] = EffectiveDb(rawLevelDb, l.CurrentVolumePercent, l.VolumeIsEndpoint, l.FineTrimDb, l.RowGainPercent);
            }

            // 批268 (O8): 开启多点平均时，将本轮有效响度快照追加到多点缓冲并聚合（剥离摆位距离差 + ≥3点中位数抗驻波）
            double[] evalDb = db;
            if (chkMultiPoint.Checked)
            {
                if (recordMultiPoint)
                {
                    int validNow = 0;
                    for (int i = 0; i < n; i++) if (!double.IsNaN(db[i])) validNow++;
                    if (validNow >= 2)
                    {
                        if (multiPointRounds.Count > 0 && multiPointRounds[0].Length != n) multiPointRounds.Clear();
                        var snap = new double[n];
                        Array.Copy(db, snap, n);
                        multiPointRounds.Add(snap);
                    }
                }
                if (multiPointRounds.Count > 0)
                {
                    MultiPointLoudnessResult mp = BandLoudnessProbe.AggregateMultiPointLevels(multiPointRounds);
                    if (mp.PointCount > 0 && mp.AggregatedDb != null && mp.AggregatedDb.Length == n)
                    {
                        evalDb = mp.AggregatedDb;
                        multiPointCount = mp.PointCount;
                        multiPointMaxSpreadDb = mp.MaxSpreadDb;
                    }
                }
            }
            else if (recordMultiPoint)
            {
                ClearMultiPointHistory();
            }

            double[] delta;
            double target;
            string note;
            if (!BalanceVolumes(evalDb, pct, ep, head, tol, out delta, out target, out note))
            {
                volumeSkipNote = note;
                volumeTargetDb = double.NaN;
                return;
            }
            volumeSkipNote = null;
            volumeTargetDb = target;

            for (int i = 0; i < n; i++)
            {
                if (double.IsNaN(db[i])) continue;
                CalibLane l = lanes[i];
                l.HasVolumeSuggestion = true;
                l.VolumeDeltaDb = delta[i];     // 建议的权威表达: 要调多少 dB (0 = 不动)

                // 百分比只是**估算**: 混音增益精确, 端点按拟合曲线估, 真值由写回时的闭环决定。
                int est = ApplyVolumeTrim(pct[i], l.VolumeCurrentDb, delta[i], l.VolumeIsEndpoint, l.VolumeCurveK);
                if (est < 0)
                {
                    // 读不到端点当前电平 → 估不出百分比, 但 dB 建议仍然有效 (写回时闭环能解)。
                    l.SuggestedVolumePercent = l.CurrentVolumePercent;
                    if (delta[i] != 0)
                        l.VolumeNote = "端点当前电平读不到，百分比待写入时实测确定";
                }
                else
                {
                    l.SuggestedVolumePercent = est;
                }

                // 端点要落到的**绝对**目标电平: 写回时端点可能已不在测量时的值上 (停止态会还原),
                // 只有绝对目标才仍然成立。
                if (l.VolumeIsEndpoint && !double.IsNaN(l.VolumeCurrentDb))
                    l.VolumeTargetLevelDb = l.VolumeCurrentDb
                        + Infrastructure.LaneSettingsCodec.ClampFineTrimDb(l.FineTrimDb)
                        + delta[i];

                double want = target - evalDb[i];
                if (Math.Abs(want) > MaxVolumeTrimDb)
                    l.VolumeNote = "已按 ±" + MaxVolumeTrimDb.ToString("0") + "dB 上限调整，仍差 " +
                        (want - delta[i]).ToString("+0.0;-0.0") + " dB";
            }
        }

        /// <summary>批233: 音量建议的报告 (日志)。只说结论与依据, 不重复每路的状态码。</summary>
        void ReportVolumeSuggestions()
        {
            int valid = 0, changes = 0;
            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                if (!l.HasVolumeSuggestion) continue;
                valid++;
                if (l.VolumeDeltaDb != 0) changes++;      // 批240: 以 dB 建议为准, 不看估算的百分比
            }
            if (valid == 0)
            {
                if (volumeSkipNote != null) Append("平衡音量: " + volumeSkipNote);
                return;
            }

            Append(usedBandLoudness
                ? "平衡音量（2.1 分频段粉红噪声测量）：主箱与低音箱分别按各自实际工作频段测得带内传递增益，"
                  + "抵消带宽差异后平衡相对响度，不改变各路内容本身。"
                : "平衡音量（同一次测量顺带得到，不额外发声）：比较各路扫频在麦克风处的幅度，只平衡相对差，"
                  + "不改变各路内容本身。");
            if (chkMultiPoint.Checked && multiPointCount > 0)
            {
                Append(string.Format("[多点平均] 已累积 {0} 个测点（已剥离摆位距离差，最大跨点相对极差 {1:0.1} dB）；"
                    + (multiPointCount < 3 ? "可移动麦克风 20~40cm 后再点「开始校准」追加测点，或直接点「平衡音量」。" : "已达 3 点稳健中位数聚合，可直接点「平衡音量」应用。"),
                    multiPointCount, multiPointMaxSpreadDb));
            }
            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                if (!l.HasVolumeSuggestion)
                {
                    if (l.VolumeNote != null)
                        Append(l.Display + ": 未生成音量建议（" + l.VolumeNote + "）");
                    continue;
                }
                // 批240: 先说要调多少 dB (权威), 再说估算的百分比 —— 端点那一侧百分比是按曲线估的,
                // 真正写入哪个百分比由写回时的"写候选→读回真实 dB→修正"闭环决定。
                string head = string.Format("{0}: 建议 {1} dB", l.Display, l.VolumeDeltaDb.ToString("+0.0;-0.0"));
                if (l.VolumeDeltaDb == 0) head = l.Display + ": 已平衡";
                else if (!double.IsNaN(l.VolumeTargetLevelDb))
                    head += string.Format("（端点目标电平 {0:0.0} dB）", l.VolumeTargetLevelDb);
                Append(head
                    + (l.VolumeDeltaDb == 0 ? ""
                        : string.Format("，音量 {0}% → 约 {1}%", l.CurrentVolumePercent, l.SuggestedVolumePercent))
                    + (l.VolumeNote != null ? "；" + l.VolumeNote : ""));
            }
            if (volumeSkipNote != null) Append(volumeSkipNote);
            if (changes == 0)
            {
                Append("各路响度本来就一致，不需要调整音量。");
            }
            else
            {
                Append("点「平衡音量」写入各路卡片音量（走卡片音量滑条同一条路径，含存盘）。" +
                    "端点承载的卡片按**实测电平**闭环求解（写候选 → 读回真实 dB → 修正），" +
                    "混音增益的卡片按线性幅度换算 —— 两种承载方式不同，已分别处理。");
                // 读不到端点当前电平时, 估算的百分比用的是经验曲线, 要说清楚。
                bool assumed = false;
                for (int i = 0; i < lanes.Count; i++)
                    if (lanes[i].HasVolumeSuggestion && lanes[i].VolumeIsEndpoint && lanes[i].VolumeCurveAssumed)
                        assumed = true;
                if (assumed)
                    Append("注: 有设备读不到端点当前电平，上面的百分比按经验曲线（dB ≈ " +
                        DefaultEndpointCurveK.ToString("0.0") + "·log10(音量)）估算；" +
                        "写入时会按设备实测修正，最终以写入后的读回值为准。");
            }
            Append("提示: 平衡音量不改变总音量太多 —— 目标取各路中位电平，只会把偏响的压下来、"
                + "偏轻的提上去，两端都受设备音量上限约束。");
        }

        /// <summary>批199/233: 延迟建议的报告 (原 ReportSuggestions, 补回被插入块遮掉的签名)。</summary>
        void ReportSuggestions()
        {
            Append("建议值按「直连设备」计算：以实测最慢的一路为基准。");
            int changes = 0;
            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                if (l.QualityNote != null && !l.HasSuggestion)
                {
                    // 批199: 不稳的路不生成建议 —— 说清楚为什么, 并指出它是基准的污染源
                    Append(string.Format("{0}: 实测 {1:0.0} ms，{2}",
                        l.Display, l.MeasuredMs, l.QualityNote));
                    continue;
                }
                if (!l.HasSuggestion) continue;
                int diffT = l.SuggestedTenthMs - l.CurrentDelayTenthMs;
                if (diffT != 0) changes++;
                // 误差棒: 建议值继承本路实测的不确定度 (±极差/2)
                string diffSign = diffT >= 0 ? "+" : "-";
                Append(string.Format("{0}: 当前 {1} ms → 建议 {2} ms (±{3:0.0}, {4}{5})",
                    l.Display, Model.DelayUnits.Format(l.CurrentDelayTenthMs),
                    Model.DelayUnits.Format(l.SuggestedTenthMs), l.SpreadMs / 2,
                    diffSign, Model.DelayUnits.Format(Math.Abs(diffT))));
                if (l.QualityNote != null) Append("    注: " + l.QualityNote);
            }
            if (suggestSkipNote != null) Append(suggestSkipNote);
            else if (changes == 0) Append("各路到达时间本来就一致，不需要补延迟。");
            else Append("提示: 直连模式以最慢路为 0ms 基准, 数字来自实测, 建议应用后再试听; " +
                "若仍有声像偏移, 可在卡片上微调。");
            Append("注意: 本次测量时音乐可能在响, 扫频是叠在音乐上的。若应用后声像仍有偏移, " +
                "把音乐音量调小后重测一次做对照 —— 差异明显就说明这一次被音乐干扰了。");
            // 批261 (O3): 2.1 分频启用时注明运行态滤波器群延迟，便于核对是否已对称抵消
            CrossoverSettings xoCur = currentCrossover != null ? currentCrossover() : null;
            int srCur = currentCaptureRate != null ? currentCaptureRate() : 0;
            string xoGdNote = FormatCrossoverGroupDelayNote(xoCur, srCur > 1000 ? srCur : 48000, HasActiveSubLane(lanes));
            if (!string.IsNullOrEmpty(xoGdNote)) Append(xoGdNote);
        }

        /// <summary>批261 (O3): 生成分频器群延迟说明日志（静态纯函数，供自检直接断言）。</summary>
        internal static string FormatCrossoverGroupDelayNote(CrossoverSettings xo, int sampleRate, bool hasSubLane)
        {
            if (xo == null || !xo.Enabled || !hasSubLane) return null;
            int sr = sampleRate > 1000 ? sampleRate : 48000;
            double subMs = ChannelCrossover.EstimateGroupDelayMs(ChannelFilterRole.SubLpf, sr, xo, xo.CutoffHz);
            double mainMs = xo.MainHpf
                ? ChannelCrossover.EstimateGroupDelayMs(ChannelFilterRole.MainHpf, sr, xo, xo.CutoffHz)
                : 0.0;
            if (Math.Abs(subMs - mainMs) < 0.05)
                return string.Format("分频器群延迟（@{0}Hz）：主/低两路各约 {1:0.2} ms（对称已抵消，不影响相对时间对齐）。",
                    xo.CutoffHz, subMs);
            return string.Format("分频器群延迟（@{0}Hz）：低音路约 {1:0.2} ms、主声道未开高通（0.00 ms），运行态相对差约 {2:0.2} ms（已自动计入延迟建议补偿；也可开启「主声道高通」以保持相位对称）。",
                xo.CutoffHz, subMs, subMs - mainMs);
        }

        void ApplySuggestions()
        {
            if (applyDelay == null && applyDelayTenth == null) return;
            int n = 0;
            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                if (!l.HasSuggestion) continue;
                if (l.SuggestedTenthMs == l.CurrentDelayTenthMs) continue;
                try
                {
                    if (applyDelayTenth != null)
                        applyDelayTenth(l.DeviceId, l.SuggestedTenthMs);
                    else
                        applyDelay(l.DeviceId, l.SuggestedMs);
                    l.CurrentDelayTenthMs = l.SuggestedTenthMs;
                    n++;
                }
                catch (Exception ex)
                {
                    Append("[写入失败] " + l.Display + ": " + ex.Message);
                }
            }
            // 只要点过「应用」就标记为已应用: 哪怕算出来的建议刚好等于当前值,
            // 用户也已经确认了这份结果, 不该再显示"尚未写入"。
            bool any = false;
            for (int i = 0; i < lanes.Count; i++) if (lanes[i].HasSuggestion) any = true;
            applied = any;
            for (int i = 0; i < lanes.Count; i++) UpdateRow(i);
            Append(n == 0 ? "建议值与当前一致, 无需改动。" : "已写入 " + n + " 路的延迟值。");
            // 批247 (P2-5): 若本轮得出明确的 2.1 低音极性结论，随「应用延迟建议」同步写入分频反相开关。
            if (applySubInvert != null && polarityResult != null && polarityResult.Ok && polarityResult.Conclusive)
            {
                try
                {
                    applySubInvert(polarityResult.RecommendInvert);
                    Append("已同步应用 2.1 低音极性建议：低音反相 = " + (polarityResult.RecommendInvert ? "180° (开)" : "0° (关)"));
                }
                catch (Exception ex)
                {
                    Append("[写入失败] 低音极性: " + ex.Message);
                }
            }
            RefreshState();
        }

        /// <summary>
        /// 批233: 把音量建议写回卡片。走的是与用户拖卡片音量滑条**同一条**路径 (主窗口回调),
        /// 因此端点音量/混音增益的归属、存盘、运行期热更新都由既有逻辑决定, 这里不另开写入通道。
        /// <para>批240 (审查 C1): 写完**必须读回**才算成功 —— 回调返回实际写入的百分比, 失败返回 -1。
        /// 找不到卡片、端点写不进、读回对不上, 一律如实显示"写入失败", 不再显示"已写入"。</para>
        /// </summary>
        void ApplyVolumes()
        {
            if (applyVolume == null)
            {
                Append("[跳过] 从当前入口打开的校准窗不提供音量写回（没有卡片音量通道）。");
                return;
            }
            int ok = 0, fail = 0;
            for (int i = 0; i < lanes.Count; i++)
            {
                CalibLane l = lanes[i];
                l.VolumeWriteFailed = false;
                l.VolumeApplied = false;
                if (!l.HasVolumeSuggestion) continue;
                if (l.VolumeDeltaDb == 0) continue;      // 批240: 以 dB 建议为准, 估算百分比相同不代表不用写
                int got;
                try
                {
                    got = applyVolume(l.DeviceId, l.VolumeIsEndpoint, l.SuggestedVolumePercent, l.VolumeTargetLevelDb);
                }
                catch (Exception ex)
                {
                    got = -1;
                    Append("[写入失败] " + l.Display + " 音量: " + ex.Message);
                }
                if (got < 0)
                {
                    fail++;
                    l.VolumeWriteFailed = true;
                    l.VolumeNote = "写入失败（详见日志）";
                    continue;
                }
                // 以**读回的实际值**为准: 端点闭环落到的百分比可能与估算差一两格。
                l.CurrentVolumePercent = got;
                l.SuggestedVolumePercent = got;
                l.VolumeApplied = true;
                if (l.VolumeNote != null && l.VolumeNote.StartsWith("端点当前电平读不到"))
                    l.VolumeNote = null;
                ok++;
            }
            // 批240: 只有全部写成功才算"已写入"。有失败就保持可点, 让用户能重试。
            volumeApplied = fail == 0;
            if (ok > 0) ClearMultiPointHistory();
            for (int i = 0; i < lanes.Count; i++) UpdateRow(i);
            if (fail > 0)
                Append("有 " + fail + " 路音量写入失败（已写入 " + ok + " 路）；" +
                    "失败的各路仍保留建议值，可再点一次「平衡音量」重试。");
            else
                Append(ok == 0 ? "音量建议与当前一致，无需改动。" : "已写入 " + ok + " 路的音量（已读回确认）。");
            Append(hostRunning
                ? "音量已生效（分流运行中，端点/增益立即改动）。"
                : "音量已写入卡片；分流未运行，端点音量会在下次启动分流时按新值写入。");
            Append("建议听一遍再决定是否微调: 平衡音量只对本次麦克风位置成立, 换摆位要重测。");
            RefreshState();
        }

        /// <summary>
        /// 批233: 「平衡音量」的可点条件 —— 有建议、且确有路需要改、且不在测量中。
        /// <para>批240: 以 dB 建议为准 (估算的百分比可能恰好等于当前值, 但那不代表不用调)。</para>
        /// </summary>
        void RefreshBalanceButton()
        {
            if (btnBalance == null) return;
            bool any = false;
            if (applyVolume != null && !volumeApplied)
            {
                for (int i = 0; i < lanes.Count; i++)
                {
                    CalibLane l = lanes[i];
                    // 批240: 已写成功的路不再算"待调" —— 部分失败时按钮只为失败的那几路留着。
                    if (l.HasVolumeSuggestion && l.VolumeDeltaDb != 0 && !l.VolumeApplied)
                    {
                        any = true;
                        break;
                    }
                }
            }
            btnBalance.Enabled = any && !measuring && mics.Count > 0;
        }
    }
}
