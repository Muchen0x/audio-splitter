using System;
using System.Collections.Generic;
using System.Globalization;

namespace StereoSplitter.Model
{
    /// <summary>
    /// 延迟单位换算与格式化（批242：内部统一用 0.1 ms 整数刻度 0..20000，零浮点误差，兼容旧整数毫秒接口）。
    /// </summary>
    static class DelayUnits
    {
        public const int MaxMs = 2000;
        public const int MaxTenthMs = MaxMs * 10;

        public static int ClampTenthMs(int tenthMs)
        {
            if (tenthMs < 0) return 0;
            if (tenthMs > MaxTenthMs) return MaxTenthMs;
            return tenthMs;
        }

        public static int FromMsExact(double ms)
        {
            if (double.IsNaN(ms) || double.IsInfinity(ms) || ms <= 0.0) return 0;
            if (ms >= MaxMs) return MaxTenthMs;
            return ClampTenthMs((int)Math.Round(ms * 10.0, MidpointRounding.AwayFromZero));
        }

        /// <summary>整毫秒显示如 "180"，含小数显示如 "12.3"。</summary>
        public static string Format(int tenthMs)
        {
            int t = ClampTenthMs(tenthMs);
            if (t % 10 == 0) return (t / 10).ToString(CultureInfo.InvariantCulture);
            return (t / 10.0).ToString("0.0", CultureInfo.InvariantCulture);
        }
    }

    // ==================================================================================
    // 输出侧的纯数据模型: 卡片 (设备) → 声道行 → 内核输入 "路"。
    //
    // 这些类型原先定义在 UI/OutputCard.cs 里, 但 Translation (LaneRouting)、持久化
    // (LaneSettingsCodec) 与自检 (RoutingSelfTest) 都要用它们 —— 放在 UI 里就成了
    // "Infrastructure → UI" 的反向依赖。现在集中到 Model, 谁都能依赖, 且不含任何
    // 控件 / WinForms 引用。
    // ==================================================================================

    /// <summary>
    /// 内核输入: 一路 = 一个物理声道接一个逻辑声道。
    /// 由 <see cref="LaneRouting.Flatten"/> 从卡片模型生成 (音量已折算成矩阵增益)。
    /// </summary>
    class OutputLane
    {
        public string ChannelKey = "FL";   // 规格里的声道键: M/FL/FR/C/LFE/SL/SR/BL/BR
        public string DeviceId = "";
        int delayTenthMs;
        /// <summary>延迟（单位 0.1 ms，范围 0..20000）。</summary>
        public int DelayTenthMs
        {
            get { return delayTenthMs; }
            set { delayTenthMs = DelayUnits.ClampTenthMs(value); }
        }
        /// <summary>延迟（整毫秒兼容属性）。</summary>
        public int DelayMs
        {
            get { return (int)Math.Round(delayTenthMs / 10.0); }
            set { delayTenthMs = DelayUnits.ClampTenthMs(value * 10); }
        }
        /// <summary>延迟（精确毫秒，0.1 ms 步进）。</summary>
        public double DelayMsExact
        {
            get { return delayTenthMs / 10.0; }
            set { delayTenthMs = DelayUnits.FromMsExact(value); }
        }
        public int Volume = 100;           // 进混音矩阵的有效音量 (端点承载时为 100)
        /// <summary>
        /// 批246 (偏音优化 P1-3): 粗步进端点闭环后的数字残差细调 (dB, 严格 ∈ [-6.0, 0.0])。
        /// 仅负向衰减、永不数字提升，由 <see cref="LaneRouting.Build"/> 折入 <c>SinkSpec.Volume</c>。
        /// </summary>
        public double FineTrimDb;
        public bool Mute;
        public int PhysIndex = -1;         // 该设备上的物理声道号; -1 = 由内核按顺序分配
    }

    /// <summary>卡片里的一行 = 该设备的一个物理声道: 接哪个逻辑声道 + 该声道自己的音量。</summary>
    class ChannelSlot
    {
        public string ChannelKey = "";     // "" = 这个物理声道空着 (不出声)
        public int Volume = 100;
    }

    /// <summary>
    /// 一张输出卡片 = **一台设备** (同设备的多路会自动合并成一张)。
    /// <para>Multi=false: 只有一个声道, Slots[0].ChannelKey 就是卡片声道下拉的值。</para>
    /// <para>Multi=true: 声道下拉选"多声道", Slots 按物理声道 p0..pN-1 排列,
    /// 每行各自选逻辑声道并有独立音量条; 卡片主音量 = 设备端点音量。</para>
    /// </summary>
    class OutputCardModel
    {
        public string DeviceId = "";
        int delayTenthMs;
        /// <summary>延迟（单位 0.1 ms，范围 0..20000）。</summary>
        public int DelayTenthMs
        {
            get { return delayTenthMs; }
            set { delayTenthMs = DelayUnits.ClampTenthMs(value); }
        }
        /// <summary>延迟（整毫秒兼容属性）。</summary>
        public int DelayMs
        {
            get { return (int)Math.Round(delayTenthMs / 10.0); }
            set { delayTenthMs = DelayUnits.ClampTenthMs(value * 10); }
        }
        /// <summary>延迟（精确毫秒，0.1 ms 步进）。</summary>
        public double DelayMsExact
        {
            get { return delayTenthMs / 10.0; }
            set { delayTenthMs = DelayUnits.FromMsExact(value); }
        }
        public int Volume = 100;           // 主音量: 写设备端点音量 (端点不可用时回落为增益)
        /// <summary>
        /// 批246 (偏音优化 P1-3): 校准闭环在粗步进端点上留下的数字残差衰减 (dB, ∈ [-6.0, 0.0])。
        /// 用户手动拖动卡片主音量滑条时自动清零，避免隐蔽衰减残留。
        /// </summary>
        public double FineTrimDb;
        public bool Mute;
        public bool Multi;
        /// <summary>
        /// 用户手动增删多声道行后锁定的行数 (0 = 跟随设备物理声道数)。
        /// <para>没有这个字段时 EnsureSlots 每次规范化都把行数拉回设备物理声道数，
        /// 用户点「+」「−」调好的行数会在下一次换设备/加载配置时凭空消失。</para>
        /// </summary>
        public int RowCountOverride;
        public readonly List<ChannelSlot> Slots = new List<ChannelSlot>();
    }
}
