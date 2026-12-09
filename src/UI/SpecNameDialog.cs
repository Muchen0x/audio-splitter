using System;
using System.Drawing;
using System.Windows.Forms;

namespace StereoSplitter
{
    /// <summary>
    /// 「保存当前配置」的自定义名称输入框: 与主窗口/添加设备弹窗同一套自绘标题栏 +
    /// Win11 圆角边框 + 圆角文本框 + 圆角按钮, 几何全用设计像素, Load 里 Dpi.ScaleForm 统一缩放。
    /// <para>校验: 非空、去首尾空白、长度 ≤ <see cref="SpecProfileStore.MaxNameLength"/>、
    /// 不含 ini 会截坏的字符 (=、回车换行)。重名由调用方在主窗口里二次确认覆盖。</para>
    /// </summary>
    sealed class SpecNameDialog : Form
    {
        const int TitleBarDesignHeight = 32;
        const int BodyH = 162;                       // 标题栏以下的设计高度 (标签/输入/说明/按钮互不重叠)
        const int BtnW = 78, BtnH = 28, BtnGap = 58;
        const int M = 16;

        CaptionButton titleClose;
        readonly TextBox txtName = new TextBox { BorderStyle = BorderStyle.None };
        readonly RoundButton btnOk, btnCancel;
        readonly Rectangle parentBounds;

        /// <summary>确认后的名称 (Trim 过); 取消为 null。</summary>
        public string ProfileName { get; private set; }

        public SpecNameDialog(string suggestedName, Rectangle parent)
        {
            parentBounds = parent;
            Text = "保存当前配置";
            // 批169: CenterParent 在本项目里会退化成屏幕居中(见 LatencyCalibrationForm 批151),
            // 且弹层未收时会被浮窗盖住 —— 改 Manual + Load 里按主窗口 Bounds 自己算中心。
            StartPosition = FormStartPosition.Manual;
            // 批192: 顶层浮层原位可见, 弹框自己置顶盖住它 (不用移走浮层)。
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
            ClientSize = new Size(330, BodyH + TitleBarDesignHeight);
            Font = new Font("Microsoft YaHei UI", 9F);
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            titleClose = new CaptionButton(CaptionGlyph.Close) { AccessibleName = "关闭", NeutralClose = true };
            titleClose.Click += (s, e) => { DialogResult = DialogResult.Cancel; };

            int top = TitleBarDesignHeight;
            // 批169: 原来标签 y=26 与输入框 y=22..50 重叠 (文字压在框里), 说明 y=78..96
            // 又压到按钮 y=88..116 —— 重排为标签→输入框→说明→按钮, 各行留出空隙。
            var lbl = new Label
            {
                Text = "配置名称:",
                Location = new Point(M, 12 + top),
                AutoSize = true
            };
            var shell = new RoundTextShell(txtName)
            {
                Location = new Point(M, 34 + top),
                Size = new Size(330 - M * 2, 28)
            };
            shell.LayoutInner();
            txtName.Text = suggestedName ?? "";
            txtName.SelectAll();

            var hint = new Label
            {
                Text = "保存输出卡片、捕获设备、音量 / 增益 / 延迟等当前设置。",
                Location = new Point(M, 72 + top),
                AutoSize = true,
                ForeColor = Color.FromArgb(124, 130, 138)
            };
            int btnY = BodyH - M - BtnH;
            int btnLeft = (330 - (BtnW * 2 + BtnGap)) / 2;
            // 批171: 按用户要求「保存」在左、「取消」在右 (与添加设备对话框一致)。
            btnCancel = new RoundButton
            {
                Text = "取消",
                Location = new Point(btnLeft + BtnW + BtnGap, btnY + top),
                Size = new Size(BtnW, BtnH),
                Outline = true,
                FillColor = Color.White,
                BorderColor = OutputCardControl.BorderColor,
                TextColor = Color.FromArgb(64, 64, 64)
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
            btnOk = new RoundButton
            {
                Text = "保存",
                Location = new Point(btnLeft, btnY + top),
                Size = new Size(BtnW, BtnH),
                Outline = true,
                FillColor = Color.White,
                BorderColor = OutputCardControl.BorderColor,
                TextColor = Color.FromArgb(64, 64, 64)
            };
            btnOk.Click += (s, e) => Confirm();

            Controls.AddRange(new Control[] { lbl, shell, hint, btnOk, btnCancel, titleClose });
            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Load += (s2, e2) =>
            {
                Dpi.ScaleForm(this);
                titleClose.SetBounds(ClientSize.Width - Dpi.S(46), 0, Dpi.S(46), Padding.Top);
                CenterOverParent();
                ApplyWindowFrame();
            };
        }

        /// <summary>批169: 与校准窗同一手法 —— 摆到主窗口正中央, 夹到所在显示器工作区。</summary>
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

        /// <summary>圆角文本壳: 与卡片/下拉同一支浅灰描边, 原生 TextBox 去边框嵌在里面。</summary>
        sealed class RoundTextShell : Panel
        {
            readonly TextBox inner;
            public RoundTextShell(TextBox box)
            {
                inner = box;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
                inner.BorderStyle = BorderStyle.None;
                inner.BackColor = Color.White;
                // 批170: 原来 Dock=Fill 让文字紧贴圆角边框, 看着像输入框没画好。
                // 改设计像素内缩, Dpi.ScaleForm 会跟着整体缩放。
                inner.Dock = DockStyle.None;
                Controls.Add(inner);
            }

            /// <summary>文字区相对圆角边框内缩 (设计像素)。</summary>
            public void LayoutInner()
            {
                const int padX = 9, padY = 5;
                inner.Location = new Point(padX, padY);
                inner.Size = new Size(Math.Max(1, Width - padX * 2), Math.Max(1, Height - padY * 2));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var path = UiDraw.RoundRect(
                    new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), NoFocusSplitContainer.WindowRadiusPx))
                using (var brush = new SolidBrush(Color.White))
                {
                    e.Graphics.FillPath(brush, path);
                    using (var pen = new Pen(OutputCardControl.BorderColor))
                        e.Graphics.DrawPath(pen, path);
                }
            }
        }

        void Confirm()
        {
            string name = (txtName.Text ?? "").Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "请输入配置名称。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtName.Focus();
                return;
            }
            if (name.Length > Infrastructure.SpecProfileStore.MaxNameLength)
            {
                MessageBox.Show(this, "配置名称不能超过 " + Infrastructure.SpecProfileStore.MaxNameLength +
                    " 个字符。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtName.Focus();
                return;
            }
            if (name.IndexOf('=') >= 0 || name.IndexOf('\r') >= 0 || name.IndexOf('\n') >= 0)
            {
                MessageBox.Show(this, "配置名称不能包含 = 或换行符。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtName.Focus();
                return;
            }
            ProfileName = name;
            DialogResult = DialogResult.OK;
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
                CenterOverParent();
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
