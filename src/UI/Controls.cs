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

namespace StereoSplitter
{
    /// <summary>
    /// 批131: 窗口缩放期间给整棵子树开 <see cref="WS_EX_COMPOSITED"/> —— 系统把顶层窗
    /// 与所有子控件 (自绘面板、原生 TextBox/ListView、自绘滑条覆盖层) 自底向上合成到
    /// 一层缓冲再统一上屏, 消除缩放时各 HWND 逐个擦背景重绘造成的闪帧。
    /// <para>批134: 改为 CreateParams 创建时常开。运行时 SetWindowLong 改 ExStyle 只改了
    /// 样式位, DWM 的合成管线并不会立即重建 —— 探针读得到 True, 快速缩放时却仍是逐 HWND
    /// 直写屏幕 (用户看到滚动条/日志文字闪)。创建时置位才能真正启用合成双缓冲。
    /// 合成是逐帧上屏 (实时渲染), 不冻结子控件 —— 批133 的 WM_SETREDRAW 冻结已撤销。</para>
    /// </summary>
    static class ResizeFlickerGuard
    {
        const int GWL_EXSTYLE = -20;
        internal const int WS_EX_COMPOSITED = 0x02000000;

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
        const uint RDW_INVALIDATE = 0x0001, RDW_ERASE = 0x0004,
                   RDW_ALLCHILDREN = 0x0080, RDW_UPDATENOW = 0x0100;

        static int GetStyle(IntPtr h)
        {
            return IntPtr.Size == 8 ? (int)GetWindowLongPtrW(h, GWL_EXSTYLE) : GetWindowLongW(h, GWL_EXSTYLE);
        }

        static void SetStyleBits(IntPtr h, int value)
        {
            if (IntPtr.Size == 8) SetWindowLongPtrW(h, GWL_EXSTYLE, (IntPtr)value);
            else SetWindowLongW(h, GWL_EXSTYLE, value);
        }

        /// <summary>
        /// 批134: 合成位已由三个窗口的 CreateParams 在 HWND 创建时置上, 这里不再运行时改
        /// (SetWindowLong 动态置位不会让 DWM 重建合成管线, 样式位 True 但仍是逐帧直写)。
        /// 保留 Begin/End 只为三窗口缩放消息配对计数, 不再改样式。
        /// </summary>
        public static bool Begin(IntPtr h) { return false; }
        public static bool End(IntPtr h) { return false; }

        /// <summary>
        /// 批152: 最小化恢复后短暂摘掉/挂回合成位, 强制走一次普通逐 HWND 绘制。
        /// 注意这不用于缩放防闪 (批134 已证实动态改对防闪无效), 只用于恢复帧补背景。
        /// </summary>
        public static void SetComposited(IntPtr h, bool on)
        {
            if (h == IntPtr.Zero) return;
            int style = GetStyle(h);
            int want = on ? (style | WS_EX_COMPOSITED) : (style & ~WS_EX_COMPOSITED);
            if (want != style) SetStyleBits(h, want);
        }

        /// <summary>
        /// 批157: 显隐/恢复帧的整窗补刷 (三个自绘窗口共用)。合成位常开时 DWM 只合成子控件,
        /// 父窗背景的 WM_PAINT 会被跳过 —— 标题栏一条或整片空白透出后面的窗口。短暂摘掉
        /// 合成位走一次普通逐 HWND 绘制, 再挂回去。只在显隐/恢复这种低频时机调用, 不用于
        /// 缩放过程中的逐帧防闪 (批134 已证实动态改样式对防闪无效)。
        /// </summary>
        public static void ForceFullRepaint(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            SetComposited(h, false);
            RedrawWindow(h, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
            SetComposited(h, true);
        }

        /// <summary>探针读: 当前是否处于合成绘制状态。</summary>
        public static bool IsComposited(IntPtr h)
        {
            return h != IntPtr.Zero && (GetStyle(h) & WS_EX_COMPOSITED) != 0;
        }
    }

    /// <summary>
    /// 滚轮路由: 下拉框/数字框自己不吃滚轮, 而是把消息转给外层的 AutoScroll 容器。
    /// <para>以前这里是直接 return —— 值确实没被改, 但滚动链也在控件上断了: 鼠标滑过卡片上的
    /// 下拉或延迟框时, 输出卡片列表就滚不动, 得先把鼠标挪到空白处。这里改成转发,
    /// 控件自身依旧不改值, 滚动却照常发生。</para>
    /// </summary>
    static class WheelRouting
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public const int WM_MOUSEWHEEL = 0x020A;

        /// <summary>
        /// 把滚轮转给最近一个「开了 AutoScroll 且当前真的能滚」的容器。
        /// <para>找到就滚它并返回 true; 找不到返回 false (调用方自行决定怎么处理)。</para>
        /// </summary>
        public static bool ForwardToScroller(Control self, Message m)
        {
            for (Control p = self.Parent; p != null; p = p.Parent)
            {
                if (!p.IsHandleCreated) continue;
                ScrollableControl sc = p as ScrollableControl;
                if (sc != null && sc.AutoScroll && sc.VerticalScroll.Visible)
                {
                    SendMessage(p.Handle, m.Msg, m.WParam, m.LParam);
                    return true;
                }
            }
            return false;
        }

        /// <summary>把滚轮转给最近的「AutoScroll 且能滚」的容器; 找不到就交给直接父窗口继续冒泡。</summary>
        public static void Forward(Control self, Message m)
        {
            if (ForwardToScroller(self, m)) return;

            Control nearest = null;
            for (Control p = self.Parent; p != null; p = p.Parent)
                if (p.IsHandleCreated) { nearest = p; break; }

            if (nearest != null)
                SendMessage(nearest.Handle, m.Msg, m.WParam, m.LParam);   // 交给父窗口按默认规则冒泡
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(System.Drawing.Point p);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
        const uint GA_ROOT = 2;

        /// <summary>
        /// 这条滚轮消息是否落在一个打开的下拉弹层上 (弹层自己的窗口, 或光标压在弹层上)。
        /// <para><b>为什么需要它</b>: VolumeWheelRouter / WheelByCursorRouter 两个全局过滤器按
        /// 「光标下的控件」找滚轮的去向, 而弹层 (<see cref="ComboPopup"/>) 是独立窗口,
        /// 不在主窗体控件树里 —— 弹层开着时, 过滤器会拿消息坐标在弹层<b>底下</b>找到音量滑条 /
        /// 卡片区, 把滚轮改投出去并吞掉: 弹层列表收不到, 底下的卡片却滚走了 ("滚轮穿透")。
        /// 两个过滤器开头都先查这一条, 命中就放行 —— 消息会按系统路由到达弹层或下拉本体,
        /// 那两条路各自都把滚轮交给弹层列表。</para>
        /// </summary>
        public static bool OverOpenComboPopup(Message m)
        {
            // 消息的目标窗口本身就是弹层/弹层列表 (Win10+ 默认按光标位置投递)
            if (IsPopupWindow(m.HWnd)) return true;
            // 消息被投给了焦点窗口 —— 用消息自带的屏幕坐标判断光标是否压在弹层上
            long lp = m.LParam.ToInt64();
            var at = new System.Drawing.Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            return IsPopupWindow(WindowFromPoint(at));
        }

        static bool IsPopupWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            for (Control c = Control.FromChildHandle(hwnd); c != null; c = c.Parent)
                if (c is ComboPopup || c is ComboRowList) return true;
            return false;
        }

        /// <summary>
        /// 这条滚轮消息是否落在自绘菜单浮层上 (<see cref="SettingsFlyout"/> 及其子菜单、
        /// 以及任何 <see cref="ToolStripDropDown"/>)。
        /// <para><b>为什么需要它 (批196)</b>: 浮层是非激活窗口 (ShowWithoutActivation), 焦点
        /// 始终留在主窗体 —— Windows 把 WM_MOUSEWHEEL 投递给<b>焦点窗口</b>而不是光标下的窗口。
        /// 于是下面两个过滤器按消息坐标在浮层<b>底下</b>找到卡片区/日志框, 把滚轮改投过去:
        /// 光标明明停在浮层上, 滚的却是底下的卡片列表 ("滚轮穿透")。点击不受影响, 因为鼠标
        /// 消息按位置投递, 只有滚轮走焦点。</para>
        /// <para>处置是<b>吞掉</b>而不是放行: 放行的话消息仍会派发给焦点窗口 (主窗体), 照样滚
        /// 底下。浮层内容固定、没有可滚区域 (设置浮层 6 行 / 子菜单项数有限), 吞掉是正确语义。</para>
        /// <para>提示气泡 (<see cref="RoundedTipForm"/>) 也算浮层的一部分: 它铺在浮层/子菜单上
        /// (条目说明), 命中它时若不吞, 滚轮同样会穿到下面的卡片区 (批196 探针实测到过)。</para>
        /// </summary>
        public static bool OverMenuFlyout(Message m)
        {
            if (IsMenuWindow(m.HWnd)) return true;
            // 消息被投给了焦点窗口时, 用消息自带的屏幕坐标判断光标压在浮层上
            long lp = m.LParam.ToInt64();
            var at = new System.Drawing.Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            return IsMenuWindow(WindowFromPoint(at));
        }

        static bool IsMenuWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            // 浮层本身就是顶层窗口: 先拿到根窗口再映射回控件 (hosted 内容的父链不一定通)
            IntPtr root = GetAncestor(hwnd, GA_ROOT);
            Control c = Control.FromHandle(root != IntPtr.Zero ? root : hwnd);
            if (c is ToolStripDropDown || c is RoundedTipForm) return true;
            // 兜底: 从命中窗口沿父链向上找
            for (Control p = Control.FromChildHandle(hwnd); p != null; p = p.Parent)
                if (p is ToolStripDropDown || p is RoundedTipForm) return true;
            return false;
        }
    }

    /// <summary>
    /// 焦点虚线框抑制: WinForms 的按钮 / 复选框 / 下拉框拿到焦点就画一圈虚线焦点框,
    /// 鼠标点一下也留一个, 满屏虚线框很难看。
    /// <para>做法是截掉系统"显示焦点框"的 UI 状态请求 (WM_UPDATEUISTATE / UISF_HIDEFOCUS),
    /// 让 ShowFocusCues 永远返回 false。键盘用户看的是控件自己的高亮/边框, 不需要这圈虚线。</para>
    /// </summary>
    static class FocusCue
    {
        public const int WM_UPDATEUISTATE = 0x0129;
        const int UISF_HIDEFOCUS = 0x0001;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>把"要显示焦点框"的请求改写成"继续隐藏", 再交给基类处理。</summary>
        public static void Suppress(ref Message m)
        {
            long wp = m.WParam.ToInt64();
            int action = (int)(wp & 0xFFFF);          // 低 16 位 = 要改哪一位
            int state = (int)((wp >> 16) & 0xFFFF);   // 高 16 位 = 改成的值
            if (action == UISF_HIDEFOCUS && (state & UISF_HIDEFOCUS) == 0)
                m.WParam = new IntPtr((UISF_HIDEFOCUS << 16) | UISF_HIDEFOCUS);
        }

        /// <summary>句柄刚建好时先置成隐藏, 免得第一次点击前就带着焦点框。</summary>
        public static void HideNow(Control c)
        {
            if (c == null || !c.IsHandleCreated) return;
            SendMessage(c.Handle, WM_UPDATEUISTATE, new IntPtr((UISF_HIDEFOCUS << 16) | UISF_HIDEFOCUS), IntPtr.Zero);
        }
    }

    /// <summary>
    /// 双缓冲的 FlowLayoutPanel (卡片区)。
    /// <para>原生 FlowLayoutPanel 的 AutoScroll 在滚动/缩放时是一格一格擦背景再画子控件,
    /// 卡片一多就能看到整片闪白; 开双缓冲后整帧一次性贴上去, 滚动和缩放明显顺。</para>
    /// </summary>
    class BufferedFlowPanel : FlowLayoutPanel
    {
        /// <summary>
        /// 滚动位置/范围变了 (滚轮、拖原生滚动条、内容增删触发的布局)。卡片区壳
        /// (<see cref="CardScrollShell"/>) 拿它重绘自绘细条 —— ScrollableControl
        /// 没有现成的滚动通知事件。
        /// </summary>
        public event EventHandler ScrollChanged;

        public BufferedFlowPanel()
        {
            // DoubleBuffered 是 protected, 只能在子类里开
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // WM_VSCROLL (拖原生条/转发) / WM_HSCROLL (横向) / WM_MOUSEWHEEL (滚轮)
            // —— 三条路径都会变滚动位置 (批95: 横向滑条也要跟着刷新)
            if (m.Msg == 0x115 || m.Msg == 0x114 || m.Msg == 0x20A)
            {
                var h = ScrollChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>点完不留虚线焦点框的按钮。</summary>
    class NoCueButton : Button
    {
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FocusCue.HideNow(this);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == FocusCue.WM_UPDATEUISTATE) FocusCue.Suppress(ref m);
            base.WndProc(ref m);
        }
    }

    /// <summary><see cref="RoundButton"/> 可以画的自绘符号 (不依赖字体)。</summary>
    enum ButtonGlyph { None, Plus, Minus, Nut, SquarePlus, Cross, Refresh, TriangleDown, TriangleRight, More, LogOn, LogOff, Tray }

    /// <summary>
    /// 自绘圆角矩形按钮。
    ///
    /// <para><b>为什么另起一个类而不给 NoCueButton 加个开关</b>：原生 Button 的外框与圆角由系统
    /// 窗口类绘制（FlatStyle 只有 System/Standard/Flat 三档，圆角做不了，底色也只能取系统色）。
    /// 要"圆角 + 按状态换底色"就必须接管整块绘制（<c>UserPaint</c>）。做成开关的话，
    /// "哪些按钮是圆角"会散落在各处调用点上；分成两个类，看类型就知道。</para>
    ///
    /// <para><b>只接管绘制</b>：Click、DialogResult、Enabled、键盘 Space/Enter 这些语义全部沿用
    /// <see cref="Button"/>，所以替换原生按钮不会改变任何交互行为。</para>
    /// </summary>
    class RoundButton : Button
    {
        static readonly Color DefaultFill = Color.FromArgb(0, 120, 215);

        Color fill = DefaultFill;
        Color fillDisabled = Color.Empty;
        Color borderColor = Color.Empty;
        Color textColor = Color.White;
        int radius = NoFocusSplitContainer.WindowRadiusPx;   // 与窗口圆角同一弧度 (批96)
        bool hot, pressed;
        ButtonGlyph glyph = ButtonGlyph.None;
        int glyphRadius = Dpi.S(8);
        float glyphThickness = Dpi.F(2.8f);
        bool outline;

        public RoundButton()
        {
            // UserPaint: 不走系统按钮绘制。少了它, 下面的 SetStyle 与 OnPaint 都不会生效
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            // 系统按钮类会在客户区最外一圈补自己的"主题边框"(125% 缩放下最明显, 深灰 #C8C8C8),
            // 圆角外那四个方角正好把它露出来 —— 看着就是"两个边框"。
            // Flat + BorderSize=0 让它别画, 再由 OnPaint 先铺满父容器底色, 那一圈就没东西可露。
            // 早期版本还额外用 Region 把窗口裁成圆角、并把描边内缩 2px —— 代价是按钮的**可见框
            // 比控件小一圈**(130×35 的按钮只有 126×31 的框), 与旁边"框就是控件边界"的下拉框
            // 并排时差 4px, 一眼就看出按钮缩在里头。现在改成填满 + 描边贴边(见 OnPaint),
            // 框与控件同尺寸, 两者的框可以逐像素重合。
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
        }

        /// <summary>常态底色。悬停/按下的派生色由它算出来，不用再给两套。</summary>
        public Color FillColor
        {
            get { return fill; }
            set { if (fill != value) { fill = value; Invalidate(); } }
        }

        /// <summary>
        /// 禁用态底色。<c>Color.Empty</c> (默认) = 按 <see cref="FillColor"/> 与白混合，即普通的
        /// "不可点"观感；过渡态（启动中 / 正在停止）需要显式给色，否则会被混成接近白底、文字发虚。
        /// </summary>
        public Color FillDisabled
        {
            get { return fillDisabled; }
            set { if (fillDisabled != value) { fillDisabled = value; Invalidate(); } }
        }

        public Color TextColor
        {
            get { return textColor; }
            set { if (textColor != value) { textColor = value; Invalidate(); } }
        }

        /// <summary>
        /// 描边色。<c>Color.Empty</c> (默认) = 按底色自动加深一档；需要与旁边的控件（比如
        /// <see cref="RoundedCombo"/> 的 #CBD0D8 边框）看起来是一对时，显式给同一个值。
        /// </summary>
        public Color BorderColor
        {
            get { return borderColor; }
            set { if (borderColor != value) { borderColor = value; Invalidate(); } }
        }

        /// <summary>圆角半径。默认 6，与 <see cref="RoundedCombo"/> 本体同一个值。</summary>
        public int CornerRadius
        {
            get { return radius; }
            set { if (radius != value) { radius = value; Invalidate(); } }
        }

        /// <summary>
        /// 自绘符号。<c>None</c> 时照常画 <see cref="Control.Text"/>。
        /// <para>图标不走字体: 字体画出的「+」粗细是字号的函数, 想加粗只能放大字号 —— 而 30px 高的
        /// 按钮里放到 20pt 就已经顶到上下边缘被裁。自绘两条线则尺寸与线宽各自独立。</para>
        /// </summary>
        public ButtonGlyph Glyph
        {
            get { return glyph; }
            set { if (glyph != value) { glyph = value; Invalidate(); } }
        }

        /// <summary>符号的臂长 (从中心到端点, 像素)。默认 8 → 16×16 的十字。</summary>
        public int GlyphRadius
        {
            get { return glyphRadius; }
            set { if (glyphRadius != value) { glyphRadius = value; Invalidate(); } }
        }

        /// <summary>符号线宽 (像素)。默认 2.8。</summary>
        public float GlyphThickness
        {
            get { return glyphThickness; }
            set { if (glyphThickness != value) { glyphThickness = value; Invalidate(); } }
        }

        /// <summary>
        /// 描边样式：底色留白，只让边框和文字着色。
        /// <para>悬停/按下的着色也换成往边框色里混（而不是混黑）—— 白底混黑会发灰，
        /// 与蓝色或红色的描边放在一起像"脏了"。</para>
        /// </summary>
        public bool Outline
        {
            get { return outline; }
            set { if (outline != value) { outline = value; Invalidate(); } }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FocusCue.HideNow(this);          // 自绘本来就不画虚线框, 这句是防系统在别处补一刀
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == FocusCue.WM_UPDATEUISTATE) FocusCue.Suppress(ref m);
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

            // 圆角外那几个角要补成父容器底色, 否则会露出方角白块 (与 RoundedCombo.OnPaint 同一手法)。
            // 这一笔同时负责盖掉系统按钮类画在客户区最外一圈的主题边框 —— 整块铺满,
            // 后面画的圆角本体再压上去, 第 0 行/列不会露出 #C8C8C8。
            if (Parent != null)
                using (var b = new SolidBrush(Parent.BackColor))
                    g.FillRectangle(b, ClientRectangle);

            Color c = Enabled
                ? fill
                : (fillDisabled.IsEmpty ? Blend(fill, Color.White, 0.55f) : fillDisabled);
            if (Enabled && (pressed || hot))
            {
                // 描边按钮往边框色里混 (浅蓝/浅红底), 实心按钮照旧混黑压暗
                Color tint = (outline && !borderColor.IsEmpty) ? borderColor : Color.Black;
                c = Blend(c, tint, pressed ? 0.16f : 0.07f);
            }

            // 描边: 显式给了就跟它走 (白底按钮靠这条与下拉框对齐), 否则按底色加深一档 ——
            // 纯色块在白底上边界发糊, 浅色的「+」尤其明显
            Color edge = borderColor.IsEmpty ? Blend(c, Color.Black, 0.12f) : borderColor;
            float edgeFade = outline ? 0.30f : 0.45f;   // 描边时边框就是主体, 别淡到看不见
            if (!Enabled && !borderColor.IsEmpty) edge = Blend(edge, Color.White, edgeFade);
            // 描边按钮的悬停/按下: 边框统一成卡片浅灰之后, 往边框色里混已经看不出来了
            // (浅灰 7% 的色差 ≈ 2), 所以改成把边框本身压深一档 —— 与 RoundedCombo 的
            // "悬停加深"同一套反馈, 白色底不脏。
            else if (outline && Enabled && (hot || pressed))
                edge = Blend(edge, Color.Black, pressed ? 0.28f : 0.18f);

            // 填充与描边走同一条圆角路径, 一并做抗锯齿。
            // <para><b>描边贴到最外圈</b>: 笔心落在 0.5, 1px 的边正好占满第 0 行/列与第
            // W-1/H-1 行/列, 于是按钮的**可见框 = 控件大小**, 与旁边的 RoundedCombo
            // (框就是控件边界) 能逐像素重合。此前描边内缩 2px, 按钮的框比下拉小一圈,
            // 同一行并排放着, 一眼看出按钮"缩在里头"。</para>
            // <para>贴边的前提是**不能再用 Region 裁圆角**: Region 是像素级硬裁, 圆角处
            // 会把描边外缘那圈抗锯齿像素按格切掉, 1px 的弧线立刻变成断续的虚线点
            // (蓝描边 8 倍放大时很明显)。不裁的代价是圆角外四个方角仍在窗口内, 由开头
            // 铺的父容器底色盖住 —— 与 RoundedCombo 同一手法, 同一个视觉结果。</para>
            if (Width > 4 && Height > 4)
            {
                // 批100: 可见外缘弧与卡片/下拉/数字壳同一套半像素对齐 —— 填充半径 radius
                // 落在 (0,0,W,H), 描边半径同为 radius 但落在 (0.5,0.5,W-1,H-1), 1px 笔
                // 居中后外缘比填充多 0.5px, 这正是 RoundedCombo/OutputCard 的公式。
                // 此前 body 用 radius-1、描边 radius-1.5, 可见弧比它们小 1px。
                int r = Math.Max(1, radius);
                using (var bodyPath = UiDraw.RoundRect(new Rectangle(0, 0, Width, Height), r))
                using (var edgePath = UiDraw.RoundRect(
                    new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), r))
                {
                    using (var b = new SolidBrush(c))
                        g.FillPath(b, bodyPath);
                    using (var p = new Pen(edge))
                        g.DrawPath(p, edgePath);
                }
            }

            // 文字色: 只有在"自动淡化成的禁用态"里才跟着变浅。显式给了 FillDisabled 的
            // (实心过渡态 / 图标按钮) 说明配色是特意定的, 再淡化会把深色字也洗白。
            // 描边样式没有"禁用底色", 淡化幅度要跟边框一致 (0.30), 否则边淡字深看着别扭。
            Color ink = (Enabled || !fillDisabled.IsEmpty)
                ? textColor
                : Blend(textColor, Color.White, outline ? 0.30f : 0.20f);

            if (glyph != ButtonGlyph.None)
            {
                DrawGlyph(g, ink);
                return;
            }

            TextRenderer.DrawText(g, Text, Font, ClientRectangle,
                ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis);
        }

        /// <summary>
        /// 画图标符号。中心取 (W-1)/2 —— 像素坐标里 0..W-1 的中点是 (W-1)/2，
        /// 用 W/2 会让奇数宽的线整体右下偏半像素。
        /// </summary>
        void DrawGlyph(Graphics g, Color ink)
        {
            float cx = (Width - 1) / 2f;
            float cy = (Height - 1) / 2f;

            using (var p = new Pen(ink, glyphThickness))
            {
                p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                if (glyph == ButtonGlyph.Plus)
                {
                    g.DrawLine(p, cx - glyphRadius, cy, cx + glyphRadius, cy);
                    g.DrawLine(p, cx, cy - glyphRadius, cx, cy + glyphRadius);
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = false; pressed = false; Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (pressed) { pressed = false; Invalidate(); }
            base.OnMouseUp(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            hot = false; pressed = false; Invalidate();
            base.OnEnabledChanged(e);
        }

        /// <summary>按比例混色（不做 alpha 混合，免得底色透出来）。t=0 返回 a，t=1 返回 b。
        /// <para>internal: <see cref="StartButton"/> 的动效渐变与墨色对齐要用同一套混色算术。</para></summary>
        internal static Color Blend(Color a, Color b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }
    }

    /// <summary>点完不留虚线焦点框的复选框 (原生 CheckBox 点一下就画一圈虚线)。</summary>
    class NoCueCheckBox : CheckBox
    {
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FocusCue.HideNow(this);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == FocusCue.WM_UPDATEUISTATE) FocusCue.Suppress(ref m);
            base.WndProc(ref m);
        }
    }

    /// <summary>焦点交还窗体 / 输入框回车的公共动作。</summary>
    static class UiFocus
    {
        /// <summary>
        /// 把焦点交还给整个窗体。
        /// <para>数字框/文本框失去焦点时才会把编辑中的文字提交成值, 所以"回车提交并失焦"
        /// 和"点空白处焦点回到窗口"都走这一条路。</para>
        /// </summary>
        public static void ParkOnForm(Control c)
        {
            Form f = (c != null && !c.IsDisposed) ? c.FindForm() : null;
            if (f == null || f.IsDisposed) return;
            try
            {
                f.ActiveControl = null;                  // 当前控件失焦 → 编辑值提交
                if (f.CanFocus && !f.Focused) f.Focus(); // 焦点落到窗体本身
            }
            catch { }
        }
    }

    /// <summary>
    /// 点到空白处 (标签 / 面板 / 卡片底色 / 窗体背景) 时把焦点交回整个窗口。
    /// <para>不这么做的话: 在延迟框里输完数字, 点一下卡片空白, 那个框还带着焦点,
    /// 之后随便敲个方向键就又把值改回去了。点到真控件 (输入框/下拉框/按钮/滑条) 则不动,
    /// 它们自己会抢焦点。</para>
    /// </summary>
    class FocusParkRouter : IMessageFilter
    {
        const int WM_LBUTTONDOWN = 0x0201;

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_LBUTTONDOWN) return false;
            Control hit = Control.FromChildHandle(m.HWnd);
            if (hit == null) return false;              // 下拉列表等非控件窗口: 不介入

            for (Control c = hit; c != null; c = c.Parent)
                if (IsInputLike(c)) return false;

            Form f = hit.FindForm();
            if (f == null || f.IsDisposed || !f.IsHandleCreated) return false;
            // 延后一拍: 先让这次点击按正常规则落地 (该抢焦点的抢完), 再把焦点收回窗体
            try { f.BeginInvoke((Action)(() => UiFocus.ParkOnForm(f))); }
            catch { }
            return false;                               // 消息照常派发, 点击本身不受影响
        }

        /// <summary>真正需要键盘焦点的控件 (点它们不抢焦点, 否则没法输入/选字)。</summary>
        static bool IsInputLike(Control c)
        {
            if (c is TextBoxBase) return true;   // 日志框: 点进去要能选文字/复制
            if (c is RoundedCombo) return true;  // 下拉框: 展开/键盘导航要用焦点, 点完自己还焦点
            if (c is ComboBox) return true;      // 原生下拉框 (当前未使用, 留作防御)
            if (c is UpDownBase) return true;
            if (c is ButtonBase) return true;
            if (c is ListBox) return true;
            return false;
        }
    }

    /// <summary>
    /// 批184: 点主窗口任意组件时收起「更多」浮层。子菜单打开期间父弹层 AutoClose=false
    /// (见 SettingsFlyout), 靠 ToolStripDropDown 自己的「点外部关闭」已经不够 —— 必须显式收口。
    /// <para>延后一拍 BeginInvoke: 先让这次点击正常落到目标控件上, 再收浮层; 在 PreFilterMessage
    /// 里同步 Close 会打乱 ToolStrip 的消息循环。始终 return false —— 绝不吞掉点击。</para>
    /// </summary>
    sealed class FlyoutOutsideClickRouter : IMessageFilter
    {
        const int WM_LBUTTONDOWN = 0x0201, WM_NCLBUTTONDOWN = 0x00A1;
        readonly MainForm owner;

        internal FlyoutOutsideClickRouter(MainForm owner) { this.owner = owner; }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_LBUTTONDOWN && m.Msg != WM_NCLBUTTONDOWN) return false;
            SettingsFlyout f = owner.ActiveFlyout;
            if (f == null || f.IsDisposed || !f.Visible) return false;

            // 点在浮层 / 子菜单 / 条目说明气泡 / 任何下拉内部都不关
            Control hit = Control.FromChildHandle(m.HWnd);
            for (Control c = hit; c != null; c = c.Parent)
                if (c is ToolStripDropDown || c is RoundedTipForm) return false;
            // 批192: 配置弹框 (确认/命名/MessageBox) 是浮层动作的延续 —— 点「是/否」
            // 不该把父浮层顺手收掉 (用户要求选完子菜单项后浮层还在继续操作)。
            for (Control c = hit; c != null; c = c.Parent)
            {
                Form dlg = c as Form;
                if (dlg != null && dlg != owner && dlg.Modal) return false;
            }

            SettingsFlyout snapshot = f;   // 捕获点击前那个实例, 避免误关随后新开的弹层
            try { owner.BeginInvoke((Action)(() => owner.DismissFlyouts(snapshot))); }
            catch { }
            return false;
        }
    }

    // 鼠标滚轮不改值的 NumericUpDown (只允许手动输入/上下按钮, 每次 ±Increment)
    class NoWheelNumeric : NumericUpDown
    {
        SpinButtonsHook spin;

        public NoWheelNumeric()
        {
            // 原生的凹陷立体边框不再要: 圆角描边由外壳 <see cref="RoundNumericShell"/> 画
            // (与 RoundedCombo 同一套框色), 箭头区的立体框由 SpinButtonsHook 自绘顶掉。
            BorderStyle = BorderStyle.None;
        }

        /// <summary>
        /// WS_CLIPSIBLINGS: 单位标签与数字框的窗口有一角重叠 (见 <see cref="RoundNumericShell.Recalc"/>) ——
        /// 没有这个样式, 数字框每次重绘都会把重叠区里的「ms」左半截抹掉。
        /// 有了它, 本窗口重绘时自动避开 z 序在上的兄弟窗口。
        /// </summary>
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x04000000;   // WS_CLIPSIBLINGS
                return cp;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // 不调 base: 滚轮对数字框一律无效 (误滚一下就把延迟拖偏, 很难发现)
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FocusCue.HideNow(this);
            AttachSpinHook();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            DetachSpinHook();
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DetachSpinHook();
                if (repeatTimer != null)
                {
                    repeatTimer.Stop();
                    repeatTimer.Dispose();
                    repeatTimer = null;
                }
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// 接管上下按钮的点击 (见 <see cref="SpinButtonsHook"/>)。
        /// <para>UpDownBase 内部有两个子控件: UpDownEdit (文本框) 与 UpDownButtons (箭头区)。
        /// 原生逻辑是"点箭头 → 先把焦点交给文本框再改值", 于是文本框会亮起插入符、整段
        /// 内容被选中, 看着像进了编辑态。我们改为自己改值、把点击吞掉, 焦点和插入符都不动。</para>
        /// <para>挂载时机: OnHandleCreated 里箭头区的句柄往往还没建好 (UpDownBase 在
        /// 自己的 OnHandleCreated 里才去建), 所以这里既接 HandleCreated, 也留一次
        /// 延后重试, 双保险。</para>
        /// </summary>
        void AttachSpinHook()
        {
            if (spin != null || IsDisposed) return;
            foreach (Control c in Controls)
            {
                if (c is TextBox) continue;          // 跳过 UpDownEdit
                if (c.IsHandleCreated) { HookSpin(c); return; }
                c.HandleCreated += OnSpinHandleCreated;
                return;
            }
            // 子控件还没进 Controls: 本轮消息处理完再试一次 (只重试一次, 免得自投递打转)
            if (spinRetried || !IsHandleCreated || IsDisposed) return;
            spinRetried = true;
            try { BeginInvoke(new Action(AttachSpinHook)); } catch { }
        }

        bool spinRetried;

        void OnSpinHandleCreated(object sender, EventArgs e)
        {
            Control c = sender as Control;
            if (c == null) return;
            c.HandleCreated -= OnSpinHandleCreated;
            if (spin == null && !IsDisposed) HookSpin(c);
        }

        void HookSpin(Control buttons)
        {
            spin = new SpinButtonsHook(this, buttons);
            spin.AssignHandle(buttons.Handle);
        }

        void DetachSpinHook()
        {
            if (spin == null) return;
            try { spin.ReleaseHandle(); } catch { }
            spin = null;
        }

        /// <summary>
        /// 按箭头方向走一步 (点数由 <see cref="NumericUpDown.Increment"/> 决定)。
        /// <para>先把正在输入的文字落成值, 否则"输入 18 还没提交就点箭头"会从旧值算起。</para>
        /// </summary>
        internal void StepArrow(int dir)
        {
            if (!IsHandleCreated || !Enabled) return;
            ValidateEditText();
            decimal v = Value + dir * Increment;
            if (v < Minimum) v = Minimum;
            else if (v > Maximum) v = Maximum;
            Value = v;
        }

        /// <summary>按住箭头连发: 首拍等 400ms, 之后每 120ms 一步 (与原生手感接近)。</summary>
        internal void BeginRepeat(int dir)
        {
            if (repeatTimer == null)
            {
                repeatTimer = new System.Windows.Forms.Timer { Interval = 120 };
                repeatTimer.Tick += (s, e) =>
                {
                    // 松开按钮就收尾 (鼠标移出后按键状态仍然可查, 不依赖 WM_MOUSELEAVE)
                    if (Control.MouseButtons != MouseButtons.Left) { EndRepeat(); return; }
                    if (repeatTimer.Interval != 120)
                    {
                        repeatTimer.Interval = 120;   // 首拍之后转为连发节奏
                        return;
                    }
                    StepArrow(repeatDir);
                };
            }
            repeatDir = dir;
            repeatTimer.Interval = 400;   // 首拍慢: 点一下只走一步, 不会因为抖动走两步
            repeatTimer.Start();
        }

        internal void EndRepeat()
        {
            if (repeatTimer == null) return;
            repeatTimer.Stop();
            repeatTimer.Interval = 400;   // 下一轮重新从"首拍"开始
        }

        System.Windows.Forms.Timer repeatTimer;
        int repeatDir;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // 回车 = 提交 + 失焦: 数字框是"失去焦点才把编辑中的文字变成值",
            // 所以这里直接把焦点交回窗体, 值顺带落定 (再敲键盘也不会改到它)。
            if (e.KeyCode == Keys.Enter && !e.Alt && !e.Control)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                UiFocus.ParkOnForm(this);
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WheelRouting.WM_MOUSEWHEEL)
            {
                WheelRouting.Forward(this, m);
                return;
            }
            if (m.Msg == FocusCue.WM_UPDATEUISTATE) FocusCue.Suppress(ref m);
            base.WndProc(ref m);
        }

        /// <summary>
        /// 箭头区的窗口过程: 吞掉左键按下/抬起, 自己走一步, 不让基类把焦点挪进文本框。
        /// <para>代价是原生那点"按下去变暗"的视觉反馈没了 —— 值当场变了, 反馈其实更直接。
        /// 连发由 <see cref="BeginRepeat"/> 补上, 所以按住箭头仍然能连续走。</para>
        /// </summary>
        sealed class SpinButtonsHook : NativeWindow
        {
            const int WM_PAINT = 0x000F;
            const int WM_ERASEBKGND = 0x0014;
            const int WM_LBUTTONDOWN = 0x0201;
            const int WM_MOUSEMOVE = 0x0200;
            const int WM_LBUTTONUP = 0x0202;
            const int WM_LBUTTONDBLCLK = 0x0203;
            const int WM_RBUTTONDOWN = 0x0204;
            const int WM_RBUTTONDBLCLK = 0x0206;
            const int WM_CAPTURECHANGED = 0x0215;
            const int WM_MOUSELEAVE = 0x02A3;

            readonly NoWheelNumeric owner;
            readonly Control host;
            int hoverDir, pressedDir;
            bool leaveTracked;

            public SpinButtonsHook(NoWheelNumeric owner, Control host)
            {
                this.owner = owner;
                this.host = host;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_PAINT)
                {
                    PaintArrows(ref m);
                    return;
                }
                if (m.Msg == WM_ERASEBKGND)
                {
                    // 底色在 PaintArrows 里自己铺, 不要系统再擦一遍 (防闪)
                    m.Result = (IntPtr)1;
                    return;
                }
                if (m.Msg == WM_MOUSEMOVE)
                {
                    int d = DirOf(m.LParam);
                    if (d != hoverDir) { hoverDir = d; host.Invalidate(); }
                    TrackLeave(m.HWnd);
                }
                else if (m.Msg == WM_MOUSELEAVE)
                {
                    leaveTracked = false;
                    if (hoverDir != 0) { hoverDir = 0; host.Invalidate(); }
                }
                else if (m.Msg == WM_LBUTTONDOWN)
                {
                    int dir = DirOf(m.LParam);
                    if (dir != 0)
                    {
                        owner.StepArrow(dir);
                        owner.BeginRepeat(dir);
                        pressedDir = dir;
                        host.Invalidate();
                        // 若焦点原本就在文本框 (例如刚手动输完一个数), 点箭头时也收走:
                        // 点箭头只该改数字, 不该留着插入符/选区在闪。
                        if (owner.ContainsFocus) UiFocus.ParkOnForm(owner);
                        return;      // 吞掉: 基类不会再 SetFocus 到文本框
                    }
                }
                else if (m.Msg == WM_LBUTTONDBLCLK)
                {
                    // 快速连点时, 每一对点击的**第二击**系统发的是 DBLCLK 而不是 DOWN
                    // (序列: DOWN,UP,DBLCLK,UP)。所以它代表一次真实点击, 必须照样走一步 ——
                    // 上一轮把它整个吞掉, 结果偶数次点击全丢, 数字只走一半, 明显不跟手。
                    // 仍然不调 base: 那正是当初把焦点塞进 UpDownEdit 的元凶。
                    int dir = DirOf(m.LParam);
                    if (dir != 0) owner.StepArrow(dir);
                    return;
                }
                else if (m.Msg == WM_RBUTTONDBLCLK)
                {
                    return;          // 右键双击同样别把焦点挪进文本框
                }
                else if (m.Msg == WM_LBUTTONUP || m.Msg == WM_CAPTURECHANGED || m.Msg == WM_RBUTTONDOWN)
                {
                    if (pressedDir != 0) { pressedDir = 0; host.Invalidate(); }
                    owner.EndRepeat();
                }
                base.WndProc(ref m);
            }

            /// <summary>
            /// 箭头自绘: 底色 + 上下两条圆头短线, 与 RoundedCombo 的下拉箭头同一笔画。
            /// <para>原生 UpDownButtons 自带一圈立体边框和 3D 箭头, 与界面其余扁平控件放不到一起;
            /// 悬停/按下的反馈由本类自己的 hoverDir/pressedDir 状态补上 (原生那套按下去变暗
            /// 被吞掉点击后就没了)。</para>
            /// </summary>
            void PaintArrows(ref Message m)
            {
                var ps = new PAINTSTRUCT();
                IntPtr hdc = BeginPaint(m.HWnd, ref ps);
                if (hdc == IntPtr.Zero) return;
                try
                {
                    using (var g = Graphics.FromHdc(hdc))
                    {
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        // 底色跟外壳走: 禁用时外壳铺浅灰, 箭头区必须一致, 不能留一块白
                        Color back = owner.Enabled ? Color.White : Color.FromArgb(244, 245, 247);
                        using (var b = new SolidBrush(back))
                            g.FillRectangle(b, 0, 0, host.Width, host.Height);

                        float cx = host.Width / 2f;
                        Color ink = Color.FromArgb(95, 94, 90);      // 与喇叭/下拉箭头同一墨色
                        Color act = Color.FromArgb(44, 44, 42);
                        Color off = Color.FromArgb(178, 178, 178);
                        float topY = host.Height * 0.25f, botY = host.Height * 0.75f;
                        DrawChevron(g, cx, topY, 1f, !owner.Enabled ? off
                            : (pressedDir == 1 || hoverDir == 1) ? act : ink);
                        DrawChevron(g, cx, botY, -1f, !owner.Enabled ? off
                            : (pressedDir == -1 || hoverDir == -1) ? act : ink);
                    }
                }
                finally { EndPaint(m.HWnd, ref ps); }
                m.Result = IntPtr.Zero;
            }

            /// <summary>「^」/「v」两条圆头短线 (dir=1 朝上, -1 朝下)。</summary>
            static void DrawChevron(Graphics g, float cx, float cy, float dir, Color ink)
            {
                using (var p = new Pen(ink, 1.6f))
                {
                    p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(p, cx - 4f, cy + 2.2f * dir, cx, cy - 2.2f * dir);
                    g.DrawLine(p, cx, cy - 2.2f * dir, cx + 4f, cy + 2.2f * dir);
                }
            }

            /// <summary>悬停出了箭头区要退色 —— 系统只发一次 WM_MOUSELEAVE, 得先申请跟踪。</summary>
            void TrackLeave(IntPtr hwnd)
            {
                if (leaveTracked) return;
                leaveTracked = true;
                var tme = new TRACKMOUSEEVENT
                {
                    cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(TRACKMOUSEEVENT)),
                    dwFlags = 2,        // TME_LEAVE
                    hwndTrack = hwnd
                };
                TrackMouseEvent(ref tme);
            }

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern IntPtr BeginPaint(IntPtr hWnd, ref PAINTSTRUCT ps);
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT ps);
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT tme);

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            struct PAINTSTRUCT
            {
                public IntPtr hdc;
                public int fErase;
                public int rcLeft, rcTop, rcRight, rcBottom;
                public int fRestore;
                public int fIncUpdate;
                [System.Runtime.InteropServices.MarshalAs(
                    System.Runtime.InteropServices.UnmanagedType.ByValArray, SizeConst = 32)]
                public byte[] rgbReserved;
            }

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            struct TRACKMOUSEEVENT
            {
                public int cbSize;
                public int dwFlags;
                public IntPtr hwndTrack;
                public int dwHoverTime;
            }

            /// <summary>上半是 +1, 下半是 −1; 落在边界外返回 0 (不处理)。</summary>
            int DirOf(IntPtr lParam)
            {
                int y = (short)((long)lParam >> 16);
                int h = host.ClientSize.Height;
                if (y < 0 || y >= h || h <= 0) return 0;
                return y < h / 2 ? 1 : -1;
            }
        }
    }

    /// <summary>
    /// 圆角数字框外壳: <see cref="NoWheelNumeric"/> 是原生控件, 自己画不了圆角描边 ——
    /// 外壳负责按 <see cref="RoundedCombo"/> 同一套框色画圆角边框, 数字框嵌在 1px 内衬里,
    /// 并把它的窗口裁成圆角 (与 RoundButton.ShapeRound 同一手法), 方角才不会盖住边框弧线。
    /// <para>可以带文字 (<c>new RoundNumericShell(nud, "延迟")</c>) 和单位后缀
    /// (<c>new RoundNumericShell(nud, "延迟", "ms")</c>): 文字、数字框、单位、上下箭头
    /// 按 [文字][数字][单位][按钮] 的顺序紧靠着包进同一个圆角矩形 ——
    /// 整组控件看起来是一个完整的框, 而不是几件散件。</para>
    /// <para>上下箭头由外壳自绘成两条圆头短线 (原生 UpDownButtons 压成 0×0), 交互也在
    /// 外壳的鼠标事件里: 悬停/按下变深, 只重画箭头矩形 —— 之前原生按钮自绘 hover 与
    /// 钩子的自绘争抢重绘, 鼠标在按钮上一扫就闪; 现在外壳是双缓冲的, 闪不了。</para>
    /// </summary>
    class RoundNumericShell : Panel
    {
        static Color BorderNormal { get { return OutputCardControl.BorderColor; } }   // 与下拉/卡片同一套浅灰
        static readonly Color BorderHot = Color.FromArgb(146, 153, 164);              // 悬停: 浅灰加深一档
        static readonly Color BorderDisabled = Color.FromArgb(226, 230, 235);         // 禁用: 比常态更淡
        static readonly Color BackDisabled = Color.FromArgb(244, 245, 247);
        static readonly Color TextDisabled = Color.FromArgb(150, 154, 160);
        // 设计值 (96 DPI), 访问时按系统缩放换算; SpinStrip 例外 —— 它是原生 UpDownButtons
        // 的物理宽度, 系统不随 DPI 放大, 保持 16 才能正好让开它。
        static int CornerRadius { get { return NoFocusSplitContainer.WindowRadiusPx; } }   // 与窗口圆角同一弧度 (批96)
        static int PadX { get { return Dpi.S(7); } }          // 文字距左缘 (与 RoundedCombo.TextPadX 对齐)
        static int GapCapInner { get { return Dpi.S(2); } }   // 文字与数字区的间隔 (与数字-单位间隔一致)
        static int GapNumUnit { get { return Dpi.S(2); } }    // 数字区与单位的间隔
        static int GapUnitArrow { get { return Dpi.S(4); } }  // 单位与箭头区的间隔
        static int NumPad { get { return Dpi.S(2); } }        // 数字文字两侧的余量 (光标/边距)
        static int ArrowW { get { return Dpi.S(20); } }       // 上下箭头区宽度 (标准模式)
        const int SpinStrip = 16;    // 数字框内部给 (已藏) 原生按钮留的条宽, 见 Recalc

        // 批237: 日志标题行的紧凑水位壳 —— 整组缩到原尺寸 2/3。箭头区宽、箭头笔画、数字/
        // 单位字号都按这个系数缩, 否则壳高缩到 17 而箭头还按 20px 区宽画会撑破边框。
        // 0 = 未设置 (标准模式, 输出卡片的延迟壳等一切既有调用方都不受影响)。
        float compact = 0f;
        int ArrowWidthPx { get { return compact > 0f ? Math.Max(1, (int)Math.Round(ArrowW * compact)) : ArrowW; } }

        public readonly NoWheelNumeric Inner;
        readonly Label caption;      // 框内的文字 (可空)
        readonly Label unit;         // 框内的单位后缀 (可空, 如 "ms")
        bool hot;
        int hoverDir, pressedDir;    // 箭头的悬停/按下状态 (1=上, -1=下, 0=不在箭头上)
        int arrowX;                  // 箭头区左缘 (客户区坐标, Recalc 时定)

        /// <summary>
        /// 外壳的固定高度 (0 = 自动, 数字框高 + 2)。数字框高度由字体决定 (9pt → 23, 壳 25),
        /// 旁边的圆角下拉 (如声道框) 是固定 24 —— 壳比它高 1px, 顶边/底边对不齐。
        /// 调用方设成与相邻下拉一致的高度 (OutputCard 设 cmbChannel.Height), Recalc 照它排,
        /// 数字框在壳内垂直居中。
        /// </summary>
        public int FixedHeight;

        /// <summary>
        /// 批237: 紧凑系数 (日志标题行水位壳专用)。设为 2f/3f 时, 箭头区宽/箭头笔画/
        /// 数字与单位字号一并等比缩, 供整组缩到原尺寸 2/3; 默认 0 = 标准模式, 现有调用方
        /// (输出卡片延迟壳等) 不受任何影响。必须在控件加入父级、字体定型前设置。
        /// </summary>
        public float CompactScale
        {
            get { return compact; }
            set
            {
                float v = value > 0f && value < 1f ? value : 0f;
                if (Math.Abs(v - compact) < 0.001f) return;
                compact = v;
                if (compact > 0f)
                {
                    // 内容字号按设计基准 9F × 系数缩 → 6F (实测 6F→14px、6.5F→15px;
                    // 17px 壳留 1px 边框够用)。这里用固定 9F 基准而非 inner.Font.Size ——
                    // 构造期它还是控件默认 8.25F、还没继承主窗体 9F, 按它算会偏小。
                    // 字体给的是设计值, ScaleForm 加入主窗体后统一放大到物理值。
                    float smallPt = (float)Math.Round(9f * compact * 2) / 2;
                    Inner.Font = new Font("Microsoft YaHei UI", smallPt);
                    if (caption != null) caption.Font = new Font("Microsoft YaHei UI", smallPt);
                    if (unit != null) unit.Font = new Font("Microsoft YaHei UI", smallPt);
                }
                Invalidate();
            }
        }

        public RoundNumericShell(NoWheelNumeric inner) : this(inner, null, null) { }

        public RoundNumericShell(NoWheelNumeric inner, string captionText) : this(inner, captionText, null) { }

        public RoundNumericShell(NoWheelNumeric inner, string captionText, string unitText)
        {
            Inner = inner;
            // 数字居中: 数字区按最大值固定宽度, 若右对齐则位数少时 (如 50) 左侧空出一大截,
            // 「延迟→数字」的间距远大于「数字→ms」; 居中让余白均分两侧, 两段间距天然相等
            // (用户指定「文字与数字的间距和数字与单位的一致」)。
            inner.TextAlign = HorizontalAlignment.Center;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
            inner.BackColor = Color.White;
            Controls.Add(inner);
            if (captionText != null)
            {
                caption = new Label
                {
                    Text = captionText,
                    AutoSize = true,
                    BackColor = Color.Transparent   // 让外壳的圆角填充透出来
                };
                Controls.Add(caption);
            }
            if (unitText != null)
            {
                unit = new Label
                {
                    Text = unitText,
                    AutoSize = true,
                    BackColor = Color.Transparent,
                    ForeColor = Color.FromArgb(120, 126, 136)   // 单位弱化成辅色 (与卡片行标签同色)
                };
                Controls.Add(unit);
            }
            Size = new Size(150, Inner.Height + 2);
            // 批156c: 悬停描边稳定跟踪 (用户报告水位壳/延迟壳"鼠标悬浮焦点框不稳定")。
            // 两个根因: ① 原来 hot 只挂 Inner 的 Enter/Leave, 光标划过 caption/单位/
            // 箭头区就灭; ② NumericUpDown 内部还有一个**原生 TextBox 子窗口**, 光标直接
            // 落在数字上时 Enter 只发给它, Inner 和壳都收不到 —— 连旧挂钩都一直没亮过。
            // 所以递归把壳下所有后代 (含内嵌 TextBox/隐藏的原生按钮) 都挂上 Enter;
            // Leave 一律延一拍用光标屏幕坐标复查 (复查排在下一个 Enter 之后, 不闪)。
            TrackAll(inner);
            if (caption != null) TrackHot(caption);
            if (unit != null) TrackHot(unit);
            // 鼠标几乎全落在 Inner 上 (外壳只剩箭头区和内衬), 箭头的悬停态清理仍挂它:
            // 移进数字框时把箭头的悬停态清掉
            inner.MouseMove += (s, e) => { if (hoverDir != 0) { hoverDir = 0; RefreshArrow(); } };
            inner.EnabledChanged += (s, e) =>
            {
                inner.BackColor = inner.Enabled ? Color.White : BackDisabled;
                if (caption != null) caption.ForeColor = inner.Enabled ? SystemColors.ControlText : TextDisabled;
                if (unit != null) unit.ForeColor = inner.Enabled ? UnitColor : TextDisabled;
                Invalidate();
            };
            // 字体是环境继承的: 挂进父级后才定, caption 宽度跟着变, 定了之后要重排。
            // 数字区按最大值固定宽度 (用户指定), 不随当前值伸缩, 所以值变化不用重排
            FontChanged += (s, e) => { if (IsHandleCreated) BeginInvoke((Action)Recalc); };
        }

        /// <summary>批156c: 悬停描边跟踪 —— Enter 立即置亮; Leave 延一拍复查 (见 ctor 注释)。</summary>
        void TrackHot(Control c)
        {
            c.MouseEnter += (s, e) => SetHot(true);
            c.MouseLeave += (s, e) => BeginInvoke((Action)(() => SetHot(
                new Rectangle(PointToScreen(Point.Empty), Size).Contains(Cursor.Position))));
        }

        /// <summary>批156c: 递归挂后代 —— NumericUpDown 内嵌的原生 TextBox 子窗口必须
        /// 单独挂, 光标直接落在数字上时 Enter 只发给它 (见 ctor 注释)。</summary>
        void TrackAll(Control root)
        {
            TrackHot(root);
            foreach (Control c in root.Controls) TrackAll(c);
        }

        void SetHot(bool on)
        {
            if (hot == on) return;
            hot = on;
            Invalidate();
        }

        /// <summary>单位后缀的常态色 (与 OutputCard 行标签同色, 禁用时换灰)。</summary>
        static readonly Color UnitColor = Color.FromArgb(120, 126, 136);

        /// <summary>
        /// 按内容重排: 外壳尺寸、文字/数字框/单位/箭头区的位置一次到位。
    /// <para>顺序 (用户指定): [文字][数字][单位][上下箭头], 彼此紧靠 ——
    /// 数字区宽度按最大值固定量出 (用户指定「固定长度」), 无论当前值是几位数都不伸缩;
    /// 数字在区域内居中, 余白均分两侧, 文字-数字与数字-单位两段间距保持一致。</para>
        /// </summary>
        void Recalc()
        {
            if (IsDisposed) return;
            int innerH = Inner.Height;
            // 外壳高度: 调用方指定 (与相邻圆角下拉对齐) 则照它, 否则数字框高 + 2
            int h = FixedHeight > 0 ? FixedHeight : innerH + 2;
            int x = 1;
            if (caption != null)
            {
                caption.Location = new Point(PadX, (h - caption.PreferredHeight) / 2);
                x = PadX + caption.PreferredWidth + GapCapInner;
            }
            // 固定宽度: 按最大值量 (如延迟 0..2000.0 → 按 "2000.0" 量), 当前值是几位数都一样宽
            string maxSample = Inner.DecimalPlaces > 0
                ? Inner.Maximum.ToString("0." + new string('0', Inner.DecimalPlaces),
                    System.Globalization.CultureInfo.InvariantCulture)
                : Inner.Maximum.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            int numberW = TextRenderer.MeasureText(maxSample, Inner.Font).Width + NumPad;
            // 数字框窗口比文字区宽出一条 SpinStrip: 基类布局会把编辑框压到「客户区-按钮宽」,
            // 与它抢 bounds 是打不赢的 (非托管侧直接摆回来, 实测拉锯到 StackOverflow) ——
            // 干脆把这条宽度算进窗口: 编辑框正好铺到文字右缘; 剩下那条 SpinStrip 是被藏掉的
            // 原生按钮占的宽度, 由 PlaceInner 裁剪掉, 看不见也点不到
            PlaceInner(x, numberW + SpinStrip, h, innerH);
            int unitX = x + numberW + GapNumUnit;
            if (unit != null)
            {
                unit.Location = new Point(unitX, (h - unit.PreferredHeight) / 2);
                unitX += unit.PreferredWidth;
                // 数字框已裁到文字区, 与单位标签不再重叠; 这里仍把标签提到 z 序最上,
                // 万一将来裁剪条件变了也不会被数字框盖掉半截 (配合 NoWheelNumeric 的
                // WS_CLIPSIBLINGS)
                unit.BringToFront();
            }
            arrowX = unitX + GapUnitArrow;
            // 右侧多留一段给圆角: 箭头若压在圆角弧线上, 擦箭头的白底会把弧线一起擦掉 ——
            // 表现就是"底边框在箭头下方断一截、右边缘留一条游离竖线"。
            Size = new Size(arrowX + ArrowWidthPx + CornerRadius, h);
            Invalidate();
        }

        /// <summary>
        /// 数字框定位到数字区, 在外壳高度 <paramref name="shellH"/> 内垂直居中。
        /// 原生 UpDownButtons (数字框内部右侧那条立体按钮) 压成 0×0 藏掉:
        /// 它不藏, 就会一直占着数字框右缘, 箭头没法按「数字→单位→按钮」的顺序排到单位后面;
        /// 压成 0×0 后它收不到任何鼠标事件, 箭头改由外壳自绘 (见 OnPaint)。
        /// <para>NumericUpDown 在 Resize 时会重新摆它, 所以每次重排后都要再压一次。</para>
        /// </summary>
        void PlaceInner(int x, int w, int shellH, int innerH)
        {
            int y = (shellH - innerH) / 2;
            Inner.SetBounds(x, y, w, innerH);
            // 裁剪两条边:
            // 1) 上下各 1px —— 数字框是白底的原生窗口, 壳高 24 而数字框高 23 时 y=0 正好压住
            //    外壳的顶边框, 底边框也被压掉 1px, 边框在数字这一段"断"成缺口、旁边露半截线头;
            //    裁掉后两条边框完整, 文字 (居中, 约 12px 高) 不受影响。
            // 2) 右侧 SpinStrip —— 数字框窗口 = 文字区 + 16px (见 Recalc, 那条宽度是为绕开
            //    基类布局才留的), 16px 里本该是原生上下按钮, 现在被单位标签盖住大半, 只在
            //    数字与单位之间露出一条 2px 的缝。原生按钮偶尔被基类重新显示并画上主题
            //    高亮边框, 露出的那条缝就变成一块蓝色残影 (滚动卡片后最容易被看见)。
            //    把窗口裁到文字区为止, 那条宽度彻底不画, 露出的是外壳白底。
            int cropTop = y == 0 ? 1 : 0;
            Region old = Inner.Region;
            Inner.Region = new Region(new Rectangle(0, cropTop,
                Math.Max(1, w - SpinStrip), Math.Max(1, innerH - cropTop * 2)));
            if (old != null) old.Dispose();
            EnforceSpinHidden();
        }

        /// <summary>
        /// 把原生 UpDownButtons (数字框内部右侧那条立体按钮) 藏起来 —— <b>只藏可见性</b>。
        /// <para><b>为什么不动它的 bounds</b>: 数字框基类会用非托管侧的排布把编辑框压回
        /// 「客户区-按钮宽」、把按钮摆回原位, 我们改 bounds 它就摆回去, 无穷拉锯
        /// (实测 StackOverflow / 不停重绘)。Visible 却没人碰 —— 藏一次就稳住。
        /// 按钮条占用的那条宽度的处理见 <see cref="Recalc"/> 的注释。</para>
        /// </summary>
        void EnforceSpinHidden()
        {
            if (IsDisposed) return;
            foreach (Control c in Inner.Controls)
                if (c.GetType().Name == "UpDownButtons" && c.Visible) c.Visible = false;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // 不能在句柄刚建时就重排: 此时数字框/编辑框/原生按钮的句柄多半还没建,
            // 摆下去的位置会被数字框随后 OnHandleCreated 里的直接摆位冲掉。
            // 推迟到消息循环 (所有句柄就绪、数字框摆完) 之后再重排一次。
            BeginInvoke((Action)Recalc);
        }

        /// <summary>
        /// 批227: 让外壳高度跟着 WinForms 的整体缩放一起走。
        /// <para>问题: 卡片在构造期用 Dpi.S 把 FixedHeight 换算成物理值 (125% → 32), 而主窗体
        /// OnLoad 的 ScaleForm 又对已存在的卡片 Scale(1.25) —— 下拉框的 Bounds 被放大到 40,
        /// 但 FixedHeight 是普通 int, base.ScaleControl 不碰它, 仍停在 32; 随后 FontChanged 触发
        /// 的 Recalc 用这个旧值把壳拉回 32, 于是同一行里下拉框 40、壳 32 —— 冷启动 125% 实测
        /// 下拉 39 / 壳 31, 差 8px ("两个下拉框偏大")。调整缩放路径的卡片是缩放后重建的, 不经过
        /// 这里, 所以"动一下缩放就恢复"。</para>
        /// <para>修法: 按与 Bounds 相同的 ratio 同步放大 FixedHeight, 壳就恒与相邻下拉框齐平。
        /// 只在构造期已换算过、又被整体 Scale 的路径上生效; 100%(ratio=1) 与重建路径无副作用。</para>
        /// </summary>
        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            base.ScaleControl(factor, specified);
            if (FixedHeight > 0 && !float.IsNaN(factor.Height) && factor.Height > 0f)
                FixedHeight = (int)Math.Round(FixedHeight * factor.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

            // 圆角外四个小角补成父容器底色 (与 SoftCard.OnPaint 同一手法)
            Color outside = Parent != null ? Parent.BackColor : SystemColors.Control;
            using (var b = new SolidBrush(outside)) g.FillRectangle(b, ClientRectangle);

            bool strong = Inner.Enabled && hot;
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = UiDraw.RoundRect(frame, CornerRadius))
            using (var fill = new SolidBrush(Inner.Enabled ? Color.White : BackDisabled))
                g.FillPath(fill, path);

            // 原生上下按钮可能在句柄创建后被数字框自己摆回来, 每次绘制前压一道保险
            EnforceSpinHidden();

            // 箭头区白底: 整块清干净再画箭头 (RefreshArrow 只让这块失效)。
            // 它会连带擦掉右侧圆角的那段弧线 —— 所以**边框放到它之后再画**;
            // 顺序反了就是"底边在箭头下方断开、右缘留一条孤立竖线"。
            using (var b = new SolidBrush(Inner.Enabled ? Color.White : BackDisabled))
                g.FillRectangle(b, arrowX, 1, Math.Max(0, Width - arrowX - 1), Height - 2);

            // 边框: 与 RoundedCombo / 输出卡片同一套浅灰细边, 悬停时加深一档并加粗到 1.5px。
            // 走半像素对齐路径, 否则 1px 会被抗锯齿拆成两条灰线 (看着比 1px 粗、发灰)。
            if (Width > 4 && Height > 4)
            {
                float inset = strong ? 0.75f : 0.5f;
                Color edge = !Inner.Enabled ? BorderDisabled : (strong ? BorderHot : BorderNormal);
                using (var path = UiDraw.RoundRect(
                    new RectangleF(inset, inset, Width - inset * 2, Height - inset * 2), CornerRadius))
                using (var pen = new Pen(edge, strong ? 1.5f : 1f))
                    g.DrawPath(pen, path);
            }
            Color off = Color.FromArgb(178, 178, 178);
            Color ink = Color.FromArgb(95, 94, 90);
            Color act = Color.FromArgb(44, 44, 42);
            float cx = arrowX + ArrowWidthPx / 2f;
            float topY = Height * 0.25f, botY = Height * 0.75f;
            // 批237: 紧凑模式的箭头笔画同比缩, 免得 17px 壳里塞进标准大小的箭头撑破边框
            float s = compact > 0f ? compact : 1f;
            DrawChevron(g, cx, topY, 1f, !Inner.Enabled ? off
                : (pressedDir == 1 || hoverDir == 1) ? act : ink, s);
            DrawChevron(g, cx, botY, -1f, !Inner.Enabled ? off
                : (pressedDir == -1 || hoverDir == -1) ? act : ink, s);
        }

        /// <summary>「^」/「v」两条圆头短线 (dir=1 朝上, -1 朝下), 与旧钩子画的同一笔画。
        /// <paramref name="scale"/> 是批237 紧凑模式系数, 标准模式传 1 保持原样。</summary>
        static void DrawChevron(Graphics g, float cx, float cy, float dir, Color inkColor, float scale = 1f)
        {
            using (var p = new Pen(inkColor, Dpi.F(1.6f * scale)))
            {
                p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                g.DrawLine(p, cx - Dpi.F(4f * scale), cy + Dpi.F(2.2f * scale) * dir, cx, cy - Dpi.F(2.2f * scale) * dir);
                g.DrawLine(p, cx, cy - Dpi.F(2.2f * scale) * dir, cx + Dpi.F(4f * scale), cy + Dpi.F(2.2f * scale) * dir);
            }
        }

        /// <summary>(x, y) 是否落在箭头区, 及其半区方向; 区外返回 0 (不处理)。</summary>
        int DirAt(int x, int y)
        {
            if (x < arrowX || x >= Width - 1 || y < 1 || y > Height - 2) return 0;
            return y < Height / 2 ? 1 : -1;
        }

        /// <summary>只让箭头矩形失效 —— 整框 (数字/单位) 不参与, 这是防闪的关键。</summary>
        void RefreshArrow()
        {
            Invalidate(new Rectangle(arrowX, 0, Width - arrowX, Height));
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            SetHot(true);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverDir != 0) hoverDir = 0;
            RefreshArrow();        // 箭头退色立即 (低频事件, 整框重绘足够)
            // 批156c: 边框退热延一拍复查 —— 进入子控件 (数字框/文字/单位) 也会触发壳的
            // Leave, 立即灭灯就是"悬浮焦点框不稳定"的根因; 复查时若光标其实还在壳内
            // (只是挪到了子控件上) 边框保持加亮, 真正离开才灭。见 ctor 注释。
            BeginInvoke((Action)(() => SetHot(
                new Rectangle(PointToScreen(Point.Empty), Size).Contains(Cursor.Position))));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int d = DirAt(e.X, e.Y);
            if (d != hoverDir) { hoverDir = d; RefreshArrow(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Inner.Enabled) return;
            int d = DirAt(e.X, e.Y);
            if (d == 0) return;
            hoverDir = d;
            pressedDir = d;
            Inner.StepArrow(d);
            Inner.BeginRepeat(d);
            RefreshArrow();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (pressedDir != 0) { pressedDir = 0; Inner.EndRepeat(); RefreshArrow(); }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (pressedDir != 0) { pressedDir = 0; Inner.EndRepeat(); RefreshArrow(); }
        }
    }

    /// <summary>
    /// 日志文本框: 把会改变滚动位置的原生输入转成事件, 供圆角壳 (<see cref="RoundLogShell"/>)
    /// 重绘自绘滚动条 —— 原生 TextBox 不提供任何滚动通知。
    /// <para>批155: 基类 TextBox → RichTextBox, 用 SelectionColor 给整行染色 (不同日志类型
    /// 不同颜色)。滚动机制 (GetScrollInfo/WM_VSCROLL/EM_SCROLLCARET) 与 Region 裁剪都照旧,
    /// RichTextBox 仍是原生控件, 外壳那套完全复用。</para>
    /// </summary>
    class LogTextBox : RichTextBox
    {
        public event EventHandler ScrollChanged;
        internal int PaintCount;    // 批133 诊断 (探针读): 快速缩放期间 WM_PAINT 次数

        /// <summary>批156: 日志语义分类 —— 染色/徽章计数/筛选三处共用同一判定。</summary>
        internal enum LogKind { Error, Warning, Hint, State, Other }

        /// <summary>批155: 语义分组配色。错误/警告/提示/状态·恢复/其余(灰) —— 探针可读。</summary>
        internal static readonly Color ErrorColor = Color.FromArgb(196, 43, 28);    // #C42B1C
        internal static readonly Color WarningColor = Color.FromArgb(178, 100, 18); // 琥珀
        internal static readonly Color HintColor = Color.FromArgb(0, 120, 215);    // #0078D7
        internal static readonly Color StateColor = Color.FromArgb(56, 110, 65);   // 绿
        internal static readonly Color InfoColor = Color.FromArgb(68, 68, 66);     // 深灰

        /// <summary>
        /// 批155: 按行首方括号标签判定语义分组。与 SessionLog.Classify 同一套剥前缀逻辑
        /// (多路 provider 的行是 "[左] [警告] …", 要先剥到真正的类型标签)。
        /// </summary>
        // 批181: 与 SessionLog.CloseOfTag 同一套逻辑 —— 括号深度找外层闭合, 支持嵌套
        // "[[0]]" (provider 路标记 "[0]" 被 Report 再包一层)。IndexOf(']') 会在内层截断。
        static int CloseOfTag(string s)
        {
            int depth = 0;
            for (int i = 0; i < s.Length && i <= 24; i++)
            {
                if (s[i] == '[') depth++;
                else if (s[i] == ']')
                {
                    if (--depth == 0) return i;
                    if (depth < 0) return -1;
                }
            }
            return -1;
        }

        internal static LogKind KindFor(string msg)
        {
            if (msg == null) return LogKind.Other;
            string s = msg;
            for (int guard = 0; guard < 4; guard++)
            {
                if (s.Length < 3 || s[0] != '[') break;
                int close = CloseOfTag(s);
                if (close <= 1 || close > 24) break;
                string tag = s.Substring(1, close - 1).Trim();
                if (tag == "错误" || tag == "ERROR" || tag == "ERR") return LogKind.Error;
                if (tag == "警告" || tag == "WARN" || tag == "WARNING") return LogKind.Warning;
                if (tag == "提示" || tag == "HINT") return LogKind.Hint;
                if (tag == "状态" || tag == "恢复" || tag == "STATE") return LogKind.State;
                s = s.Substring(close + 1).TrimStart();
            }
            return LogKind.Other;
        }

        /// <summary>批156: 语义分组的颜色映射 —— 染色/徽章选中态高亮共用。</summary>
        internal static Color ColorOf(LogKind k)
        {
            switch (k)
            {
                case LogKind.Error: return ErrorColor;
                case LogKind.Warning: return WarningColor;
                case LogKind.Hint: return HintColor;
                case LogKind.State: return StateColor;
                default: return InfoColor;
            }
        }

        /// <summary>批156: 语义色改由 KindFor + ColorOf 驱动, 染色与徽章计数/筛选共用同一判定。</summary>
        internal static Color ColorFor(string msg)
        {
            return ColorOf(KindFor(msg));
        }

        /// <summary>批155: 整行染色追加。先定颜色再 AppendText —— RichTextBox 用当前 SelectionColor 落色。</summary>
        internal void AppendColored(string text, Color color)
        {
            SelectionStart = TextLength;
            SelectionLength = 0;
            SelectionColor = color;
            AppendText(text);
            // 下一行若被系统默认色覆写, 交回调用方再设 —— 每次追加都显式设色, 不依赖残留
        }

        void Raise()
        {
            var h = ScrollChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected override void WndProc(ref Message m)
        {
            // 批134: 擦背景与画文字是两条消息, 原生 Edit 两者之间会露出空帧 (快速缩放
            // 时表现为"文字一段段闪")。Edit 的 WM_PAINT 自己会铺背景, 直接告诉系统别再擦。
            // 只跳过擦除, 不挡 WM_PAINT —— 缩放期文字仍逐帧实时重排绘制。
            if (m.Msg == 0x0014 /* WM_ERASEBKGND */) { m.Result = (IntPtr)1; return; }
            if (m.Msg == 0x000F) PaintCount++;   // WM_PAINT
            base.WndProc(ref m);
            // WM_VSCROLL (点滚动条/键盘翻页) / WM_MOUSEWHEEL (滚轮) / EM_SCROLLCARET
            // (追加日志后 ScrollToCaret 追到底) —— 三条路径都会改变滚动位置
            if (m.Msg == 0x115 || m.Msg == 0x20A || m.Msg == 0x00B7) Raise();
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Raise();   // AppendText/Clear 后位置都可能变; ScrollToCaret 那条消息随后再触发一次, 幂等
        }
    }

    /// <summary>
    /// 批156: 日志筛选徽章段 —— 放进 <see cref="LogBadgeShell"/> 的单框三段之一 (用户要求
    /// 「用一个框」: 一枚圆角壳包住三枚徽章, 段本身不再画框)。批156b: 图标改**自绘矢量**
    /// (同一支 Pen、统一线宽) —— Segoe UI Symbol 的 ⊗/⚠/ⓘ 字形线条粗细天然不一致
    /// (用户要求风格一致); 选中 = 图标/数字翻语义色; 悬停 = 极浅圆角衬。
    /// 数字 11F 与图标相配。段宽按内容收紧 (PreferredWidth)。
    /// </summary>
    class LogBadgeButton : Control
    {
        enum BadgeShape { Err, Warn, Info }

        static readonly Font NumFont = new Font("Microsoft YaHei UI", 11F);        // 与图标相配 (同「日志」标题字号)
        // 批237: 日志行紧凑徽章的数字字号 (11F × 2/3 ≈ 7F)
        static readonly Font NumFontCompact = new Font("Microsoft YaHei UI", 7F);
        string glyph = "⊗";
        BadgeShape shape = BadgeShape.Err;
        int count;
        bool selected, hot;
        Color selColor = Color.FromArgb(196, 43, 28);

        public LogBadgeButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        // 批237: 日志标题行整组缩到 2/3 时, 徽章数字/图标盒同比缩; 默认 false 保持其它用法原样
        internal bool Compact;

        Font NumberFont { get { return Compact ? NumFontCompact : NumFont; } }

        internal string GlyphIcon
        {
            get { return glyph; }
            set
            {
                if (glyph == value) return;
                glyph = value;
                shape = value == "⚠" ? BadgeShape.Warn : value == "ⓘ" ? BadgeShape.Info : BadgeShape.Err;
                Invalidate();
            }
        }
        internal int Count { get { return count; } set { if (count != value) { count = value; Invalidate(); } } }
        internal bool Selected { get { return selected; } set { if (selected != value) { selected = value; Invalidate(); } } }
        internal Color SelColor { get { return selColor; } set { if (selColor != value) { selColor = value; Invalidate(); } } }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }

        /// <summary>
        /// 内容排版参数 (图标盒宽/间隙/计数字宽/内容总宽), OnPaint 与 PreferredWidth 共用 ——
        /// 两处必须同源, 否则段宽与绘制居中会错位。
        /// </summary>
        void LayoutContent(Graphics g, out float box, out float gap, out SizeF nsz, out float contentW)
        {
            box = Dpi.S(Compact ? 11 : 17);   // 批237: 紧凑徽章图标盒 17×2/3≈11
            gap = Dpi.S(2);
            nsz = g.MeasureString(count.ToString(), NumberFont);
            contentW = box + gap + nsz.Width;
        }

        /// <summary>
        /// 批156: 段首选宽 = 内容宽 + 两侧余量 (用户要求「三段距离在不出现显示异常的
        /// 情况下缩到最小」) —— 壳内三段按各自 PreferredWidth 贴紧排布, 不再固定等宽 56px;
        /// 余量只保 DrawString 居中矩形 (数字矩形比实测宽 4px) 不出段、悬停衬底不裁字。
        /// </summary>
        internal int PreferredWidth(Graphics g)
        {
            LayoutContent(g, out float _, out float _, out SizeF _, out float contentW);
            return (int)Math.Ceiling(contentW) + Dpi.S(8);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            Color iconCol = selected ? selColor : (hot ? Color.FromArgb(60, 60, 58) : Color.FromArgb(96, 96, 94));
            Color numCol = iconCol;
            if (hot)
                using (var path = UiDraw.RoundRect(new RectangleF(1, 1, Width - 2, Height - 2),
                    NoFocusSplitContainer.WindowRadiusPx))
                    using (var b = new SolidBrush(Color.FromArgb(14, 0, 0, 0))) g.FillPath(b, path);
            LayoutContent(g, out float box, out float gap, out SizeF nsz, out float contentW);
            var sfC = new System.Drawing.StringFormat
            {
                Alignment = System.Drawing.StringAlignment.Center,
                LineAlignment = System.Drawing.StringAlignment.Center
            };
            // 图标: 自绘矢量 (批156b) —— 三枚共用同一支 Pen (线宽统一 = 盒宽/8, 圆头圆
            // 拐角), 外接尺寸都落在同一个 box 盒子里居中, 风格一致 (用户要求线条粗细等):
            // 错误 = 圆 + 45° 叉; 警告 = 顶点朝上三角 + 叹号线/点; 提示 = 圆 + i (点+竖笔)。
            float cx = (Width - contentW) / 2f + box / 2f, cy = Height / 2f;
            float penW = Math.Max(1f, box / 8f);
            float r = box / 2f - penW / 2f - 0.75f;   // 外距防描边裁切
            using (var p = new Pen(iconCol, penW)
            {
                StartCap = System.Drawing.Drawing2D.LineCap.Round,
                EndCap = System.Drawing.Drawing2D.LineCap.Round,
                LineJoin = System.Drawing.Drawing2D.LineJoin.Round
            })
            using (var fb = new SolidBrush(iconCol))
            {
                if (shape == BadgeShape.Err)
                {
                    g.DrawEllipse(p, cx - r, cy - r, 2 * r, 2 * r);
                    float d = r * 0.52f;
                    g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
                    g.DrawLine(p, cx - d, cy + d, cx + d, cy - d);
                }
                else if (shape == BadgeShape.Warn)
                {
                    // 三角形与圆同外接界, 略放大 1.12 补齐视觉尺寸 (同线宽下三角显得瘦小)
                    float rt = r * 1.12f;
                    g.DrawPolygon(p, new[]
                    {
                        new PointF(cx, cy - rt),
                        new PointF(cx + rt * 0.866f, cy + rt * 0.5f),
                        new PointF(cx - rt * 0.866f, cy + rt * 0.5f)
                    });
                    g.DrawLine(p, cx, cy - rt * 0.30f, cx, cy + rt * 0.18f);
                    float dot = penW * 1.1f;
                    g.FillEllipse(fb, cx - dot / 2f, cy + rt * 0.40f, dot, dot);
                }
                else   // Info
                {
                    g.DrawEllipse(p, cx - r, cy - r, 2 * r, 2 * r);
                    float dot = penW * 1.1f;
                    g.FillEllipse(fb, cx - dot / 2f, cy - r * 0.62f, dot, dot);
                    g.DrawLine(p, cx, cy - r * 0.08f, cx, cy + r * 0.58f);
                }
            }
            using (var b = new SolidBrush(numCol))
                g.DrawString(count.ToString(), NumberFont, b,
                    new RectangleF((Width - contentW) / 2f + box + gap, 0, nsz.Width + Dpi.S(4), Height), sfC);
        }
    }

    /// <summary>
    /// 批156: 三枚筛选徽章共用的圆角壳 (用户要求「用一个框」) —— 与窗口/按钮同一弧度、
    /// 与下拉/延迟壳同一套浅灰描边。批156b: 选中效果**不波及外框** (用户要求) ——
    /// 描边恒为统一浅灰, 语义色只落在徽章段自身的图标/数字上。
    /// </summary>
    class LogBadgeShell : Panel
    {
        public LogBadgeShell()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            using (var path = UiDraw.RoundRect(new RectangleF(0, 0, Width - 1, Height - 1),
                NoFocusSplitContainer.WindowRadiusPx))
            {
                using (var b = new SolidBrush(Color.White)) g.FillPath(b, path);
                using (var p = new Pen(OutputCardControl.BorderColor)) g.DrawPath(p, path);
            }
            base.OnPaint(e);   // 子段 (三枚 LogBadgeButton) 照常绘制
        }
    }

    /// <summary>
    /// 日志圆角壳: TextBox 是原生控件, 自己画不了圆角描边 —— 外壳按 <see cref="RoundNumericShell"/>
    /// 同一套框色画圆角边框, 日志框嵌在 1px 内衬里并把窗口裁成圆角 (同一手法, 方角不会盖住弧线)。
    /// <para>右侧留一条竖向滚动条带: 原生滚动条被窗口区域裁掉 —— 看不见也点不到 (用户要求
    /// "滑动条无边框、去掉明显外框"), 滚动机制本身保留 (滚轮/键盘/ScrollInfo 全照旧);
    /// 滚动条改由外壳自绘成 4px 圆头细条 (与下拉列表的滚动条同一套), 拖拽滑块 / 点击翻页 /
    /// 条带上的滚轮都在外壳处理。</para>
    /// </summary>
    class RoundLogShell : Panel
    {
        static Color BorderCol { get { return OutputCardControl.BorderColor; } }   // 与延迟壳/卡片同一套浅灰框
        static readonly Color ThumbColor = Color.FromArgb(198, 203, 211);          // 与下拉列表滚动条同一支灰
        static readonly Color ThumbHotColor = Color.FromArgb(172, 178, 188);       // 悬停/拖拽加深一档
        static int CornerRadius { get { return NoFocusSplitContainer.WindowRadiusPx; } }   // 与窗口圆角同一弧度 (批96)
        static int BarW { get { return Dpi.S(4); } }      // 滑条粗细 (设计 px, 与下拉列表一致)
        static int StripW { get { return Dpi.S(10); } }   // 滑条带/命中区宽 (设计 px)
        static int PadX { get { return Dpi.S(10); } }     // 左右内衬留白 (设计 px, 对称): 正文不顶框,
                                                          // 右侧那条留白正是自绘滑条的位置 (用户要求)

        public readonly LogTextBox Inner;
        bool barHot;                 // 鼠标悬停在滚动条带上
        bool dragThumb;              // 正在拖拽滑块
        int dragGrabY;               // 按下点相对滑块顶边的偏移 (拖拽中保持不跳)
        int dragPaintY = -1;         // 批156k: 拖拽中滑块绘制位置 (鼠标直接驱动, 不等 nPos 落定)
        int lastDragPos = -1;        // 批156k: 最后一次拖拽位置 (松手发 SB_THUMBPOSITION 落定用)
        int textEnd;                 // 正文右缘 (壳坐标, 不含): 右侧留白带从此到边框, 滑条在其中居中
        /// <summary>诊断: 按下滑块成功的次数 / 拖拽中实际发送滚动消息的次数 (探针读)。</summary>
        internal int DragStarts, DragMoves;

        const int SB_VERT = 1;
        const int SB_PAGEUP = 2, SB_PAGEDOWN = 3, SB_THUMBPOSITION = 4, SB_THUMBTRACK = 5;
        const int WM_VSCROLL = 0x115, WM_MOUSEWHEEL = 0x20A;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct SCROLLINFO
        {
            public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hWnd, int nBar, ref SCROLLINFO si);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetSystemMetrics(int nIndex);

        public RoundLogShell(LogTextBox log)
        {
            Inner = log;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
            Controls.Add(log);
            // 滚动机制保留原生的 (滚轮/键盘/GetScrollInfo 都依赖它), 只把外观藏掉:
            // 3D 边框不要 (圆角描边由外壳画), 原生滚动条靠窗口区域裁剪 (见 Recalc)。
            log.BorderStyle = BorderStyle.None;
            log.ScrollBars = RichTextBoxScrollBars.Vertical;   // 批155: RichTextBox 用专属枚举
            log.ScrollChanged += (s, e) => RefreshBar();
            log.TextChanged += (s, e) => RefreshBar();
            log.HandleCreated += OnInnerHandleCreated;   // 句柄重建时 Region 会丢, 兜底重裁
            Size = new Size(559, 90);
        }

        /// <summary>
        /// 摆日志框 + 裁区域。核心认知: WS_VSCROLL 是**非客户区**滚动条, 占据窗口右缘
        /// 一条固定宽度 (client 之外) —— Region 只要切在 client 右缘, 它就整条不可见、点不到。
        /// <para>布局分两步: 先把 Inner 窗口比可视区加宽一条滚动条宽 (初值取系统量度
        /// SM_CXVSCROLL, 再按实测 ClientSize **自校正一次**, 不依赖任何 DPI 假设), 让正文
        /// (client) 铺满到可视区右缘; 然后 Region 切在 min(client宽, 可视区-条带宽)。
        /// 被切掉的部分由外壳接管 (画自绘细条), 滚动机制 (滚轮/键盘/ScrollInfo) 原样保留。</para>
        /// </summary>
        void Recalc()
        {
            if (Inner == null || IsDisposed) return;
            int ih = Math.Max(1, Height - 2);
            // 批131: 缩放时 OnResize + ClientSizeChanged 连发, 尺寸没变就别重摆+重建 Region
            // —— SetBounds/Region 都会强制原生 TextBox 整段重排文字 (用户报"缩放时日志闪")。
            int textWNow = Math.Max(StripW + 40, Width - 2 - 2 * PadX);
            if (Width == lastShellW && Height == lastShellH && textWNow == lastTextW
                && Inner.IsHandleCreated) return;
            lastShellW = Width; lastShellH = Height; lastTextW = textWNow;
            // 左右内衬对称: 正文从 1+PadX 到 Width-1-PadX, 两边留白等宽 (用户要求"留白要对称")。
            // 右侧那条留白就是滑条的安放处 —— 滑条在其中居中, 不贴正文也不贴边框。
            int textW = Math.Max(StripW + 40, Width - 2 - 2 * PadX);
            if (Inner.IsHandleCreated)
            {
                // Inner 窗口宽 = 文本宽 + 原生滚动条宽 (初值取系统量度 SM_CXVSCROLL,
                // 再按实测 ClientSize 自校正一次, 不依赖 DPI 假设) —— client == textW 时正文铺满
                int w = textW + Math.Max(1, GetSystemMetrics(2));
                Inner.SetBounds(1 + PadX, 1, w, ih);
                int cw = Inner.ClientSize.Width;
                if (cw != textW)
                {
                    w = Math.Max(1, w + textW - cw);
                    Inner.SetBounds(1 + PadX, 1, w, ih);
                }
            }
            // Region 切在 client 右缘 (原生滚动条在 client 之外的非客户区, 整条被排除);
            // 兜底不超过 textW, 防止窗口加宽没生效时滚动条露进可视区。
            int cut = Math.Max(1, Math.Min(Inner.IsHandleCreated ? Inner.ClientSize.Width : textW, textW));
            textEnd = 1 + PadX + cut;
            // 区域在 Inner 自己的坐标里: 外壳内衬圆角平移 Inner 原点后与 [0, cut) 求交 ——
            // 右缘把原生滚动条整条排除 (看不见、鼠标事件也穿不过去, 全部落在壳上由外壳处理)。
            Region old = Inner.Region;
            using (var path = UiDraw.RoundRect(
                new System.Drawing.RectangleF(-(1 + PadX), -1f, Width - 2f, Height - 2f), CornerRadius - 1f))
            {
                var reg = new Region(path);
                reg.Intersect(new Rectangle(0, 0, cut, ih));
                Inner.Region = reg;
            }
            if (old != null) old.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((Action)Recalc);   // 与 RoundNumericShell 同理: 等消息循环走起来再摆
        }

        void OnInnerHandleCreated(object sender, EventArgs e)
        {
            // TextBox 句柄重建 (字体/边框等属性变更) 会换新 HWND, Region 随旧句柄一起丢 ——
            // 原生滚动条会整条漏出来; 这里兜底重裁。BeginInvoke 等布局稳定后再做。
            lastShellW = lastShellH = lastTextW = -1;   // 句柄换了, Region 丢了: 强制重裁
            if (IsHandleCreated) BeginInvoke((Action)Recalc);
        }

        protected override void OnResize(System.EventArgs eventargs)
        {
            base.OnResize(eventargs);
            Recalc();                      // 拖分隔条/缩窗时日志框每步跟随
        }

        /// <summary>只重画右侧留白带 (滚动位置变了, 正文由文本框自己重画)。</summary>
        void RefreshBar()
        {
            int from = textEnd > 0 ? textEnd : Width - StripW - 1;
            // 批131: TextChanged/ScrollChanged 会连续触发, 缩放期再叠加 → 逐帧抖。
            // 滑块位置/热态没变就跳过 (热态另走 RefreshBarHot)。
            SCROLLINFO si;
            bool got = GetVert(out si);
            int key = got ? (si.nPos * 65536 + si.nPage + si.nMax) : -1;
            // 批156k: 拖拽中滑块由鼠标直接驱动 —— RichEdit 收 SB_THUMBTRACK 不回写 nPos
            // (要等 SB_THUMBPOSITION 落定), nPos 不变 → key 不变 → 守卫挡住重画, 滑块拖不动;
            // 把 dragPaintY 计入 key, 鼠标每动一格滑块就重画一格。
            if (dragThumb) key = key * 100003 + dragPaintY;
            bool hotNow = barHot || dragThumb;
            if (key == lastBarKey && from == lastBarFrom && hotNow == lastBarHot) return;
            lastBarKey = key; lastBarFrom = from; lastBarHot = hotNow;
            Invalidate(new Rectangle(from, 0, Width - from, Height));
        }
        /// <summary>批131: 热态单独变化时强制重画 (几何守卫不该挡住悬停着色)。</summary>
        void RefreshBarHot()
        {
            lastBarKey = int.MinValue;
            RefreshBar();
        }
        int lastBarKey = int.MinValue, lastBarFrom = -1;
        bool lastBarHot;
        int lastShellW = -1, lastShellH = -1, lastTextW = -1;

        /// <summary>当前竖向滚动信息 (nMax/nPage/nPos, 行单位); 句柄未建或读不到返回 false。</summary>
        bool GetVert(out SCROLLINFO si)
        {
            si = new SCROLLINFO();
            if (Inner == null || !Inner.IsHandleCreated) return false;
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = 0x1 | 0x2 | 0x4;    // SIF_RANGE | SIF_PAGE | SIF_POS
            return GetScrollInfo(Inner.Handle, SB_VERT, ref si) && si.nMax > 0;
        }

        /// <summary>算滑块几何 (条带内 trackTop..trackLen, 滑块顶 y 与高); 不需要滚动返回 false。</summary>
        bool ThumbGeometry(SCROLLINFO si, out int trackTop, out int trackLen, out int ty, out int th)
        {
            ty = th = 0;
            trackTop = Dpi.S(6);
            trackLen = Height - 1 - trackTop * 2;
            if (si.nPage >= si.nMax + 1 || trackLen < BarW * 4) return false;   // 全文可见/太矮 → 不画
            th = Math.Max(Dpi.S(18), (int)((long)trackLen * si.nPage / (si.nMax + 1)));
            if (th > trackLen) th = trackLen;
            int maxTop = si.nMax + 1 - si.nPage;
            ty = trackTop + (maxTop > 0 ? (int)((long)(trackLen - th) * si.nPos / maxTop) : 0);
            return true;
        }

        void DrawBar(Graphics g)
        {
            SCROLLINFO si;
            if (!GetVert(out si)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(si, out trackTop, out trackLen, out ty, out th)) return;
            // 批156k: 拖拽中滑块按鼠标实际位置画 —— nPos 在 SB_THUMBTRACK 期间不更新,
            // 照 nPos 画滑块就不跟手 (拖了没反应, 松手才跳到位)。
            if (dragThumb && dragPaintY >= 0) ty = dragPaintY;
            // 滑条在右侧留白带 (textEnd .. 边框) 内水平居中 —— 不贴正文也不贴边框
            int zoneL = textEnd > 0 ? textEnd : Width - 1 - StripW;
            int zoneW = (Width - 2) - zoneL + 1;
            int bx = zoneL + Math.Max(0, (zoneW - BarW) / 2);
            using (var path = UiDraw.RoundRect(new RectangleF(bx, ty, BarW, th), BarW / 2f))
            using (var b = new SolidBrush(barHot || dragThumb ? ThumbHotColor : ThumbColor))
                g.FillPath(b, path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

            // 圆角外四个小角补成父容器底色 (与 RoundNumericShell.OnPaint 同一手法)
            Color outside = Parent != null ? Parent.BackColor : SystemColors.Control;
            using (var b = new SolidBrush(outside)) g.FillRectangle(b, ClientRectangle);

            using (var path = UiDraw.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), CornerRadius))
            using (var fill = new SolidBrush(Inner.BackColor))
                g.FillPath(fill, path);

            DrawBar(g);

            // 边框最后画: 与延迟壳同一套浅灰细边, 半像素对齐 (1px 不被抗锯齿拆粗)
            using (var path = UiDraw.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), CornerRadius))
            using (var pen = new Pen(BorderCol, 1f))
                g.DrawPath(pen, path);
        }

        // ---- 滚动条交互: 条带在 Inner 区域之外 (被 Inner 的窗口区域排除), 事件全落在外壳 ----

        bool InStrip(int x)
        {
            int from = textEnd > 0 ? textEnd : Width - 1 - StripW;
            return x >= from;
        }

        void SendScroll(int wParamLow, int pos)
        {
            if (!Inner.IsHandleCreated) return;
            SendMessage(Inner.Handle, WM_VSCROLL, (IntPtr)((pos << 16) | wParamLow), IntPtr.Zero);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !InStrip(e.X)) return;
            SCROLLINFO si;
            if (!GetVert(out si)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(si, out trackTop, out trackLen, out ty, out th)) return;
            if (e.Y >= ty && e.Y < ty + th)
            {
                dragThumb = true;
                dragGrabY = e.Y - ty;
                dragPaintY = ty;         // 批156k: 首帧即按当前位置画, 避免按下瞬间闪回
                lastDragPos = -1;
                DragStarts++;
                Capture = true;
                RefreshBar();
            }
            else SendScroll(e.Y < ty ? SB_PAGEUP : SB_PAGEDOWN, 0);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool over = InStrip(e.X);
            if (over != barHot) { barHot = over; RefreshBarHot(); }
            if (!dragThumb) return;
            SCROLLINFO si;
            if (!GetVert(out si)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(si, out trackTop, out trackLen, out ty, out th)) return;
            int maxTop = si.nMax + 1 - si.nPage;
            if (maxTop <= 0) return;
            int pos = (int)Math.Round((e.Y - trackTop - dragGrabY) * (double)maxTop / Math.Max(1, trackLen - th));
            pos = Math.Max(0, Math.Min(maxTop, pos));
            // 批156k: 滑块绘制位置由鼠标直接驱动 (nPos 在 track 期间不回写), clamp 进轨道;
            // 鼠标每动一格就重画一格 —— 这才是"跟手"。
            dragPaintY = Math.Max(trackTop, Math.Min(trackTop + trackLen - th, e.Y - dragGrabY));
            lastDragPos = pos;
            DragMoves++;
            SendScroll(SB_THUMBTRACK, pos);
            RefreshBar();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragThumb)
            {
                dragThumb = false;
                Capture = false;
                // 批156k: RichEdit 要收到 SB_THUMBPOSITION 才把 nPos 落定到最终位置
                // (SB_THUMBTRACK 期间 nPos 一直停在旧值), 不发的话松手后滑块会弹回。
                if (lastDragPos >= 0) SendScroll(SB_THUMBPOSITION, lastDragPos);
                lastDragPos = -1;
                dragPaintY = -1;
                RefreshBar();
            }
        }

        /// <summary>滚轮落在条带上时转发给日志框 (正文区滚轮由文本框原生处理, 不经过这里)。</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Inner.IsHandleCreated || e.Delta == 0) return;
            var p = PointToScreen(e.Location);
            SendMessage(Inner.Handle, WM_MOUSEWHEEL,
                (IntPtr)((e.Delta << 16) & unchecked((int)0xFFFF0000)),
                (IntPtr)(((p.Y & 0xFFFF) << 16) | (p.X & 0xFFFF)));
        }
    }

    /// <summary>
    /// 会汇报滚动、且**原生滚动条永不占位/永不绘制**的 ListView (批121; 批123 列宽策略反转)。
    /// <para>拦 <see cref="WM_NCCALCSIZE"/>: 系统默认会为可见的原生滚动条留出非客户区
    /// (client 缩一圈) —— 这里把那条留位扩回 client, 原生条被整个盖进客户区之下;
    /// client 尺寸因此与滚动条状态**无关** —— 不会出现"竖条出现 → client 变窄 → 列宽
    /// 重排 → 又触发布局"的环形依赖 (加宽窗口再校正的老方案在 ListView 上就是这么震荡的)。
    /// <see cref="WM_NCPAINT"/> 直接吞掉: 滚动条只在非客户区绘制, 子窗口没有边框可画,
    /// 吞掉后任何瞬态/残迹 (列头行右端的小箭头碎块) 都不再出现。</para>
    /// <para>批123: LV 自己的内部布局宽 = client - 一条原生竖条宽 (竖条在时) —— 批122
    /// 把列头硬拉回全宽是错方向: LV 内部仍按窄宽排版, 列总宽 (按全 client 算) 大于内部宽
    /// → LV 以为要横向滚动, 行能横移而列头被我们钉在 x=0 → 行动了列头不动 (错位)。
    /// 正解是反过来: 列宽总和**跟随 LV 排出来的列头宽** (<see cref="HeaderWidthPx"/>) ——
    /// 三方 (列头/列/行) 恒等, 横向滚动失去存在理由。竖条翻转 / WM_SIZE / WM_PAINT 之后
    /// 发 <see cref="LayoutSettled"/>, 让窗体把列宽重新对齐; 滚动本身发 <see cref="Scrolled"/>
    /// 供壳画自绘细滑条。</para>
    /// <para>批124: 列头结尾分隔线用 Region 裁掉 (见 <see cref="ClipHeaderEnd"/>);
    /// 分隔条拖动保留 (批123 曾禁, 用户要求恢复), 由窗体区分用户拖动/程序设宽。</para>
    /// </summary>
    class ScrollListView : ListView
    {
        public event EventHandler Scrolled;
        /// <summary>LV 刚做完自己的布局 (列头重排/竖条翻转) —— 窗体该把列宽对齐了。</summary>
        public event EventHandler LayoutSettled;
        const int WM_NCCALCSIZE = 0x0083, WM_NCPAINT = 0x0085;
        const int WM_VSCROLL = 0x115, WM_HSCROLL = 0x114, WM_MOUSEWHEEL = 0x20A;
        const int LVM_SETEXTENDEDLISTVIEWSTYLE = 0x1036, LVM_GETEXTENDEDLISTVIEWSTYLE = 0x1037;
        const int LVS_EX_DOUBLEBUFFER = 0x00010000;
        const int GWL_STYLE = -16;
        const int WS_VSCROLL = 0x00200000, WS_HSCROLL = 0x00100000;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct NCCALCSIZE_PARAMS { public RECT rgrc0, rgrc1, rgrc2; public IntPtr lppos; }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, ref RECT rc);
        const int LVM_GETHEADER = 0x101F;

        int lastBarStyle = -1;   // 上次 NCCALCSIZE 时的滚动条 style 位 (检测翻转 → 通知壳)
        // 批134: LV 的 WM_PAINT 自己也会再排一次列头, 若每次都发 LayoutSettled → 窗体重设
        // 列宽 → 又一圈 WM_PAINT, 快速缩放时实测 12 步能放大到 3000+ 次原生重绘。
        // 只有几何/滚动条样式真变了才通知一次; 中间重复 WM_PAINT 不再自激。
        int lastSettledW = -1, lastSettledH = -1, lastSettledStyle = -2, lastSettledCols = -1;
        internal int SettledFires;    // 探针诊断: LayoutSettled 真正发出的次数
        internal int PaintCount;   // 批133 诊断 (探针读): 快速缩放期间 WM_PAINT 次数

        /// <summary>原生竖条 style 位是否在 (LV 决定显示竖条时置位, 与我们的吸收无关)。</summary>
        public bool VBarVisible
        {
            get { return IsHandleCreated && (GetWindowLong(Handle, GWL_STYLE) & WS_VSCROLL) != 0; }
        }

        /// <summary>
        /// 原生横向条 style 位是否在 (批125): LV 决定要横向滚动时置位 —— 这是"该不该有横向
        /// 滑条"的权威信号 (NCCALCSIZE 的吸收与壳的底部留带都跟着它走)。GetScrollInfo 的
        /// 量程在"收窄回不再滚"的瞬间可能读到旧值, style 位由系统维护, 不会有陈旧问题。
        /// </summary>
        public bool HBarVisible
        {
            get { return IsHandleCreated && (GetWindowLong(Handle, GWL_STYLE) & WS_HSCROLL) != 0; }
        }

        /// <summary>
        /// LV 自己排出来的列头宽 (批123) —— 它等于 LV 的内部布局宽 (竖条在时窄一条条宽)。
        /// 这是列宽分配的**唯一权威**: 列总宽对齐它, 行/列头/列三方恒一致, 永不横滚。
        /// 句柄没建或量不到时返回 -1 (调用方退回 ClientSize.Width)。
        /// </summary>
        public int HeaderWidthPx
        {
            get
            {
                if (!IsHandleCreated) return -1;
                try
                {
                    IntPtr hh = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                    var rc = new RECT();
                    if (hh == IntPtr.Zero || !GetWindowRect(hh, ref rc)) return -1;
                    return rc.Right - rc.Left;
                }
                catch { return -1; }
            }
        }

        /// <summary>
        /// 分隔条拖动保留 (批124, 批123 曾整体禁掉): 用户可以拖动调整列宽, 结果被尊重;
        /// 窗体侧用 ColumnWidthChanged 记住"用户调过", 自动对齐让位 (见校准窗 LayoutListCols)。
        /// </summary>

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern int CombineRgn(IntPtr hDest, IntPtr hSrc1, IntPtr hSrc2, int mode);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hWnd);

        int headerClipW = -1;   // 已套用裁剪的列头宽 (同宽不重复套, 防闪烁)
        int headerClipT = -1;   // 裁剪时记住的列总宽: 悬空分隔线在 x=总宽, 总宽变了要重裁

        /// <summary>
        /// 裁掉列头右端的结尾分隔线 (批124; 批125 升级): 列头控件永远在**最后一列的右缘**
        /// 画一条分隔线 —— 自动对齐时列总宽 == 列头宽, 它贴在右框 (x=w-1), 裁掉最右 2px 即可;
        /// 用户拖窄某列后 (批125: 手动列宽被尊重, 不再自动补差) 列总宽 T < 列头宽 w, 这条线
        /// 悬在 x=T —— 不在最右 2px 的裁剪带里, 又露出来了 (用户截图实锤)。
        /// Region 改成"整个列头矩形 MINUS x=T 处 3px 竖条"的组合区域: 无论 T 在哪, 结尾线
        /// 都被挖掉; 正常态 T==w-1 时挖洞与右缘裁剪带重合, 效果同批124。
        /// </summary>
        void ClipHeaderEnd()
        {
            if (!IsHandleCreated) return;
            try
            {
                IntPtr hh = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                var rc = new RECT();
                if (hh == IntPtr.Zero || !GetWindowRect(hh, ref rc)) return;
                int w = rc.Right - rc.Left;
                int total = 0;
                foreach (ColumnHeader col in Columns) total += col.Width;
                if (w <= 4 || (w == headerClipW && total == headerClipT)) return;
                IntPtr rgn = CreateRectRgn(0, 0, w - 2, rc.Bottom - rc.Top);   // 批124 的右缘裁剪
                // 列总宽 T 落在列头内部 (T < w) 时, 结尾分隔线悬在 x=T-1: 从区域里挖掉 3px 竖条。
                // T 距右缘只剩 1~2px 时挖洞与右缘裁剪带重叠 —— DIFF 只减不增, 结果仍正确。
                if (total < w)
                {
                    IntPtr hole = CreateRectRgn(total - 1, 0, total + 2, rc.Bottom - rc.Top);
                    IntPtr combined = CreateRectRgn(0, 0, 0, 0);
                    if (CombineRgn(combined, rgn, hole, 4 /*RGN_DIFF*/) != 0)
                    {
                        DeleteObject(rgn);
                        rgn = combined;
                    }
                    else { DeleteObject(hole); DeleteObject(combined); }
                }
                // bRedraw 必须为 true: 裁剪前已经画上去的分隔线像素不会自己消失 (实测溢出态
                // 截图残留), 让系统立刻按新 Region 重绘列头。
                if (SetWindowRgn(hh, rgn, true) != 0) { headerClipW = w; headerClipT = total; }
                else DeleteObject(rgn);   // 系统拒收才自己释放; 收了就归系统管
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // 批125: 打开 LV 自带双缓冲 —— 拖分隔条/滚动时整片重绘走缓冲, 行文字不再闪烁。
            SendMessage(Handle, LVM_SETEXTENDEDLISTVIEWSTYLE,
                (IntPtr)LVS_EX_DOUBLEBUFFER, (IntPtr)LVS_EX_DOUBLEBUFFER);
        }

        protected override void WndProc(ref Message m)
        {
            // 批134: 同日志框 —— ListView 自己会铺背景, 别让系统在 WM_PAINT 前擦一遍
            // (快速缩放时那层空帧就是滚动条/文字闪的来源之一); 实时绘制不受影响。
            if (m.Msg == 0x0014 /* WM_ERASEBKGND */) { m.Result = (IntPtr)1; return; }
            if (m.Msg == 0x000F) PaintCount++;   // 批133 诊断: 快速缩放期间 WM_PAINT 次数
            if (m.Msg == WM_NCPAINT)
            {
                // 原生滚动条的绘制只发生在这里; 吞掉 = 任何状态下都看不到原生条残迹。
                // 滚动条条区已被 WM_NCCALCSIZE 吸进 client, 留着它画只会画出碎片。
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                base.DefWndProc(ref m);   // 系统先按默认算 (滚动条可见时留出非客户区)
                var ncp = (NCCALCSIZE_PARAMS)System.Runtime.InteropServices.Marshal.PtrToStructure(
                    m.LParam, typeof(NCCALCSIZE_PARAMS));
                int style = GetWindowLong(Handle, GWL_STYLE) & (WS_VSCROLL | WS_HSCROLL);
                if ((style & WS_VSCROLL) != 0)
                    ncp.rgrc0.Right += SystemInformation.VerticalScrollBarWidth;
                if ((style & WS_HSCROLL) != 0)
                    ncp.rgrc0.Bottom += SystemInformation.HorizontalScrollBarHeight;
                System.Runtime.InteropServices.Marshal.StructureToPtr(ncp, m.LParam, false);
                m.Result = IntPtr.Zero;
                if (style != lastBarStyle)
                {
                    bool first = lastBarStyle == -1;
                    // 批126: 横向条从有到无 (列拖窄回视口内) —— LV 不重置横向滚动位置
                    // (实测量程已空、内容还停在旧偏移 283px), 强制 SB_LEFT 归零对齐。
                    bool hCleared = (lastBarStyle & WS_HSCROLL) != 0 && (style & WS_HSCROLL) == 0;
                    lastBarStyle = style;
                    if (!first)
                    {
                        var h = Scrolled;   // 竖条翻转: 壳重画滑条
                        if (h != null) h(this, EventArgs.Empty);
                        // LV 稍后会按新的内部宽重排列头 —— 等它排完再对齐列宽
                        BeginInvoke((Action)FireSettled);
                        if (hCleared) BeginInvoke((Action)ResetHPos);
                    }
                }
                return;
            }
            bool isSize = m.Msg == 0x0005;             // WM_SIZE: LV 在里面重排列头
            bool isPaint = m.Msg == 0x000F;            // WM_PAINT: 首绘/重绘时 LV 也会再排一次列头
            base.WndProc(ref m);
            if (isSize || isPaint) FireSettled();      // base 排完列头, 窗体跟着对齐列宽
            else if (m.Msg == WM_VSCROLL || m.Msg == WM_HSCROLL || m.Msg == WM_MOUSEWHEEL)
            {
                // 批125: 横向滚动 (用户拖宽列导致溢出) 也要上报 —— 壳据此画底部细滑条。
                var h = Scrolled;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        void FireSettled()
        {
            int wNow = ClientSize.Width, hNow = ClientSize.Height;
            int styleNow = IsHandleCreated
                ? GetWindowLong(Handle, GWL_STYLE) & (WS_VSCROLL | WS_HSCROLL) : -1;
            int colSum = 0;
            foreach (ColumnHeader col in Columns) colSum += col.Width;
            // 列头重排引起的重复 WM_PAINT: 几何/滚动样式/列总宽都没变才跳过 (重绘风暴放大器)。
            // 列总宽要算进 key: DPI 缩放或初始布局后列宽被改过, 窗体还得再排一次。
            // ClipHeaderEnd 自带同宽跳过, 仍照常调一次以兜住用户拖列后的总宽变化。
            if (wNow == lastSettledW && hNow == lastSettledH && styleNow == lastSettledStyle
                && colSum == lastSettledCols)
            {
                ClipHeaderEnd();
                return;
            }
            lastSettledW = wNow; lastSettledH = hNow; lastSettledStyle = styleNow;
            lastSettledCols = colSum;
            SettledFires++;
            var h = LayoutSettled;
            if (h != null) h(this, EventArgs.Empty);
            ClipHeaderEnd();   // LV 刚排完列头, 顺手把结尾分隔线裁掉 (宽度变了会重裁)
        }

        /// <summary>
        /// 批126: 横向条 ON→OFF 翻转后 LV 不会自己把横向滚动位置归零 —— 量程已空但内容
        /// 还停在旧偏移, 视觉上整片左移、悬空分隔线的黑像素就在那。补一条 SB_LEFT 让
        /// LV 把内容拉回 x=0 (BeginInvoke 出栈, 等 LV 内部布局稳定后再发)。
        /// </summary>
        public int HResetCount;   // 探针诊断: ResetHPos 实际执行次数

        void ResetHPos()
        {
            if (!IsHandleCreated) return;
            HResetCount++;
            // 横条 ON→OFF 翻转时 LV 可能仍停在旧横滚偏移 (量程已空, SB_LEFT 被忽略) ——
            // LVM_SCROLL 按像素负向滚动把内容拉回 x=0。列头跟着内容滚是 LV 的正常行为,
            // 归零后它自然复位 (实测 hdrLeftOff 283→0), 不需要手动摆列头。
            SendMessage(Handle, 0x1014 /*LVM_SCROLL*/, (IntPtr)(-100000), IntPtr.Zero);
        }
    }

    /// <summary>
    /// 列表圆角壳 (批120; 批121 滚动条重做): 包 ListView, 与 RoundLogShell 同一套观感 ——
    /// 圆角浅灰描边 + 右侧 4px 圆头细滑条。原生滚动条由 <see cref="ScrollListView"/> 的
    /// WM_NCCALCSIZE 处理吸进 client (不可见、点不到), 滚动机制原样保留; 壳只负责在右侧
    /// 滑条带里画自绘细滑条 —— 内容一屏放得下时不画 ("显示完全就不要滚动条"); 横向永远
    /// 不滚 (列总宽由窗体对齐 LV 的列头宽, 批123)。
    /// </summary>
    class RoundListShell : Panel
    {
        static Color BorderCol { get { return OutputCardControl.BorderColor; } }   // 与日志壳/卡片同一套浅灰框
        static readonly Color ThumbColor = Color.FromArgb(198, 203, 211);          // 与日志滑条同一支灰
        static readonly Color ThumbHotColor = Color.FromArgb(172, 178, 188);       // 悬停/拖拽加深一档
        static int CornerRadius { get { return NoFocusSplitContainer.WindowRadiusPx; } }   // 与窗口圆角同一弧度
        static int BarW { get { return Dpi.S(4); } }      // 滑条粗细 (与日志壳一致)
        // 批130: 四边留白统一 (用户: "上下左右留白要一致, 滚动条放留白中, 留白刚好裹住滚动条")。
        // 滚动条画在这条留白内、不占内容区 —— 出现/消失不再改变列表高度。
        static int Pad { get { return Dpi.S(10); } }

        public readonly ListView Inner;
        readonly ScrollListView scrollable;               // Inner 的强类型视图 (不是 ScrollListView 时为 null)
        bool barHot;                 // 鼠标悬停在滑条带上
        bool dragThumb;              // 正在拖拽滑块
        int dragGrabY;               // 按下点相对滑块顶边的偏移 (拖拽中保持不跳)
        int clientEnd;               // 列表可视右缘 (壳坐标, 不含): 右侧留白带自此到边框, 滑条在其中居中
        // 批125: 横向滑条 (用户把列拖得比视口宽时出现, 与日志/竖向同一套观感)
        bool hbar;                   // 底部横向滑条是否在显示 (列总宽 > 视口宽)
        bool dragHThumb;             // 正在拖拽横向滑块
        int dragGrabX;               // 按下点相对横向滑块左缘的偏移
        int hStripTop;               // 底部滑条带起点 (壳坐标); 批130: 恒 = Height-Pad (留白带)
        // 批125 诊断 (探针读): RefreshBar 调用计数 / 最近判定 / 量程读数 / 原生横条 style 位
        internal int HFlipCount, DbgHMax, DbgHPage;
        internal bool DbgHBarNeed, DbgHStyle;
        // 批130 诊断 (探针读): 横条按下/拖拽消息次数 —— 验证"能用鼠标拖动"
        internal int HDragStarts, HDragMoves;
        // 批131 诊断 (探针读): 竖条按下/拖拽消息次数 —— ListView 同样不响应 SB_THUMBTRACK
        internal int VDragStarts, VDragMoves;

        const int SB_VERT = 1;
        const int SB_HORZ = 0;
        const int SB_PAGEUP = 2, SB_PAGEDOWN = 3, SB_THUMBTRACK = 5;
        const int WM_VSCROLL = 0x115, WM_HSCROLL = 0x114, WM_MOUSEWHEEL = 0x20A;
        const int LVM_SCROLL = 0x1014;   // 批130: ListView 对 SB_THUMBTRACK 不响应, 拖拽改走它按像素滚

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct SCROLLINFO
        {
            public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hWnd, int nBar, ref SCROLLINFO si);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public RoundListShell(ListView list)
        {
            Inner = list;
            scrollable = list as ScrollListView;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
            list.BorderStyle = BorderStyle.None;      // 3D 边框不要, 圆角描边由外壳画
            Controls.Add(list);
            if (scrollable != null)
            {
                scrollable.Scrolled += delegate { RefreshBar(); };
                // 批125: 列宽变化 (拖分隔条) 会改横向量程 —— LV 每次重排完布局都来核对
                // 横向滑条该不该出现; 量程翻转时 RefreshBar 里会重摆 Inner 并全重画。
                scrollable.LayoutSettled += delegate { RefreshBar(); };
            }
            // 竖条出现/消失会改 client 宽: 重新摆窗口 + 重画滑条 (Item 增删/尺寸变化都会走到)
            list.ClientSizeChanged += delegate { Recalc(); RefreshBar(); };
            Size = list.Size;
        }

        /// <summary>Item 增删后由窗体调用: 滚动量程变了, 重摆窗口并重画滑条。</summary>
        internal void SyncBar()
        {
            forceRecalc = true;   // 批131: 量程变了, 突破尺寸守卫重摆
            Recalc();
            RefreshBar();
        }

        /// <summary>
        /// 摆列表窗口 + 裁区域 (与日志壳同一套): Inner 窗口比可视区加宽一条原生竖条宽
        /// (系统量度 SM_CXVSCROLL, 再按实测 ClientSize 自校正一次), 然后 Region 裁在
        /// client 矩形内 —— 右缘排除原生竖条, 底缘排除原生横条, 两者整条不可见、点不到。
        /// <para>批125: 横向滑条在显示时 (列拖得比视口宽), 底部再让出一条滑条带 ——
        /// 横向原生条已被 NCCALCSIZE 吸进 client (不可见), 这条带画的是自绘细滑条。</para>
        /// </summary>
        void Recalc()
        {
            if (Inner == null || IsDisposed) return;
            // 批131: 缩放时 Resize/ClientSizeChanged/LayoutSettled 连发, 尺寸没变就别重摆+
            // 重建 Region —— 两者都会强制 ListView 整片重绘 (缩放时滚动条/文字闪)。
            int padNow = Pad;
            int ihNow = Math.Max(1, Height - 2 - 2 * padNow);
            int listWNow = Math.Max(padNow + 40, Width - 2 - 2 * padNow);
            if (Width == lastShellW && Height == lastShellH && listWNow == lastListW
                && Inner.IsHandleCreated && !forceRecalc) return;
            lastShellW = Width; lastShellH = Height; lastListW = listWNow; forceRecalc = false;
            RecalcCount++;
            // 批130: 四边留白一致 (Pad), 列表内容区 = 壳 - 2*Pad, 横条出现与否都不改内容区高度
            // —— 原来的做法 hbar 时把 ih 减掉 StripH, 列表会突然缩一截、内容跳动。
            int pad = Pad;
            int ih = Math.Max(1, Height - 2 - 2 * pad);
            int listW = Math.Max(pad + 40, Width - 2 - 2 * pad);
            Inner.SetBounds(1 + pad, 1 + pad, listW, ih);
            clientEnd = 1 + pad + listW;         // 右侧留白带自此到边框, 滑条在其中居中
            hStripTop = Height - 1 - pad;        // 底部留白带起点 (恒在, 不随 hbar 变)
            Region old = Inner.Region;
            // 区域在 Inner 自己的坐标里: 圆角路径 (平移掉外壳内衬) 与窗口矩形求交。
            // 原生滚动条已被 ScrollListView 的 WM_NCCALCSIZE 吸进 client, 不会出现在窗口右缘。
            using (var path = UiDraw.RoundRect(
                new RectangleF(-(1f + pad), -(1f + pad), Width - 2f, Height - 2f), CornerRadius - 1f))
            {
                var reg = new Region(path);
                reg.Intersect(new Rectangle(0, 0, listW, ih));
                Inner.Region = reg;
            }
            if (old != null) old.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((Action)Recalc);   // 等消息循环走起来再摆 (与日志壳同理)
        }

        protected override void OnResize(EventArgs eventargs)
        {
            base.OnResize(eventargs);
            Recalc();                      // DPI 缩放/布局变化时列表每步跟随
        }

        /// <summary>滚动位置/量程变了: 右侧留白带重画竖向滑条; 横向量程翻转时重摆再全重画。</summary>
        void RefreshBar()
        {
            // 批125: 横向滑条需求翻转 (列拖得比视口宽 → 出现; 拖窄回缩 → 消失) ——
            // Inner 高度要让出/收回底部滑条带, 必须 Recalc 重摆, 并整壳重画。
            bool need = HBarNeeded();
            // 批125 诊断 (探针读): 翻转计数 + 最近一次判定依据
            HFlipCount++;
            DbgHBarNeed = need;
            SCROLLINFO dbg;
            if (GetHorz(out dbg)) { DbgHMax = dbg.nMax; DbgHPage = dbg.nPage; } else { DbgHMax = -1; DbgHPage = -1; }
            DbgHStyle = scrollable != null && scrollable.HBarVisible;
            if (need != hbar)
            {
                hbar = need;
                HFlipReal++;      // 批132 诊断: 真实翻转次数
                // 批132: 批130 起 hbar 已不占内容区高度 (hStripTop 恒定), 这里**不必**
                // forceRecalc+整壳 Invalidate —— 快速缩放时列宽在临界宽度反复跨越会让
                // hbar 反复翻转, 每次整壳重绘 = 用户看到的"滚动条出现并闪烁"。
                // hbar 已进下方几何守卫的 key, 翻转必然放行一次, 只失效右/底两条滑条带。
            }
            int from = clientEnd > 0 ? clientEnd : Width - Pad - 1;
            // 批131: ScrollListView 每次 WM_PAINT 都发 LayoutSettled → 这里若无条件 Invalidate
            // 会再激起一次 WM_PAINT, 缩放时逐帧抖动。滑块几何/可见性没变就别重画。
            SCROLLINFO vv, hh2;
            bool vGot = GetVert(out vv), hGot = GetHorz(out hh2);
            int vk = vGot ? (vv.nPos * 65536 + vv.nPage) : -1;
            int hk = hGot ? (hh2.nPos * 65536 + hh2.nPage) : -1;
            bool hotNow = barHot || dragThumb || dragHThumb;
            if (vk == lastVKey && hk == lastHKey && from == lastStripFrom
                && hbar == lastHBar && hotNow == lastHot)
                return;
            lastVKey = vk; lastHKey = hk; lastStripFrom = from; lastHBar = hbar; lastHot = hotNow;
            InvalidateCount++;
            Invalidate(new Rectangle(from, 0, Width - from, Height));
            // 批132: hbar 翻到 false 也要失效底带 —— 否则上一帧的自绘滑条留在留白里成残影
            // (修复前靠整壳 Invalidate 顺带擦掉, 现在只失效条带, 必须显式覆盖)。
            if (hStripTop < Height)
                Invalidate(new Rectangle(0, hStripTop, clientEnd, Height - hStripTop));
        }
        int lastVKey = int.MinValue, lastHKey = int.MinValue, lastStripFrom = -1;
        bool lastHBar, lastHot;
        int lastShellW = -1, lastShellH = -1, lastListW = -1;
        bool forceRecalc;
        // 批131 诊断 (探针读): 守卫放行、真正 Invalidate 的次数。
        internal int InvalidateCount;
        // 批132 诊断 (探针读): hbar 真实翻转次数 / 真正重摆+重建 Region 的次数。
        // 修复前每次 hbar 翻转都 forceRecalc→Recalc++, 强制 ListView 整片重绘 = 滚动条闪。
        internal int HFlipReal, RecalcCount;

        /// <summary>当前竖向滚动信息 (nMax/nPage/nPos, 行单位); 句柄未建或读不到返回 false。</summary>
        bool GetVert(out SCROLLINFO si)
        {
            si = new SCROLLINFO();
            if (Inner == null || !Inner.IsHandleCreated) return false;
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = 0x1 | 0x2 | 0x4;    // SIF_RANGE | SIF_PAGE | SIF_POS
            return GetScrollInfo(Inner.Handle, SB_VERT, ref si) && si.nMax > 0;
        }

        /// <summary>当前横向滚动信息 (像素单位); 句柄未建或读不到返回 false。</summary>
        bool GetHorz(out SCROLLINFO si)
        {
            si = new SCROLLINFO();
            if (Inner == null || !Inner.IsHandleCreated) return false;
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = 0x1 | 0x2 | 0x4;
            return GetScrollInfo(Inner.Handle, SB_HORZ, ref si) && si.nMax > 0;
        }

        /// <summary>
        /// 横向滑条该不该出现 (批125): 以 LV 的原生横条 style 位为准 (系统维护, 无陈旧问题;
        /// style 翻转时 ScrollListView 的 NCCALCSIZE 检测会发 Scrolled, 这里必被调用到)。
        /// GetScrollInfo 量程只用来画滑块几何 —— "收窄回不再滚"的瞬间量程可能还是旧值。
        /// </summary>
        bool HBarNeeded()
        {
            return scrollable != null && scrollable.HBarVisible
                && Width - 2 >= Pad * 2 + BarW * 4;   // 壳太窄画不下就不画
        }

        /// <summary>算滑块几何 (条带内 trackTop..trackLen, 滑块顶 y 与高); 不需要滚动返回 false。</summary>
        bool ThumbGeometry(SCROLLINFO si, out int trackTop, out int trackLen, out int ty, out int th)
        {
            ty = th = 0;
            trackTop = Pad;
            trackLen = Height - 1 - trackTop * 2;
            if (si.nPage >= si.nMax + 1 || trackLen < BarW * 4) return false;   // 全部可见/太矮 → 不画
            th = Math.Max(Dpi.S(18), (int)((long)trackLen * si.nPage / (si.nMax + 1)));
            if (th > trackLen) th = trackLen;
            int maxTop = si.nMax + 1 - si.nPage;
            ty = trackTop + (maxTop > 0 ? (int)((long)(trackLen - th) * si.nPos / maxTop) : 0);
            return true;
        }

        void DrawBar(Graphics g)
        {
            SCROLLINFO si;
            if (!GetVert(out si)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(si, out trackTop, out trackLen, out ty, out th)) return;
            // 批130: 滑条在右侧留白带 (clientEnd .. 边框) 内水平居中
            int zoneL = clientEnd > 0 ? clientEnd : Width - 1 - Pad;
            int zoneW = (Width - 2) - zoneL + 1;
            int bx = zoneL + Math.Max(0, (zoneW - BarW) / 2);
            using (var path = UiDraw.RoundRect(new RectangleF(bx, ty, BarW, th), BarW / 2f))
            using (var b = new SolidBrush(barHot || dragThumb ? ThumbHotColor : ThumbColor))
                g.FillPath(b, path);
        }

        /// <summary>横向滑块几何 (条带内 trackLeft..trackLen, 滑块左 x 与宽); 不需要滚动返回 false。</summary>
        bool HThumbGeometry(SCROLLINFO si, out int trackLeft, out int trackLen, out int tx, out int tw)
        {
            tx = tw = 0;
            trackLeft = Pad;
            trackLen = clientEnd - 1 - trackLeft * 2;   // 底带横贯可视宽 (右侧竖条带之外)
            if (trackLen < BarW * 4) return false;
            tw = Math.Max(Dpi.S(18), (int)((long)trackLen * si.nPage / (si.nMax + 1)));
            if (tw > trackLen) tw = trackLen;
            int maxLeft = si.nMax + 1 - si.nPage;
            tx = trackLeft + (maxLeft > 0 ? (int)((long)(trackLen - tw) * si.nPos / maxLeft) : 0);
            return true;
        }

        void DrawHBar(Graphics g)
        {
            if (!hbar) return;
            SCROLLINFO si;
            if (!GetHorz(out si) || si.nPage >= si.nMax + 1) return;
            int trackLeft, trackLen, tx, tw;
            if (!HThumbGeometry(si, out trackLeft, out trackLen, out tx, out tw)) return;
            // 批130: 滑条在底部留白带内垂直居中 (hStripTop .. 边框)
            int zoneT = hStripTop > 0 ? hStripTop : Height - 1 - Pad;
            int zoneH = (Height - 2) - zoneT + 1;
            int by = zoneT + Math.Max(0, (zoneH - BarW) / 2);
            using (var path = UiDraw.RoundRect(new RectangleF(tx, by, tw, BarW), BarW / 2f))
            using (var b = new SolidBrush(dragHThumb ? ThumbHotColor : ThumbColor))
                g.FillPath(b, path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            // 圆角外四个小角补成父容器底色 (与日志壳同一手法)
            Color outside = Parent != null ? Parent.BackColor : SystemColors.Control;
            using (var b = new SolidBrush(outside)) g.FillRectangle(b, ClientRectangle);

            using (var path = UiDraw.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), CornerRadius))
            using (var fill = new SolidBrush(Inner.BackColor))
                g.FillPath(fill, path);

            DrawBar(g);
            DrawHBar(g);   // 批125: 横向滑条 (列溢出时才出现)

            // 边框最后画: 同一套浅灰细边, 半像素对齐
            using (var path = UiDraw.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), CornerRadius))
            using (var pen = new Pen(BorderCol, 1f))
                g.DrawPath(pen, path);
        }

        // ---- 滑条交互: 条带在 Inner 区域之外 (被 Inner 的窗口区域排除), 事件全落在外壳 ----

        bool InStrip(int x)
        {
            int from = clientEnd > 0 ? clientEnd : Width - 1 - Pad;
            return x >= from;
        }

        /// <summary>点是否落在底部滑条带 (批125, 仅横向滑条在显示时)。</summary>
        bool InBottomStrip(int y)
        {
            return hbar && y >= hStripTop;
        }

        void SendScroll(int wParamLow, int pos)
        {
            if (!Inner.IsHandleCreated) return;
            SendMessage(Inner.Handle, WM_VSCROLL, (IntPtr)((pos << 16) | wParamLow), IntPtr.Zero);
        }

        void SendScrollH(int wParamLow, int pos)
        {
            if (!Inner.IsHandleCreated) return;
            SendMessage(Inner.Handle, WM_HSCROLL, (IntPtr)((pos << 16) | wParamLow), IntPtr.Zero);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            // 批125: 底部滑条带 —— 横向滑块拖拽 / 带上翻页
            if (InBottomStrip(e.Y))
            {
                SCROLLINFO si;
                if (!GetHorz(out si) || si.nPage >= si.nMax + 1) return;
                int hTrackLeft, hTrackLen, hx, hw;
                if (!HThumbGeometry(si, out hTrackLeft, out hTrackLen, out hx, out hw)) return;
                if (e.X >= hx && e.X < hx + hw)
                {
                    dragHThumb = true;
                    dragGrabX = e.X - hx;
                    Capture = true;
                    HDragStarts++;
                }
                else SendScrollH(e.X < hx ? SB_PAGEUP : SB_PAGEDOWN, 0);
                return;
            }
            if (!InStrip(e.X)) return;
            SCROLLINFO sv;
            if (!GetVert(out sv)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(sv, out trackTop, out trackLen, out ty, out th)) return;
            if (e.Y >= ty && e.Y < ty + th)
            {
                dragThumb = true;
                dragGrabY = e.Y - ty;
                Capture = true;
                VDragStarts++;                 // 批131 诊断
            }
            else SendScroll(e.Y < ty ? SB_PAGEUP : SB_PAGEDOWN, 0);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool over = InStrip(e.X) && !InBottomStrip(e.Y);
            if (over != barHot) { barHot = over; RefreshBar(); }
            // 批125: 横向滑块拖拽
            if (dragHThumb)
            {
                SCROLLINFO si;
                if (!GetHorz(out si)) { return; }
                int hTrackLeft, hTrackLen, hx, hw;
                if (!HThumbGeometry(si, out hTrackLeft, out hTrackLen, out hx, out hw)) return;
                int maxLeft = si.nMax + 1 - si.nPage;
                if (maxLeft <= 0) return;
                int pos = (int)Math.Round((e.X - hTrackLeft - dragGrabX) * (double)maxLeft / Math.Max(1, hTrackLen - hw));
                pos = Math.Max(0, Math.Min(maxLeft, pos));
                // 批130: ListView 忽略 WM_HSCROLL/SB_THUMBTRACK (实测 moves=6 但 pos 不变) ——
                // 改发 LVM_SCROLL 按像素滚动: 目标像素 - 当前 pos, 增量驱动。随后 Scrolled
                // 事件会由 ScrollListView.WndProc 上报, 壳重画滑块。
                int delta = pos - si.nPos;
                if (delta != 0 && Inner.IsHandleCreated)
                    SendMessage(Inner.Handle, LVM_SCROLL, (IntPtr)delta, IntPtr.Zero);
                HDragMoves++;
                return;
            }
            if (!dragThumb) return;
            SCROLLINFO sv;
            if (!GetVert(out sv)) return;
            int trackTop, trackLen2, ty, th;
            if (!ThumbGeometry(sv, out trackTop, out trackLen2, out ty, out th)) return;
            int maxTop = sv.nMax + 1 - sv.nPage;
            if (maxTop <= 0) return;
            int posv = (int)Math.Round((e.Y - trackTop - dragGrabY) * (double)maxTop / Math.Max(1, trackLen2 - th));
            posv = Math.Max(0, Math.Min(maxTop, posv));
            // 批131: 与横条同病 —— ListView 忽略 WM_VSCROLL/SB_THUMBTRACK (实测
            // starts=1/moves=7 但 pos 0→0)。改走 LVM_SCROLL: 纵向像素增量放 lParam,
            // nPos 是行单位, 乘行高换成像素; 当前行与拖拽目标行的差即增量。
            int rowH = Inner.Items.Count > 0
                ? Inner.GetItemRect(0, ItemBoundsPortion.Entire).Height
                : Math.Max(1, Dpi.S(21));
            int deltaY = (posv - sv.nPos) * rowH;
            if (deltaY != 0 && Inner.IsHandleCreated)
                SendMessage(Inner.Handle, LVM_SCROLL, IntPtr.Zero, (IntPtr)deltaY);
            VDragMoves++;                      // 批131 诊断
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragThumb) { dragThumb = false; Capture = false; RefreshBar(); }
            if (dragHThumb) { dragHThumb = false; Capture = false; RefreshBar(); }
        }

        /// <summary>滚轮落在条带上时转发给列表 (正文区滚轮由列表原生处理, 不经过这里)。</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Inner.IsHandleCreated || e.Delta == 0) return;
            var p = PointToScreen(e.Location);
            SendMessage(Inner.Handle, WM_MOUSEWHEEL,
                (IntPtr)((e.Delta << 16) & unchecked((int)0xFFFF0000)),
                (IntPtr)(((p.Y & 0xFFFF) << 16) | (p.X & 0xFFFF)));
        }
    }

    /// <summary>
    /// 输出卡片区滚动条覆盖层: 画在卡片区窗口**之上**的窄竖条控件 (宽 = 右侧留白带),
    /// 滑条的绘制与全部鼠标交互都在它身上。为什么要一层覆盖件而不直接在壳 (<see cref="CardScrollShell"/>,
    /// 卡片区的父窗口) 上画: 父窗口的绘制被 WS_CLIPCHILDREN 语义裁进子窗口矩形之外 ——
    /// 卡片区窗口加宽后矩形盖住了整条留白带, 父窗口对滑带的失效**永远落不出 WM_PAINT**
    /// (实测 PaintCount 卡死、强制 Invalidate 也不画); 顶层兄弟控件不受这层裁剪, 画得着、点得着。
    /// 视觉与日志圆角壳 (<see cref="RoundLogShell"/>) 同一套: 4px 圆头细条, 无边框无箭头。
    /// </summary>
    class CardBarOverlay : Control
    {
        static readonly Color ThumbColor = Color.FromArgb(198, 203, 211);      // 与日志壳/下拉列表同一支灰
        static readonly Color ThumbHotColor = Color.FromArgb(172, 178, 188);   // 悬停/拖拽加深一档
        static int BarW { get { return Dpi.S(4); } }      // 滑条粗细 (设计 px, 与日志壳一致)

        public readonly CardScrollShell Shell;
        bool barHot;
        bool dragThumb;
        int dragGrabY;
        /// <summary>诊断: OnPaint 次数 / 按下滑块次数 / 拖拽落位次数 / 最近 GetScrollInfo 读数 (探针读)。</summary>
        internal int PaintCount, DragStarts, DragMoves, DbgNMax, DbgNPage, DbgNPos;
        internal bool DbgGot, DbgGeo;

        const int SB_VERT = 1;
        const int WM_MOUSEWHEEL = 0x20A;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct SCROLLINFO
        {
            public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hWnd, int nBar, ref SCROLLINFO si);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public CardBarOverlay(CardScrollShell shell)
        {
            Shell = shell;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }

        /// <summary>滚动信息/位置变了 → 重画滑条 (宿主转发卡片区的滚动通知)。</summary>
        public void RefreshBar()
        {
            // 批131: 缩放时 FitCardWidths/ClientSizeChanged 连发, 几何没变就别逐帧重画。
            SCROLLINFO si;
            bool got = GetVert(out si);
            int key = got ? (si.nPos * 65536 + si.nPage + si.nMax) : -1;
            bool hotNow = barHot || dragThumb;
            if (key == lastKey && Width == lastW && Height == lastH && hotNow == lastHot) return;
            lastKey = key; lastW = Width; lastH = Height; lastHot = hotNow;
            Invalidate();
        }
        internal void RefreshBarHot() { lastKey = int.MinValue; RefreshBar(); }
        int lastKey = int.MinValue, lastW = -1, lastH = -1;
        bool lastHot;

        /// <summary>当前竖向滚动信息 (nMax/nPage/nPos, 像素单位); 没有滚动需求返回 false。</summary>
        bool GetVert(out SCROLLINFO si)
        {
            si = new SCROLLINFO();
            var inner = Shell.Inner;
            if (inner == null || !inner.IsHandleCreated) return false;
            // 内容放得下时不画 (用户批87): 原生条被 WinForms 藏起后, GetScrollInfo 的
            // nMax/nPage 仍保留旧范围值 (实测 nMax=647 不清零), 只认它会在"放得下"
            // 时照画 —— 托管 VerticalScroll.Visible 才是真实状态。
            if (!inner.VerticalScroll.Visible) return false;
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = 0x1 | 0x2 | 0x4;    // SIF_RANGE | SIF_PAGE | SIF_POS
            bool got = GetScrollInfo(inner.Handle, SB_VERT, ref si);
            DbgGot = got; DbgNMax = si.nMax; DbgNPage = si.nPage; DbgNPos = si.nPos;
            return got && si.nMax > 0;
        }

        bool ThumbGeometry(SCROLLINFO si, out int trackTop, out int trackLen, out int ty, out int th)
        {
            ty = th = 0;
            trackTop = Dpi.S(6);
            trackLen = Height - 1 - trackTop * 2;
            bool ok = si.nPage < si.nMax + 1 && trackLen >= BarW * 4;
            DbgGeo = ok;
            if (!ok) return false;
            th = Math.Max(Dpi.S(18), (int)((long)trackLen * si.nPage / (si.nMax + 1)));
            if (th > trackLen) th = trackLen;
            int maxTop = si.nMax + 1 - si.nPage;
            ty = trackTop + (maxTop > 0 ? (int)((long)(trackLen - th) * si.nPos / maxTop) : 0);
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintCount++;
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            using (var b = new SolidBrush(BackColor))
                g.FillRectangle(b, ClientRectangle);

            SCROLLINFO si;
            if (!GetVert(out si)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(si, out trackTop, out trackLen, out ty, out th)) return;
            // 滑条贴合右框缘 (批89): 右缘离框线内缘 1 物理像素, 圆头贴着边框
            // (不再在留白带内居中 —— 用户要求"边框刚好贴合滑动条")
            int bx = Math.Max(0, Width - BarW - 1);
            using (var path = UiDraw.RoundRect(new RectangleF(bx, ty, BarW, th), BarW / 2f))
            using (var b = new SolidBrush(barHot || dragThumb ? ThumbHotColor : ThumbColor))
                g.FillPath(b, path);
        }

        // ---- 鼠标交互: 覆盖层盖在卡片区之上, 条带内的事件全落在这里 ----

        /// <summary>
        /// 落滚动位置。试过三条路 (探针 cardshell 模式实测): AutoScrollPosition 赋值
        /// 在这套布局下完全不生效 (读回恒 0)、外部 WM_VSCROLL 的 SB_THUMBTRACK/
        /// THUMBPOSITION 被忽略 —— 只有 <c>VerticalScroll.Value</c> 赋值能精确落位,
        /// 就用它; 滚动事件由 Inner.Scroll 回来刷新滑条。
        /// </summary>
        void SetScrollPos(int pos)
        {
            var inner = Shell.Inner;
            if (inner == null || !inner.IsHandleCreated) return;
            try { inner.VerticalScroll.Value = Math.Max(0, pos); }
            catch { }
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            SCROLLINFO si;
            if (!GetVert(out si)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(si, out trackTop, out trackLen, out ty, out th)) return;
            if (e.Y >= ty && e.Y < ty + th)
            {
                dragThumb = true;
                dragGrabY = e.Y - ty;
                DragStarts++;
                Capture = true;
            }
            else SetScrollPos(si.nPos + (e.Y < ty ? -trackLen : trackLen));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!barHot) { barHot = true; Invalidate(); }
            if (!dragThumb) return;
            SCROLLINFO si;
            if (!GetVert(out si)) return;
            int trackTop, trackLen, ty, th;
            if (!ThumbGeometry(si, out trackTop, out trackLen, out ty, out th)) return;
            int maxTop = si.nMax + 1 - si.nPage;
            if (maxTop <= 0) return;
            int pos = (int)Math.Round((e.Y - trackTop - dragGrabY) * (double)maxTop / Math.Max(1, trackLen - th));
            pos = Math.Max(0, Math.Min(maxTop, pos));
            DragMoves++;
            SetScrollPos(pos);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!barHot) return;
            barHot = false;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragThumb) { dragThumb = false; Capture = false; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var inner = Shell.Inner;
            if (inner == null || !inner.IsHandleCreated || e.Delta == 0) return;
            var p = PointToScreen(e.Location);
            SendMessage(inner.Handle, WM_MOUSEWHEEL,
                (IntPtr)((e.Delta << 16) & unchecked((int)0xFFFF0000)),
                (IntPtr)(((p.Y & 0xFFFF) << 16) | (p.X & 0xFFFF)));
        }
    }

    /// <summary>
    /// 输出卡片区**横向**滑条 (批95): 窗口窄到卡片只剩最小宽还在挤 (窄过
    /// CardGrid.HardMinW, 内容确实放不下) 时 Inner 冒出横向滚动, 原生横条被
    /// Inner 的窗口区域裁掉看不见 —— 这里在壳的**底部留白带**画一条与竖向
    /// (<see cref="CardBarOverlay"/>) 完全同款的 4px 圆头灰条: 同一支色、同一粗细、
    /// 同一套拖拽/翻页/滚轮交互, 底缘贴壳底缘 (竖条贴右缘的镜像)。
    /// <para>内容放得下时一条都不画 (GetH 先查 HorizontalScroll.Visible, 批87
    /// 同款守卫 —— GetScrollInfo 的 nMax/nPage 旧缓存不可信)。</para>
    /// </summary>
    class CardHBarOverlay : Control
    {
        static readonly Color ThumbColor = Color.FromArgb(198, 203, 211);      // 与竖条同一支灰
        static readonly Color ThumbHotColor = Color.FromArgb(172, 178, 188);   // 悬停/拖拽加深一档
        static int BarW { get { return Dpi.S(4); } }

        public readonly CardScrollShell Shell;
        bool barHot;
        bool dragThumb;
        int dragGrabX;
        /// <summary>诊断 (探针读): OnPaint 次数 / 按下滑块次数 / 拖拽落位次数。</summary>
        internal int PaintCount, DragStarts, DragMoves;
        internal bool DbgGot;

        const int SB_HORZ = 0;
        const int WM_MOUSEHWHEEL = 0x20E;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct SCROLLINFO
        {
            public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hWnd, int nBar, ref SCROLLINFO si);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public CardHBarOverlay(CardScrollShell shell)
        {
            Shell = shell;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }

        public void RefreshBar()
        {
            // 批131: 缩放期 FitCardWidths 连发, 几何没变就别逐帧重画。
            SCROLLINFO si;
            bool got = GetH(out si);
            int key = got ? (si.nPos * 65536 + si.nPage + si.nMax) : -1;
            bool hotNow = barHot || dragThumb;
            if (key == lastKey && Width == lastW && Height == lastH && hotNow == lastHot) return;
            lastKey = key; lastW = Width; lastH = Height; lastHot = hotNow;
            Invalidate();
        }
        internal void RefreshBarHot() { lastKey = int.MinValue; RefreshBar(); }
        int lastKey = int.MinValue, lastW = -1, lastH = -1;
        bool lastHot;

        /// <summary>当前横向滚动信息 (nMax/nPage/nPos, 像素单位); 没有滚动需求返回 false。</summary>
        bool GetH(out SCROLLINFO si)
        {
            si = new SCROLLINFO();
            var inner = Shell.Inner;
            if (inner == null || !inner.IsHandleCreated) return false;
            if (!inner.HorizontalScroll.Visible) return false;   // 放得下不画 (批87 同款)
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = 0x1 | 0x2 | 0x4;    // SIF_RANGE | SIF_PAGE | SIF_POS
            bool got = GetScrollInfo(inner.Handle, SB_HORZ, ref si);
            DbgGot = got;
            return got && si.nMax > 0;
        }

        /// <summary>滑块几何: tx..tx+tw 为滑块中心线行程, gx..gx+gw 为滑块矩形 (横条)。</summary>
        bool ThumbGeometryH(SCROLLINFO si, out int trackLeft, out int trackLen, out int gx, out int gw)
        {
            gx = gw = 0;
            trackLeft = Dpi.S(6);
            trackLen = Width - 1 - trackLeft * 2;
            bool ok = si.nPage < si.nMax + 1 && trackLen >= BarW * 4;
            if (!ok) return false;
            gw = Math.Max(Dpi.S(18), (int)((long)trackLen * si.nPage / (si.nMax + 1)));
            if (gw > trackLen) gw = trackLen;
            int maxLeft = si.nMax + 1 - si.nPage;
            gx = trackLeft + (maxLeft > 0 ? (int)((long)(trackLen - gw) * si.nPos / maxLeft) : 0);
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintCount++;
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            using (var b = new SolidBrush(BackColor))
                g.FillRectangle(b, ClientRectangle);

            SCROLLINFO si;
            if (!GetH(out si)) return;
            int trackLeft, trackLen, gx, gw;
            if (!ThumbGeometryH(si, out trackLeft, out trackLen, out gx, out gw)) return;
            // 滑条贴合壳底缘 (竖条贴右缘的镜像): 底缘离壳底 1 物理像素
            int by = Math.Max(0, Height - BarW - 1);
            using (var path = UiDraw.RoundRect(new RectangleF(gx, by, gw, BarW), BarW / 2f))
            using (var b = new SolidBrush(barHot || dragThumb ? ThumbHotColor : ThumbColor))
                g.FillPath(b, path);
        }

        void SetScrollPos(int pos)
        {
            var inner = Shell.Inner;
            if (inner == null || !inner.IsHandleCreated) return;
            try { inner.HorizontalScroll.Value = Math.Max(0, pos); }   // 竖条同款: 只有 Value 赋值能精确落位
            catch { }
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            SCROLLINFO si;
            if (!GetH(out si)) return;
            int trackLeft, trackLen, gx, gw;
            if (!ThumbGeometryH(si, out trackLeft, out trackLen, out gx, out gw)) return;
            if (e.X >= gx && e.X < gx + gw)
            {
                dragThumb = true;
                dragGrabX = e.X - gx;
                DragStarts++;
                Capture = true;
            }
            else SetScrollPos(si.nPos + (e.X < gx ? -trackLen : trackLen));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!barHot) { barHot = true; Invalidate(); }
            if (!dragThumb) return;
            SCROLLINFO si;
            if (!GetH(out si)) return;
            int trackLeft, trackLen, gx, gw;
            if (!ThumbGeometryH(si, out trackLeft, out trackLen, out gx, out gw)) return;
            int maxLeft = si.nMax + 1 - si.nPage;
            if (maxLeft <= 0) return;
            int pos = (int)Math.Round((e.X - trackLeft - dragGrabX) * (double)maxLeft / Math.Max(1, trackLen - gw));
            pos = Math.Max(0, Math.Min(maxLeft, pos));
            DragMoves++;
            SetScrollPos(pos);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!barHot) return;
            barHot = false;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragThumb) { dragThumb = false; Capture = false; Invalidate(); }
        }

        /// <summary>倾斜滚轮 / 触摸板横滑 → 转给 Inner 的横向滚动 (竖条转发 WM_MOUSEWHEEL 的镜像)。</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var inner = Shell.Inner;
            if (inner == null || !inner.IsHandleCreated || e.Delta == 0) return;
            var p = PointToScreen(e.Location);
            SendMessage(inner.Handle, WM_MOUSEHWHEEL,
                (IntPtr)((e.Delta << 16) & unchecked((int)0xFFFF0000)),
                (IntPtr)(((p.Y & 0xFFFF) << 16) | (p.X & 0xFFFF)));
        }
    }

    /// <summary>
    /// 输出卡片区滚动壳: 把卡片区 (FlowLayoutPanel) 的原生竖向滚动条改成与日志圆角壳
    /// (<see cref="RoundLogShell"/>) **同一套**的样子 (用户批85: "输出卡片的滑动条也和日志
    /// 内容区域的做一样")。两件事:
    /// <para>① 藏原生条: Inner 窗口比可视区加宽一条滚动条宽 (SM_CXVSCROLL 初估 + ClientSize
    /// 实测自校正), 窗口区域切在 client 右缘 —— 原生条整条落在可见区域之外, 看不见点不到。</para>
    /// <para>② 自绘细条: <see cref="CardBarOverlay"/> 盖在卡片区窗口之上 (父窗口被
    /// WS_CLIPCHILDREN 裁进子矩形, 画不到留白带, 必须用顶层兄弟控件画), 4px 圆头灰条,
    /// 拖拽 / 点击翻页 / 滚轮全在覆盖层处理。</para>
    /// <para>留白 (批89/91): 左右下各 PadX, 上 PadX/2 (用户要求上留白缩一半), 滑条算在
    /// 右侧留白里 (不占内容宽), 滑条右缘贴壳右缘。不加边框 (批90: 用户看过圆角框后要求撤掉)。
    /// 批95: 挤压出横滚 (窄过 CardGrid.HardMinW) 时, 底部留白带画与竖条同款的横向滑条
    /// (<see cref="CardHBarOverlay"/>), 原生横条同样被窗口区域裁掉。</para>
    /// </summary>
    class CardScrollShell : Panel
    {
        static int StripW { get { return Dpi.S(10); } }   // 滑条带/命中区宽 (设计 px)
        static int PadX { get { return Dpi.S(10); } }     // 四边内衬留白 (设计 px, 一致) ——
                                                          // 批89: 上下左右留白一致, 滑条算在留白里

        public readonly BufferedFlowPanel Inner;
        public readonly CardBarOverlay Bar;
        public readonly CardHBarOverlay HBar;   // 横向滑条 (批95): 挤压出横滚时画在底部留白带
        int textEnd;                 // 卡片可视区右缘 (壳坐标, 不含): 右侧留白带从此到框线

        public CardScrollShell(BufferedFlowPanel cards)
        {
            Inner = cards;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
            Controls.Add(cards);
            cards.ScrollChanged += (s, e) => RefreshBar();
            cards.Scroll += (s, e) => RefreshBar();     // AutoScrollPosition 程序赋值不发 WM_VSCROLL
            // 原生条显隐 (内容增删 / 竖向放不下转横滚) 会**直接改 Inner 的 ClientSize**,
            // 不走壳的 Resize 也不换句柄 —— 原 Region 没跟着重切, 原生条就露在
            // "client 右缘 .. 壳右缘"的留白带里, 与自绘条并排 (用户批98: 两个滚动条)。
            // client 一变就重排 (Recalc 里有 IsDisposed 守卫, 构造期不触发)。
            cards.ClientSizeChanged += (s, e) => Recalc();
            // 句柄重建 (AutoScroll 开关等会换新 HWND) 会丢窗口 Region —— 原生条整条漏出来;
            // 与 RoundLogShell 同一套兜底: 句柄重建后重摆+重裁
            cards.HandleCreated += OnInnerHandleCreated;
            Bar = new CardBarOverlay(this);
            Controls.Add(Bar);
            Bar.BringToFront();                         // 必须在卡片区窗口之上 (画滑条、接条带鼠标)
            HBar = new CardHBarOverlay(this);
            Controls.Add(HBar);
            HBar.BringToFront();
            Size = new Size(559, 166);
        }

        void OnInnerHandleCreated(object sender, EventArgs e)
        {
            if (IsHandleCreated) BeginInvoke((Action)Recalc);   // 等布局稳定后再裁
        }

        /// <summary>滚动位置/范围变了 → 重画滑条 (宿主在卡片增删/栅格重排后也调它)。</summary>
        public void RefreshBar()
        {
            if (Bar != null && Bar.IsHandleCreated) Bar.RefreshBar();
            if (HBar != null && HBar.IsHandleCreated) HBar.RefreshBar();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((Action)Recalc);
        }

        protected override void OnResize(System.EventArgs eventargs)
        {
            base.OnResize(eventargs);
            Recalc();
        }

        bool recalcBusy;            // 防重入: Recalc 里 SetBounds 又触发 ClientSizeChanged

        void Recalc()
        {
            if (Inner == null || IsDisposed || recalcBusy) return;
            recalcBusy = true;
            try
            {
            // 四边留白 (批89), 批91 调整: 上留白缩一半 (用户要求) —— 上 PadX/2,
            // 左/右/下仍 PadX。滑条带依旧算在右侧留白里。
            int padTop = PadX / 2;
            int ih = Math.Max(1, Height - padTop - PadX);
            int textW = Math.Max(StripW + 40, Width - 2 * PadX);
            if (Inner.IsHandleCreated)
            {
                // Inner 窗口宽 = 可视宽 + 原生竖条宽, 高 = 可视高 + 原生横条宽 (批95,
                // 竖条同款数学: 挤压出横滚时 Inner 窗口加高一条横条高, client 实测
                // 自校正) —— client == 可视区时内容铺满可视区, 原生条 (竖右横下) 都
                // 落在 client 之外的非客户区, 由下面的窗口区域整体裁掉
                int cyH = Inner.HorizontalScroll.Visible ? Math.Max(1, GetSystemMetrics(3)) : 0;   // SM_CYHSCROLL
                int w = textW + Math.Max(1, GetSystemMetrics(2));                                   // SM_CXVSCROLL
                int h = ih + cyH;
                Inner.SetBounds(PadX, padTop, w, h);
                int cw = Inner.ClientSize.Width;
                if (cw != textW)
                {
                    w = Math.Max(1, w + textW - cw);
                    Inner.SetBounds(PadX, padTop, w, h);
                }
                int ch = Inner.ClientSize.Height;
                if (ch != ih)
                {
                    // 横条显隐与预估差一档 (SetBounds 前读到的是上一状态): client 高 !=
                    // 可视高 → 按差值再修一次, 目标是 client 高恰好 = ih (批85 同款)
                    h = Math.Max(1, h + ih - ch);
                    Inner.SetBounds(PadX, padTop, w, h);
                }
            }
            // 窗口区域: 宽切在 client 右缘, 高切在 client 底缘 (min clientH/可视高) ——
            // 竖条在 client 右侧、横条在 client 底部, 整条都在区域之外, 看不见点不到
            int cut = Math.Max(1, Math.Min(Inner.IsHandleCreated ? Inner.ClientSize.Width : textW, textW));
            int cutH = Math.Max(1, Math.Min(Inner.IsHandleCreated ? Inner.ClientSize.Height : ih, ih));
            textEnd = PadX + cut;
            Region old = Inner.Region;
            Inner.Region = new Region(new Rectangle(0, 0, cut, cutH));
            if (old != null) old.Dispose();
            // 竖条覆盖层恰好盖住右侧留白带 (卡片可视区右缘 .. 壳右缘): 画滑条、接条带鼠标事件
            int barW = Math.Max(1, Width - textEnd);
            if (Bar.Left != textEnd || Bar.Top != padTop || Bar.Width != barW || Bar.Height != ih)
                Bar.SetBounds(textEnd, padTop, barW, ih);
            // 横条覆盖层 (批95) 盖住底部留白带 (padTop+ih .. 壳底), 宽 = 卡片可视宽:
            // 有横滚需求时画 4px 圆头灰条 (与竖条同款), 没有就只铺底色 (隐形)
            int hbarH = Math.Max(1, Height - padTop - ih);
            if (HBar.Left != PadX || HBar.Top != padTop + ih || HBar.Width != textEnd - PadX || HBar.Height != hbarH)
                HBar.SetBounds(PadX, padTop + ih, Math.Max(1, textEnd - PadX), hbarH);
            }
            finally { recalcBusy = false; }
        }

        /// <summary>
        /// 卡片可视宽度 (像素): 宿主用它替代 cardHost.ClientSize.Width 算栅格 ——
        /// 后者会随原生滚动条显隐跳动 (差一条滚动条宽), 这里永远是裁剪后的稳定值。
        /// </summary>
        public int ContentWidth
        {
            get { return Math.Max(1, Math.Min(Width - 2 * PadX, textEnd - PadX)); }
        }
        // 批89 曾给壳画过圆角边框 (与日志壳同一套), 用户看后改主意"还是不要那个框"
        // —— 框撤了 (批90), 四边留白一致与滑条贴右缘保留。

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetSystemMetrics(int nIndex);
    }
    // 不接受焦点的 SplitContainer: 点击/拖动分隔条不产生焦点虚线框
    class NoFocusSplitContainer : SplitContainer
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetFocus();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SetFocus(IntPtr hWnd);

        // ---- 批78 拖动防闪 ----
        // 实时拖动每步都重排面板 + 整面重画滑带; 容器/面板/原生文本框各自擦背景与
        // 重绘交错时会闪。容器自身滑带绘制走双缓冲 (见 ctor), 拖动期间再给整棵子树
        // 开 WS_EX_COMPOSITED: 系统把子控件 (面板/文本框等) 以自底向上顺序合成进一
        // 层缓冲再统一上屏, 消除子控件逐个擦背景的闪帧 (文本框是原生控件, 托管双缓冲
        // 帮不到它, 只有这条覆盖得到)。
        const int GWL_EXSTYLE = -20;
        const int WS_EX_COMPOSITED = 0x02000000;

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
        static int GetWindowLong(IntPtr hWnd, int nIndex)
        {
            return IntPtr.Size == 8 ? (int)GetWindowLongPtrW(hWnd, nIndex) : GetWindowLongW(hWnd, nIndex);
        }
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);
        static void SetWindowLong(IntPtr hWnd, int nIndex, int value)
        {
            if (IntPtr.Size == 8) SetWindowLongPtrW(hWnd, nIndex, (IntPtr)value);
            else SetWindowLongW(hWnd, nIndex, value);
        }

        /// <summary>拖动期间给容器子树加/去 <see cref="WS_EX_COMPOSITED"/> (探针可读回验证)。</summary>
        void SetSubtreeComposited(bool on)
        {
            if (!IsHandleCreated) return;
            int style = GetWindowLong(Handle, GWL_EXSTYLE);
            int want = on ? (style | WS_EX_COMPOSITED) : (style & ~WS_EX_COMPOSITED);
            if (want != style) SetWindowLong(Handle, GWL_EXSTYLE, want);
        }

        internal bool SubtreeComposited
        {
            get { return IsHandleCreated && (GetWindowLong(Handle, GWL_EXSTYLE) & WS_EX_COMPOSITED) != 0; }
        }

        public NoFocusSplitContainer()
        {
            // 滑带绘制双缓冲: 实时拖动时每步整面重画滑带 (先铺浅底再画深带),
            // 不缓冲的话两步之间会闪出浅色帧 (批78 用户报告"拖动时会闪烁")。
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        IntPtr restoreFocus = IntPtr.Zero;

        protected override void Select(bool directed, bool forward)
        {
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style &= ~0x00010000; // WS_TABSTOP: 去掉样式, 焦点虚线框无从绘制
                return cp;
            }
        }

        /// <summary>
        /// 拖动结束 (WM_LBUTTONUP, 落位之后)。历史上 SplitContainer 的拖动用 **XOR
        /// 反色预览条**: 拖动中把滑带位置的屏幕条带按位反转、松手再反转一次"擦除",
        /// 擦除与重绘交错时会留残迹 (深带 25 → 反色 230, 把手条 140 → 115)。批 77 起
        /// 拖动已改为 <see cref="LiveDrag"/> 实时落位, 原生 XOR 预览不再参与; 本事件
        /// 保留为松手后的**兜底重画通知** —— 宿主把滑带区整条重画一遍, 任何旧机制
        /// 残留的痕迹都在这里被盖掉。
        /// </summary>
        public event EventHandler DragFeedbackEnd;

        /// <summary>诊断: DragFeedbackEnd 触发次数 (探针读)。</summary>
        internal int DragEndCount;

        /// <summary>诊断: 实时拖动中应用距离的次数 (探针读, &gt;0 = 实时拖动生效)。</summary>
        internal int LiveDragMoves;

        bool _liveDrag;                     // 接管式实时拖动进行中
        int _dragStartY;                    // 按下时的鼠标 y (容器坐标)
        int _dragOrigDist;                  // 按下时的 SplitterDistance (位移基准, 避免逐帧累计误差)

        /// <summary>
        /// 实时拖动 (替代原生 XOR 反色预览条): 鼠标按下滑带后, 每次移动直接把
        /// 分隔距离落到新位置 —— 面板、滑带、喇叭口走**正常重绘**整体跟着走。
        /// <para>为什么要接管: 原生预览矩形只覆盖容器界内的中段直带, 而滑带两端的
        /// 喇叭口画在左右让边里 (MainForm.PaintSplitterBleed), 预览延伸不到那里 ——
        /// 拖动时看起来"只有中间的在动" (用户截图)。实时落位后预览与静止形态完全一致,
        /// XOR 棋盘花纹一类的问题也从根上消失。</para>
        /// <para>夹取: 上限留 1px 余量 (面板高度不归零), 整体收起留到松手时落位 ——
        /// 与原生"松手才落位"的语义一致 (拖到最底 = 松手后整体收起日志面板)。</para>
        /// </summary>
        void ApplyLiveDrag(int y)
        {
            int min = Panel1MinSize;
            int max = Height - SplitterWidth - Panel2MinSize - 1;
            if (max < min) max = min;
            int dist = _dragOrigDist + (y - _dragStartY);
            if (dist < min) dist = min;
            if (dist > max) dist = max;
            if (dist != SplitterDistance)
            {
                try { SplitterDistance = dist; } catch { }   // 触发 SplitterMoved → 宿主重画
                LiveDragMoves++;
                // 两窗同步冲刷 (批79): 滑带/把手画在容器 (子窗口) 表面, 两端喇叭口画在
                // 窗体表面 —— 分属两个 HWND、各自双缓冲上屏。快速拖动时两者的 WM_PAINT
                // 若落入不同帧, 圆口就会相对滑带抖动 (用户报告"拖动时圆角会抖动")。
                // 每步落位后立刻把两窗的脏区都刷上屏, 拖动的每一帧都是对齐的。
                if (IsHandleCreated) Update();
                Form f = Parent as Form;
                if (f != null && f.IsHandleCreated) f.Update();
            }
        }

        /// <summary>WM_XXX 的 LPARAM → 客户区坐标 (有符号 16 位两半)。</summary>
        static Point LParamPt(IntPtr lp)
        {
            int v = lp.ToInt32();
            return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0201)                       // WM_LBUTTONDOWN: child 能收到, 此刻记录旧焦点 (Focus 尚未发生)
            {
                restoreFocus = GetFocus();
                // 命中滑带 → 接管拖动 (不调 base, 原生 SplitBegin/XOR 预览不再启动)。
                // 点在面板上的消息走面板自己的窗口, 到不了容器 —— 这里收到的就是滑带上的点击。
                Rectangle sr = SplitterRectangle;
                if (sr.Width > 0 && sr.Height > 0 && !Panel1Collapsed && !Panel2Collapsed
                    && ptInStrip(m.LParam, sr))
                {
                    _liveDrag = true;
                    _dragStartY = LParamPt(m.LParam).Y;
                    _dragOrigDist = SplitterDistance;
                    Capture = true;                    // 原生拖动也会设捕获, 这里自己接管
                    SetSubtreeComposited(true);        // 拖动期间子树合成绘制防闪 (见顶部注释)
                    return;
                }
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == 0x0200 && _liveDrag)          // WM_MOUSEMOVE: 实时落位。跳过 base ——
            {                                          // 原生移动分支会画 XOR 反色预览条
                ApplyLiveDrag(LParamPt(m.LParam).Y);
                return;
            }
            if (m.Msg == 0x0202)                       // WM_LBUTTONUP: 结束拖动
            {
                if (_liveDrag)
                {
                    _liveDrag = false;
                    Capture = false;
                    SetSubtreeComposited(false);
                    // 拖到最底 (拖动中被夹在 max-1, 面板高度还剩 1px) → 松手落到真正的
                    // max, Panel2 高度归零 → SplitterMoved → OnSplitterMoved 整体收起
                    int min = Panel1MinSize;
                    int max = Height - SplitterWidth - Panel2MinSize;
                    if (max < min) max = min;
                    if (max > min && SplitterDistance >= max - 1)
                    {
                        try { SplitterDistance = max; } catch { }
                    }
                    DragEndCount++;
                    if (DragFeedbackEnd != null) DragFeedbackEnd(this, EventArgs.Empty);
                    return;
                }
                base.WndProc(ref m);
                DragEndCount++;
                if (DragFeedbackEnd != null) DragFeedbackEnd(this, EventArgs.Empty);
                return;
            }
            if (m.Msg == 0x0215 && _liveDrag)          // WM_CAPTURECHANGED: 捕获被意外抢走
            {                                          // (弹窗等) → 放弃拖动, 停在最后落位
                _liveDrag = false;
                SetSubtreeComposited(false);
            }
            if (m.Msg == 0x0007)                       // WM_SETFOCUS: 焦点被抢到分隔条 → 立即还回
            {
                IntPtr target = (restoreFocus != IntPtr.Zero && restoreFocus != Handle) ? restoreFocus : IntPtr.Zero;
                if (target == IntPtr.Zero)
                {
                    Form f = FindForm();
                    if (f != null) target = f.Handle;  // 兜底还给窗体
                }
                if (target != IntPtr.Zero && target != Handle) SetFocus(target);
                return;
            }
            if (m.Msg == 0x0021)                       // WM_MOUSEACTIVATE (顶层才收得到, 保留无害)
            {
                m.Result = (IntPtr)3;                  // MA_NOACTIVATE
                return;
            }
            base.WndProc(ref m);
        }

        /// <summary>滑带命中: 点落在滑带矩形内 (容器只在自己裸露的滑带上收到点击)。</summary>
        bool ptInStrip(IntPtr lp, Rectangle sr)
        {
            Point pt = LParamPt(lp);
            return pt.Y >= sr.Top && pt.Y < sr.Bottom;
        }

        /// <summary>
        /// 分隔条 (用户参考图): 上下两块面板是两个圆角矩形, 深色滑带 = 它们之间的**缝** ——
        /// 中段上下直边, 两端沿窗口边缘**外扩**成圆角喇叭口 (弧线就是上下面板朝缝那侧的
        /// 圆角, 半径跟随窗口系统圆角 <see cref="SeamRadiusPx"/>)。
        /// <para>BackColor = 浅色 (与面板同支)。整个窗口内区于是读作一个完整的浅色圆角
        /// 矩形被这条缝分成上下两块。路径由 <see cref="BuildSeamPath"/> 统一描述:
        /// 容器画自己界内的一段 (局部坐标, 窗口边缘在 x=-Left / Parent宽-Left),
        /// 左右让边 (ResizeBorder) 里的两段由 MainForm.PaintSplitterBleed 用**同一条**
        /// 路径补齐 —— 两边同一套数学, 接缝才对得上。线色 <see cref="SeamLine"/>。</para>
        /// <para>日志面板整体收起 (Panel2Collapsed) 时不画 (OnPaint 显式守卫 ——
        /// SplitterRectangle 在收起态并不为空, 不能靠它自然跳过)。</para>
        /// </summary>
        /// <summary>缝线色 (批95): 与窗口边框同一支 —— DWMWA_BORDER_COLOR 用的就是
        /// <see cref="OutputCardControl.BorderColor"/> (203,208,216), 分隔条不再是
        /// 黑线, 整窗只有一套线条色 (原来 25,25,25 的黑线是批93 之前"深色滑带"的遗产)。</summary>
        internal static readonly Color SeamLine = OutputCardControl.BorderColor;

        /// <summary>
        /// 喇叭口的圆角半径 (物理像素): 跟随窗口的 Win11 系统圆角 —— 8 **设计**像素
        /// 经 Dpi.S 换算 (100%=8 / 125%=10 / 150%=12 物理像素)。批96 曾把它写成固定
        /// 8 物理像素, 用户截图里隐藏态窗口底角比显示态缝端弧明显大一圈: DWM 的窗口
        /// 圆角本来就随 DPI 放大, 只有我们的缝端弧停在 8, 两态自然对不上 (批99)。
        /// </summary>
        internal static float SeamRadiusPx { get { return Dpi.S(8); } }

        /// <summary>
        /// 窗口圆角半径 (物理像素整数版): 批96 起所有圆角矩形 (输出卡片/延迟壳/
        /// 日志壳/下拉弹层/圆角按钮) 的圆角弧度统一用它 —— 与窗口系统圆角
        /// (<see cref="SeamRadiusPx"/>) 同一支, 同样随 DPI 缩放。
        /// </summary>
        internal static int WindowRadiusPx { get { return Dpi.S(8); } }

        /// <summary>
        /// 滑带路径: 上下直边 + 四个角沿左右窗口边缘外扩的四分之一圆弧 (半径 r)。
        /// 坐标: xl/xr = 左/右窗口边缘的 x, y1/y2 = 滑带上下缘。弧的圆心分别在
        /// (xl±r, y1∓r) 与 (xl±r, y2±r) —— 弧线即上下面板朝缝那侧的圆角轮廓。
        /// </summary>
        internal static System.Drawing.Drawing2D.GraphicsPath BuildSeamPath(float xl, float xr, float y1, float y2, float r)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            p.AddArc(xl, y1 - 2f * r, 2f * r, 2f * r, 90f, 90f);           // 左上: (xl+r,y1) → (xl,y1-r)
            p.AddLine(xl, y1 - r, xl, y2 + r);                             // 左窗口边缘
            p.AddArc(xl, y2, 2f * r, 2f * r, 180f, 90f);                   // 左下: (xl,y2+r) → (xl+r,y2)
            p.AddLine(xl + r, y2, xr - r, y2);                             // 底边
            p.AddArc(xr - 2f * r, y2, 2f * r, 2f * r, 270f, 90f);          // 右下: (xr-r,y2) → (xr,y2+r)
            p.AddLine(xr, y2 + r, xr, y1 - r);                             // 右窗口边缘
            p.AddArc(xr - 2f * r, y1 - 2f * r, 2f * r, 2f * r, 0f, 90f);   // 右上: (xr,y1-r) → (xr-r,y1)
            p.CloseFigure();                                               // 顶边闭回起点
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // 面板整体收起时滑带必须跟着消失 (批84): Panel2Collapsed 下 SplitterRectangle
            // **并不为空** —— 它仍按 SplitterDistance 取带区, 若距离还落在容器界内 (恢复
            // 流程或钳位残留), 这里会画出一段没有面板接续的悬空滑带, 表现为"隐藏了日志
            // 面板, 分隔条却还在"。
            if (Panel1Collapsed || Panel2Collapsed) return;
            Rectangle sr = SplitterRectangle;
            if (sr.Height <= 0 || sr.Width <= 0) return;
            // **无视增量裁剪, 整面重画**: 快速拖动时 WinForms 给的失效区只是增量条,
            // 若某次绘制的裁剪漏了几行, 旧位置的把手条/弧缘 AA 残迹会与新内容交错
            // 永久留在屏上 (缩放窗口才消失, 用户报告的"小幅度拖动显示异常")。
            // 这里强制按控件整面重画 —— GDI 会把子控件 (上下两块面板) 裁出去,
            // 不会画到它们身上; 滑带区只有 20 来行像素, 全画的开销可忽略。
            e.Graphics.SetClip(ClientRectangle);
            // 缝线: 整条路径用窗体客户区坐标描述、平移成本控件局部坐标 ——
            // 界内画得到的部分 (中段直边 + 喇叭口靠内一截) 在这里出来;
            // 落在左右让边里的部分 (x&lt;0 / x&gt;Width) 被控件边界裁掉, 由
            // MainForm.PaintSplitterBleed 补。同一条路径两处各画一段, 弧线无缝相接。
            float xl = -Left;
            // 右端取**最后一个客户区像素** (Width-1), 不是 Width —— 后者会把弧心右移
            // 1px, 与窗口系统圆角的弧心错开一列 (批99 用户 "圆角对不上")。
            float xr = (Parent != null ? Parent.ClientSize.Width - 1 : Left + Width - 1) - Left;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            // 滑带经过的整条横带先铺底色 (盖掉任何旧位置的残迹), 再画路径
            using (var b = new SolidBrush(Parent != null ? Parent.BackColor : BackColor))
                e.Graphics.FillRectangle(b, 0, sr.Top - (int)SeamRadiusPx - 2, Width,
                    sr.Height + 2 * (int)SeamRadiusPx + 4);
            using (var path = BuildSeamPath(xl, xr,
                sr.Top + (sr.Height - 2) / 2, sr.Bottom - (sr.Height - 2) / 2, SeamRadiusPx))
            using (var b = new SolidBrush(SeamLine))
                e.Graphics.FillPath(b, path);
            // 缝带缩成一条细线 (批93): 视觉线只有中间 2 物理px, 上下留浅色与面板
            // 连成一体 ("缩成一条线, 只保留圆角和中间把手条"); 批95 线色改为与窗口
            // 边框同一支 (OutputCardControl.BorderColor); 端部仍沿窗口边缘外扩
            // 成喇叭口弧。中央把手圆头条改为**覆盖层控件** (SeamThumbOverlay) 画 ——
            // 条比线"突出一点" (上下各凸 2 物理px), 凸出部分落在上下面板的子窗口
            // 区域, 容器绘制被 WS_CLIPCHILDREN 裁掉画不到 (批85 CardBarOverlay 同款
            // 教训), 由 MainForm 创建并跟随分隔条移动。
        }
    }

    /// <summary>
    /// 批165/166: 分隔条 —— 与主窗口分隔条**同一套观感** (中间一条 2 物理px 深色细线,
    /// 左右两端沿面板圆角张开成喇叭口, 中央一段圆头把手条), 批166 起**可拖动**
    /// (和主窗口一样, 拖它改上下面板的高度比)。
    /// <para>给延迟校准窗的「表格 | 日志」分区用: 路径直接复用
    /// <see cref="NoFocusSplitContainer.BuildSeamPath"/> 与 <see cref="NoFocusSplitContainer.SeamLine"/>,
    /// 只是把控件做高, 让喇叭口的圆弧**整段落在控件内** (主窗口那边弧被缝带宽裁掉, 靠让边补画)。</para>
    /// <para>批166 修"左端残余黑块": 弧必须用**窗体边缘坐标**描述 (xl=-Left, xr=Parent 宽-1-Left),
    /// 与 LatencyCalibrationForm.PaintSeamBleed 的 xl=0/xr=ClientSize.Width-1 同源。此前用
    /// 控件局部 0.5f/Width-0.5f 画, 弧心比让边补画的那条右移 6px (一个让边宽), 两条弧在
    /// 左端叠出一个多余的深色块 —— 用户截图里的"错误残余"。</para>
    /// </summary>
    class SeamBar : Control
    {
        /// <summary>把手条色: 与主窗口缝带把手条同色 (140,140,140)。</summary>
        static readonly Color ThumbColor = Color.FromArgb(140, 140, 140);

        /// <summary>拖到新位置时回调宿主: 参数是缝条新的 Top (窗体客户区坐标)。</summary>
        internal Action<int> SplitMoved;

        bool dragging;
        // 批167: 拖拽位移必须按**屏幕坐标**算。此前用 e.Y (相对缝条自身) —— 缝条每被
        // 拖动一次, 同一个鼠标点算出的 e.Y 就跟着变, 下一帧又据此重算位置, 形成正反馈:
        // 缝条来回跳、追不上鼠标。屏幕位移与缝条当前位置无关, 才能保证"跟手"。
        int dragStartScreenY, dragStartTop, dragLastTop;

        public SeamBar()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            TabStop = false;
            Cursor = Cursors.SizeNS;   // 和主窗口分隔条一样: 上下箭头, 提示可拖
        }

        /// <summary>控件高度: 与主窗口缝带同宽 (6 设计px) —— 上下的留白交给布局去做。</summary>
        internal static int DesignHeight { get { return Dpi.S(6); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || SplitMoved == null) return;
            dragging = true;
            dragStartScreenY = PointToScreen(e.Location).Y;
            dragStartTop = Top;
            dragLastTop = Top;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            // 用鼠标的屏幕 Y 位移推算目标 Top: 缝条移动后不会反过来改变位移量。
            // dragLastTop 只在"目标位置真的变了"时回调, 避免宿主夹取后每帧重复布局。
            int top = dragStartTop + (PointToScreen(e.Location).Y - dragStartScreenY);
            if (top == dragLastTop) return;
            dragLastTop = top;
            SplitMoved(top);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Capture = false;
                // 批174: 松手后整窗补一帧 —— 拖动时逐帧只失效缝带那一条, 边缘偶有一两个像素
                // 没跟上就留在原处成了"残影"; 一次整窗重画最稳妥 (只在松手时做, 不影响跟手)。
                if (Parent != null) Parent.Invalidate(true);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            // 捕获被系统收走 (Alt+Tab 等) 时不能继续把移动当拖拽, 否则回到窗口后缝条乱跳
            if (dragging && !Capture) dragging = false;
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // 1) 铺底色 (与窗体同支), 缝条上下与两块壳的留白连成一体
            using (var b = new SolidBrush(Parent != null ? Parent.BackColor : BackColor))
                g.FillRectangle(b, 0, 0, Width, Height);

            // 2) 缝线: 中间 2 物理px, 两端用与主窗口**同一条**路径张开成喇叭口。
            //    坐标用窗体边缘映射 (局部 = 窗体 - Left), 与让边补画同源 —— 批166 修残余块。
            float r = NoFocusSplitContainer.SeamRadiusPx;
            float y1 = (Height - 2) / 2f, y2 = Height - (Height - 2) / 2f;
            float xl = -Left, xr = (Parent != null ? Parent.ClientSize.Width - 1 : Left + Width - 1) - Left;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            if (xr - xl > 2f * r + 2f)
            {
                using (var path = NoFocusSplitContainer.BuildSeamPath(xl, xr, y1, y2, r))
                using (var b = new SolidBrush(NoFocusSplitContainer.SeamLine))
                    g.FillPath(b, path);
            }
            else
            {
                // 极窄时退回一根直线 (不外扩, 免得画出半截弧)
                using (var b = new SolidBrush(NoFocusSplitContainer.SeamLine))
                    g.FillRectangle(b, xl, y1, Math.Max(0f, xr - xl), Math.Max(1f, y2 - y1));
            }

            // 3) 中央把手条: 比细线上下各凸 2 物理px, 宽 15% (至少 24px), 正半圆端头
            float th = Math.Min(Height - 1f, 6f);
            float tw = Math.Max(24f, Width * 0.15f);
            float tx = (Width - tw) / 2f;
            if (th <= 0) return;
            using (var path = UiDraw.RoundRect(new RectangleF(tx, (Height - th) / 2f, tw, th), th / 2f))
            using (var b = new SolidBrush(ThumbColor))
                g.FillPath(b, path);
        }
    }

    /// <summary>
    /// 分隔条中央把手条 (批93): 缝带视觉缩成一条 2 物理px 细线后, 把手条"突出一点"
    /// (比线粗, 上下各凸出 2 物理px) 且宽缩半 (30%→15% 缝带可视宽, 用户指定)。
    /// <para>批94 (用户: "不够圆滑"): 原来 Region 裁成胶囊 + 填充同一路径 —— Region
    /// 是**硬裁** (逐像素), 把填充路径的 抗锯齿边缘像素裁掉, 端部呈锯齿方角。
    /// 改为覆盖层矩形 = **整条缝带段** (高 = 缝带宽), 自己复刻底下的像素
    /// (缝带底色 + 细线段, 与容器 OnPaint 同一套公式逐像素对齐), 再用抗锯齿
    /// 胶囊画把手条 —— 所有 AA 都落进自己的缓冲区, 不再需要 Region; 条外的鼠标
    /// 命中仍靠 <see cref="WndProc"/> 回 HTTRANSPARENT 穿透到下层缝带 (条上照样
    /// 能按住拖分隔条)。</para>
    /// <para>为什么是**窗体级覆盖层**: 把手条比细线凸出的部分落在上下面板的子窗口
    /// 区域, 容器与窗体的绘制都被 WS_CLIPCHILDREN 裁进子窗口矩形之外画不到
    /// (批85 CardBarOverlay 同款教训)。</para>
    /// </summary>
    class SeamThumbOverlay : Control
    {
        static readonly Color ThumbColor = Color.FromArgb(140, 140, 140);   // 原容器把手条同色
        const int WM_NCHITTEST = 0x0084;
        const int HTTRANSPARENT = -1;
        /// <summary>胶囊左右各让 2 物理px 给抗锯齿渐变 (端部圆滑的关键)。</summary>
        internal const int AaMargin = 2;

        public SeamThumbOverlay()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // 1) 整面铺缝带底色 —— 与容器 OnPaint 同源 (容器画的是它 Parent.BackColor =
            //    窗体 BackColor), 逐像素同色, 与条两侧的容器绘制无缝相接
            using (var b = new SolidBrush(Parent != null ? Parent.BackColor : BackColor))
                g.FillRectangle(b, 0, 0, Width, Height);
            // 2) 细线段: 与容器同一公式 (y1=(H-2)/2, y2=H-(H-2)/2), 容器在条两侧
            //    画的是同一条线, 这里接上中间被条盖住的一段 (平头矩形, 与容器的
            //    直线段完全同行 —— 容器画线边缘恰在整像素, 无 AA); 批95 线色 =
            //    窗口边框色 (SeamLine)
            int ly1 = (Height - 2) / 2, ly2 = Height - (Height - 2) / 2;
            using (var b = new SolidBrush(NoFocusSplitContainer.SeamLine))
                g.FillRectangle(b, 0, ly1, Width, ly2 - ly1);
            // 3) 圆头条: 高 = 缝带宽 - 2 (比线上下各凸出 2 物理px), 左右让 AaMargin 给
            //    AA 渐变 —— 端部圆滑 (批94)。批97 曾用椭圆角 (rx=窗口圆角 8/10, ry=半高),
            //    端头被拉成扁长椭圆, 看着尖; 批100 按用户要求改回**正半圆端头** ——
            //    RoundRect 的水平/垂直半径同为半高, 端头是完整的半圆, 最圆润。
            float th = Height - 2f;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            using (var path = UiDraw.RoundRect(new RectangleF(AaMargin, 1f, Width - 2 * AaMargin, th), th / 2f))
            using (var b = new SolidBrush(ThumbColor))
                g.FillPath(b, path);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// 滚轮按「鼠标位置」重定向。
    /// <para>Windows 把 WM_MOUSEWHEEL 投递到**焦点窗口**, 不是鼠标下的窗口: 点过卡片上的
    /// 下拉框/滑条后焦点留在卡片区, 这时把鼠标移到日志框上滚轮, 滚的却是卡片区;
    /// 反过来(焦点在日志框、鼠标在卡片区)也一样 —— 表现为"滚一个区域, 另一个区域在动"。</para>
    /// <para>这里只在「鼠标下控件」与「消息目标控件」**分属不同面板**(SplitterPanel)时改写目标,
    /// 同一面板内一律不干预, 免得打乱滑条/数字框自己往卡片区转发的既有规则
    /// (<see cref="WheelRouting"/>)。</para>
    /// </summary>
    class WheelByCursorRouter : IMessageFilter
    {
        const int WM_MOUSEWHEEL = 0x020A;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(Point p);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL) return false;
            // 下拉弹层开着时滚轮归弹层列表, 过滤器一律放行 (不然会按消息坐标在弹层
            // 底下找到滑条/列表, 把滚轮改投出去 —— 弹层收不到, 底下却滚了)
            if (WheelRouting.OverOpenComboPopup(m)) return false;
            // 批196: 光标在设置浮层/子菜单上 → 吞掉。浮层是非激活窗口, 焦点还在主窗体,
            // 放行只会把滚轮派发给底下 (用户看到"滚轮穿透"); 浮层自己没有可滚内容。
            if (WheelRouting.OverMenuFlyout(m)) return true;

            // 消息自带屏幕坐标 (投递那一刻的位置), 比读 Cursor.Position 可靠
            long lp = m.LParam.ToInt64();
            Point at = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));

            Control under = Control.FromChildHandle(WindowFromPoint(at));
            if (under == null || under.IsDisposed || !under.Visible) return false;
            if (under.Handle == m.HWnd) return false;          // 目标本来就是鼠标下这个控件

            // 同一面板 → 不干预 (滑条该滚列表还是该调音量, 交给 VolumeWheelRouter 判断)
            if (PanelOf(under) == PanelOf(Control.FromChildHandle(m.HWnd))) return false;

            SendMessage(under.Handle, m.Msg, m.WParam, m.LParam);
            return true;                                       // 已改投, 原消息不再派发
        }

        static Control PanelOf(Control c)
        {
            for (Control p = c; p != null; p = p.Parent)
                if (p is SplitterPanel) return p;
            return null;
        }
    }

    /// <summary>
    /// 光标停在音量滑条上时的滚轮去向。
    /// <para>滑条刻意不抢焦点 (一抢焦点 AutoScroll 容器就会滚一下, 卡片列表会抖),
    /// 所以它收不到 WM_MOUSEWHEEL —— 这里按光标位置自己找控件。</para>
    /// <para>规则: **卡片列表正在滚动时, 滚轮只滚列表, 绝不改音量** —— 拖着列表往下划,
    /// 鼠标扫过某张卡片的音量条时音量不会莫名其妙跳 5%; 列表没东西可滚时(不显示竖滚动条)
    /// 才回落到原来的滚轮调音量, 免得白滚一场。</para>
    /// </summary>
    class VolumeWheelRouter : IMessageFilter
    {
        const int WM_MOUSEWHEEL = 0x020A;

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL) return false;
            // 下拉弹层开着时滚轮归弹层列表, 过滤器一律放行 (否则会按消息坐标在弹层底下
            // 找到音量滑条, 把滚轮改投给卡片区 —— 弹层收不到, 底下的卡片却滚走了)
            if (WheelRouting.OverOpenComboPopup(m)) return false;
            // 批196: 同上 —— 光标在设置浮层/子菜单上, 滚轮不得穿透到底下的卡片区/滑条
            if (WheelRouting.OverMenuFlyout(m)) return true;

            // 命中判定用消息自带的屏幕坐标 (就是滚轮真正发生的位置), 比读光标更可靠:
            // 光标可能被别的程序挪走, 而这条消息的坐标是投递那一刻定下的。
            long lp = m.LParam.ToInt64();
            Point at = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            VolumeSlider slider = VolumeSlider.HitTestScreen(at);
            if (slider == null) slider = VolumeSlider.HitTestScreen(Cursor.Position);
            if (slider == null) return false;

            // 卡片列表能滚 → 这一格滚列表, 滑条值不动 (吞掉消息, 免得又滚一次)
            if (WheelRouting.ForwardToScroller(slider, m)) return true;

            // 列表没得滚 → 保持原行为: 滚轮调这一格音量
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            return slider.ApplyWheelDelta(delta);
        }
    }

    /// <summary>
    /// 设置页的分组卡片: 白底 + 圆角描边。
    /// <para>刻意照抄 <see cref="OutputCardControl"/> 的外框画法 (同一边框色、同一圆角半径),
    /// 让设置页与主界面看起来是同一套控件, 而不是另开一套风格。圆角外的小方块用窗体底色补齐,
    /// 否则四个角会露出白边。</para>
    /// </summary>
    class SoftCard : Panel
    {
        static readonly Color BorderColor = Color.FromArgb(203, 208, 216);
        const int CornerRadius = 8;

        public SoftCard()
        {
            BackColor = Color.White;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            Color outside = Parent != null ? Parent.BackColor : BackColor;
            using (var outsideBrush = new SolidBrush(outside))
                g.FillRectangle(outsideBrush, ClientRectangle);

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = UiDraw.RoundRect(rect, CornerRadius))
            {
                using (var fill = new SolidBrush(BackColor))
                    g.FillPath(fill, path);
                using (var pen = new Pen(BorderColor))
                    g.DrawPath(pen, path);
            }
        }
    }

    /// <summary>
    /// 图标按钮 (无边框、透明底、悬停铺浅底): 设置=六角螺母, 添加设备=方框加号, 移除卡片=×。
    /// <para>不用字体图标 (Segoe MDL2 在精简版/老系统上未必存在, 缺字时会画成方块),
    /// 也不用文字 "⚙" (不同字体渲染差异大, 有的字体画成黑白两色 emoji)。图形全部照
    /// 用户给的 SVG 用路径直接画, 线条粗细折算成像素, 20~30px 下都按"能读清"取整。</para>
    /// <para>没有边框: 这些按钮周围都是内容控件 (下拉/滑条/卡片), 再带一圈边框会让
    /// 行里"框"比内容还多; 悬停浅底已经足够提示可点。</para>
    /// <para>已知怪癖 (旧齿轮时代就有): DrawToBitmap (WM_PRINT) 拍不到这个控件 ——
    /// OnPaint 正常执行、裁剪区完整, 但输出不落在目标位图上, uidump 的 icons 模式里
    /// 这一格是空的。实屏 (CopyFromScreen) 与真实运行不受影响; 截它只能用实屏。</para>
    /// </summary>
    class GearButton : Control
    {
        static readonly Color IconColor = Color.FromArgb(95, 94, 90);
        static readonly Color IconActive = Color.FromArgb(44, 44, 42);
        static readonly Color HoverBack = Color.FromArgb(234, 234, 234);
        static readonly Color PressBack = Color.FromArgb(216, 216, 216);

        bool hot, down;
        /// <summary>焦点提示是否该显示 (键盘进来才显示, 鼠标点进来不显示)。与 RoundedCombo 同一套判定。</summary>
        bool keyboardFocusCues = true;
        ButtonGlyph glyph = ButtonGlyph.Nut;
        /// <summary>图标相对按钮边长的缩放 (默认 1)。给"按钮热区要够大、图案却要小"的场合用 ——
        /// 标题栏的齿轮就是: 26px 的热区配 10px 级的图案, 才和旁边的系统窗口键一个重量。</summary>
        public float GlyphScale = 1f;

        /// <summary>标题栏三枚功能图标 (收托盘 / 日志 / 更多) 的几何缩放 (默认 1)。
        /// <para>批106: 按钮已与系统窗口键同尺寸 (46×46 设计px), 图标却还沿用 26px 按钮时的
        /// 尺寸, 看着偏小。只放大图形几何, 不改按钮热区、笔画粗细 (1.7~1.8px) 和交互。
        /// 不走 GlyphScale: 那个系数是给螺母原图比例配的, 套在逐点描出来的这三枚图标上
        /// 会缩小而不是放大。</para></summary>
        public float IconScale = 1f;

        // —— 刷新图标的旋转: 点一次转满一圈, 回到原位 ——
        System.Windows.Forms.Timer spinTimer;
        float spinAngle;
        long spinStartMs;
        /// <summary>转满一圈用多久 (ms)。约 1.7 圈/秒 —— 再快看不清在转, 再慢像卡住。
        /// <para>MainForm 要按它算"等转完再开始枚举"的时机, 所以对外可见。</para></summary>
        internal const int SpinOnceMs = 560;

        /// <summary>图标此刻是否在转。</summary>
        public bool IsSpinning { get { return spinTimer != null && spinTimer.Enabled; } }

        /// <summary>鼠标是否停在按钮上 (壳据此把整组的框一起加深)。</summary>
        internal bool IsHot { get { return hot; } }

        /// <summary>
        /// 悬停/按下状态变了。曾经给 ComboButtonShell 组合壳用 (壳已删), 事件保留:
        /// 想让外部跟着按钮的深浅联动重画时订阅它。
        /// </summary>
        internal event Action VisualStateChanged;
        void NotifyVisual()
        {
            var h = VisualStateChanged;
            if (h != null) h();
        }

        /// <summary>
        /// 让 Refresh 图标转满一圈回到原位 (点一次 = 一圈)。
        /// <para>用 Timer 而不是在点击处理里循环: 设备枚举是**同步**跑的, 循环里界面画不出来。</para>
        /// <para>一圈, 不是"一直转等人喊停": 转圈表达的是"这次点击生效了", 该有始有终。
        /// 连续转要靠外部停它, 停在哪一帧图标就歪着停在哪 —— 只有转满 360° 才能保证
        /// 停下来时正好是原位。</para>
        /// </summary>
        public void StartSpin()
        {
            if (spinTimer == null)
            {
                spinTimer = new System.Windows.Forms.Timer { Interval = 16 };
                spinTimer.Tick += (s, e) =>
                {
                    // 角度由**流逝时间**算, 不是每帧累加: 枚举卡住掉十几帧也照样 560ms 转完,
                    // 不会因为丢帧而少转几十度、停在歪角度上。
                    float t = (NowMs() - spinStartMs) / (float)SpinOnceMs;
                    if (t >= 1f) { EndSpin(); return; }
                    // 先快后慢 (ease-out quad): 点下去当场就在动, 末尾平滑落到原位。
                    // 缓入的头 100ms 几乎不动, 会被当成"点了没反应"。
                    float eased = 1f - (1f - t) * (1f - t);
                    spinAngle = 360f * eased;
                    Invalidate();
                };
            }
            if (spinTimer.Enabled) return;   // 已在转: 让它转完这一圈, 不从头来 (重来会看到图标瞬间跳回 0°)
            spinStartMs = NowMs();
            spinAngle = 0f;
            spinTimer.Start();
        }

        void EndSpin()
        {
            spinAngle = 0f;      // 360° 与 0° 是同一位置, 归零没有跳变
            if (spinTimer != null) spinTimer.Stop();
            Invalidate();
        }

        static long NowMs()
        {
            // 与 RoundedCombo.NowMs 同一套: Stopwatch 的基准是性能计数器, 不受系统校时影响
            return (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && spinTimer != null)
            {
                spinTimer.Stop();
                spinTimer.Dispose();
                spinTimer = null;
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// 贴到父容器边角时, 由父容器把自己的外框补画一遍。
        /// <para>子控件在父容器**之后**绘制: 按钮一旦压住父容器的边框, 那一段顶边/右边连同圆角弧
        /// 就没了, 圆角外侧还会露出按钮的方角白块。父容器才直到自己的圆角半径和边框色, 所以让它
        /// 用**按钮坐标**画一遍 —— 按钮只负责在画完自己的底/悬停/图标之后调这个回调。</para>
        /// <para>卡片右上角的「×」用它把卡片外框补回来 (见 OutputCardControl)。</para>
        /// </summary>
        public Action<Graphics> OwnerFrame { get; set; }

        /// <summary>按钮上的图形 (默认螺母 = 设置)。</summary>
        public ButtonGlyph Glyph
        {
            get { return glyph; }
            set { if (glyph == value) return; glyph = value; Invalidate(); }
        }

        public GearButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor
                | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Size = new Size(28, 28);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        // 自绘 Control 默认把空格当"滚动/默认按钮"处理, 拿不到 KeyDown; 声明成输入键才行。
        // 只对 TabStop 的实例有意义 (齿轮/× 都是 TabStop=false, 不受影响)。
        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Space || k == Keys.Enter) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && Enabled)
            {
                down = true;                 // 与鼠标按下同一套按下态, 反馈一致
                Invalidate();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                if (down)
                {
                    down = false;
                    Invalidate();
                    OnClick(EventArgs.Empty);
                }
                e.Handled = true;
            }
            base.OnKeyUp(e);
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); NotifyVisual(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; down = false; Invalidate(); NotifyVisual(); base.OnMouseLeave(e); }

        protected override void OnGotFocus(EventArgs e)
        {
            // 到这一刻左键还按着 → 是"点进来"的, 别画焦点框; 键已松开 → Tab 进来的, 要画
            keyboardFocusCues = Control.MouseButtons == MouseButtons.None;
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                down = true;
                // 焦点已经在本控件上时 (Tab 进来再点鼠标) 不会再有 GotFocus, 这里必须自己关掉焦点框
                keyboardFocusCues = false;
                Invalidate();
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { if (down) { down = false; Invalidate(); } base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) { hot = false; down = false; } Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            Color back = Parent != null ? Parent.BackColor : SystemColors.Control;
            using (var b = new SolidBrush(back)) g.FillRectangle(b, ClientRectangle);

            if (Enabled && (hot || down))
            {
                using (var path = UiDraw.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1),
                    NoFocusSplitContainer.WindowRadiusPx))
                using (var fill = new SolidBrush(down ? PressBack : HoverBack))
                    g.FillPath(fill, path);
            }

            float cx = (Width - 1) / 2f;
            float cy = (Height - 1) / 2f + (down ? 1f : 0f);
            Color icon = Enabled ? ((hot || down) ? IconActive : IconColor) : Color.FromArgb(170, 170, 170);

            // 刷新时整圈绕着按钮中心转: 只转 Refresh 一个图形 (螺母/× 转起来没有语义)
            bool spun = glyph == ButtonGlyph.Refresh && spinAngle != 0f;
            System.Drawing.Drawing2D.GraphicsState spinState = null;
            if (spun)
            {
                spinState = g.Save();
                g.TranslateTransform(cx, cy);
                g.RotateTransform(spinAngle);
                g.TranslateTransform(-cx, -cy);
            }

            switch (glyph)
            {
                case ButtonGlyph.Nut:
                    // 设置: 六角螺母 —— 六边形一圈墙 + 中心一个圆环 (照用户给的 SVG 描的)。
                    // 原图坐标: 六角对宽 824×903 (k = 24/903), 墙 85 (≈2.3px), 圆环外径 170.7 内径 85.3。
                    // GlyphScale: 标题栏里的齿轮要与旁边 10px 的系统窗口键同一视觉重量,
                    // 按默认比例 (≈0.85 倍按钮边长) 画出来会大出一圈, 抢掉标题的注意力。
                    DrawNut(g, cx, cy, Math.Min(Width, Height) * 0.0266f * GlyphScale, icon,
                        (hot || down) ? (down ? PressBack : HoverBack) : back);
                    break;

                case ButtonGlyph.Plus:
                case ButtonGlyph.Minus:
                    // 输出卡片里的「增删声道行」: 无框的 + / − (与「×」同一支圆头笔画)。
                    // 与 SquarePlus 的区别是**不画方框** —— 这两个键挤在每行末尾,
                    // 再套一个框就成了两个小方块, 和整张卡片的轻量感不符。
                    {
                        float arm = Math.Min(Width, Height) * 0.225f;   // 20px → ±4.5
                        using (var p = new Pen(icon, 1.7f)
                        {
                            StartCap = System.Drawing.Drawing2D.LineCap.Round,
                            EndCap = System.Drawing.Drawing2D.LineCap.Round
                        })
                        {
                            g.DrawLine(p, cx - arm, cy, cx + arm, cy);
                            if (glyph == ButtonGlyph.Plus)
                                g.DrawLine(p, cx, cy - arm, cx, cy + arm);
                        }
                    }
                    break;

                case ButtonGlyph.SquarePlus:
                    // 「添加设备」: 方框 + 加号。原图线条都是方框的 ~11%: 30×30 按钮里
                    // 框画成 16×16、线宽 1.8px, 加号臂长 ±5.5。
                    using (var p = new Pen(icon, 1.8f))
                    {
                        g.DrawRectangle(p, cx - 8f, cy - 8f, 16f, 16f);
                        g.DrawLine(p, cx - 5.5f, cy, cx + 5.5f, cy);
                        g.DrawLine(p, cx, cy - 5.5f, cx, cy + 5.5f);
                    }
                    break;

                case ButtonGlyph.Cross:
                    // 移除卡片: 一个干净的 "×" (用户给的 SVG 就是两条 45° 短线)。
                    // 20×20 按钮里臂长 ±4.5、线宽 1.7px, 圆头。
                    using (var p = new Pen(icon, 1.7f))
                    {
                        p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                        p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        g.DrawLine(p, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
                        g.DrawLine(p, cx - 4.5f, cy + 4.5f, cx + 4.5f, cy - 4.5f);
                    }
                    break;

                case ButtonGlyph.TriangleDown:
                case ButtonGlyph.TriangleRight:
                    // 多声道行的折叠标记。用**实心**三角而不是描边钩:
                    // 延迟框右缘就是它自带的上下微调箭头 (细描边), 旁边再来一个描边的 "v"
                    // 会被读成那个微调器的第三个箭头 (试过, 3 倍放大下确实分不清)。
                    // 实心块在整排描边图标里一眼就是"另一种东西"。
                    {
                        bool rightward = glyph == ButtonGlyph.TriangleRight;
                        PointF[] tri = rightward
                            ? new[] { new PointF(cx - 2.2f, cy - 4.2f), new PointF(cx - 2.2f, cy + 4.2f), new PointF(cx + 3.4f, cy) }
                            : new[] { new PointF(cx - 4.2f, cy - 2.2f), new PointF(cx + 4.2f, cy - 2.2f), new PointF(cx, cy + 3.4f) };
                        using (var b = new SolidBrush(icon))
                            g.FillPolygon(b, tri);
                    }
                    break;

                case ButtonGlyph.Refresh:
                    // 「刷新设备」: 圆环 + 右上角实心直角旗标 (照用户给的 SVG 描的)。
                    // 原图 1024 视图: 圆环外径 382 内径 287 (中线 334.5, 笔宽 95.6),
                    // 旗标是被斜边(过圆心)切开的直角三角形, 直角顶在 (889,459)-(889,125)。
                    // 22px 下: 半径 7.18、笔宽 2.05、旗标顶点见 DrawRefresh。
                    DrawRefresh(g, cx, cy, Math.Min(Width, Height) / 22f, icon);
                    break;

                case ButtonGlyph.More:
                    // 「更多」: 三条横线 (用户指定, 替换原设置齿轮)。线条几何**不过 GlyphScale**:
                    // 这枚图形只在标题栏用, 直接按"与旁边 10px 级窗口键同一视觉重量"
                    // 定尺寸 —— 线长 ±6.5、行距 4.5、笔宽 1.8, 与 SquarePlus 的线条语言一致。
                    // 不走 GlyphScale 是因为 0.62 的系数是给螺母的原图比例配的, 套上来只剩 8px。
                    // 批106: 按钮放大到 46px 后几何乘 IconScale, 笔宽维持 1.8 不变。
                    {
                        float k = IconScale;
                        using (var p = new Pen(icon, 1.8f))
                        {
                            p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                            p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                            for (int i = -1; i <= 1; i++)
                            {
                                float y = cy + i * 4.5f * k;   // 按下下沉已含在 cy 里, 这里不再加
                                g.DrawLine(p, cx - 6.5f * k, y, cx + 6.5f * k, y);
                            }
                        }
                    }
                    break;
                case ButtonGlyph.LogOn:
                case ButtonGlyph.LogOff:
                    // 「日志面板」开关 (标题栏, 更多按钮左边): 圆角小窗 + 两条文字行 = 显示;
                    // 同一扇窗加一道斜杠 = 隐藏 (与捕获消音的 MicSlash 同一套斜杠语言)。
                    // 与 More 三条线同一笔画 (1.7~1.9px 圆头), 不过 GlyphScale (只在标题栏用)。
                    // 批106: 几何乘 IconScale 放大, 圆角半径同步放大, 笔宽不变。
                    {
                        float k = IconScale;
                        using (var p = new Pen(icon, 1.7f))
                        {
                            p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                            p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                            p.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                            using (var path = UiDraw.RoundRect(
                                new RectangleF(cx - 7f * k, cy - 6f * k, 14f * k, 12f * k), 3f * k))
                                g.DrawPath(p, path);
                            if (glyph == ButtonGlyph.LogOn)
                            {
                                g.DrawLine(p, cx - 3.5f * k, cy - 2f * k, cx + 3.5f * k, cy - 2f * k);
                                g.DrawLine(p, cx - 3.5f * k, cy + 2f * k, cx + 1.5f * k, cy + 2f * k);
                            }
                            else
                            {
                                using (var ps = new Pen(icon, 1.9f)
                                {
                                    StartCap = System.Drawing.Drawing2D.LineCap.Round,
                                    EndCap = System.Drawing.Drawing2D.LineCap.Round
                                })
                                    g.DrawLine(ps, cx - 6.5f * k, cy - 7f * k, cx + 6.5f * k, cy + 7f * k);
                            }
                        }
                    }
                    break;

                case ButtonGlyph.Tray:
                    // 「收进托盘」(标题栏, 日志按钮旁): 与「更多」菜单里那一行
                    // (SettingsFlyout.MenuRow.IconKind.Tray) 同一图标 —— U 形托盘 + 向下箭头。
                    // 几何逐点照搬 (标题栏图标同样不过 GlyphScale),
                    // 1.7px 圆头笔画也一致, 两处看着就是同一枚图标。
                    // 批106: 标题栏实例几何乘 IconScale 放大, 菜单里的图标保持原尺寸。
                    {
                        float k = IconScale;
                        using (var p = new Pen(icon, 1.7f))
                        {
                            p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                            p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                            p.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                            // U 形托盘槽 (左右竖边 + 底边)
                            g.DrawLines(p, new[]
                            {
                                new PointF(cx - 6.2f * k, cy - 3.4f * k),
                                new PointF(cx - 6.2f * k, cy + 4.6f * k),
                                new PointF(cx + 6.2f * k, cy + 4.6f * k),
                                new PointF(cx + 6.2f * k, cy - 3.4f * k)
                            });
                            // 向下箭头: 竖干 + 两翼
                            g.DrawLine(p, cx, cy - 6.6f * k, cx, cy + 1.6f * k);
                            g.DrawLines(p, new[]
                            {
                                new PointF(cx - 2.6f * k, cy - 1f * k),
                                new PointF(cx, cy + 1.6f * k),
                                new PointF(cx + 2.6f * k, cy - 1f * k)
                            });
                        }
                    }
                    break;

            }

            if (spun) g.Restore(spinState);

            // 键盘焦点: 一圈蓝色细框 (与下拉框的焦点色同一支蓝)。只在键盘进来时画 ——
            // 鼠标点一下就把蓝框挂在图标上, 看着像"没取消的选中态"
            if (Focused && keyboardFocusCues && Enabled)
            {
                using (var path = UiDraw.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                    NoFocusSplitContainer.WindowRadiusPx))
                using (var pen = new Pen(Color.FromArgb(0, 120, 215), 1.4f))
                    g.DrawPath(pen, path);
            }

            // 最后补画父容器外框: 既盖住按钮方角露到父容器圆角外的那点白, 也把被压住的
            // 那一段边框重新描一遍 (顺序必须在图标之后, 否则边框会被悬停底盖掉)
            if (OwnerFrame != null) OwnerFrame(g);
        }

        /// <summary>
        /// 六角螺母: 与喇叭同一套"外轮廓填墨色 / 内轮廓填底色"的画法, 墙厚不靠笔宽,
        /// 靠两个多边形之间的距离。上下是平的、左右是尖的 —— 螺母躺倒的样子。
        /// </summary>
        static void DrawNut(Graphics g, float cx, float cy, float k, Color icon, Color back)
        {
            var outer = new PointF[]
            {
                new PointF(1.23f, -13.0f), new PointF(11.87f, -7.56f),
                new PointF(11.87f,  7.56f), new PointF(0f,     13.0f),
                new PointF(-11.87f,  7.56f), new PointF(-11.87f, -7.56f),
            };
            var inner = new PointF[]
            {
                new PointF(1.23f, -10.87f), new PointF(9.41f, -5.43f),
                new PointF(9.41f,   5.43f), new PointF(0f,    10.87f),
                new PointF(-9.41f,   5.43f), new PointF(-9.41f, -5.43f),
            };
            using (var fill = new SolidBrush(icon))
            {
                for (int i = 0; i < outer.Length; i++)
                    outer[i] = new PointF(cx + outer[i].X * k, cy + outer[i].Y * k);
                for (int i = 0; i < inner.Length; i++)
                    inner[i] = new PointF(cx + inner[i].X * k, cy + inner[i].Y * k);
                g.FillPolygon(fill, outer);
            }
            using (var fill = new SolidBrush(back))
                g.FillPolygon(fill, inner);

            // 中心圆环: 外圆墨色, 内圆底色。原图外径 170.7/内径 85.3 是 1024 视图的原始值,
            // 要按六角高 903 → 本坐标系高 26 的比例归一 (170.67*26/903 ≈ 4.91) ——
            // 直接乘 k 会得到 127px 的巨圆, 墨色圆再被底色圆盖住, 整个按钮等于被刷白。
            float rOut = 4.91f * k, rIn = 2.46f * k;
            using (var fill = new SolidBrush(icon))
                g.FillEllipse(fill, cx - rOut, cy - rOut, rOut * 2, rOut * 2);
            using (var fill = new SolidBrush(back))
                g.FillEllipse(fill, cx - rIn, cy - rIn, rIn * 2, rIn * 2);
        }

        /// <summary>
        /// 刷新图标: 圆环弧 + 右上角实心直角旗标。坐标按 22×22 折算 (s = 按钮短边 / 22)。
        /// <para>原图环形从 -45°(右上对角) 逆时针绕过左/下/右, 在 17° 收口 —— 缺口正好被旗标
        /// 填满, 弧的 -45° 端与旗标斜边(过圆心的 45° 线)无缝相接。GDI 的角度顺时针为正,
        /// 所以这段弧 = <c>DrawArc(start=17°, sweep=298°)</c>。</para>
        /// </summary>
        static void DrawRefresh(Graphics g, float cx, float cy, float s, Color icon)
        {
            const float r = 7.18f, penW = 2.05f;
            var rect = new RectangleF(cx - r * s, cy - r * s, r * 2 * s, r * 2 * s);
            using (var pen = new Pen(icon, penW * s))
                g.DrawArc(pen, rect, 17f, 298f);

            // 旗标: 直角三角形, 斜边过圆心 (原图顶点 (889,459)(889,125)(775,240) — 斜边与
            // 内圆 -45° 交点共线, 这里按 22px 折算后省略与斜边共线的中间点)。
            var flag = new PointF[]
            {
                new PointF(cx + 0.91f * s,  cy - 1.13f * s),   // 近圆心 (斜边下端)
                new PointF(cx + 8.08f * s,  cy - 1.13f * s),   // 右下 (直角)
                new PointF(cx + 8.08f * s,  cy - 8.32f * s),   // 右上 (直角)
            };
            using (var fill = new SolidBrush(icon))
                g.FillPolygon(fill, flag);
        }
    }

    /// <summary>
    /// 喇叭图标按钮: 顶替「音量」文字标签 + 独立静音勾选框。点一下静音, 再点恢复。
    /// <para>图标有三种样子 (照用户给的 SVG 描的, 描边风格):</para>
    /// <para>· 带声波 = 正常出声 (声波 1~3 道随音量增减);  · 喇叭 + × = 已静音 (点的);  · 裸喇叭 = 音量为 0。
    /// "音量为 0"和"被静音"是两件不同的事: 前者是滑条拖到底的自然结果, 后者是明确的开关 ——
    /// 音量 0 时优先画裸喇叭 (没声就是没声, 不管是不是手动关的), 拖离 0 后若仍是静音再画 ×。</para>
    /// <para>比原来「文字标签 + 勾选框」省下 ~84px 横向空间 (卡片第二行), 主音量行省 ~66px,
    /// 空出来的宽度全给滑条。</para>
    /// <para>与 <see cref="GearButton"/> 同一套画法 (自绘 / 透明底 / 只在悬停按下时铺浅底),
    /// 也不用字体图标: Segoe MDL2 在精简版或老系统上缺字会画成方块。</para>
    /// <para><b>语义与勾选框一致</b>: <see cref="Muted"/> 赋值会触发 <see cref="MutedChanged"/>,
    /// 所以原来挂在 CheckedChanged 上的「同步/落盘/重算增益」逻辑可以原样搬过来, 不必改调用顺序。</para>
    /// </summary>
    class SpeakerButton : Control
    {
        static readonly Color IconColor = Color.FromArgb(95, 94, 90);
        static readonly Color IconActive = Color.FromArgb(44, 44, 42);
        // 关掉的两态 (静音 / 音量 0) 都用灰蓝而不是红。红在本程序里已经等于「停止/失败」,
        // 而且同一行里滑条变灰、百分比照旧, 用红色会读成"出错了"。
        static readonly Color IconMuted = Color.FromArgb(0x8A, 0x90, 0x99);
        static readonly Color HoverBack = Color.FromArgb(234, 234, 234);
        static readonly Color PressBack = Color.FromArgb(216, 216, 216);
        static readonly Color DisabledInk = Color.FromArgb(178, 178, 178);

        /// <summary>图标的三种样子 (选哪个由 Muted / VolumeValue 一起决定, 见 OnPaint)。</summary>
        enum SpeakerLook { Waves, Cross, Bare }

        bool hot, down, muted;
        int volumeValue = 100;

        /// <summary>静音状态 (等价于原来勾选框的 Checked)。</summary>
        public bool Muted
        {
            get { return muted; }
            set
            {
                if (muted == value) return;
                muted = value;
                Invalidate();
                var h = MutedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// 音量滑条的当前值, 只用来选图标 (0 → 裸喇叭)。与 <see cref="Muted"/> 各走各的:
        /// 这里不写任何声音逻辑, 音量到 0 自动静音那条规则仍在滑条事件里。
        /// </summary>
        public int VolumeValue
        {
            get { return volumeValue; }
            set
            {
                if (volumeValue == value) return;
                volumeValue = value;
                Invalidate();
            }
        }

        /// <summary>静音状态变化 (鼠标点 / 代码赋值都会触发, 与 CheckedChanged 一致)。</summary>
        public event EventHandler MutedChanged;

        public SpeakerButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor
                | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Size = new Size(22, 22);
            Cursor = Cursors.Hand;
            // 不进 Tab 序列: 自绘控件不画焦点框, 有焦点也看不见, 反而会在点过之后留下
            // 一个"按空格会静音"的隐形按钮。静音始终可以用滑条拖到 0 达成。
            TabStop = false;
        }

        protected override void OnClick(EventArgs e)
        {
            if (Enabled) Muted = !muted;
            base.OnClick(e);
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = false; down = false; Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; Invalidate(); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (down) { down = false; Invalidate(); }
            base.OnMouseUp(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled) { hot = false; down = false; }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            Color back = Parent != null ? Parent.BackColor : SystemColors.Control;
            using (var b = new SolidBrush(back)) g.FillRectangle(b, ClientRectangle);

            if (Enabled && (hot || down))
            {
                back = down ? PressBack : HoverBack;
                using (var path = UiDraw.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1),
                    NoFocusSplitContainer.WindowRadiusPx))
                using (var fill = new SolidBrush(back))
                    g.FillPath(fill, path);
            }

            // 选哪张脸: 音量 0 优先 (没声就是没声), 其次静音 ×, 最后正常声波。
            Color ink = !Enabled ? DisabledInk
                : (muted || volumeValue == 0) ? IconMuted
                : ((hot || down) ? IconActive : IconColor);
            var look = volumeValue == 0 ? SpeakerLook.Bare
                : muted ? SpeakerLook.Cross
                : SpeakerLook.Waves;

            // 几何按 22×22 设计, 与 GainGlyph 同一 /23 缩放基准: 笔画伸出路径两侧各
            // 1.1px, 缩一档给抗锯齿留余量, 同时保证两者在 22px 下的实际线宽完全一致。
            float s = Math.Min(Width, Height) / 23f;
            DrawSpeaker(g, Width / 2f, Height / 2f, s, ink, back, look, volumeValue);
        }

        /// <summary>三道声波的中径 (设计px, 内→外)。外弧直径 14.4 &lt; 喇叭高度 20。</summary>
        internal static readonly float[] WaveRadii = { 1.9f, 4.3f, 7.2f };
        /// <summary>三道声波的笔宽 (设计px, 内→外渐细)。外弧 2.2 与喇叭/圆环同粗。</summary>
        internal static readonly float[] WavePens = { 1.2f, 1.6f, 2.2f };
        /// <summary>
        /// 声波圆心相对控件中心的右移量 (设计px)。喇叭竖边描边右缘 1.1, 内弧端点
        /// 左缘 2.7-0.6=2.1 —— 喇叭→内弧、内→中、中→外三处净空同为 1.0px。
        /// </summary>
        internal const float WaveCenterX = 2.7f;
        /// <summary>音量 → 声波道数: 0 无声, 1~33 一道, 34~66 两道, 67~100 三道。</summary>
        internal static int WaveCountForVolume(int v)
        {
            if (v <= 0) return 0;
            if (v <= 33) return 1;
            if (v <= 66) return 2;
            return 3;
        }

        /// <summary>
        /// 画喇叭 (批111: 照用户给的新 SVG 的几何, 但本体**镂空描边**, 线宽与
        /// <see cref="GainGlyph"/> 完全一致 —— 同一 2.2 设计px 笔画, 同一 /23 缩放基准)。
        /// <para>1024 视图内容 819×819 (x 102.4~921.6 / y 102.4~921.6), 中心 (512,512)
        /// 对准控件中心 —— 喇叭占左半边, 声波/×占右半边。</para>
        /// <para>喇叭轮廓: (512,102.4)→(224.768,269.312)→(102.4,269.312)→(102.4,754.688)
        /// →(224.768,754.688)→(512,921.6) 闭合; 折算后 409.6→10.0、287.232→7.01、242.688→5.93。</para>
        /// <para>声波 (批158c): 最多三道同心右半圆弧 (±90°), 圆心在控件中心右 2.7。三道中径
        /// 1.9/4.3/7.2, 笔宽 1.2/1.6/2.2 由内向外渐细。三处间隙一致 (用户批158c 要求):
        /// 喇叭右缘 1.1 → 内弧端点 2.1 = 1.0; 内→中 (4.3-1.9) - (0.6+0.8) = 1.0;
        /// 中→外 (7.2-4.3) - (0.8+1.1) = 1.0。外弧 2.2 与喇叭/×/增益圆环同粗, 直径
        /// 14.4 &lt; 喇叭高度 20, 右缘 2.7+7.2+1.1=11.0 恰好收在 22px 控件内。音量决定
        /// 画几道: 1~33 一道、34~66 两道、67~100 三道, 音量 0 裸喇叭。</para>
        /// </summary>
        static void DrawSpeaker(Graphics g, float cx, float cy, float s, Color ink, Color back,
            SpeakerLook look, int volume)
        {
            // 镂空喇叭本体: 闭合轮廓一次描出, 圆角连接 (22px 下尖角不会戳出毛刺)
            var horn = new[]
            {
                new PointF(  0f,  -10f),    // 锥口上角 (512,102.4)
                new PointF(-7.01f, -5.93f), // (224.768,269.312)
                new PointF(-10f,  -5.93f),  // (102.4,269.312)
                new PointF(-10f,   5.93f),  // (102.4,754.688)
                new PointF(-7.01f,  5.93f), // (224.768,754.688)
                new PointF(  0f,   10f)     // 锥口下角 (512,921.6)
            };
            using (var p = new Pen(ink, Math.Max(1f, 2.2f * s)))
            {
                p.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                g.DrawPolygon(p, Scale(horn, cx, cy, s));
            }

            if (look == SpeakerLook.Bare) return;   // 音量 0: 只剩喇叭, 波和 × 都不画

            if (look == SpeakerLook.Waves)
            {
                // 三道同心右半圆弧, 由内向外画。道数随音量增减 (0 道时 look 已是 Bare)。
                // 间隙一致: 喇叭→内弧 = 2.7-0.6-1.1, 内→中 = 2.4-1.4, 中→外 = 2.9-1.9,
                // 三处都是 1.0px; 外弧右缘 2.7+7.2+1.1=11.0 收在 22px 控件内 (cx=11)。
                float acx = cx + WaveCenterX * s;
                int n = WaveCountForVolume(volume);
                for (int i = 0; i < n && i < WaveRadii.Length; i++)
                {
                    float r = WaveRadii[i] * s;
                    using (var p = new Pen(ink, Math.Max(1f, WavePens[i] * s)))
                        g.DrawArc(p, acx - r, cy - r, 2f * r, 2f * r, -90f, 180f);
                }
                return;
            }

            // 静音 ×: 与喇叭/声波同一笔画 (2.2 圆头), 居于弧带占的区域中心
            // (控件中心右 6.5px), 半宽 2.4 / 半高 3.2。
            using (var p = new Pen(ink, Math.Max(1f, 2.2f * s)))
            {
                p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                float mx = cx + 6.5f * s, my = cy, hw = 2.4f * s, hh = 3.2f * s;
                g.DrawLine(p, mx - hw, my - hh, mx + hw, my + hh);
                g.DrawLine(p, mx - hw, my + hh, mx + hw, my - hh);
            }
        }

        static PointF[] Scale(PointF[] pts, float cx, float cy, float s)
        {
            var r = new PointF[pts.Length];
            for (int i = 0; i < pts.Length; i++)
                r[i] = new PointF(cx + pts[i].X * s, cy + pts[i].Y * s);
            return r;
        }
    }


    /// <summary>
    /// 增益图标: 圆圈加号 (照用户给的 SVG 描的) —— 圆环一圈 + 中心十字, 线宽全部同宽。
    /// <para>1024 视图: 圆环外径 512 / 内径 409.6 (笔宽 102.4), 加号臂半长 307.2、臂厚 102.4;
    /// 22px 下笔宽 2.2、环中线半径 9.9、臂半长 6.6。</para>
    /// <para>静态、不可点: 增益没有开关语义, 也没有可切换的状态。做成按钮会让人去点,
    /// 点了却什么都不会发生 —— 那是比"少一个功能"更糟的体验。</para>
    /// </summary>
    class GainGlyph : Control
    {
        /// <summary>与 <see cref="SpeakerButton"/> 同一个墨色, 两个图标在同一列里才像一家。</summary>
        static readonly Color Ink = Color.FromArgb(95, 94, 90);

        public GainGlyph()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor
                | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Size = new Size(22, 22);
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            Color back = Parent != null ? Parent.BackColor : SystemColors.Control;
            using (var b = new SolidBrush(back)) g.FillRectangle(b, ClientRectangle);

            // 圆圈加号 (照用户给的 SVG 描的): 1024 视图圆环外径 512 内径 409.6 (笔宽 102.4),
            // 加号臂半长 307.2、臂厚 102.4, 全部同宽。22px 下笔宽 2.2、环中线半径 9.9、臂 ±6.6。
            // 圆环外缘会顶到 11 (=控件半宽), 缩一档基准 (s 用 /23) 给抗锯齿留 0.5px 余量。
            float s = Math.Min(Width, Height) / 23f;
            float cx = Width / 2f, cy = Height / 2f;
            const float ringR = 9.9f, stroke = 2.2f, arm = 6.6f;

            using (var pen = new Pen(Ink, stroke * s))
                g.DrawEllipse(pen, cx - ringR * s, cy - ringR * s, ringR * 2 * s, ringR * 2 * s);
            using (var pen = new Pen(Ink, stroke * s))
            {
                g.DrawLine(pen, cx - arm * s, cy, cx + arm * s, cy);
                g.DrawLine(pen, cx, cy - arm * s, cx, cy + arm * s);
            }
        }
    }


    /// <summary>
    /// 全局提示框: 白底 + 1px 描边 + 圆角, 弧度与窗口/卡片同源 (<see cref="NoFocusSplitContainer.WindowRadiusPx"/>)。
    /// <para>用 OwnerDraw 直接在原生 TOOLTIPS_CLASS 窗口 DC 上画背景/描边/文字, 再套同半径 Region 裁掉
    /// 四角 —— 文字走窗口 DC 才有 ClearType 子像素抗锯齿, 和其余控件一致 (批149 用户反馈 ULW 叠加层
    /// 的离屏位图文字偏粗)。批148 的 Region 尺寸竞态在批150 根治: Region 按 <c>e.ToolTipSize</c>
    /// (最终目标尺寸)栅格化, 不按弹出瞬间的旧 client 尺寸; 系统重置成方角时由窗口过程钩子补套。
    /// 注意 Draw 事件里不能 InvalidateRect —— 会触发一次 e.ToolTipText 为空的重绘, 描边/文字全丢。</para>
    /// </summary>
    internal sealed class RoundedToolTip : ToolTip
    {
        /// <summary>文字到边框的水平/垂直间距 (设计px)。</summary>
        const int PadX = 8, PadY = 6;

        // 批145: WinForms 注册的 tooltips_class32 窗口类带 CS_DROPSHADOW, 系统按**窗口矩形**
        // (不是圆角 Region)投方角阴影 —— 圆角白框外面因此还套一个方角灰框, 放大看就是"两个框"。
        // 阴影在 CreateWindow 时按类样式一次性决定, 窗口建好后再 SetClassLong 对已建窗口无效;
        // 所以在任何真实 ToolTip 窗口创建之前, 先用一个离屏小窗把该类注册出来 → 清
        // CS_DROPSHADOW → 关掉离屏窗。之后本进程所有 ToolTip 窗口都按已清的类样式创建,
        // 只剩自绘圆角框, 边框与卡片/下拉同一支 (OutputCardControl.BorderColor + 半像素对齐路径)。
        // 静态构造在首次 new 之前跑, 时机正好; 全程不泵消息, 避免构造期重入。
        static RoundedToolTip()
        {
            try
            {
                using (var host = new Form
                {
                    FormBorderStyle = FormBorderStyle.None,
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-4000, -4000),   // 离屏, 不可见
                    Size = new Size(8, 8),
                    Opacity = 0.01
                })
                {
                    host.Show();
                    var anchor = new Button { Parent = host, Size = new Size(4, 4) };
                    using (var warm = new ToolTip())
                    {
                        warm.SetToolTip(anchor, "w");
                        warm.Show("w", anchor, new Point(0, 0), 100);   // 同步建出 ToolTip 窗口
                        IntPtr h = TipWindowHandle(warm);
                        if (h != IntPtr.Zero)
                        {
                            int cls = GetClassLong(h, -26);              // GCL_STYLE
                            if ((cls & 0x00020000) != 0)                 // CS_DROPSHADOW
                                SetClassLong(h, -26, cls & ~0x00020000);
                        }
                    }
                    host.Close();
                }
            }
            catch { }   // 拿不到句柄就保持系统默认阴影, 不影响功能
        }

        public RoundedToolTip()
        {
            OwnerDraw = true;
            Popup += OnPopup;
            Draw += OnDraw;
        }

        void OnPopup(object sender, PopupEventArgs e)
        {
            ToolTip tip = (ToolTip)sender;
            string text = e.AssociatedControl == null ? "" : tip.GetToolTip(e.AssociatedControl);
            // 批149: 测量与绘制统一用项目基准字体 (UiDraw.UiFont), 与其余组件同源。
            Font font = UiDraw.UiFont;
            TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                | TextFormatFlags.ExpandTabs;
            Size ts = TextRenderer.MeasureText(text, font, new Size(1000, 1000), flags);
            e.ToolTipSize = new Size(ts.Width + Dpi.S(PadX) * 2, ts.Height + Dpi.S(PadY) * 2);
            DiagTipSize = e.ToolTipSize;

            IntPtr h = TipWindowHandle(tip);
            if (h == IntPtr.Zero) return;
            RECT drc;
            DiagPopupClient = GetClientRect(h, out drc)
                ? new Size(drc.Right - drc.Left, drc.Bottom - drc.Top) : Size.Empty;
            // 批150: Region 按**目标尺寸** (e.ToolTipSize) 栅格化, 不按弹出瞬间的旧 client 尺寸。
            // OnPopup 时 native 还没缩放窗口 (client 28x25、目标 313x62), 按旧尺寸套 Region
            // 就是批148 "偶发显示不全" 的根因。Region 先按目标尺寸做好, Draw 时窗口已缩放到
            // 目标尺寸, 裁剪正好吻合。
            TipHooks.Attach(h);
            ApplyRoundRegion(h, e.ToolTipSize.Width, e.ToolTipSize.Height);
        }

        [ThreadStatic] static bool inApplyRgn;

        /// <summary>批148/150 诊断 (只读): popupClient 是 OnPopup 拿到的旧 client, tip 是目标尺寸。</summary>
        internal static Size DiagPopupClient;
        internal static Size DiagTipSize;
        internal static Font DiagTipFont { get { return UiDraw.UiFont; } }   // 批149: 实际测量/绘制字体
        internal static int DiagRegionFixes;     // 批150: Draw/hook 补套 Region 的次数

        /// <summary>
        /// 把窗口裁成与描边同源的圆角矩形: Region 由**同一条 GDI+ 路径**栅格化而来,
        /// 与 OnDraw 画的圆角同心同半径。用 CreateRoundRectRgn 不行 —— 那是 GDI 自己
        /// 的弧, 与 GDI+ 的弧在弧端差 1~3px, 差值那圈被 FillRectangle 铺成白色, 就成了
        /// "圆角描边外面挂一块白色方角"。
        /// <paramref name="w"/>/<paramref name="hh"/> 是**目标尺寸**, 不是当前 client 尺寸。
        /// </summary>
        static void ApplyRoundRegion(IntPtr h, int w, int hh)
        {
            if (inApplyRgn) return;    // SetWindowRgn 会再触发 WM_SIZE/WM_WINDOWPOSCHANGED, 防递归
            if (h == IntPtr.Zero || w <= 0 || hh <= 0) return;
            IntPtr hr;
            // 路径 = **描边的外轮廓**: 描边笔心画在 (0,0,W-1,H-1) 上并吸附到整像素 (占满
            // 首/末行末列), 外沿就是 -0.5 与 W/H, 弧的外沿半径也多 0.5 —— 正好是下面这条
            // 外偏 0.5 的路径。Region 用内缩的版本会切掉描边的外半像素 (边框发虚变细)。
            float rx = NoFocusSplitContainer.WindowRadiusPx;
            using (var path = UiDraw.RoundRect(new RectangleF(-0.5f, -0.5f, w, hh), rx + 0.5f))
            using (var rgn = new Region(path))
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                hr = rgn.GetHrgn(g);
            }
            // SetWindowRgn 成功后 HRGN 归系统所有 (随窗口销毁释放), 不能再删;
            // 失败才自己删, 否则泄漏 GDI 对象。
            inApplyRgn = true;
            try
            {
                if (hr != IntPtr.Zero && SetWindowRgn(h, hr, false) == 0) DeleteObject(hr);
            }
            finally { inApplyRgn = false; }
        }

        /// <summary>当前裁剪区是否还是"方角"(四角该切的地方没切) —— 系统会周期性改回去。</summary>
        static bool CornerNotCut(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            // 采样点取角尖那 1 个像素 (1,1): 半径 8~12 的圆角在那里一定被切掉, 而系统自带的
            // "经典 2px 圆角"仍把它包在里面 —— 正好能区分"我们的圆角"和"被改回去的方角"。
            const int q = 1;
            IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
            if (rgn == IntPtr.Zero) return true;
            bool bad = true;
            try
            {
                int t = GetWindowRgn(h, rgn);            // 0=查询失败 1=NULL 2=SIMPLE 3=COMPLEX
                bad = t < 2 || PtInRegion(rgn, q, q);    // 没有区域/方角区域都算"没切"
            }
            finally { DeleteObject(rgn); }
            return bad;
        }

        /// <summary>
        /// 反射取 ToolTip 自己的 TOOLTIPS_CLASS 窗口句柄 (`ToolTip.window` 私有字段)。
        /// 取不到返回 Zero —— 调用方就当没有 Region; 绝不能退回 AssociatedWindow
        /// (那是关联控件的窗口, 不是提示框本身)。
        /// </summary>
        static IntPtr TipWindowHandle(ToolTip tip)
        {
            if (tip == null) return IntPtr.Zero;
            try
            {
                if (winField == null)
                    winField = typeof(ToolTip).GetField("window",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                object nw = winField == null ? null : winField.GetValue(tip);
                if (nw == null) return IntPtr.Zero;
                if (handleProp == null || handleProp.DeclaringType != nw.GetType())
                    handleProp = nw.GetType().GetProperty("Handle",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                        | System.Reflection.BindingFlags.NonPublic);
                return handleProp == null ? IntPtr.Zero : (IntPtr)handleProp.GetValue(nw, null);
            }
            catch { return IntPtr.Zero; }
        }

        static System.Reflection.FieldInfo winField;
        static System.Reflection.PropertyInfo handleProp;

        void OnDraw(object sender, DrawToolTipEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Rectangle r = e.Bounds;
            IntPtr h = TipWindowHandle(sender as ToolTip);
            // 批150: Draw 时 native 已缩放到目标尺寸。若 Region 还是旧的 (系统重置成方角,
            // 或 Popup 套的旧尺寸残留), 这里按最终尺寸兜底重套 —— 根治批148 的尺寸竞态截断。
            // redraw=false 免得在 WM_PAINT 里递归, 补完主动失效一次让下一帧带上正确裁剪。
            // 批150: Region 在 Popup 时按目标尺寸套好 (见 OnPopup), 系统若重置成方角由 hook 补套。
            // 这里不再 InvalidateRect —— 在 WM_PAINT 里失效会让 Draw 事件返回后立刻重绘,
            // 重绘帧的 e.ToolTipText 为空 → 描边/文字全丢, 只剩 FillRectangle 的白底。
            // Region 圆角是 GDI 硬裁剪(无抗锯齿), 其圆心与下面 GDI+ 绘制圆角差约 0.5px:
            // 两条弧之间那圈月牙若保留系统色, 就会在四角露出浅黄(255,255,225)或深色黑边。
            // 改为整块铺白: 月牙与圆角内部同为白色, 圆角外的部分由 Region 裁掉。
            using (var bg = new SolidBrush(Color.White))
                g.FillRectangle(bg, r);
            using (var path = UiDraw.RoundRect(
                new RectangleF(r.X, r.Y, r.Width - 1f, r.Height - 1f),
                NoFocusSplitContainer.WindowRadiusPx))
            using (var pen = new Pen(OutputCardControl.BorderColor))
                g.DrawPath(pen, path);
            Rectangle textRect = Rectangle.Inflate(r, -Dpi.S(PadX), -Dpi.S(PadY));
            // 批149: 用项目基准字体 (UiDraw.UiFont), 与测量端一致; 文字画在窗口 DC 上,
            // TextRenderer 走 GDI ClearType —— 和按钮/卡片等控件的字形粗细完全一致。
            TextRenderer.DrawText(g, e.ToolTipText, UiDraw.UiFont, textRect, Color.FromArgb(44, 44, 42),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak
                | TextFormatFlags.NoPrefix | TextFormatFlags.ExpandTabs);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr h, out RECT rc);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetClassLongW")]
        static extern int GetClassLong(IntPtr h, int n);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetClassLongW")]
        static extern int SetClassLong(IntPtr h, int n, int v);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowRgn(IntPtr hWnd, IntPtr hRgn);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetRgnBox(IntPtr hRgn, out RECT rc);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool InvalidateRect(IntPtr hWnd, IntPtr rc, bool erase);
        [System.Runtime.InteropServices.DllImport("gdi32.dll", EntryPoint = "CreateRectRgn")]
        static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool PtInRegion(IntPtr hRgn, int x, int y);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hObj);

        /// <summary>
        /// 提示框窗口的窗口过程钩子: comctl32 在弹出/定位/改尺寸时会把 Region 改回它
        /// 自带的"经典 2px 圆角"(几乎方角), 于是我们画的 8px 圆角描边外面又露出白色
        /// 方角。这里在**原窗口过程处理完之后**把裁剪区重设成圆角 —— 时序上必须
        /// 在后, 所以用 NativeWindow 链住而不是定时器。
        /// </summary>
        sealed class TipWindowHook : NativeWindow
        {
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                switch (m.Msg)
                {
                    case 0x0047:   // WM_WINDOWPOSCHANGED (弹出定位/改尺寸)
                    case 0x0018:   // WM_SHOWWINDOW
                        // 批150: 用当前 client 尺寸重套 (此时 native 已缩放完), 幂等。
                        if (CornerNotCut(Handle))
                        {
                            RECT rc;
                            if (GetClientRect(Handle, out rc))
                            {
                                ApplyRoundRegion(Handle, rc.Right - rc.Left, rc.Bottom - rc.Top);
                                DiagRegionFixes++;
                            }
                        }
                        break;
                }
            }
        }

        static class TipHooks
        {
            static readonly System.Collections.Generic.Dictionary<IntPtr, TipWindowHook> map =
                new System.Collections.Generic.Dictionary<IntPtr, TipWindowHook>();

            public static void Attach(IntPtr h)
            {
                if (h == IntPtr.Zero || map.ContainsKey(h)) return;
                Prune();
                try
                {
                    var hook = new TipWindowHook();
                    hook.AssignHandle(h);      // 保存原窗口过程并链到前面
                    map[h] = hook;
                }
                catch { }
            }

            /// <summary>清掉已销毁句柄 (ToolTip 会重建窗口), 免得句柄被系统复用后错链到别的窗口。</summary>
            static void Prune()
            {
                var dead = new System.Collections.Generic.List<IntPtr>();
                foreach (var kv in map)
                    if (!IsWindow(kv.Key)) dead.Add(kv.Key);
                foreach (IntPtr k in dead)
                {
                    try { map[k].ReleaseHandle(); } catch { }
                    map.Remove(k);
                }
            }

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern bool IsWindow(IntPtr h);
        }
    }

    /// <summary>
    /// 菜单项说明用的悬浮气泡: 无边框、不抢焦点、白色圆角框, 弧度同窗口。
    /// <para>不用 ToolTip.Show: 那个原生窗口弹出时会让 ToolStripDropDown 以为失焦,
    /// 于是菜单整块收起, 说明气泡也跟着没了。无激活的 Form 则不会打断菜单的悬停链。</para>
    /// </summary>
    internal sealed class RoundedTipForm : Form
    {
        const int PadX = 8, PadY = 6;
        string tipText = "";

        public RoundedTipForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.White;
            DoubleBuffered = true;
            TopMost = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public void ShowTip(string text, Point screenPoint)
        {
            if (string.IsNullOrEmpty(text)) { Hide(); return; }
            tipText = text;
            Size ts = TextRenderer.MeasureText(text, UiDraw.UiFont, new Size(1000, 1000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.ExpandTabs);
            Size = new Size(ts.Width + Dpi.S(PadX) * 2, ts.Height + Dpi.S(PadY) * 2);
            Rectangle wa = Screen.FromPoint(screenPoint).WorkingArea;
            int x = screenPoint.X + Dpi.S(12), y = screenPoint.Y + Dpi.S(12);
            if (x + Width > wa.Right) x = wa.Right - Width;
            if (y + Height > wa.Bottom) y = wa.Bottom - Height;
            Location = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
            // 裁剪区取**描边外轮廓**: 描边笔心在 (0,0,W-1,H-1) 上吸附到整像素 (占满首/末行末列),
            // 外沿就是 -0.5/W,H, 弧的外沿半径也多 0.5 —— 内缩的 Region 会切掉描边外半像素 (边框发虚),
            // 而等于客户区的 Region 又比弧宽 1px, 右下角会漏出 1~2px 白点 (批146 用户报的"白色方角块")。
            using (var path = UiDraw.RoundRect(
                new RectangleF(-0.5f, -0.5f, Width, Height),
                NoFocusSplitContainer.WindowRadiusPx + 0.5f))
            {
                Region oldRegion = Region;
                Region = new Region(path);
                if (oldRegion != null) oldRegion.Dispose();
            }
            if (!Visible) Show();
            else Refresh();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            // 本窗 Graphics 有半像素偏置: 路径写 0.5 时笔心落在整数处, 1px 描边被抗锯齿
            // 拆成两条 50% 灰。写整数坐标才让笔心回到像素中心, 得到与卡片/下拉一致的
            // 清晰 1px (203,208,216)。Region 也留在整数边界, 不切掉这条线的外侧半像素。
            using (var path = UiDraw.RoundRect(
                new RectangleF(0f, 0f, Width - 1f, Height - 1f),
                NoFocusSplitContainer.WindowRadiusPx))
            using (var bg = new SolidBrush(Color.White))
            using (var pen = new Pen(OutputCardControl.BorderColor))
            {
                e.Graphics.FillPath(bg, path);
                e.Graphics.DrawPath(pen, path);
            }
            TextRenderer.DrawText(e.Graphics, tipText, UiDraw.UiFont,
                Rectangle.Inflate(ClientRectangle, -Dpi.S(PadX), -Dpi.S(PadY)),
                Color.FromArgb(44, 44, 42),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak
                | TextFormatFlags.NoPrefix | TextFormatFlags.ExpandTabs);
        }
    }

    /// <summary>自绘用的公共绘制工具。</summary>
    static class UiDraw
    {
        /// <summary>
        /// 项目统一 UI 字体: 与 MainForm / AddOutputDialog / SettingsFlyout / 校准窗的基准字体
        /// 完全同源 (Microsoft YaHei UI 9pt)。提示框测量与绘制必须共用它 —— 不用
        /// SystemFonts.MessageBoxFont: 那个随系统主题/语言漂移, 会和其余组件字体分叉。
        /// </summary>
        public static readonly Font UiFont = new Font("Microsoft YaHei UI", 9F);

        /// <summary>
        /// 圆角矩形路径 (浮点版)。**1px 描边必须用它**: 传 (0.5, 0.5, W-1, H-1) 让笔心落在像素中心,
        /// 线正好覆盖一整列像素, 是纯黑; 用整数矩形时笔心在像素边界上, 抗锯齿把 1px 拆成
        /// 两条 50% 灰 —— 放大看就是"边框发灰、比 1px 粗"。
        /// </summary>
        public static System.Drawing.Drawing2D.GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            float max = Math.Min(r.Width, r.Height) / 2f;
            float d = Math.Min(radius, max) * 2f;
            if (d <= 0f)
            {
                path.AddRectangle(r);
            }
            else
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
            }
            return path;
        }

        /// <summary>
        /// 椭圆圆角矩形路径: 水平半径 rx 与垂直半径 ry 各自独立 (CSS border-radius:
        /// rx/ry 的等价物)。给**高度不足**的细长条用 —— 端部圆头的垂直半径被高度
        /// 钳到半高是几何必然, 但水平半径可以拉到窗口圆角那么大, 端部弧的横向
        /// 跨度便与窗口四角一致 (用户批97: "所有圆角包括分隔条的")。
        /// </summary>
        public static System.Drawing.Drawing2D.GraphicsPath RoundRectEx(RectangleF r, float rx, float ry)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            float mx = Math.Min(rx, r.Width / 2f), my = Math.Min(ry, r.Height / 2f);
            float dx = mx * 2f, dy = my * 2f;
            if (dx <= 0f || dy <= 0f)
            {
                path.AddRectangle(r);
            }
            else
            {
                path.AddArc(r.X, r.Y, dx, dy, 180, 90);
                path.AddArc(r.Right - dx, r.Y, dx, dy, 270, 90);
                path.AddArc(r.Right - dx, r.Bottom - dy, dx, dy, 0, 90);
                path.AddArc(r.X, r.Bottom - dy, dx, dy, 90, 90);
                path.CloseFigure();
            }
            return path;
        }

        /// <summary>1px 描边用的路径: 客户区四边各内缩半像素。</summary>
        public static System.Drawing.Drawing2D.GraphicsPath PenRect(Control c, int radius)
        {            return RoundRect(new RectangleF(0.5f, 0.5f, c.Width - 1f, c.Height - 1f), radius);
        }

        /// <summary>圆角矩形路径 (radius 会被夹到不超过半高/半宽)。</summary>
        public static System.Drawing.Drawing2D.GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            int max = Math.Min(r.Width, r.Height) / 2;
            int d = Math.Min(radius, max) * 2;
            if (d <= 0)
            {
                path.AddRectangle(r);
            }
            else
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
            }
            return path;
        }
    }
}
