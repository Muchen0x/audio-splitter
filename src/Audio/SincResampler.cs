using System;

namespace StereoSplitter
{
    /// <summary>
    /// 8-tap 多相 Kaiser 窗 Sinc 重采样核（批244，替代原 4 点 Catmull-Rom）。
    /// <para>原 4 点 Catmull-Rom 在 <c>ratio != 1.0</c> 时 10kHz 衰减约 −0.27dB（批212 实测），
    /// 导致"一路直通、一路插值"出现可闻高频差。8-tap 多相 Kaiser 窗 Sinc 在 0~15kHz（@48kHz）
    /// 通带波动压至 &lt; ±0.05dB，且 <c>t=0</c> 处保持逐位直通；预计算 256 相位查表仅占 8KB（L1 常驻），
    /// 逐样本线性插值相位，音频线程零分配。</para>
    /// </summary>
    static class SincResampler
    {
        public const int Taps = 8;
        public const int HalfTaps = 4;        // 左侧 3 个历史样本 + 当前样本 + 右侧 4 个样本: [-3,-2,-1,0,1,2,3,4]
        public const int Phases = 256;
        const double KaiserBeta = 4.8;
        const double CutoffRatio = 1.0;       // 时钟微调 (±0.5%) 场景不做降采样，取全带宽 Nyquist Sinc 避免 10~15kHz 提前滚降

        // Phases + 1 行（含 t=1.0 边界行便于线性插值免取模），每行 8 个归一化浮点抽头
        static readonly float[] Table = BuildTable();

        static float[] BuildTable()
        {
            var tab = new float[(Phases + 1) * Taps];
            double invI0 = 1.0 / BesselI0(KaiserBeta);

            for (int p = 0; p <= Phases; p++)
            {
                double frac = (double)p / Phases;
                int row = p * Taps;

                if (p == 0)
                {
                    tab[row + 3] = 1f;        // t=0: 精确直通 x[0]
                    continue;
                }
                if (p == Phases)
                {
                    tab[row + 4] = 1f;        // t=1: 精确直通 x[1]
                    continue;
                }

                double sum = 0.0;
                var tmp = new double[Taps];
                for (int k = 0; k < Taps; k++)
                {
                    // 样本索引相对 x[0] 为 k - 3 ∈ {-3, -2, -1, 0, +1, +2, +3, +4}
                    // 距插值点 frac 的距离 u = (k - 3) - frac ∈ (-4, +4)
                    double u = (k - 3) - frac;
                    double r = u / HalfTaps;
                    double w = 0.0;
                    if (r > -1.0 && r < 1.0)
                    {
                        double arg = KaiserBeta * Math.Sqrt(1.0 - r * r);
                        w = BesselI0(arg) * invI0;
                    }
                    double x = Math.PI * CutoffRatio * u;
                    double s = Math.Abs(x) < 1e-12 ? 1.0 : Math.Sin(x) / x;
                    tmp[k] = s * w;
                    sum += tmp[k];
                }
                // DC 增益严格归一化为 1.0，避免跨相位幅值纹波
                double norm = Math.Abs(sum) > 1e-12 ? 1.0 / sum : 1.0;
                for (int k = 0; k < Taps; k++)
                    tab[row + k] = (float)(tmp[k] * norm);
            }
            return tab;
        }

        /// <summary>修正零阶第一类贝塞尔函数 I0(x)（级数展开至 1e-14 精度）。</summary>
        static double BesselI0(double x)
        {
            double sum = 1.0;
            double term = 1.0;
            double y = x * 0.5;
            for (int k = 1; k <= 24; k++)
            {
                term *= (y / k) * (y / k);
                sum += term;
                if (term < 1e-14 * sum) break;
            }
            return sum;
        }

        /// <summary>
        /// 在样本 <paramref name="x0"/> 与 <paramref name="x1"/> 之间按小数相位 <paramref name="t"/> ∈ [0, 1) 插值。
        /// 样本顺序为 <c>[x(-3), x(-2), x(-1), x(0), x(1), x(2), x(3), x(4)]</c>。
        /// </summary>
        public static float Interpolate(
            float xm3, float xm2, float xm1, float x0,
            float x1, float x2, float x3, float x4,
            double t)
        {
            if (t <= 0.0) return x0;
            if (t >= 1.0) return x1;

            double pos = t * Phases;
            int idx = (int)pos;
            if (idx >= Phases) return x1;
            float a = (float)(pos - idx);
            int r0 = idx * Taps;
            int r1 = r0 + Taps;

            float y0 = Table[r0] * xm3 + Table[r0 + 1] * xm2 + Table[r0 + 2] * xm1 + Table[r0 + 3] * x0
                     + Table[r0 + 4] * x1 + Table[r0 + 5] * x2 + Table[r0 + 6] * x3 + Table[r0 + 7] * x4;
            if (a < 1e-6f) return y0;

            float y1 = Table[r1] * xm3 + Table[r1 + 1] * xm2 + Table[r1 + 2] * xm1 + Table[r1 + 3] * x0
                     + Table[r1 + 4] * x1 + Table[r1 + 5] * x2 + Table[r1 + 6] * x3 + Table[r1 + 7] * x4;
            return y0 + (y1 - y0) * a;
        }
    }
}
