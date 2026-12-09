using System;
using System.Drawing;
using System.Windows.Forms;

namespace StereoSplitter
{
    /// <summary>
    /// 一次性提示的单按钮弹窗 (批218: 「启动中止」改用本窗)。
    /// 视觉与「添加设备」(<see cref="AddOutputDialog"/>) / 覆盖保存确认框
    /// (<see cref="SpecConfirmDialog"/>) 同一套: 自绘标题栏 + 中立关闭键 + Win11 圆角边框 +
    /// 白色圆角描边按钮, SystemColors.Control 底色; 几何全用设计像素, Load 里统一 DPI 缩放。
    /// <para>不用原生 MessageBox: 系统标题栏/按钮与程序其余弹窗明显两截; 也不靠 CenterParent
    /// (批169 记录它在项目里会退化成屏幕居中) —— 按主窗口 Bounds 自己算中心并夹进工作区。</para>
    /// <para>消息可含 \n 与长行, 按实际测量高度伸缩; 只有一个「确定」(关闭键同义), 调用方不检查结果。</para>
    /// </summary>
    sealed class NoticeDialog : Form
    {
        const int TitleBarDesignHeight = 32;
        const int DesignW = 420;
        const int M = 16;
        const int BtnW = 78, BtnH = 28;

        CaptionButton titleClose;
        readonly RoundButton btnOk;
        readonly Rectangle parentBounds;

        /// <summary>
        /// 内容区设计高度: 文本上留白 12 + 文本(至少一行 20) + 文本到按钮 20 + 按钮 28 + 底部留白 16。
        /// 抽成纯函数供 selftest/探针无 UI 验证单调性与下限。
        /// </summary>
        internal static int BodyHeight(int measuredTextHeight)
        {
            int h = 12 + Math.Max(20, measuredTextHeight) + 20 + BtnH + M;
            return Math.Max(110, h);
        }

        public NoticeDialog(string message, string caption, Rectangle parent)
        {
            parentBounds = parent;
            Text = string.IsNullOrEmpty(caption) ? "提示" : caption;
            StartPosition = FormStartPosition.Manual;
            // 批192: 顶层浮层未收时普通模态框会被盖住 —— 弹框自己置顶。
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
            Font = new Font("Microsoft YaHei UI", 9F);
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            string text = message ?? "";
            int textW = DesignW - M * 2;
            int textH = TextRenderer.MeasureText(text, Font, new Size(textW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height;
            int bodyH = BodyHeight(textH);
            ClientSize = new Size(DesignW, bodyH + TitleBarDesignHeight);

            titleClose = new CaptionButton(CaptionGlyph.Close) { AccessibleName = "关闭", NeutralClose = true };
            titleClose.Click += (s, e) => { DialogResult = DialogResult.OK; };

            int top = TitleBarDesignHeight;
            var lbl = new Label
            {
                Text = text,
                Location = new Point(M, 12 + top),
                Size = new Size(textW, Math.Max(20, textH)),
                AutoSize = false,
                UseCompatibleTextRendering = false
            };
            int btnY = bodyH - M - BtnH;
            btnOk = new RoundButton
            {
                Text = "确定",
                Location = new Point((DesignW - BtnW) / 2, btnY + top),
                Size = new Size(BtnW, BtnH),
                Outline = true,
                FillColor = Color.White,
                BorderColor = OutputCardControl.BorderColor,
                TextColor = Color.FromArgb(64, 64, 64)
            };
            btnOk.Click += (s, e) => { DialogResult = DialogResult.OK; };

            Controls.AddRange(new Control[] { lbl, btnOk, titleClose });
            AcceptButton = btnOk;
            CancelButton = btnOk;
            Load += (s2, e2) =>
            {
                Dpi.ScaleForm(this);
                titleClose.SetBounds(ClientSize.Width - Dpi.S(46), 0, Dpi.S(46), Padding.Top);
                Location = SpecConfirmDialog.CenterOver(parentBounds, Size,
                    Screen.FromRectangle(parentBounds.IsEmpty
                        ? Screen.PrimaryScreen.WorkingArea : parentBounds).WorkingArea);
                ApplyWindowFrame();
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
                // 保留 THICKFRAME 让 DWM 给圆角/边框几何, 但客户区盖满整窗, 系统标题栏一律不画。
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
                Location = SpecConfirmDialog.CenterOver(parentBounds, Size,
                    Screen.FromRectangle(parentBounds.IsEmpty
                        ? Screen.PrimaryScreen.WorkingArea : parentBounds).WorkingArea);
                ApplyWindowFrame();
            })) return;
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == WM_NCACTIVATE) { m.Result = (IntPtr)1; Invalidate(new Rectangle(0, 0, ClientSize.Width, Padding.Top)); return; }
            if (m.Msg == WM_NCPAINT) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
            // 系统没有标题栏可拖: 标题区空白交回 HTCAPTION (关闭键是子控件, 自己收点击)。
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
