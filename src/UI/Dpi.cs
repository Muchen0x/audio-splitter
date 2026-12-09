using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StereoSplitter
{
    /// <summary>
    /// 设计像素 ↔ 实际像素换算 (DPI 适配的唯一入口)。
    ///
    /// <para><b>为什么需要</b>: 界面尺寸全是按 96 DPI 的设计值写死的 (15px 留白、6px 圆角、
    /// 1px 边框、22px 图标)。进程声明 DPI 感知后, 125% 缩放下 GDI 按 120 DPI 绘制 ——
    /// 若几何还按 96 的像素值摆, 控件就比字体小一圈, 文字被裁。所以凡是"写死的像素"
    /// 都要经 <see cref="S"/> / <see cref="F"/> 换算。</para>
    ///
    /// <para><b>谁需要过换算</b>: 构造期设置的 Bounds 由 WinForms 的 AutoScale 自动缩放,
    /// 不必再乘; 需要乘的是 ① 运行时重排 (Load/Resize 里的布局方法) ② 动态创建的控件
    /// (输出卡片、弹层里的行) ③ 自绘里的线宽 / 圆角 / 内边距 / 图标尺寸。</para>
    ///
    /// <para><b>批224 起支持运行中变更</b>: 进程声明 Per-Monitor V2 后, 改系统缩放或把窗口
    /// 拖到不同缩放的显示器, Windows 会给每个顶层窗口发 <c>WM_DPICHANGED</c>。收到后由
    /// <see cref="OnDpiChanged"/> 更新 factor 并重放缩放。原来 factor 只在启动时定一次、
    /// ScaleForm 只缩一次 (ConditionalWeakTable), 那种 one-shot 模型无法响应运行期变化。</para>
    /// </summary>
    internal static class Dpi
    {
        static float factor = 1f;

        /// <summary>当前缩放系数 (100% = 1, 125% = 1.25)。</summary>
        internal static float Factor { get { return factor; } }

        /// <summary>WM_DPICHANGED: wParam 低 16 位 = 新 DpiX, lParam = 建议的新窗口矩形。</summary>
        internal const int WM_DPICHANGED = 0x02E0;

        [StructLayout(LayoutKind.Sequential)]
        struct DpiRect { public int Left, Top, Right, Bottom; }

        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        /// <summary>
        /// 按系统 DPI 定一次系数。必须在进程声明 DPI 感知 (见 Program.SetDpiAwareness) 之后调用,
        /// 否则拿到的总是 96 (系统会把 unaware 进程骗成 100%)。
        /// </summary>
        internal static void Init()
        {
            float f;
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    f = g.DpiX / 96f;
            }
            catch { f = 1f; }
            if (f < 1f) f = 1f;
            factor = f;
            ScaleForDpi(factor);
        }

        /// <summary>
        /// 运行中把系数改到 <paramref name="f"/> 并重算所有静态尺寸阈值。幂等: 从设计常量重算,
        /// 不依赖上一次的结果, 所以反复在 100% ↔ 125% 之间切换不会累积误差。
        /// </summary>
        internal static void ApplyFactor(float f)
        {
            if (float.IsNaN(f) || float.IsInfinity(f)) return;
            if (f < 1f) f = 1f;
            if (Math.Abs(f - factor) < 0.0001f) return;
            factor = f;
            ScaleForDpi(factor);
        }

        static void ScaleForDpi(float f)
        {
            StereoSplitter.Model.CardGrid.ScaleForDpi(f);
            OutputCardControl.ScaleForDpi(f);
        }

        /// <summary>每个窗体已应用的缩放系数。存值而非只存标记, 才能按 ratio 增量重缩放。</summary>
        sealed class FormScaleState { internal float Applied; }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form, FormScaleState> scaledForms =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Form, FormScaleState>();

        /// <summary>
        /// 把一个"按 96 DPI 摆好的"窗体整体放大。首次调用放在 Load 里; 之后 DPI 变化时
        /// <see cref="OnDpiChanged"/> 会再调用, 按 新factor/旧factor 增量缩放。
        /// <para>只缩放已存在的控件与字体; 顶层窗口的外框尺寸要自己补 —— <c>Scale</c> 只缩放
        /// 客户区里的控件, 不给窗口本身加倍, 不补的话内容会溢出右缘/下缘。</para>
        /// </summary>
        internal static void ScaleForm(Form f)
        {
            if (f == null) return;
            FormScaleState st;
            if (!scaledForms.TryGetValue(f, out st))
            {
                st = new FormScaleState { Applied = 1f };
                scaledForms.Add(f, st);
            }
            if (Math.Abs(factor - st.Applied) < 0.0001f) return;

            float ratio = factor / st.Applied;
            Size before = f.Size;
            f.Scale(new SizeF(ratio, ratio));
            // 用当前 Size(而不是设计尺寸)按 ratio 补外框: 用户手动拉过窗口大小后,
            // 系统建议矩形与"设计尺寸×factor"已经不同, 不能把它覆盖掉。
            f.Size = new Size((int)Math.Round(before.Width * ratio),
                              (int)Math.Round(before.Height * ratio));
            st.Applied = factor;
        }

        /// <summary>
        /// 顶层窗口处理 WM_DPICHANGED 的公共部分: 更新全局系数、按系统建议矩形移动窗口、
        /// 把窗体及其子控件增量缩放到新系数。各窗体在 WndProc 里调用后, 还需重排自己的
        /// 运行时布局 (标题栏、分隔条、卡片栅格等)。返回 true 表示消息已消费。
        /// </summary>
        internal static bool OnDpiChanged(Form f, IntPtr wParam, IntPtr lParam)
        {
            if (f == null) return false;
            long wp = wParam.ToInt64();
            int dpi = (int)(wp & 0xFFFF);
            if (dpi <= 0) return false;

            ApplyFactor(dpi / 96f);
            try
            {
                var r = (DpiRect)Marshal.PtrToStructure(lParam, typeof(DpiRect));
                SetWindowPos(f.Handle, IntPtr.Zero, r.Left, r.Top,
                    r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE);
            }
            catch { }
            ScaleForm(f);
            return true;
        }

        /// <summary>
        /// 供各窗体 WndProc 一行接入: 只处理 WM_DPICHANGED, 其余消息交给 base。
        /// <paramref name="relayout"/> 在缩放完成后调用, 由窗体重排运行时布局
        /// (标题栏、分隔条、卡片栅格等)。返回 true 表示该消息已消费。
        /// </summary>
        internal static bool HandleDpiChanged(Form f, ref Message m, Action relayout)
        {
            if (m.Msg != WM_DPICHANGED) return false;
            if (OnDpiChanged(f, m.WParam, m.LParam) && relayout != null) relayout();
            m.Result = IntPtr.Zero;
            return true;
        }

        /// <summary>设计像素 → 实际像素 (取整)。</summary>
        internal static int S(int v) { return (int)Math.Round(v * factor); }

        /// <summary>设计像素 → 实际像素 (浮点, 给线宽 / 圆弧 / 字形笔画用)。</summary>
        internal static float F(float v) { return v * factor; }
    }
}
