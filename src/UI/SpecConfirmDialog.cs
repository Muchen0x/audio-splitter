using System;
using System.Drawing;
using System.Windows.Forms;

namespace StereoSplitter
{
    /// <summary>
    /// 批189: 右键配置项的「覆盖保存」二次确认框。视觉与「保存当前配置」名称输入框
    /// (<see cref="SpecNameDialog"/>) 同一套: 自绘标题栏 + 中立关闭键, 阴影/DWM 圆角边框,
    /// 主提示 + 灰色警告两行, 底部两颗圆角描边按钮; 几何全用设计像素, Load 里统一 DPI 缩放。
    /// <para>不用原生 MessageBox: 原生样式与程序其余弹窗不一致, 且 owner 锚点窗在浮层未收时
    /// 会让它看着落在左上角。这里按主窗口 Bounds 自己算中心并夹到所在显示器工作区。</para>
    /// </summary>
    sealed class SpecConfirmDialog : Form
    {
        const int TitleBarDesignHeight = 32;
        const int BodyH = 138;                       // 标题栏以下的设计高度 (提示/警告/按钮不重叠)
        const int DesignW = 330;
        const int BtnW = 78, BtnH = 28, BtnGap = 58;
        const int M = 16;

        /// <summary>覆盖保存的主提示。名称由调用方给出, 与日志/菜单里的名字逐字一致。</summary>
        internal static string ConfirmMessage(string name)
        {
            return "确定把当前设置覆盖保存到「" + (name ?? "") + "」？";
        }

        /// <summary>覆盖不可撤销 —— 单独一行灰字, 与名称框的说明文字同一视觉层级。</summary>
        internal const string ConfirmHint = "原有内容将被替换，不可撤销。";

        /// <summary>
        /// 纯几何: 把 size 放到 anchor 中心并夹在 work 内。抽成静态便于 selftest 无 UI 验证。
        /// </summary>
        internal static Point CenterOver(Rectangle anchor, Size size, Rectangle work)
        {
            Rectangle a = anchor.IsEmpty ? work : anchor;
            int x = a.Left + (a.Width - size.Width) / 2;
            int y = a.Top + (a.Height - size.Height) / 2;
            return new Point(Math.Max(work.Left, Math.Min(x, work.Right - size.Width)),
                             Math.Max(work.Top, Math.Min(y, work.Bottom - size.Height)));
        }

        CaptionButton titleClose;
        readonly RoundButton btnYes, btnNo;
        readonly Rectangle parentBounds;

        public SpecConfirmDialog(string message, string hint, string caption, Rectangle parent)
        {
            parentBounds = parent;
            Text = string.IsNullOrEmpty(caption) ? "保存当前配置" : caption;
            StartPosition = FormStartPosition.Manual;
            // 批192: 「更多」浮层是顶层 ToolStripDropDown, 普通模态框会被它盖住;
            // 弹框自己置顶, 浮层就不用移出屏幕了 (用户要求原位可见)。
            TopMost = true;
            FormBorderStyle = FormBorderStyle.None;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.AllPaintingInWmPaint, true);
            DoubleBuffered = true;
            BackColor = SystemColors.Control;
            Padding = new Padding(0, TitleBarDesignHeight, 0, 0);
            ClientSize = new Size(DesignW, BodyH + TitleBarDesignHeight);
            Font = new Font("Microsoft YaHei UI", 9F);
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            titleClose = new CaptionButton(CaptionGlyph.Close) { AccessibleName = "关闭", NeutralClose = true };
            titleClose.Click += (s, e) => { DialogResult = DialogResult.Cancel; };

            int top = TitleBarDesignHeight;
            var lbl = new Label
            {
                Text = message ?? "",
                Location = new Point(M, 12 + top),
                Size = new Size(DesignW - M * 2, 40),
                AutoSize = false,
                UseCompatibleTextRendering = false
            };
            var warn = new Label
            {
                Text = hint ?? "",
                Location = new Point(M, 56 + top),
                AutoSize = true,
                ForeColor = Color.FromArgb(124, 130, 138)
            };
            int btnY = BodyH - M - BtnH;
            int btnLeft = (DesignW - (BtnW * 2 + BtnGap)) / 2;
            // 与名称框同款: 白色圆角描边按钮, 批190 按下用户要求交换 —— 取消在左、确定在右。
            btnYes = NewButton("是", btnLeft + BtnW + BtnGap, btnY + top);
            btnYes.Click += (s, e) => { DialogResult = DialogResult.Yes; };
            btnNo = NewButton("否", btnLeft, btnY + top);
            btnNo.Click += (s, e) => { DialogResult = DialogResult.No; };

            Controls.AddRange(new Control[] { lbl, warn, btnYes, btnNo, titleClose });
            AcceptButton = btnYes;
            CancelButton = btnNo;
            Load += (s2, e2) =>
            {
                Dpi.ScaleForm(this);
                titleClose.SetBounds(ClientSize.Width - Dpi.S(46), 0, Dpi.S(46), Padding.Top);
                Location = CenterOver(parentBounds, Size,
                    Screen.FromRectangle(parentBounds.IsEmpty
                        ? Screen.PrimaryScreen.WorkingArea : parentBounds).WorkingArea);
                ApplyWindowFrame();
            };
        }

        static RoundButton NewButton(string text, int x, int y)
        {
            return new RoundButton
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(BtnW, BtnH),
                Outline = true,
                FillColor = Color.White,
                BorderColor = OutputCardControl.BorderColor,
                TextColor = Color.FromArgb(64, 64, 64)
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int h = Padding.Top;
            if (h <= 0) return;
            using (var b = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(b, 0, 0, ClientSize.Width, h);
            int x = Dpi.S(12);
            int limit = titleClose != null ? titleClose.Left - Dpi.S(8) : ClientSize.Width - Dpi.S(8);
            TextRenderer.DrawText(e.Graphics, Text, Font,
                new Rectangle(x, 0, Math.Max(0, limit - x), h), Color.FromArgb(32, 32, 32),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void ApplyWindowFrame()
        {
            if (!IsHandleCreated) return;
            try
            {
                int round = 2;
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
        const int WM_NCACTIVATE = 0x0086;
        const int WM_NCPAINT = 0x0085;
        const int WM_NCHITTEST = 0x0084;
        const int HTCLIENT = 1, HTCAPTION = 2;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= WS_THICKFRAME | WS_SYSMENU;
                cp.ExStyle |= ResizeFlickerGuard.WS_EX_COMPOSITED;
                return cp;
            }
        }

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
                titleClose.SetBounds(ClientSize.Width - Dpi.S(46), 0, Dpi.S(46), Padding.Top);
                Location = CenterOver(parentBounds, Size,
                    Screen.FromRectangle(parentBounds.IsEmpty
                        ? Screen.PrimaryScreen.WorkingArea : parentBounds).WorkingArea);
                ApplyWindowFrame();
            })) return;
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == WM_NCACTIVATE) { m.Result = (IntPtr)1; Invalidate(new Rectangle(0, 0, ClientSize.Width, Padding.Top)); return; }
            if (m.Msg == WM_NCPAINT) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
            if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT)
            {
                var cursor = new Point((short)(m.LParam.ToInt64() & 0xFFFF),
                                       (short)((m.LParam.ToInt64() >> 16) & 0xFFFF));
                Point p = PointToClient(cursor);
                if (p.Y >= 0 && p.Y < Padding.Top)
                {
                    if (titleClose != null && titleClose.Visible && titleClose.Bounds.Contains(p))
                        m.Result = (IntPtr)HTCLIENT;
                    else m.Result = (IntPtr)HTCAPTION;
                }
            }
        }
    }
}
