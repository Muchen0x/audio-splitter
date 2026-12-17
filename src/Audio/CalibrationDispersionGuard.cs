using System;
using System.Collections.Generic;

namespace StereoSplitter
{
    /// <summary>
    /// 批211: 离散度守卫对一段测量序列的判定结果。
    /// </summary>
    struct DispersionVerdict
    {
        /// <summary>采用窗口在序列里的起始下标 (之前各段被判为预热残留而丢弃)。</summary>
        public int Start;
        /// <summary>采用窗口的段数。</summary>
        public int Count;
        /// <summary>采用窗口的中位数 (毫秒) —— 这才是这一路的读数。</summary>
        public double LatencyMs;
        /// <summary>采用窗口的极差 (毫秒)。</summary>
        public double SpreadMs;
        /// <summary>判定时看到的"首段偏慢量" (毫秒)。丢弃过前导段时取其中最大的一次。</summary>
        public double DriftMs;
        /// <summary>是否收敛到可信窗口。false = 预热不足, 读数不可信, 调用方必须拒判。</summary>
        public bool Converged;
        /// <summary>说明文案。null = 一切正常; Converged=true 时是提示, false 时是拒判原因。</summary>
        public string Note;
    }

    /// <summary>
    /// 批211: 校准读数的离散度守卫。
    ///
    /// <para><b>它要解决什么</b>: 批210 实机发现蓝牙端点从休眠唤醒后, 第一轮测量给出 560~650ms 的
    /// 假读数, 链路热了才回到约 300ms。原来的做法是"固定预热 2 段 + 取 3 段中位数":
    /// 预热段数是猜的, 猜不准时假读数会混进中位数 —— 3 段里只要有 2 段还在冷态, 中位数就是错的,
    /// 而界面只会显示一个看着正常的数字。批211 把预热加到 3 段, 并补上这个守卫:
    /// 预热够不够不再靠猜, 而是**看读数本身有没有收敛**。</para>
    ///
    /// <para><b>怎么判"还在收敛"</b>: 预热残留的特征是**延迟单调偏大** —— 链路没热时慢, 热了变快,
    /// 而且是前段慢、后段快。随机抖动没有方向。所以判据只认"首段比其后各段的中位数慢超过容差":
    /// 命中就把这一段当预热残留丢掉, 窗口往后滑一格再判; 一直滑到最后一个窗口仍命中, 说明预热
    /// 确实不够 (链路还在收敛), 直接拒判而不是给一个偏大的数。</para>
    ///
    /// <para><b>为什么不自己卡极差</b>: 极差门槛 (10ms) 已经在建议值质量门里, 守卫再卡一遍就是两个
    /// 门槛 —— 历史上正是"状态列说不稳、建议却给了值"这类自相矛盾的来源。守卫只负责**选窗口**与
    /// **判预热**, 窗口选好之后的极差照旧交给那一个门槛。</para>
    ///
    /// <para><b>只丢偏慢的前导段</b>: 首段偏快不是预热残留 (冷链路只会更慢), 所以负向漂移一律不动,
    /// 交给极差门槛按"环境不稳"处理。</para>
    /// </summary>
    static class CalibrationDispersionGuard
    {
        /// <summary>
        /// 首段相对其后各段中位数的偏慢容差 (毫秒)。超过它才把首段当预热残留。
        /// <para>取 25ms: 批210 实测蓝牙冷启动的偏差是 250~350ms 量级, 而正常环境的段间抖动
        /// 在 10ms 以内 (极差门槛就是 10ms)。25ms 落在两者之间 —— 既不会把普通抖动误判成预热
        /// (那会白白丢掉好数据), 也不会漏掉真正的冷启动残留。</para>
        /// </summary>
        public const double DriftToleranceMs = 25.0;

        /// <summary>
        /// 判定一段按时间顺序排列的测量读数。
        /// </summary>
        /// <param name="samples">按时间顺序的全部测量段读数 (毫秒)。</param>
        /// <param name="window">需要连续采用几段 (即"每路测几段"的段数)。</param>
        public static DispersionVerdict Evaluate(IList<double> samples, int window)
        {
            var v = new DispersionVerdict
            {
                Start = 0,
                Count = 0,
                LatencyMs = double.NaN,
                SpreadMs = 0,
                DriftMs = 0,
                Converged = false,
                Note = null
            };
            if (samples == null || samples.Count == 0 || window < 1)
            {
                v.Note = "没有取到可用的测量段";
                return v;
            }

            // 段数不足 window 时退而求其次用全部段: 单段无从判趋势, 直接采信并把极差记 0 ——
            // 这种情况本来就该由上层"读数不足"的路径处理, 守卫不替它下结论。
            int w = Math.Min(window, samples.Count);
            int maxStart = samples.Count - w;
            double worstDrift = 0;
            double lastDrift = 0;

            for (int s = 0; s <= maxStart; s++)
            {
                if (!Usable(samples, s, w))
                {
                    // 窗口里有无效读数: 往后滑也救不回来 (缺口是随机的, 不是预热残留), 直接拒判。
                    v.Note = "测量段里有无效读数, 无法判定是否收敛";
                    return v;
                }
                double drift = HeadDrift(samples, s, w);
                lastDrift = drift;
                if (drift <= DriftToleranceMs)
                {
                    v.Start = s;
                    v.Count = w;
                    v.DriftMs = worstDrift > 0 ? worstDrift : drift;
                    v.LatencyMs = Median(samples, s, w);
                    v.SpreadMs = Range(samples, s, w);
                    v.Converged = true;
                    if (s > 0)
                        v.Note = "前 " + s + " 段仍在预热 (首段最多偏慢 " + worstDrift.ToString("0") +
                            " ms), 已改用其后 " + w + " 段";
                    return v;
                }
                if (drift > worstDrift) worstDrift = drift;
            }

            // 滑到最后一个窗口首段仍然偏慢: 预热确实不够, 链路还在收敛。
            v.Start = maxStart;
            v.Count = w;
            v.DriftMs = lastDrift;
            v.LatencyMs = Median(samples, maxStart, w);
            v.SpreadMs = Range(samples, maxStart, w);
            v.Converged = false;
            v.Note = "预热不足: 链路仍在收敛 (末窗首段仍偏慢 " + lastDrift.ToString("0") +
                " ms), 读数不可信; 请先让该设备出声活动几十秒, 再重测一次";
            return v;
        }

        /// <summary>窗口内是否全是有限值。</summary>
        static bool Usable(IList<double> samples, int start, int count)
        {
            for (int i = start; i < start + count; i++)
            {
                double x = samples[i];
                if (double.IsNaN(x) || double.IsInfinity(x)) return false;
            }
            return true;
        }

        /// <summary>
        /// 首段相对其后各段中位数的偏慢量 (毫秒)。只有 1 段时无从比较, 记 0 (即视为已收敛)。
        /// </summary>
        static double HeadDrift(IList<double> samples, int start, int count)
        {
            if (count < 2) return 0;
            double head = samples[start];
            // 其余各段的中位数: 用中位数而不是均值, 免得后段里一个离群值把基准带偏。
            var rest = new List<double>(count - 1);
            for (int i = start + 1; i < start + count; i++) rest.Add(samples[i]);
            rest.Sort();
            return head - rest[rest.Count / 2];
        }

        static double Median(IList<double> samples, int start, int count)
        {
            var sorted = new List<double>(count);
            for (int i = start; i < start + count; i++) sorted.Add(samples[i]);
            sorted.Sort();
            // 与旧实现一致: 偶数段取上中位 (sorted[count/2])。
            return sorted[sorted.Count / 2];
        }

        /// <summary>批265 (O9): 蓝牙端点未收敛时触发自动补测 1 轮的最小首段偏慢量 (ms)。</summary>
        public const double ColdStartRetryMinDriftMs = 50.0;
        /// <summary>批265 (O9): 非蓝牙端点（如休眠功放/DAC）触发自动补测 1 轮的最小首段偏慢量 (ms)。</summary>
        public const double GeneralColdStartRetryMinDriftMs = 100.0;

        /// <summary>
        /// 批265 (O9): 判定单轮测量未收敛时是否属于冷启动收敛残留、应自动补测 1 轮。
        /// <para>只在 <see cref="DispersionVerdict.Converged"/> 为 false 且样本 ≥2 段、且首段偏慢量
        /// 达到对应阈值（蓝牙 ≥50ms / 其它 ≥100ms）时返回 true；已收敛或随机无方向抖动返回 false。</para>
        /// </summary>
        public static bool ShouldAutoRetryColdStart(DispersionVerdict verdict, bool isBluetooth)
        {
            if (verdict.Converged || verdict.Count < 2) return false;
            if (double.IsNaN(verdict.DriftMs) || double.IsInfinity(verdict.DriftMs)) return false;
            double threshold = isBluetooth ? ColdStartRetryMinDriftMs : GeneralColdStartRetryMinDriftMs;
            return verdict.DriftMs >= threshold;
        }

        /// <summary>批265 (O9): 生成冷启动自动补测后的说明文案（叠加于次轮守卫说明之前）。</summary>
        public static string FormatColdStartRetryNote(double firstRoundDriftMs, DispersionVerdict secondVerdict)
        {
            string head = "首轮检测到冷启动收敛残留 (首段偏慢 " + firstRoundDriftMs.ToString("0") +
                " ms)，已自动补测 1 轮";
            if (secondVerdict.Converged)
            {
                if (string.IsNullOrEmpty(secondVerdict.Note)) return head + "并已收敛";
                return head + "并已收敛；" + secondVerdict.Note;
            }
            if (string.IsNullOrEmpty(secondVerdict.Note)) return head + "但仍未收敛";
            return head + "；" + secondVerdict.Note;
        }

        static double Range(IList<double> samples, int start, int count)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            for (int i = start; i < start + count; i++)
            {
                double x = samples[i];
                if (x < lo) lo = x;
                if (x > hi) hi = x;
            }
            return hi - lo;
        }
    }
}
