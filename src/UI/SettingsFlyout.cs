using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace StereoSplitter
{
    /// <summary>
    /// "更多"弹层 (用户指定): 标题栏的三条横线图标点开一个类似下拉框的弹窗。
    /// <para><b>第二版</b> (用户指定"改成菜单列表那样, 鼠标悬停再显示说明"): 不再摆分组卡片,
    /// 改为纯菜单行 —— 图标 + 标题 + 右侧当前值, 说明文字全部挪进悬停 ToolTip。
    /// 行的可用性 / 取值实时镜像主界面借来的那几个控件; 点击行就是去驱动原控件
    /// (勾选翻转 / 缓冲档位子菜单 / 校准按钮 PerformClick), 所以原有事件绑定、
    /// ini 落盘、引擎调用路径<b>零改动</b> —— "点菜单行"和"以前在设置页点一下"等价。</para>
    ///
    /// <para><b>控件是"借"来的, 不是新建的</b>: 主界面持有那几个控件实例, 打开弹层时搬进来
    /// 隐藏托管 (Visible=false, 只是状态载体), 关闭时搬回去并把快照刷成最新值 —— 用户在菜单里
    /// 改过的选择<b>保留</b>而不是还原 (弹层本来就是"改动立即生效"的语义, 快照只用来兜
    /// 换父容器句柄重建时的状态丢失)。</para>
    /// </summary>
    sealed class SettingsFlyout : ToolStripDropDown
    {
        /// <summary>
        /// 「配置」行的宿主回调 (MainForm 实现)。所有动作都在主窗体里做 —— 配置快照、
        /// 即时生效、删除确认都属主窗体的职责, 弹层只负责把用户点击递过去。
        /// </summary>
        internal sealed class ConfigCallbacks
        {
            public Func<string> CurrentName;                 // 当前生效配置名 (null = 未加载)
            public Func<string> CurrentId;                   // 当前生效配置 id (蓝条标记用)
            public Func<bool> CanEdit;                       // 停止态才可加载/删除
            public Func<IList<Infrastructure.SpecProfileEntry>> Entries;  // 已存配置列表
            public Action<string> Load;                       // 加载 (id)
            public Action Save;                               // 保存当前配置 (弹名称框)
            public Action<string> Delete;                     // 删除 (id, 含确认)
            public Action<string> Overwrite;                  // 批188: 右键把当前设置覆盖保存到 (id, 含确认)
        }

        /// <summary>「低音分频」行的宿主回调 (MainForm 实现)。支持运行态热更新。</summary>
        internal sealed class CrossoverCallbacks
        {
            public Func<CrossoverSettings> Current;          // 当前分频配置
            public Func<bool> CanEdit;                       // 仅启动/停止过渡态置灰
            public Action<CrossoverSettings> Apply;          // 应用并热更新/落盘
        }

        /// <summary>借来的一个控件 + 它的状态快照 (跟随用户改动刷新, 见 ReturnControls)。</summary>
        sealed class Borrowed
        {
            public Control C;
            public bool IsCheck;
            public int ComboIndex = int.MinValue;
            public bool Checked;

            /// <summary>把控件当前值记进快照 (用户改完之后调用, 让"归还时校正"变成保留最新值)。</summary>
            public void Refresh()
            {
                if (C is RoundedCombo) { ComboIndex = ((RoundedCombo)C).SelectedIndex; return; }
                if (C is ComboBox) { ComboIndex = ((ComboBox)C).SelectedIndex; return; }
                CheckBox chk = C as CheckBox;
                if (chk != null) { Checked = chk.Checked; IsCheck = true; }
            }
        }

        readonly List<Borrowed> borrowed = new List<Borrowed>();
        bool returned;

        readonly Font rowFont = new Font("Microsoft YaHei UI", 9F);
        readonly RoundedToolTip tips = new RoundedToolTip { ShowAlways = true, InitialDelay = 350, ReshowDelay = 120 };

        /// <summary>借来的缓冲档位下拉: 菜单行只镜像它的值与可用性, 自己的弹窗不再用 (隐藏托管)。</summary>
        RoundedCombo cmbBuf;
        readonly ConfigCallbacks config;
        readonly CrossoverCallbacks crossover;
        ProfileMenu profileMenu;
        SpecMenu specMenu;
        CrossoverMenu crossoverMenu;
        MenuRow configRow;
        MenuRow crossoverRow;
        /// <summary>子菜单刚被"点在父弹层上"收起的时刻 (NowMs 基准); 0 = 没有。
        /// 400ms 内的行点击视为同一次点击, 不再重开子菜单。</summary>
        long submenuTogglePendingMs;

        // —— 布局常量 = 96 设计像素 (面板按 96 摆好后整体乘一次缩放系数) ——
        // 宽度按用户要求收窄过 (原 300 → 268 → 264 → 外框 258 设计px); 行水平内缩 PadX, 悬停垫不贴边框 ——
        // 观感对齐下拉弹层 (描边环 + 内缩留白), 边框本身与下拉同 renderer 同色同半径。
        // 批107: 收 8 设计px, 配合 MainForm 弹出锚点右缘左移同样的 8px (左缘不动),
        // 免得浮层右上角压在主窗口那条同色 1px 分隔线上, 圆角看着像折角。
        // 批108: 内容面板留白 2 → 4 设计px, 内容尺寸等量缩小; 留白 2px 时白色面板会
        // 盖住圆角弧线内侧 (弧线在 y=2 处已内缩到 x=w-4), 放大看是弧线中间断了一截白缝。
        // 批117: 四边留白统一 —— 原来左右 = PadX(7)+host(4) = 11 设计px、上下 = PadY(4)+host(4)
        // = 8 设计px, 不对称; PadX 收到 4 后四边都是 8, 宽度跟着再收 6 (256 → 250)。
        // 批136: 整体再缩小 —— 宽 250 → 224、行高 34 → 28 设计px (125% 下 322×232 → 290×195
        // 物理px)。字体是 pt 不随布局缩放, 图标仍按 Dpi 系数画 (MenuRow.DesignRowH 同步 28),
        // 所以行距/外框收紧而字与图标的物理尺寸不变。
        // 批137: 四边留白再减半 —— 原 PadX/PadY(4)+host(4)=8 设计px, 现在 PadX/PadY 归 0,
        // 只留 host 的 4px (125% 下 10px → 5px)。host 留白不能动: 2px 时白面板会盖住圆角弧线
        // 造成白缝 (批108 实测)。内容宽同步 224 → 216, 外框 232 → 224 设计px。
        // 批137b: 用户再要求「弹窗宽度缩小一点」—— 内容 216 → 200, 外框 224 → 208 设计px
        // (125% 下 280 → 260 物理px); 行内图标/文字/开关的偏移已按新行宽调过, 内容不裁切。
        const int DesignW = 200;
        const int PadX = 0;
        const int RowH = 28;
        const int PadY = 0;
        static readonly int DesignH = PadY + 7 * RowH + PadY;

        /// <summary>弹层收起 (点外面/Esc/程序收起) 的时刻 (NowMs 基准)。MainForm 用它做
        /// "刚收起的那次点击别再打开" 的闸 —— 与 RoundedCombo 的 AutoCloseGuardMs 同一套竞态。</summary>
        internal long LastAutoCloseMs { get; private set; }

        /// <summary>承载菜单行的面板 (探针用来检查边界/重叠)。</summary>
        internal Control Content { get { return content; } }
        readonly Panel content;

        /// <summary>
        /// 统一收起: 子菜单 → 气泡 → 父弹层。供 MainForm.Deactivate / 「点外部」消息过滤器调用。
        /// <para>顺序不能反 —— 子菜单 Closed 里恢复 AutoClose 并 Hide 条目说明气泡; 父层 Closed
        /// 会再关一次子菜单并归还借来的控件。</para>
        /// </summary>
        internal void Dismiss()
        {
            if (IsDisposed) return;
            if (profileMenu != null && !profileMenu.IsDisposed) { try { profileMenu.Close(); } catch { } }
            if (specMenu != null && !specMenu.IsDisposed) { try { specMenu.Close(); } catch { } }
            if (crossoverMenu != null && !crossoverMenu.IsDisposed) { try { crossoverMenu.Close(); } catch { } }
            if (!AutoClose) AutoClose = true;
            if (Visible) Close();
        }

        /// <summary>
        /// 批186/192: 弹模态框(命名/删除确认/失败提示)时**浮层留在原位可见** (用户批192
        /// 要求), 由弹框自己 TopMost 盖住浮层; 这里不改位置/Z 序/可见性。
        /// **不 Close** —— 控件归属、当前值、借来的主窗体控件都保持原样, 用户选完子菜单项后浮层还在。
        /// </summary>
        bool modalHidden;

        // 批191/192: 给**可见的** ToolStripDropDown 赋屏幕外负坐标会被 WinForms 钳到 (0,0)
        // ("浮窗飘到左上角"); 把它移出屏幕或压到 Z 序底层, 用户又看到"浮窗直接隐藏了"。
        // 正解是**浮层一动不动** (原位可见, 借来的控件也不归还), 让配置弹框自己 TopMost
        // 盖在浮层上 —— 见 SpecConfirmDialog / SpecNameDialog / ShowConfigMessageBox。
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint uFlags);
        const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010;
        const uint RaiseFlags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
        static readonly IntPtr HwndTopmost = new IntPtr(-1);

        /// <summary>批193: 子菜单必须压在父浮层之上。TopMost 配置弹框关闭时 Windows 会
        /// 重排顶层窗口 Z 序, 实测偶发把父浮层抬到子菜单前面 (子菜单左缘被盖住)。
        /// 子菜单直接置为 TOPMOST —— 父浮层无论被谁抬起来都压不到它上面; 配置弹框自己
        /// 也是 TopMost 且后创建, 仍盖在子菜单上。只动 Z 序, 不改位置与可见性。</summary>
        internal static void RaiseMenu(ToolStripDropDown menu)
        {
            if (menu == null || menu.IsDisposed || !menu.Visible || !menu.IsHandleCreated) return;
            try { SetWindowPos(menu.Handle, HwndTopmost, 0, 0, 0, 0, RaiseFlags); } catch { }
        }
        void RaiseChildMenus()
        {
            RaiseMenu(profileMenu);
            RaiseMenu(specMenu);
            RaiseMenu(crossoverMenu);
        }

        internal void SuspendForModal()
        {
            if (IsDisposed || modalHidden) return;
            modalHidden = true;
        }
        internal void RestoreFromModal()
        {
            if (!modalHidden || IsDisposed) return;
            modalHidden = false;
            RaiseChildMenus();
        }

        /// <summary>屏幕点是否落在本弹层 / 任一子菜单 (含条目说明气泡) 内 —— 「点外部」判定。</summary>
        internal bool ContainsScreenPoint(Point p)
        {
            if (IsDisposed || !Visible) return false;
            if (Bounds.Contains(p)) return true;
            if (profileMenu != null && profileMenu.ContainsScreenPoint(p)) return true;
            if (specMenu != null && specMenu.ContainsScreenPoint(p)) return true;
            if (crossoverMenu != null && crossoverMenu.ContainsScreenPoint(p)) return true;
            return false;
        }

        /// <param name="controls">顺序与 <see cref="MainForm.SettingsControls"/> 严格一致:
        /// 0 缓冲档位标签 (不再使用) / 1 缓冲档位下拉 / 2 自动时钟校正 / 3 捕获消音
        /// / 4 关闭进托盘 / 5 延迟校准。</param>
        /// <param name="configCallbacks">「配置」行回调; null = 探针里单独构造弹层时的空壳。</param>
        /// <param name="crossoverCallbacks">「低音分频」行回调; null = 探针里单独构造弹层时的空壳。</param>
        public SettingsFlyout(Control[] controls, ConfigCallbacks configCallbacks = null,
            CrossoverCallbacks crossoverCallbacks = null)
        {
            config = configCallbacks;
            crossover = crossoverCallbacks;
            AutoSize = false;
            AutoClose = true;
            DropShadowEnabled = false;       // 与 ComboPopup 同: 系统投影跟方角窗口对不上, 一并去掉
            BackColor = Color.White;
            GripStyle = ToolStripGripStyle.Hidden;
            Padding = Padding.Empty;         // Padding 非 0 会缩 ToolStrip 的绘制 clip, 边框铺不全 (实测教训)
            Renderer = new ComboPopup.PopupRenderer();

            // 白底面板四周留 4 设计px (批108): 留 2px 时面板会盖住圆角弧线内侧,
            // 弧线中段被刷成白色, 放大看就是一道缝。面板不透明, 内容区保持纯白。
            content = new Panel { Size = new Size(DesignW, DesignH), BackColor = Color.White };
            BuildUi(controls);

            // DPI: 面板按 96 设计像素摆好, 这里整体乘一次缩放系数 (字体是 pt 单位, 不用缩;
            // MenuRow 自己按 Height/RowH 推缩放系数画图标)
            if (Dpi.Factor != 1f) content.Scale(new SizeF(Dpi.Factor, Dpi.Factor));
            int m = Dpi.S(4);                // host 四边各让 4px (批108): 2px 只够直边, 圆角弧线内缩会露在面板底下被刷白
            var host = new ToolStripControlHost(content)
            {
                Margin = new Padding(m),
                Padding = Padding.Empty,
                AutoSize = false,
                Size = content.Size
            };
            Items.Add(host);
            Size = new Size(content.Width + m * 2, content.Height + m * 2);

            Closed += (s, e) =>
            {
                LastAutoCloseMs = NowMs();
                if (profileMenu != null) { try { profileMenu.Close(); } catch { } }
                if (specMenu != null) { try { specMenu.Close(); } catch { } }
                if (crossoverMenu != null) { try { crossoverMenu.Close(); } catch { } }
                if (!AutoClose) AutoClose = true;    // 收起时必回常态, 下一次打开才是干净状态
            };
        }

        void BuildUi(Control[] c)
        {
            cmbBuf = c != null && c.Length > 1 ? c[1] as RoundedCombo : null;
            Control chkDrift = c != null && c.Length > 2 ? c[2] : null;   // 自动时钟校正
            Control chkMuteCap = c != null && c.Length > 3 ? c[3] : null; // 锁定捕获端静音
            Control chkTray = c != null && c.Length > 4 ? c[4] : null;    // 关闭进托盘
            Control btnCalib = c != null && c.Length > 5 ? c[5] : null;   // 延迟校准

            // 批168: 「配置」放最上面 (用户指定: 缓冲档位上方), 行序必须与探针断言一致。
            configRow = NewRow(MenuRow.IconKind.Config, "配置",
                () => config != null && config.CurrentName != null ? config.CurrentName() : "",
                null, true, null,
                "保存当前输出卡片 / 捕获设备 / 音量 / 增益 / 延迟等设置; 停止分流后可加载/删除/右键覆盖保存已存配置。",
                () => OpenSpecMenu(configRow));
            RefreshConfigEnabled();
            MenuRow rowBuf = null;
            rowBuf = NewRow(MenuRow.IconKind.Mixer, "缓冲档位",
                () => cmbBuf != null ? ProfileShort(cmbBuf.SelectedIndex) : "",
                null, true, cmbBuf,
                "越低延迟越小, 但对设备抖动越敏感; 运行中不可改, 需先停止分流。",
                () => OpenProfileMenu(rowBuf));
            crossoverRow = NewRow(MenuRow.IconKind.Crossover, "低音分频",
                () =>
                {
                    CrossoverSettings xo = crossover != null && crossover.Current != null
                        ? crossover.Current() : CrossoverSettings.Default;
                    return xo.ShortText();
                },
                null, true, null,
                "2.1 / 5.1 绑定低音(LFE)声道时自动启用 4 阶 Linkwitz-Riley 分频：低音箱滤除中高频并可选 40Hz 保护与 180° 反相，主声道可选高通与低音同相衔接；运行中可实时切换。",
                () => OpenCrossoverMenu(crossoverRow));
            RefreshCrossoverEnabled();
            NewRow(MenuRow.IconKind.Clock, "自动时钟校正",
                null, () => IsChecked(chkDrift), false, chkDrift,
                "微调每路的重采样比例抵消晶振差异: 防止长时间播放后延迟漂移、或水位耗尽断音。",
                () => FlipCheck(chkDrift));
            NewRow(MenuRow.IconKind.MicSlash, "锁定捕获端静音",
                null, () => IsChecked(chkMuteCap), false, chkMuteCap,
                "开启后被外部取消静音会自动恢复, 避免声音从原设备漏出。",
                () => FlipCheck(chkMuteCap));
            NewRow(MenuRow.IconKind.Tray, "关闭时收进托盘",
                null, () => IsChecked(chkTray), false, chkTray,
                "开启后点关闭只隐藏窗口、分流继续; 双击托盘图标恢复。",
                () => FlipCheck(chkTray));
            NewRow(MenuRow.IconKind.Stopwatch, "延迟校准",
                null, null, false, btnCalib,
                "用麦克风实测各路声音到达耳朵的时间差并自动补齐, 适合有线 + 无线混用对不齐; 需要一支可用麦克风。",
                () => RaiseClick(btnCalib));  // 原按钮 Click → OpenLatencyCalibration (运行中可点, 启动中行已被镜像置灰)
        }

        /// <summary>「配置」行镜像停止态: 运行中/启动中置灰 (与缓冲档位同规则, 防止撞上正在跑的引擎)。
        /// 状态切换 (SetAppState) 时主窗体调一次; 保存项在子菜单里始终可点, 只有加载/删除受此闸。</summary>
        public void RefreshConfigEnabled()
        {
            if (configRow == null || configRow.IsDisposed) return;
            configRow.Enabled = config != null && config.CanEdit != null && config.CanEdit();
            configRow.Invalidate();
        }

        /// <summary>配置列表变了 (保存/删除/加载) → 重绘右侧值。</summary>
        public void RefreshConfigValue()
        {
            if (configRow != null && !configRow.IsDisposed) configRow.Invalidate();
        }

        /// <summary>「低音分频」行可用性刷新: 运行中可热切, 仅启动/停止过渡态置灰。</summary>
        public void RefreshCrossoverEnabled()
        {
            if (crossoverRow == null || crossoverRow.IsDisposed) return;
            crossoverRow.Enabled = crossover != null && crossover.CanEdit != null && crossover.CanEdit();
            crossoverRow.Invalidate();
        }

        /// <summary>低音分频参数变了 → 重绘右侧值。</summary>
        public void RefreshCrossoverValue()
        {
            if (crossoverRow != null && !crossoverRow.IsDisposed) crossoverRow.Invalidate();
        }

        /// <summary>造一行菜单: 借来的控件隐藏托管进面板 (只当状态载体), 行的可用性镜像它。</summary>
        MenuRow NewRow(MenuRow.IconKind icon, string title, Func<string> value, Func<bool> toggle,
            bool arrow, Control src, string tip, Action activate)
        {
            // 行 y 位置: 只数已经摆了的菜单行 (借来的隐藏控件也占 Controls 序号, 不能拿来当 y)
            int rowIdx = 0;
            foreach (Control cc in content.Controls) if (cc is MenuRow) rowIdx++;

            var row = new MenuRow(icon, title, value, toggle, arrow)
            {
                Bounds = new Rectangle(PadX, PadY + rowIdx * RowH, DesignW - PadX * 2, RowH),
                Font = rowFont
            };

            if (activate != null) row.Click += (s, e) => { if (row.Enabled) activate(); };
            tips.SetToolTip(row, tip);
            if (src != null)
            {
                Park(src);
                row.Enabled = src.Enabled;                 // 镜像: 运行中档位置灰等规则全由 ApplyUiLock 决定
                src.EnabledChanged += (s, e) => { row.Enabled = src.Enabled; };
            }
            content.Controls.Add(row);
            return row;
        }

        /// <summary>把借来的控件搬进弹层隐藏托管, 记下初始快照。</summary>
        void Park(Control control)
        {
            var b = new Borrowed { C = control };
            b.Refresh();
            if (control.Parent != null) control.Parent.Controls.Remove(control);
            control.Location = new Point(0, 0);
            control.Visible = false;                     // 状态载体, 不再直接显示
            content.Controls.Add(control);
            borrowed.Add(b);
        }

        void FlipCheck(Control chk)
        {
            CheckBox cb = chk as CheckBox;
            if (cb == null) return;
            cb.Checked = !cb.Checked;                    // CheckedChanged → 原有落盘/引擎路径
            NoteValue(cb);
            foreach (Control cc in content.Controls) if (cc is MenuRow) cc.Invalidate();
        }

        /// <summary>用户在菜单里改了值 → 快照跟着刷成最新 (归还时按"保留"语义校正)。</summary>
        void NoteValue(Control c)
        {
            foreach (Borrowed b in borrowed) if (b.C == c) b.Refresh();
        }

        /// <summary>点"缓冲档位"行: 弹档位子菜单 (白底圆角, 当前档左侧蓝条)。
        /// <para>第二次点同一行 = "只收子菜单, 父弹层留着" (用户指定): 子菜单的非点选收起
        /// (鼠标按下点在外面) 会先于本次 Click 到达 —— 若点落在本弹层上, 记一个短闸,
        /// 让紧跟的这次行点击不重开; 若点落在弹层外面, 父层才跟着一起收。</para></summary>
        void OpenProfileMenu(MenuRow row)
        {
            if (cmbBuf == null || cmbBuf.Items.Count == 0) return;

            // 400ms 内刚被"点在父弹层上"收起过: 这一下点击就是收起子菜单的那一下, 别重开
            if (submenuTogglePendingMs > 0 && NowMs() - submenuTogglePendingMs < 400)
            {
                submenuTogglePendingMs = 0;
                return;
            }
            submenuTogglePendingMs = 0;

            // 子菜单是另一个顶层窗口, 鼠标会离开本弹层 —— 挂起 AutoClose, 关掉后恢复
            if (profileMenu != null) { try { profileMenu.Dispose(); } catch { } profileMenu = null; }
            if (specMenu != null) { try { specMenu.Dispose(); } catch { } specMenu = null; }
            if (crossoverMenu != null) { try { crossoverMenu.Dispose(); } catch { } crossoverMenu = null; }
            ProfileMenu menu = new ProfileMenu(cmbBuf, rowFont, idx =>
            {
                cmbBuf.SelectedIndex = idx;              // SelectedIndexChanged → 原有落盘/引擎路径
                NoteValue(cmbBuf);
                row.Invalidate();
            });
            profileMenu = menu;
            AutoClose = false;
            // 批194: 子菜单期间禁掉父浮层的悬停气泡。原生 tooltips_class32 窗口不带
            // WS_EX_TRANSPARENT, 会盖在子菜单上把鼠标点击接走 (实测点档位行选中失败、
            // 子菜单反被 AutoClose 关掉)。关子菜单时恢复。
            tips.Active = false;
            menu.Closed += (s, e) =>
            {
                AutoClose = true;
                tips.Active = true;
                // 批186: 点选项关闭自己时鼠标落在**子菜单内**(子菜单锚在父浮层右侧, 不在父层 bounds
                // 里), 不能把父层一起关 —— 用户要求选完只收子菜单、浮层留着继续操作。
                if (menu.IsPicking || e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) return;
                // 非点选收起: 看这次鼠标落点 —— 在本弹层上 → 只收子菜单 (父层留着,
                // 紧跟的行点击由上面的短闸拦住不再重开); 在弹层外面 → 父层一起收。
                Point mp = Control.MousePosition;
                if (Bounds.Contains(mp)) { submenuTogglePendingMs = NowMs(); return; }
                if (Visible) Close();
            };

            // 批193: 子菜单锚在**父浮层右缘之外** (级联菜单观感), 不再压在父层上 ——
            // 两个 ToolStripDropDown 都是 TOPMOST, 弹框关闭时 Windows 重排顶层窗口,
            // 谁在上面是偶发的; 物理上不重叠就彻底不会被父层盖住左缘。
            // 批194: 上缘与触发行上缘对齐 (用户指定), 不再比设置项低 30 设计px。
            Point anchor = row.PointToScreen(Point.Empty);
            anchor.X = Right + Dpi.S(4);
            Rectangle wa = Screen.FromControl(row).WorkingArea;
            if (anchor.X + menu.Width > wa.Right) anchor.X = wa.Right - menu.Width;
            if (anchor.Y + menu.Height > wa.Bottom) anchor.Y = Math.Max(wa.Top, wa.Bottom - menu.Height);
            menu.Show(anchor);
            RaiseMenu(menu);   // 批193: 顶起子菜单, 防止被父浮层盖住
        }

        /// <summary>点「配置」行: 弹配置子菜单 (与缓冲档位子菜单同一套白底圆角/蓝条/灰垫,
        /// 每条配置右侧一个无框 × 删除, 底部固定「保存当前配置」)。
        /// <para>运行中行已置灰, Click 不会进来; 这里再兜一道 CanEdit。</para></summary>
        void OpenSpecMenu(MenuRow row)
        {
            if (config == null || config.Entries == null) return;
            if (config.CanEdit != null && !config.CanEdit()) return;

            if (submenuTogglePendingMs > 0 && NowMs() - submenuTogglePendingMs < 400)
            {
                submenuTogglePendingMs = 0;
                return;
            }
            submenuTogglePendingMs = 0;

            if (specMenu != null) { try { specMenu.Dispose(); } catch { } specMenu = null; }
            if (profileMenu != null) { try { profileMenu.Dispose(); } catch { } profileMenu = null; }
            if (crossoverMenu != null) { try { crossoverMenu.Dispose(); } catch { } crossoverMenu = null; }

            // 批186: 点选项只收**子菜单**, 父浮层留着 (用户要求连续操作)。子菜单的 Click 先
            // Close() 自己 → Closed 的 CloseReason=ItemClicked → 下面的分支直接 return, 不碰父层。
            // 三个动作若弹模态框(命名/删除确认/失败提示), 由 MainForm 在弹框处临时把浮层移出
            // 屏幕 (SuspendForModal/RestoreFromModal) 防遮挡, 不再靠"关父层"让路。
            var menu = new SpecMenu(config.Entries(), config.CurrentId != null ? config.CurrentId() : null,
                rowFont, id => { if (config.Load != null) config.Load(id); },
                id => { if (config.Delete != null) config.Delete(id); },
                () => { if (config.Save != null) config.Save(); },
                id => { if (config.Overwrite != null) config.Overwrite(id); });
            specMenu = menu;
            AutoClose = false;
            tips.Active = false;   // 批194: 同上, 配置子菜单期间不让父浮层气泡抢鼠标
            menu.Closed += (s, e) =>
            {
                AutoClose = true;
                tips.Active = true;
                RefreshConfigValue();
                // 批186: 同上 —— 点选项(在子菜单内)只收子菜单, 父浮层留着
                if (menu.IsPicking || e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) return;
                Point mp = Control.MousePosition;
                if (Bounds.Contains(mp)) { submenuTogglePendingMs = NowMs(); return; }
                if (Visible) Close();
            };

            Point anchor = row.PointToScreen(Point.Empty);   // 批194: 上缘与设置行对齐
            anchor.X = Right + Dpi.S(4);   // 批193: 贴父浮层右缘外侧, 不重叠
            Rectangle wa = Screen.FromControl(row).WorkingArea;
            if (anchor.X + menu.Width > wa.Right) anchor.X = wa.Right - menu.Width;
            if (anchor.Y + menu.Height > wa.Bottom) anchor.Y = Math.Max(wa.Top, wa.Bottom - menu.Height);
            menu.Show(anchor);
            RaiseMenu(menu);   // 批193: 同上
        }

        /// <summary>点「低音分频」行: 弹分频子菜单 (白底圆角/蓝条/灰垫/悬停说明, 运行中可实时热切)。</summary>
        void OpenCrossoverMenu(MenuRow row)
        {
            if (crossover == null || crossover.Current == null) return;
            if (crossover.CanEdit != null && !crossover.CanEdit()) return;

            if (submenuTogglePendingMs > 0 && NowMs() - submenuTogglePendingMs < 400)
            {
                submenuTogglePendingMs = 0;
                return;
            }
            submenuTogglePendingMs = 0;

            if (crossoverMenu != null) { try { crossoverMenu.Dispose(); } catch { } crossoverMenu = null; }
            if (profileMenu != null) { try { profileMenu.Dispose(); } catch { } profileMenu = null; }
            if (specMenu != null) { try { specMenu.Dispose(); } catch { } specMenu = null; }

            var menu = new CrossoverMenu(() => crossover.Current(), rowFont, next =>
            {
                if (crossover.Apply != null) crossover.Apply(next);
                row.Invalidate();
            });
            crossoverMenu = menu;
            AutoClose = false;
            tips.Active = false;
            menu.Closed += (s, e) =>
            {
                if (IsDisposed) return;
                AutoClose = true;
                tips.Active = true;
                RefreshCrossoverValue();
                if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) return;
                Point mp = Control.MousePosition;
                if (Bounds.Contains(mp)) { submenuTogglePendingMs = NowMs(); return; }
                if (Visible) Close();
            };

            Point anchor = row.PointToScreen(Point.Empty);
            anchor.X = Right + Dpi.S(4);
            Rectangle wa = Screen.FromControl(row).WorkingArea;
            if (anchor.X + menu.Width > wa.Right) anchor.X = wa.Right - menu.Width;
            if (anchor.Y + menu.Height > wa.Bottom) anchor.Y = Math.Max(wa.Top, wa.Bottom - menu.Height);
            menu.Show(anchor);
            RaiseMenu(menu);
        }

        /// <summary>缓冲档位的短名 ("标准"…"极限"), 与 MainForm.LatencyProfileShort 同表。</summary>
        static string ProfileShort(int i)
        {
            string[] names = { "标准", "低", "极低", "超低", "极限" };
            if (i < 0 || i >= names.Length) i = 0;
            return names[i];
        }

        static bool IsChecked(Control chk)
        {
            CheckBox cb = chk as CheckBox;
            return cb != null && cb.Checked;
        }

        /// <summary>触发原控件的 Click (校准按钮是 Control 引用, PerformClick 在 Button 上)。
        /// OnClick 里没有 Enabled 检查 —— 启动中行已被镜像置灰, 这里再拦一道兜底。</summary>
        static void RaiseClick(Control c)
        {
            if (c == null || !c.Enabled || c.IsDisposed) return;
            typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(c, new object[] { EventArgs.Empty });
        }

        // ================= 归还 (与原 SettingsForm 同一套语义, 快照=最新值) =================

        /// <summary>
        /// 把借来的控件原样还给主界面并校正状态。幂等; **必须在 Dispose 之前完成**,
        /// 否则这些控件会跟着弹层一起销毁, 主界面再引用就是访问已释放对象。
        /// <para>快照在用户每次改动后都会刷新 (NoteValue), 所以"校正"只兜换父容器
        /// 句柄重建时的状态丢失, 不会把用户的选择退回去。</para>
        /// </summary>
        public void ReturnControls()
        {
            if (returned) return;
            returned = true;

            foreach (Borrowed b in borrowed)
            {
                Control c = b.C;
                if (c == null || c.IsDisposed) continue;
                if (c.Parent != null) c.Parent.Controls.Remove(c);

                if (b.ComboIndex != int.MinValue && ComboIndexOf(c) != b.ComboIndex)
                    SetComboIndex(c, b.ComboIndex);
                CheckBox chk = c as CheckBox;
                if (chk != null && b.IsCheck && chk.Checked != b.Checked) chk.Checked = b.Checked;
            }
            borrowed.Clear();
        }

        static int ComboIndexOf(Control c)
        {
            if (c is RoundedCombo) return ((RoundedCombo)c).SelectedIndex;
            if (c is ComboBox) return ((ComboBox)c).SelectedIndex;
            return int.MinValue;
        }

        static void SetComboIndex(Control c, int index)
        {
            if (c is RoundedCombo) { ((RoundedCombo)c).SelectedIndex = index; return; }
            if (c is ComboBox) { ((ComboBox)c).SelectedIndex = index; }
        }

        // ================= 弹层窗口形状 (与 ComboPopup 同一套) =================

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FlyoutChrome.Apply(this);
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            FlyoutChrome.Apply(this);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            FlyoutChrome.RoundRegion(this);
        }

        internal static long NowMs()
        {
            return (long)(System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0
                / System.Diagnostics.Stopwatch.Frequency);
        }

        protected override void Dispose(bool disposing)
        {
            // 兜底: 即使调用方没来得及归还, 也不能让主界面的控件跟着弹层一起销毁
            if (disposing)
            {
                ReturnControls();
                if (profileMenu != null) { try { profileMenu.Dispose(); } catch { } profileMenu = null; }
                if (specMenu != null) { try { specMenu.Dispose(); } catch { } specMenu = null; }
                if (crossoverMenu != null) { try { crossoverMenu.Dispose(); } catch { } crossoverMenu = null; }
                try { tips.Dispose(); } catch { }
            }
            base.Dispose(disposing);
            if (!disposing) return;
            try { rowFont.Dispose(); } catch { }
        }
    }

    /// <summary>顶层浮层的窗口外观: 去系统圆角 + Region 裁圆角。SettingsFlyout / ProfileMenu 共用。</summary>
    internal static class FlyoutChrome
    {
        public static void Apply(ToolStripDropDown dd)
        {
            try
            {
                int noRound = 1;                                        // DWMWCP_DONOTROUND
                DwmSetWindowAttribute(dd.Handle, DwmCornerPreference, ref noRound, sizeof(int));
                SetWindowPos(dd.Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            RoundRegion(dd);
        }

        /// <summary>把窗口裁成圆角; Region 比描边外缘外扩 1px, 圆弧的抗锯齿边不被硬裁断。</summary>
        public static void RoundRegion(ToolStripDropDown dd)
        {
            if (dd.Width <= 0 || dd.Height <= 0) return;
            const int Bleed = 1;
            using (var path = UiDraw.RoundRect(
                new Rectangle(-Bleed, -Bleed, dd.Width + Bleed * 2, dd.Height + Bleed * 2),
                RoundedCombo.PopupRadius + Bleed))
            {
                Region old = dd.Region;
                dd.Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        const int DwmCornerPreference = 33;                             // DWMWA_WINDOW_CORNER_PREFERENCE

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        const int SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004,
                  SwpNoActivate = 0x0010, SwpFrameChanged = 0x0020;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, int flags);
    }

    /// <summary>
    /// "更多"弹层里的缓冲档位子菜单: 白底圆角 + 左侧蓝条标记当前档 (用户给的直条样式)。
    /// 选项文本直接取缓冲档位下拉的 Items (只留"名字(预估xxms)"); 说明走悬浮圆角提示框,
    /// 点选后由回调写回下拉。
    /// </summary>
    internal sealed class ProfileMenu : ToolStripDropDown
    {
        // 批140: 行高 23 设计px (125% 下 29px, 约为批139 的 44px 的 2/3);
        // 水平留白仍 8 设计px 给蓝条让位, 垂直压到 2 只留居中余量 —— 行高缩了就不可能四边等量。
        const int ItemHDesign = 23, PadXDesign = 8, PadYDesign = 2;

        readonly RoundedTipForm itemTip = new RoundedTipForm();

        /// <summary>批186: 正在点选项关闭自己 —— 父浮层的 Closed 处理据此只收子菜单、保留浮层。</summary>
        internal bool IsPicking { get; private set; }

        public ProfileMenu(RoundedCombo cmb, Font font, Action<int> pick)
        {
            AutoSize = false;
            AutoClose = true;
            DropShadowEnabled = false;
            BackColor = Color.White;
            GripStyle = ToolStripGripStyle.Hidden;
            Padding = Padding.Empty;
            Renderer = new ProfileMenuRenderer();

            int cur = cmb.SelectedIndex;
            // 弹层宽度仍由最长文案决定 (短名不会把弹层撑宽); 但每一项都拉到这个宽度,
            // 这样悬停灰垫铺满整行而不是跟着各行文字长短变窄。
            int wMax = 0;
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                int tw = TextRenderer.MeasureText(cmb.ItemTextAt(i), font, Size.Empty,
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                wMax = Math.Max(wMax, tw + Dpi.S(PadXDesign) * 2);
            }
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                int idx = i;
                string text = cmb.ItemTextAt(idx);
                string desc = idx >= 0 && idx < MainForm.LatencyProfileDesc.Length
                    ? MainForm.LatencyProfileDesc[idx] : "";
                var it = new ProfileItem(text, font, desc)
                {
                    IsCurrent = idx == cur
                };
                it.AutoSize = false;
                it.Size = new Size(wMax, Dpi.S(ItemHDesign));

                it.Click += (s, e) =>
                {
                    IsPicking = true;                      // 批186: 标记"点选项", 父浮层据此保留
                    try { if (pick != null) pick(idx); }
                    finally { Close(); }
                };
                it.MouseEnter += (s, e) =>
                {
                    if (string.IsNullOrEmpty(it.Description)) return;
                    AutoClose = false;
                    itemTip.ShowTip(it.Description, Control.MousePosition);
                };
                it.MouseLeave += (s, e) =>
                {
                    itemTip.Hide();
                    AutoClose = true;
                };
                Items.Add(it);
            }
            if (Items.Count > 0)
                Size = new Size(wMax, Items.Count * Items[0].Height);
        }

        /// <summary>
        /// 档位项: 水平留白 8 设计px (蓝条在左留白内), 垂直 2; 文字起点与是否当前档无关。
        /// 不用 ToolStripMenuItem.Checked —— 那会预留系统勾选栏, 把文字整体推右。
        /// </summary>
        sealed class ProfileItem : ToolStripMenuItem
        {
            internal bool IsCurrent;
            internal readonly string Description;
            internal ProfileItem(string text, Font font, string desc) : base(text)
            {
                Font = font;
                BackColor = Color.White;
                Description = desc ?? "";
                Padding = new Padding(Dpi.S(PadXDesign), Dpi.S(PadYDesign),
                    Dpi.S(PadXDesign), Dpi.S(PadYDesign));
            }
        }

        sealed class ProfileMenuRenderer : ComboPopup.PopupRenderer
        {
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                ToolStripItem it = e.Item;
                if (it == null) return;
                Color fore = it.Enabled ? it.ForeColor : SystemColors.GrayText;
                // 不用 ContentRectangle: ToolStrip 的菜单项会把勾选栏算进去 (实测 X=-8、
                // 宽还比项宽), 文字会顶到蓝条上。按自己的均匀 Padding 摆文字, 起点与当前档无关。
                int pad = Dpi.S(PadXDesign);
                Rectangle textRect = new Rectangle(pad, 0, Math.Max(1, it.Width - pad * 2), it.Height);
                TextRenderer.DrawText(e.Graphics, it.Text ?? "", it.Font ?? e.TextFont,
                    textRect, fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }

            /// <summary>
            /// 悬停垫的四边内缩 2px。抽出给探针调用: 行宽已统一为弹层宽度,
            /// 所以灰垫宽度 = 弹层宽 - 4, 不再随各行文字长短变化。
            /// </summary>
            internal static RectangleF HoverPadRect(ToolStripItem it)
            {
                float pad = Dpi.S(2);
                return new RectangleF(pad, pad, it.Width - pad * 2, it.Height - pad * 2);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                ToolStripItem it = e.Item;
                if (it == null) return;

                // 当前档也要有鼠标悬浮阴影: 先垫灰, 再在灰底上画蓝条。
                // 蓝条完全落在左留白内部, 文字起点不动 —— 标记不计入留白宽度。
                if (it.Selected)
                {
                    RectangleF r = HoverPadRect(it);
                    float radius = Math.Min(6f * it.Height / 34f, r.Height / 2f);
                    using (var path = UiDraw.RoundRect(r, radius))
                    using (var brush = new SolidBrush(RoundedCombo.RowHover))
                        e.Graphics.FillPath(brush, path);
                }

                ProfileItem pi = it as ProfileItem;
                if (pi == null || !pi.IsCurrent) return;
                float bw = Dpi.F(3f), bh = Dpi.F(16f);
                float bx = Dpi.F(2f), by = (it.Height - bh) / 2f;
                using (var path = UiDraw.RoundRect(new RectangleF(bx, by, bw, bh), bw / 2f))
                using (var brush = new SolidBrush(Color.FromArgb(26, 116, 192)))
                    e.Graphics.FillPath(brush, path);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FlyoutChrome.Apply(this);
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            FlyoutChrome.Apply(this);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            FlyoutChrome.RoundRegion(this);
        }

        /// <summary>屏幕点是否落在子菜单或条目说明气泡内 (「点外部」统一判定用)。</summary>
        internal bool ContainsScreenPoint(Point p)
        {
            return !IsDisposed && Visible &&
                (Bounds.Contains(p) || (itemTip != null && itemTip.Visible && itemTip.Bounds.Contains(p)));
        }

        protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
        {
            itemTip.Hide();
            AutoClose = true;
            base.OnClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) itemTip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 「配置」子菜单: 与 <see cref="ProfileMenu"/> 同一套白底圆角 / 23 设计px 行高 /
    /// 左留白 8 + 蓝条 / 满宽灰垫 / 圆角说明提示, 外观逐项对齐缓冲档位子菜单。
    /// <para>区别只在内容: 每条配置占一行 —— 点名字加载, 右键把当前设置覆盖保存到该项,
    /// 行末右侧对齐一个无框 × 删除; 末尾固定「保存当前配置」(只保存不删除)。</para>
    /// </summary>
    internal sealed class SpecMenu : ToolStripDropDown
    {
        const int ItemHDesign = 23, PadXDesign = 8, PadYDesign = 2;
        const int CrossGapDesign = 6, CrossWDesign = 14;

        readonly RoundedTipForm itemTip = new RoundedTipForm();

        /// <summary>批186: 正在点选项关闭自己 —— 父浮层的 Closed 处理据此只收子菜单、保留浮层。</summary>
        internal bool IsPicking { get; private set; }
        /// <summary>批188: 右键把当前设置覆盖保存到该项 (id)。</summary>
        readonly Action<string> overwrite;

        /// <summary>一行配置 (或末尾保存项)。</summary>
        internal sealed class SpecItem : ToolStripMenuItem
        {
            internal bool IsCurrent;
            internal bool IsSave;
            internal readonly string ConfigId;
            internal readonly string Description;

            internal SpecItem(string text, string id, bool isCurrent, bool isSave,
                string desc, Font font) : base(text)
            {
                ConfigId = id;
                IsCurrent = isCurrent;
                IsSave = isSave;
                Description = desc ?? "";
                Font = font;
                BackColor = Color.White;
                Padding = new Padding(Dpi.S(PadXDesign), Dpi.S(PadYDesign),
                    Dpi.S(PadXDesign), Dpi.S(PadYDesign));
            }

            /// <summary>× 的命中矩形 (项坐标)。按项宽右对齐, 无边框 —— 每条配置的 × 都在同一竖线上。</summary>
            internal Rectangle CrossRect()
            {
                int w = Dpi.S(CrossWDesign);
                int x = Width - Dpi.S(PadXDesign) - w;
                return new Rectangle(x, (Height - w) / 2, w, w);
            }

            /// <summary>点是否落在 × 上 (屏幕坐标), 由 Click 回调判定: 是则删、否则加载。</summary>
            internal bool CrossHit(Point screen)
            {
                if (IsSave || Owner == null) return false;
                Rectangle sr = Owner.RectangleToScreen(Bounds);
                Rectangle cr = CrossRect();
                cr.Offset(sr.Location);
                return cr.Contains(screen);
            }
        }

        public SpecMenu(IList<Infrastructure.SpecProfileEntry> entries, string activeId, Font font,
            Action<string> load, Action<string> delete, Action save, Action<string> overwrite)
        {
            this.overwrite = overwrite;
            AutoSize = false;
            AutoClose = true;
            DropShadowEnabled = false;
            BackColor = Color.White;
            GripStyle = ToolStripGripStyle.Hidden;
            Padding = Padding.Empty;
            Renderer = new SpecMenuRenderer();

            int crossW = Dpi.S(CrossGapDesign + CrossWDesign);
            int wMax = 0;
            if (entries != null)
                for (int i = 0; i < entries.Count; i++)
                {
                    string text = entries[i].Name ?? "(未命名)";
                    int tw = TextRenderer.MeasureText(text, font, Size.Empty,
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                    wMax = Math.Max(wMax, tw);
                }
            string saveText = "保存当前配置";
            wMax = Math.Max(wMax, TextRenderer.MeasureText(saveText, font, Size.Empty,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width);
            wMax += Dpi.S(PadXDesign) * 2 + crossW;

            if (entries != null)
                for (int i = 0; i < entries.Count; i++)
                {
                    Infrastructure.SpecProfileEntry e = entries[i];
                    var it = new SpecItem(e.Name, e.Id, e.Id == activeId, false,
                        "点击加载这份配置; 右键把当前设置覆盖保存到这一项; 行末右侧的 × 删除该配置。", font)
                    {
                        AutoSize = false,
                        Size = new Size(wMax, Dpi.S(ItemHDesign))
                    };
                    string id = e.Id;
                    it.Click += (s, ev) =>
                    {
                        // 批186: 标记"点选项"后收自己 —— 父浮层 Closed 处理据此保留浮层。
                        // 回调若弹模态框, MainForm 会临时移开浮层防遮挡。
                        IsPicking = true;
                        try
                        {
                            if (it.CrossHit(Control.MousePosition)) { if (delete != null) delete(id); }
                            else if (load != null) load(id);
                        }
                        finally { Close(); }
                    };
                    HookTip(it);
                    Items.Add(it);
                }

            var saveItem = new SpecItem(saveText, null, false, true,
                "把当前输出卡片 / 捕获设备 / 音量 / 增益 / 延迟等设置保存为一份新配置。", font)
            {
                AutoSize = false,
                Size = new Size(wMax, Dpi.S(ItemHDesign))
            };
            saveItem.Click += (s, ev) =>
            {
                IsPicking = true;
                try { if (save != null) save(); }
                finally { Close(); }
            };
            HookTip(saveItem);
            Items.Add(saveItem);

            if (Items.Count > 0)
                Size = new Size(wMax, Items.Count * Items[0].Height);
        }

        /// <summary>
        /// 批188: 右键配置项 → 把当前设置覆盖保存到该项。用 Control 级 OnMouseDown 而不是
        /// ToolStripItem.MouseDown —— 后者在 ToolStripDropDown 里对右键不可靠。命中非保存项、
        /// 且不在行末 × 上时触发覆盖 (右键不删除), 然后只收子菜单、父浮层留着。
        /// </summary>
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && overwrite != null)
            {
                SpecItem it = GetItemAt(e.Location) as SpecItem;
                if (it != null && !it.IsSave && !it.CrossHit(Control.MousePosition))
                {
                    IsPicking = true;
                    try { overwrite(it.ConfigId); }
                    finally { Close(); }
                    return;   // 右键不交给 base, 免得按左键逻辑选中/关浮层
                }
            }
            base.OnMouseDown(e);
        }

        void HookTip(SpecItem it)
        {
            it.MouseEnter += (s, e) =>
            {
                if (string.IsNullOrEmpty(it.Description)) return;
                AutoClose = false;
                itemTip.ShowTip(it.Description, Control.MousePosition);
            };
            it.MouseLeave += (s, e) => { itemTip.Hide(); AutoClose = true; };
        }

        sealed class SpecMenuRenderer : ComboPopup.PopupRenderer
        {
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                SpecItem si = e.Item as SpecItem;
                if (si == null) return;
                Color fore = si.Enabled ? si.ForeColor : SystemColors.GrayText;
                int pad = Dpi.S(PadXDesign);
                // 批187: × 右对齐后, 非保存项文字区要给它留出尾部宽度, 长配置名省略号截断在 × 左侧。
                int textW = si.Width - pad * 2
                    - (si.IsSave ? 0 : Dpi.S(CrossGapDesign + CrossWDesign));
                Rectangle textRect = new Rectangle(pad, 0, Math.Max(1, textW), si.Height);
                TextRenderer.DrawText(e.Graphics, si.Text ?? "", si.Font ?? e.TextFont,
                    textRect, fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

                if (si.IsSave) return;
                // 无框 ×: 细灰十字, 悬停加深 —— 不画边框/底色, 与缓冲档位子菜单的留白风格一致
                Rectangle cr = si.CrossRect();
                Color cross = si.Selected ? Color.FromArgb(90, 96, 104) : Color.FromArgb(158, 164, 172);
                using (var p = new Pen(cross, 1.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    int m = Math.Max(2, cr.Width / 4);
                    e.Graphics.DrawLine(p, cr.Left + m, cr.Top + m, cr.Right - m, cr.Bottom - m);
                    e.Graphics.DrawLine(p, cr.Right - m, cr.Top + m, cr.Left + m, cr.Bottom - m);
                }
            }

            internal static RectangleF HoverPadRect(ToolStripItem it)
            {
                float pad = Dpi.S(2);
                return new RectangleF(pad, pad, it.Width - pad * 2, it.Height - pad * 2);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                ToolStripItem it = e.Item;
                if (it == null) return;
                if (it.Selected)
                {
                    RectangleF r = HoverPadRect(it);
                    float radius = Math.Min(6f * it.Height / 34f, r.Height / 2f);
                    using (var path = UiDraw.RoundRect(r, radius))
                    using (var brush = new SolidBrush(RoundedCombo.RowHover))
                        e.Graphics.FillPath(brush, path);
                }
                SpecItem si = it as SpecItem;
                if (si == null || !si.IsCurrent) return;
                float bw = Dpi.F(3f), bh = Dpi.F(16f);
                float bx = Dpi.F(2f), by = (it.Height - bh) / 2f;
                using (var path = UiDraw.RoundRect(new RectangleF(bx, by, bw, bh), bw / 2f))
                using (var brush = new SolidBrush(Color.FromArgb(26, 116, 192)))
                    e.Graphics.FillPath(brush, path);
            }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); FlyoutChrome.Apply(this); }
        protected override void OnOpened(EventArgs e) { base.OnOpened(e); FlyoutChrome.Apply(this); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FlyoutChrome.RoundRegion(this); }
        /// <summary>屏幕点是否落在子菜单或条目说明气泡内 (「点外部」统一判定用)。</summary>
        internal bool ContainsScreenPoint(Point p)
        {
            return !IsDisposed && Visible &&
                (Bounds.Contains(p) || (itemTip != null && itemTip.Visible && itemTip.Bounds.Contains(p)));
        }

        protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
        {
            itemTip.Hide();
            AutoClose = true;
            base.OnClosed(e);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) itemTip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 批250: 「低音分频」面板 —— 改成主菜单同款 <see cref="MenuRow"/> 行的一页开关面板。
    /// 三个布尔项 (主声道高通 / 40Hz 保护 / 反相) 用胶囊开关行原地翻转、面板不关；
    /// 分频点与低音增益是「标题 + 当前值 + ›」行，点开右侧二级蓝条单选择单
    /// (<see cref="CrossoverOptionMenu"/>)，选完只收二级菜单、面板留着继续调。
    /// </summary>
    internal sealed class CrossoverMenu : ToolStripDropDown
    {
        const int DesignW = 200, RowH = 28;
        static readonly int DesignH = RowH * 5;

        readonly Func<CrossoverSettings> current;
        readonly Action<CrossoverSettings> apply;
        readonly Font rowFont;
        readonly RoundedToolTip tips = new RoundedToolTip { ShowAlways = true, InitialDelay = 350, ReshowDelay = 120 };
        readonly Panel content;
        readonly List<MenuRow> rows = new List<MenuRow>();
        MenuRow cutoffRow, gainRow;
        CrossoverOptionMenu optionMenu;
        /// <summary>二级菜单刚被"点在本面板上"收起的时刻 (NowMs); 400ms 内的行点击视为
        /// 同一次点击，不重开二级菜单（与 SettingsFlyout.submenuTogglePendingMs 同一套竞态）。</summary>
        long optionTogglePendingMs;

        /// <summary>承载菜单行的面板（探针用来检查行数/边界/开关状态）。</summary>
        internal Panel Content { get { return content; } }

        internal CrossoverOptionMenu OptionMenu { get { return optionMenu; } }

        public CrossoverMenu(Func<CrossoverSettings> current, Font font, Action<CrossoverSettings> apply)
        {
            this.current = current;
            this.rowFont = font;
            this.apply = apply;
            AutoSize = false;
            AutoClose = true;
            DropShadowEnabled = false;
            BackColor = Color.White;
            GripStyle = ToolStripGripStyle.Hidden;
            Padding = Padding.Empty;
            Renderer = new ComboPopup.PopupRenderer();

            content = new Panel { Size = new Size(DesignW, DesignH), BackColor = Color.White };
            BuildRows();

            // 与 SettingsFlyout 同一套 DPI 处理: 设计像素摆好 → 整体乘一次缩放系数
            if (Dpi.Factor != 1f) content.Scale(new SizeF(Dpi.Factor, Dpi.Factor));
            int m = Dpi.S(4);
            var host = new ToolStripControlHost(content)
            {
                Margin = new Padding(m),
                Padding = Padding.Empty,
                AutoSize = false,
                Size = content.Size
            };
            Items.Add(host);
            Size = new Size(content.Width + m * 2, content.Height + m * 2);
        }

        CrossoverSettings Cur()
        {
            CrossoverSettings s = current != null ? current() : null;
            return s ?? CrossoverSettings.Default;
        }

        void BuildRows()
        {
            cutoffRow = AddRow(MenuRow.IconKind.Crossover, "分频点",
                () => FormatCutoffValue(Cur()), null, true,
                "选择 2.1 系统低音与主声道的 LR4 分频点（关闭 / 80 / 100 / 120 / 150 Hz）；运行中可实时切换。",
                OpenCutoffMenu);
            gainRow = AddRow(MenuRow.IconKind.Mixer, "低音增益",
                () => FormatGainValue(Cur()), null, true,
                "低音通道数字补偿（0 / +3 / +6 / +9 dB）；+3 dB 为推荐档，抵消立体声上混衰减。",
                OpenGainMenu);
            AddRow(MenuRow.IconKind.Hpf, "主声道高通 (HPF)", null,
                () => { CrossoverSettings s = Cur(); return s.Enabled && s.MainHpf; }, false,
                "对左/右主声道同步施加同频点 LR4 高通：与低音箱相位与群延迟严格一致，避免分频区重叠发闷。",
                () => ApplyNext(ToggleMainHpf(Cur())));
            AddRow(MenuRow.IconKind.Subsonic, "低音 40Hz 保护", null,
                () => { CrossoverSettings s = Cur(); return s.Enabled && s.SubsonicHpf; }, false,
                "对主/低音通道对称串联 40Hz 高通，切掉普通全频音箱无法还原的超低频，同时保持分频区相位与群延迟对称。",
                () => ApplyNext(ToggleSubsonic(Cur())));
            AddRow(MenuRow.IconKind.Phase, "低音反相 (180°)", null,
                () => { CrossoverSettings s = Cur(); return s.Enabled && s.InvertSubPolarity; }, false,
                "将低音通道极性翻转 180°：若分频区低频反而变薄，开启后实时对比，挑低频更饱满的那一档。",
                () => ApplyNext(ToggleInvert(Cur())));
        }

        MenuRow AddRow(MenuRow.IconKind icon, string title, Func<string> value, Func<bool> toggle,
            bool arrow, string tip, Action activate)
        {
            var row = new MenuRow(icon, title, value, toggle, arrow)
            {
                Bounds = new Rectangle(0, rows.Count * RowH, DesignW, RowH),
                Font = rowFont
            };
            row.Click += (s, e) => { if (row.Enabled && activate != null) activate(); };
            tips.SetToolTip(row, tip);
            content.Controls.Add(row);
            rows.Add(row);
            return row;
        }

        void ApplyNext(CrossoverSettings next)
        {
            if (next == null) return;
            if (apply != null) apply(next);
            RefreshRows();
        }

        void RefreshRows()
        {
            foreach (MenuRow r in rows)
                if (r != null && !r.IsDisposed) r.Invalidate();
        }

        void OpenCutoffMenu()
        {
            OpenOptionMenu(cutoffRow, BuildCutoffOptions(Cur()));
        }

        void OpenGainMenu()
        {
            OpenOptionMenu(gainRow, BuildGainOptions(Cur()));
        }

        /// <summary>点单选项行：在面板右缘外弹二级蓝条单选列表（与父浮层弹子菜单同一套锚点/竞态）。</summary>
        void OpenOptionMenu(MenuRow row, List<CrossoverOptionMenu.Option> options)
        {
            if (options == null || options.Count == 0) return;

            if (optionTogglePendingMs > 0 && SettingsFlyout.NowMs() - optionTogglePendingMs < 400)
            {
                optionTogglePendingMs = 0;
                return;
            }
            optionTogglePendingMs = 0;

            if (optionMenu != null) { try { optionMenu.Dispose(); } catch { } optionMenu = null; }

            var menu = new CrossoverOptionMenu(options, rowFont, ApplyNext);
            optionMenu = menu;
            AutoClose = false;
            tips.Active = false;   // 二级菜单期间禁掉本面板行的悬停气泡，防抢鼠标
            menu.Closed += (s, e) =>
            {
                if (IsDisposed) return;
                AutoClose = true;
                tips.Active = true;
                RefreshRows();
                if (menu.IsPicking || e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) return;
                Point mp = Control.MousePosition;
                if (Bounds.Contains(mp)) { optionTogglePendingMs = SettingsFlyout.NowMs(); return; }
                if (Visible) Close();
            };

            // 批193/194 同一套: 二级列表锚在面板右缘外 4 设计px，上缘对齐触发它的那一行
            Point anchor = row != null ? row.PointToScreen(Point.Empty) : PointToScreen(Point.Empty);
            anchor.X = Right + Dpi.S(4);
            Rectangle wa = row != null ? Screen.FromControl(row).WorkingArea : Screen.FromControl(this).WorkingArea;
            if (anchor.X + menu.Width > wa.Right) anchor.X = wa.Right - menu.Width;
            if (anchor.Y + menu.Height > wa.Bottom) anchor.Y = Math.Max(wa.Top, wa.Bottom - menu.Height);
            if (anchor.X < wa.Left) anchor.X = wa.Left;
            if (anchor.Y < wa.Top) anchor.Y = wa.Top;
            menu.Show(anchor);
            SettingsFlyout.RaiseMenu(menu);
        }

        // —— 纯逻辑 (自检/确定性探针直接调用) ——

        /// <summary>分频点行右侧当前值 ("关闭" 或 "100 Hz")。</summary>
        internal static string FormatCutoffValue(CrossoverSettings s)
        {
            s = s ?? CrossoverSettings.Disabled;
            return !s.Enabled ? "关闭" : s.CutoffHz + " Hz";
        }

        /// <summary>低音增益行右侧当前值 ("0 dB" / "+3 dB" …)。</summary>
        internal static string FormatGainValue(CrossoverSettings s)
        {
            s = s ?? CrossoverSettings.Disabled;
            return s.SubGainDb > 0 ? "+" + s.SubGainDb + " dB" : s.SubGainDb + " dB";
        }

        /// <summary>开关行翻转: 以"当前显示的有效状态"取反, 并在分频关闭时点击任一声学开关
        /// 同时把分频打开（与原平铺菜单里点选项的语义一致）。</summary>
        internal static CrossoverSettings ToggleMainHpf(CrossoverSettings s)
        {
            s = s ?? CrossoverSettings.Disabled;
            bool on = s.Enabled && s.MainHpf;
            return new CrossoverSettings(true, s.CutoffHz, !on, s.SubsonicHpf, s.InvertSubPolarity, s.SubGainDb);
        }

        internal static CrossoverSettings ToggleSubsonic(CrossoverSettings s)
        {
            s = s ?? CrossoverSettings.Disabled;
            bool on = s.Enabled && s.SubsonicHpf;
            return new CrossoverSettings(true, s.CutoffHz, s.MainHpf, !on, s.InvertSubPolarity, s.SubGainDb);
        }

        internal static CrossoverSettings ToggleInvert(CrossoverSettings s)
        {
            s = s ?? CrossoverSettings.Disabled;
            bool on = s.Enabled && s.InvertSubPolarity;
            return new CrossoverSettings(true, s.CutoffHz, s.MainHpf, s.SubsonicHpf, !on, s.SubGainDb);
        }

        /// <summary>分频点二级列表 (关闭 / 80 / 100 / 120 / 150 Hz)，每项带选中蓝条与对应目标配置。</summary>
        internal static List<CrossoverOptionMenu.Option> BuildCutoffOptions(CrossoverSettings s)
        {
            s = s ?? CrossoverSettings.Disabled;
            return new List<CrossoverOptionMenu.Option>
            {
                new CrossoverOptionMenu.Option("关闭分频", !s.Enabled,
                    "不做频段过滤，低音(LFE)声道原样直通（适合自带硬件分频器的有源低音炮且不想做主声道高通时）。",
                    new CrossoverSettings(false, s.CutoffHz, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, s.SubGainDb)),
                new CrossoverOptionMenu.Option("80 Hz (LR4)", s.Enabled && s.CutoffHz == 80,
                    "标准家庭影院分频点：适合低频下潜较好的主音箱，80Hz 以下交由低音箱负责。",
                    new CrossoverSettings(true, 80, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, s.SubGainDb)),
                new CrossoverOptionMenu.Option("100 Hz (LR4 · 推荐)", s.Enabled && s.CutoffHz == 100,
                    "桌面全频音箱推荐分频点：低音箱滤除人声中高频，与主声道同相衔接。",
                    new CrossoverSettings(true, 100, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, s.SubGainDb)),
                new CrossoverOptionMenu.Option("120 Hz (LR4)", s.Enabled && s.CutoffHz == 120,
                    "适合体积较小的桌面卫星箱，将 120Hz 以下低频交由低音箱承担以减轻小箱失真。",
                    new CrossoverSettings(true, 120, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, s.SubGainDb)),
                new CrossoverOptionMenu.Option("150 Hz (LR4 · 小全频低音)", s.Enabled && s.CutoffHz == 150,
                    "适合低频下潜有限的小尺寸/便携全频音箱当低音，让其工作在更有力度的 80~150Hz 频段。",
                    new CrossoverSettings(true, 150, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, s.SubGainDb))
            };
        }

        /// <summary>低音增益二级列表 (0 / +3 / +6 / +9 dB)。</summary>
        internal static List<CrossoverOptionMenu.Option> BuildGainOptions(CrossoverSettings s)
        {
            s = s ?? CrossoverSettings.Disabled;
            return new List<CrossoverOptionMenu.Option>
            {
                new CrossoverOptionMenu.Option("低音增益 0 dB", s.Enabled && s.SubGainDb == 0,
                    "不叠加低音数字补偿：适合低音箱本身灵敏度较高或自带独立低音功放旋钮时。",
                    new CrossoverSettings(true, s.CutoffHz, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, 0)),
                new CrossoverOptionMenu.Option("低音增益 +3 dB (推荐)", s.Enabled && s.SubGainDb == 3,
                    "抵消立体声上混 0.35L+0.35R 的 -3.1dB 历史衰减，让开启分频后的低音端回到满幅基准（真 5.1/LFE 源会自动扣除该上混基准补偿）。",
                    new CrossoverSettings(true, s.CutoffHz, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, 3)),
                new CrossoverOptionMenu.Option("低音增益 +6 dB", s.Enabled && s.SubGainDb == 6,
                    "补足单只低音箱接管双声道低频时的量感缺口，适合普通全频音箱当低音端。",
                    new CrossoverSettings(true, s.CutoffHz, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, 6)),
                new CrossoverOptionMenu.Option("低音增益 +9 dB", s.Enabled && s.SubGainDb == 9,
                    "强低音补偿：适合低频效率偏低的小尺寸音箱（若触发限幅告警请回调一档或略降主音量）。",
                    new CrossoverSettings(true, s.CutoffHz, s.MainHpf, s.SubsonicHpf, s.InvertSubPolarity, 9))
            };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); FlyoutChrome.Apply(this); }
        protected override void OnOpened(EventArgs e) { base.OnOpened(e); FlyoutChrome.Apply(this); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FlyoutChrome.RoundRegion(this); }

        /// <summary>屏幕点是否落在本面板、二级列表或它的条目说明气泡内 (「点外部」统一判定用)。</summary>
        internal bool ContainsScreenPoint(Point p)
        {
            return !IsDisposed && Visible &&
                (Bounds.Contains(p) ||
                 (optionMenu != null && !optionMenu.IsDisposed && optionMenu.ContainsScreenPoint(p)));
        }

        protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
        {
            if (optionMenu != null && !optionMenu.IsDisposed)
            {
                try { optionMenu.Close(); } catch { }
            }
            AutoClose = true;
            base.OnClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (optionMenu != null) { try { optionMenu.Dispose(); } catch { } optionMenu = null; }
                try { tips.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 分频面板的单选二级列表: 白底圆角 + 左侧蓝条标记当前项 (用户截图样式)，
    /// 悬停右侧圆角说明气泡；点选后只收本列表，面板由 <see cref="CrossoverMenu"/> 留着。
    /// </summary>
    internal sealed class CrossoverOptionMenu : ToolStripDropDown
    {
        const int ItemHDesign = 23, PadXDesign = 8, PadYDesign = 2;

        internal sealed class Option
        {
            internal readonly string Text;
            internal readonly bool IsCurrent;
            internal readonly string Description;
            internal readonly CrossoverSettings Target;

            internal Option(string text, bool isCurrent, string desc, CrossoverSettings target)
            {
                Text = text ?? "";
                IsCurrent = isCurrent;
                Description = desc ?? "";
                Target = target;
            }
        }

        readonly RoundedTipForm itemTip = new RoundedTipForm();
        internal bool IsPicking { get; private set; }

        sealed class XoItem : ToolStripMenuItem
        {
            internal bool IsCurrent;
            internal readonly string Description;
            internal XoItem(string text, bool isCurrent, string desc, Font font) : base(text)
            {
                IsCurrent = isCurrent;
                Description = desc ?? "";
                Font = font;
                BackColor = Color.White;
                Padding = new Padding(Dpi.S(PadXDesign), Dpi.S(PadYDesign),
                    Dpi.S(PadXDesign), Dpi.S(PadYDesign));
            }
        }

        public CrossoverOptionMenu(IList<Option> options, Font font, Action<CrossoverSettings> apply)
        {
            if (options == null) options = new List<Option>();
            AutoSize = false;
            AutoClose = true;
            DropShadowEnabled = false;
            BackColor = Color.White;
            GripStyle = ToolStripGripStyle.Hidden;
            Padding = Padding.Empty;
            Renderer = new XoMenuRenderer();

            int wMax = 0;
            for (int i = 0; i < options.Count; i++)
            {
                int tw = TextRenderer.MeasureText(options[i].Text, font, Size.Empty,
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                wMax = Math.Max(wMax, tw + Dpi.S(PadXDesign) * 2);
            }
            if (wMax <= 0) wMax = Dpi.S(120);

            for (int i = 0; i < options.Count; i++)
            {
                Option o = options[i];
                var it = new XoItem(o.Text, o.IsCurrent, o.Description, font)
                {
                    AutoSize = false,
                    Size = new Size(wMax, Dpi.S(ItemHDesign))
                };
                CrossoverSettings target = o.Target;
                it.Click += (sender, ev) =>
                {
                    IsPicking = true;
                    try { if (apply != null) apply(target); }
                    finally { Close(); }
                };
                it.MouseEnter += (sender, ev) =>
                {
                    if (string.IsNullOrEmpty(it.Description)) return;
                    AutoClose = false;
                    itemTip.ShowTip(it.Description, Control.MousePosition);
                };
                it.MouseLeave += (sender, ev) =>
                {
                    itemTip.Hide();
                    AutoClose = true;
                };
                Items.Add(it);
            }
            if (Items.Count > 0)
                Size = new Size(wMax, Items.Count * Items[0].Height);
        }

        sealed class XoMenuRenderer : ComboPopup.PopupRenderer
        {
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                ToolStripItem it = e.Item;
                if (it == null) return;
                Color fore = it.Enabled ? it.ForeColor : SystemColors.GrayText;
                int pad = Dpi.S(PadXDesign);
                Rectangle textRect = new Rectangle(pad, 0, Math.Max(1, it.Width - pad * 2), it.Height);
                TextRenderer.DrawText(e.Graphics, it.Text ?? "", it.Font ?? e.TextFont,
                    textRect, fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                ToolStripItem it = e.Item;
                if (it == null) return;
                if (it.Selected)
                {
                    float pad = Dpi.S(2);
                    RectangleF r = new RectangleF(pad, pad, it.Width - pad * 2, it.Height - pad * 2);
                    float radius = Math.Min(6f * it.Height / 34f, r.Height / 2f);
                    using (var path = UiDraw.RoundRect(r, radius))
                    using (var brush = new SolidBrush(RoundedCombo.RowHover))
                        e.Graphics.FillPath(brush, path);
                }
                XoItem xi = it as XoItem;
                if (xi == null || !xi.IsCurrent) return;
                float bw = Dpi.F(3f), bh = Dpi.F(16f);
                float bx = Dpi.F(2f), by = (it.Height - bh) / 2f;
                using (var path = UiDraw.RoundRect(new RectangleF(bx, by, bw, bh), bw / 2f))
                using (var brush = new SolidBrush(Color.FromArgb(26, 116, 192)))
                    e.Graphics.FillPath(brush, path);
            }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); FlyoutChrome.Apply(this); }
        protected override void OnOpened(EventArgs e) { base.OnOpened(e); FlyoutChrome.Apply(this); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FlyoutChrome.RoundRegion(this); }

        internal bool ContainsScreenPoint(Point p)
        {
            return !IsDisposed && Visible &&
                (Bounds.Contains(p) || (itemTip != null && itemTip.Visible && itemTip.Bounds.Contains(p)));
        }

        protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
        {
            itemTip.Hide();
            AutoClose = true;
            base.OnClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) itemTip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 菜单行: 图标 + 标题 + 右侧当前值 (+ 可选展开箭头), 悬停垫灰 —— 观感对齐
    /// 用户给的菜单列表截图 (安全锁定/帮助与反馈那种)。说明文字由宿主用 ToolTip 挂上来。
    /// 绘制按 Height/RowH 推缩放系数 (面板整体 Scale 过, 宽高已是真实像素)。
    /// </summary>
    internal sealed class MenuRow : Control
    {
        internal enum IconKind { Mixer, Clock, MicSlash, Tray, Stopwatch, Config, Crossover, Hpf, Subsonic, Phase }

        // 批136: 与 SettingsFlyout.RowH 同步 28 —— 面板仍整体乘 Dpi 系数, k 仍是缩放系数,
        // 图标/开关的物理尺寸不变, 只是行距与外框收紧。
        const int DesignRowH = 28;

        /// <summary>图标垂直中心。批137: 必须与文字的 VerticalCenter 同一条线 —— 旧代码写死
        /// 17 设计px (行高 34 的中心), 行高缩到 28 后图标比文字低 3 设计px。</summary>
        internal float IconCenterY { get { return Height / 2f; } }
        static readonly Color Ink = Color.FromArgb(70, 74, 82);           // 图标
        static readonly Color InkDisabled = Color.FromArgb(176, 180, 186);
        static readonly Color TitleC = Color.FromArgb(44, 44, 42);
        static readonly Color TitleDisabled = Color.FromArgb(150, 154, 160);
        static readonly Color ValueC = Color.FromArgb(124, 130, 138);
        static readonly Color HoverBg = Color.FromArgb(242, 243, 245);    // RoundedCombo.RowHover 同值

        readonly IconKind icon;
        readonly Func<string> valueText;
        readonly Func<bool> toggleState;        // 非 null = 行尾画胶囊开关 (替代 开/关 文字)
        readonly bool hasArrow;
        bool hot;

        public MenuRow(IconKind icon, string title, Func<string> value, Func<bool> toggle, bool arrow)
        {
            this.icon = icon;
            this.valueText = value;
            this.toggleState = toggle;
            this.hasArrow = arrow;
            Text = title;
            TabStop = false;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Opaque, false);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float k = Height / (float)DesignRowH;      // 缩放系数 = 真实行高 / 设计行高

            if (hot && Enabled)
                using (var bg = UiDraw.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                    NoFocusSplitContainer.WindowRadiusPx))
                    using (var b = new SolidBrush(HoverBg)) g.FillPath(b, bg);

            bool en = Enabled;
            Color ink = en ? Ink : InkDisabled;

            // 图标: 16 设计px 盒子。批137: 圆心 x 22→11 设计px (左边留白减半),
            // y 改用 IconCenterY —— 原来写死 17 是旧行高 34 的中心, 行高改 28 后图标比文字低
            // 约 3 设计px, 用户看到的"图标和文字没对齐"就是这个。
            DrawIcon(g, icon, 11 * k, IconCenterY, k, ink);

            // 标题: 起点 40→24 设计px, 跟着图标一起左移, 图标与文字的间距保持 ~8 物理px
            Color fore = en ? TitleC : TitleDisabled;
            TextRenderer.DrawText(g, Text, Font,
                new Rectangle((int)(24 * k), 0, Width - (int)(24 * k) - (int)(14 * k), Height),
                fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix
                | TextFormatFlags.EndEllipsis);

            // 行尾: 开关行画胶囊滑块, 其余画文字值 / 展开箭头。右侧内缩 12→8 设计px
            if (toggleState != null)
                DrawToggle(g, toggleState() && en, Width - 8 * k, Height / 2f, k, en);
            else if (valueText != null)
            {
                string v = valueText();
                if (!string.IsNullOrEmpty(v))
                {
                    int rightEdge = Width - (int)((hasArrow ? 16 : 8) * k);
                    // 批169: 旧代码按文字宽度反推左缘, 长配置名会一路左移压住标题/图标,
                    // 首字被覆盖看着像"文字被截断"。改成从标题右侧起排, 放不下就省略号。
                    int titleRight = (int)(24 * k) + TextRenderer.MeasureText(g, Text, Font,
                        Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                    int left = Math.Min(titleRight + Dpi.S(6), rightEdge - Dpi.S(16));
                    var vr = new Rectangle(left, 0, Math.Max(1, rightEdge - left), Height);
                    TextRenderer.DrawText(g, v, Font, vr,
                        en ? ValueC : InkDisabled,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }
            }

            // 展开箭头 (子菜单)
            if (hasArrow)
            {
                float ax = Width - 9 * k, ay = Height / 2f, s = 3.4f * k;
                using (var p = new Pen(en ? ValueC : InkDisabled, 1.6f * k)
                { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(p, new[]
                    {
                        new PointF(ax - s * 0.55f, ay - s * 0.8f),
                        new PointF(ax + s * 0.55f, ay),
                        new PointF(ax - s * 0.55f, ay + s * 0.8f)
                    });
            }
        }

        /// <summary>胶囊开关 (用户给的样式): 关 = 灰胶囊 + 左侧白圆钮, 开 = 蓝胶囊 + 右侧白圆钮。
        /// 尺寸 30×16 设计px, 圆钮 r6.5, 右缘贴 right。</summary>
        static void DrawToggle(Graphics g, bool on, float right, float cy, float k, bool enabled)
        {
            float w = 30 * k, h = 16 * k, r = h / 2f;
            float x = right - w;
            Color track = !enabled ? Color.FromArgb(206, 209, 213)
                : on ? Color.FromArgb(26, 116, 192)      // 开: 与档位对勾/启动钮同一支蓝
                     : Color.FromArgb(201, 205, 211);    // 关: 用户截图的浅灰胶囊
            using (var path = UiDraw.RoundRect(new RectangleF(x, cy - r, w, h), r))
            using (var b = new SolidBrush(track))
                g.FillPath(b, path);
            float knobX = on ? x + w - r : x + r;        // 圆心贴端部, 各留 r 内缩
            using (var b = new SolidBrush(Color.White))
                g.FillEllipse(b, knobX - 6.5f * k, cy - 6.5f * k, 13f * k, 13f * k);
            if (!enabled)
                using (var p = new Pen(Color.FromArgb(226, 228, 232), 1f))
                    g.DrawEllipse(p, knobX - 6.5f * k, cy - 6.5f * k, 13f * k, 13f * k);
        }

        static void DrawIcon(Graphics g, IconKind kind, float cx, float cy, float k, Color c)
        {
            using (var p = new Pen(c, 1.7f * k)
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (kind)
                {
                    case IconKind.Mixer:            // 三条滑杆 (推子台): 越低延迟越小
                        for (int i = -1; i <= 1; i++)
                        {
                            float y = cy + i * 4.6f * k;
                            g.DrawLine(p, cx - 6.6f * k, y, cx + 6.6f * k, y);
                        }
                        using (var b = new SolidBrush(c))
                            foreach (var kn in new[] { new PointF(-2.6f, -1), new PointF(2.6f, 0), new PointF(-1.2f, 1) })
                                g.FillEllipse(b, cx + kn.X * k - 2.3f * k, cy + kn.Y * 4.6f * k - 2.3f * k,
                                    4.6f * k, 4.6f * k);
                        break;

                    case IconKind.Clock:            // 时钟: 校正 = 对时
                        g.DrawEllipse(p, cx - 6f * k, cy - 6f * k, 12f * k, 12f * k);
                        g.DrawLine(p, cx, cy, cx, cy - 3.8f * k);
                        g.DrawLine(p, cx, cy, cx + 3f * k, cy + 0.6f * k);
                        break;

                    case IconKind.MicSlash:         // 麦克风 + 斜杠: 捕获端静音
                        using (var path = UiDraw.RoundRect(
                            new RectangleF(cx - 2.2f * k, cy - 6.4f * k, 4.4f * k, 7.6f * k), 2.2f * k))
                            g.DrawPath(p, path);
                        g.DrawLine(p, cx, cy + 1.2f * k, cx, cy + 4f * k);
                        g.DrawLine(p, cx - 3.4f * k, cy + 4f * k, cx + 3.4f * k, cy + 4f * k);
                        using (var ps = new Pen(c, 1.9f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(ps, cx - 6f * k, cy - 6.6f * k, cx + 6f * k, cy + 6.6f * k);
                        break;

                    case IconKind.Tray:             // 箭头落进托盘: 关闭只隐藏
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - 6.2f * k, cy - 3.4f * k),
                            new PointF(cx - 6.2f * k, cy + 4.6f * k),
                            new PointF(cx + 6.2f * k, cy + 4.6f * k),
                            new PointF(cx + 6.2f * k, cy - 3.4f * k)
                        });
                        g.DrawLine(p, cx, cy - 6.6f * k, cx, cy + 1.6f * k);
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - 2.6f * k, cy - 1f * k),
                            new PointF(cx, cy + 1.6f * k),
                            new PointF(cx + 2.6f * k, cy - 1f * k)
                        });
                        break;

                    case IconKind.Stopwatch:        // 秒表: 延迟校准
                        g.DrawEllipse(p, cx - 5.4f * k, cy - 4.2f * k, 10.8f * k, 10.8f * k);
                        g.DrawLine(p, cx - 2.6f * k, cy - 7.6f * k, cx + 2.6f * k, cy - 7.6f * k);
                        g.DrawLine(p, cx, cy - 7.6f * k, cx, cy - 4.6f * k);
                        g.DrawLine(p, cx, cy + 1.2f * k, cx + 3f * k, cy - 1.4f * k);
                        break;

                    case IconKind.Config:           // 叠层磁盘: 配置快照
                        using (var path = UiDraw.RoundRect(
                            new RectangleF(cx - 6f * k, cy - 5.6f * k, 12f * k, 11.2f * k), 2f * k))
                            g.DrawPath(p, path);
                        g.DrawLine(p, cx - 3f * k, cy - 2.6f * k, cx + 3f * k, cy - 2.6f * k);
                        g.DrawLine(p, cx - 3f * k, cy + 0.4f * k, cx + 3f * k, cy + 0.4f * k);
                        g.DrawLine(p, cx - 3f * k, cy + 3.2f * k, cx + 1f * k, cy + 3.2f * k);
                        break;

                    case IconKind.Crossover:        // 交叉高低通分频曲线
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - 6.2f * k, cy - 3.6f * k),
                            new PointF(cx - 1.6f * k, cy - 3.6f * k),
                            new PointF(cx + 2.2f * k, cy + 4.0f * k),
                            new PointF(cx + 6.2f * k, cy + 4.0f * k)
                        });
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - 6.2f * k, cy + 4.0f * k),
                            new PointF(cx - 2.2f * k, cy + 4.0f * k),
                            new PointF(cx + 1.6f * k, cy - 3.6f * k),
                            new PointF(cx + 6.2f * k, cy - 3.6f * k)
                        });
                        break;

                    case IconKind.Hpf:              // 高通曲线: 低频压低, 高频平坦
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - 6.2f * k, cy + 4.0f * k),
                            new PointF(cx - 1.8f * k, cy + 4.0f * k),
                            new PointF(cx + 2.0f * k, cy - 3.6f * k),
                            new PointF(cx + 6.2f * k, cy - 3.6f * k)
                        });
                        break;

                    case IconKind.Subsonic:         // 超低频波形: 40Hz 保护
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - 6.2f * k, cy),
                            new PointF(cx - 3.4f * k, cy - 3.8f * k),
                            new PointF(cx, cy),
                            new PointF(cx + 3.4f * k, cy + 3.8f * k),
                            new PointF(cx + 6.2f * k, cy)
                        });
                        break;

                    case IconKind.Phase:            // 双向箭头: 180° 反相
                        g.DrawLine(p, cx - 6.2f * k, cy, cx + 6.2f * k, cy);
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - 3.0f * k, cy - 3.0f * k),
                            new PointF(cx - 6.2f * k, cy),
                            new PointF(cx - 3.0f * k, cy + 3.0f * k)
                        });
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx + 3.0f * k, cy - 3.0f * k),
                            new PointF(cx + 6.2f * k, cy),
                            new PointF(cx + 3.0f * k, cy + 3.0f * k)
                        });
                        break;
                }
            }
        }
    }
}
