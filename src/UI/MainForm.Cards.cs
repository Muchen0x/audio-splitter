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
using StereoSplitter.Model;

namespace StereoSplitter
{
    partial class MainForm
    {
        // ==================== 规格与输出卡片 ====================

        // R-02: 上标数字的字体。虽然每个声道都要建一个 Label, 但字体本身复用同一个实例
        // (Font 不是控件拥有的资源, Control.Dispose 不会释放它, 必须有人管)。
        // 8pt 而不是更小: 7pt 的「¹」在 96dpi 下只剩 5px 高, 贴在汉字后面基本看不出是数字。
        static readonly Font SpecBadgeFont = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold);

        /// <summary>当前规格的声道清单 (键, 显示名)。键与 Windows 扬声器位对应。
        /// 表在 LaneRouting 里 (内核翻译与界面共用同一张, 免得两边各写一套)。</summary>
        List<KeyValuePair<string, string>> CurrentSpecChannels()
        {
            return LaneRouting.SpecChannels(cmbSpec.SelectedIndex);
        }

        string SpecText()
        {
            string[] names = { "单声道", "立体声", "2.1", "四声道", "5.1" };
            int i = cmbSpec.SelectedIndex;
            return (i >= 0 && i < names.Length) ? names[i] : "立体声";
        }

        string SpecChannelNames()
        {
            var chans = CurrentSpecChannels();
            var names = new List<string>();
            for (int i = 0; i < chans.Count; i++) names.Add(chans[i].Value);
            return string.Join("/", names.ToArray());
        }

        string ChannelNameOf(string key)
        {
            var chans = CurrentSpecChannels();
            for (int i = 0; i < chans.Count; i++) if (chans[i].Key == key) return chans[i].Value;
            return key;
        }

        /// <summary>含该声道的卡片 (多声道卡片里任意一行算)</summary>
        OutputCardControl CardWithChannel(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < cards.Count && i < models.Count; i++)
                for (int s = 0; s < models[i].Slots.Count; s++)
                    if (models[i].Slots[s].ChannelKey == key) return cards[i];
            return null;
        }

        /// <summary>左输出卡片: 含 FL 的卡片 (单声道规格时 M)。</summary>
        OutputCardControl LeftCard()
        {
            return CardWithChannel("FL") ?? CardWithChannel("M") ?? (cards.Count > 0 ? cards[0] : null);
        }

        /// <summary>右输出卡片: 含 FR 的另一张; 都不行则取与左不同的第一张。</summary>
        OutputCardControl RightCard()
        {
            OutputCardControl l = LeftCard();
            OutputCardControl r = CardWithChannel("FR");
            if (r != null && r != l) return r;
            for (int i = 0; i < cards.Count; i++) if (cards[i] != l) return cards[i];
            return l;
        }

        string SafeDeviceId(int idx)
        {
            return (idx >= 0 && catalog != null) ? catalog.IdAt(idx) : "";
        }

        string LeftDeviceId()
        {
            OutputCardControl c = LeftCard();
            return c == null ? "" : SafeDeviceId(c.cmbDevice.SelectedIndex);
        }

        string RightDeviceId()
        {
            OutputCardControl c = RightCard();
            return c == null ? "" : SafeDeviceId(c.cmbDevice.SelectedIndex);
        }

        string LaneSummary()
        {
            var parts = new List<string>();
            for (int i = 0; i < cards.Count && i < models.Count; i++)
            {
                string name = "未选";
                int idx = cards[i].cmbDevice.SelectedIndex;
                if (idx >= 0 && idx < Devices.Count) name = Devices[idx].FriendlyName;
                parts.Add(CardRole(models[i]) + "->" + name);
            }
            return string.Join(" ", parts.ToArray());
        }

        /// <summary>
        /// 控件 → 卡片模型 (控件是权威源) → 内核 lane 列表。
        /// <para>lane 是派生值: 一张卡片可能产生多行 (多声道), 也可能一行都不产生 (空声道)。</para>
        /// </summary>
        void SyncLanesFromCards()
        {
            var chans = CurrentSpecChannels();
            for (int i = 0; i < cards.Count && i < models.Count; i++)
            {
                cards[i].WriteBackToModel(chans);
                int idx = cards[i].SelectedDeviceIndex;
                // F-07: 占位项(索引 ≥ 真实设备数)表示"已保存设备当前不可用" → 保留原 ID，不写空、不换设备
                if (idx >= Devices.Count && !string.IsNullOrEmpty(models[i].DeviceId)) continue;
                models[i].DeviceId = SafeDeviceId(idx);
            }
            RebuildLanes();
        }

        /// <summary>卡片模型 → 内核 lane 列表 (音量已折算成矩阵增益)。</summary>
        void RebuildLanes()
        {
            lanes.Clear();
            lanes.AddRange(LaneRouting.Flatten(models, EndpointVolumeAvailable));
        }

        /// <summary>
        /// 给卡片填设备下拉并恢复选择 (F-07)。保存的设备 ID 当前没枚举到时，不自动换成别的设备，
        /// 而是在末尾加一个占位项并选中它 —— 这样模型里的 DeviceId 原样保留，等 USB/蓝牙设备
        /// 完成枚举或重新插入后刷新即可恢复，不会被静默改写、也不会因落到同一设备被误合并。
        /// </summary>
        void SetCardDeviceSelection(OutputCardControl card, OutputCardModel model, IList<string> devTexts)
        {
            card.SetDevices(devTexts);
            int idx = catalog == null ? -1 : catalog.IndexOf(model.DeviceId);
            if (idx < 0 && !string.IsNullOrEmpty(model.DeviceId))
            {
                // 占位项索引 = 真实设备数，超出 catalog 范围 → SyncLanesFromCards 据此保留模型 ID
                card.AppendMissingDeviceItem("[已保存设备当前不可用] " + DevNameFor(model.DeviceId));
                card.SetDeviceIndex(devTexts.Count);
                return;
            }
            card.SetDeviceIndex(idx);
        }

        /// <summary>该设备的端点音量是否可用 (绑不上时音量改走混音增益)。</summary>
        bool EndpointVolumeAvailable(string deviceId)
        {
            return !string.IsNullOrEmpty(deviceId) && !noEndpointVolumeDevices.Contains(deviceId);
        }

        /// <summary>卡片的显示角色 (日志/兼容键用): 单声道 → 声道名; 多声道 → "N 声道(…)";</summary>
        string CardRole(OutputCardModel m)
        {
            if (m == null) return "?";
            if (!m.Multi)
                return m.Slots.Count > 0 ? ChannelNameOf(m.Slots[0].ChannelKey) : "未选声道";
            var names = new List<string>();
            for (int i = 0; i < m.Slots.Count; i++)
                if (!string.IsNullOrEmpty(m.Slots[i].ChannelKey)) names.Add(ChannelNameOf(m.Slots[i].ChannelKey));
            return m.Slots.Count + " 声道" + (names.Count > 0 ? "(" + string.Join("/", names.ToArray()) + ")" : "");
        }

        string DevNameFor(string id)
        {
            // 构造期 catalog 尚未建立 (LoadSettings→LoadLanes→RebuildCards 是启动路径)：
            // 保存的设备 ID 此时解析不出友好名，退回 ID 本身，避免 F-07 占位项触发空引用。
            if (catalog == null)
                return string.IsNullOrEmpty(id) ? "(未选设备)" : id;
            string n = FindNameById(id);
            return string.IsNullOrEmpty(n) ? "(未选设备)" : n;
        }

        /// <summary>
        /// 延迟校准列表里的设备名: 与设备下拉完全一致, 前缀同样的 [下标]。
        /// 下标取 catalog 的当前索引 (下拉项也是这个索引), 设备失效时保留无编号的友好名。
        /// </summary>
        internal string CalibLaneDisplayName(string id)
        {
            string name = DevNameFor(id);
            int idx = catalog == null ? -1 : FindIdxById(id);
            return idx >= 0 ? "[" + idx + "] " + name : name;
        }

        string DescribeCards()
        {
            var parts = new List<string>();
            for (int i = 0; i < models.Count; i++)
                parts.Add(CardRole(models[i]) + "→" + DevNameFor(models[i].DeviceId));
            return string.Join(" ", parts.ToArray());
        }

        // ==================== 合并与行数 ====================

        /// <summary>
        /// 模型规范化: 同设备的多张卡片合并成一张多声道卡片 + 校正多声道卡片的行数。
        /// <returns>true = 卡片集合/形态变了, 调用方需要重建界面。</returns>
        /// </summary>
        bool NormalizeModels()
        {
            if (normalizing) return false;
            normalizing = true;
            try
            {
                bool changed = false;

                // 1. 行数: 多声道卡片 = 该设备物理声道数, 单声道卡片 = 1 行
                for (int i = 0; i < models.Count; i++)
                    if (EnsureSlots(models[i])) changed = true;

                // 2. 合并同设备。合并前先记下哪几台设备是重复的 —— 只有它们的主音量需要重新取初值
                var dup = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < models.Count; i++)
                {
                    string d = models[i].DeviceId ?? "";
                    if (d.Length > 0 && !seen.Add(d) && !dup.Contains(d)) dup.Add(d);
                }

                int merged = LaneRouting.MergeSameDevice(models, EndpointVolumeAvailable);
                if (merged > 0)
                {
                    changed = true;
                    for (int i = 0; i < models.Count; i++)
                    {
                        if (!models[i].Multi || !dup.Contains(models[i].DeviceId ?? "")) continue;
                        string devId = models[i].DeviceId ?? "";
                        EnsureSlots(models[i]);
                        if (EndpointVolumeAvailable(devId))
                        {
                            // 端点可用 → 主音量接管设备端点，取端点当前值保证"合并不改变响度"
                            int before = models[i].Volume;
                            models[i].Volume = ReadEndpointPercent(devId, before);
                            models[i].Mute = false;
                            Log("[输出] " + DevNameFor(devId) + " 的主音量取端点当前值 " +
                                models[i].Volume + "%（合并前 " + before + "%，设备端点音量从此由这张卡片控制）");
                        }
                        else
                        {
                            // F-08: 端点不可用 → 各卡主音量(含静音)已在 MergeInto 折进对应行增益,
                            // 主音量已是中性的 100/Mute=false, 不能再读端点也不再覆盖, 否则静音路会突然发声。
                            Log("[输出] " + DevNameFor(devId) +
                                " 端点音量不可用，各卡音量（含静音）已折进各自声道行增益，合并响度无损");
                        }
                    }
                    Log("[输出] 同设备的多张卡片已合并为多声道卡片: " + DescribeCards());
                }

                if (changed) RebuildLanes();
                return changed;
            }
            finally { normalizing = false; }
        }

        /// <summary>
        /// 行数对齐: 多声道卡片 = 该设备物理声道数 (读不到按规格声道数), 单声道卡片 = 1 行。
        /// <returns>true = 行数变了。</returns>
        /// </summary>
        bool EnsureSlots(OutputCardModel m)
        {
            // 用户点「+」「−」改过行数就以那个为准; 没改过才按设备物理声道数自动补齐。
            int want = m.Multi
                ? (m.RowCountOverride > 0
                    ? Math.Min(Infrastructure.LaneSettingsCodec.MaxSlotsPerCard, m.RowCountOverride)
                    : DeviceChannelCount(m.DeviceId))
                : 1;
            bool changed = false;
            if (m.Slots.Count > want)
            {
                int dropped = 0;
                for (int i = want; i < m.Slots.Count; i++)
                    if (!string.IsNullOrEmpty(m.Slots[i].ChannelKey)) dropped++;
                m.Slots.RemoveRange(want, m.Slots.Count - want);
                if (dropped > 0)
                    Log("[输出] " + DevNameFor(m.DeviceId) + " 的可用声道减少，丢弃了 " + dropped + " 个多声道行");
                changed = true;
            }
            while (m.Slots.Count < want)
            {
                m.Slots.Add(new ChannelSlot { ChannelKey = NextFreeChannelKey(m), Volume = 100 });
                changed = true;
            }
            return changed;
        }

        /// <summary>该设备能用的物理声道数 (读不到就按当前规格的声道数)。</summary>
        int DeviceChannelCount(string deviceId)
        {
            int n = EndpointChannels(deviceId);
            if (n <= 0) n = CurrentSpecChannels().Count;
            return Math.Max(1, Math.Min(8, n));
        }

        /// <summary>卡片里下一个还没用到的规格声道; 用完了返回 "" (空行)。</summary>
        string NextFreeChannelKey(OutputCardModel m)
        {
            var chans = CurrentSpecChannels();
            for (int i = 0; i < chans.Count; i++)
            {
                bool used = false;
                for (int k = 0; k < m.Slots.Count; k++)
                    if (m.Slots[k].ChannelKey == chans[i].Key) { used = true; break; }
                if (!used) return chans[i].Key;
            }
            return "";
        }

        /// <summary>读某设备端点当前音量 (合并卡片时给主音量取初值)。失败返回 fallback。</summary>
        int ReadEndpointPercent(string deviceId, int fallback)
        {
            if (catalog == null || string.IsNullOrEmpty(deviceId)) return fallback;
            MMDevice d = null;
            EndpointVolumeBinding b = null;
            try
            {
                d = catalog.Open(deviceId);
                if (d == null) return fallback;
                b = new EndpointVolumeBinding(d, "读取", Log);
                return b.IsValid ? Math.Max(0, Math.Min(100, (int)Math.Round(b.ReadVolume() * 100))) : fallback;
            }
            catch { return fallback; }
            finally
            {
                // EndpointVolumeBinding 自己释放它持有的 MMDevice; 绑定没建起来才由这里释放
                if (b != null) { try { b.Dispose(); } catch { } }
                else if (d != null) { try { d.Dispose(); } catch { } }
            }
        }

        /// <summary>
        /// 声道键必须落在当前规格里。force=true 时按顺序重排 (换规格用), 规格声道用完之后的行置空。
        /// </summary>
        void ReassignLanesToSpec(bool force)
        {
            var chans = CurrentSpecChannels();
            if (chans.Count == 0) return;
            var used = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < models.Count; i++)
            {
                OutputCardModel m = models[i];
                int n = Math.Max(1, m.Slots.Count);
                for (int s = 0; s < n; s++)
                {
                    if (s >= m.Slots.Count) m.Slots.Add(new ChannelSlot());
                    ChannelSlot slot = m.Slots[s];
                    bool ok = false;
                    for (int k = 0; k < chans.Count; k++)
                        if (chans[k].Key == slot.ChannelKey) { ok = true; break; }
                    if (!force && ok) { used.Add(slot.ChannelKey); continue; }

                    string next = "";
                    for (int k = 0; k < chans.Count; k++)
                        if (!used.Contains(chans[k].Key)) { next = chans[k].Key; break; }
                    // 单声道卡片不能没有声道 (否则整张卡不出声), 规格排完了就复用第一个
                    if (next.Length == 0 && !m.Multi) next = chans[0].Key;
                    slot.ChannelKey = next;
                    if (next.Length > 0) used.Add(next);
                }
            }
        }

        void RebuildCards()
        {
            for (int i = 0; i < cards.Count; i++)
            {
                cards[i].Changed -= OnCardChanged;
                cards[i].VolumeScrolled -= OnCardVolumeScrolled;
                cards[i].RemoveRequested -= OnCardRemoveRequested;
                cards[i].AddRowRequested -= OnCardAddRowRequested;
                cards[i].RemoveRowRequested -= OnCardRemoveRowRequested;
                cards[i].ShapeBlocked -= OnCardShapeBlocked;
                cardHost.Controls.Remove(cards[i]);
                cards[i].Dispose();
            }
            cards.Clear();

            var chans = CurrentSpecChannels();
            var devTexts = new List<string>();
            for (int i = 0; i < Devices.Count; i++) devTexts.Add("[" + i + "] " + Devices[i].FriendlyName);

            // 新建卡片先按"当前卡片数"该有的栅格摆好, 免得先按满宽建再被 FitCardWidths 挤一次
            int gridCols, gridW;
            ComputeCardGrid(models.Count, out gridCols, out gridW);
            var gridMargin = new Padding(0, 0, gridCols > 1 ? CardGrid.GapX : 0, OutputCardControl.CardGap);

            for (int i = 0; i < models.Count; i++)
            {
                OutputCardModel m = models[i];
                var card = new OutputCardControl(m);
                SetCardDeviceSelection(card, m, devTexts);
                card.SetChannels(chans);
                // 行控件要先建出来, SyncFromModel 才填得进值
                card.SetMulti(m.Multi, m.Multi ? m.Slots.Count : 0, chans);
                card.SyncFromModel(chans);
                card.Changed += OnCardChanged;
                card.VolumeScrolled += OnCardVolumeScrolled;
                card.RemoveRequested += OnCardRemoveRequested;
                card.AddRowRequested += OnCardAddRowRequested;
                card.RemoveRowRequested += OnCardRemoveRowRequested;
                card.ShapeBlocked += OnCardShapeBlocked;
                // 卡片自带圆角外框: 竖向靠紧 (间隙 = Margin.Bottom), 横向留 CardGrid.GapX 供换列
                card.Margin = gridMargin;
                card.Width = gridW;
                cardHost.Controls.Add(card);
                cards.Add(card);
            }
            // 逐个加入过程中滚动条可能刚好切换, 统一再拉一次;
            // 滚动条的最终显隐要等布局跑完, 故再用 BeginInvoke 兜一次。
            lastCardCols = -1;                      // 卡片是新控件: 强制重排一次
            FitCardWidths();
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke((Action)FitCardWidths);
            ApplyUiLock();          // 新建的卡片要继承当前锁定状态(运行中/启动中)
            RefreshSpecBadges();
        }

        /// <summary>
        /// 分隔条拖动不设上限 (`Panel1MinSize = Panel2MinSize = 0`), 两个面板都能被拖到没有;
        /// 但**窗口整体变矮**时不能把内容区缩没: 一旦内容区被压到 284 以下 (界面上只剩日志),
        /// 就把它拽回 284。只在"高度变小"时触发, 用户主动往上拖分隔条不受这条规则干扰。
        /// </summary>
        void KeepContentOnShrink()
        {
            if (splitContainer == null) return;
            int h = splitContainer.Height;
            bool shrinking = lastSplitH > 0 && h < lastSplitH;
            lastSplitH = h;
            if (!shrinking) return;

            const int minContent = 284;
            int dist = splitContainer.SplitterDistance;
            if (dist >= minContent) return;
            int maxDist = h - splitContainer.Panel2MinSize - splitContainer.SplitterWidth;
            if (maxDist <= dist) return;                 // 窗口矮到连内容区都放不下: 只能这样
            int want = Math.Min(minContent, maxDist);
            if (want <= dist) return;
            try { splitContainer.SplitterDistance = want; } catch { }
        }

        /// <summary>
        /// 日志圆角壳按日志面板的实时尺寸摆放: 左右下三边留白一致 (各 8 设计像素, 用户要求
        /// "左右下留白要一致, 且小一点" —— 原来左/右 15、下 8 不一致), 顶部让出标题行 30。
        /// 拖分隔条改日志区高度时同步跟随 (日志框嵌在壳内, 由壳自己摆)。
        /// </summary>
        void LayoutLogPanel()
        {
            if (logShell == null || splitContainer == null) return;
            Size cs = splitContainer.Panel2.ClientSize;
            // 尺寸没变就别再 SetBounds: 拖分隔条时这个回调每帧都来,
            // 每次都改一次 bounds 会连带整块日志框重排重画。
            if (cs == lastLogPanelSize) return;
            lastLogPanelSize = cs;
            int m = Dpi.S(8);                                          // 左右下统一留白
            int w = Math.Max(Dpi.S(120), cs.Width - m * 2);
            // 高下限设 0: 分隔条现在可以一路把日志区压到没有, 日志框跟着缩到 0 而不是留着
            // 40px 高度溢出到面板外面 (Panel 会裁剪, 但多出来的高度仍会参与滚动条计算)
            // 批103: 标题行由 30 加高到 33 设计px —— 水位壳/清除日志按钮增高到延迟壳后,
            // 原 30 行里上下只剩 3px, 用户要求上留白增大一倍 (→6px); 行高补 3px,
            // 下留白仍是 3px, 日志框跟着下移, 不会被按钮压住。
            int headerH = Dpi.S(33);
            int h = Math.Max(0, cs.Height - headerH - m);
            logShell.SetBounds(m, headerH, w, h);
        }

        /// <summary>
        /// 增益/主音量两行的自适应布局 (与输出卡片里的音量条同理): 滑条右端跟着面板宽度走,
        /// 右起固定为 [百分比][8][滑条], 行首是 22px 图标 (增益=推子, 主音量=喇叭)。
        /// <para>主音量行行首换成喇叭按钮 (点一下 = 主静音), 原来右侧那个独立的「静音」勾选框
        /// 随之前删掉, 滑条因此比增益行多出 ~66px 的可用长度 —— 但这儿刻意**不给两行不同的长度**:
        /// 滑条左端仍钉在 78 (与「增益:」标签右缘同列), 右端都收到百分比左边 8px,
        /// 两条滑条等长、两个百分比竖向对齐, 改音量时不至于看错行。</para>
        /// </summary>
        void LayoutVolumeRows()
        {
            if (volMaster == null || btnMuteMaster == null) return;
            Control host = volMaster.Parent;
            if (host == null) return;

            int panelW = host.ClientSize.Width;
            // 宽度没变 (改高度/拖分隔条也会走到这里) → 摆出来的结果不会变, 直接跳过
            if (panelW == lastVolPanelW) return;
            lastVolPanelW = panelW;
            int leftEdge = Dpi.S(45);   // 滑条左端: 两行共用一个起点, 图标都在 x=15..37, 右侧留 8px 就贴上
            int rightEdge = Dpi.S(10);  // 右端留白, 与卡片区/日志框右缘一致
            int pctW = lblVolMaster.Width;

            int pctX = panelW - rightEdge - pctW;
            int volW = Math.Max(Dpi.S(120), pctX - Dpi.S(8) - leftEdge);

            volGain.SetBounds(leftEdge, Dpi.S(52), volW, Dpi.S(20));
            lblVolGain.Location = new Point(pctX, Dpi.S(52));
            volMaster.SetBounds(leftEdge, Dpi.S(86), volW, Dpi.S(20));
            lblVolMaster.Location = new Point(pctX, Dpi.S(86));
        }

        /// <summary>AutoSize 控件取宽: 用 PreferredSize (不依赖当前布局), 构造期也能算准。</summary>
        static int PreferredW(Control c)
        {
            return c.AutoSize ? c.PreferredSize.Width : c.Width;
        }

        /// <summary>
        /// 顶部三行 (捕获+开始分流 / 规格 / 声道标注) 与卡片区宽度的自适应布局。
        /// <para>原本是按 600 宽硬编码的固定坐标 (刷新设备右缘 489、添加输出 574),
        /// 窗口缩到 500 宽 (客户区约 484) 时右侧控件会被挤出客户区截断。
        /// 这里改为「右侧控件贴面板右缘、左侧贴左缘、中间下拉居中」, 任意宽度都不越界。</para>
        /// <para>缓冲档位 / 时钟校正 / 捕获消音 / 关闭行为 / 延迟校准 已迁入设置页,
        /// 不再参与这里的布局。</para>
        /// <para>设置齿轮也已搬去标题栏 (见 MainForm.LayoutCaption) —— 第一行不再有它。</para>
        /// <para>「开始分流」搬进第一行 (用户指定)。第一行现为三个独立控件 (用户指定拆开组合壳):
        /// 刷新按钮贴左、开始按钮贴右 (两者同尺寸 30 设计像素), 设备下拉吃掉两者之间的
        /// 全部空地 —— 不影响旁边按钮的前提下最宽、随窗口自适应 (用户指定), 两侧各留一道等宽的缝。</para>
        /// </summary>
        void LayoutTopRows()
        {
            if (cmbDefault == null || btnRefresh == null || btnAddOutput == null) return;
            if (btnStart == null || cmbSpec == null) return;
            Control host = btnStart.Parent;
            if (host == null) return;

            Size panelSize = host.ClientSize;
            if (panelSize == lastTopPanelSize) return;   // 尺寸没变就不重排 (拖分隔条会频繁触发)
            lastTopPanelSize = panelSize;
            int panelW = panelSize.Width;
            int rightEdge = Dpi.S(10);              // 与卡片区左/右缘一致的留白
            int leftEdge = rightEdge;               // 用户批86: 左右留白一致 —— 规格下拉/刷新按钮
                                                    // 与卡片区壳左缘同列, 右侧按钮与壳右缘同列
            int gap = Dpi.S(8);

            // —— 第 1 行: [刷新] [捕获下拉] [开始分流] 三个独立控件 ——
            // 两个按钮同尺寸 (30 设计像素, 比行高 26 大一圈: 图标是这一行的主操作, 大一号才压得住),
            // 各自贴左右缘并垂直居中于行; 下拉**吃掉两按钮之间的全部空地** (用户指定:
            // 不影响旁边两个按钮的前提下最宽、自适应), 左右各留一道等宽的缝 → 自然居中、间距对称。
            int rowTop = Dpi.S(6);
            int rowH = OutputCardControl.RowControlHeight;
            btnRefresh.Left = leftEdge;
            btnRefresh.Top = rowTop + (rowH - btnRefresh.Height) / 2;
            btnStart.Top = rowTop + (rowH - btnStart.Height) / 2;
            btnStart.Left = Math.Max(btnRefresh.Right + gap, panelW - rightEdge - btnStart.Width);

            int cmbW = Math.Max(Dpi.S(40), btnStart.Left - gap - (btnRefresh.Right + gap));
            if (cmbDefault.Width != cmbW) cmbDefault.Width = cmbW;
            cmbDefault.Left = btnRefresh.Right + gap;   // 两侧缝都是 gap → 居中且对称
            cmbDefault.Top = rowTop + (rowH - cmbDefault.Height) / 2;

            // —— 第 2 行: [规格下拉] 贴左, [添加设备] 贴右, 中间空地归「声道标注」或「运行状态字」 ——
            // 规格标签已删, 下拉自己说明是什么: 它当行首读起来才顺, 空出来的右端留给「添加设备」。
            // 标注与状态字**互相替换** (用户指定: 开始分流后状态字替换掉标注), 谁在场谁居中。
            cmbSpec.Left = leftEdge;
            btnAddOutput.Left = Math.Max(cmbSpec.Right + gap, panelW - rightEdge - btnAddOutput.Width);
            if (lblRunState != null && lblRunState.Visible) PlaceRunStateLabel();

            // —— 第 3 行 (声道名 + 角标): 单独一行水平居中 ——
            CenterSpecBadges();

            // —— 卡片区壳: 宽高都跟面板走, 左右留白对称 (用户批85: 卡片区要居中) ——
            // 原来左 15 / 右 10 不对称, 且原生竖滚动条出现时再从右侧吃掉一条 → 更歪。
            // 现在壳左右各 rightEdge(10), 原生条被壳裁掉、自绘细条落进右侧留白带里;
            // 卡片栅格在壳内由 FitCardWidths 动态居中 (Padding.Left)。
            // 改尺寸会触发壳 Resize → Recalc → FitCardWidths 重排卡片。
            if (cardShell != null)
            {
                int cLeft = Dpi.S(10);
                if (cardShell.Left != cLeft) cardShell.Left = cLeft;
                int cw = Math.Max(Dpi.S(200), panelW - cLeft - rightEdge);
                int chh = Math.Max(0, panelSize.Height - cardShell.Top - Dpi.S(4));
                if (cardShell.Width != cw || cardShell.Height != chh)
                    cardShell.Size = new Size(cw, chh);
            }
        }

        /// <summary>
        /// 批156: 造一枚筛选徽章 (⊗/⚠/ⓘ + 计数)。无边框自绘小按钮 (用户要求):
        /// 未选中灰字透明底, 选中语义色着字 + 浅衬底 (见 <see cref="LogBadgeButton"/>)。
        /// 位置 (跟在「日志」标题右边) 与等高垂直居中由 AlignLogHeaderRow() 摆。
        /// </summary>
        LogBadgeButton MakeLogBadge(string icon, Color selColor)
        {
            return new LogBadgeButton
            {
                GlyphIcon = icon,
                SelColor = selColor,
                // 批238: 放大到原尺寸 (批237 的 1.5 倍) —— 关紧凑, 数字回 11F、图标盒回 17。
                Compact = false,                // 批237 曾 true (缩到 2/3)
                Width = Dpi.S(56)               // 批237 曾 Dpi.S(38) ≈ 56×2/3
                // 位置由 AlignLogHeaderRow() 在壳内横排; 壳 (badgeShell) 负责圆角描边
            };
        }

        /// <summary>批156: 缓存入列 + 计数 + 超限丢最旧 (计数同步减) + 刷新徽章文案。</summary>
        void AddLogCache(string ui, LogTextBox.LogKind kind)
        {
            logLines.Add(new LogCacheEntry { Text = ui, Kind = kind });
            switch (kind)
            {
                case LogTextBox.LogKind.Error: cntError++; break;
                case LogTextBox.LogKind.Warning: cntWarning++; break;
                case LogTextBox.LogKind.Hint: cntHint++; break;
            }
            if (logLines.Count > LogCacheMax)
            {
                LogCacheEntry old = logLines[0];
                logLines.RemoveAt(0);
                switch (old.Kind)
                {
                    case LogTextBox.LogKind.Error: if (cntError > 0) cntError--; break;
                    case LogTextBox.LogKind.Warning: if (cntWarning > 0) cntWarning--; break;
                    case LogTextBox.LogKind.Hint: if (cntHint > 0) cntHint--; break;
                }
            }
            UpdateLogBadges();
        }

        /// <summary>批156: 三枚徽章的计数 (图标两倍大字号 + 计数小字号, 见 LogBadgeButton)。
        /// 计数位数变化会改变段宽 → 布局校正跟一步 (AlignLogHeaderRow 内部有变化才动的守卫)。</summary>
        void UpdateLogBadges()
        {
            if (btnFilterError != null) btnFilterError.Count = cntError;
            if (btnFilterWarning != null) btnFilterWarning.Count = cntWarning;
            if (btnFilterHint != null) btnFilterHint.Count = cntHint;
            AlignLogHeaderRow();
        }

        /// <summary>
        /// 批156: 点击徽章切换筛选。再点已选中的 → 取消筛选恢复正常显示全部;
        /// 点另一枚 → 互斥切换。内容一律按缓存重填 (RichTextBox 无法按类型删行)。
        /// </summary>
        void ToggleLogFilter(LogTextBox.LogKind kind)
        {
            activeFilter = activeFilter == kind ? (LogTextBox.LogKind?)null : kind;
            UpdateLogFilterBadges();
            RebuildLogView();
        }

        /// <summary>批156: 徽章选中效果 —— 选中段的图标/数字翻语义色。批156b: 选中效果
        /// 不再波及壳描边 (用户要求), 外框恒为统一浅灰。</summary>
        void UpdateLogFilterBadges()
        {
            SetBadgeSelected(btnFilterError, LogTextBox.LogKind.Error);
            SetBadgeSelected(btnFilterWarning, LogTextBox.LogKind.Warning);
            SetBadgeSelected(btnFilterHint, LogTextBox.LogKind.Hint);
        }

        void SetBadgeSelected(LogBadgeButton b, LogTextBox.LogKind kind)
        {
            if (b == null) return;
            b.Selected = activeFilter == kind;
        }

        /// <summary>批156: 按当前筛选态从行缓存重填日志框 (保持原色), 重填后滚到底。</summary>
        void RebuildLogView()
        {
            txtLog.Clear();
            foreach (LogCacheEntry e2 in logLines)
            {
                if (activeFilter != null && e2.Kind != activeFilter) continue;
                txtLog.AppendColored(e2.Text + "\r\n\r\n", LogTextBox.ColorOf(e2.Kind));
            }
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.ScrollToCaret();
        }

        /// <summary>
        /// 日志面板标题行: 右侧 [水位 N 秒 圆角壳] [清除日志] 整组贴右缘 (与内容框右缘
        /// 同一列), 窗口窄时不会把「清除日志」挤出面板。左侧「日志」标题固定不动。
        /// 垂直方向 (等高/居中) 由 <see cref="AlignLogHeaderRow"/> 负责。
        /// </summary>
        void LayoutLogHeader()
        {
            if (btnClearLog == null || nudWaterShell == null) return;
            Control host = btnClearLog.Parent;
            if (host == null) return;
            AlignLogHeaderRow();

            int panelW = host.ClientSize.Width;
            if (panelW == lastLogHeaderW) return;
            lastLogHeaderW = panelW;
            int rightEdge = Dpi.S(8);   // 与日志圆角壳右缘同一列 (壳左右下留白一致各 8)
            int gap = Dpi.S(6);

            btnClearLog.Left = panelW - rightEdge - btnClearLog.Width;
            nudWaterShell.Left = btnClearLog.Left - gap - nudWaterShell.Width;
        }

        /// <summary>
        /// 标题行垂直对齐 (用户要求水位壳与清除日志按钮视觉等高): 按钮高度取壳高,
        /// 标题行高 33 设计px; 壳/按钮上留白翻倍 (3→6px@125%), 下留白仍 3px;
        /// 「日志」标题仍在原 30px 行的位置居中, 左缘与内容框对齐。
        /// 壳高在字体定型后的 Recalc 才到位 → 挂在壳的 SizeChanged 上反复校正。
        /// </summary>
        void AlignLogHeaderRow()
        {
            if (nudWaterShell == null || btnClearLog == null || nudWaterShell.Parent == null) return;
            int h = nudWaterShell.Height;
            if (btnClearLog.Height != h) btnClearLog.Height = h;
            // 批103: 原 30 设计px 行里居中得到上留白 = (30-h)/2 = 3px (125%);
            // 用户要求水位壳/清除日志按钮的上留白增大一倍 → 6px。标题行同步加高 3px,
            // 下留白仍是 3px, 日志框顶边由 LayoutLogPanel 跟着下移, 不会与按钮贴边。
            // 批238: 尺寸恢复到原 26 设计px, 撤掉批237 的紧凑居中分支, 回到原公式
            // (30-26)/2*2=4 —— 紧凑分支判断依赖"高度≤专属常量", 常量回 26 后会恒真误判, 故移除。
            int y = (Dpi.S(30) - h) / 2 * 2;
            if (nudWaterShell.Top != y) nudWaterShell.Top = y;
            if (btnClearLog.Top != y) btnClearLog.Top = y;
            if (lblLogTitle != null)
            {
                if (lblLogTitle.Left != Dpi.S(8)) lblLogTitle.Left = Dpi.S(8);
                // 批156c: 标题字号 16.5F (1.5 倍) 后比壳还高, 直接在整条 33 设计px 标题行内
                // 居中 (原来在 30 基准行里居中, 大字会贴顶)。
                int ty = (Dpi.S(33) - lblLogTitle.Height) / 2;
                if (lblLogTitle.Top != ty) lblLogTitle.Top = ty;
                // 批156: 单枚圆角壳 (badgeShell) 装三枚徽章段, 跟在标题右边, 与水位壳/
                // 清除日志等高垂直居中。段宽按各自内容 (PreferredWidth) 贴紧排布 ——
                // 用户要求「三段距离在不出现显示异常的情况下缩到最小」, 不再固定等宽;
                // 只有位数变化导致段宽变化时才 SetBounds, 避免每条日志都重排。
                if (badgeShell != null)
                {
                    LogBadgeButton[] segs = new LogBadgeButton[] { btnFilterError, btnFilterWarning, btnFilterHint };
                    using (Graphics g = badgeShell.CreateGraphics())
                    {
                        int x = 1, total = 2;
                        foreach (LogBadgeButton b in segs)
                        {
                            if (b == null) continue;
                            // 批238: 尺寸恢复原值, 徽章下限回到原 28 (批237 紧凑时曾 28×2/3≈19)
                            int w = Math.Max(Dpi.S(28), b.PreferredWidth(g));
                            total += w;
                            if (b.Width != w || b.Left != x || b.Top != 1 || b.Height != h - 2)
                                b.SetBounds(x, 1, w, h - 2);
                            x += w;
                        }
                        if (badgeShell.Width != total) badgeShell.Width = total;
                    }
                    if (badgeShell.Height != h) badgeShell.Height = h;
                    if (badgeShell.Top != y) badgeShell.Top = y;
                    if (badgeShell.Left != lblLogTitle.Right + Dpi.S(6))
                        badgeShell.Left = lblLogTitle.Right + Dpi.S(6);
                }
            }
        }

        /// <summary>
        /// 算卡片栅格: 列数 + 每张卡片的宽度。
        /// <para>列数按"基准宽度的整数倍"跳档: 可视宽到 2×基准才铺第 2 列、到 3×基准才铺第 3 列。
        /// 因为余量摊进卡片宽度, 实际卡片宽度始终落在 [基准, 基准+间距] 这个窄区间里,
        /// 所以换列时滑条长度只变化几像素, 不会有"窗口宽一点、滑条就长一截"的拉扯感。</para>
        /// <para>可视宽取壳的裁剪值 (<see cref="CardScrollShell.ContentWidth"/>): 原生竖条
        /// 已被壳裁掉、自绘细条落在留白带里, 可视宽不再随原生条显隐跳动 —— 旧版"预测竖条
        /// 出现就扣宽重算"那一轮不再需要。</para>
        /// </summary>
        void ComputeCardGrid(int count, out int cols, out int width)
        {
            if (cardShell == null)
            {
                cols = 1;
                width = OutputCardControl.CardWidth;
                return;
            }

            // 可视宽用壳的稳定值: 原生竖滚动条已被壳裁掉 (自绘细条在留白带里),
            // ClientSize 不再随条的显隐跳动 —— 也不再需要"预测竖条出现、扣宽重算"那一轮。
            // Padding.Left 是栅格居中量 (ApplyCardWidths 设), 不从可视宽里扣 —— 扣了会
            // 与居中量互相喂, 每轮缩一点收敛不到头。
            int full = Math.Max(0, cardShell.ContentWidth);
            if (full <= 0) { cols = 1; width = OutputCardControl.CardWidth; return; }

            CardGrid.Columns(full, count, OutputCardControl.CardWidth, out cols, out width);
        }

        int CardCountForGrid()
        {
            if (cards != null && cards.Count > 0) return cards.Count;
            return models != null ? models.Count : 0;
        }

        /// <summary>第 i 张卡片的实际高度 (还没建出来时按模型推算, 与 SetMulti 的公式一致)。</summary>
        int CardHeightAt(int i)
        {
            if (cards != null && i < cards.Count) return cards[i].Height;
            if (models != null && i < models.Count)
                return OutputCardControl.HeightFor(models[i].Multi ? Math.Max(1, models[i].Slots.Count) : 0);
            return OutputCardControl.CardHeight;
        }

        /// <summary>
        /// 按这个列数摆完, 内容会不会比可视区高 (即竖滚动条会不会出现)。
        /// 行高取该行最高的一张卡片, 与 FlowLayoutPanel 的排法一致。
        /// </summary>
        bool NeedVScroll(int cols)
        {
            int n = CardCountForGrid();
            if (n == 0 || cardHost == null) return false;
            // 卡片高度只有 UI 知道 (已建出来的量 Height, 没建的按模型推算), 这里收集成数组
            // 交给 Model 层的纯函数去算 —— 栅格规则因此能被 --selftest 覆盖。
            var heights = new int[n];
            for (int i = 0; i < n; i++) heights[i] = CardHeightAt(i);
            return CardGrid.NeedsVScroll(n, cols, heights, cardHost.Padding.Vertical,
                                         cardHost.ClientSize.Height, OutputCardControl.CardGap);
        }

        bool fitAgain;           // 本轮摆完又触发布局 → 需要再收敛一次

        /// <summary>
        /// 按当前可视宽度摆卡片: 统一宽度 + 横向间距。
        /// 不逐张算宽度: 卡片是逐个加进 FlowLayoutPanel 的, 滚动条可能在中途出现/消失,
        /// 后建的卡片量到的可视宽度就比前面的大一个滚动条宽 (17px), 于是滑条长度对不齐。
        /// <para>改宽度本身会触发容器重新布局, 布局又会改滚动条 → 再发 ClientSizeChanged。
        /// 以前那一次回调被重入保护直接丢掉, 于是"竖条出现了、卡片还是旧宽度"这一版就留在屏幕上
        /// (横条就是这么来的)。这里改成: 被丢掉的那次记个待办, 本轮回手后再收敛一遍。</para>
        /// </summary>
        void FitCardWidths()
        {
            if (cards == null || cards.Count == 0) return;
            if (fittingWidths) { fitAgain = true; return; }
            fittingWidths = true;
            try
            {
                int guard = 0;
                do
                {
                    fitAgain = false;
                    ApplyCardWidths();
                }
                while (fitAgain && ++guard < 4);
            }
            finally { fittingWidths = false; }
        }

        void ApplyCardWidths()
        {
            int cols, w;
            ComputeCardGrid(cards.Count, out cols, out w);

            // 可视宽 = 壳裁剪后的稳定值; 卡片行总宽 (不含每张卡片右侧的换行间距)
            int full = cardShell != null ? cardShell.ContentWidth : cardHost.ClientSize.Width;
            // 兜底: 卡片绝不比可视区宽 (宽到连 HardMinW 都排不下时才听任横向滚动, 批94:
            // 挤压带 [HardMinW, MinW) 内贴可视宽 —— 用户窗口比 MinW 窄十几像素就冒横条)
            if (full >= CardGrid.HardMinW && w > full) w = full;

            // 单列不留右侧间距: 那段 10px 会被算进内容宽度, 宽度已 = 可视宽时
            // 正好顶出一根横向滚动条 (实测 600/1000/1200 宽都出现过)。
            // 多列必须留, 否则 FlowLayoutPanel 的换行判断会提前一张就折行。
            int rightGap = cols > 1 ? CardGrid.GapX : 0;

            // 栅格居中 (用户批85 "输出卡片要居中"): 栅格占不满可视宽时 (单列封顶/
            // 多列除不尽), 余量对半分给左右 —— 卡片行两侧留白对称。居中量走 Padding.Left。
            // 稳妥条件: padding 后行总宽 (含换行间距) 仍不超出可视宽, 否则顶出横向滚动条
            // —— 余量不足 2 个间距时干脆不居中 (不对称量 < 一个间距, 看不出来)。
            int gridW = cols * w + (cols - 1) * CardGrid.GapX;
            int slack = Math.Max(0, full - gridW);
            int padLeft = slack >= 2 * CardGrid.GapX ? slack / 2 : 0;

            // 缩放窗口时 Resize 与 ClientSizeChanged 会连着来好几次, 下面这轮
            // SuspendLayout/ResumeLayout 是**每个子控件全量重排**, 一帧里重复跑就是缩放卡顿的主因。
            // 列数/宽度/间距/居中量都没变(改高度、滚动条开关都会走到这儿) → 直接跳过重排。
            if (cols == lastCardCols && w == lastCardW && rightGap == lastRightGap
                && cards.Count == lastCardCount && padLeft == lastCardPadLeft)
            {
                DropStaleHScroll();
                if (cardShell != null) cardShell.RefreshBar();
                return;
            }
            lastCardCols = cols;
            lastCardW = w;
            lastRightGap = rightGap;
            lastCardCount = cards.Count;
            lastCardPadLeft = padLeft;

            var margin = new Padding(0, 0, rightGap, OutputCardControl.CardGap);

            // 我们在 panel 自己的一次布局里改子控件尺寸 (ClientSizeChanged 就是在布局中发的),
            // 外面再套一层挂起/恢复, 让它在尺寸全部落定后统一重算换行与滚动条;
            // 不这么做的话它会把"内容宽"记成改之前的旧值。
            cardHost.SuspendLayout();
            try
            {
                var hostPad = cardHost.Padding;
                var wantPad = new Padding(padLeft, hostPad.Top, hostPad.Right, hostPad.Bottom);
                if (cardHost.Padding != wantPad) cardHost.Padding = wantPad;
                for (int i = 0; i < cards.Count; i++)
                {
                    // 先摆间距再改宽: 换列发生在容器重新布局时, 间距必须已经就位
                    if (cards[i].Margin != margin) cards[i].Margin = margin;
                    if (cards[i].Width != w) cards[i].Width = w;
                }
            }
            finally { cardHost.ResumeLayout(true); }

            DropStaleHScroll();
            if (cardShell != null) cardShell.RefreshBar();

            if (cols != gridLogCols)
            {
                gridLogCols = cols;
                Log("[界面] 卡片区 " + cols + " 列 × " + w + "px（可视 " + full + "px，" +
                    cards.Count + " 张卡片）");
            }
        }

        /// <summary>
        /// 竖滚动条刚出现的那一版, FlowLayoutPanel 会把"内容宽"记成卡片收窄之前的旧宽度
        /// (实测: 卡片已 542, 它仍按 559 算), 横向滚动条就此赖着不走 —— 窗口变矮时冒出横条
        /// 就是这么来的。卡片确实已经放得下时, 开关一次 AutoScroll 让它按当前内容重算滚动条。
        /// </summary>
        void DropStaleHScroll()
        {
            if (cardHost == null || !cardHost.HorizontalScroll.Visible) return;
            if (cards == null || cards.Count == 0) return;

            // 内容真的比可视区宽 (窗口窄到连最小卡片宽都排不下) → 留着横条, 否则看不全
            int need = 0;
            for (int i = 0; i < cards.Count; i++)
            {
                int r = cards[i].Width + cards[i].Margin.Horizontal;
                if (r > need) need = r;
            }
            if (need > cardHost.ClientSize.Width) return;

            Point keep = cardHost.AutoScrollPosition;
            cardHost.AutoScroll = false;
            cardHost.AutoScroll = true;
            cardHost.PerformLayout();
            cardHost.AutoScrollPosition = new Point(Math.Abs(keep.X), Math.Abs(keep.Y));
        }

        /// <summary>
        /// 「添加设备」的第一步: 弹出选择窗 (输出到哪台设备 + 负责哪个声道),
        /// 确认后按所选建卡片。不再"直接加一张默认卡片再让用户改" —— 加出来的卡片
        /// 常常带着不是本意的设备/声道, 还得删掉重来。
        /// </summary>
        void AddOutputViaDialog()
        {
            // F-24: 达上限就别弹窗了, 弹了也加不了
            if (models.Count >= Infrastructure.LaneSettingsCodec.MaxOutputCards)
            {
                Log("[输出] 已达输出卡上限 " + Infrastructure.LaneSettingsCodec.MaxOutputCards + " 张，无法继续添加");
                return;
            }
            if (Devices.Count == 0)
            {
                Log("[输出] 没有可用输出设备, 请先点「刷新设备」或接入设备");
                return;
            }

            // 设备清单与卡片设备下拉同一格式; 已被占用的设备灰显
            var texts = new string[Devices.Count];
            var ids = new string[Devices.Count];
            var used = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < models.Count; i++) used.Add(models[i].DeviceId ?? "");
            int freeIdx = -1;
            for (int i = 0; i < Devices.Count; i++)
            {
                texts[i] = "[" + i + "] " + Devices[i].FriendlyName;
                ids[i] = DeviceIdAt(i);
                if (freeIdx < 0 && !used.Contains(ids[i])) freeIdx = i;
            }

            // 声道清单与默认值: 默认接第一路还没人接的声道 (与原来的直加逻辑一致)
            var chans = CurrentSpecChannels();
            var usedKeys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < models.Count; i++)
                for (int s = 0; s < models[i].Slots.Count; s++)
                    usedKeys.Add(models[i].Slots[s].ChannelKey);
            string defaultKey = null;
            for (int i = 0; i < chans.Count; i++)
                if (!usedKeys.Contains(chans[i].Key)) { defaultKey = chans[i].Key; break; }
            if (defaultKey == null && chans.Count > 0) defaultKey = chans[0].Key;

            using (var dlg = new AddOutputDialog(texts, ids, used, freeIdx, chans, defaultKey))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                var m = new OutputCardModel { DeviceId = dlg.DeviceId };
                if (dlg.IsMulti)
                {
                    m.Multi = true;   // 行数由 NormalizeModels 按设备物理声道数补齐
                }
                else if (!string.IsNullOrEmpty(dlg.ChannelKey))
                {
                    m.Slots.Add(new ChannelSlot { ChannelKey = dlg.ChannelKey, Volume = 100 });
                }
                AddLaneCard(m);
            }
        }

        void AddLaneCard(OutputCardModel preset)
        {
            // F-24: 达到持久化上限就拒绝新增, 否则第 17 张卡本次可见、重启后静默消失
            if (models.Count >= Infrastructure.LaneSettingsCodec.MaxOutputCards)
            {
                Log("[输出] 已达输出卡上限 " + Infrastructure.LaneSettingsCodec.MaxOutputCards + " 张，无法继续添加");
                return;
            }
            var chans = CurrentSpecChannels();
            var m = preset ?? new OutputCardModel();
            if (preset == null)
            {
                // 新卡片接第一个还没人接的声道 (都有人接则接第一个)
                string key = chans.Count > 0 ? chans[0].Key : "FL";
                var usedKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < models.Count; i++)
                    for (int s = 0; s < models[i].Slots.Count; s++)
                        usedKeys.Add(models[i].Slots[s].ChannelKey);
                for (int i = 0; i < chans.Count; i++)
                    if (!usedKeys.Contains(chans[i].Key)) { key = chans[i].Key; break; }
                m.Slots.Add(new ChannelSlot { ChannelKey = key, Volume = 100 });

                // 新卡片默认接"还没被占用"的设备: 选到已被占用的设备会立刻并进那张多声道卡片,
                // 用户按"加一路"却看不到卡片变多, 容易以为坏了。设备都用完了就留空让用户自己选。
                m.DeviceId = FirstFreeDeviceId();
            }
            models.Add(m);
            NormalizeModels();
            RebuildCards();
            SaveSettings();
            Log("[输出] 新增卡片: " + (m.Slots.Count > 0 ? ChannelNameOf(m.Slots[0].ChannelKey) : "未选声道") +
                " → " + DevNameFor(m.DeviceId) + " (共 " + models.Count + " 张)");
            // 运行中加卡: 该设备可能刚接入端点音量, 归属要跟着改 (绑端点 ⇄ 混音增益)
            if (running) SyncEndpointBindingsWhileRunning();
        }

        /// <summary>还没被任何卡片占用的设备 ID (没有则返回 "")。</summary>
        string FirstFreeDeviceId()
        {
            if (catalog == null) return "";
            var used = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < models.Count; i++) used.Add(models[i].DeviceId ?? "");
            for (int i = 0; i < Devices.Count; i++)
            {
                string id = DeviceIdAt(i);
                if (!used.Contains(id)) return id;
            }
            return "";
        }

        // ==================== 设置页 ====================

        /// <summary>
        /// 交给设置弹层摆放的控件, 顺序与 <see cref="SettingsFlyout"/> 的取用顺序严格一致:
        /// 0 缓冲档位标签 / 1 缓冲档位下拉 / 2 自动时钟校正 / 3 捕获消音 / 4 关闭进托盘 / 5 延迟校准。
        /// </summary>
        internal Control[] SettingsControls()
        {
            return new Control[] { lblLatency, cmbLatency, chkDrift, chkMuteCapture, chkMinimizeToTray, btnCalibrate };
        }

        /// <summary>缓冲档位的短名 ("极低"、"极限"), 用于设置按钮的提示文案。</summary>
        string LatencyProfileShort()
        {
            string[] names = { "标准", "低", "极低", "超低", "极限" };
            int i = cmbLatency.SelectedIndex;
            if (i < 0 || i >= names.Length) i = 0;
            return names[i];
        }

        /// <summary>
        /// 「更多」图标的提示: 把已迁走的两项状态摘要出来, 主界面不必再为它们各占一行。
        /// 状态变化 (改档位 / 开关校正) 与弹层收起时都会刷新。
        /// </summary>
        void RefreshSettingsTip()
        {
            if (btnSettings == null || tipTop == null) return;
            CrossoverSettings xo = crossover ?? CrossoverSettings.Default;
            tipTop.SetToolTip(btnSettings,
                "更多\n" +
                "缓冲档位: " + LatencyProfileShort() + "\n" +
                "低音分频: " + xo.ShortText() + "\n" +
                "自动时钟校正: " + (driftMode == 0 ? "关" : "开") + "\n" +
                "关闭时收进托盘: " + (chkMinimizeToTray.Checked ? "开" : "关"));
        }

        SettingsFlyout.CrossoverCallbacks CrossoverConfigCallbacks()
        {
            return new SettingsFlyout.CrossoverCallbacks
            {
                Current = () => crossover ?? CrossoverSettings.Default,
                CanEdit = () => state != AppState.Starting && state != AppState.Stopping,
                Apply = ApplyCrossoverSettings
            };
        }

        void ApplyCrossoverSettings(CrossoverSettings next)
        {
            if (next == null) return;
            CrossoverSettings cur = crossover ?? CrossoverSettings.Default;
            if (cur.SameAs(next)) return;
            crossover = next;
            SaveSettings();
            RefreshSettingsTip();
            if (settingsFlyout != null && !settingsFlyout.IsDisposed)
                settingsFlyout.RefreshCrossoverValue();
            if (running)
            {
                ApplyRoutingHot("低音分频", true);
                Log("[设置] 低音分频已热生效: " + next.Describe());
            }
            else
            {
                Log("[设置] 低音分频: " + next.Describe());
            }
        }

        /// <summary>
        /// 打开/收起"更多"弹层。控件是"借出去再收回来"的 (见 <see cref="SettingsFlyout"/>):
        /// 搬移期间把 loadingSettings 临时置真, 避免控件换父容器 (句柄重建) 时触发
        /// SelectedIndexChanged/CheckedChanged 把中间态写进 ini, 也避免 chkDrift 的事件
        /// 在搬移途中去调引擎。
        /// <para>弹层是 AutoClose 的: 点弹层外/Esc 收起, Closed 事件里归还控件并释放。
        /// "弹层开着再点图标想收起"有个竞态 —— AutoClose 会先收掉弹层再触发本体的 Click,
        /// 没有那道时间闸就会"关掉又立刻打开" (与 RoundedCombo 同一套对策)。</para>
        /// </summary>
        void OpenSettings()
        {
            if (settingsFlyout != null)
            {
                if (settingsFlyout.Visible) settingsFlyout.Close();
                return;
            }
            // 刚被 AutoClose 收起的 250ms 内不再打开: 这次点击是"想收起", 不是"想打开"
            if (lastFlyoutAutoCloseMs > 0 && NowMs() - lastFlyoutAutoCloseMs < 250) return;

            bool prevLoading = loadingSettings;
            SettingsFlyout f = null;
            loadingSettings = true;          // 搬入阶段: 不落盘、不产生副作用
            try
            {
                f = new SettingsFlyout(SettingsControls(), SpecConfigCallbacks(), CrossoverConfigCallbacks());
                settingsFlyout = f;
            }
            finally
            {
                loadingSettings = prevLoading;
            }
            if (f == null) return;

            f.Closed += (s, e) =>
            {
                // 归还控件期间同样不许落盘 (控件换父容器, 句柄重建会重放状态事件)
                loadingSettings = true;
                try { f.ReturnControls(); }
                finally
                {
                    settingsFlyout = null;
                    loadingSettings = false;
                    RefreshSettingsTip();
                    lastFlyoutAutoCloseMs = f.LastAutoCloseMs;
                    // 释放延后一拍: 此刻还在 Closed 事件里, 立刻 Dispose 有可能打乱消息循环
                    try { BeginInvoke((Action)(() => { try { if (!f.IsDisposed) f.Dispose(); } catch { } })); }
                    catch { try { f.Dispose(); } catch { } }
                }
            };

            // 锚在图标正下方; 批107 起右缘比图标右缘再左收 8 设计px —— 浮层本身也收窄了
            // 同样的 8px, 所以左缘不动、只是右缘离开主窗口那条同色分隔线, 圆角不再接成折角。
            // 顶出屏幕时往回收。
            Point anchor = PointToScreen(new Point(
                btnSettings.Right - f.Width - Dpi.S(8), btnSettings.Bottom + Dpi.S(4)));
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            if (anchor.X < wa.Left) anchor.X = wa.Left;
            if (anchor.Y + f.Height > wa.Bottom) anchor.Y = Math.Max(wa.Top, btnSettings.Top - f.Height - Dpi.S(4));
            try { f.Show(anchor); }
            catch
            {
                // 弹出失败 (极少见): 归还控件并复位, 别留下一个借走一半的状态
                loadingSettings = true;
                try { f.ReturnControls(); } finally { settingsFlyout = null; loadingSettings = prevLoading; }
                try { f.Dispose(); } catch { }
            }
        }

        /// <summary>弹层最近一次自动收起的时刻 (NowMs 基准); 0 = 没有。</summary>
        long lastFlyoutAutoCloseMs;

        /// <summary>与 RoundedCombo/GearButton 同一套: Stopwatch 基准, 不受系统校时影响。</summary>
        static long NowMs()
        {
            return (long)(System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0
                / System.Diagnostics.Stopwatch.Frequency);
        }

        // ==================== 延迟校准 (麦克风互相关) ====================

        /// <summary>
        /// 打开延迟校准窗口。分流在跑或已停止都可以: 扫频直接向每台设备播放, 分流正在放的音乐
        /// 会叠在扫频上 —— 定位算法按"能在音乐里找扫频"设计 (全段匹配滤波 + 峰显著度),
        /// 音乐盖过扫频时会报错而不是给一个错的值。链路保持原样, 不静音、不拆流。
        /// 批159: 选「分流延迟测量」时扫频改送回环源。批162: 该模式纯测量。
        /// 批163: 该模式一次合测整条链路, 不再临时静音任何一路 (也不再需要端点静音回调)。
        /// </summary>
        void OpenLatencyCalibration()
        {
            // 校准是模态窗口: 先收起弹层 (它还借着几个控件), 否则弹层悬在校准窗后面
            if (settingsFlyout != null && settingsFlyout.Visible) settingsFlyout.Close();

            if (state == AppState.Starting)
            {
                MessageBox.Show(this,
                    "分流正在启动，请等启动完成后再校准（或先停止）。\n\n" +
                    "启动过程中链路还在建立、端点尚未稳定，这时放扫频测不出可信结果。",
                    "延迟校准", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var list = CollectCalibLanes();

            if (list.Count < 2)
            {
                MessageBox.Show(this,
                    "校准需要至少两张输出卡片、且各自绑定了不同的设备。\n\n" +
                    "当前可用设备只有 " + list.Count + " 路。",
                    "延迟校准", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // 校准必须用**实际分流时的输出缓冲档位**: 不同端点对同一缓冲请求的实际分配不同
            // (USB 声卡基本照给, 蓝牙有自己的下限), 请求值不一致 → 测出的两路差值就偏。
            int prof = cmbLatency.SelectedIndex < 0 ? 0 : cmbLatency.SelectedIndex;
            prof = Math.Max(0, Math.Min(LatencyProfiles.Length - 1, prof));
            int outMs = LatencyProfiles[prof][1];

            // 校准不需要停音乐、也不需要停分流: 扫频叠在正在播放的音频上, 定位靠全段匹配滤波。
            // 分流在跑时链路保持原样 (端点不动、缓冲不断流), 这里只是多开一个播放流。
            bool hostRunning = (state == AppState.Running) && engine != null;
            // 批159: 只有分流在跑时才拿得到回环源设备 —— 「分流延迟测量」靠它把扫频送进链路。
            // 批161: engine.CaptureId 的 getter 在 COM 对象失效/跨线程时会 catch 返回 null,
            // 导致「分流延迟测量」被误判为不可用 (明明分流在跑却提示"拿不到回环源")。
            // 改用 runCaptureId —— 启动时预置、引擎回调里只在拿到非空值时更新、断流重建时保活,
            // 是本项目认定的运行期可靠捕获设备 ID。
            string captureId = hostRunning ? runCaptureId : null;

            Log("[校准] 打开延迟校准: " + list.Count + " 路 (麦克风互相关, 输出缓冲 " + outMs + "ms" +
                (hostRunning ? ", 分流继续播放" : "") + ")");
            // 批121: 校准窗改**非模态** (Show 而不是 ShowDialog) —— 开着校准窗也能随时操作
            // 主窗口 (调延迟/开关分流/加减卡片)。字段持引用防 GC, 窗口关闭时自动清空;
            // 重复点「延迟校准」只把已开的窗口带到前台, 不再开第二份。
            if (calibForm != null && !calibForm.IsDisposed)
            {
                calibForm.Activate();
                return;
            }
            // 批151: 交主窗口外框给校准窗自己算中心 —— 不挂 owner (批128) 也能开在主窗口中间。
            // 批165: 末位回调供校准窗「刷新」重新取一份卡片快照 (表格跟着一起刷新)。
            // 批167: 再给一个运行期回环源查询 —— 先开校准窗、后启动分流是正常用法,
            // 「分流延迟测量」按下时现查当前状态, 不能用打开窗口时的旧快照。
            // 批213: 再给一个运行期捕获端采样率查询 —— 校准播放必须与真实分流输出用同一个采样率来源;
            // 分流没在跑时返回 0, 探针退回"按被测端点混音格式播放"并在结果里写明这处差异。
            // 批235 (审查 L2-1): 再给一个"测量前把端点音量写成与运行期同条件"的入口 ——
            // 停止态下端点音量已被还原, 而校准读数带的是端点真值, 不统一就会算出反向的平衡结论。
            calibForm = new LatencyCalibrationForm(list, outMs, ApplyCalibratedDelay, hostRunning, Bounds, captureId,
                CollectCalibLanes,
                delegate { return (state == AppState.Running && engine != null) ? runCaptureId : null; },
                delegate { return (state == AppState.Running && engine != null) ? engine.CaptureRate : 0; },
                ApplyCalibratedVolume,
                EnterCalibVolumeContext,
                ApplyCalibratedDelayTenth,
                delegate { return crossover ?? CrossoverSettings.Default; },
                WriteLogFileOnly,
                delegate(bool invert)
                {
                    CrossoverSettings cur = crossover ?? CrossoverSettings.Default;
                    if (!cur.Enabled || cur.InvertSubPolarity == invert) return;
                    ApplyCrossoverSettings(new CrossoverSettings(
                        cur.Enabled, cur.CutoffHz, cur.MainHpf, cur.SubsonicHpf, invert, cur.SubGainDb));
                });
            calibForm.FormClosed += delegate { calibForm = null; };
            // 批128: 不传 owner —— owned 窗口永远压在 MainForm 之上, 用户要能把它切到后面。
            // 校准窗自己 ShowInTaskbar=true, 被主窗口盖住后可从任务栏切回。
            calibForm.Show();
        }

        /// <summary>
        /// 批165: 把「当前卡片 → 待校准输出设备」的组装抽成方法: 打开窗口时用一次,
        /// 校准窗点「刷新」时再通过回调取一份新快照 (非模态下主窗口可能已经改了延迟/加减卡片)。
        /// </summary>
        List<CalibLane> CollectCalibLanes()
        {
            var list = new List<CalibLane>();
            var seen = new HashSet<string>();
            for (int i = 0; i < cards.Count; i++)
            {
                string id = SafeDeviceId(cards[i].SelectedDeviceIndex);
                if (string.IsNullOrEmpty(id)) continue;   // 未选设备 / 「已保存设备当前不可用」占位项
                if (!seen.Add(id)) continue;              // 同一台设备只测一次 (延迟本来就是设备级的)
                // 批254 (审查 B2): 同设备多卡片统一取最后一张卡片的参数，与运行期 WriteUIValuesToDevice 口径一致
                int eff = EffectiveCardIndexForDevice(id);
                if (eff < 0) eff = i;
                double curDb, maxDb;
                bool epAvail = EndpointVolumeAvailable(id);
                if (!epAvail || !EndpointVolumeLevel(id, out curDb, out maxDb))
                {
                    // 读不到就老实填 NaN —— 后续一律按"未知"处理 (不许提升、百分比标为待实测), 不猜。
                    curDb = double.NaN;
                    maxDb = 0;
                }
                int rowGainPct;
                bool rowGainInconsistent;
                LaneRouting.ResolveCalibRowGain(models, id, out rowGainPct, out rowGainInconsistent);
                list.Add(new CalibLane
                {
                    DeviceId = id,
                    Display = CalibLaneDisplayName(id),
                    CurrentDelayTenthMs = DelayUnits.FromMsExact((double)cards[eff].nudDelay.Value),
                    // 批206 (审查 P1-5): 校准必须按真实分流给这台设备的输出声道数播放,
                    // 否则链路差异 (声道数不同 → 端点分配的缓冲不同) 会被算进延迟读数。
                    OutChannels = CalibOutChannels(id),
                    // 批233/240: 平衡音量需要的三件事 —— 当前音量、它由谁承载、端点当前的**真实电平**。
                    // 承载者决定"校准读数里有没有这个衰减": 扫频直接送进端点, 绕过路由矩阵。
                    // 真实电平: 百分比↔dB 没有可靠的通用换算 (批239 实测推翻"量程线性"), 只能读设备。
                    CurrentVolumePercent = Math.Max(0, Math.Min(100, cards[eff].volTrack.Value)),
                    VolumeIsEndpoint = epAvail,
                    VolumeCurrentDb = curDb,
                    VolumeMaxDb = maxDb,
                    FineTrimDb = cards[eff].Model.FineTrimDb,
                    // 批260 (审查 D6): 带出多声道行增益状态，校准计算时补回行衰减或在行增益不一致时拒判
                    RowGainPercent = rowGainPct,
                    RowGainInconsistent = rowGainInconsistent,
                    // 批244 (审查 C3 + 2.1 分频响度): 带出静音状态与分频角色
                    Muted = CalibLaneMuted(id),
                    FilterRole = CalibLaneFilterRole(id)
                });
            }
            return list;
        }

        /// <summary>
        /// 批254 (审查 B2): 多张卡片绑定同一输出设备时，统一以最后一张卡片为准，
        /// 与运行期 WriteUIValuesToDevice 的后写生效口径一致。
        /// </summary>
        int EffectiveCardIndexForDevice(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return -1;
            for (int j = cards.Count - 1; j >= 0; j--)
            {
                if (string.Equals(SafeDeviceId(cards[j].SelectedDeviceIndex), deviceId, StringComparison.Ordinal))
                    return j;
            }
            return -1;
        }

        /// <summary>批244 (审查 C3): 某台输出设备绑定的所有卡片是否全部处于静音状态。</summary>
        bool CalibLaneMuted(string deviceId)
        {
            bool found = false;
            for (int j = 0; j < cards.Count; j++)
            {
                if (!string.Equals(SafeDeviceId(cards[j].SelectedDeviceIndex), deviceId, StringComparison.Ordinal)) continue;
                found = true;
                if (!cards[j].btnMute.Muted) return false;
            }
            return found;
        }

        /// <summary>批244: 按绑定声道判定某台输出设备在 2.1 低音管理中的分频角色。</summary>
        ChannelFilterRole CalibLaneFilterRole(string deviceId)
        {
            bool hasSub = false, hasMain = false;
            for (int j = 0; j < cards.Count && j < models.Count; j++)
            {
                if (!string.Equals(SafeDeviceId(cards[j].SelectedDeviceIndex), deviceId, StringComparison.Ordinal)) continue;
                OutputCardModel m = models[j];
                if (m == null || m.Slots == null) continue;
                for (int s = 0; s < m.Slots.Count; s++)
                {
                    string key = m.Slots[s] != null ? m.Slots[s].ChannelKey : "";
                    if (key == "LFE") hasSub = true;
                    else if (key == "FL" || key == "FR") hasMain = true;
                }
            }
            if (hasSub && !hasMain) return ChannelFilterRole.SubLpf;
            if (hasMain && !hasSub) return ChannelFilterRole.MainHpf;
            return ChannelFilterRole.Bypass;
        }

        /// <summary>
        /// 批206: 某台设备在真实分流里的输出声道数。
        /// <para>同一台设备上的多张卡片会被合并成一路 sink (同端点开两条会互抢), 那一路的
        /// <c>OutChannels</c> 就是这些卡片的行数之和 —— 校准按这个值播放才与真实输出同条件。</para>
        /// </summary>
        int CalibOutChannels(string deviceId)
        {
            int ch = 0;
            for (int j = 0; j < cards.Count; j++)
            {
                if (!string.Equals(SafeDeviceId(cards[j].SelectedDeviceIndex), deviceId, StringComparison.Ordinal)) continue;
                int rows = (j < models.Count && models[j] != null && models[j].Slots != null)
                    ? models[j].Slots.Count : 0;
                if (rows <= 0) rows = 1;      // 单声道卡片至少一行
                ch += rows;
            }
            return ch;
        }

        /// <summary>当前打开的延迟校准窗 (非模态, 批121); null = 没开。关窗时由 FormClosed 清空。</summary>
        LatencyCalibrationForm calibForm;

        /// <summary>
        /// 把校准结果写回卡片。走 nudDelay.Value → ValueChanged → OnCardChanged → SaveSettings,
        /// 与手动改延迟完全同一条路径 (含存盘与规格角标刷新), 不另开写入通道。
        /// </summary>
        void ApplyCalibratedDelay(string deviceId, int delayMs)
        {
            ApplyCalibratedDelayTenth(deviceId, delayMs * 10);
        }

        /// <summary>批242: 以 0.1 ms 精度把校准延迟写回卡片并触发热更新与落盘。</summary>
        void ApplyCalibratedDelayTenth(string deviceId, int delayTenthMs)
        {
            int clamped = DelayUnits.ClampTenthMs(delayTenthMs);
            decimal target = (decimal)(clamped / 10.0);
            for (int i = 0; i < cards.Count; i++)
            {
                OutputCardControl c = cards[i];
                if (SafeDeviceId(c.SelectedDeviceIndex) != deviceId) continue;
                if (c.nudDelay.Value != target) c.nudDelay.Value = target;
            }
            Log("[校准] " + DevNameFor(deviceId) + " 延迟 → " + DelayUnits.Format(clamped) + " ms");
        }

        /// <summary>
        /// 批233: 把校准算出的音量写回卡片。赋值 <c>volTrack.Value</c> 与用户拖滑条**同一条路径**:
        /// 端点可用 → 直接写设备端点音量; 端点不可用 → 走混音增益热更新; 两条路都会存盘。
        /// <para>同一设备可能挂多张卡片 (端点音量本来就是设备级单值), 一并写成同一个值 ——
        /// 否则 ini 里两张卡的主音量会互相打架, 下次启动按谁算都不对。</para>
        /// </summary>
        /// <summary>
        /// 批240 (审查 A1 + C1): 把校准算出的音量写回卡片, **并读回校验**; 返回实际写入的百分比, 失败 -1。
        ///
        /// <para><b>端点承载为什么要闭环</b>: 端点"百分比 ↔ dB"没有可靠的通用换算 —— 批239 实测
        /// "标量在 VolumeRange 内按 dB 线性"是错的, 偏差 14~52dB。所以这里不套任何模型:
        /// 写候选百分比 → 读回 <c>MasterVolumeLevel</c> 真实 dB → 用两点拟合的幂律修正候选,
        /// 2~4 次收敛到最接近目标电平的整数百分比。曲线形式与真实驱动不一致也照样收敛。</para>
        ///
        /// <para><b>停止态为什么要还原端点</b>: 停止态拖卡片音量只存盘、不写端点, 端点属于用户。
        /// 闭环期间为了读真实 dB 不得不写端点, 收敛后必须写回原值; 卡片百分比存盘后,
        /// 下次启动分流会按新值写进端点 —— 与停止态语义一致。</para>
        ///
        /// <para><b>运行态为什么用 volSyncing 包住</b>: 闭环期间端点音量会跳几次, 触发本程序自己的
        /// 音量通知 → <c>HandleSinkVolumeNotification</c> 会把卡片滑条改来改去并反复存盘。
        /// 抑制掉通知, 收敛后一次性写最终值。</para>
        /// </summary>
        int ApplyCalibratedVolume(string deviceId, bool endpointCarrier, int percent, double targetLevelDb)
        {
            int want = Math.Max(0, Math.Min(100, percent));
            var idx = new List<int>();
            for (int i = 0; i < cards.Count; i++)
                if (string.Equals(SafeDeviceId(cards[i].SelectedDeviceIndex), deviceId, StringComparison.Ordinal))
                    idx.Add(i);
            if (idx.Count == 0)
            {
                // 批240 (C1): 校准窗是非模态的, 用户可能已经删了那张卡片 —— 旧实现照样打日志、照样显示"已写入"。
                Log("[校准] 找不到 " + DevNameFor(deviceId) + " 的卡片，音量未写入。");
                return -1;
            }
            // 批244 (审查 C3): 已静音的设备不自动解除静音，也不悄悄覆盖其滑条。
            bool allMuted = true;
            for (int k = 0; k < idx.Count; k++)
                if (!cards[idx[k]].btnMute.Muted) { allMuted = false; break; }
            if (allMuted)
            {
                Log("[校准] " + DevNameFor(deviceId) + " 当前已静音，跳过音量写入（不自动解除静音）。");
                return -1;
            }

            // ---- 混音增益: 百分比就是精确解, 写完读回卡片值核对 ----
            if (!endpointCarrier)
            {
                for (int k = 0; k < idx.Count; k++)
                {
                    if (cards[idx[k]].volTrack.Value != want) cards[idx[k]].volTrack.Value = want;
                    cards[idx[k]].Model.Volume = want;
                    cards[idx[k]].Model.FineTrimDb = 0.0;
                }
                int back = cards[idx[0]].volTrack.Value;
                if (back != want)
                {
                    Log("[校准] " + DevNameFor(deviceId) + " 混音增益读回不一致: 写 " + want + "%，读回 " + back + "%");
                    return -1;
                }
                Log("[校准] " + DevNameFor(deviceId) + " 音量 → " + want + "%（混音增益）" +
                    (idx.Count > 1 ? "，同设备 " + idx.Count + " 张卡片一并写入" : ""));
                return want;
            }

            // ---- 端点承载: 闭环求"能落到 targetLevelDb 的整数百分比" ----
            if (catalog == null || double.IsNaN(targetLevelDb))
            {
                Log("[校准] " + DevNameFor(deviceId) + " 端点目标电平不可用，音量未写入。");
                return -1;
            }
            bool live = running && bindings != null;      // 运行态: 端点本就该跟卡片走, 不还原
            MMDevice d = null;
            EndpointVolumeBinding b = null;
            int final = -1;
            double achieved = double.NaN;
            try
            {
                d = catalog.Open(deviceId);
                if (d == null) { Log("[校准] " + DevNameFor(deviceId) + " 端点打不开，音量未写入。"); return -1; }
                b = new EndpointVolumeBinding(d, "校准", Log);   // 所有权转移, 下面不再管 d
                d = null;
                if (!b.IsValid) { Log("[校准] " + DevNameFor(deviceId) + " 端点音量接口不可用，音量未写入。"); return -1; }
                // 批246 (P1-4): 校准写入前顺带巡检端点内部左右平衡，防 Windows 隐藏平衡偏移干扰校准效果。
                double balDiff;
                string balSummary;
                b.CheckChannelBalance(out balDiff, out balSummary);

                float orig = b.ReadVolume();
                double d0;
                if (!b.ReadLevelDb(out d0)) { Log("[校准] " + DevNameFor(deviceId) + " 读不到端点电平，音量未写入。"); return -1; }

                bool prevSync = volSyncing;
                volSyncing = true;      // 抑制本程序自己的音量通知, 免得卡片滑条跟着跳、反复存盘
                try
                {
                    double k = double.NaN;
                    double k0;
                    if (LatencyCalibrationForm.FitEndpointCurveK(orig, d0, out k0)) k = k0;
                    int cand = want;
                    int best = -1;
                    int lastWritten = -1;
                    double bestErr = double.MaxValue;
                    for (int iter = 0; iter < 6; iter++)
                    {
                        if (!b.WriteVolume(cand / 100f)) break;
                        lastWritten = cand;
                        double got;
                        if (!b.ReadLevelDb(out got)) break;
                        double err = Math.Abs(got - targetLevelDb);
                        if (err < bestErr)
                        {
                            bestErr = err;
                            best = cand;
                            achieved = got;
                        }
                        // 已经落进该设备一个百分点的真实步长内 → 再调也只是换一格, 收手。
                        double tol = Math.Max(LatencyCalibrationForm.VolumeMatchToleranceDb,
                            LatencyCalibrationForm.StepDbAt(cand, true, k));
                        if (err <= tol) break;
                        // 用刚读到的这一点重新拟合曲线, 再算下一个候选 (割线式的"写→读→修正")。
                        double k1;
                        if (!LatencyCalibrationForm.FitEndpointCurveK(cand / 100.0, got, out k1)) break;
                        k = k1;
                        double s = Math.Pow(10.0, targetLevelDb / k) * 100.0;
                        if (double.IsNaN(s) || double.IsInfinity(s)) break;
                        int next = (int)Math.Round(s);
                        if (next < 0) next = 0;
                        if (next > 100) next = 100;
                        if (next == cand) break;       // 整数百分比上已无更近的一格
                        cand = next;
                    }
                    final = best;
                    // 批246 (P1-3): 若粗步进端点最优格落在目标电平下方 >0.25dB，尝试向上探测最小"略高于目标"的一格，
                    // 再用纯浮点数字残差衰减 (FineTrimDb ∈ [-6, 0]) 精确吸收多余 dB，把蓝牙 AVRCP 粗步进残差压到 ±0.1dB。
                    if (final >= 0 && final < 100 && !double.IsNaN(achieved) && achieved < targetLevelDb - 0.25)
                    {
                        int probeLimit = Math.Min(100, final + 8);
                        for (int up = final + 1; up <= probeLimit; up++)
                        {
                            if (!b.WriteVolume(up / 100f)) break;
                            lastWritten = up;
                            double gotUp;
                            if (!b.ReadLevelDb(out gotUp)) break;
                            if (gotUp >= targetLevelDb)
                            {
                                if (gotUp - targetLevelDb <= 6.0)
                                {
                                    final = up;
                                    achieved = gotUp;
                                }
                                break;
                            }
                        }
                    }
                    // 循环可能停在"比最优候选更差"的那一格上 (上一轮更接近目标, 之后又试了一格)。
                    // 端点此刻停在 lastWritten, 不一定就是 best —— 必须把端点落回 final 并重读,
                    // 否则运行态下卡片写 final、端点却停在别的百分比上 (卡片值 == final 时卡片那条
                    // 路径根本不触发, 差值就永久留在端点里)。
                    if (final >= 0 && lastWritten != final)
                    {
                        double got2;
                        if (b.WriteVolume(final / 100f) && b.ReadLevelDb(out got2))
                        {
                            achieved = got2;
                        }
                        else
                        {
                            final = -1;     // 落不回最优格: 如实报失败, 不假装写成功
                        }
                    }
                }
                finally
                {
                    // 停止态: 端点必须回到用户原来的值 (卡片百分比存盘即可, 下次启动再写端点)。
                    if (!live)
                    {
                        try
                        {
                            if (Math.Abs(b.ReadVolume() - orig) > 0.005f) b.WriteVolume(orig);
                        }
                        catch { }
                    }
                    volSyncing = prevSync;
                }
            }
            catch (Exception ex)
            {
                Log("[警告] " + DevNameFor(deviceId) + " 音量写入异常: " + ex.Message);
                return -1;
            }
            finally
            {
                if (b != null) { try { b.Dispose(); } catch { } }
                else if (d != null) { try { d.Dispose(); } catch { } }
            }

            if (final < 0)
            {
                Log("[校准] " + DevNameFor(deviceId) + " 端点音量写入/读回失败，未改动卡片音量。");
                return -1;
            }

            double fineTrimDb = LatencyCalibrationForm.ComputeResidualTrimDb(achieved, targetLevelDb);
            double prevTrim = cards[idx[0]].Model.FineTrimDb;
            // 卡片百分比走与用户拖滑条同一条路径 (端点写入/热更新 + 存盘)。
            // 注意: volTrack.Value 赋值会同步触发 OnCardVolumeScrolled (其内手动清零 FineTrimDb)，
            // 所以必须在写完 volTrack.Value 之后再落入本次校准算出的 fineTrimDb。
            for (int k = 0; k < idx.Count; k++)
            {
                if (cards[idx[k]].volTrack.Value != final) cards[idx[k]].volTrack.Value = final;
                cards[idx[k]].Model.Volume = final;
                cards[idx[k]].Model.FineTrimDb = fineTrimDb;
            }
            if (Math.Abs(fineTrimDb - prevTrim) > 1e-4)
            {
                if (running) ApplyRoutingHot("校准数字细调", true);
                SaveSettings();
            }
            int readBack = cards[idx[0]].volTrack.Value;
            if (readBack != final)
            {
                Log("[校准] " + DevNameFor(deviceId) + " 卡片音量读回不一致: 写 " + final + "%，读回 " + readBack + "%");
                return -1;
            }

            double resid = double.IsNaN(achieved) ? double.NaN : (achieved + fineTrimDb) - targetLevelDb;
            string trimText = fineTrimDb < -0.001
                ? string.Format(" + 数字细调 {0:0.00} dB", fineTrimDb)
                : "";
            string tail = double.IsNaN(resid) ? ""
                : (Math.Abs(resid) <= LatencyCalibrationForm.VolumeMatchToleranceDb
                    ? string.Format("（实测 {0:0.0} dB{1}）", achieved, trimText)
                    : (final >= 100 || final <= 0
                        // 顶到 0%/100% 不是"音量格太粗", 是这一路已经到头了 (目标电平够不着)。
                        ? string.Format("；已顶到音量 {0}%，仍差 {1:+0.0;-0.0} dB，请手动处理", final, resid)
                        : string.Format("；该设备音量格较粗{0}，仍差 {1:+0.0;-0.0} dB，请手动微调", trimText, resid)));
            Log("[校准] " + DevNameFor(deviceId) + " 音量 → " + final + "%（端点闭环" + tail + "）" +
                (idx.Count > 1 ? "，同设备 " + idx.Count + " 张卡片一并写入" : ""));
            return final;
        }

        /// <summary>
        /// 批235 (审查 L2-1): 校准前把各端点音量写成与运行期一致, 返回"测完还原"的动作。
        /// <para><b>要解决的问题</b>: 分流**停止**后 <c>UnbindAll(restore:true)</c> 已把端点音量还原成
        /// 启动前的值, 而停止态拖卡片音量只存盘、不写端点 (<see cref="OnCardVolumeScrolled"/> 里
        /// <c>b == null</c>) —— 「卡片 40% / 端点 100%」于是长期并存。校准的扫频是**直接送进端点**的
        /// (绕过路由矩阵), 读数里带的是端点真值; 算法却按卡片值认为"端点承载 ⇒ 读数已含这级衰减"。
        /// 结果: 各路端点都被还原成同一值时读数全相等 → 误报"响度本来就一致"; 只有部分被改过时
        /// 建议方向甚至反向。所以测量前先按卡片值写一遍端点, 测完再还原。</para>
        /// <para>分流在跑时端点本来就是卡片值 (启动时写入 + 滑条直写), 无需进入。混音增益承载的设备
        /// 运行时不写端点 (端点由用户/系统决定), 这里也不碰 —— 否则测量条件反而与运行期不同。</para>
        /// <para>批240: 返回值改成 <see cref="CalibVolumeContext"/> —— 除了幂等的"还原动作", 还带一个
        /// "读端点真实电平"的入口。平衡音量的余量/容差/目标电平都要以**进入上下文之后**的电平为准,
        /// 开窗时读到的那个值在停止态下根本不等于卡片值。<c>Exit</c> 为 null = 不需要还原。</para>
        /// </summary>
        CalibVolumeContext EnterCalibVolumeContext()
        {
            var ctx = new CalibVolumeContext();
            ctx.ReadLevel = delegate(string id)
            {
                double cur, mx;
                if (!EndpointVolumeLevel(id, out cur, out mx)) return null;
                return new double[] { cur, mx };
            };
            if (running || catalog == null) return ctx;     // 运行态: 端点已是卡片值, 无需写/还原
            var opened = new List<EndpointVolumeBinding>();
            var before = new List<float>();
            var written = new List<string>();
            try
            {
                var done = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < cards.Count; i++)
                {
                    // 设备与音量的取值源必须与 CollectCalibLanes 完全一致 —— 校准窗里的
                    // 「当前音量」就是它填的; 这里取别的值等于又制造一次"读数基准 != 界面值"。
                    string id = SafeDeviceId(cards[i].SelectedDeviceIndex);
                    if (string.IsNullOrEmpty(id) || !done.Add(id)) continue;
                    // 混音增益承载: 运行期端点不受本程序控制, 写它反而与运行条件不一致。
                    if (!EndpointVolumeAvailable(id)) continue;
                    int eff = EffectiveCardIndexForDevice(id);
                    if (eff < 0) eff = i;
                    int vol = Math.Max(0, Math.Min(100, cards[eff].volTrack.Value));
                    MMDevice d = null;
                    EndpointVolumeBinding b = null;
                    try
                    {
                        d = catalog.Open(id);
                        if (d == null) continue;
                        b = new EndpointVolumeBinding(d, "校准", Log);   // 所有权转移, 下面不再管 d
                        d = null;
                        if (!b.IsValid) { b.Dispose(); continue; }
                        float want = vol / 100f;
                        float prev = b.ReadVolume();
                        opened.Add(b);
                        before.Add(prev);
                        if (Math.Abs(prev - want) > 0.005f && b.WriteVolume(want))
                            written.Add(DevNameFor(id) + " " + (int)Math.Round(prev * 100) + "%→" + vol + "%");
                    }
                    catch
                    {
                        if (b != null) { try { b.Dispose(); } catch { } }
                        else if (d != null) { try { d.Dispose(); } catch { } }
                    }
                }
                if (opened.Count == 0) return ctx;     // 没有需要写/还原的端点, 但电平仍要能读
                if (written.Count > 0)
                    Log("[校准] 停止态: 先按卡片值把端点音量写成与运行期一致（测完还原）: " +
                        string.Join(", ", written.ToArray()));
                float[] prevs = before.ToArray();
                EndpointVolumeBinding[] held = opened.ToArray();
                bool finished = false;
                ctx.Exit = delegate
                {
                    if (finished) return;      // 幂等: 正常收尾/异常收尾/关窗兜底都会调
                    finished = true;
                    int restored = 0;
                    for (int k = 0; k < held.Length; k++)
                    {
                        try
                        {
                            if (Math.Abs(held[k].ReadVolume() - prevs[k]) > 0.005f)
                            {
                                if (held[k].WriteVolume(prevs[k])) restored++;
                            }
                        }
                        catch { }
                        try { held[k].Dispose(); } catch { }
                    }
                    if (restored > 0)
                        Log("[校准] 端点音量已还原 " + restored + " 路（测前值）");
                };
                return ctx;
            }
            catch (Exception ex)
            {
                for (int k = 0; k < opened.Count; k++) { try { opened[k].Dispose(); } catch { } }
                Log("[警告] 校准前写入端点音量失败: " + ex.Message +
                    "；本轮读数按端点当前值, 平衡建议可能偏");
                return ctx;      // Exit 为 null: 没有可还原的东西
            }
        }

        /// <summary>
        /// 批240 (审查 A1): 读该设备端点**当前的真实电平**与音量上限电平 (dB)。读不到返回 false。
        /// <para><b>为什么不再读"量程跨度"</b>: 批239 在本机 10 个渲染端点实测,
        /// <c>MasterVolumeLevelScalar</c> **不是**在 <c>VolumeRange</c> 内按 dB 线性 ——
        /// 按量程换算与实测偏差 14~52dB。所以平衡音量一律读真实 dB, 量程跨度不再参与任何换算。</para>
        /// </summary>
        bool EndpointVolumeLevel(string deviceId, out double currentDb, out double maxDb)
        {
            currentDb = double.NaN;
            maxDb = 0;
            if (catalog == null || string.IsNullOrEmpty(deviceId)) return false;
            MMDevice d = null;
            EndpointVolumeBinding b = null;
            try
            {
                d = catalog.Open(deviceId);
                if (d == null) return false;
                b = new EndpointVolumeBinding(d, "读取", Log);
                if (!b.IsValid) return false;
                double cur, mx;
                if (!b.ReadLevelDb(out cur)) return false;
                if (!b.ReadMaxLevelDb(out mx)) mx = 0;      // 上限读不到按 0dB (实测所有设备上限都是 0)
                currentDb = cur;
                maxDb = mx;
                return true;
            }
            catch { return false; }
            finally
            {
                // 与 ReadEndpointPercent 同一套所有权: 绑定建起来由它释放 MMDevice, 否则这里释放。
                if (b != null) { try { b.Dispose(); } catch { } }
                else if (d != null) { try { d.Dispose(); } catch { } }
            }
        }

        void OnCardChanged(OutputCardControl card)
        {
            if (loadingSettings || loadingDevices || normalizing) return;
            // 形态切换前先记下旧形态: 单声道卡片的音量 == 设备端点音量, 多声道行音量 == 矩阵增益。
            // 两者的归属不同, 切换时要把衰减从一个容器搬到另一个, 否则会双份相乘 (12%×12%=1.44%)。
            bool wasMulti = card.Model.Multi;
            int oldRow0 = card.Model.Slots.Count > 0 ? card.Model.Slots[0].Volume : 100;

            SyncLanesFromCards();
            OutputCardModel m = card.Model;
            if (!wasMulti && m.Multi)
            {
                // 单 → 多: 主音量继续承载端点, 各行增益复位 (行是新出现的, 不该继承端点值)
                for (int i = 0; i < m.Slots.Count; i++) m.Slots[i].Volume = 100;
                RebuildLanes();
                Log("[输出] " + DevNameFor(m.DeviceId) + " 切到多声道: 主音量 " + m.Volume +
                    "% 仍由设备端点承载, 各行增益复位 100%");
            }
            else if (wasMulti && !m.Multi)
            {
                // 多 → 单: 把原 p0 行的增益折进主音量, 切回单声道不跳响度
                m.Volume = Math.Max(0, Math.Min(100, (int)Math.Round(m.Volume * oldRow0 / 100.0)));
                if (m.Slots.Count > 0) m.Slots[0].Volume = 100;
                RebuildLanes();
                Log("[输出] " + DevNameFor(m.DeviceId) + " 切回单声道: 原 p0 行增益 " + oldRow0 +
                    "% 已折进主音量 → " + m.Volume + "%");
            }

            // 声道下拉切到/切离「多声道」, 或换到已被占用的设备 → 形态变了, 必须先重建卡片再存盘
            // (models 已被合并/改行数, 旧 cards 再写回模型就会写到错误的卡片上)
            bool structural = NormalizeModels();
            if (structural) RebuildCards();
            SaveSettings();
            RefreshSpecBadges();
            if (structural) return;

            // 换设备: 先把被弃设备的音量还原, 再按新集合绑端点 (否则旧设备永久停在分流音量)
            if (running) SyncEndpointBindingsWhileRunning();
            // 卡片主音量 = 设备端点音量 → 静音也写端点 (与音量同一套双向绑定/还原基线)
            if (running && bindings != null && !volSyncing)
            {
                var b = bindings.SinkOf(card.Model.DeviceId);
                if (b != null && b.IsValid && b.ReadMuted() != card.btnMute.Muted)
                    b.WriteMute(card.btnMute.Muted);
            }
            if (running)
            {
                if (DelayDiffersFromRunning()) ApplyDelayHot();
                else ApplyRoutingHot("卡片改动", false);
            }
        }

        /// <summary>
        /// 运行中改延迟: **第一下立刻生效** (点箭头就该马上听到), 之后合并窗口内的连续改动
        /// 攒成一次。
        /// <para>为什么要合并: 数字框每敲一位都会触发 ValueChanged, 敲 "180" 会依次产生
        /// 1 / 18 / 180, 逐次跳变就是三声"咔"。但也不能一律延后 —— 点一下箭头却要等
        /// 180ms 才听到, 手感像没响应。</para>
        /// <para>所以用"前沿 + 后沿": 窗口没开就立即应用并开窗; 窗口已开就只更新数值,
        /// 由窗口到点用最终值再应用一次 (那次若已一致则跳过, 见 delayHotTimer.Tick)。</para>
        /// </summary>
        void ApplyDelayHot()
        {
            if (delayHotTimer == null) { ApplyRoutingHot("延迟", false); return; }
            if (delayHotTimer.Enabled) return;      // 已在本轮窗口内, 交给 Tick 收口
            ApplyRoutingHot("延迟", false);
            delayHotTimer.Start();
        }

        /// <summary>
        /// 卡片上的延迟是否已经和运行中的链路不同 —— 决定这次变动能不能走热改路径。
        /// <para>按**设备**比: 同一个设备挂多张卡片时引擎取其中的最小延迟
        /// (见 LaneRouting 的"设备级延迟取最小"), 所以这里也取最小, 否则两张卡的
        /// 延迟不一致会被误判成"改了延迟", 每次动别的设置都多跳一下。</para>
        /// </summary>
        bool DelayDiffersFromRunning()
        {
            if (runModel == null) return false;
            var run = runModel.EnabledSinks();
            for (int i = 0; i < run.Count; i++)
            {
                int want = int.MaxValue;
                for (int c = 0; c < cards.Count; c++)
                    if (string.Equals(cards[c].Model.DeviceId, run[i].DeviceId, StringComparison.Ordinal))
                        want = Math.Min(want, Math.Max(0, cards[c].Model.DelayTenthMs));
                if (want != int.MaxValue && want != run[i].DelayTenthMs) return true;
            }
            return false;
        }

        /// <summary>
        /// 运行中试图切单/多声道形态 → 已被卡片拦下并回滚。形态改的是设备物理声道数
        /// (OutChannels)，WasapiOut 建好后换不了，只能重新开始。
        /// </summary>
        void OnCardShapeBlocked(OutputCardControl card)
        {
            Log("[提示] " + DevNameFor(card.Model.DeviceId) + " 单/多声道形态是链路级参数，" +
                "运行中不能切换（已还原）。要改请先「停止分流」。");
        }

        void OnCardVolumeScrolled(OutputCardControl card, bool isSlot)
        {
            if (volSyncing) return;
            // 批246 (P1-3) / 批260: 用户手动拖动主音量滑条时自动清零同设备全部卡片的校准数字残差细调，
            // 与 ApplyCalibratedVolume 同设备多卡同步写入保持对称，避免末卡残留隐蔽衰减。
            bool clearedTrim = false;
            if (!isSlot)
            {
                string devId = card.Model.DeviceId;
                for (int i = 0; i < cards.Count; i++)
                {
                    OutputCardModel cm = cards[i].Model;
                    if (cm == null) continue;
                    bool sameCard = ReferenceEquals(cards[i], card);
                    bool sameDev = !string.IsNullOrEmpty(devId)
                        && string.Equals(cm.DeviceId, devId, StringComparison.Ordinal);
                    if ((sameCard || sameDev) && cm.FineTrimDb < -0.001)
                    {
                        cm.FineTrimDb = 0.0;
                        clearedTrim = true;
                    }
                }
            }
            // 主滑条 = 设备端点音量; 行滑条 = 混音增益 (端点音量是设备级单值, 分不了声道)
            var b = (bindings != null) ? bindings.SinkOf(card.Model.DeviceId) : null;
            bool wroteEndpoint = false;
            if (!isSlot && b != null && b.IsValid)
            {
                bool ok = b.WriteVolume(card.volTrack.Value / 100f);
                if (ok && card.volTrack.Value > 0 && b.ReadMuted()) ok = b.WriteMute(false);
                if (!ok)
                {
                    // F-06: 端点写失败 → 回退混音增益, 让滑条仍生效
                    FallbackEndpointToMix(card.Model.DeviceId, "音量写入");
                }
                else
                {
                    wroteEndpoint = true;
                    // 端点承载音量, 矩阵里的主音量不重复计入 (Flatten 已按 noEndpointVolumeDevices 决定)
                }
            }
            // 拖动中的热更新: 只改增益, 不记日志 (一次拖动几十次事件, 记了就是刷屏)
            if ((!wroteEndpoint || clearedTrim) && running) ApplyRoutingHot("音量", true);
            SaveSettings();
        }

        void OnCardRemoveRequested(OutputCardControl card)
        {
            if (loadingSettings) return;
            int idx = cards.IndexOf(card);
            if (idx < 0 || idx >= models.Count) return;
            if (models.Count <= 1) { Log("[输出] 至少保留一张输出卡片"); return; }
            string who = CardRole(models[idx]) + " → " + DevNameFor(models[idx].DeviceId);
            models.RemoveAt(idx);
            RebuildCards();
            SaveSettings();
            Log("[输出] 已移除: " + who + " (剩 " + models.Count + " 张)");
            // 运行中删卡: 该设备的端点音量必须立刻还原
            if (running) SyncEndpointBindingsWhileRunning();
        }

        /// <summary>多声道卡片主音量行右端「+」: 新增一个物理声道行。</summary>
        void OnCardAddRowRequested(OutputCardControl card)
        {
            if (loadingSettings || normalizing) return;
            int idx = cards.IndexOf(card);
            if (idx < 0 || idx >= models.Count) return;
            if (running)
            {
                Log("[提示] 运行中不能增删声道行（会改变设备物理声道数），请先停止分流。");
                return;
            }
            SyncLanesFromCards();
            OutputCardModel m = models[idx];
            if (!m.Multi) return;
            if (m.Slots.Count >= Infrastructure.LaneSettingsCodec.MaxSlotsPerCard)
            {
                Log("[输出] 单张卡片最多 " + Infrastructure.LaneSettingsCodec.MaxSlotsPerCard +
                    " 个声道行，无法继续新增。");
                return;
            }
            string key = NextFreeChannelKey(m);
            // 规格声道都被用光时也给新行一个默认声道 (而不是「不使用」):
            // 多路接到同一个逻辑声道是合法且常用的, 新行该一眼可用。
            if (string.IsNullOrEmpty(key))
            {
                var specChans = CurrentSpecChannels();
                if (specChans.Count > 0) key = specChans[0].Key;
            }
            m.Slots.Add(new ChannelSlot { ChannelKey = key, Volume = 100 });
            m.RowCountOverride = m.Slots.Count;   // 锁住行数, 别被 EnsureSlots 拉回设备声道数
            OutputCardControl.ExpandRowsFor(m.DeviceId);  // 点了「+」就得看见新行
            RebuildCards();
            SaveSettings();
            RefreshSpecBadges();
            Log("[输出] " + DevNameFor(m.DeviceId) + " 新增声道行 p" + (m.Slots.Count - 1) +
                " → " + (string.IsNullOrEmpty(key) ? "不使用" : ChannelNameOf(key)) +
                "（共 " + m.Slots.Count + " 行）");
        }

        /// <summary>多声道行右端「−」: 删除该行 (至少保留一行)。</summary>
        void OnCardRemoveRowRequested(OutputCardControl card, int row)
        {
            if (loadingSettings || normalizing) return;
            int idx = cards.IndexOf(card);
            if (idx < 0 || idx >= models.Count) return;
            if (running)
            {
                Log("[提示] 运行中不能增删声道行（会改变设备物理声道数），请先停止分流。");
                return;
            }
            SyncLanesFromCards();
            OutputCardModel m = models[idx];
            if (!m.Multi || row < 0 || row >= m.Slots.Count) return;
            if (m.Slots.Count <= 1)
            {
                Log("[输出] 多声道卡片至少保留一个声道行；要整张删请用卡片右上角的「×」。");
                return;
            }
            string who = string.IsNullOrEmpty(m.Slots[row].ChannelKey)
                ? "不使用" : ChannelNameOf(m.Slots[row].ChannelKey);
            m.Slots.RemoveAt(row);
            m.RowCountOverride = m.Slots.Count;
            RebuildCards();
            SaveSettings();
            RefreshSpecBadges();
            Log("[输出] " + DevNameFor(m.DeviceId) + " 已删除声道行 p" + row + "（" + who +
                "，剩 " + m.Slots.Count + " 行）");
        }

        /// <summary>
        /// 规格行右侧的声道标注: 有输出的显示蓝色并在名字旁挂数字角标(= 路数), 没输出的灰色。
        /// </summary>
        void RefreshSpecBadges()
        {
            if (flwSpecChannels == null) return;
            var chans = CurrentSpecChannels();

            // 先算"徽标应该长什么样"的签名。改延迟 / 音量 / 静音时它完全不变,
            // 就不该销毁重建控件 —— 重建十几个 Label + new Font 约 15ms, 连点
            // 延迟箭头时每一击都卡一帧, 而那些改动跟声道徽标毫无关系。
            var counts = new int[chans.Count];
            var sig = new System.Text.StringBuilder();
            for (int i = 0; i < chans.Count; i++)
            {
                // 角标 = 有几个物理声道接到该声道 (多声道卡片的每一行各算一个)
                for (int k = 0; k < models.Count; k++)
                    for (int s = 0; s < models[k].Slots.Count; s++)
                        if (models[k].Slots[s].ChannelKey == chans[i].Key) counts[i]++;
                sig.Append(chans[i].Value).Append('/').Append(counts[i]).Append(';');
            }
            string want = sig.ToString();
            if (string.Equals(flwSpecChannels.Tag as string, want, StringComparison.Ordinal)) return;
            flwSpecChannels.Tag = want;

            flwSpecChannels.SuspendLayout();
            try
            {
                // R-02: Controls.Clear() 的语义是"摘下"而不是"销毁" —— 摘下的 Label 不再有
                // 父容器, 也就不会随窗体一起释放, 只能等 GC。逐个摘 + Dispose 才是真的回收。
                while (flwSpecChannels.Controls.Count > 0)
                {
                    Control old = flwSpecChannels.Controls[0];
                    flwSpecChannels.Controls.RemoveAt(0);
                    old.Dispose();
                }
                for (int i = 0; i < chans.Count; i++)
                {
                    int n = counts[i];
                    // 上标不用 Unicode 字符 (⁸ 在 9pt 下只有 5px 高, 而且字形顶部会被 Label
                    // 的字框裁掉): 单独一个无底色的小号 Label, 靠 Margin.Top 比名字小 2px
                    // 形成上标位置, 字号与字重都能单独调。
                    flwSpecChannels.Controls.Add(new Label
                    {
                        Text = chans[i].Value,
                        AutoSize = true,
                        Margin = new Padding(1, 5, n > 0 ? 0 : 3, 0),
                        ForeColor = n > 0 ? Color.SteelBlue : Color.Gray
                    });
                    if (n > 0)
                    {
                        flwSpecChannels.Controls.Add(new Label
                        {
                            Text = n.ToString(),
                            AutoSize = true,
                            Font = SpecBadgeFont,
                            // 上标感靠"顶对齐"而不是"缩小字号": 数字顶部要明显高过汉字顶部。
                            // 名字的 Margin.Top 是 5, 这里取 1 —— 数字(8pt)本身就比汉字矮,
                            // 再只差 2px 的话看着只是"一行小字", 不像上标。
                            // 左 0 是下限: 负 Margin 会被 FlowLayout 夹成 0 (试过 -2, 纹丝不动),
                            // 「左」与上标之间那 4~5px 的间隙来自 AutoSize 的字体尾部留白, 消不掉。
                            Margin = new Padding(0, 1, 4, 0),
                            ForeColor = Color.SteelBlue
                        });
                    }
                }
            }
            finally { flwSpecChannels.ResumeLayout(); }

            // 内容变了 → 总宽变了 → 重新居中。LayoutTopRows 有"尺寸没变就早退"的优化,
            // 这里必须自己调一次, 否则换规格后角标从 2 个变 6 个仍然按旧宽度居中 (偏右)。
            CenterSpecBadges();
        }

        /// <summary>
        /// 把「声道名 + 输出路数角标」在「＋」与「规格下拉」之间水平居中。
        /// <para>FlowLayoutPanel 没有 TextAlign, 铺满宽度只会把内容钉在左边, 所以先按子控件的
        /// Width+Margin 求和得到内容实际宽度, 再把**面板本身**居中 —— 面板宽度 = 内容宽度,
        /// 内容自然就居中了。</para>
        /// <para><b>居中范围是中间那块空地, 不是整个面板</b>: 同一行左边是「规格」、右边是「＋」,
        /// 按整面板居中会让标注压在它们身上 (8 路声道名能有 3500px, 光靠裁是不够的)。</para>
        /// </summary>
        void CenterSpecBadges()
        {
            if (flwSpecChannels == null || flwSpecChannels.IsDisposed || flwSpecChannels.Parent == null) return;

            int content = 0;
            for (int i = 0; i < flwSpecChannels.Controls.Count; i++)
            {
                Control c = flwSpecChannels.Controls[i];
                content += c.Width + c.Margin.Left + c.Margin.Right;
            }

            int panelW = flwSpecChannels.Parent.ClientSize.Width;
            int sideMargin = Dpi.S(15);  // 与其它行左缘一致; 居中后左右各留这么多
            int leftBound = sideMargin;
            int rightBound = Math.Max(sideMargin, panelW - sideMargin);

            // 两侧控件还没加进父容器 (构造期早于 AddRange) 时按整面板算, 之后 LayoutTopRows 会再调一次
            int gap = Dpi.S(8);
            if (cmbSpec != null && cmbSpec.Parent == flwSpecChannels.Parent)
                leftBound = Math.Max(leftBound, cmbSpec.Right + gap);
            // 运行状态字在场时整条标注都是隐藏的 (互相替换), 两者不会争同一块空地
            if (btnAddOutput != null && btnAddOutput.Parent == flwSpecChannels.Parent)
                rightBound = Math.Min(rightBound, btnAddOutput.Left - gap);

            int usable = Math.Max(0, rightBound - leftBound);
            int w = Math.Min(content, usable);

            if (flwSpecChannels.Width != w) flwSpecChannels.Width = w;
            int left = leftBound + Math.Max(0, (usable - w) / 2);
            if (flwSpecChannels.Left != left) flwSpecChannels.Left = left;
        }

        /// <summary>从 ini 装载输出模型: 编解码在 LaneSettingsCodec (纯数据), 这里只做控件与卡片联动。</summary>
        void LoadLanes()
        {
            models.Clear();
            cmbSpec.SelectedIndex = Math.Max(0, Math.Min(4, GetInt("Spec", 1)));

            Infrastructure.LaneSettingsCodec.Decode(settings, models);

            ReassignLanesToSpec(false);   // 只修正落不进规格的声道键
            // 这里**不合并**: 构造期 catalog 还没建, 读不到端点音量, 合并出来的主音量会是 100%
            // (老 ini 里同设备两张卡各自是"混音增益", 主音量一旦按 100% 写端点就会突然变响)。
            // 合并放在 RefreshDevices 里做 —— 那时能读到端点真值, 合并不改响度。
            RebuildCards();
        }
    }
}
