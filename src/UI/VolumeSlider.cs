using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace StereoSplitter
{
    /// <summary>
    /// 自绘音量滑条 (替代原生 TrackBar)。
    /// 原生 TrackBar 是 comctl32 控件: 轨道固定灰蓝配色、不能自绘, 且轨道画在控件顶部
    /// +10px 处, 控件底部十几像素纯属占位 —— 卡片里就成了"下面一大块空白"。
    /// 这里自己画: 已滑过的左段填蓝色, 右侧浅灰, 滑块白底蓝边, 轨道垂直居中。
    ///
    /// 行为对齐原 TrackBar, 并扩展非滑块处的拖动:
    ///   - 点滑块拖 = 连续跟随光标
    ///   - 鼠标不在滑块上 (轨道/空白处) 按住拖动 = 按水平位移相对移动, 不跳变
    ///   - 鼠标不在滑块上单击 (未拖动) = ±LargeChange 一次 (与"点击每次 5%"一致)
    ///   - 方向键 ±SmallChange, PageUp/PageDown ±LargeChange, Home/End 到两端
    ///   - ValueChanged 任何变化都发; Scroll 只在用户操作时发 (程序赋值不发, 免得回写循环)
    /// </summary>
    class VolumeSlider : Control
    {
        int minimum = 0;
        int maximum = 100;
        int value = 100;
        int smallChange = 1;
        int largeChange = 5;
        bool dragging;
        bool hoverThumb;
        bool relativeDrag;      // 非滑块处按下: 拖动按位移相对移动, 未拖动松开才步进
        int dragStartX;         // 相对拖动基准: 按下时的 X 与值
        int dragStartValue;
        bool dragMoved;         // 相对拖动已超过点击容差 (抬起不再按单击步进)

        /// <summary>非滑块处按下后, 水平移动超过此像素数才算拖动 (否则抬起按单击处理)。</summary>
        internal const int RelativeDragSlop = 3;

        static readonly Color TrackBack = Color.FromArgb(216, 219, 224);
        static readonly Color Accent = Color.FromArgb(0, 120, 215);
        static readonly Color AccentHot = Color.FromArgb(0, 95, 184);
        static readonly Color DisabledFill = Color.FromArgb(198, 202, 208);
        static readonly Color DisabledTrack = Color.FromArgb(226, 228, 232);

        public event EventHandler ValueChanged;
        /// <summary>用户拖动/点击/键盘改变值时触发 (程序改 Value 不触发)。</summary>
        public event EventHandler Scroll;

        /// <summary>
        /// 当前活着的滑条 (按屏幕矩形做命中判定)。
        /// <para>不用 WindowFromPoint: 光标下可能压着别的进程的小窗 (桌面小工具、输入法候选、
        /// 屏幕录制浮条……), 命中会落到那个窗口上, 结果滑条既收不到滚轮、也不会被识别成滑条,
        /// 表现为"鼠标明明在音量条上滚, 却什么都不发生"。按自己的矩形判定不受任何遮挡干扰。</para>
        /// </summary>
        static readonly System.Collections.Generic.List<VolumeSlider> live =
            new System.Collections.Generic.List<VolumeSlider>();

        /// <summary>屏幕坐标命中的滑条 (取最后创建的那个, 即 Z 序最上)。找不到返回 null。</summary>
        public static VolumeSlider HitTestScreen(Point screenPoint)
        {
            for (int i = live.Count - 1; i >= 0; i--)
            {
                VolumeSlider s = live[i];
                if (s == null || s.IsDisposed || !s.Visible || !s.Enabled) continue;
                if (!s.RectangleToScreen(s.ClientRectangle).Contains(screenPoint)) continue;
                // 卡片被滚出卡片区后只是被**裁剪**掉, Visible 仍为 true、矩形仍延伸到下方 ——
                // 不查祖先可视区的话, 鼠标在日志区滚动会命中这些"看不见的滑条",
                // 结果日志不滚、卡片区却在动 (或音量被改)。逐级要求落在祖先客户区内。
                if (!InsideAncestors(s, screenPoint)) continue;
                return s;
            }
            return null;
        }

        static bool InsideAncestors(Control c, Point screenPoint)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
            {
                if (p is Form) break;                    // 窗体边界不再往下算
                if (!p.IsHandleCreated || p.IsDisposed) return false;
                if (!p.RectangleToScreen(p.ClientRectangle).Contains(screenPoint)) return false;
            }
            return true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!live.Contains(this)) live.Add(this);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            live.Remove(this);
            base.OnHandleDestroyed(e);
        }

        public VolumeSlider()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 20;
            TabStop = true;
        }

        public int Minimum
        {
            get { return minimum; }
            set
            {
                if (minimum == value) return;
                minimum = value;
                if (maximum < minimum) maximum = minimum;
                Reclamp();
            }
        }

        public int Maximum
        {
            get { return maximum; }
            set
            {
                if (maximum == value) return;
                maximum = value;
                if (maximum < minimum) minimum = maximum;
                Reclamp();
            }
        }

        /// <summary>上下限变动后把当前值夹回区间。</summary>
        void Reclamp()
        {
            int v = value;
            if (v < minimum) v = minimum;
            if (v > maximum) v = maximum;
            if (v != value) SetValue(v, false);
            else Invalidate();
        }

        public int SmallChange
        {
            get { return smallChange; }
            set { smallChange = Math.Max(1, value); }
        }

        public int LargeChange
        {
            get { return largeChange; }
            set { largeChange = Math.Max(1, value); }
        }

        /// <summary>当前值。程序赋值只发 ValueChanged (不发 Scroll), 与 TrackBar 一致。</summary>
        public int Value
        {
            get { return value; }
            set { SetValue(value, false); }
        }

        int ThumbRadius
        {
            get { int r = Math.Min(Height, 20) / 2 - 3; return r < 5 ? 5 : r; }
        }

        /// <summary>这次焦点是不是鼠标点出来的 (鼠标焦点要立刻退回去, 不留框)。</summary>
        bool mouseFocus;

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (!mouseFocus) return;
            // 兜底: 就算基类在 MouseDown 时抢了焦点, 也延后一拍还给窗体
            try { BeginInvoke((Action)(() => { UiFocus.ParkOnForm(this); mouseFocus = false; })); }
            catch { }
        }

        /// <summary>
        /// 滚轮一格 = LargeChange (主音量/卡片/增益都是 5), 与"点击轨道每次 5%"一致。
        /// 返回是否吃掉这次滚轮 (false = 没动值, 让卡片区自己滚)。
        /// </summary>
        public bool ApplyWheelDelta(int delta)
        {
            if (!Enabled || delta == 0) return false;
            int notches = delta / 120;
            if (notches == 0) notches = delta > 0 ? 1 : -1;
            SetValue(value + largeChange * notches, true);
            return true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // 不调 base: 值已到顶/到底时也不让消息继续上冒去滚卡片列表
            ApplyWheelDelta(e.Delta);
        }

        int TrackLeft { get { return ThumbRadius; } }
        int TrackRight { get { return Width - ThumbRadius - 1; } }

        int ValueToX(int v)
        {
            int span = maximum - minimum;
            if (span <= 0) return TrackLeft;
            double ratio = (double)(v - minimum) / span;
            return TrackLeft + (int)Math.Round(ratio * (TrackRight - TrackLeft));
        }

        int XToValue(int x)
        {
            int span = TrackRight - TrackLeft;
            if (span <= 0) return minimum;
            double ratio = (double)(x - TrackLeft) / span;
            if (ratio < 0) ratio = 0;
            if (ratio > 1) ratio = 1;
            return minimum + (int)Math.Round(ratio * (maximum - minimum));
        }

        /// <summary>
        /// 非滑块处按下拖动时的目标值: 以按下时的值为基准, 按鼠标水平位移等比例换算。
        /// 不做绝对跳值 (光标位置不代表值), 且始终以起点为基准换算, 夹到端点后往回拖不滞后。
        /// </summary>
        internal static int RelativeDragTarget(int startValue, int deltaX, int spanX,
            int minValue, int maxValue)
        {
            if (spanX <= 0 || maxValue <= minValue)
                return Math.Max(minValue, Math.Min(maxValue, startValue));
            double target = startValue + deltaX * (double)(maxValue - minValue) / spanX;
            int v = (int)Math.Round(target);
            if (v < minValue) v = minValue;
            if (v > maxValue) v = maxValue;
            return v;
        }

        void SetValue(int v, bool fromUser)
        {
            if (v < minimum) v = minimum;
            if (v > maximum) v = maximum;
            if (v == value) return;
            value = v;
            Invalidate();
            var h = ValueChanged;
            if (h != null) h(this, EventArgs.Empty);
            if (fromUser)
            {
                var s = Scroll;
                if (s != null) s(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var bg = new SolidBrush(BackColor))
                g.FillRectangle(bg, ClientRectangle);

            int cy = Height / 2;
            const int trackH = 6;
            int r = ThumbRadius;

            var trackRect = new Rectangle(TrackLeft, cy - trackH / 2,
                Math.Max(1, TrackRight - TrackLeft + 1), trackH);
            Color backColor = Enabled ? TrackBack : DisabledTrack;
            Color fillColor = Enabled ? (hoverThumb || dragging ? AccentHot : Accent) : DisabledFill;
            // 键盘焦点提示: 只加深已滑过段与滑块外圈, 不画任何矩形框
            // (以前这里画一圈浅蓝圆角边框, 鼠标点一下就留一个蓝框, 很扎眼)
            if (Focused && Enabled) fillColor = AccentHot;

            using (var path = UiDraw.RoundRect(trackRect, trackH / 2))
            using (var b = new SolidBrush(backColor))
                g.FillPath(b, path);

            int cx = ValueToX(value);
            if (cx > TrackLeft)
            {
                // 已滑过的左段填蓝: 用整段圆角矩形再裁掉右端 (右端本来也被滑块盖住)
                var fillRect = new Rectangle(TrackLeft, trackRect.Y, cx - TrackLeft, trackH);
                using (var path = UiDraw.RoundRect(fillRect, trackH / 2))
                using (var b = new SolidBrush(fillColor))
                    g.FillPath(b, path);
            }

            // 滑块: 白底 + 蓝边 (蓝边 2px, 视觉上和左段蓝色连成一体)
            var thumb = new Rectangle(cx - r, cy - r, r * 2, r * 2);
            using (var b = new SolidBrush(Enabled ? Color.White : Color.FromArgb(244, 245, 247)))
                g.FillEllipse(b, thumb);
            using (var pen = new Pen(fillColor, 2f))
                g.DrawEllipse(pen, thumb);

            // 键盘焦点提示靠上面的 fillColor 加深, 不额外画框
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled) return;
            // 鼠标点击一律不抢焦点: 滑条聚焦只会换来一圈蓝框, 而拖动/点击本来就不需要焦点
            // (键盘仍可 Tab 进入, 方向键照常可用)。
            mouseFocus = true;
            int cx = ValueToX(value);
            var thumb = new Rectangle(cx - ThumbRadius, Height / 2 - ThumbRadius, ThumbRadius * 2, ThumbRadius * 2);
            if (thumb.Contains(e.Location))
            {
                dragging = true;
                relativeDrag = false;
                dragMoved = false;
            }
            else
            {
                // 鼠标不在滑块上 (轨道/空白处): 不立刻跳值也不立刻步进。
                // 按住拖动 = 相对移动 (见 OnMouseMove); 没拖动就松开 = 单击走一格 (见 OnMouseUp)。
                dragging = true;
                relativeDrag = true;
                dragStartX = e.X;
                dragStartValue = value;
                dragMoved = false;
            }
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Enabled) return;

            if (dragging)
            {
                if ((e.Button & MouseButtons.Left) == 0)
                {
                    dragging = false;
                    relativeDrag = false;
                    Capture = false;
                }
                else if (relativeDrag)
                {
                    int dx = e.X - dragStartX;
                    if (!dragMoved && Math.Abs(dx) < RelativeDragSlop) return;
                    dragMoved = true;
                    SetValue(RelativeDragTarget(dragStartValue, dx, TrackRight - TrackLeft,
                        minimum, maximum), true);
                    return;
                }
                else
                {
                    SetValue(XToValue(e.X), true);
                    return;
                }
            }

            int cx = ValueToX(value);
            bool hot = Math.Abs(e.X - cx) <= ThumbRadius + 1;
            if (hot != hoverThumb)
            {
                hoverThumb = hot;
                Cursor = hot ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            // 非滑块处按下且没拖动 = 单击轨道: 与 TrackBar 一样按 LargeChange 走一格。
            // 放在 base.OnMouseUp 之前: 订阅 MouseUp 的调用方 (卡片写回模型) 才能读到新值。
            bool clickStep = relativeDrag && !dragMoved && Enabled;
            dragging = false;
            relativeDrag = false;
            if (clickStep)
            {
                int cx = ValueToX(value);
                int step = dragStartX > cx ? largeChange : -largeChange;
                SetValue(value + step, true);
            }
            base.OnMouseUp(e);
            Capture = false;
            if (mouseFocus)
            {
                // 这一轮点击结束, 复位标志: 之后再 Tab 进来才不会被误判成鼠标焦点
                try { BeginInvoke((Action)(() => mouseFocus = false)); }
                catch { mouseFocus = false; }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!hoverThumb) return;
            hoverThumb = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.PageUp:
                case Keys.PageDown:
                case Keys.Home:
                case Keys.End:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            switch (e.KeyCode)
            {
                case Keys.Left:
                case Keys.Down: SetValue(value - smallChange, true); e.Handled = true; break;
                case Keys.Right:
                case Keys.Up: SetValue(value + smallChange, true); e.Handled = true; break;
                case Keys.PageDown: SetValue(value - largeChange, true); e.Handled = true; break;
                case Keys.PageUp: SetValue(value + largeChange, true); e.Handled = true; break;
                case Keys.Home: SetValue(minimum, true); e.Handled = true; break;
                case Keys.End: SetValue(maximum, true); e.Handled = true; break;
            }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }
    }
}
