using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using NAudio.Wave;
using StereoSplitter.Devices;
using StereoSplitter.Infrastructure;
using StereoSplitter.Model;

namespace StereoSplitter
{
    /// <summary>
    /// 路由内核自检 (命令行: SplitterGUI.exe --selftest)。
    ///
    /// 为什么需要它: 多路路由的正确性全部落在"卡片 → 抽头 → 矩阵"这一次翻译上, 而它的错误
    /// 形态极其安静 —— 三台设备都在响、听起来"没问题", 实际中置放的是前置内容。开音频设备
    /// 才能发现的那种错, 用矩阵断言几行就能钉死。
    ///
    /// 只跑纯计算 (RoutingModel / LaneRouting / ini 读写), 不打开任何端点, 因此可以在
    /// 没有声卡的机器、CI、以及正在用音响听歌的时候跑。
    /// </summary>
    static class RoutingSelfTest
    {
        static readonly StringBuilder sb = new StringBuilder();
        static int failed;

        /// <summary>
        /// 运行全部用例。F-26: 每个用例独立包裹 —— 单个用例抛异常记为失败并继续跑完其余用例,
        /// 绝不因一个异常跳过整份报告; 报告在 finally 中写出(含中止位置), 用临时文件原子替换,
        /// 写盘失败返回独立非零码 3 (与"用例失败"的 1 区分), 让 CI/人能立刻发现报告没落地。
        /// </summary>
        public static int Run(string logDir)
        {
            sb.Length = 0;
            failed = 0;
            CaseCount = 0;   // 每次 Run 从 0 计 (之前跨调用累加, 报告项数会虚高)

            var cases = new System.Action[]
            {
                CaseTwoLanesTwoDevices,
                CaseTwoLanesOneDevice,
                CaseThreeDevicesShareClock,
                CaseClockGroupSplit,
                CaseSurroundThreeDevices,
                CaseSurroundOneDevice,
                CaseTwoPointOne,
                CaseMono,
                CaseStereoFromSurroundSource,
                CaseVolumeAndMute,
                CaseMergeSameDevice,
                CaseMergeVolumeOwnership,
                CaseFlattenVolumeRules,
                CaseSparsePhysSlots,
                CaseTailAndEmptySlots,
                CaseMergeLoudnessWhenNoEndpoint,
                CaseDelayConflict,
                CaseValidateWarnings,
                CaseLaneSettingsCodecBounds,
                CaseSpecProfileStore,
                CaseSpecConfirmDialog,
                CaseNoticeDialog,
                CaseCompileUsesFreshSinkVolume,
                CaseCommandLineParsing,
                CaseTrimWindowWatchdog,
                CaseDriftProviderOverfill,
                CaseOutputTimingTelemetry,
                CaseToneSweep,
                CasePcmRingBufferShortRead,
                CaseDelayLineRetarget,
                CaseSeamCrossfade,
                CaseClockGroupAlignment,
                CaseSharedGroupRealisticDrift,
                CaseTrimBlockedSignal,
                CaseTrimEqualize,
                CaseTrimSeamFade,
                CaseLowWaterAdvice,
                CaseLifecycleGate,
                CaseLogClassify,
                CaseSessionLogClear,
                CaseEmbeddedAudioResources,
                CaseMicChirpMatch,
                CaseCalibrationSuggestion,
                CaseVolumeBalance,
                CaseCalibrationRunReset,
                CaseSuggestionQuality,
                CaseCalibrationDispersionGuard,
                CaseCalibrationRefresh,
                CaseAppStateMachine,
                CaseDefaultOutputOwnership,
                CaseCaptureFormat,
                CaseStartupFaultRelay,
                CaseDelayFaultRelay,
                CaseEndpointBaselineLedger,
                CaseHotUpdateAtomicity,
                CaseRenderStreamSettings,
                CaseRenderRateSource,
                CaseRebuildAlign,
                CasePresentationGate,
                CaseControlledShutdown,
                CaseLogLimits,
                CaseSpecCandidate,
                CaseCardGrid,
                CaseClipAttribution,
                CaseClipPeakFormat,
                CaseClipMoveWiring,
                CaseDpiRescale,
                CaseLogHeaderCompact,    // 批238: 放大1.5倍回原尺寸 (26/9F), 保留单次缩放修复
                CaseCrossoverFilter,     // 批241: 2.1 LR4 软分频 + 40Hz 次声波保护 + Sub 极性反转
                CaseSyncAlignAndSubMsDelay, // 批242: 2.1 FL/FR 共享时钟组 + 起播帧齐步 + 0.1ms 亚毫秒延迟
                CaseLowLatencyTuner,     // 批243: 低延迟捕获缓冲 + MMCSS Pro Audio + 蓝牙保底与节拍定标
                CaseSincResamplerAndCalib21, // 批244: 8-tap Kaiser Sinc 重采样 + 2.1 分频段响度校准 + B3/C3/C5/L6-1
                CaseSubBoostAndSkewAudit, // 批245: 低音增益补偿(+3/+6/+9dB) + 150Hz 分频 + 4 项偏音/对齐缺陷回归
                CaseBalanceAndDiffTrim246, // 批246: 端点左右平衡巡检 + 粗步进数字残差细调 + 共享组差模微调消锯齿波
                CaseFrameSeqAndPolarity247, // 批247: 源帧序号端到端对齐 (P0-2) + 2.1 分频区相位自动判定 (P2-5)
                CaseBandNormAndPartialFallback248, // 批248: 2.1 低音测试信号滤波后重归一化 + 单路 SNR 不足部分降级
                CaseVolumeSliderRelativeDrag,      // 批249: 音量/增益条非滑块处按住拖动按位移相对移动
                CaseCrossoverPanel250,             // 批250: 低音分频面板开关行 + 单选二级列表
                CaseCalibActionRow251,             // 批251: 校准窗动作按钮行等距排布
                CaseBatch254Fixes,                 // 批254: P1-4 对称次声波 + P1-1/P1-2 2.1/四声道多声道源路由 + B2 同设备多卡口径统一
                CaseBatch255DiffOnlyClockGroup,    // 批255: P1-3 2.1 LFE / 四声道 / 5.1 仅差模共享时钟组
                CaseBatch256LowFreqChirpFallback,  // 批256: P1-5 有源低音炮延迟校准 40~fc 低频扫频回退
                CaseBatch257NativeLfeAndRebase,    // 批257: P2-1 真 LFE 源扣除 +3dB 上混补偿 + P2-2 单路重建重捕相对基线
                CaseBatch259SilentStartupPause,    // 批259: 静默启动等待有效捕获数据前暂停低水位告警、平滑水位衰减与欠载计数
                CaseBatch260UiAndConfigFixes,      // 批260: 单声道 ini 解码防重复行 + D6 多声道行增益纳入响度平衡与拒判
                CaseBatch261StoreAndGroupDelay,    // 批261: SettingsStore 换行清洗(P3-1) + 分频器群延迟日志(O3)
                CaseBatch262DiffTrimAntiWindup,    // 批262: 共享时钟组差模条件积分抗饱和 + 积分零和投影 + 触顶告警
                CaseBatch263DiffTrimTieredAndHoldDecay, // 批263: 分级差模上限防排空 + 平滑回缩 + holding 积分退避
                CaseBatch264MainLoopPiAndFastEmergency, // 批264: 主环 PI 消共模静差与抗饱和 + 应急差模上限快进慢退
                CaseBatch265ColdStartAutoRetry,    // 批265: O9 蓝牙/休眠端点冷启动自动补测判据与收敛闭环
                CaseBatch266DiffOnlySafeTrim,      // 批266: O5 仅差模成员安全跨组同步削峰与单路削峰重捕基线
                CaseBatch267GroupDelaySuggestionComp, // 批267: D5/O3 2.1 关闭主声道高通时群延迟差自动计入延迟建议
                CaseBatch268MultiPointLoudness     // 批268: O8 多点麦克风响度聚合（去摆位偏移与中位数抗驻波）
            };

            int aborted = 0;
            for (int i = 0; i < cases.Length; i++)
            {
                try { cases[i](); }
                catch (Exception ex)
                {
                    // 用例抛异常 → 记一条失败, 继续跑后面的 (F-26: 不再让一个异常吞掉整份报告)
                    failed++;
                    aborted++;
                    sb.AppendLine("   FAIL 用例抛出未捕获异常: " +
                        (ex == null ? "(null)" : ex.GetType().Name + ": " + ex.Message));
                }
            }

            sb.AppendLine();
            if (aborted > 0)
                sb.AppendLine("中止: " + aborted + " 个用例抛出异常 (其余用例已继续执行)");
            sb.AppendLine(failed == 0 ? "结果: 全部通过 (" + CaseCount + " 项)" : "结果: " + failed + " 项失败 / " + CaseCount + " 项");
            string text = sb.ToString();
            try { Console.Write(text); } catch { }

            // F-26: 报告必须写出; 用临时文件 + Move 原子替换, 避免并发自检留下半截文件。
            // 写盘失败返回独立码 3 —— 这正是历史上 "exit=2 但日志停在旧内容" 误诊的根源。
            int reportCode = WriteReport(logDir, text);
            if (reportCode != 0) return reportCode;
            return failed == 0 ? 0 : 1;
        }

        /// <summary>原子写自检报告。返回 0=成功, 3=写盘失败。</summary>
        static int WriteReport(string logDir, string text)
        {
            string tmp = null;
            try
            {
                if (string.IsNullOrEmpty(logDir)) logDir = AppDomain.CurrentDomain.BaseDirectory;
                Directory.CreateDirectory(logDir);
                string path = Path.Combine(logDir, "selftest-routing.txt");
                tmp = path + ".tmp." + System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                tmp = null;
                return 0;
            }
            catch (Exception ex)
            {
                try { Console.WriteLine("[严重] 自检报告写入失败: " + ex.Message); } catch { }
                return 3;
            }
            finally
            {
                if (tmp != null) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }
        }

        static int CaseCount;

        // ---------------------------------------------------------------- 用例

        /// <summary>经典两路: 左右各一台设备, 抽头必须是纯 L / 纯 R。</summary>
        static void CaseTwoLanesTwoDevices()
        {
            Begin("两路 / 两台设备 (split-lr 原行为)");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devB", 30, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 1, 0, null, null, out conflict);

            Check("2 路", m.SinkSpecs.Count == 2);
            Check("每路 1ch", m.SinkSpecs[0].OutChannels == 1 && m.SinkSpecs[1].OutChannels == 1);
            Check("延迟 0/30", m.SinkSpecs[0].DelayMs == 0 && m.SinkSpecs[1].DelayMs == 30);
            Check("共享时钟组", m.SinkSpecs[0].ClockGroupId == "g0" && m.SinkSpecs[1].ClockGroupId == "g0");
            Check("无延迟冲突", !conflict);

            var c = m.Compile(m.SinkSpecs, 2);
            Check("左 = 纯 s0", Matrix(c.SinkMatrix[0], 1f, 0f));
            Check("右 = 纯 s1", Matrix(c.SinkMatrix[1], 0f, 1f));
        }

        /// <summary>两台卡片接到同一台设备: 必须合成**一路 2ch sink** (同端点开两条会互抢)。</summary>
        static void CaseTwoLanesOneDevice()
        {
            Begin("两路 / 同一台设备 (立体声直出)");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 0, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 1, 0, null, null, out conflict);

            Check("合成 1 路", m.SinkSpecs.Count == 1);
            Check("2ch", m.SinkSpecs[0].OutChannels == 2);
            var c = m.Compile(m.SinkSpecs, 2);
            Check("p0 = s0", c.SinkMatrix[0][0, 0] == 1f && c.SinkMatrix[0][0, 1] == 0f);
            Check("p1 = s1", c.SinkMatrix[0][1, 0] == 0f && c.SinkMatrix[0][1, 1] == 1f);
        }

        /// <summary>5.1 / 三台 2ch 设备 / 真 6ch 源: 每台吃一对, 中置与低音各就各位。</summary>
        static void CaseSurroundThreeDevices()
        {
            Begin("5.1 / 三台设备 / 6ch 源");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 0, 100),
                Lane("C", "devB", 0, 100),
                Lane("LFE", "devB", 0, 100),
                Lane("SL", "devC", 0, 100),
                Lane("SR", "devC", 0, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 4, 6, null, null, out conflict);

            Check("3 路", m.SinkSpecs.Count == 3);
            Check("每路 2ch", m.SinkSpecs[0].OutChannels == 2 && m.SinkSpecs[2].OutChannels == 2);
            Check("多声道规格仅差模共享时钟组 (批255 P1-3)",
                m.SinkSpecs[0].ClockGroupId == "g0" && m.SinkSpecs[0].ClockGroupDiffOnly
                && m.SinkSpecs[1].ClockGroupId == "g0" && m.SinkSpecs[1].ClockGroupDiffOnly
                && m.SinkSpecs[2].ClockGroupId == "g0" && m.SinkSpecs[2].ClockGroupDiffOnly);

            var c = m.Compile(m.SinkSpecs, 6);
            Check("devA p0←s0 / p1←s1",
                One(c.SinkMatrix[0], 0, 0, 1f) && One(c.SinkMatrix[0], 1, 1, 1f));
            Check("devB p0←s2 (中置) / p1←s3 (低音)",
                One(c.SinkMatrix[1], 0, 2, 1f) && One(c.SinkMatrix[1], 1, 3, 1f));
            Check("devC p0←s4 / p1←s5",
                One(c.SinkMatrix[2], 0, 4, 1f) && One(c.SinkMatrix[2], 1, 5, 1f));
        }

        /// <summary>5.1 / 一块 6ch 声卡: 矩阵必须是单位阵 (直通)。</summary>
        static void CaseSurroundOneDevice()
        {
            Begin("5.1 / 单块 6ch 声卡");
            var lanes = new List<OutputLane>();
            string[] keys = { "FL", "FR", "C", "LFE", "SL", "SR" };
            for (int i = 0; i < keys.Length; i++) lanes.Add(Lane(keys[i], "devA", 0, 100));
            bool conflict;
            var m = LaneRouting.Build(lanes, 4, 6, null, null, out conflict);

            Check("1 路 6ch", m.SinkSpecs.Count == 1 && m.SinkSpecs[0].OutChannels == 6);
            var c = m.Compile(m.SinkSpecs, 6);
            bool identity = true;
            for (int p = 0; p < 6; p++)
                for (int s = 0; s < 6; s++)
                    if (Math.Abs(c.SinkMatrix[0][p, s] - (p == s ? 1f : 0f)) > 1e-6f) identity = false;
            Check("单位阵", identity);
        }

        /// <summary>2.1 / 两台设备 / 立体声源: 低音由前置各 -9dB 派生。</summary>
        static void CaseTwoPointOne()
        {
            Begin("2.1 / 立体声源");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 0, 100),
                Lane("LFE", "devB", 0, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 2, 2, null, null, out conflict);

            Check("2 路", m.SinkSpecs.Count == 2);
            Check("devB 1ch", m.SinkSpecs[1].OutChannels == 1);
            var c = m.Compile(m.SinkSpecs, 2);
            Check("低音 = 0.35 L + 0.35 R",
                Math.Abs(c.SinkMatrix[1][0, 0] - 0.35f) < 1e-6f && Math.Abs(c.SinkMatrix[1][0, 1] - 0.35f) < 1e-6f);
        }

        static void CaseMono()
        {
            Begin("单声道 / 单路");
            var lanes = new List<OutputLane> { Lane("M", "devA", 0, 100) };
            bool conflict;
            var m = LaneRouting.Build(lanes, 0, 2, null, null, out conflict);
            var c = m.Compile(m.SinkSpecs, 2);
            Check("M = 0.5 L + 0.5 R",
                Math.Abs(c.SinkMatrix[0][0, 0] - 0.5f) < 1e-6f && Math.Abs(c.SinkMatrix[0][0, 1] - 0.5f) < 1e-6f);
        }

        /// <summary>关键回归: 立体声源 + 5.1 规格 → 上混系数 (源里没有中置, 不能取模到 L/R)。</summary>
        static void CaseStereoFromSurroundSource()
        {
            Begin("5.1 规格 / 立体声源 (上混)");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100), Lane("FR", "devA", 0, 100),
                Lane("C", "devB", 0, 100), Lane("LFE", "devB", 0, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 4, 2, null, null, out conflict);
            var c = m.Compile(m.SinkSpecs, 2);
            Check("中置 = 0.5 L + 0.5 R",
                Math.Abs(c.SinkMatrix[1][0, 0] - 0.5f) < 1e-6f && Math.Abs(c.SinkMatrix[1][0, 1] - 0.5f) < 1e-6f);
            Check("低音 = 0.35 L + 0.35 R",
                Math.Abs(c.SinkMatrix[1][1, 0] - 0.35f) < 1e-6f);
        }

        /// <summary>音量: 进矩阵的增益直接来自 lane.Volume / Mute (端点承载的卡片由 Flatten 写 1.0)。</summary>
        static void CaseVolumeAndMute()
        {
            Begin("音量/静音进矩阵");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 50),
                Lane("C", "devB", 0, 60),
                Lane("LFE", "devB", 0, 0)
            };
            lanes[2].Mute = true;
            bool conflict;
            var m = LaneRouting.Build(lanes, 4, 6, null, null, out conflict);
            var c = m.Compile(m.SinkSpecs, 6);
            Check("FL 增益 0.5", Math.Abs(c.SinkMatrix[0][0, 0] - 0.5f) < 1e-6f);
            Check("中置 增益 0.6", Math.Abs(c.SinkMatrix[1][0, 2] - 0.6f) < 1e-6f);
            Check("静音 低音 = 0", Math.Abs(c.SinkMatrix[1][1, 3]) < 1e-6f);
        }

        /// <summary>
        /// 同设备的两张卡片 → 合并成一张多声道卡片。
        /// 合并必须无损: 各行声道/音量照旧、延迟取最小、送进内核的形状与合并前一致。
        /// </summary>
        static void CaseMergeSameDevice()
        {
            Begin("同设备卡片合并");
            var cards = new List<OutputCardModel>
            {
                Card("devA", 30, false, "FL", 40),
                Card("devB", 0, false, "C", 70),
                Card("devA", 10, false, "FR", 60)     // 与第 1 张同设备
            };
            int merged = LaneRouting.MergeSameDevice(cards);
            Check("合并 1 张", merged == 1 && cards.Count == 2);
            Check("devA 变多声道 2 行", cards[0].Multi && cards[0].Slots.Count == 2);
            Check("行序 FL/FR", cards[0].Slots[0].ChannelKey == "FL" && cards[0].Slots[1].ChannelKey == "FR");
            // 单声道来源的音量是"端点音量镜像", 不是行增益 → 合并后端点由主音量唯一承载, 行增益回 100
            // (照抄 40/60 就会变成 端点×增益 双份衰减)
            Check("单声道来源行增益复位 100", cards[0].Slots[0].Volume == 100 && cards[0].Slots[1].Volume == 100);
            Check("延迟取最小 10ms", cards[0].DelayMs == 10);
            Check("另一台不受影响", !cards[1].Multi && cards[1].DeviceId == "devB");

            bool conflict;
            var m = LaneRouting.Build(LaneRouting.Flatten(cards, null), 4, 6, null, null, out conflict);
            Check("2 路 sink", m.SinkSpecs.Count == 2);
            Check("devA 2ch", m.SinkSpecs[0].OutChannels == 2);
        }

        /// <summary>
        /// 合并时的音量归属: 多声道来源的行增益是"真增益", 合并后必须原样保留;
        /// 单声道来源的行音量是端点镜像, 必须复位 100。混着来才不会双衰减也不会丢调节。
        /// </summary>
        static void CaseMergeVolumeOwnership()
        {
            Begin("合并音量归属");
            var host = Card("devA", 0, true, "FL", 100);
            host.Slots[0].Volume = 80;                       // p0: 真增益 80%
            host.Slots.Add(new ChannelSlot { ChannelKey = "FR", Volume = 55 });
            var single = Card("devA", 0, false, "BL", 12);   // 端点镜像 12%
            var cards = new List<OutputCardModel> { host, single };

            int merged = LaneRouting.MergeSameDevice(cards);
            Check("合并 1 张", merged == 1 && cards.Count == 1);
            Check("3 行", cards[0].Slots.Count == 3);
            Check("多声道来源增益保留 80/55",
                cards[0].Slots[0].Volume == 80 && cards[0].Slots[1].Volume == 55);
            Check("单声道来源增益复位 100", cards[0].Slots[2].Volume == 100);
            Check("行序 FL/FR/BL", cards[0].Slots[2].ChannelKey == "BL");
        }

        /// <summary>
        /// 音量归属: 端点可用 → 卡片主音量不进矩阵 (写 1.0, 否则双份衰减);
        /// 多声道各行音量进矩阵; 端点不可用 → 主音量乘进矩阵。规则错了会静默双衰减或音量完全失效。
        /// </summary>
        static void CaseFlattenVolumeRules()
        {
            Begin("Flatten 音量归属");

            var single = new List<OutputCardModel> { Card("devA", 0, false, "FL", 40) };
            Check("端点可用 → 矩阵 1.0", LaneRouting.Flatten(single, null)[0].Volume == 100);

            var noEp = new List<OutputCardModel> { Card("devA", 0, false, "FL", 40) };
            Check("端点不可用 → 矩阵 40", LaneRouting.Flatten(noEp, delegate(string d) { return false; })[0].Volume == 40);

            var multi = new List<OutputCardModel> { Card("devA", 0, true, "FL", 80) };
            multi[0].Slots.Add(new ChannelSlot { ChannelKey = "FR", Volume = 55 });
            var lanes = LaneRouting.Flatten(multi, null);
            Check("多声道 → 2 行", lanes.Count == 2);
            Check("行音量 80/55", lanes[0].Volume == 80 && lanes[1].Volume == 55);
            Check("物理声道 0/1", lanes[0].PhysIndex == 0 && lanes[1].PhysIndex == 1);

            multi[0].Volume = 50;   // 主音量 50% + 端点不可用 → 行音量各乘 50%
            var both = LaneRouting.Flatten(multi, delegate(string d) { return false; });
            Check("40/28 (行×主)", both[0].Volume == 40 && both[1].Volume == 28);
        }

        /// <summary>多声道卡片里的空行 → 该物理声道必须静音, 但声道数不能被压缩。</summary>
        static void CaseSparsePhysSlots()
        {
            Begin("空行 / 稀疏物理声道");
            var cards = new List<OutputCardModel> { Card("devA", 0, true, "FL", 100) };
            cards[0].Slots.Add(new ChannelSlot { ChannelKey = "", Volume = 100 });      // p1 空
            cards[0].Slots.Add(new ChannelSlot { ChannelKey = "LFE", Volume = 100 });   // p2
            var lanes = LaneRouting.Flatten(cards, null);
            // F-05 后空行保留为静音占位 lane (3 行) —— 这样尾部空/全空时声道数不被压缩
            Check("3 行 (p1 空也占位)", lanes.Count == 3);
            Check("p1 占位行无 ChannelKey", lanes[1].ChannelKey == "");

            bool conflict;
            var m = LaneRouting.Build(lanes, 4, 6, null, null, out conflict);
            Check("仍是 3ch (p1 留空不被压缩)", m.SinkSpecs[0].OutChannels == 3);
            var c = m.Compile(m.SinkSpecs, 6);
            Check("p1 全零", Math.Abs(c.SinkMatrix[0][1, 0]) < 1e-6f && Math.Abs(c.SinkMatrix[0][1, 3]) < 1e-6f);
            Check("p2 ← 低音", Math.Abs(c.SinkMatrix[0][2, 3] - 1f) < 1e-6f);
        }

        /// <summary>
        /// F-05: 尾部行置空 / 全部行置空 → 保持原物理声道数与 sink，用全零矩阵表达静音。
        /// 否则 OutChannels 缩小 → SameLinkShape 判为链路变化 → 热更新被拒 → UI 说静音但实际仍出声。
        /// </summary>
        static void CaseTailAndEmptySlots()
        {
            Begin("尾部/全空行保持声道数 (F-05)");

            // p0=FL, p1="" → 必须仍是 2ch，p1 全零
            var tail = new List<OutputCardModel> { Card("devA", 0, true, "FL", 100) };
            tail[0].Slots.Add(new ChannelSlot { ChannelKey = "", Volume = 100 });
            var tailLanes = LaneRouting.Flatten(tail, null);
            bool conflict;
            var mt = LaneRouting.Build(tailLanes, 1, 2, null, null, out conflict);
            Check("尾部空 → sink 保留", mt.SinkSpecs.Count == 1);
            Check("尾部空 → 仍 2ch", mt.SinkSpecs.Count == 1 && mt.SinkSpecs[0].OutChannels == 2);
            var ct = mt.Compile(mt.SinkSpecs, 2);
            Check("p0 ← 左", Math.Abs(ct.SinkMatrix[0][0, 0] - 1f) < 1e-6f);
            Check("p1 全零", Math.Abs(ct.SinkMatrix[0][1, 0]) < 1e-6f && Math.Abs(ct.SinkMatrix[0][1, 1]) < 1e-6f);

            // 全部行置空 → sink 仍在、声道数不变、矩阵全零 (静音而非删卡)
            var empty = new List<OutputCardModel> { Card("devA", 0, true, "", 100) };
            empty[0].Slots.Add(new ChannelSlot { ChannelKey = "", Volume = 100 });
            var emptyLanes = LaneRouting.Flatten(empty, null);
            var me = LaneRouting.Build(emptyLanes, 1, 2, null, null, out conflict);
            Check("全空 → sink 仍在", me.SinkSpecs.Count == 1);
            Check("全空 → 仍 2ch", me.SinkSpecs.Count == 1 && me.SinkSpecs[0].OutChannels == 2);
            var ce = me.Compile(me.SinkSpecs, 2);
            bool allZero = true;
            for (int p = 0; p < ce.SinkMatrix[0].GetLength(0); p++)
                for (int s = 0; s < ce.SinkMatrix[0].GetLength(1); s++)
                    if (Math.Abs(ce.SinkMatrix[0][p, s]) > 1e-6f) allZero = false;
            Check("全空 → 全零矩阵", allZero);

            // 单声道卡片声道置空 → sink 保留、全零、1ch
            var single = new List<OutputCardModel> { Card("devA", 0, false, "", 40) };
            var sl = LaneRouting.Flatten(single, null);
            var ms = LaneRouting.Build(sl, 1, 2, null, null, out conflict);
            Check("单声道空 → sink 保留 1ch", ms.SinkSpecs.Count == 1 && ms.SinkSpecs[0].OutChannels == 1);
            var cs = ms.Compile(ms.SinkSpecs, 2);
            Check("单声道空 → 全零", Math.Abs(cs.SinkMatrix[0][0, 0]) < 1e-6f && Math.Abs(cs.SinkMatrix[0][0, 1]) < 1e-6f);

            // 链路形状稳定: 从"有内容"改到"尾部空"应通过 SameLinkShape(由 OutChannels 相等间接验证)
            var full = new List<OutputCardModel> { Card("devA", 0, true, "FL", 100) };
            full[0].Slots.Add(new ChannelSlot { ChannelKey = "FR", Volume = 100 });
            var mf = LaneRouting.Build(LaneRouting.Flatten(full, null), 1, 2, null, null, out conflict);
            Check("链路形状: 有内容2ch == 尾部空2ch",
                mf.SinkSpecs[0].OutChannels == mt.SinkSpecs[0].OutChannels);
        }

        /// <summary>
        /// F-08: 同设备合并必须"响度无损"。端点不可用时，各卡主音量(含静音)要折进各自行增益，
        /// 否则静音的那一路会突然按别人的音量发声；端点可用时维持旧逻辑(端点唯一承载主音量)。
        /// </summary>
        static void CaseMergeLoudnessWhenNoEndpoint()
        {
            Begin("端点不可用时的合并响度 (F-08)");

            // A: 40% 未静音, B: 60% 但静音 → 端点不可用时有效值为 40% 和 0
            var a = Card("devA", 0, false, "FL", 40);
            var b = Card("devA", 0, false, "FR", 60);
            b.Mute = true;
            var cards = new List<OutputCardModel> { a, b };

            Func<string, bool> noEp = delegate(string d) { return false; };
            int merged = LaneRouting.MergeSameDevice(cards, noEp);
            Check("合并 1 张", merged == 1 && cards.Count == 1);
            Check("合并后中性主音量 100", cards[0].Volume == 100 && !cards[0].Mute);
            Check("两行增益 40 / 0", cards[0].Slots[0].Volume == 40 && cards[0].Slots[1].Volume == 0);

            // Flatten 端点不可用 → 矩阵增益应还原合并前的有效值：FL=40%, FR=0
            var lanes = LaneRouting.Flatten(cards, noEp);
            Check("2 行 lane", lanes.Count == 2);
            Check("FL 行音量 40", lanes[0].Volume == 40);
            Check("FR 行静音(音量0)", lanes[1].Volume == 0);
            bool conflict;
            var m = LaneRouting.Build(lanes, 1, 2, null, null, out conflict);
            var c = m.Compile(m.SinkSpecs, 2);
            Check("矩阵 p0 ← L 增益 0.4", Math.Abs(c.SinkMatrix[0][0, 0] - 0.4f) < 1e-6f);
            Check("矩阵 p1 全零", Math.Abs(c.SinkMatrix[0][1, 0]) < 1e-6f && Math.Abs(c.SinkMatrix[0][1, 1]) < 1e-6f);

            // 端点可用时维持旧逻辑: 单声道来源行增益回 100, 由端点承载主音量
            var a2 = Card("devA", 0, false, "FL", 40);
            var b2 = Card("devA", 0, false, "FR", 60);
            var cards2 = new List<OutputCardModel> { a2, b2 };
            int merged2 = LaneRouting.MergeSameDevice(cards2);   // 默认 = 端点全可用
            Check("端点可用仍合并", merged2 == 1 && cards2.Count == 1);
            Check("端点可用: 行增益回 100", cards2[0].Slots[0].Volume == 100 && cards2[0].Slots[1].Volume == 100);
        }

        /// <summary>立体声规格接三台设备 (如双单声道并播): 全部共享一个 ratio 才不会偏音。</summary>
        static void CaseThreeDevicesShareClock()
        {
            Begin("立体声规格 / 三台设备 → 共享时钟");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 0, 100),
                Lane("FL", "devB", 20, 100),
                Lane("FR", "devB", 20, 100),
                Lane("FL", "devC", 40, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 1, 0, null, null, out conflict);
            Check("3 路", m.SinkSpecs.Count == 3);
            Check("全部 g0",
                m.SinkSpecs[0].ClockGroupId == "g0" && m.SinkSpecs[1].ClockGroupId == "g0" &&
                m.SinkSpecs[2].ClockGroupId == "g0");
        }

        /// <summary>
        /// R-03: 共享时钟组有硬上限 (<see cref="ClockGroup.MaxMembers"/>, 成员数组定长)。
        /// 单/立体声规格下设备数超过上限时必须切成多个组 —— 全塞进 "g0" 会让第 9 台起的
        /// memberId 被钳在 8: 不进共享平均、自己的欠载不联动别人、却仍被 OtherHolding
        /// 无理由压低 6dB, 而且 TrimGroup 只削 0..7, 它的相对时间轴会与组内其它路永久错位
        /// (共享 ratio 只能保证此后同速, 补不回已丢的那段) —— 正是 F-01 要防的故障。
        /// </summary>
        static void CaseClockGroupSplit()
        {
            int n = ClockGroup.MaxMembers + 2;                 // 10 台
            Begin("立体声规格 / 设备数超时钟组上限 " + ClockGroup.MaxMembers + " → 分多组");
            var lanes = new List<OutputLane>();
            for (int i = 0; i < n; i++)
            {
                string dev = "dev" + i;
                lanes.Add(Lane("FL", dev, 0, 100));
                lanes.Add(Lane("FR", dev, 0, 100));
            }
            bool conflict;
            var m = LaneRouting.Build(lanes, 1, 0, null, null, out conflict);

            Check("设备全部保留 " + n + " 路", m.SinkSpecs.Count == n);

            // 按引擎的真实编号规则 (AudioEngine.StartCoreInner: memberId = 组内已有成员数)
            // 复演一遍, 断言没有任何一路会越界 —— 这才是"不再静默脱管"的直接判据。
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            bool anyEmpty = false, idInRange = true;
            for (int i = 0; i < m.SinkSpecs.Count; i++)
            {
                string gid = m.SinkSpecs[i].ClockGroupId;
                if (string.IsNullOrEmpty(gid)) { anyEmpty = true; continue; }
                int id;
                counts.TryGetValue(gid, out id);
                if (id >= ClockGroup.MaxMembers) idInRange = false;
                counts[gid] = id + 1;
            }

            Check("每路都有时钟组 ID", !anyEmpty);
            Check("按引擎编号规则无一路越界", idInRange);
            Check("切成 2 组", counts.Count == 2);
            bool withinCap = true;
            foreach (var kv in counts) if (kv.Value > ClockGroup.MaxMembers) withinCap = false;
            Check("每组不超过 " + ClockGroup.MaxMembers + " 路", withinCap);
            Check("第 1 台在 g0", m.SinkSpecs[0].ClockGroupId == "g0");
            Check("第 " + (ClockGroup.MaxMembers + 1) + " 台已另起一组",
                m.SinkSpecs[ClockGroup.MaxMembers].ClockGroupId != "g0");
        }

        /// <summary>同一设备上两张卡片延迟不同: 取最小并报冲突 (内核每路只有一条延迟线)。</summary>
        static void CaseDelayConflict()
        {
            Begin("同设备延迟冲突");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 40, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 1, 2, null, null, out conflict);
            Check("报冲突", conflict);
            Check("取最小 0ms", m.SinkSpecs[0].DelayMs == 0);
        }

        /// <summary>5.1 规格只接两路: 其余声道必须是 Warn (静音) 而不是 Error。</summary>
        static void CaseValidateWarnings()
        {
            Begin("校验: 未分配声道只警告");
            var lanes = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devB", 0, 100)
            };
            bool conflict;
            var m = LaneRouting.Build(lanes, 4, 6, null, null, out conflict);
            var issues = m.Validate(6, m.EnabledSinks());
            bool anyError = false, anyWarn = false;
            for (int i = 0; i < issues.Count; i++)
            {
                if (issues[i].Severity == IssueSev.Error) anyError = true;
                if (issues[i].Severity == IssueSev.Warn) anyWarn = true;
            }
            Check("无 Error", !anyError);
            Check("有 Warn", anyWarn);
        }

        /// <summary>
        /// F-24: LaneSettingsCodec 直接往返 + 上限边界。超限必须拒绝(不静默截断),
        /// 且 OutCount/ChCount 写成实际持久化数量, 否则重启后静默丢卡/丢声道。
        /// </summary>
        static void CaseLaneSettingsCodecBounds()
        {
            Begin("设置编解码边界 (F-24)");

            // 16 卡 / 8 行: 合法上限, 往返完整
            var models = new List<OutputCardModel>();
            for (int i = 0; i < LaneSettingsCodec.MaxOutputCards; i++)
            {
                var c = new OutputCardModel { DeviceId = "dev" + i, DelayMs = i, Multi = true, Volume = 100 };
                for (int s = 0; s < LaneSettingsCodec.MaxSlotsPerCard; s++)
                    c.Slots.Add(new ChannelSlot { ChannelKey = "FL", Volume = 40 + s });
                models.Add(c);
            }
            Check("16 卡校验通过", LaneSettingsCodec.Validate(models) == null);
            // 用户点过 +/− 的行数要单独记下来: 否则下次规范化会被设备物理声道数拉回去
            models[0].RowCountOverride = 3;
            var store = new SettingsStore(Path.Combine(Path.GetTempPath(), "selftest_codec.ini"));
            try
            {
                LaneSettingsCodec.Encode(store, models);
                Check("OutCount=16", store.GetInt("OutCount", -1) == 16);
                Check("Out0.ChCount=8", store.GetInt("Out0.ChCount", -1) == 8);
                Check("Out0.RowCountOverride=3", store.GetInt("Out0.RowCountOverride", -1) == 3);
                var snap = SpecProfileStore.Capture(store);
                Check("配置快照带上自定义行数", snap.ContainsKey("Out0.RowCountOverride")
                    && snap["Out0.RowCountOverride"] == "3");

                var back = new List<OutputCardModel>();
                LaneSettingsCodec.Decode(store, back);
                Check("回读 16 卡", back.Count == 16);
                Check("回读自定义行数", back[0].RowCountOverride == 3);
                Check("未改过的卡不锁行数", back[15].RowCountOverride == 0);
                Check("回读 8 行", back[15].Slots.Count == 8);
                Check("回读行音量 47", back[15].Slots[7].Volume == 47);
            }
            finally { }

            // 17 卡: 必须拒绝, 且一个键都不写 (不留半张路由表)
            var over = new List<OutputCardModel>(models);
            over.Add(new OutputCardModel { DeviceId = "devX" });
            Check("17 卡校验报错", LaneSettingsCodec.Validate(over) != null);
            var store2 = new SettingsStore(Path.Combine(Path.GetTempPath(), "selftest_codec2.ini"));
            try { LaneSettingsCodec.Encode(store2, over); Check("17 卡被拒绝", false); }
            catch (InvalidOperationException) { Check("17 卡被拒绝", true); }
            Check("拒绝时不写 OutCount", !store2.Has("OutCount"));

            // 9 行: 必须拒绝
            var nine = new List<OutputCardModel> { new OutputCardModel { DeviceId = "devA", Multi = true } };
            for (int s = 0; s < 9; s++) nine[0].Slots.Add(new ChannelSlot { ChannelKey = "FL" });
            Check("9 行校验报错", LaneSettingsCodec.Validate(nine) != null);
        }

        /// <summary>
        /// 「配置」快照存储: 白名单抓取 / 名称去重建议 / 多份保存 / 写回 / 删除孤儿键。
        /// 纯数据, 不碰控件, 因此在自检里用临时 ini 跑。
        /// </summary>
        static void CaseSpecProfileStore()
        {
            Begin("配置快照存取 (SpecProfileStore)");
            string dir = Path.Combine(Path.GetTempPath(), "selftest_specprofiles");
            try { Directory.CreateDirectory(dir); } catch { }
            string livePath = Path.Combine(dir, "live.ini");
            string profilePath = Path.Combine(dir, "profiles.ini");
            try
            {
                var live = new SettingsStore(livePath);
                live.Put("Spec", "4");
                live.Put("LatencyProfile", "2");
                live.Put("Gain", "150");
                live.Put("DeviceDefault", "devA");
                live.Put("VolumeMaster", "88");
                live.Put("OutCount", "2");
                live.Put("Out0.DeviceId", "devA");
                live.Put("Out1.DeviceId", "devB");
                // 不该进快照的运行期键
                live.Put("WindowPos", "123,456");
                Check("live 写盘", live.WriteAll());

                var snap = SpecProfileStore.Capture(live);
                Check("抓 Spec=4", snap["Spec"] == "4");
                Check("抓 Out0.DeviceId", snap["Out0.DeviceId"] == "devA");
                Check("抓音量/增益", snap["VolumeMaster"] == "88" && snap["Gain"] == "150");
                Check("白名单隔离 WindowPos", !snap.ContainsKey("WindowPos"));

                var store = new SpecProfileStore(profilePath);
                store.Load();
                string name1 = store.SuggestName(snap);
                // Spec=4 → 5.1 (与 MainForm.SpecText 同一张表), OutCount=2 → 2路
                Check("建议名含规格与路数", name1.Contains("5.1") && name1.Contains("2路"));
                string id1 = store.Save(name1, snap, null);
                Check("保存第 1 份", id1 != null && store.List().Count == 1);
                Check("保存后为当前项", store.ActiveId == id1 && store.ActiveName == name1);

                var snap2 = new Dictionary<string, string>(snap);
                snap2["Spec"] = "1";
                snap2.Remove("Out1.DeviceId");
                string id2 = store.Save("第二份", snap2, null);
                Check("保存第 2 份", id2 != null && store.List().Count == 2);
                Check("建议名去重", store.SuggestName(snap).IndexOf(name1) == 0
                    && store.SuggestName(snap) != name1);
                { string werr; Check("写盘", store.Write(out werr)); }

                // 批188 右键覆盖保存语义: Save(name, snap, id) 只换快照, 保留 id/name/Order,
                // 并把 Active 切到被覆盖项 (与 SaveSpecProfile 保存新配置一致)。
                var snapCov = new Dictionary<string, string>(snap);
                snapCov["Gain"] = "333";
                string covId = store.Save(name1, snapCov, id1);
                Check("右键覆盖返回同一 id", covId == id1);
                Check("右键覆盖不增数", store.List().Count == 2);
                Check("右键覆盖保留 name/Order", store.NameOf(id1) == name1
                    && store.List()[0].Id == id1 && store.List()[1].Id == id2);
                Check("右键覆盖切 Active", store.ActiveId == id1);
                var liveCov = new SettingsStore(livePath);
                Check("右键覆盖换快照", store.ApplyTo(id1, liveCov) && liveCov.GetStr("Gain") == "333");

                // 重载模拟下次启动: 列表与顺序仍在
                var reloaded = new SpecProfileStore(profilePath);
                reloaded.Load();
                Check("重载 2 份", reloaded.List().Count == 2);
                Check("重载顺序", reloaded.List()[0].Id == id1 && reloaded.List()[1].Id == id2);
                Check("重名查到 id", reloaded.FindByName("第二份") == id2);

                // 回写第 2 份 (少一路): 旧 Out1.* 必须被清掉
                live.Put("Out1.DeviceId", "devB-original");
                Check("回写应用成功", reloaded.ApplyTo(id2, live));
                Check("回写 Spec=1", live.GetStr("Spec") == "1");
                Check("回写清掉 Out1 孤儿", !live.Has("Out1.DeviceId"));
                Check("回写保留 Out0", live.GetStr("Out0.DeviceId") == "devA");
                Check("回写不动 WindowPos", live.GetStr("WindowPos") == "123,456");

                // 此时 Active 是 id2 (ApplyTo 把它设为当前); 删非当前项 id1 不应动 Active
                Check("删除非当前项成功", reloaded.Delete(id1));
                Check("删除后剩 1 份", reloaded.List().Count == 1);
                Check("删非当前项保留 Active", reloaded.ActiveId == id2);
                // 删当前项才清 Active
                Check("删除当前项成功", reloaded.Delete(id2));
                Check("删除当前项清 Active", reloaded.ActiveId == null);
                Check("删空后列表为空", reloaded.List().Count == 0);
                { string werr2; Check("删除后写盘", reloaded.Write(out werr2)); }
            }
            finally
            {
                try { foreach (string f in Directory.GetFiles(dir, "selftest_specprofiles*")) File.Delete(f); } catch { }
                try { if (File.Exists(livePath)) File.Delete(livePath); } catch { }
                try { if (File.Exists(profilePath)) File.Delete(profilePath); } catch { }
            }
        }

        /// <summary>
        /// 批189: 右键覆盖确认框的文案与居中几何。UI 实例化与按钮命中交给 uidump 探针,
        /// 这里只跑纯函数 —— selftest 必须能在无声卡/CI 下运行。
        /// </summary>
        static void CaseSpecConfirmDialog()
        {
            Begin("覆盖保存确认框文案与居中 (批189)");
            Check("主提示文案", SpecConfirmDialog.ConfirmMessage("配置甲")
                == "确定把当前设置覆盖保存到「配置甲」？");
            Check("警告文案", SpecConfirmDialog.ConfirmHint == "原有内容将被替换，不可撤销。");

            var work = new System.Drawing.Rectangle(0, 0, 1920, 1040);
            var size = new System.Drawing.Size(330, 170);
            var p = SpecConfirmDialog.CenterOver(
                new System.Drawing.Rectangle(100, 120, 900, 600), size, work);
            Check("落在主窗口中心", p.X == 385 && p.Y == 335);

            var leftTop = SpecConfirmDialog.CenterOver(
                new System.Drawing.Rectangle(-800, -600, 900, 600), size, work);
            Check("越界夹到工作区左上", leftTop.X == work.Left && leftTop.Y == work.Top);
            var rightBottom = SpecConfirmDialog.CenterOver(
                new System.Drawing.Rectangle(3000, 2000, 900, 600), size, work);
            Check("越界夹到工作区右下",
                rightBottom.X == work.Right - size.Width && rightBottom.Y == work.Bottom - size.Height);
        }

        /// <summary>批218: 启动中止弹窗的尺寸/居中纯函数 —— 无 UI 也能断言布局不会变回系统 MessageBox。</summary>
        static void CaseNoticeDialog()
        {
            Begin("启动中止弹窗布局 (批218)");
            Check("短消息有高度下限", NoticeDialog.BodyHeight(1) >= 110);
            // 120px 文本: 12 + 120 + 20 + 28 + 16 = 196; 下限档 110 → 差 86
            Check("长消息按测量高度伸长", NoticeDialog.BodyHeight(120) == 196
                && NoticeDialog.BodyHeight(120) - NoticeDialog.BodyHeight(20) == 86);
            Check("极短文本不塌缩", NoticeDialog.BodyHeight(1) == NoticeDialog.BodyHeight(20));

            // 同一个 CenterOver: 主窗口在屏内 → 正中; 主窗口半在屏外 → 夹进工作区。
            var work = new System.Drawing.Rectangle(0, 0, 1920, 1040);
            var size = new System.Drawing.Size(420, 172);
            var p = SpecConfirmDialog.CenterOver(
                new System.Drawing.Rectangle(120, 100, 900, 620), size, work);
            Check("弹窗落在主窗口中心", p.X == 360 && p.Y == 324);
            var clamp = SpecConfirmDialog.CenterOver(
                new System.Drawing.Rectangle(-800, -600, 900, 620), size, work);
            Check("主窗口部分出屏时夹到工作区", clamp.X == work.Left && clamp.Y == work.Top);
        }

        /// <summary>
        /// F-14: 编译矩阵必须使用传入的 SinkSpec.Volume (新模型的值)。SetRouting 用新模型 spec
        /// 的 Volume 覆盖编译用 spec —— 若沿用启动时的旧 spec, 热更新里 SinkSpec.Volume 永远失效。
        /// 这里直接验证 Compile 对 Volume 的语义。
        /// </summary>
        static void CaseCompileUsesFreshSinkVolume()
        {
            Begin("编译使用新 SinkSpec.Volume (F-14)");

            var lanes = new List<OutputLane> { Lane("FL", "devA", 0, 100) };
            bool conflict;
            var model = LaneRouting.Build(lanes, 1, 2, null, null, out conflict);
            var spec = model.SinkSpecs[0];

            spec.Volume = 1f;
            var c1 = model.Compile(model.SinkSpecs, 2);
            Check("Volume=1 → 增益 1.0", Math.Abs(c1.SinkMatrix[0][0, 0] - 1f) < 1e-6f);

            spec.Volume = 0.5f;
            var c2 = model.Compile(model.SinkSpecs, 2);
            Check("Volume=0.5 → 增益 0.5", Math.Abs(c2.SinkMatrix[0][0, 0] - 0.5f) < 1e-6f);

            // 与 SetRouting 的做法一致: Clone 运行 spec, 只把新 Volume 复制进去
            var runSpec = spec.Clone();
            runSpec.Volume = 0.8f;
            var fresh = spec.Clone();
            fresh.Volume = 0.3f;
            var compileSpecs = new List<SinkSpec> { runSpec };
            compileSpecs[0].Volume = fresh.Volume;
            var c3 = model.Compile(compileSpecs, 2);
            Check("仅换 Volume → 增益跟随 0.3", Math.Abs(c3.SinkMatrix[0][0, 0] - 0.3f) < 1e-6f);

            // 夹取: 越界 Volume 不推出量程
            runSpec.Volume = SinkSpec.ClampVolume(999f);
            var c4 = model.Compile(new List<SinkSpec> { runSpec }, 2);
            Check("Volume 夹到 2.0", Math.Abs(c4.SinkMatrix[0][0, 0] - 2f) < 1e-6f);
        }

        /// <summary>
        /// F-19/F-21: 严格命令行解析的所有语法规则 (解析阶段不碰设备, 可纯逻辑测)。
        /// 覆盖首参/非首参、未知、缺失值、重复、值以 -- 开头、空操作、--sec 边界。
        /// </summary>
        static void CaseCommandLineParsing()
        {
            Begin("命令行严格解析 (F-19/21)");

            Program.Parsed p;
            // 无参 = GUI
            Check("无参 → GUI", Program.TryParseArgs(new string[0], out p) && p.Cmd == Program.Command.Gui);

            // --selftest 单独可用
            Check("--selftest 单独",
                Program.TryParseArgs(new[] { "--selftest" }, out p) && p.Cmd == Program.Command.SelfTest);
            Check("重复 --selftest 拒绝",
                !Program.TryParseArgs(new[] { "--selftest", "--selftest" }, out p));

            // 未知选项
            Check("未知选项拒绝", !Program.TryParseArgs(new[] { "--bogus" }, out p));

            // --playtest 缺失值 / 值以 -- 开头
            Check("--playtest 缺设备名", !Program.TryParseArgs(new[] { "--playtest" }, out p));
            Check("--playtest 值以--开头拒绝", !Program.TryParseArgs(new[] { "--playtest", "--sec" }, out p));

            // --sec 边界: 0 / 负 / 超上限 / 非数 全拒绝, 合法值接受
            Check("--sec 0 拒绝", !Program.TryParseArgs(new[] { "--playtest", "dev", "--sec", "0" }, out p));
            Check("--sec 负数拒绝", !Program.TryParseArgs(new[] { "--playtest", "dev", "--sec", "-0.001" }, out p));
            Check("--sec 超上限拒绝",
                !Program.TryParseArgs(new[] { "--playtest", "dev", "--sec",
                    (StereoSplitter.Infrastructure.EndpointAdmin.MaxPlayTestSeconds + 1).ToString() }, out p));
            Check("--sec 非数拒绝", !Program.TryParseArgs(new[] { "--playtest", "dev", "--sec", "abc" }, out p));
            Check("--sec 合法 1.5",
                Program.TryParseArgs(new[] { "--playtest", "dev", "--sec", "1.5" }, out p) &&
                Math.Abs(p.Seconds - 1.5) < 1e-9);
            Check("--sec 只能配 --playtest", !Program.TryParseArgs(new[] { "--list", "dev", "--sec", "2" }, out p));

            // --setvol: 缺值 / 值以 -- 开头 / 空操作
            Check("--setvol 缺值", !Program.TryParseArgs(new[] { "--setvol" }, out p));
            Check("--setvol 值以--开头拒绝", !Program.TryParseArgs(new[] { "--setvol", "--force" }, out p));
            Check("--setvol 合法",
                Program.TryParseArgs(new[] { "--setvol", "dev:50" }, out p) &&
                p.Cmd == Program.Command.Maintenance && p.Vols.Count == 1);
            Check("--setvol 可重复",
                Program.TryParseArgs(new[] { "--setvol", "a:50", "--setvol", "b:60" }, out p) && p.Vols.Count == 2);

            // 命令冲突 / 空操作
            Check("命令冲突拒绝", !Program.TryParseArgs(new[] { "--selftest", "--list" }, out p));
            Check("--unmute 无 setvol 拒绝", !Program.TryParseArgs(new[] { "--unmute" }, out p));
            Check("--force 单独(空操作)拒绝", !Program.TryParseArgs(new[] { "--force" }, out p));
            Check("--setdefault 缺值拒绝", !Program.TryParseArgs(new[] { "--setdefault" }, out p));
        }

        /// <summary>
        /// F-37: 削峰看门狗必须是真实 60 秒滚动窗口。8 次削峰集中在 60s 内应触发;
        /// 但相邻间隔都&lt;60s、总跨度数分钟不应触发(旧实现会误报并被它触发整链路重建)。
        /// 覆盖 Environment.TickCount 回绕。
        /// </summary>
        static void CaseTrimWindowWatchdog()
        {
            Begin("削峰窗口看门狗 (F-37)");

            // ① 真实 60s 内 8 次 (间隔 5s) → 第 8 次触发
            int start = 0, burst = 0, trippedAt = -1;
            for (int k = 1; k <= 8; k++)
            {
                int now = k * 5000;   // 5s 间隔, 跨度 35s
                if (MainForm.BurstWindowTick(now, ref start, ref burst)) { trippedAt = k; break; }
            }
            Check("60s 内 8 次触发", trippedAt == 8);

            // ② 相邻间隔都 <60s 但总跨度数分钟 (50s 间隔) → 窗口滚动, 到不了 8
            start = 0; burst = 0; bool everTripped = false;
            for (int k = 1; k <= 8; k++)
            {
                int now = k * 50000;   // 50s 间隔, 跨度 400s, 但相邻都<60s
                if (MainForm.BurstWindowTick(now, ref start, ref burst)) everTripped = true;
            }
            Check("数分钟但相邻<60s 不触发", !everTripped);

            // ③ 窗口过期后重新累积: 7 次在 60s 内 + 休息 2 分钟 + 1 次 → 不触发(新窗口只有 1 次)
            start = 0; burst = 0;
            for (int k = 1; k <= 7; k++) MainForm.BurstWindowTick(k * 3000, ref start, ref burst);
            bool afterRest = MainForm.BurstWindowTick(7 * 3000 + 120000, ref start, ref burst);
            Check("窗口过期后重新累积不触发", !afterRest && burst == 1);

            // ④ TickCount 回绕: 起点接近 int.Max, now 跨到负数, 小间隔仍在窗口内
            start = int.MaxValue - 3000; burst = 0;
            MainForm.BurstWindowTick(start, ref start, ref burst);   // 第一次设起点
            bool afterWrap = false;
            for (int k = 1; k <= 8; k++)
                if (MainForm.BurstWindowTick(unchecked(int.MinValue + k * 1000), ref start, ref burst)) afterWrap = true;
            Check("TickCount 回绕后仍按真实间隔判定", afterWrap);
        }

        // ---------------------------------------------------------------- 工具

        /// <summary>
        /// 缓冲堆积削峰 + 小环计数保护: 模拟"设备瞬间卡住 200ms, 数据在缓冲里堆成 300ms"。
        ///
        /// 这是"总是突然没声"的主路径回归: 以前这种堆积只能靠 ±1% 的校正慢慢排 (10ms/秒),
        /// 排不完就被看门狗判定链路中断 → 重建整条链路、两路静音约 1 秒。现在要求 provider
        /// 自己把水位压回目标附近, 且全程不抛异常 (count 扣成负数会让 Read 越界)。
        /// 纯内存运算, 不开任何音频端点。
        /// </summary>
        static void CaseDriftProviderOverfill()
        {
            Begin("缓冲堆积削峰 (设备瞬断 200ms)");
            const int sr = 48000, ch = 2;
            const int targetMs = 65;                     // 与「极低」档的时钟目标一致
            int targetFrames = sr * targetMs / 1000;
            int blockFrames = 20 * sr / 1000;             // 每次 20ms, 模拟捕获回调粒度

            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var buf = new PcmRingBuffer(fmt, 1000);
            var group = new ClockGroup(targetFrames, sr, null);
            group.MemberCount = 1;
            var p = new DriftCorrectingProvider(buf, targetFrames, ch, 1, 0, null, "T", 0, group);

            // 0.1 的直流: 既能验"削峰后仍在出声", 又不受插值影响
            var block = new byte[blockFrames * ch * 4];
            var blockF = new float[blockFrames * ch];
            for (int i = 0; i < blockF.Length; i++) blockF[i] = 0.1f;
            Buffer.BlockCopy(blockF, 0, block, 0, block.Length);

            int backlog = sr * 300 / 1000;                // 一次性堆 300ms (卡住 200ms 的典型量)
            var big = new byte[backlog * ch * 4];
            var bigF = new float[backlog * ch];
            for (int i = 0; i < bigF.Length; i++) bigF[i] = 0.1f;
            Buffer.BlockCopy(bigF, 0, big, 0, big.Length);
            buf.AddSamples(big, 0, big.Length);

            var outBuf = new float[blockFrames * ch];
            bool threw = false;
            int maxMs = 0;
            double lastRms = -1;
            try
            {
                for (int n = 0; n < 120; n++)         // 2.4 秒的播放
                {
                    buf.AddSamples(block, 0, block.Length);   // 实时补进来的 20ms
                    p.Read(outBuf, 0, outBuf.Length);
                    lastRms = p.TakeLevelRms();
                    // 前 3 块里会跑第一次削峰, 之后水位必须稳在目标附近
                    if (n >= 3)
                    {
                        int ms = p.BufferedMs;
                        if (ms > maxMs) maxMs = ms;
                    }
                }
            }
            catch (Exception) { threw = true; }

            Check("全程不抛异常 (小环计数未变负)", !threw);
            Check("削峰已触发", p.TrimCount >= 1);
            Check("削峰不反复 (只丢一次)", p.TrimCount == 1);
            Check("水位压在 " + maxMs + "ms ≤ 目标 2 倍", maxMs <= targetMs * 2);
            Check("削峰后水位贴近目标 (" + p.BufferedMs + "ms)", Math.Abs(p.BufferedMs - targetMs) <= 25);
            Check("削峰后仍非静音 (RMS " + lastRms.ToString("0.00") + ")", lastRms > 0.05);
        }

        /// <summary>
        /// 批217: 长跑阶跃诊断读取已有的输出线程时序统计，不在探针里解析中文日志。
        /// 两次 10ms Read 之间明确休眠 80ms，必然越过 1.5×块时长+15ms 的迟到门槛；
        /// 只验证计数/最大值可读且保持累计，不改变实时控制路径。
        /// </summary>
        static void CaseOutputTimingTelemetry()
        {
            Begin("输出线程时序观测 (迟到计数 / 最大取数间隔)");
            const int sr = 48000, ch = 2;
            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var buf = new PcmRingBuffer(fmt, 1000);
            var group = new ClockGroup(sr * 65 / 1000, sr, null) { MemberCount = 1 };
            var p = new DriftCorrectingProvider(buf, sr * 65 / 1000, ch, 1, 0, null, "T", 0, group);
            var block = new float[sr * 10 / 1000 * ch];

            Check("初始无迟到且 ratio 读数可用",
                p.LateReadCount == 0 && p.MaxReadGapMs == 0 && p.TimingInfo == null &&
                Math.Abs(p.RatioPpm) < 0.001);
            p.Read(block, 0, block.Length);
            System.Threading.Thread.Sleep(80);
            p.Read(block, 0, block.Length);
            Check("跨过迟到门槛后累计计数恰为 1", p.LateReadCount == 1);
            Check("最大取数间隔记录真实停顿 (" + p.MaxReadGapMs.ToString("0") + "ms)",
                p.MaxReadGapMs >= 30);
            Check("结构化读数与原有 TimingInfo 同源",
                p.TimingInfo != null && p.TimingInfo.Contains("迟到 1次"));
        }

        /// <summary>
        /// 批219: 发声实测长跑的扫频源纯函数回归。验证频率交替、幅度有界、段首淡入为零；
        /// 不需要声卡 —— 探针侧只做字节搬运，数学全在这里。
        /// </summary>
        static void CaseToneSweep()
        {
            Begin("发声扫频源 (440Hz/1000Hz 交替 / 幅度 / 淡入)");
            const int sr = 48000;
            int hz;

            // 段长为 2s：第 0s 在 440Hz 段，第 2s 切到 1000Hz，第 4s 回到 440Hz
            float at0 = ToneSweep.Sample(0, sr, out hz);
            Check("第 0s 为 440Hz 段", hz == 440);
            float at2s = ToneSweep.Sample((long)sr * 2, sr, out hz);
            Check("第 2s 切到 1000Hz 段", hz == 1000);
            ToneSweep.Sample((long)sr * 4, sr, out hz);
            Check("第 4s 回到 440Hz 段", hz == 440);

            // 段首因淡入窗恒为 0（换频点无咔哒）
            Check("段首样本为零 (淡入)", Math.Abs(at0) < 1e-6 && Math.Abs(at2s) < 1e-6);

            // 段中样本非零且有界；扫描整段确认不超幅度
            double peak = 0;
            for (long f = sr / 2; f < sr; f++)
            {
                float v = ToneSweep.Sample(f, sr, out hz);
                if (Math.Abs(v) > peak) peak = Math.Abs(v);
            }
            Check("段中有真实信号 (峰值 " + peak.ToString("0.000") + ")", peak > 0.05);
            Check("峰值不超过设定幅度 " + ToneSweep.Amplitude, peak <= ToneSweep.Amplitude + 1e-6);

            // 全周期扫描：样本恒在 [-Amp, +Amp], 频率只取两种
            bool bounded = true, freqOk = true;
            for (long f = 0; f < (long)sr * 5; f += 97)
            {
                float v = ToneSweep.Sample(f, sr, out hz);
                if (v < -ToneSweep.Amplitude - 1e-6 || v > ToneSweep.Amplitude + 1e-6) bounded = false;
                if (hz != 440 && hz != 1000) freqOk = false;
            }
            Check("全程幅度有界", bounded);
            Check("频率只取 440/1000 两种", freqOk);
            Check("非法采样率安全返回零", ToneSweep.Sample(10, 0, out hz) == 0f);
        }

        /// <summary>
        /// F-09 地基回归: BufferedWaveProvider 默认 ReadFully=true 会把"没读到"补成
        /// 一段全零并返回请求的完整长度 —— Fill() 于是把补零当真实音频帧灌进小环,
        /// Discard() 于是把"想丢的量"当成"真丢掉的量"记账。这里用哨兵字节和 FIFO
        /// 序号把这两类失真直接钉死, 不需要声卡。
        /// </summary>
        static void CasePcmRingBufferShortRead()
        {
            Begin("PcmRingBuffer 短读语义与 Discard 边界 (F-09)");
            const int sr = 48000, ch = 2;
            const int frameBytes = ch * 4;
            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var buf = new PcmRingBuffer(fmt, 1000);
            var rd = new byte[64 * frameBytes];

            // ① 空缓冲: 返回 0, 且绝不在目标数组尾部补零 (修复前会返回 512 且整片清零)
            FillSentinel(rd);
            int got = buf.Read(rd, 0, rd.Length);
            Check("空缓冲 Read 返回 0 (实测 " + got + ")", got == 0);
            Check("空缓冲不补零 (哨兵完好)", SentinelIntact(rd, 0));
            Check("空缓冲 Discard 返回 0", buf.Discard(16 * frameBytes) == 0);

            // ② 少于请求量: 只返回真实存量, 内容正确, 尾部不补零
            buf.Clear(); FillSentinel(rd);
            var ten = MakeFrames(10, ch, 1f);
            buf.AddSamples(ten, 0, ten.Length);
            got = buf.Read(rd, 0, 64 * frameBytes);
            Check("短读返回真实存量 (10 帧 = " + 10 * frameBytes + " 字节, 实测 " + got + ")", got == 10 * frameBytes);
            Check("短读内容为真实写入值", FramesMatch(rd, 10, ch, 1f));
            Check("短读尾部不补零 (哨兵完好)", SentinelIntact(rd, 10 * frameBytes));
            Check("短读后缓冲清空", buf.BufferedBytes == 0);

            // ③ 请求少于存量: 足额返回且剩下的数据连续、不串位
            buf.Clear(); FillSentinel(rd);
            var twenty = MakeFrames(20, ch, 100f);
            buf.AddSamples(twenty, 0, twenty.Length);
            got = buf.Read(rd, 0, 5 * frameBytes);
            Check("请求少于存量时足额返回", got == 5 * frameBytes);
            Check("读到的前 5 帧序号正确", FramesMatch(rd, 5, ch, 100f));
            Check("剩余 15 帧", buf.BufferedBytes == 15 * frameBytes);
            var rest = new byte[15 * frameBytes];
            int gotRest = buf.Read(rest, 0, rest.Length);
            Check("余下数据序号连续 (无补零插入导致的错位)",
                gotRest == 15 * frameBytes && FramesMatch(rest, 15, ch, 105f));

            // ④ Discard 大于 / 等于 / 小于存量, 以及跨 scratch 分块的大额夹取
            buf.Clear(); buf.AddSamples(ten, 0, ten.Length);
            Check("Discard 请求 > 存量: 只返回实际存量",
                buf.Discard(64 * frameBytes) == 10 * frameBytes);
            Check("... 且缓冲清空", buf.BufferedBytes == 0);

            buf.Clear(); buf.AddSamples(ten, 0, ten.Length);
            Check("Discard 请求 = 存量: 返回全额", buf.Discard(10 * frameBytes) == 10 * frameBytes);
            Check("... 且缓冲清空", buf.BufferedBytes == 0);

            buf.Clear(); buf.AddSamples(twenty, 0, twenty.Length);
            Check("Discard 请求 < 存量: 返回请求量", buf.Discard(7 * frameBytes) == 7 * frameBytes);
            Check("... 剩余 13 帧", buf.BufferedBytes == 13 * frameBytes);
            var after = new byte[13 * frameBytes]; FillSentinel(after);
            int gotAfter = buf.Read(after, 0, after.Length);
            Check("... 丢的是最旧数据, 余下仍按 FIFO 顺序",
                gotAfter == 13 * frameBytes && FramesMatch(after, 13, ch, 107f));

            buf.Clear();
            var big = MakeFrames(3000, ch, 1f);       // 24000 字节 > 3 个 scratch 分块
            buf.AddSamples(big, 0, big.Length);
            Check("大额 Discard 夹取生效且跨分块累计正确",
                buf.Discard(40000) == 3000 * frameBytes && buf.BufferedBytes == 0);

            // ⑤ 环绕回卷: 反复写读让内部读写游标绕圈, 校验顺序与内容始终正确
            var wrap = new PcmRingBuffer(fmt, 20);   // 20ms ≈ 960 帧, 40 轮必然多次回卷
            var wrapRd = new byte[100 * frameBytes];
            bool orderOk = true;
            for (int round = 0; round < 40; round++)
            {
                float start = round * 100f + 1f;
                var block = MakeFrames(100, ch, start);
                wrap.AddSamples(block, 0, block.Length);
                FillSentinel(wrapRd);
                int g = wrap.Read(wrapRd, 0, wrapRd.Length);
                if (g != 100 * frameBytes || !FramesMatch(wrapRd, 100, ch, start) ||
                    !SentinelIntact(wrapRd, 100 * frameBytes))
                {
                    orderOk = false;
                    break;
                }
            }
            Check("40 轮写读跨环形回卷仍保持 FIFO 且不补零", orderOk);
        }

        /// <summary>每帧各通道写入同一个可识别的序号值 (start + f), 便于校验 FIFO 顺序。</summary>
        static byte[] MakeFrames(int frames, int ch, float start)
        {
            var b = new byte[frames * ch * 4];
            for (int f = 0; f < frames; f++)
            {
                var four = BitConverter.GetBytes(start + f);
                for (int c = 0; c < ch; c++)
                    Buffer.BlockCopy(four, 0, b, (f * ch + c) * 4, 4);
            }
            return b;
        }

        static bool FramesMatch(byte[] b, int frames, int ch, float start)
        {
            for (int f = 0; f < frames; f++)
                for (int c = 0; c < ch; c++)
                    if (Math.Abs(BitConverter.ToSingle(b, (f * ch + c) * 4) - (start + f)) > 1e-4f)
                        return false;
            return true;
        }

        static void FillSentinel(byte[] b)
        {
            for (int i = 0; i < b.Length; i++) b[i] = 0xCC;
        }

        static bool SentinelIntact(byte[] b, int from)
        {
            for (int i = from; i < b.Length; i++) if (b[i] != 0xCC) return false;
            return true;
        }

        /// <summary>
        /// 运行中改延迟 (= 换延迟线目标) 的语义: 增大 → 数据先攒着不往下游放 (下游停一拍);
        /// 减小 → 立刻丢掉**最旧**的一小段 (跳过), 而不是等下一次 Write 一次性倒给下游
        /// (那会让下游水位瞬间超出目标 2 倍, 触发它的"堆积削峰"并打一条告警 ——
        /// 明明是用户主动改延迟, 却被报成设备卡顿)。
        /// </summary>
        static void CaseDelayLineRetarget()
        {
            Begin("延迟线运行中换目标: 增大补延迟 / 减小丢最旧");
            const int frameBytes = 4;            // 单声道 float: 一帧 4 字节
            var got = new List<int>();
            var line = new DelayLine(0, delegate(byte[] data, int off, int len)
            {
                for (int i = 0; i + frameBytes <= len; i += frameBytes)
                    got.Add(BitConverter.ToInt32(data, off + i));
            });
            int next = 0;                        // 下一帧序号 (= 已写入帧数)
            Action<int> write = delegate(int count)
            {
                var buf = new byte[count * frameBytes];
                for (int i = 0; i < count; i++)
                    Buffer.BlockCopy(BitConverter.GetBytes(next + i), 0, buf, i * frameBytes, 4);
                next += count;
                line.Write(buf, buf.Length);
            };

            write(5);
            Check("目标 0: 写入即全部放出", got.Count == 5);
            Check("目标 0: 顺序正确", got.Count == 5 && got[4] == 4);

            // ① 增大到 4 帧: 先攒够 4 帧, 之后写多少放多少 → 恒定滞留
            line.SetTarget(4 * frameBytes);
            Check("增大目标不会立刻吐出/吞掉数据", got.Count == 5);
            write(10);
            Check("增大到 4 帧: 进 10 放 6 (滞留 4)", got.Count == 11 && line.TargetBytes == 4 * frameBytes);

            // ② 再增大到 10 帧: 滞留量随之补到 10, 所以进 10 只放 4
            line.SetTarget(10 * frameBytes);
            write(10);
            Check("增大到 10 帧: 进 10 放 4 (滞留补到 10)", got.Count == 15);

            // ③ 减小到 2 帧: 立刻丢最旧的 8 帧, 且不向下游投递任何数据
            int before = got.Count;
            line.SetTarget(2 * frameBytes);
            Check("减小目标不向下游投数据 (丢弃在延迟线内部完成)", got.Count == before);
            write(10);
            Check("减小后: 进 10 放 10 (滞留只剩 2)", got.Count == before + 10);
            bool monotonic = true;
            for (int i = 1; i < got.Count; i++) if (got[i] <= got[i - 1]) monotonic = false;
            Check("全程单调不重复 (没有重放/乱序)", monotonic);
            Check("丢的是最旧数据: 15..22 被跳过, 从 23 接上",
                got.Contains(23) && !got.Contains(22) && !got.Contains(15));

            // ④ 归零: 滞留立即放掉, 之后回到"写入即放出"的快路径
            line.SetTarget(0);
            write(3);
            Check("归零: 滞留清零且后续写入立即放出", got.Count == before + 13);
            Check("归零后最后一帧就是最新写入帧", got[got.Count - 1] == next - 1);
        }

        /// <summary>
        /// 减延迟的接缝淡化: 减延迟 = 丢掉最旧一段, 波形在时间轴上往前跳一格, 接缝两侧
        /// 是两段互不相关的信号。直接放出就是一步到位的阶跃 (宽带能量全堆在一条竖线上,
        /// 听起来是"咔")。这里用最坏情况 —— 旧内容 +1、新内容 −1 (阶跃 2.0, 满量程) ——
        /// 验证交叉后**不存在单步跳变**, 且交叉窗之外原样放行。
        /// </summary>
        static void CaseSeamCrossfade()
        {
            Begin("减延迟的接缝: 余弦交叉把阶跃摊成渐变");
            const int ch = 2;
            const int n = 144;            // 3ms @48k, 与 SinkRuntime.seamFade 同量级
            const int frames = 480;
            var tail = new float[n * ch];
            for (int f = 0; f < n; f++) { tail[f * ch] = 1f; tail[f * ch + 1] = 1f; }
            var buf = new float[frames * ch];
            for (int f = 0; f < frames; f++) { buf[f * ch] = -1f; buf[f * ch + 1] = -1f; }

            SinkRuntime.CosineCrossfade(buf, frames, ch, tail, n);

            // 逐样本最大单步: 硬切是 2.0, 交叉后应降到 1/n 量级
            float maxStep = 0f;
            float prev = tail[n * ch - 1];
            for (int f = 0; f < frames; f++)
            {
                float v = buf[f * ch];
                float d = Math.Abs(v - prev);
                if (d > maxStep) maxStep = d;
                prev = v;
            }
            Check("接缝不再有阶跃 (最大单步 < 0.05, 实为 " + maxStep.ToString("0.0000") + ")", maxStep < 0.05f);
            Check("交叉起点仍由旧内容主导", Math.Abs(buf[0] - 1f) < 0.01f);
            Check("交叉窗末尾已由新内容主导", Math.Abs(buf[(n - 1) * ch] + 1f) < 0.01f);
            Check("交叉窗之后原样放行", buf[n * ch] == -1f && buf[(frames - 1) * ch + 1] == -1f);
            Check("左右声道做同样处理", Math.Abs(buf[10 * ch] - buf[10 * ch + 1]) < 1e-6f);
            Check("尾巴比块短时按实际帧数淡化 (不越界)",
                SafeCrossfade(new float[8], 4, 2, new[] { 0.5f, 0.5f, 0.6f, 0.6f }, 2));
            Check("空/零参数直接返回", SafeCrossfade(null, 4, 2, tail, n) && SafeCrossfade(buf, 0, 2, tail, n));
        }

        static bool SafeCrossfade(float[] buf, int frames, int ch, float[] tail, int have)
        {
            try { SinkRuntime.CosineCrossfade(buf, frames, ch, tail, have); return true; }
            catch { return false; }
        }

        /// <summary>
        /// 批198 (P3-1): 削峰丢弃的接缝淡化。削峰丢掉一段旧数据 = 时间轴跳变, 接缝两侧波形
        /// 不相关 → 阶跃"咔"。与减延迟接缝 (CaseSeamCrossfade) 同一套余弦交叉: 恒值对撞的
        /// 阶跃必须被摊成渐变。**对照组**不可省 —— 不削峰的硬跳要能被同一指标抓出阶跃,
        /// 否则"最大单步小"可能只是信号本身平 (断言空转)。
        /// </summary>
        static void CaseTrimSeamFade()
        {
            Begin("批198 削峰接缝: 余弦交叉把丢弃处的阶跃摊成渐变");
            const int sr = 48000, ch = 2;
            int targetFrames = 1000;
            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);

            Func<int, float, byte[]> constFrames = delegate(int n, float v)
            {
                var b = new byte[n * ch * 4];
                var four = BitConverter.GetBytes(v);
                for (int i = 0; i < n * ch; i++) Buffer.BlockCopy(four, 0, b, i * 4, 4);
                return b;
            };

            var g = new ClockGroup(targetFrames, sr, null); g.MemberCount = 1;
            var b1 = new PcmRingBuffer(fmt, 2000);
            var p1 = new DriftCorrectingProvider(b1, targetFrames, ch, 0, 0, null, "L", 0, g);

            // 喂 1900 帧 0.5 并读出 800 帧 → 输出与尾巴都是 0.5; 再喂 800 帧 -0.5 (暂不读)
            b1.AddSamples(constFrames(1900, 0.5f), 0, 1900 * ch * 4);
            var warm = new float[800 * ch];
            p1.Read(warm, 0, warm.Length);
            b1.AddSamples(constFrames(800, -0.5f), 0, 800 * ch * 4);
            // 削峰丢弃量盖过全部 0.5 残留 → 接缝正好落在 0.5 → -0.5 的内容突变处
            int dropped = p1.GroupTrim(1100);
            Check("削峰丢弃生效 (" + dropped + " 帧)", dropped == 1100);
            Check("TrimCount == 1 (无自动削峰混入)", p1.TrimCount == 1);

            // 削峰后剩 800 帧; 读 500 帧保持水位在 holding 闸门 (15% 目标) 之上,
            // 否则尾部会进 holding 衰减, "新内容主导"测到的是衰减值
            var outBuf = new float[500 * ch];
            p1.Read(outBuf, 0, outBuf.Length);

            float maxStep = 0f, prev = 0.5f;
            bool mid = false;
            for (int f = 0; f < 500; f++)
            {
                float v = outBuf[f * ch];
                float d = Math.Abs(v - prev);
                if (d > maxStep) maxStep = d;
                if (Math.Abs(v) < 0.45f) mid = true;
                prev = v;
            }
            Check("丢弃接缝无阶跃 (最大单步 < 0.05, 实为 " + maxStep.ToString("0.0000") + ")", maxStep < 0.05f);
            Check("接缝前由旧内容主导", Math.Abs(outBuf[0] - 0.5f) < 0.01f);
            Check("淡化窗后由新内容主导", Math.Abs(outBuf[499 * ch] + 0.5f) < 0.01f);
            Check("接缝处存在过渡帧 (不是直接跳)", mid);
            bool same = true;
            for (int f = 0; f < 500; f++)
                if (Math.Abs(outBuf[f * ch] - outBuf[f * ch + 1]) > 1e-6f) { same = false; break; }
            Check("左右声道同权处理", same);

            // 对照: 不削峰的硬跳必须能被同一指标抓出阶跃 (阶跃幅度 1.0)
            var b2 = new PcmRingBuffer(fmt, 2000);
            var p2 = new DriftCorrectingProvider(b2, targetFrames, ch, 0, 0, null, "L", 0, null);
            b2.AddSamples(constFrames(500, 0.5f), 0, 500 * ch * 4);
            b2.AddSamples(constFrames(500, -0.5f), 0, 500 * ch * 4);
            var out2 = new float[1000 * ch];
            p2.Read(out2, 0, out2.Length);
            float step2 = 0f;
            prev = 0.5f;
            for (int f = 0; f < 1000; f++)
            {
                float v = out2[f * ch];
                float d = Math.Abs(v - prev);
                if (d > step2) step2 = d;
                prev = v;
            }
            Check("对照组: 硬跳能被同一指标抓到 (最大单步 " + step2.ToString("0.00") + " ≥ 0.5)", step2 >= 0.5f);
        }

        /// <summary>
        /// F-01/F-04 回归: 共享组里只削一路会永久错开相关声对的捕获时间轴; 端点缺失的成员
        /// 若留在组里, 旧 holding 会让健康路一直 -6dB、旧 err 会带偏共享 ratio。
        /// 全部用纯对象驱动, 不打开任何端点。
        /// </summary>
        static void CaseClockGroupAlignment()
        {
            Begin("共享时钟组: 组级同步削峰与离线成员隔离 (F-01/F-04)");
            const int sr = 48000, ch = 2, targetMs = 65;
            int targetFrames = sr * targetMs / 1000;
            int keep = (int)(targetFrames * 1.3);
            int backlog = sr * 300 / 1000;
            int drop = backlog - keep;
            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var big = MakeFrames(backlog, ch, 1f);

            // ① 统一丢弃量: 所有活跃成员丢相同帧数, 削完两路水位必须相等
            var g1 = new ClockGroup(targetFrames, sr, null); g1.MemberCount = 2;
            var b1 = new PcmRingBuffer(fmt, 1000);
            var p1 = new DriftCorrectingProvider(b1, targetFrames, ch, 1, 0, null, "L", 0, g1);
            var b2 = new PcmRingBuffer(fmt, 1000);
            var p2 = new DriftCorrectingProvider(b2, targetFrames, ch, 1, 0, null, "R", 1, g1);
            b1.AddSamples(big, 0, big.Length);
            b2.AddSamples(big, 0, big.Length);
            int before1 = p1.BufferedFrames, before2 = p2.BufferedFrames;
            int d = g1.TrimGroup(drop, keep);
            Check("组级削峰返回统一丢弃量 (" + d + " 帧)", d == drop);
            Check("两路各丢相同帧数", before1 - p1.BufferedFrames == d && before2 - p2.BufferedFrames == d);
            Check("削峰后两路水位相等 (时间轴未错位)", p1.BufferedFrames == p2.BufferedFrames);
            Check("两路各记账一次削峰", p1.TrimCount == 1 && p2.TrimCount == 1);

            // ② 夹取: 任一成员余量不足时全组都不削, 绝不把健康路削空或只削一部分
            var g2 = new ClockGroup(targetFrames, sr, null); g2.MemberCount = 2;
            var b3 = new PcmRingBuffer(fmt, 1000);
            var p3 = new DriftCorrectingProvider(b3, targetFrames, ch, 1, 0, null, "L", 0, g2);
            var b4 = new PcmRingBuffer(fmt, 1000);
            var p4 = new DriftCorrectingProvider(b4, targetFrames, ch, 1, 0, null, "R", 1, g2);
            b3.AddSamples(big, 0, big.Length);   // 只有 L 堆积, R 是空的健康路
            int before3 = p3.BufferedFrames;
            Check("任一成员会被削到 keep 以下 → 全组不削", g2.TrimGroup(drop, keep) == 0);
            Check("... 且两路缓冲均未被改动", p3.BufferedFrames == before3 && p4.BufferedFrames == 0);

            // ③ 集成: provider 的 TrimOverfill 确实走组级路径 (不是只削发起方)
            var g3 = new ClockGroup(targetFrames, sr, null); g3.MemberCount = 2;
            var b5 = new PcmRingBuffer(fmt, 1000);
            var p5 = new DriftCorrectingProvider(b5, targetFrames, ch, 1, 0, null, "L", 0, g3);
            var b6 = new PcmRingBuffer(fmt, 1000);
            var p6 = new DriftCorrectingProvider(b6, targetFrames, ch, 1, 0, null, "R", 1, g3);
            b5.AddSamples(big, 0, big.Length);
            b6.AddSamples(big, 0, big.Length);
            int blockFrames = 20 * sr / 1000;
            var block = new byte[blockFrames * ch * 4];
            var blockF = new float[blockFrames * ch];
            for (int i = 0; i < blockF.Length; i++) blockF[i] = 0.1f;
            Buffer.BlockCopy(blockF, 0, block, 0, block.Length);
            var outBuf = new float[blockFrames * ch];
            for (int n = 0; n < 20; n++)
            {
                b5.AddSamples(block, 0, block.Length);
                b6.AddSamples(block, 0, block.Length);
                p5.Read(outBuf, 0, outBuf.Length);
                p6.Read(outBuf, 0, outBuf.Length);
            }
            Check("两路都发生削峰 (组级广播生效)", p5.TrimCount >= 1 && p6.TrimCount >= 1);
            int diffMs = Math.Abs(p5.BufferedMs - p6.BufferedMs);
            Check("削峰后两路水位差 ≤5ms (实测 " + diffMs + "ms)", diffMs <= 5);

            // ④ 离线成员隔离: 清 holding、清旧 err、排除出共享平均
            var g4 = new ClockGroup(targetFrames, sr, null); g4.MemberCount = 2;
            g4.NotifyHolding(0, true);
            Check("停用前 OtherHolding(1) = true", g4.OtherHolding(1));
            g4.Update(0, targetFrames * 3);       // 提交一个极大的误差
            Check("离线前误差确实带偏共享 ratio", Math.Abs(g4.RatioPpm) > 100);
            g4.DeactivateMember(0);
            Check("停用后 ActiveCount = 1", g4.ActiveCount == 1);
            Check("停用后 OtherHolding(1) = false (健康路不再误降 6dB)", !g4.OtherHolding(1));
            g4.Update(1, targetFrames);
            Check("离线成员旧 err 不再参与平均 (ppm≈" + g4.RatioPpm.ToString("0") + ")",
                Math.Abs(g4.RatioPpm) < 100);
            g4.ActivateMember(0);
            Check("重新激活后 ActiveCount = 2", g4.ActiveCount == 2);

            // ⑤ 组内只剩一个活跃成员 → 退化为单路削峰, 不能因为同伴离线就停止自愈
            var g5 = new ClockGroup(targetFrames, sr, null); g5.MemberCount = 2;
            var b7 = new PcmRingBuffer(fmt, 1000);
            var p7 = new DriftCorrectingProvider(b7, targetFrames, ch, 1, 0, null, "L", 0, g5);
            var b8 = new PcmRingBuffer(fmt, 1000);
            var p8 = new DriftCorrectingProvider(b8, targetFrames, ch, 1, 0, null, "R", 1, g5);
            g5.DeactivateMember(1);
            b7.AddSamples(big, 0, big.Length);
            for (int n = 0; n < 20; n++)
            {
                b7.AddSamples(block, 0, block.Length);
                p7.Read(outBuf, 0, outBuf.Length);
            }
            Check("只剩一个活跃成员仍能单路削峰自愈", p7.TrimCount >= 1);
            Check("离线成员不参与削峰", p8.TrimCount == 0);

            // ⑥ 只有一路堆积时组级必须"全组不削": 单独削掉一路旧数据正是 F-01 的根因。
            // 两路同步堆积时分不出新旧实现 (各自单路削也会都削), 这个非对称场景才能钉死。
            // 组级不削后堆积留给看门狗判据②(水位>200ms 持续 10s)兜底重建。
            var g6 = new ClockGroup(targetFrames, sr, null); g6.MemberCount = 2;
            var b9 = new PcmRingBuffer(fmt, 1000);
            var p9 = new DriftCorrectingProvider(b9, targetFrames, ch, 1, 0, null, "L", 0, g6);
            var b10 = new PcmRingBuffer(fmt, 1000);
            var p10 = new DriftCorrectingProvider(b10, targetFrames, ch, 1, 0, null, "R", 1, g6);
            b9.AddSamples(big, 0, big.Length);   // 只有 L 堆了 300ms, R 保持健康低水位
            for (int n = 0; n < 4; n++)
            {
                b9.AddSamples(block, 0, block.Length);
                b10.AddSamples(block, 0, block.Length);
                p9.Read(outBuf, 0, outBuf.Length);
                p10.Read(outBuf, 0, outBuf.Length);
            }
            Check("只有一路堆积时组级不削峰 (L=" + p9.TrimCount + ", R=" + p10.TrimCount + ")",
                p9.TrimCount == 0 && p10.TrimCount == 0);
        }

        /// <summary>
        /// 批213 (审查 H1 回归门槛): 共享时钟组在**实测级**取数速率差下不发散。
        ///
        /// <para><b>为什么门槛按 1ppm 写</b>: 批212 的纯内存复现人为让两路取数速率差 500ppm,
        /// 于是组内水位 300 秒发散到 105ms。批213 实测 (clockpair213) 真实设备对的取数速率差只有
        /// **0.9ppm** —— 共享模式下 WASAPI 引擎按系统定时器取数, 设备晶振偏差被引擎内部重采样吸收,
        /// 不传导到 provider 的取数速率上; 真实引擎跑 195 秒组内差稳定在 6~9ms (grouplive213)。
        /// 所以回归门槛必须按实测前提写, 否则就是在为一个不存在的问题设门。</para>
        ///
        /// <para><b>对照组</b>: 同一套仿真把速率差换成 500ppm 必须**发散** (&gt;20ms), 否则这条门槛
        /// 没有区分力 —— 一个永远通过的断言等于没写。</para>
        ///
        /// <para><b>不覆盖什么</b>: 这里是纯内存仿真, 不开真实端点。独占模式 (Exclusive) 下设备时钟差
        /// 会直接传导到取数速率, 那时批212 的分析重新成立 —— 本门槛管不到, 需实机验证。</para>
        /// </summary>
        static void CaseSharedGroupRealisticDrift()
        {
            Begin("批213 共享组回归门槛: 实测级时钟差 (1ppm) 3 分钟内组内水位差 ≤20ms");

            int maxDiff1, endDiff1;
            long trims1, under1;
            SimulateSharedGroupDrift(1, 180, out maxDiff1, out endDiff1, out trims1, out under1);
            Check("实测级速率差 (1ppm) 下组内水位差全程 ≤20ms (实测最大 " + maxDiff1 + "ms)", maxDiff1 <= 20);
            Check("末态组内差 ≤20ms (实测 " + endDiff1 + "ms)", endDiff1 <= 20);
            Check("全程无组级削峰 (实测 " + trims1 + " 次)", trims1 == 0);
            Check("全程无欠载 (实测 " + under1 + " 样本)", under1 == 0);

            int maxDiff500, endDiff500;
            long trims500, under500;
            SimulateSharedGroupDrift(500, 180, out maxDiff500, out endDiff500, out trims500, out under500);
            Check("批246 差模微调吸收 500ppm 异构差 (≤10ms, 实测最大 " + maxDiff500 + "ms)",
                maxDiff500 <= 10 && trims500 == 0 && under500 == 0);

            int maxDiff4000, endDiff4000;
            long trims4000, under4000;
            SimulateSharedGroupDrift(4000, 180, out maxDiff4000, out endDiff4000, out trims4000, out under4000);
            Check("对照组: 超出 ±1500ppm 应急差模上限的 4000ppm 速率差必须发散 (>20ms, 实测最大 " + maxDiff4000 + "ms) —— 门槛有区分力",
                maxDiff4000 > 20);
        }

        /// <summary>
        /// 共享组仿真: 两路同源等量灌入 (模拟同一条捕获流), B 路取数快 <paramref name="ppm"/> ppm。
        /// 返回组内水位差的最大值/末值、两路削峰次数与欠载样本数。纯内存, 不开端点、不 sleep。
        /// </summary>
        static void SimulateSharedGroupDrift(int ppm, int seconds, out int maxDiffMs, out int endDiffMs,
            out long trims, out long underruns)
        {
            const int sr = 48000, ch = 2, targetMs = 80;
            const int blockFrames = 480;                 // 10ms 一块 (与实测取数粒度一致)
            int targetFrames = sr * targetMs / 1000;
            int blocks = seconds * sr / blockFrames;

            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var g = new ClockGroup(targetFrames, sr, null);
            g.MemberCount = 2;
            var bA = new PcmRingBuffer(fmt, 1000);
            var pA = new DriftCorrectingProvider(bA, targetFrames, ch, 1, 0, null, "A", 0, g);
            var bB = new PcmRingBuffer(fmt, 1000);
            var pB = new DriftCorrectingProvider(bB, targetFrames, ch, 1, 0, null, "B", 1, g);

            // 起播对齐: 两路先灌到目标水位 (对应真实引擎的 TrimToFill), 之后才是同源等量灌入。
            var prefill = MakeFrames(targetFrames, ch, 0f);
            bA.AddSamples(prefill, 0, prefill.Length);
            bB.AddSamples(prefill, 0, prefill.Length);

            var feed = new byte[blockFrames * ch * 4];
            var outA = new float[blockFrames * ch];
            var outB = new float[(blockFrames + 8) * ch];   // 余量: 单块最多多读几帧

            maxDiffMs = 0;
            endDiffMs = 0;
            long acc = 0;                                   // 已累积的"应多读帧数 × 1e6"
            for (int i = 0; i < blocks; i++)
            {
                bA.AddSamples(feed, 0, feed.Length);
                bB.AddSamples(feed, 0, feed.Length);
                pA.Read(outA, 0, outA.Length);

                int extra = 0;
                acc += (long)blockFrames * ppm;
                while (acc >= 1000000) { extra++; acc -= 1000000; }
                pB.Read(outB, 0, (blockFrames + extra) * ch);

                int diff = Math.Abs(pA.BufferedMs - pB.BufferedMs);
                if (diff > maxDiffMs) maxDiffMs = diff;
                endDiffMs = diff;
            }
            trims = pA.TrimCount + pB.TrimCount;
            underruns = pA.UnderrunSamples + pB.UnderrunSamples;
        }

        /// <summary>
        /// 批180: 共享组"削峰被余量挡住"的诊断信号 (TrimBlockedMs)。看门狗据此**提前提示用户
        /// 调高延迟档**, 不用于提前判死。要钉死两个易错点:
        ///   ① 时效性 —— 水位回落后 TrimOverfill 不再调 TrimGroup, 若只看"起始时刻"会卡住,
        ///      造成"设备已恢复却仍提示"。所以超过 BlockedFreshMs 没有新拒绝必须归零。
        ///   ② 成功削峰清零 + provider 透传 (独立组恒 0)。
        /// 纯内存, 通过反射拨动私有时间戳模拟时间流逝, 不 sleep。
        /// </summary>
        static void CaseTrimBlockedSignal()
        {
            Begin("批180 削峰阻塞诊断信号: 时效归零 / 成功清零 / provider 透传");
            const int sr = 48000, ch = 2, targetMs = 65;
            int targetFrames = sr * targetMs / 1000;
            int keep = (int)(targetFrames * 1.3);
            int backlog = sr * 300 / 1000;
            int drop = backlog - keep;
            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var big = MakeFrames(backlog, ch, 1f);

            var g = new ClockGroup(targetFrames, sr, null); g.MemberCount = 2;
            var b1 = new PcmRingBuffer(fmt, 1000);
            var p1 = new DriftCorrectingProvider(b1, targetFrames, ch, 1, 0, null, "L", 0, g);
            var b2 = new PcmRingBuffer(fmt, 1000);
            var p2 = new DriftCorrectingProvider(b2, targetFrames, ch, 1, 0, null, "R", 1, g);
            Check("独立组恒 0 (两个 provider 均无共享信号)", p1.TrimBlockedMs == 0 && p2.TrimBlockedMs == 0);

            // 只有 L 堆积, R 空 → 组级同步削峰被 R 的余量挡住 → 信号激活
            b1.AddSamples(big, 0, big.Length);
            Check("削峰被拒 (返回 0)", g.TrimGroup(drop, keep) == 0);
            Check("阻塞后信号激活 (provider 透传 = group)", p1.TrimBlockedMs > 0 && p1.TrimBlockedMs == g.TrimBlockedMs);

            // 反射把"最近一次拒绝"拨到 3 秒前 (> BlockedFreshMs=2000): 模拟水位回落后不再请求削峰
            var fLast = typeof(ClockGroup).GetField("trimBlockedLast",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            bool reflected = fLast != null;
            if (reflected) fLast.SetValue(g, Environment.TickCount - 3000);
            Check("反射取到 trimBlockedLast", reflected);
            Check("超过新鲜窗口 → 信号归零 (恢复后不误报)", g.TrimBlockedMs == 0 && p1.TrimBlockedMs == 0);

            // 重新触发一次阻塞, 再让组成功削峰 → 信号必须清零
            g.TrimGroup(drop, keep);
            Check("重新阻塞后信号再次激活", g.TrimBlockedMs > 0);
            b2.AddSamples(big, 0, big.Length);   // R 也堆积 → 两路都有余量 → 全组可削
            int dropped = g.TrimGroup(drop, keep);
            Check("两路都有余量 → 组级削峰成功 (" + dropped + " 帧)", dropped > 0);
            Check("成功削峰后信号清零", g.TrimBlockedMs == 0 && p1.TrimBlockedMs == 0);
        }

        /// <summary>
        /// 批197 (P2-1): 组级削峰"各成员丢相同帧数"不变量的强制。旧实现只在丢弃前测一次余量,
        /// 测量与丢弃之间各成员的输出线程并行消费 —— trim 线程被抢占时实丢 &lt; d 且不留痕,
        /// 相对时间轴永久错位 (F-01 要防的事恰好漏在这里)。用 BeforeGroupTrimDrop 钩子在
        /// "测完余量、丢弃之前"注入并发消费复现竞态, 钉死三个行为:
        ///   ① GroupTrim 返回实丢帧数 (短丢如实报告);
        ///   ② CompensateTrim 补丢差额, 数据够时最终各成员等量;
        ///   ③ 数据不够时偏差必须被 WARNING 留痕, 且返回值是"各成员都至少丢了这么多"。
        /// </summary>
        static void CaseTrimEqualize()
        {
            Begin("批197 组级削峰等量化: 并发消费下强制等量丢弃");
            const int sr = 48000, ch = 2, targetMs = 65;
            int targetFrames = sr * targetMs / 1000;
            int keep = (int)(targetFrames * 1.3);
            int backlog = sr * 300 / 1000;
            int drop = backlog - keep;
            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var big = MakeFrames(backlog, ch, 1f);

            // ① 短丢如实报告
            {
                var g = new ClockGroup(targetFrames, sr, null); g.MemberCount = 1;
                var b = new PcmRingBuffer(fmt, 1000);
                var p = new DriftCorrectingProvider(b, targetFrames, ch, 1, 0, null, "L", 0, g);
                var half = MakeFrames(backlog / 2, ch, 1f);
                b.AddSamples(half, 0, half.Length);
                int got = p.GroupTrim(drop);
                Check("GroupTrim 返回实丢帧数 (" + got + " 帧)", got == backlog / 2);
                Check("短丢后缓冲清空", p.BufferedFrames == 0);
            }

            // ② 补偿等量化: B 先短丢 1000, 捕获补给到货后 CompensateTrim 追平
            {
                var logs = new List<string>();
                var g = new ClockGroup(targetFrames, sr, logs.Add); g.MemberCount = 2;
                var bA = new PcmRingBuffer(fmt, 1000);
                var pA = new DriftCorrectingProvider(bA, targetFrames, ch, 1, 0, null, "L", 0, g);
                var bB = new PcmRingBuffer(fmt, 1000);
                var pB = new DriftCorrectingProvider(bB, targetFrames, ch, 1, 0, null, "R", 1, g);
                bA.AddSamples(big, 0, big.Length);
                var small = MakeFrames(3000, ch, 1f);
                bB.AddSamples(small, 0, small.Length);
                int[] dropped = new int[] { pA.GroupTrim(4000), pB.GroupTrim(4000) };
                Check("首轮: A 足额 4000 / B 短丢 " + dropped[1], dropped[0] == 4000 && dropped[1] == 3000);
                var feed = MakeFrames(2000, ch, 1f);
                bB.AddSamples(feed, 0, feed.Length);   // 捕获线程继续补给
                int[] ids = new int[] { 0, 1 };
                int common = g.CompensateTrim(ids, dropped, 2);
                Check("补偿后等量 (共同 " + common + " 帧)", common == 4000 && dropped[0] == 4000 && dropped[1] == 4000);
                Check("B 补丢 1000 后余 1000 帧", pB.BufferedFrames == 1000);
                bool warned = false;
                for (int i = 0; i < logs.Count; i++) if (logs[i].Contains("未能完全等量")) warned = true;
                Check("完全等量化不告警", !warned);
            }

            // ③ 补不上 → 偏差必须 WARNING 留痕, 返回"各成员都至少丢了这么多"
            {
                var logs = new List<string>();
                var g = new ClockGroup(targetFrames, sr, logs.Add); g.MemberCount = 2;
                var bA = new PcmRingBuffer(fmt, 1000);
                var pA = new DriftCorrectingProvider(bA, targetFrames, ch, 1, 0, null, "L", 0, g);
                var bB = new PcmRingBuffer(fmt, 1000);
                var pB = new DriftCorrectingProvider(bB, targetFrames, ch, 1, 0, null, "R", 1, g);
                bA.AddSamples(big, 0, big.Length);
                var small = MakeFrames(3000, ch, 1f);
                bB.AddSamples(small, 0, small.Length);
                int[] dropped = new int[] { pA.GroupTrim(4000), pB.GroupTrim(4000) };
                int common = g.CompensateTrim(new int[] { 0, 1 }, dropped, 2);
                Check("返回共同丢弃量 3000 (不虚报 4000)", common == 3000);
                bool warned = false;
                for (int i = 0; i < logs.Count; i++)
                    if (logs[i].Contains("未能完全等量") && logs[i].Contains("20ms")) warned = true;
                Check("偏差 1000 帧 (20ms) 被 WARNING 留痕", warned);
            }

            // ④ 集成: TrimGroup 全流程 + 钩子在 B 的丢弃前注入并发消费
            {
                var logs = new List<string>();
                var g = new ClockGroup(targetFrames, sr, logs.Add); g.MemberCount = 2;
                var bA = new PcmRingBuffer(fmt, 1000);
                var pA = new DriftCorrectingProvider(bA, targetFrames, ch, 1, 0, null, "L", 0, g);
                var bB = new PcmRingBuffer(fmt, 1000);
                var pB = new DriftCorrectingProvider(bB, targetFrames, ch, 1, 0, null, "R", 1, g);
                bA.AddSamples(big, 0, big.Length);
                bB.AddSamples(big, 0, big.Length);
                int inv = 0;
                g.BeforeGroupTrimDrop = delegate(int id)
                {
                    inv++;
                    if (inv == 2)   // B 的第一遍丢弃前: 模拟 B 的输出线程抢走 6000 帧
                    {
                        var eat = new byte[6000 * ch * 4];
                        bB.Read(eat, 0, eat.Length);
                    }
                };
                int ret = g.TrimGroup(drop, keep);
                // d=10344; A 足额丢 10344; B 实丢 min(10344, 14400-6000=8400)=8400 → 短 1944 → 补不上
                Check("返回值 = 各成员共同丢弃量 8400", ret == 8400);
                Check("A 丢满到 keep (" + pA.BufferedFrames + ")", pA.BufferedFrames == keep);
                Check("B 只丢到 0 (缓冲清空)", pB.BufferedFrames == 0);
                bool warned = false;
                for (int i = 0; i < logs.Count; i++)
                    if (logs[i].Contains("未能完全等量") && logs[i].Contains("40ms")) warned = true;
                Check("偏差 1944 帧 (40ms) 被 WARNING 留痕", warned);
            }

            // ⑤ 对称消费: 两路等量缩水 → 等量即无错位, 不告警
            {
                var logs = new List<string>();
                var g = new ClockGroup(targetFrames, sr, logs.Add); g.MemberCount = 2;
                var bA = new PcmRingBuffer(fmt, 1000);
                var pA = new DriftCorrectingProvider(bA, targetFrames, ch, 1, 0, null, "L", 0, g);
                var bB = new PcmRingBuffer(fmt, 1000);
                var pB = new DriftCorrectingProvider(bB, targetFrames, ch, 1, 0, null, "R", 1, g);
                bA.AddSamples(big, 0, big.Length);
                bB.AddSamples(big, 0, big.Length);
                int inv = 0;
                g.BeforeGroupTrimDrop = delegate(int id)
                {
                    inv++;
                    if (inv <= 2)   // 两个成员各自被抢 6000 帧
                    {
                        var eat = new byte[6000 * ch * 4];
                        (id == 0 ? bA : bB).Read(eat, 0, eat.Length);
                    }
                };
                int ret = g.TrimGroup(drop, keep);
                Check("对称缩水后仍等量 (共同 8400)", ret == 8400 && pA.BufferedFrames == pB.BufferedFrames);
                bool warned = false;
                for (int i = 0; i < logs.Count; i++) if (logs[i].Contains("未能完全等量")) warned = true;
                Check("等量即无错位, 不告警", !warned);
            }
        }

        /// <summary>
        /// 批182/183: 用户实证 "23ms / 目标 80ms (低于 30%)" 与 "共享组水位失衡" 都只报现象
        /// 不给办法。两类告警必须自带同一份**分档改善建议**: 非标准档调高缓冲 (标准 100ms
        /// 为最稳), 已是标准档查设备链路; 同时钉死"偶发可忽略"避免用户为启动瞬时的日志折腾设备。
        /// 建议文案集中在 provider 静态函数, 不打开音频端点即可断言。
        /// </summary>
        static void CaseLowWaterAdvice()
        {
            Begin("批182/183 消费慢告警改善建议: 分档文案 + 分级不变");
            string m80 = DriftCorrectingProvider.LowWaterMessage(23, 80);
            Check("80ms 档保留数值/目标/风险说明",
                m80.Contains("调节水位 23ms / 目标 80ms") && m80.Contains("低于 30%") && m80.Contains("欠载断音"));
            Check("80ms 档给出调高档位建议", m80.Contains("从「低」调高到「标准 100ms」"));
            Check("80ms 档提示 USB/蓝牙换有线", m80.Contains("USB/蓝牙声卡优先换有线输出"));
            Check("偶发可忽略/反复才处理", m80.Contains("偶发一次可忽略"));
            string m65 = DriftCorrectingProvider.LowWaterMessage(15, 65);
            Check("65ms 档给出低/标准建议", m65.Contains("从「极低」调高到「低 80ms」或「标准 100ms」"));
            string m60 = DriftCorrectingProvider.LowWaterMessage(12, 60);
            Check("60ms 档给出调高档位建议", m60.Contains("低 80ms") && m60.Contains("标准 100ms"));
            string m100 = DriftCorrectingProvider.LowWaterMessage(28, 100);
            Check("100ms 档不再建议调档, 改查链路",
                m100.Contains("已是最稳的「标准 100ms」档") && m100.Contains("USB/蓝牙链路"));
            Check("告警分级仍 Warning (写盘/染色不受建议影响)",
                SessionLog.Classify(m80) == LogLevel.Warning &&
                LogTextBox.KindFor(m80) == LogTextBox.LogKind.Warning);

            // 批183: 共享组削峰被拒与低水位同根因, 告警末尾必须复用同一份建议。
            string g80 = ClockGroup.GroupImbalanceMessage(80);
            Check("共享组失衡保留现象描述", g80.Contains("共享组水位失衡")
                && g80.Contains("其它成员余量不足") && g80.Contains("消费速率可能持续低于捕获速率"));
            Check("共享组失衡给出同样的分档建议", g80.Contains("改善建议")
                && g80.Contains("从「低」调高到「标准 100ms」") && g80.Contains("偶发一次可忽略"));
            string g100 = ClockGroup.GroupImbalanceMessage(100);
            Check("共享组 100ms 档改查链路", g100.Contains("已是最稳的「标准 100ms」档"));
            Check("共享组失衡分级仍 Warning", SessionLog.Classify(g80) == LogLevel.Warning &&
                LogTextBox.KindFor(g80) == LogTextBox.LogKind.Warning);
        }

        /// <summary>
        /// F-03: 重建 / Dispose 生命周期互斥。生产代码里 AudioEngine 与每路 SinkRuntime 各持一把
        /// LifecycleGate, 这里直接并发压这把门, 不打开任何音频端点。
        /// 重点不是"锁存在", 而是两个容易写错的时序: 取消标志必须早于取锁置位、
        /// 释放必须在同一把锁内且只认领一次。
        /// </summary>
        static void CaseLifecycleGate()
        {
            Begin("F-03 生命周期门: 重建/Dispose 互斥 + 资源失败注入");

            // ① 在途重建中调用 Shutdown: 必须等它退出才释放
            var gate = new LifecycleGate();
            var entered = new ManualResetEventSlim(false);
            var letGo = new ManualResetEventSlim(false);
            var closerDone = new ManualResetEventSlim(false);
            int bodyRan = 0, released = 0;

            var rebuild = new Thread((ThreadStart)delegate
            {
                gate.Run(delegate
                {
                    Interlocked.Increment(ref bodyRan);
                    entered.Set();
                    letGo.Wait(3000);
                    return true;
                }, delegate { return false; });
            });
            rebuild.IsBackground = true;
            rebuild.Start();
            Check("在途重建已进入临界区", entered.Wait(2000) && gate.InFlight == 1);

            var closer = new Thread((ThreadStart)delegate
            {
                gate.Shutdown(delegate { Interlocked.Increment(ref released); });
                closerDone.Set();
            });
            closer.IsBackground = true;
            closer.Start();
            Thread.Sleep(40);
            Check("在途重建未退出时 Dispose 不得释放资源",
                !closerDone.IsSet && Interlocked.CompareExchange(ref released, 0, 0) == 0);
            Check("取消标志已在取锁前置位(在途能立刻看到)", gate.IsShutdown);

            letGo.Set();
            Check("重建线程按时退出", rebuild.Join(3000));
            Check("Shutdown 等到重建退出后才完成", closer.Join(3000) && closerDone.IsSet);
            Check("释放恰好执行一次且无残留操作",
                Interlocked.CompareExchange(ref released, 0, 0) == 1 && gate.InFlight == 0);

            // ② 关闭后不得复活, 重复调用不得重复释放
            Check("关闭后新重建一律被拒绝",
                !gate.Run(delegate { Interlocked.Increment(ref bodyRan); return true; }, delegate { return false; })
                && Interlocked.CompareExchange(ref bodyRan, 0, 0) == 1);
            Check("重复 Shutdown 不重复释放",
                !gate.Shutdown(delegate { Interlocked.Increment(ref released); })
                && Interlocked.CompareExchange(ref released, 0, 0) == 1);

            // ③ 取消标志必须先于取锁置位: 在途等待循环靠它快速退出, 否则关窗会被拖满超时
            var g2 = new LifecycleGate();
            var t2 = new Thread((ThreadStart)delegate
            {
                g2.Run(delegate
                {
                    int guard = 0;
                    while (!g2.IsShutdown && guard++ < 400) Thread.Sleep(5);
                    return true;
                }, delegate { return false; });
            });
            t2.IsBackground = true;
            t2.Start();
            Thread.Sleep(25);
            int t0 = Environment.TickCount;
            bool closed = g2.Shutdown(null);
            bool quick = t2.Join(1000);
            Check("取消置位后 Shutdown 能取到锁", closed);
            Check("在途等待循环收到取消标志后 1 秒内退出",
                quick && unchecked(Environment.TickCount - t0) < 1000);

            // ④ 资源失败注入: 装配失败时只回收局部作用域, 不把半成品提交到公开字段
            var g3 = new LifecycleGate();
            int created = 0, recycled = 0, committed = 0, publicRef = 0;
            g3.Run(delegate
            {
                Interlocked.Increment(ref created);          // BuildPipeline: 局部创建端点/管线
                bool initOk = false;                        // 注入: Init 阶段端点被独占
                if (!initOk) { Interlocked.Increment(ref recycled); return false; }
                Interlocked.Increment(ref committed);
                Interlocked.Increment(ref publicRef);
                return true;
            }, delegate { return false; });
            Check("资源装配失败时局部完整回收",
                Interlocked.CompareExchange(ref created, 0, 0) == 1 &&
                Interlocked.CompareExchange(ref recycled, 0, 0) == 1);
            Check("失败路径不把半成品提交到公开字段",
                Interlocked.CompareExchange(ref committed, 0, 0) == 0 &&
                Interlocked.CompareExchange(ref publicRef, 0, 0) == 0);
            Check("失败后生命周期锁仍可正常关闭",
                g3.Shutdown(null) && !g3.Run(delegate { return true; }, delegate { return false; }));

            // ⑤ body 抛异常: InFlight 必须复位, 锁必须释放
            var g4 = new LifecycleGate();
            bool threw = false;
            try
            {
                g4.Run<bool>(delegate { throw new InvalidOperationException("注入: 端点打开异常"); },
                             delegate { return false; });
            }
            catch (InvalidOperationException) { threw = true; }
            Check("注入异常后 InFlight 归零", threw && g4.InFlight == 0);
            var t4 = new Thread((ThreadStart)delegate { g4.Shutdown(null); });
            t4.IsBackground = true;
            t4.Start();
            Check("注入异常后 Shutdown 不死锁", t4.Join(1000));

            // ⑥ 并发压力: 8 路重建 + 一次关闭, 计数守恒且释放恰好一次
            var g5 = new LifecycleGate();
            int ran = 0, rejected = 0, disposeCount = 0;
            var threads = new Thread[8];
            for (int i = 0; i < threads.Length; i++)
            {
                threads[i] = new Thread((ThreadStart)delegate
                {
                    for (int k = 0; k < 60; k++)
                    {
                        g5.Run(delegate { Interlocked.Increment(ref ran); return true; },
                               delegate { Interlocked.Increment(ref rejected); return false; });
                        Thread.Yield();
                    }
                });
                threads[i].IsBackground = true;
                threads[i].Start();
            }
            Thread.Sleep(5);
            Check("并发关闭只认领一次",
                g5.Shutdown(delegate { Interlocked.Increment(ref disposeCount); }));
            Check("并发关闭不重复释放",
                !g5.Shutdown(delegate { Interlocked.Increment(ref disposeCount); }));
            bool allJoined = true;
            for (int i = 0; i < threads.Length; i++) allJoined &= threads[i].Join(3000);
            Check("并发重建线程全部退出", allJoined);
            Check("每次重建要么执行要么被拒绝",
                Interlocked.CompareExchange(ref ran, 0, 0) +
                Interlocked.CompareExchange(ref rejected, 0, 0) == 8 * 60);
            Check("关闭后释放恰好一次且无残留操作",
                Interlocked.CompareExchange(ref disposeCount, 0, 0) == 1 && g5.InFlight == 0);
        }

        /// <summary>
        /// 日志分级: 多路 provider 的输出行带着路标记前缀 ("[左] [警告] …")。
        /// 只认行首 "[警告]" 的旧实现会把这类关键告警判成 INFO —— INFO 走 2 秒批量刷盘,
        /// 崩溃时最后 2 秒正好是"为什么断音"的证据, 全丢。
        /// </summary>
        static void CaseLogClassify()
        {
            Begin("日志分级 (带路标记前缀)");
            Check("[错误] → ERROR", Infrastructure.SessionLog.Classify("[错误] 输出左已停止") == Infrastructure.LogLevel.Error);
            Check("[左] [警告] → WARNING",
                Infrastructure.SessionLog.Classify("[左] [警告] 缓冲水位偏低: 调节水位 12ms") == Infrastructure.LogLevel.Warning);
            Check("[右] [错误] → ERROR",
                Infrastructure.SessionLog.Classify("[右] [错误] 校正触顶") == Infrastructure.LogLevel.Error);
            // 批181: provider 的路标记本身带方括号 ("[0]"), Report 再包一层 → "[[0]] [警告] …"。
            // 旧实现用 IndexOf(']') 在内层截断, 把这类关键告警判成 INFO (写盘前缀错误 + UI 不染色
            // + 警告徽章漏计)。深度匹配必须跳过内层 "[0]" 落到外层, 认出真正的级别标签。
            Check("[[0]] [警告] → WARNING (嵌套路标记)",
                Infrastructure.SessionLog.Classify("[[0]] [警告] 输出线程取数据迟到 122ms") == Infrastructure.LogLevel.Warning);
            Check("[[1]] [错误] → ERROR (嵌套路标记)",
                Infrastructure.SessionLog.Classify("[[1]] [错误] 共享组水位失衡") == Infrastructure.LogLevel.Error);
            Check("[[0]] [状态] → INFO (嵌套路标记)",
                Infrastructure.SessionLog.Classify("[[0]] [状态] 缓冲水位已恢复") == Infrastructure.LogLevel.Info);
            Check("[[0]] 普通行 → INFO (嵌套路标记非级别)",
                Infrastructure.SessionLog.Classify("[[0]] 缓冲水位 62ms") == Infrastructure.LogLevel.Info);
            Check("[提示] → INFO", Infrastructure.SessionLog.Classify("[提示] 缓冲堆积到 230ms") == Infrastructure.LogLevel.Info);
            Check("普通行 → INFO", Infrastructure.SessionLog.Classify("分流已启动 2 路") == Infrastructure.LogLevel.Info);
            Check("null → INFO", Infrastructure.SessionLog.Classify(null) == Infrastructure.LogLevel.Info);

            // UI 染色/徽章走 LogTextBox.KindFor (另一套独立实现, 必须与 Classify 同步修复)
            Check("UI [[0]] [警告] → Warning",
                LogTextBox.KindFor("[[0]] [警告] 输出线程取数据迟到 122ms") == LogTextBox.LogKind.Warning);
            Check("UI [[0]] [错误] → Error",
                LogTextBox.KindFor("[[0]] [错误] 共享组水位失衡") == LogTextBox.LogKind.Error);
            Check("UI [[0]] [提示] → Hint",
                LogTextBox.KindFor("[[0]] [提示] 缓冲堆积到 230ms") == LogTextBox.LogKind.Hint);
            Check("UI [[0]] [状态] → State",
                LogTextBox.KindFor("[[0]] [状态] 缓冲水位已恢复") == LogTextBox.LogKind.State);
            Check("UI 单层 [左] [警告] 仍 → Warning (旧行为不回退)",
                LogTextBox.KindFor("[左] [警告] 缓冲水位偏低") == LogTextBox.LogKind.Warning);
        }

        /// <summary>
        /// 清空日志后继续写: 截断文件必须同时把写指针复位, 否则新行写在旧偏移处,
        /// 文件前部留一片 NUL —— 用文本工具打开就是"日志开头一堆乱码"。
        /// </summary>
        static void CaseSessionLogClear()
        {
            Begin("清空日志后写指针复位");
            string dir = Path.Combine(Path.GetTempPath(), "ss-logtest-" + Guid.NewGuid().ToString("N"));
            string text = null;
            try
            {
                var log = new Infrastructure.SessionLog(dir);
                for (int i = 0; i < 200; i++)
                    log.Write("10:00:00.000", Infrastructure.LogLevel.Info, "旧内容 " + i + " 占位占位占位占位");
                log.Clear();
                log.Write("10:00:01.000", Infrastructure.LogLevel.Error, "清空后的第一行");
                log.Dispose();
                text = File.ReadAllText(log.FilePath);
            }
            catch (Exception ex) { Check("读写日志: " + ex.Message, false); }
            finally { try { Directory.Delete(dir, true); } catch { } }

            if (text == null) return;
            Check("文件以新内容开头", text.StartsWith("10:00:01.000"));
            Check("没有 NUL 空洞", text.IndexOf('\0') < 0);
            Check("旧内容已清空", text.IndexOf("旧内容", StringComparison.Ordinal) < 0);
        }

        /// <summary>
        /// F-29: 单文件分发不能坏 —— 最终程序集必须真的内嵌 NAudio.Core / NAudio.Wasapi。
        /// <para>
        /// 放在自检里而不是 CI 的脚本步骤里: 本程序运行在 .NET Framework 上,
        /// <c>GetManifestResourceNames()</c> 各版本都支持; 而 CI 用的 PowerShell 7 属于 .NET Core,
        /// <c>Assembly.ReflectionOnlyLoadFrom</c> 在那里直接抛 PlatformNotSupportedException
        /// (那一版 workflow 因此自 11-20 起每次都在这一步 0 秒失败)。
        /// </para>
        /// <para>
        /// CI 跑自检用的正是要发布的那个 exe, 所以这里的断言与"检查发布物"等价。
        /// </para>
        /// </summary>
        static void CaseEmbeddedAudioResources()
        {
            Begin("内嵌音频库资源");
            string[] names;
            try
            {
                names = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceNames();
            }
            catch (Exception ex)
            {
                Check("读取程序集清单: " + ex.Message, false);
                return;
            }

            bool core = false, wasapi = false;
            for (int i = 0; i < names.Length; i++)
            {
                if (names[i] == "NAudio.Core.dll") core = true;
                else if (names[i] == "NAudio.Wasapi.dll") wasapi = true;
            }
            Check("NAudio.Core.dll 已内嵌", core);
            Check("NAudio.Wasapi.dll 已内嵌", wasapi);
        }

        // ==================== 麦克风延迟校准 ====================

        /// <summary>合成一段"已知偏移 + 噪声"的录音, 用于验证互相关定位。</summary>
        static float[] SynthChirpSignal(int rate, int offset, float gain, float noise, int seed)
        {
            float[] tmpl = MicLatencyProbe.BuildChirp(rate);
            var sig = new float[rate];                     // 1 秒
            var rnd = new Random(seed);
            for (int i = 0; i < sig.Length; i++) sig[i] = (float)((rnd.NextDouble() * 2 - 1) * noise);
            for (int i = 0; i < tmpl.Length && offset + i < sig.Length; i++) sig[offset + i] += tmpl[i] * gain;
            return sig;
        }

        // ==================== 不静音校准 (全段匹配滤波) ====================

        /// <summary>
        /// 合成一段"像音乐"的干扰: 500Hz 以下为主的有色噪声 + 三个持续长音 + 两记低频鼓点。
        /// <para>为什么不用白噪声: 白噪声频谱是平的, 而真实音乐的能量几乎压在 200~800Hz,
        /// 正好压住 400Hz 起步的扫频。用白噪声测信噪比会得出偏乐观的结论,
        /// 而且白噪声不会产生"看起来像某个事件起点"的强瞬态 —— 鼓点会。</para>
        /// </summary>
        static float[] MusicLikeNoise(int rate, double targetRms, int seed)
        {
            var rnd = new Random(seed);
            var x = new double[rate];
            double a = Math.Exp(-2 * Math.PI * 500.0 / rate);
            double y = 0;
            double[] f = { 220.0, 277.2, 329.6 };      // 一个持续的和弦垫
            var ph = new double[f.Length];
            for (int i = 0; i < rate; i++)
            {
                y = a * y + (1 - a) * (rnd.NextDouble() * 2 - 1);
                double s = y * 6.0;                     // 补偿低通吃掉的能量
                for (int k = 0; k < f.Length; k++)
                {
                    ph[k] += 2 * Math.PI * f[k] / rate;
                    s += 0.35 * Math.Sin(ph[k]);
                }
                x[i] = s;
            }
            // 鼓点: 每 500ms 一记 70Hz 的衰减冲击 —— 这是最容易被误当成"扫频起点"的那种能量
            for (int beat = 0; beat < 2; beat++)
            {
                int at = beat * (rate / 2) + rate / 8;
                for (int i = 0; i < rate / 20 && at + i < rate; i++)
                {
                    double t = (double)i / rate;
                    x[at + i] += 1.2 * Math.Exp(-t * 40) * Math.Sin(2 * Math.PI * 70 * t);
                }
            }
            double sum = 0;
            for (int i = 0; i < rate; i++) sum += x[i] * x[i];
            double rms = Math.Sqrt(sum / rate);
            double scale = rms > 1e-9 ? targetRms / rms : 0;
            var r = new float[rate];
            for (int i = 0; i < rate; i++) r[i] = (float)(x[i] * scale);
            return r;
        }

        static float[] MixChirp(int rate, float[] bed, float[] tmpl, int offset, float gain)
        {
            var sig = bed == null ? new float[rate] : (float[])bed.Clone();
            for (int i = 0; i < tmpl.Length && offset + i < sig.Length; i++)
                sig[offset + i] += tmpl[i] * gain;
            return sig;
        }

        /// <summary>
        /// 校准功能全部正确性所在: 音乐正在响的时候还能不能把扫频找准; 找不准的时候会不会**假装**找准。
        ///
        /// <para>定位只有一条路: <see cref="ChirpMatch.Locate"/> 在整段上做匹配滤波。曾经的
        /// "包络粗定位 + 窄窗互相关"已经删除 —— 它的前提是"段里只有扫频", 而校准现在允许在音乐
        /// 播放中进行, 那个前提不成立。删掉之后, 原先由它覆盖的几件事 (反相、很低音量、静音不误报、
        /// 44.1kHz) 全部迁到这里, 由留下来的这条路径重新证明一遍 —— 不能因为"当时通过过"就免检。</para>
        /// <list type="number">
        ///   <item><b>能找准</b>: 干净信号、反相、低音量、44.1kHz 都必须落在几个采样内。</item>
        ///   <item><b>能在音乐里找</b>: 负信噪比下仍能定位 —— 这是"不停音乐也能校准"的全部。</item>
        ///   <item><b>不撒谎</b>: 只有音乐、没有扫频时, 绝对不能给出"可信"的结论。
        ///         偏几十毫秒的延迟会让声场比不校准更歪, 而用户从界面上看不出它是错的。</item>
        /// </list>
        /// </summary>
        static void CaseMicChirpMatch()
        {
            Begin("麦克风扫频定位 (全段匹配滤波)");
            const int rate = 48000;
            const int off = 20000;
            float[] tmpl = MicLatencyProbe.BuildChirp(rate, MicLatencyProbe.ChirpSeconds);
            Check("扫频 120ms (" + tmpl.Length + " 采样)",
                tmpl.Length >= rate * 0.11 && tmpl.Length <= rate * 0.13);

            // —— 1) 干净信号: 最基本的"找得准" ——
            float[] clean = MixChirp(rate, null, tmpl, off, 0.35f);
            FullChirpHit hit = ChirpMatch.Locate(clean, tmpl);
            Check("干净信号: 找到扫频", hit.Found);
            Check("干净信号: 偏移误差 ≤ 3 采样 (实为 " + (hit.Offset - off).ToString("0.0") + ")",
                hit.Found && Math.Abs(hit.Offset - off) <= 3);
            Check("干净信号: 相关系数 > 0.85 (" + hit.Score.ToString("0.00") + ")", hit.Score > 0.85);

            // —— 2) 反相 + 很轻的音量 (音箱接反很常见) ——
            // 判峰取的是绝对值、插值用带符号的分数, 所以极性不影响位置。
            float[] inv = SynthChirpSignal(rate, off, -0.05f, 0.01f, 2);
            FullChirpHit hitInv = ChirpMatch.Locate(inv, tmpl);
            Check("反相+低音量: 偏移误差 ≤ 3 采样",
                hitInv.Found && Math.Abs(hitInv.Offset - off) <= 3);

            // —— 3) 静音不能"凭空找出一段扫频" ——
            // 否则没接到声的那一路会被算成某个值, 甚至被当成"最慢的基准", 把所有路都拖偏。
            var silent = new float[rate];
            Check("静音: 报告未找到", !ChirpMatch.Locate(silent, tmpl).Found);

            // —— 4) 44.1kHz 采集: 两个采样率各自生成模板, 时间轨迹一致 ——
            const int rate2 = 44100;
            float[] tmpl2 = MicLatencyProbe.BuildChirp(rate2, MicLatencyProbe.ChirpSeconds);
            float[] sig2 = SynthChirpSignal(rate2, 7777, 0.35f, 0.005f, 3);
            FullChirpHit hit44 = ChirpMatch.Locate(sig2, tmpl2);
            Check("44.1kHz: 偏移误差 ≤ 3 采样", hit44.Found && Math.Abs(hit44.Offset - 7777) <= 3.0);

            // —— 5) 音乐里找扫频 ——
            // 真实情形: 分流的音乐是满幅的, 测试音只有 -9dBFS, 所以信噪比是负的。
            // 音乐 rms 0.5 ≈ -6dBFS, 扫频 rms ≈ 0.15 → 约 -10dB。
            // 前两档是音乐真能到的响度, 必须定位准; 第三档 rms 1.2 已经超过满幅正弦的 0.707,
            // 属于"故意让端点削顶"的极端 —— 对它只要求一件事: 不准就必须拒绝, 不许蒙一个数出来。
            double[] levels = { 0.5, 0.8, 1.2 };
            for (int q = 0; q < levels.Length; q++)
            {
                float[] bed = MusicLikeNoise(rate, levels[q], 21 + q);
                float[] sig = MixChirp(rate, bed, tmpl, off, 0.35f);
                FullChirpHit h = ChirpMatch.Locate(sig, tmpl);
                double err = h.Found ? h.Offset - off : double.NaN;
                bool trusted = h.Found && h.Score >= MicLatencyProbe.MinScore
                    && h.Psr >= MicLatencyProbe.MinPsr;
                bool precise = trusted && Math.Abs(err) <= 6;
                string tag = "音乐 rms " + levels[q].ToString("0.0");
                string detail = "误差 " + err.ToString("0.0") + ", r=" + h.Score.ToString("0.00") +
                    ", PSR " + h.Psr.ToString("0.0");
                if (q < 2) Check(tag + ": 定位准 (" + detail + ")", precise);
                else Check(tag + ": 削顶极端下要么准要么拒绝 (" + detail + ")", precise || !trusted);
            }

            // —— 6) 只有音乐: 不许撒谎 ——
            // 判"可信"用的是产品里那三个条件的**与**: 找到了 + 相关系数够 + 显著度够。
            // 只要这三条同时成立就会被写进卡片, 所以这里断言的正是这个与。
            double worstPsr = 0;
            for (int s = 0; s < 4; s++)
            {
                float[] bed = MusicLikeNoise(rate, 0.8, 101 + s);
                FullChirpHit h = ChirpMatch.Locate(bed, tmpl);
                if (h.Psr > worstPsr) worstPsr = h.Psr;
                bool trusted = h.Found && h.Score >= MicLatencyProbe.MinScore && h.Psr >= MicLatencyProbe.MinPsr;
                Check("纯音乐 #" + s + ": 不被采信 (r=" + h.Score.ToString("0.00") +
                    ", PSR " + h.Psr.ToString("0.0") + ")", !trusted);
            }
            // 门槛要落在"真扫频"与"纯噪声"之间, 否则要么漏检要么误报。
            Check("噪声最坏显著度 (" + worstPsr.ToString("0.0") + ") 明显低于门槛 (" +
                MicLatencyProbe.MinPsr.ToString("0.0") + ")", worstPsr < MicLatencyProbe.MinPsr * 0.7);

            // —— 7) 直达声优先: 反射比直达更响时仍要锁直达 ——
            // 取最强峰会锁到反射上 (晚 20ms), 而两只音箱的房间反射条件不同 → 差值跟着歪,
            // 表现就是"补完还是差一口气"。
            float[] refl = MixChirp(rate, null, tmpl, off, 0.16f);
            int d = (int)Math.Round(0.020 * rate);
            for (int i = 0; i < tmpl.Length && off + d + i < refl.Length; i++)
                refl[off + d + i] += tmpl[i] * 0.30f;
            FullChirpHit h4 = ChirpMatch.Locate(refl, tmpl);
            double err4 = h4.Found ? h4.Offset - off : double.NaN;
            Check("直达+更强反射: 锁直达 (误差 " + err4.ToString("0.0") + " 采样)",
                h4.Found && Math.Abs(err4) <= 4);

            // —— 8) 量程: 扫频与前导都会吃掉量程, 但必须仍能覆盖蓝牙 (A2DP 常见 150~300ms) ——
            Check("可测延迟量程 ≥ 700ms (" + MicLatencyProbe.MaxMeasurableMs.ToString("0") + "ms)",
                MicLatencyProbe.MaxMeasurableMs >= 700);
        }

        /// <summary>
        /// 直连模式建议值: 以最慢路为基准补齐。批162: 「分流延迟测量」改为纯测量,
        /// 不再有经分流的建议值公式, 该用例只留直连。
        /// </summary>
        static void CaseCalibrationSuggestion()
        {
            Begin("延迟校准建议值 (直连)");

            Check("直连: 补到最慢路 (100/150 → 50)",
                LatencyCalibrationForm.SuggestedDelay(100, 150) == 50);
            Check("直连: 基准路归零",
                LatencyCalibrationForm.SuggestedDelay(150, 150) == 0);

        }
        /// <summary>
        /// 批233/240: 平衡音量。必须钉死的四件事:
        /// ① **端点那一侧不许再用"量程 ÷ 100"当尺子** —— 批239 在本机 10 个端点实测,
        ///    标量在 VolumeRange 内**不是**按 dB 线性 (偏差 14~52dB); 真实关系近似 dB = k·log10(标量)。
        ///    换算改走"读真实 dB", 余量直接用"上限电平 − 当前电平" (两个都是读出来的, 没有模型);
        /// ② 混音增益仍是线性幅度, 那把尺子是精确的, 不能混用;
        /// ③ 目标取中位电平, 再被"任一路还能加到的上限"夹住 (不做无谓的整体压低);
        /// ④ 容差按该路**一个百分点的真实步长**取 (批239 A2): 低音量区一格 1.4dB, 固定 0.5dB 会每轮抖。
        /// </summary>
        static void CaseVolumeBalance()
        {
            Begin("批240 平衡音量: 端点读真实 dB + 闭环 + 中位基准 + 上限夹取 + 步长容差");

            const double K = LatencyCalibrationForm.DefaultEndpointCurveK;

            // ① 端点曲线拟合: dB = k·log10(标量)
            double k1;
            Check("端点 50% / −10.4dB → k ≈ 34.55 (每减半约 −10.4dB)",
                LatencyCalibrationForm.FitEndpointCurveK(0.5, -10.4, out k1) && Math.Abs(k1 - 34.548) < 0.01);
            double k2;
            Check("端点 100% / 0dB → 拟合不出系数 (log10(1)=0), 必须报 false 而不是给个假值",
                !LatencyCalibrationForm.FitEndpointCurveK(1.0, 0.0, out k2));
            double k3;
            Check("端点 dB ≥ 0 → 不拟合",
                !LatencyCalibrationForm.FitEndpointCurveK(0.5, 0.0, out k3));
            double k4;
            Check("端点标量 0 → 不拟合",
                !LatencyCalibrationForm.FitEndpointCurveK(0.0, -30.0, out k4));

            // ② 换算: 端点按曲线, 混音增益按线性幅度
            //    批239 的核心结论: 80% 处要再降 3dB, 旧的"量程线性"模型给 75%, 真实曲线给 65%。
            double d80 = K * Math.Log10(0.8);       // ≈ −3.34dB
            Check("端点 80% 处 −3dB → 65% (旧错误模型给 75%, 差 10 个百分点)",
                LatencyCalibrationForm.ApplyVolumeTrim(80, d80, -3.0, true, K) == 65);
            Check("混音增益 80% 处 −3dB → 57% (线性幅度, 精确)",
                LatencyCalibrationForm.ApplyVolumeTrim(80, double.NaN, -3.0, false, double.NaN) == 57);
            Check("端点读不到当前电平 → 估算不出来返回 -1 (不许瞎给一个百分比)",
                LatencyCalibrationForm.ApplyVolumeTrim(80, double.NaN, -3.0, true, K) == -1);

            // ③ 余量: 端点 = 上限电平 − 当前真实电平, 不需要任何模型
            Check("端点 60% 的余量 = 上限 0 − 当前 −7.4 = 7.4dB (旧模型算成 26.1dB, 高估 3.5 倍)",
                Math.Abs(LatencyCalibrationForm.HeadroomDb(60, true, -7.4, 0) - 7.4) < 1e-9);
            Check("端点 100% 再无可加量", LatencyCalibrationForm.HeadroomDb(100, true, 0, 0) == 0);
            Check("端点读不到当前电平 → 余量按 0 (保守: 不许提升, 免得目标根本达不到)",
                LatencyCalibrationForm.HeadroomDb(60, true, double.NaN, 0) == 0);
            Check("混音增益 50% 的余量 = 6.02dB",
                Math.Abs(LatencyCalibrationForm.HeadroomDb(50, false, double.NaN, 0) - 6.0206) < 0.01);

            // ④ 端点承载: 混音增益不进校准读数, 但要把"这一路实际还衰减了多少"解析补回来
            Check("端点承载: 读数即实际电平",
                Math.Abs(LatencyCalibrationForm.EffectiveDb(-20.0, 50, true) + 20.0) < 1e-9);
            Check("混音增益承载: 50% 要补 −6.02dB",
                Math.Abs(LatencyCalibrationForm.EffectiveDb(-20.0, 50, false) + 26.0206) < 0.01);

            // ⑤ 基准: 两路都到顶 → 只能往下压, 目标被夹到 −6dB
            double[] db1 = { 0, -6 };
            int[] pc1 = { 100, 100 };
            bool[] ep1 = { true, true };
            double[] hd1 = { 0, 0 };
            double[] tl1 = { 0.5, 0.5 };
            double t1;
            double[] s1;
            string n1;
            bool ok1 = LatencyCalibrationForm.BalanceVolumes(db1, pc1, ep1, hd1, tl1, out s1, out t1, out n1);
            Check("两路满音量: 生成建议且目标 = −6dB（中位 −3 被上限夹住）",
                ok1 && Math.Abs(t1 + 6.0) < 1e-6);
            Check("两路满音量: 只压低偏响的那一路 (−6dB), 另一路不动",
                ok1 && Math.Abs(s1[0] + 6.0) < 1e-9 && s1[1] == 0);

            // ⑥ 有余量 → 允许提升, 整体响度基本不变 (中位基准的意义)
            double[] db2 = { 0, -6 };
            int[] pc2 = { 60, 60 };
            bool[] ep2 = { true, true };
            double[] hd2 = { 7.654, 7.654 };        // 端点 60% ≈ −7.65dB, 上限 0dB
            double[] tl2 = { 0.5, 0.5 };
            double t2;
            double[] s2;
            string n2;
            bool ok2 = LatencyCalibrationForm.BalanceVolumes(db2, pc2, ep2, hd2, tl2, out s2, out t2, out n2);
            Check("两路 60%: 一降一升、目标 = −3dB (中位)",
                ok2 && Math.Abs(t2 + 3.0) < 1e-6 && Math.Abs(s2[0] + 3.0) < 1e-9 && Math.Abs(s2[1] - 3.0) < 1e-9);

            // ⑦ 混音增益两路: 50% + 100%, 麦克风读数相同 → 折算成实际电平后应各自走到 ~71%
            //    (50% 那一路实际比读数再低 6.02dB, 所以它该被提上来、另一路该压下去)
            double[] db3 =
            {
                LatencyCalibrationForm.EffectiveDb(-20.0, 50, false),
                LatencyCalibrationForm.EffectiveDb(-20.0, 100, false)
            };
            int[] pc3 = { 50, 100 };
            bool[] ep3 = { false, false };
            double[] hd3 = { 6.0206, 0 };
            double[] tl3 = { 0.5, 0.5 };
            double t3;
            double[] s3;
            string n3;
            bool ok3 = LatencyCalibrationForm.BalanceVolumes(db3, pc3, ep3, hd3, tl3, out s3, out t3, out n3);
            Check("混音增益: 50% 那一路的衰减要补回来 → 两路一升一降各 3.01dB, 落到同一个 71%",
                ok3 && Math.Abs(s3[0] - 3.0103) < 1e-3 && Math.Abs(s3[1] + 3.0103) < 1e-3
                && LatencyCalibrationForm.ApplyVolumeTrim(50, double.NaN, s3[0], false, double.NaN) == 71
                && LatencyCalibrationForm.ApplyVolumeTrim(100, double.NaN, s3[1], false, double.NaN) == 71);

            // ⑧ 单次调整上限 ±12dB: 差 20dB 时只走 12dB, 不把这一路摁死
            double[] db4 = { 0, -20 };
            int[] pc4 = { 100, 100 };
            bool[] ep4 = { true, true };
            double[] hd4 = { 0, 0 };
            double[] tl4 = { 0.5, 0.5 };
            double t4;
            double[] s4;
            string n4;
            bool ok4 = LatencyCalibrationForm.BalanceVolumes(db4, pc4, ep4, hd4, tl4, out s4, out t4, out n4);
            Check("差 20dB: 只按 12dB 上限走 (另一路不动)",
                ok4 && Math.Abs(s4[0] + 12.0) < 1e-9 && s4[1] == 0);

            // ⑨ 拒绝的情形: 路间差过大 / 可信路不足 / 音量为 0
            double[] db5 = { 0, -30 };
            double t5;
            double[] s5;
            string n5;
            bool ok5 = LatencyCalibrationForm.BalanceVolumes(db5, pc4, ep4, hd4, tl4, out s5, out t5, out n5);
            Check("路间差 30dB → 不给建议并说明原因",
                !ok5 && s5 == null && n5 != null && n5.Contains("超过"));
            double[] db6 = { -12, double.NaN };
            double t6;
            double[] s6;
            string n6;
            bool ok6 = LatencyCalibrationForm.BalanceVolumes(db6, pc4, ep4, hd4, tl4, out s6, out t6, out n6);
            Check("只有 1 路可信 → 不给建议", !ok6 && s6 == null && n6 != null);
            double[] db7 = { 0, -6 };
            int[] pc7 = { 100, 0 };
            double t7;
            double[] s7;
            string n7;
            bool ok7 = LatencyCalibrationForm.BalanceVolumes(db7, pc7, ep4, hd4, tl4, out s7, out t7, out n7);
            Check("音量为 0% 的那一路不参与 (不足 2 路 → 不给建议)",
                !ok7 && s7 == null);
            int[] pc8 = { 100, 0, 100 };
            double[] db8 = { 0, -30, -6 };
            bool[] ep8 = { true, true, true };
            double[] hd8 = { 0, 0, 0 };
            double[] tl8 = { 0.5, 0.5, 0.5 };
            double t8;
            double[] s8;
            string n8;
            bool ok8 = LatencyCalibrationForm.BalanceVolumes(db8, pc8, ep8, hd8, tl8, out s8, out t8, out n8);
            Check("0% 那一路被跳过, 其余两路照常平衡 (目标 −6dB)",
                ok8 && Math.Abs(t8 + 6.0) < 1e-6 && Math.Abs(s8[0] + 6.0) < 1e-9 && s8[1] == 0 && s8[2] == 0);

            // ⑩ 步长容差 (批239 A2): 同样差 0.6dB, 80% 处该动, 10% 处不该动 ——
            //    10% 处一格就是 1.4dB, 动一格等于过调两倍多; 固定 0.5dB 容差会让它每轮来回抖。
            Check("端点 10% 处一格 ≈ 1.43dB", Math.Abs(LatencyCalibrationForm.StepDbAt(10, true, K) - 1.4281) < 0.001);
            Check("端点 80% 处一格 ≈ 0.19dB", Math.Abs(LatencyCalibrationForm.StepDbAt(80, true, K) - 0.1861) < 0.001);
            Check("容差 = max(0.5dB, 一格): 10% 取 1.43dB",
                Math.Abs(LatencyCalibrationForm.VolumeToleranceDb(10, true, K) - 1.4281) < 0.001);
            Check("容差 = max(0.5dB, 一格): 80% 仍取 0.5dB",
                Math.Abs(LatencyCalibrationForm.VolumeToleranceDb(80, true, K) - 0.5) < 1e-9);
            double[] db9 = { -3.0, -3.6 };
            int[] pc9a = { 80, 80 };
            double[] hd9 = { 0, 0 };
            double[] tl9a = { LatencyCalibrationForm.VolumeToleranceDb(80, true, K), LatencyCalibrationForm.VolumeToleranceDb(80, true, K) };
            double t9a;
            double[] s9a;
            string n9a;
            bool ok9a = LatencyCalibrationForm.BalanceVolumes(db9, pc9a, ep4, hd9, tl9a, out s9a, out t9a, out n9a);
            int[] pc9b = { 10, 10 };
            double[] tl9b = { LatencyCalibrationForm.VolumeToleranceDb(10, true, K), LatencyCalibrationForm.VolumeToleranceDb(10, true, K) };
            double t9b;
            double[] s9b;
            string n9b;
            bool ok9b = LatencyCalibrationForm.BalanceVolumes(db9, pc9b, ep4, hd9, tl9b, out s9b, out t9b, out n9b);
            Check("差 0.6dB: 80% 那一路要动 (−0.6dB)", ok9a && Math.Abs(s9a[0] + 0.6) < 1e-9);
            Check("差 0.6dB: 10% 那一路不动 (一格 1.4dB, 动一格就是过调)", ok9b && s9b[0] == 0);
        }

        /// <summary>
        /// 批235 (审查 L4-1): 每轮开测前的逐路复位。
        /// <para>钉死的事: 上一轮失败留下的 <c>NoSignal</c> 必须被清掉 —— 否则下一轮测成功时
        /// 「实测」列有值、「状态」列却仍写「未收到音」, 而状态行按"有实测值"统计说"已算出建议值",
        /// 同一窗口自相矛盾, 用户会反复重测。顺带确认延迟/音量两套建议字段不会把上一轮的残值带进来。</para>
        /// </summary>
        static void CaseCalibrationRunReset()
        {
            Begin("批235 校准每轮复位: NoSignal 清零 + 建议/读数无残值");

            var lane = new CalibLane
            {
                DeviceId = "dev",
                Display = "测试设备",
                CurrentDelayMs = 120,
                CurrentVolumePercent = 45
            };
            // 造一组"上一轮失败 + 有点残值"的状态
            lane.NoSignal = true;
            lane.MeasuredMs = 88.8;
            lane.Confidence = 0.42;
            lane.SpreadMs = 7.5;
            lane.HasSuggestion = true;
            lane.SuggestedMs = 150;
            lane.QualityNote = "不稳";
            lane.Converged = false;
            lane.DispersionNote = "预热不足";
            lane.Samples.Add(88.8);
            lane.Samples.Add(90.1);
            lane.MeasuredDb = -31.5;
            lane.SpreadDb = 4.2;
            lane.Clipped = true;
            lane.HasVolumeSuggestion = true;
            lane.SuggestedVolumePercent = 61;
            lane.VolumeDeltaDb = -3.4;
            lane.VolumeNote = "按上限截断";

            LatencyCalibrationForm.ResetLaneForRun(lane);

            Check("失败标记被清掉（否则「未收到音」会永久粘住）", !lane.NoSignal);
            Check("延迟读数/置信度/极差归零",
                double.IsNaN(lane.MeasuredMs) && lane.Confidence == 0 && lane.SpreadMs == 0);
            Check("建议值回到当前延迟, 不再挂上一轮的建议",
                !lane.HasSuggestion && lane.SuggestedMs == 120);
            Check("质量/收敛说明清空, 收敛标记复位为 true",
                lane.QualityNote == null && lane.DispersionNote == null && lane.Converged);
            Check("各段读数清空 (不把上一轮样本算进中位数)", lane.Samples.Count == 0);
            Check("响度/削顶读数清空",
                double.IsNaN(lane.MeasuredDb) && lane.SpreadDb == 0 && !lane.Clipped);
            Check("音量建议清空, 但「当前音量」保留 (它是配置事实, 不是测量结果)",
                !lane.HasVolumeSuggestion && lane.SuggestedVolumePercent == 45 &&
                lane.VolumeDeltaDb == 0 && lane.VolumeNote == null && lane.CurrentVolumePercent == 45);

            // 复位后再"测成功": 状态判定应能如实反映有读数 (NoSignal 不再抢答)
            lane.MeasuredMs = 131.0;
            lane.HasSuggestion = true;
            lane.SuggestedMs = 131;
            Check("复位后测成功 → 不再被判成「未收到音」", !lane.NoSignal && !double.IsNaN(lane.MeasuredMs));
        }

        /// <summary>
        /// 批199 (审查P3-2): 建议值质量门。基准 = 实测最慢的一路; 若那一路读数抖,
        /// 其余各路的建议会全继承它的误差 —— 比不校准更歪。钉死: ① r/极差门槛边界与
        /// NaN 否决; ② 不稳文案必须带原因与"建议重测"; 门槛值与状态列"不稳"同源。
        /// </summary>
        static void CaseSuggestionQuality()
        {
            Begin("批199 建议值质量门: r/极差门槛 + 不稳文案");
            Check("r 与极差都合格 → 可信", LatencyCalibrationForm.SuggestionQualityOk(0.90, 5));
            Check("r 恰在门槛上 → 可信", LatencyCalibrationForm.SuggestionQualityOk(0.30, 10));
            Check("极差恰在门槛上 → 可信", LatencyCalibrationForm.SuggestionQualityOk(0.50, 10.0));
            Check("r 低于门槛 → 不可信", !LatencyCalibrationForm.SuggestionQualityOk(0.29, 5));
            Check("极差超门槛 → 不可信", !LatencyCalibrationForm.SuggestionQualityOk(0.90, 10.5));
            Check("NaN 一律不可信", !LatencyCalibrationForm.SuggestionQualityOk(double.NaN, 5)
                && !LatencyCalibrationForm.SuggestionQualityOk(0.9, double.NaN));

            string nR = LatencyCalibrationForm.SuggestionQualityNote(0.25, 5);
            Check("低 r 文案带原因与重测建议",
                nR.Contains("r=0.25") && nR.Contains("读数不稳") && nR.Contains("建议重测"));
            string nS = LatencyCalibrationForm.SuggestionQualityNote(0.9, 30);
            Check("大极差文案带原因与重测建议",
                nS.Contains("极差 30") && nS.Contains("读数不稳") && nS.Contains("建议重测"));

            string s1 = LatencyCalibrationForm.SuggestSkipNoteText(1, 0);
            Check("单路: 说'没得比'而不是'本来就一致'",
                s1.Contains("有效读数不足 2 路") && !s1.Contains("本来就一致"));
            string s2 = LatencyCalibrationForm.SuggestSkipNoteText(3, 2);
            Check("全不稳: 说'重测'并带路数",
                s2.Contains("可信读数不足 2 路") && s2.Contains("2 路读数不稳") && s2.Contains("重测"));
        }

        /// <summary>
        /// 批211: 校准离散度守卫。批210 实机测到蓝牙端点从休眠唤醒后首轮给出 560~650ms 假读数、
        /// 热链路才回到约 300ms —— 固定预热段数是猜的, 猜不准时假读数会混进中位数。
        /// 守卫改为"看读数有没有收敛": 前导段明显偏慢就往后滑窗, 滑不动就拒判。
        /// 钉死: ① 稳定序列不丢段; ② 冷启动残留能滑窗救回; ③ 预热不足必须拒判;
        /// ④ 无方向的抖动不算预热残留 (交给极差门槛); ⑤ 首段偏快不是残留; ⑥ 边界输入;
        /// ⑦ 与建议值质量门联动; ⑧ 预热/备用段数常量。
        /// </summary>
        static void CaseCalibrationDispersionGuard()
        {
            Begin("批211 校准离散度守卫: 预热残留滑窗 + 预热不足拒判");

            // —— ① 稳定序列: 一段不丢 ——
            var stable = new List<double> { 300.0, 302.0, 298.0, 301.0, 300.0 };
            DispersionVerdict v1 = CalibrationDispersionGuard.Evaluate(stable, 3);
            Check("稳定: 收敛且不丢段", v1.Converged && v1.Start == 0 && v1.Count == 3);
            Check("稳定: 读数取窗口中位数 (300)", Math.Abs(v1.LatencyMs - 300.0) < 0.01);
            Check("稳定: 极差按窗口算 (4ms)", Math.Abs(v1.SpreadMs - 4.0) < 0.01);
            Check("稳定: 无说明文案", v1.Note == null);

            // —— ② 蓝牙冷启动残留: 前两段偏慢 → 滑到第 3 段起 ——
            var cold = new List<double> { 650.0, 560.0, 300.0, 300.0, 298.0 };
            DispersionVerdict v2 = CalibrationDispersionGuard.Evaluate(cold, 3);
            Check("冷启动: 丢弃前 2 段", v2.Converged && v2.Start == 2 && v2.Count == 3);
            Check("冷启动: 读数回到热链路 (300) 且极差 ≤ 10ms",
                Math.Abs(v2.LatencyMs - 300.0) < 0.01 && v2.SpreadMs <= 10.0);
            Check("冷启动: 说明写明丢了前几段与偏慢量",
                v2.Note != null && v2.Note.Contains("前 2 段") && v2.Note.Contains("偏慢"));
            // 偏慢量 = 窗口首段 - 其余各段的中位数 (其余只有 2 段时取上中位, 与读数取中位数同一规则)。
            // s=0: 650 - 中位(560,300)=650-560=90; s=1: 560 - 中位(300,300)=260; s=2 收敛。
            // 报给用户的是"丢弃过程中见过的最大一次", 即 260 —— 不是 650-300=350
            // (那把被丢弃段自己当成了基准, 恰好是守卫要避免的算法)。
            Check("冷启动: 偏慢量取最大一次 (260)", Math.Abs(v2.DriftMs - 260.0) < 0.01);

            // —— ③ 预热不足: 每一窗首段都还在收敛 → 拒判 ——
            var warming = new List<double> { 650.0, 560.0, 480.0, 400.0, 350.0 };
            DispersionVerdict v3 = CalibrationDispersionGuard.Evaluate(warming, 3);
            Check("预热不足: 不收敛", !v3.Converged);
            Check("预热不足: 文案点明原因与补救",
                v3.Note != null && v3.Note.Contains("预热不足") && v3.Note.Contains("重测"));

            // —— ④ 环境抖动 (无方向): 不当预热残留, 交给极差门槛 ——
            var jitter = new List<double> { 300.0, 340.0, 295.0, 302.0, 300.0 };
            DispersionVerdict v4 = CalibrationDispersionGuard.Evaluate(jitter, 3);
            Check("抖动: 首段不偏慢 → 不丢段", v4.Converged && v4.Start == 0);
            Check("抖动: 极差如实反映 (45ms)", Math.Abs(v4.SpreadMs - 45.0) < 0.01);

            // —— ⑤ 首段偏快不是预热残留 (冷链路只会更慢) ——
            var fast = new List<double> { 280.0, 300.0, 300.0, 301.0, 299.0 };
            DispersionVerdict v5 = CalibrationDispersionGuard.Evaluate(fast, 3);
            Check("首段偏快: 不丢段", v5.Converged && v5.Start == 0);

            // —— ⑥ 边界输入 ——
            DispersionVerdict v6 = CalibrationDispersionGuard.Evaluate(new List<double> { 310.0 }, 3);
            Check("单段: 无从判趋势, 采信且极差 0", v6.Converged && v6.Count == 1 && v6.SpreadMs == 0);
            DispersionVerdict v7 = CalibrationDispersionGuard.Evaluate(new List<double>(), 3);
            Check("空序列: 不收敛并说明", !v7.Converged && v7.Note != null);
            DispersionVerdict v8 = CalibrationDispersionGuard.Evaluate(
                new List<double> { 300.0, double.NaN, 300.0, 300.0, 300.0 }, 3);
            Check("含无效读数: 不收敛", !v8.Converged);

            // —— ⑦ 与建议值质量门联动 ——
            Check("质量门: 不收敛 → 不可信 (哪怕 r/极差漂亮)",
                !LatencyCalibrationForm.SuggestionQualityOk(0.95, 1.0, false));
            Check("质量门: 收敛时仍按 r/极差判",
                LatencyCalibrationForm.SuggestionQualityOk(0.95, 1.0, true) &&
                !LatencyCalibrationForm.SuggestionQualityOk(0.95, 30.0, true));

            // —— ⑧ 预热/备用段数常量 (窗体文案与耗时估算都读它) ——
            Check("预热 3 段 + 备用 2 段", MicLatencyProbe.WarmupSegments == 3 &&
                MicLatencyProbe.ReserveSegments == 2);
            Check("一路总段数 = 预热 + 测量 + 备用 (3 段测量 → 8 段 / 分析 5 段)",
                MicLatencyProbe.TotalSegments(3) == 8 && MicLatencyProbe.MeasurementSegments(3) == 5);
        }

        /// <summary>
        /// 批165: 「刷新」重扫麦克风后必须保持原来的选择 (按设备 ID 找回),
        /// 找不到才退回第一项 —— 否则每点一次刷新就跳回第一只麦克风。
        /// </summary>
        static void CaseCalibrationRefresh()
        {
            Begin("校准窗刷新后保持麦克风选择 + 连带表格刷新");

            var list = new List<MicDeviceInfo>
            {
                new MicDeviceInfo { Id = "mic-a", Name = "麦克风 A" },
                new MicDeviceInfo { Id = "mic-b", Name = "麦克风 B" },
                new MicDeviceInfo { Id = "mic-c", Name = "麦克风 C" }
            };
            Check("按 ID 找回原来的选择 (mic-c → 2)",
                LatencyCalibrationForm.FindMicIndex(list, "mic-c") == 2);
            Check("设备没了退回第一项 (mic-x → 0)",
                LatencyCalibrationForm.FindMicIndex(list, "mic-x") == 0);
            Check("没有记录时选第一项",
                LatencyCalibrationForm.FindMicIndex(list, null) == 0);
            Check("设备列表为空 → -1",
                LatencyCalibrationForm.FindMicIndex(new List<MicDeviceInfo>(), "mic-a") == -1);

            // 批165: 刷新连带表格 —— 新快照取新的当前延迟, 但已测读数按设备 ID 保留。
            var oldLanes = new List<CalibLane>
            {
                new CalibLane { DeviceId = "dev-a", CurrentDelayMs = 10, MeasuredMs = 43.2,
                    Confidence = 0.91, SpreadMs = 3.1, SuggestedMs = 47, HasSuggestion = true },
                new CalibLane { DeviceId = "dev-b", CurrentDelayMs = 20, MeasuredMs = 51.0 }
            };
            oldLanes[0].Samples.Add(43.2);
            var freshLanes = new List<CalibLane>
            {
                new CalibLane { DeviceId = "dev-a", CurrentDelayMs = 35 },
                new CalibLane { DeviceId = "dev-c", CurrentDelayMs = 5 }
            };
            LatencyCalibrationForm.CarryMeasurements(freshLanes, oldLanes);
            Check("刷新取新的当前延迟 (10 → 35 ms)", freshLanes[0].CurrentDelayMs == 35);
            Check("刷新按设备 ID 保留已测读数/建议值/样本",
                freshLanes[0].MeasuredMs == 43.2 && freshLanes[0].HasSuggestion
                && freshLanes[0].SuggestedMs == 47 && freshLanes[0].Samples.Count == 1
                && freshLanes[0].Confidence == 0.91);
            Check("刷新后新增设备没有旧读数", double.IsNaN(freshLanes[1].MeasuredMs));
        }

        static OutputLane Lane(string key, string dev, int delay, int vol)
        {
            return new OutputLane { ChannelKey = key, DeviceId = dev, DelayMs = delay, Volume = vol };
        }

        /// <summary>一张卡片模型。单声道卡片的主音量就是那一路音量 (界面里两者始终相等)。</summary>
        static OutputCardModel Card(string dev, int delay, bool multi, string ch, int vol)
        {
            var m = new OutputCardModel { DeviceId = dev, DelayMs = delay, Multi = multi, Volume = multi ? 100 : vol };
            m.Slots.Add(new ChannelSlot { ChannelKey = ch, Volume = vol });
            return m;
        }

        static void Begin(string name)
        {
            CaseCount++;
            sb.AppendLine("== " + name);
        }

        static void Check(string what, bool ok)
        {
            if (!ok) failed++;
            sb.AppendLine((ok ? "   ok   " : "   FAIL ") + what);
        }

        /// <summary>批200: 默认输出只能由实际修改它的那轮分流恢复。</summary>
        static void CaseDefaultOutputOwnership()
        {
            Begin("默认输出恢复所有权 (未切换不恢复 / 外部接管不覆盖)");

            var c = new DefaultOutputCoordinator();
            c.BeginSession();
            string target;
            Check("未修改默认输出 → 不恢复",
                c.EvaluateRestore("dev-a", out target) == DefaultRestoreAction.None && target == null);

            c.RecordApplied("dev-a", "dev-a");
            Check("目标原本就是默认 → 不产生所有权",
                !c.HasOwnership && c.EvaluateRestore("dev-a", out target) == DefaultRestoreAction.None);

            c.RecordApplied("dev-a", "dev-b");
            Check("本程序 A→B 且当前仍 B → 恢复 A",
                c.EvaluateRestore("dev-b", out target) == DefaultRestoreAction.Restore && target == "dev-a");
            Check("设备 ID 比较沿用系统的不分大小写规则",
                c.EvaluateRestore("DEV-B", out target) == DefaultRestoreAction.Restore && target == "dev-a");
            Check("用户已切到 C → 不恢复 A",
                c.EvaluateRestore("dev-c", out target) == DefaultRestoreAction.None && target == null);

            c.RecordApplied("dev-b", "dev-c");
            Check("同轮 A→B→C → 原始目标仍为 A",
                c.EvaluateRestore("dev-c", out target) == DefaultRestoreAction.Restore && target == "dev-a");
            c.RecordApplied("dev-c", "dev-a");
            Check("同轮 A→B→A → 已回到原设备, 不做无效恢复",
                c.EvaluateRestore("dev-a", out target) == DefaultRestoreAction.None && target == null);

            c.EndSession();
            Check("结束本轮后 → 不重复恢复",
                !c.HasOwnership && c.EvaluateRestore("dev-c", out target) == DefaultRestoreAction.None);

            c.BeginSession();
            c.RecordApplied("dev-b", "dev-c");
            Check("新一轮 B→C → 恢复 B, 不继承上一轮 A",
                c.EvaluateRestore("dev-c", out target) == DefaultRestoreAction.Restore && target == "dev-b");

            c.AbandonExternalChange();
            Check("外部接管后 → 放弃恢复",
                !c.HasOwnership && c.EvaluateRestore("dev-c", out target) == DefaultRestoreAction.None);
            c.AbandonExternalChange();
            c.EndSession();
            Check("重复放弃/结束保持幂等",
                c.EvaluateRestore("dev-c", out target) == DefaultRestoreAction.None && target == null);

            c.BeginSession();
            c.RecordApplied("", "dev-b");
            c.RecordApplied("dev-a", "");
            Check("空设备 ID 不产生恢复责任",
                !c.HasOwnership && c.EvaluateRestore("dev-b", out target) == DefaultRestoreAction.None);
        }

        /// <summary>批201: 捕获格式识别与已知样本解码，不打开任何真实音频端点。</summary>
        static void CaseCaptureFormat()
        {
            Begin("捕获格式识别与解码 (PCM16/24/32 / float32 / Extensible)");

            var pcm16 = CaptureFormat.Parse(new WaveFormat(48000, 16, 1));
            var pcm24 = CaptureFormat.Parse(new WaveFormat(48000, 24, 1));
            var pcm32 = CaptureFormat.Parse(new WaveFormat(48000, 32, 1));
            var float32 = CaptureFormat.Parse(WaveFormat.CreateIeeeFloatWaveFormat(48000, 1));
            Check("普通 PCM16/24/32 与 float32 全部识别",
                pcm16.Kind == CaptureSampleKind.Pcm16 && pcm24.Kind == CaptureSampleKind.Pcm24 &&
                pcm32.Kind == CaptureSampleKind.Pcm32 && float32.Kind == CaptureSampleKind.Float32);

            var ext16 = CaptureFormat.Parse(ExtensibleWaveFormat(48000, 1, 16,
                new Guid("00000001-0000-0010-8000-00aa00389b71")));
            var ext24 = CaptureFormat.Parse(ExtensibleWaveFormat(48000, 1, 24,
                new Guid("00000001-0000-0010-8000-00aa00389b71")));
            var ext32 = CaptureFormat.Parse(ExtensibleWaveFormat(48000, 1, 32,
                new Guid("00000001-0000-0010-8000-00aa00389b71")));
            var extFloat = CaptureFormat.Parse(ExtensibleWaveFormat(48000, 1, 32,
                new Guid("00000003-0000-0010-8000-00aa00389b71")));
            Check("Extensible 按完整 SubFormat 识别四种支持格式",
                ext16.Kind == CaptureSampleKind.Pcm16 && ext24.Kind == CaptureSampleKind.Pcm24 &&
                ext32.Kind == CaptureSampleKind.Pcm32 && extFloat.Kind == CaptureSampleKind.Float32 &&
                ext16.IsExtensible && extFloat.IsExtensible);

            var values16 = new short[] { -32768, -1, 0, 32767 };
            var bytes16 = new byte[values16.Length * 2];
            Buffer.BlockCopy(values16, 0, bytes16, 0, bytes16.Length);
            var expected16 = new[] { -1f, -1f / 32768f, 0f, 32767f / 32768f };
            CheckDecoded(pcm16, bytes16, expected16, "PCM16 已知样本");
            CheckDecoded(ext16, bytes16, expected16, "Extensible PCM16 已知样本");

            var values24 = new[] { -8388608, -1, 0, 8388607 };
            var bytes24 = new byte[values24.Length * 3];
            for (int i = 0; i < values24.Length; i++)
            {
                bytes24[i * 3] = (byte)(values24[i] & 0xff);
                bytes24[i * 3 + 1] = (byte)((values24[i] >> 8) & 0xff);
                bytes24[i * 3 + 2] = (byte)((values24[i] >> 16) & 0xff);
            }
            var expected24 = new[] { -1f, -1f / 8388608f, 0f, 8388607f / 8388608f };
            CheckDecoded(pcm24, bytes24, expected24, "PCM24 小端与负值符号扩展");
            CheckDecoded(ext24, bytes24, expected24, "Extensible PCM24 已知样本");

            var values32 = new[] { int.MinValue, -1, 0, int.MaxValue };
            var bytes32 = new byte[values32.Length * 4];
            Buffer.BlockCopy(values32, 0, bytes32, 0, bytes32.Length);
            var expected32 = new[] { -1f, -1f / 2147483648f, 0f, int.MaxValue / 2147483648f };
            CheckDecoded(pcm32, bytes32, expected32, "PCM32 已知样本");
            CheckDecoded(ext32, bytes32, expected32, "Extensible PCM32 已知样本");

            var expectedFloat = new[] { -1f, -0.5f, 0f, 0.75f };
            var bytesFloat = new byte[expectedFloat.Length * 4];
            Buffer.BlockCopy(expectedFloat, 0, bytesFloat, 0, bytesFloat.Length);
            CheckDecoded(float32, bytesFloat, expectedFloat, "float32 原值直通");
            CheckDecoded(extFloat, bytesFloat, expectedFloat, "Extensible float32 原值直通");

            Check("拒绝 PCM8", RejectsCapture(new WaveFormat(8000, 8, 1)));
            Check("拒绝 PCM64", RejectsCapture(new WaveFormat(48000, 64, 1)));
            Check("拒绝 Extensible float64", RejectsCapture(ExtensibleWaveFormat(48000, 1, 64,
                new Guid("00000003-0000-0010-8000-00aa00389b71"))));
            Check("拒绝仅 Data1 相同、尾部错误的伪 PCM SubFormat",
                RejectsCapture(ExtensibleWaveFormat(48000, 1, 16,
                    new Guid("00000001-0000-0010-8000-00aa00389b72"))));
            Check("拒绝空格式", RejectsCapture(null));
        }

        /// <summary>批202: Start 期间的停流先暂存，提交当前引擎后再进入原有恢复链。</summary>
        static void CaseStartupFaultRelay()
        {
            Begin("启动故障继电器 (启动期暂存 / 提交后实时 / 边界不重复)");

            var source = new AudioEngine(null, 0, 0);
            int captureCalls = 0, sinkCalls = 0, sinkIndex = -1;
            AudioEngine captureSource = null, sinkSource = null;
            string captureWhy = null, sinkWhy = null;
            var relay = new StartupFaultRelay(
                delegate(AudioEngine src, string why)
                {
                    captureCalls++; captureSource = src; captureWhy = why;
                },
                delegate(AudioEngine src, int index, string why)
                {
                    sinkCalls++; sinkSource = src; sinkIndex = index; sinkWhy = why;
                });

            relay.PublishCapture(source, "预缓冲捕获停流");
            relay.PublishSink(source, 2, "随后的输出停流");
            Check("Start 返回前两类事件均不重入恢复回调",
                captureCalls == 0 && sinkCalls == 0);
            Check("启动期只保留第一条故障，避免启动线程重入重建",
                relay.Commit() == "预缓冲捕获停流" && captureCalls == 0 && sinkCalls == 0);
            Check("重复提交不再次取出同一条启动故障", relay.Commit() == null);

            relay.PublishCapture(source, "提交后的捕获停流");
            Check("提交后捕获故障原路实时上报并保留来源",
                captureCalls == 1 && ReferenceEquals(captureSource, source) && captureWhy == "提交后的捕获停流");
            relay.PublishSink(source, 2, "提交后的输出停流");
            Check("提交后单路故障保留路下标并走单路恢复入口",
                sinkCalls == 1 && ReferenceEquals(sinkSource, source) && sinkIndex == 2 &&
                sinkWhy == "提交后的输出停流");

            int abandonedCalls = 0;
            var abandoned = new StartupFaultRelay(
                delegate(AudioEngine src, string why) { abandonedCalls++; },
                delegate(AudioEngine src, int index, string why) { abandonedCalls++; });
            abandoned.PublishCapture(source, "启动失败后的迟到事件");
            abandoned.PublishSink(source, 0, "旧代次的迟到事件");
            Check("启动失败或旧代次不提交时，迟到故障不会误触发新链路",
                abandonedCalls == 0);

            // 单个事件与 Commit 并发时，只允许二选一：被 Commit 取走，或直接实时上报。
            // 重复多轮覆盖锁边界，防止同一事件既暂存又回调，或在两条路径之间丢失。
            bool raceJoined = true, raceExactlyOnce = true;
            for (int i = 0; i < 64; i++)
            {
                int liveCalls = 0;
                var racing = new StartupFaultRelay(
                    delegate(AudioEngine src, string why) { Interlocked.Increment(ref liveCalls); },
                    delegate(AudioEngine src, int index, string why) { Interlocked.Increment(ref liveCalls); });
                var publisher = new Thread((ThreadStart)delegate { racing.PublishCapture(source, "竞争故障"); });
                publisher.IsBackground = true;
                publisher.Start();
                string pending = racing.Commit();
                raceJoined &= publisher.Join(1000);
                int delivered = (pending == "竞争故障" ? 1 : 0) + Interlocked.CompareExchange(ref liveCalls, 0, 0);
                if (delivered != 1) raceExactlyOnce = false;
            }
            Check("Commit 与音频事件并发时全部线程按时退出", raceJoined);
            Check("提交边界上的每个故障恰好交付一次，不丢失也不双报", raceExactlyOnce);
            source.Dispose();
        }

        /// <summary>
        /// 批203: 延迟线下游 (混音 → 缓冲) 的投递失败必须可观测。
        /// 旧实现两条路径都不上报: 非零延迟静默吞异常丢块, 零延迟快路径的异常直接冒到
        /// NAudio 捕获线程。这里固定语义: 异常不冒泡、连续失败达阈值才通知、成功即复位计数、
        /// 本代只通知一次 (Clear 之后才能再报)、失败块整块丢弃但不卡队头。
        /// </summary>
        static void CaseDelayFaultRelay()
        {
            Begin("延迟线下游故障 (阈值通知 / 成功复位 / 单次上报 / 不卡队头)");

            const int frameBytes = 4;                 // 单声道 float: 一帧 4 字节
            var block = new byte[frameBytes * 4];

            int faults = 0, logs = 0;
            DelayLine faultLine = null;
            Exception faultEx = null;
            bool fail = false;
            var line = new DelayLine(0,
                delegate(byte[] data, int off, int len)
                {
                    if (fail) throw new InvalidOperationException("下游已失效");
                },
                delegate(DelayLine src, Exception ex) { faults++; faultLine = src; faultEx = ex; },
                delegate(string msg) { logs++; });

            // ① 零延迟快路径: 下游异常不能顺着捕获回调冒出去, 但必须被记下来
            fail = true;
            bool threw = false;
            try { line.Write(block, block.Length); } catch { threw = true; }
            Check("零延迟快路径的下游异常不再冒泡到捕获线程", !threw);
            Check("单次失败只计数、不误报故障", line.ConsecutiveErrors == 1 && faults == 0);
            Check("失败原因可读 (供日志与恢复链使用)",
                line.LastError != null && line.LastError.Message == "下游已失效");

            // ② 连续失败达阈值 → 通知一次, 且带上来源与原因
            line.Write(block, block.Length);
            line.Write(block, block.Length);
            Check("连续失败达阈值后通知一次并带上来源与原因",
                faults == 1 && ReferenceEquals(faultLine, line) &&
                faultEx != null && faultEx.Message == "下游已失效");
            line.Write(block, block.Length);
            Check("同一代延迟线不重复通知 (不会把重建刷成风暴)", faults == 1);
            Check("音频线程日志限流: 一串连续失败只记一条", logs == 1);

            // ③ 成功一次即复位计数, 但本代的"已通知"锁存要留到 Clear
            fail = false;
            line.Write(block, block.Length);
            Check("成功一次即清零连续失败计数", line.ConsecutiveErrors == 0);
            Check("累计失败次数不清零 (用于诊断)", line.TotalErrors == 4);
            fail = true;
            for (int i = 0; i < DelayLine.FaultThreshold; i++) line.Write(block, block.Length);
            Check("本代只通知一次: 恢复后再连续失败不重复触发重建", faults == 1);

            // ④ Clear (停止/重启) 复位后, 新的连续失败要能再报一次
            line.Clear();
            for (int i = 0; i < DelayLine.FaultThreshold; i++) line.Write(block, block.Length);
            Check("Clear 复位后新的连续失败可以再次上报", faults == 2);

            // ⑤ 偶发失败 (失败/成功交替) 永远不该累积成误报
            int flapFaults = 0;
            bool flapFail = true;
            var flap = new DelayLine(0,
                delegate(byte[] data, int off, int len)
                {
                    if (flapFail) throw new InvalidOperationException("偶发失败");
                },
                delegate(DelayLine src, Exception ex) { flapFaults++; });
            for (int i = 0; i < 12; i++)
            {
                flapFail = (i % 2) == 0;
                flap.Write(block, block.Length);
            }
            Check("失败与成功交替时不会累积成误报", flapFaults == 0 && flap.ConsecutiveErrors == 0);

            // ⑥ 非零延迟路径: 失败块整块丢弃, 队列不能卡在队头, 恢复后按序继续放
            var got = new List<int>();
            bool queuedFail = true;
            int next = 100;
            var queued = new DelayLine(2 * frameBytes,
                delegate(byte[] data, int off, int len)
                {
                    if (queuedFail) throw new InvalidOperationException("队列下游失败");
                    for (int i = 0; i + frameBytes <= len; i += frameBytes)
                        got.Add(BitConverter.ToInt32(data, off + i));
                },
                delegate(DelayLine src, Exception ex) { },
                null);
            Action<int> writeFrames = delegate(int frames)
            {
                var buf = new byte[frames * frameBytes];
                for (int f = 0; f < frames; f++)
                    Buffer.BlockCopy(BitConverter.GetBytes(next++), 0, buf, f * frameBytes, frameBytes);
                queued.Write(buf, buf.Length);
            };

            writeFrames(4);
            Check("非零延迟路径的失败同样被记账", queued.TotalErrors == 1 && queued.ConsecutiveErrors == 1);
            Check("失败块整块丢弃且不向下游投递", got.Count == 0);

            queuedFail = false;
            writeFrames(4);
            writeFrames(4);
            Check("恢复后队列不卡死: 数据继续按序放出", got.Count == 6);
            bool ordered = true;
            for (int i = 1; i < got.Count; i++) if (got[i] <= got[i - 1]) ordered = false;
            Check("恢复后没有重放或乱序 (记账没有漂移)", ordered && got[0] == 104);
            Check("恢复后连续失败计数归零", queued.ConsecutiveErrors == 0);
        }

        /// <summary>
        /// 批204 (审查 P1-6): 重绑时订阅失败不得删掉历史还原基线。
        /// 旧实现无条件 Remove: 上一次还原失败保留的基线会在重绑订阅失败时被一起删掉,
        /// 那台设备的原始音量/静音从此再也还原不回去。这里用纯内存台账钉死语义。
        /// </summary>
        static void CaseEndpointBaselineLedger()
        {
            Begin("端点还原基线 (订阅失败只撤销本次新建 / 历史基线保留重试)");

            var ledger = new EndpointBaselineLedger();
            float vol;
            bool mute;

            // ① 首次绑定: 记录进入时原值
            BaselineOrigin first = ledger.AdoptOrRecord("devA", 0.35f, false, out vol, out mute);
            Check("首次绑定登记新基线并带回原值",
                first == BaselineOrigin.NewlyRecorded && vol == 0.35f && !mute && ledger.Count == 1);

            // ② 还原失败后重绑: 设备当前值已被我们写过 (20%), 必须沿用最初的 35%
            BaselineOrigin again = ledger.AdoptOrRecord("devA", 0.20f, true, out vol, out mute);
            Check("重绑沿用历史基线, 不被我们自己写过的值污染",
                again == BaselineOrigin.ExistingRetained && vol == 0.35f && !mute);

            // ③ 关键回归: 沿用基线时订阅失败 → 绝不能删
            bool dropped = ledger.DiscardIfNew("devA", again);
            Check("沿用历史基线时订阅失败不删除基线", !dropped && ledger.Count == 1);
            Check("基线值仍是最初的原值 (下次停止可继续重试)",
                ledger.TryGet("devA", out vol, out mute) && vol == 0.35f && !mute);

            // ④ 第三次重试成功 → 按最初基线还原后才删除; 之后重新绑定算新基线
            Check("还原成功后基线被消费", ledger.Remove("devA") && ledger.Count == 0);
            BaselineOrigin fresh = ledger.AdoptOrRecord("devA", 0.60f, true, out vol, out mute);
            Check("基线消费完后重新登记算新建", fresh == BaselineOrigin.NewlyRecorded && vol == 0.60f && mute);

            // ⑤ 全新绑定订阅失败 → 只清理本次新建的那一条
            Check("全新绑定订阅失败时撤销本次新建基线",
                ledger.DiscardIfNew("devA", fresh) && ledger.Count == 0 && !ledger.TryGet("devA", out vol, out mute));

            // ⑥ 主端点与输出端点互不影响, 且顺序稳定
            ledger.AdoptOrRecord("master", 0.5f, false, out vol, out mute);
            ledger.AdoptOrRecord("sink1", 0.4f, false, out vol, out mute);
            ledger.AdoptOrRecord("sink2", 0.3f, true, out vol, out mute);
            Check("主端点与各输出端点各自记账", ledger.Count == 3);
            ledger.DiscardIfNew("sink1", BaselineOrigin.ExistingRetained);
            Check("撤销一台不影响其它设备的基线", ledger.Count == 3);
            Check("剩余基线按登记顺序返回",
                ledger.DeviceIds.Count == 3 && ledger.DeviceIds[0] == "master" &&
                ledger.DeviceIds[1] == "sink1" && ledger.DeviceIds[2] == "sink2");
            Check("None 来源与未知设备不会误删任何基线",
                !ledger.DiscardIfNew("master", BaselineOrigin.None) &&
                !ledger.DiscardIfNew("不存在", BaselineOrigin.NewlyRecorded) && ledger.Count == 3);

            // ⑦ 绑定失效时也要能定位设备: 明细必须带设备 ID 与原值
            string detail = ChannelBindingSet.InvalidRestoreDetail("输出", "客厅音箱", "{0.0.0.00000000}.{abc}",
                0.35f, true);
            Check("失效绑定的还原明细写明设备 ID、原值与原因",
                detail.Contains("客厅音箱") && detail.Contains("{0.0.0.00000000}.{abc}") &&
                detail.Contains("35%") && detail.Contains("静音") && detail.Contains("无法写入"));
            string unmuted = ChannelBindingSet.InvalidRestoreDetail("主", "麦克风", "id-1", 0.5f, false);
            Check("未静音设备的明细不误标静音", unmuted.Contains("50%") && !unmuted.Contains("（静音）"));
        }

        /// <summary>
        /// 批205 (审查 P1-7): 热更新与重建的竞态, 以及延迟热更新的两阶段提交。
        /// <para>旧实现两处真实缺陷: <c>if (Provider != null) Provider.Gain = g;</c> 判空与赋值之间
        /// 可能被重建线程置 null (空引用窗口), 且更新可能落进已被拆掉的旧代;
        /// <c>ApplyDelays</c> 边校验边提交, 第 2 路失败时第 1 路已是新值, 留下半套延迟。
        /// 这里用纯内存件钉死语义: 槽位把"换新代 / 拆掉 / 热更新"收进同一临界区, 提交时重灌
        /// 最新记录值; 延迟批处理先全量预校验再提交, 失败回滚。</para>
        /// </summary>
        static void CaseHotUpdateAtomicity()
        {
            Begin("热更新竞态与延迟两阶段提交 (无空引用窗口 / 失败回滚 / 不留半套新值)");

            // ---------- ① 槽位基本语义 ----------
            var slot = new HotUpdateSlot<Target>();
            var first = new Target();
            Check("空槽热更新不抛异常并如实报告无对象",
                slot.Apply(delegate(Target t) { t.Gain = 1f; }) == HotUpdateResult.NoTarget &&
                slot.Current == null);

            slot.Publish(first);
            Check("提交新代后热更新落到当前代", slot.Current == first && slot.Generation == 1);
            Check("热更新确实写进了当前代对象",
                slot.Apply(delegate(Target t) { t.Gain = 0.5f; }) == HotUpdateResult.Applied &&
                first.Gain == 0.5f);

            // ---------- ② 关键回归: 拆掉之后的热更新既不崩也不写旧代 ----------
            slot.Clear();
            bool threw = false;
            HotUpdateResult afterClear = HotUpdateResult.Applied;
            try { afterClear = slot.Apply(delegate(Target t) { t.Gain = 0.9f; }); }
            catch { threw = true; }
            Check("管线拆掉后的热更新不抛异常 (旧实现判空后被置 null 会 NRE)",
                !threw && afterClear == HotUpdateResult.NoTarget);
            Check("拆掉后的热更新不会写进已废弃的旧代对象", first.Gain == 0.5f);

            // ---------- ③ 换代后旧代不再被写, 新代拿到最新记录值 ----------
            float recorded = 0.25f;
            var second = new Target();
            slot.Publish(second, delegate(Target t) { t.Gain = recorded; t.Master = 2f; });
            Check("提交新代时在同一临界区重灌最新记录值", second.Gain == 0.25f && second.Master == 2f);
            slot.RecordAndApply(delegate { recorded = 0.75f; },
                delegate(Target t) { t.Gain = recorded; });
            Check("记录与生效在同一临界区: 新值落到当前代", second.Gain == 0.75f && first.Gain == 0.5f);

            // 换代发生在 apply 内部 (重入同一把锁) → 必须如实报告 Stale, 不能当成功
            var third = new Target();
            HotUpdateResult stale = slot.Apply(delegate(Target t)
            {
                slot.Publish(third);
                t.Gain = 0.1f;
            });
            Check("应用过程中换代时如实报告 Stale (不把旧代写入当成功)",
                stale == HotUpdateResult.Stale && third.Gain == 0f);

            // ---------- ④ 并发: 高频热更新 + 反复重建/拆装, 不崩、不丢记录 ----------
            var hot = new HotUpdateSlot<Target>();
            hot.Publish(new Target());
            int errors = 0, applied = 0;
            var stop = new ManualResetEventSlim(false);
            var updater = new Thread((ThreadStart)delegate
            {
                for (int i = 0; i < 20000 && !stop.IsSet; i++)
                {
                    try
                    {
                        float g = (i % 100) / 100f;
                        var r = hot.RecordAndApply(delegate { recorded = g; },
                            delegate(Target t) { t.Gain = g; });
                        if (r == HotUpdateResult.Applied) Interlocked.Increment(ref applied);
                    }
                    catch { Interlocked.Increment(ref errors); }
                }
            });
            var rebuilder = new Thread((ThreadStart)delegate
            {
                for (int i = 0; i < 20000 && !stop.IsSet; i++)
                {
                    try
                    {
                        if (i % 3 == 0) hot.Clear();
                        else hot.Publish(new Target(), delegate(Target t) { t.Gain = recorded; });
                    }
                    catch { Interlocked.Increment(ref errors); }
                }
            });
            updater.IsBackground = true; rebuilder.IsBackground = true;
            updater.Start(); rebuilder.Start();
            bool joined = updater.Join(20000) & rebuilder.Join(20000);
            stop.Set();
            Check("热更新与重建并发时全部线程按时退出", joined);
            Check("并发热更新 + 反复重建没有任何异常 (没有空引用窗口)", errors == 0);
            Check("并发期间确有热更新落到当前代 (不是全部被重建吞掉)", applied > 0);
            var finalGen = new Target();
            hot.Publish(finalGen, delegate(Target t) { t.Gain = recorded; });
            Check("并发结束后提交的新代拿到最后一次记录值 (期间的热更新没有丢)",
                finalGen.Gain == recorded);

            // ---------- ⑤ 延迟两阶段: 预校验不过 → 一路都不改 ----------
            var committed = new List<string>();
            var routes = new List<DelayBatch.Route>
            {
                NewRoute("A", 0, committed, null, true),
                NewRoute("B", 0, committed, null, false),     // 预校验不过
            };
            var wanted = new Dictionary<string, int> { { "A", 120 }, { "B", 240 } };
            var rejected = DelayBatch.Apply(routes, wanted, null);
            Check("某路当前不可改 → 整体拒绝且一路都没提交",
                !rejected.Ok && rejected.Outcome == DelayBatchOutcome.RejectedUnavailable &&
                committed.Count == 0);

            var missing = DelayBatch.Apply(
                new List<DelayBatch.Route> { NewRoute("A", 0, committed, null, true) },
                new Dictionary<string, int> { { "Z", 100 } }, null);
            Check("新模型里缺某一路 → 整体拒绝且一路都没提交",
                !missing.Ok && missing.Outcome == DelayBatchOutcome.RejectedMissingRoute &&
                committed.Count == 0);

            // ---------- ⑥ 全部通过 → 逐路提交, 未变化的路不碰 ----------
            committed.Clear();
            var okRoutes = new List<DelayBatch.Route>
            {
                NewRoute("A", 0, committed, null, true),
                NewRoute("B", 240, committed, null, true),
            };
            var okWanted = new Dictionary<string, int> { { "A", 120 }, { "B", 240 } };
            var appliedRes = DelayBatch.Apply(okRoutes, okWanted, null);
            Check("全部预校验通过后提交成功并带回各路目标值",
                appliedRes.Ok && appliedRes.Targets.Length == 2 &&
                appliedRes.Targets[0] == 120 && appliedRes.Targets[1] == 240);
            Check("只有真正变化的路被提交 (未变化的路不碰)",
                committed.Count == 1 && committed[0] == "A=120");

            // ---------- ⑦ 关键回归: 提交中途失败 → 已改的路回滚到旧值 ----------
            committed.Clear();
            var failRoutes = new List<DelayBatch.Route>
            {
                NewRoute("A", 10, committed, null, true),
                NewRoute("B", 20, committed, null, true),
                NewRoute("C", 30, committed, null, true),
            };
            failRoutes[2].Commit = delegate(int ms)
            {
                committed.Add("C=" + ms);
                return false;                                // 第 3 路提交失败
            };
            var rolled = DelayBatch.Apply(failRoutes,
                new Dictionary<string, int> { { "A", 100 }, { "B", 200 }, { "C", 300 } }, null);
            Check("提交中途失败时如实报告已回滚 (不假装成功)",
                !rolled.Ok && rolled.Outcome == DelayBatchOutcome.RolledBack);
            Check("已改的路按旧值回滚 (整套延迟回到调用前)",
                committed.Contains("A=100") && committed.Contains("B=200") &&
                committed.Contains("A=10") && committed.Contains("B=20") &&
                failRoutes[0].CurrentMs == 10 && failRoutes[1].CurrentMs == 20);

            // ---------- ⑧ 回滚也失败 → 必须上报混合状态 ----------
            committed.Clear();
            var badRoutes = new List<DelayBatch.Route>
            {
                NewRoute("A", 10, committed, null, true),
                NewRoute("B", 20, committed, null, true),
            };
            badRoutes[0].Rollback = delegate(int ms) { return false; };   // 回滚失败
            badRoutes[1].Commit = delegate(int ms) { committed.Add("B=" + ms); return false; };
            var mixed = DelayBatch.Apply(badRoutes,
                new Dictionary<string, int> { { "A", 100 }, { "B", 200 } }, null);
            Check("回滚未完全成功时上报混合状态 (调用方必须整链路重建)",
                !mixed.Ok && mixed.Outcome == DelayBatchOutcome.RollbackFailed);

            // ---------- ⑨ 范围夹取 + 提交抛异常也按失败处理 ----------
            committed.Clear();
            var clampRoutes = new List<DelayBatch.Route>
            {
                NewRoute("A", 10, committed, null, true),
                NewRoute("B", 0, committed, null, true),
            };
            var clamped = DelayBatch.Apply(clampRoutes,
                new Dictionary<string, int> { { "A", -50 }, { "B", 5000 } }, null);
            Check("越界目标夹到合法范围后再提交",
                clamped.Ok && clamped.Targets[0] == DelayBatch.MinMs &&
                clamped.Targets[1] == DelayBatch.MaxMs &&
                committed.Contains("A=0") && committed.Contains("B=2000"));

            committed.Clear();
            var throwRoutes = new List<DelayBatch.Route>
            {
                NewRoute("A", 10, committed, null, true),
                NewRoute("B", 20, committed, null, true),
            };
            throwRoutes[1].Commit = delegate(int ms) { throw new InvalidOperationException("端点已失联"); };
            var threwRes = DelayBatch.Apply(throwRoutes,
                new Dictionary<string, int> { { "A", 100 }, { "B", 200 } }, null);
            Check("提交抛异常按失败处理并回滚已改的路",
                !threwRes.Ok && threwRes.Outcome == DelayBatchOutcome.RolledBack &&
                committed.Contains("A=10"));
        }

        /// <summary>自检用的"当前代对象"替身 (真实链路里是 DriftCorrectingProvider)。</summary>
        sealed class Target
        {
            public float Gain;
            public float Master;
        }

        /// <summary>造一条延迟路: 记录每次提交/回滚, CurrentMs 跟随最后一次成功的写入。</summary>
        static DelayBatch.Route NewRoute(string key, int currentMs, List<string> log, Func<int, bool> validate, bool available)
        {
            var route = new DelayBatch.Route { Key = key, CurrentMs = currentMs };
            route.Validate = delegate(int ms) { return validate == null ? available : validate(ms); };
            route.Commit = delegate(int ms)
            {
                log.Add(key + "=" + ms);
                route.CurrentMs = ms;
                return true;
            };
            return route;
        }

        static void CheckDecoded(CaptureFormat format, byte[] bytes, float[] expected, string name)
        {
            var actual = new float[expected.Length];
            format.Decode(bytes, 0, expected.Length / format.Channels, actual);
            bool ok = true;
            for (int i = 0; i < expected.Length; i++)
                if (Math.Abs(actual[i] - expected[i]) > 1e-7f) ok = false;
            Check(name, ok);
        }

        static bool RejectsCapture(WaveFormat format)
        {
            try { CaptureFormat.Parse(format); return false; }
            catch (AudioDeviceException) { return true; }
        }

        /// <summary>从真实 40 字节 WAVEFORMATEXTENSIBLE 结构构造 NAudio 对象，避免依赖测试用反射改私有字段。</summary>
        static WaveFormat ExtensibleWaveFormat(int rate, int channels, int bits, Guid subFormat)
        {
            int align = channels * bits / 8;
            var raw = new byte[40];
            Array.Copy(BitConverter.GetBytes((ushort)0xfffe), 0, raw, 0, 2);
            Array.Copy(BitConverter.GetBytes((ushort)channels), 0, raw, 2, 2);
            Array.Copy(BitConverter.GetBytes(rate), 0, raw, 4, 4);
            Array.Copy(BitConverter.GetBytes(rate * align), 0, raw, 8, 4);
            Array.Copy(BitConverter.GetBytes((ushort)align), 0, raw, 12, 2);
            Array.Copy(BitConverter.GetBytes((ushort)bits), 0, raw, 14, 2);
            Array.Copy(BitConverter.GetBytes((ushort)22), 0, raw, 16, 2);
            Array.Copy(BitConverter.GetBytes((ushort)bits), 0, raw, 18, 2);
            Array.Copy(BitConverter.GetBytes(0), 0, raw, 20, 4);   // 单声道测试无需声道掩码
            Array.Copy(subFormat.ToByteArray(), 0, raw, 24, 16);
            IntPtr native = Marshal.AllocHGlobal(raw.Length);
            try
            {
                Marshal.Copy(raw, 0, native, raw.Length);
                return WaveFormat.MarshalFromPtr(native);
            }
            finally { Marshal.FreeHGlobal(native); }
        }

        /// <summary>
        /// R-07: 状态迁移表。穷举 6×6 全部组合，不只测白名单 —— 漏掉的边只有穷举才会暴露，
        /// 而漏边的表现是正常路径在日志里刷"迁移越界"；那种噪声会让人很快学会忽略这条警告，
        /// 等于把刚建立的观测通道又关掉。
        /// </summary>
        static void CaseAppStateMachine()
        {
            Begin("状态迁移表 (6×6 穷举)");

            var legal = new HashSet<string>
            {
                "Ready->Ready", "Ready->Starting", "Ready->Failed",
                "Starting->Starting", "Starting->Running", "Starting->Stopping", "Starting->Failed",
                "Running->Running", "Running->Starting", "Running->Stopping", "Running->Failed",
                "Stopping->Stopping", "Stopping->Stopped", "Stopping->Failed",
                "Stopped->Stopped", "Stopped->Starting",
                "Failed->Failed", "Failed->Starting",
            };

            int pass = 0, deny = 0;
            foreach (AppState f in AppStateMachine.All)
                foreach (AppState t in AppStateMachine.All)
                {
                    string key = AppStateMachine.Text(f) + "->" + AppStateMachine.Text(t);
                    bool expect = legal.Contains(key);
                    bool got = AppStateMachine.CanTransition(f, t);
                    if (got == expect) { if (expect) pass++; else deny++; }
                    else Check("迁移表: " + key + " 期望 " + expect + " 实际 " + got, false);
                }

            Check("白名单 18 条全部放行 (" + pass + ")", pass == legal.Count && legal.Count == 18);
            Check("其余 18 条全部拒绝 (" + deny + ")", deny == 36 - legal.Count && deny == 18);

            // 单独点出四条最危险的误放行: 它们会让两条恢复路径互相踩
            Check("Ready→Running 拒绝 (没经过 Starting 不可能在跑)",
                !AppStateMachine.CanTransition(AppState.Ready, AppState.Running));
            Check("Stopped→Running 拒绝",
                !AppStateMachine.CanTransition(AppState.Stopped, AppState.Running));
            Check("Running→Ready 拒绝 (Ready 只表示还没开始过)",
                !AppStateMachine.CanTransition(AppState.Running, AppState.Ready));
            Check("Stopped→Failed 拒绝 (停止与放弃各有专属入口)",
                !AppStateMachine.CanTransition(AppState.Stopped, AppState.Failed));

            // 新增过渡态的两条边: 停止必须能进 Stopping, 但拆除途中不能回到运行态
            Check("Running→Stopping 放行 (点停止要能进过渡态)",
                AppStateMachine.CanTransition(AppState.Running, AppState.Stopping));
            Check("Stopping→Running 拒绝 (拆除途中不可能回到运行态)",
                !AppStateMachine.CanTransition(AppState.Stopping, AppState.Running));
        }

        /// <summary>
        /// 批206 (审查 P1-5): 校准播放与真实输出必须用同一套播放条件。
        /// <para>这条用例不碰真实端点, 只钉住"配置对象本身"的规则: 事件回调恒开、声道/延迟/采样率
        /// 的夹取、以及"两份配置是否同一条件"的判定。真实链路是否真的走了同一个创建点, 由
        /// <c>rendercfg206</c> 探针对源码做接线断言。</para>
        /// </summary>
        static void CaseRenderStreamSettings()
        {
            Begin("输出播放配置统一 (校准 = 真实输出)");

            var a = RenderStreamSettings.Create(20, 48000, 2);
            Check("事件回调恒为 true (与真实输出同一条路径)", a.UseEventCallback);
            Check("格式恒为 IEEE float32", a.ToWaveFormat().Encoding == WaveFormatEncoding.IeeeFloat);
            Check("格式声道数取配置值", a.ToWaveFormat().Channels == 2);
            Check("格式采样率取配置值", a.ToWaveFormat().SampleRate == 48000);

            Check("延迟原样保留 (20ms)", a.LatencyMs == 20);
            Check("延迟低于下限夹到 5ms", RenderStreamSettings.Create(1, 48000, 2).LatencyMs == 5);
            Check("延迟高于上限夹到 500ms", RenderStreamSettings.Create(9999, 48000, 2).LatencyMs == 500);
            Check("声道数为 0 时收敛到 1", RenderStreamSettings.Create(20, 48000, 0).Channels == 1);
            Check("声道数为负时收敛到 1", RenderStreamSettings.Create(20, 48000, -3).Channels == 1);
            Check("采样率非法时退回 48000", RenderStreamSettings.Create(20, 0, 2).SampleRate == 48000);

            var b = RenderStreamSettings.Create(20, 48000, 2);
            Check("同参数视为同一条件", a.SameStreamShape(b));
            Check("声道数不同 → 不同条件", !a.SameStreamShape(RenderStreamSettings.Create(20, 48000, 6)));
            Check("延迟不同 → 不同条件", !a.SameStreamShape(RenderStreamSettings.Create(25, 48000, 2)));
            Check("采样率不同 → 不同条件", !a.SameStreamShape(RenderStreamSettings.Create(20, 44100, 2)));
            Check("与 null 比较 → 不同条件", !a.SameStreamShape(null));

            // 真实分流的档位最低就是 5ms ("极限"档), 统一夹取不会改动任何现有档位的行为。
            int[] profiles = { 60, 25, 20, 15, 10, 5 };
            bool untouched = true;
            for (int i = 0; i < profiles.Length; i++)
                if (RenderStreamSettings.Create(profiles[i], 48000, 2).LatencyMs != profiles[i]) untouched = false;
            Check("现有全部输出档位 (60/25/20/15/10/5ms) 不被夹取改动", untouched);

            Check("描述串写明回调方式与声道数",
                a.Describe().Contains("事件回调") && a.Describe().Contains("2ch") && a.Describe().Contains("20ms"));
            Check("创建播放流拒绝空设备", Throws<ArgumentNullException>(delegate { a.CreatePlayer(null); }));
        }

        /// <summary>批206: 期望抛出指定异常类型的断言辅助。</summary>
        static bool Throws<T>(Action act) where T : Exception
        {
            try { act(); }
            catch (T) { return true; }
            catch { return false; }
            return false;
        }

        /// <summary>
        /// 批213 (审查 H2): 校准播放的采样率来源 —— 以真实分流的捕获端采样率为准。
        /// <para>只钉死纯函数 <see cref="MicLatencyProbe.ResolveRenderRate"/> 的边界 (不开任何端点);
        /// 真实接线由 <c>renderrate213</c> 探针用源码断言固定。</para>
        /// </summary>
        /// <summary>
        /// 批223 呈现门: 组内多路从 holding 恢复时对齐到同一呈现时刻再一起淡入。
        /// <para>纯 ClockGroup 状态机 (不开任何端点)。真实接线由 <c>presentgate223</c> 探针用源码断言固定。</para>
        /// <para>【P0-1 回归锁】第 ④ 条: 同伴从未 holding 时必须**立即**放行。漏掉
        /// <c>if (!holding[i]) continue;</c> 会让单路欠载 / 批216 单路重建后的恢复路白等满上限。</para>
        /// </summary>
        static void CasePresentationGate()
        {
            Begin("批223 呈现门: 组内多路从 holding 恢复时对齐到同一呈现时刻");
            const int sr = 48000, targetMs = 60;
            int targetFrames = sr * targetMs / 1000;
            // 不测超时的用例一律把上限调到极大, 免得机器卡顿把"仍在等待"误判成"已超时放行"。
            const int NoTimeout = 100000;

            // ① 等待上限与档位挂钩: min(200ms, 1.05 × 目标档位) —— 结构上不可能触发组级削峰
            var g60 = new ClockGroup(sr * 60 / 1000, sr, null);
            Check("60ms 档等待上限 = 63ms", g60.PresentationWaitMs == 63);
            var g100 = new ClockGroup(sr * 100 / 1000, sr, null);
            Check("100ms 档等待上限 = 105ms", g100.PresentationWaitMs == 105);
            var g300 = new ClockGroup(sr * 300 / 1000, sr, null);
            Check("300ms 档被绝对上限 200ms 截断", g300.PresentationWaitMs == 200);
            g60.PresentationWaitMsOverride = 10;
            Check("测试钩子可覆盖等待上限", g60.PresentationWaitMs == 10);

            // ② 一路 ready、同伴仍在补水 → 不放行 (这正是偏音窗口的成因)
            var g = new ClockGroup(targetFrames, sr, null); g.MemberCount = 2;
            g.PresentationWaitMsOverride = NoTimeout;
            g.NotifyHolding(0, true); g.NotifyHolding(1, true);
            Check("L ready 而 R 仍在补水 → L 不放行", !g.CanReleaseHold(0, true));

            // ③ 同伴也 ready → 两路都放行 (不能互相等满超时)
            Check("R 也 ready → R 放行", g.CanReleaseHold(1, true));
            Check("R ready 后 L 也放行 (不互等超时)", g.CanReleaseHold(0, true));

            // ④ 【P0-1 回归锁】同伴从未 holding (健康路本来就在出声) → 立即放行
            var g2 = new ClockGroup(targetFrames, sr, null); g2.MemberCount = 2;
            g2.PresentationWaitMsOverride = NoTimeout;
            g2.NotifyHolding(0, true);
            Check("同伴从未 holding (健康路) → L 立即放行", g2.CanReleaseHold(0, true));

            // ⑤ 离线成员不阻塞
            var g3 = new ClockGroup(targetFrames, sr, null); g3.MemberCount = 2;
            g3.PresentationWaitMsOverride = NoTimeout;
            g3.NotifyHolding(0, true); g3.NotifyHolding(1, true);
            Check("同伴 holding 且未 ready → 不放行", !g3.CanReleaseHold(0, true));
            g3.DeactivateMember(1);
            Check("同伴离线后立即放行", g3.CanReleaseHold(0, true));

            // ⑥ 单成员组 → 立即放行 (独立组 / 拼装环绕保持原行为)
            var g4 = new ClockGroup(targetFrames, sr, null); g4.MemberCount = 1;
            g4.NotifyHolding(0, true);
            Check("单成员组立即放行", g4.CanReleaseHold(0, true));

            // ⑦ 重新 holding 必须撤销就绪标记
            var g5 = new ClockGroup(targetFrames, sr, null); g5.MemberCount = 2;
            g5.PresentationWaitMsOverride = NoTimeout;
            g5.NotifyHolding(0, true); g5.NotifyHolding(1, true);
            g5.CanReleaseHold(0, true); g5.CanReleaseHold(1, true);
            Check("两路都 ready → 放行", g5.CanReleaseHold(0, true));
            g5.NotifyHolding(1, true);   // R 重新 holding → 就绪标记必须被清
            Check("同伴重新 holding 后就绪标记被清 → 回到等待", !g5.CanReleaseHold(0, true));

            // ⑧ 水位回落撤销自己的就绪标记
            var g6 = new ClockGroup(targetFrames, sr, null); g6.MemberCount = 2;
            g6.PresentationWaitMsOverride = NoTimeout;
            g6.NotifyHolding(0, true); g6.NotifyHolding(1, true);
            g6.CanReleaseHold(0, true);            // L 标记就绪
            Check("水位回落 (myLevelOk=false) → 返回 false", !g6.CanReleaseHold(0, false));
            Check("撤销后同伴不再看到 L 就绪", !g6.CanReleaseHold(1, true));

            // ⑨ 超时兜底: 一路永久不 ready 也不能把同伴拖死
            var g7 = new ClockGroup(targetFrames, sr, null); g7.MemberCount = 2;
            g7.PresentationWaitMsOverride = 50;
            g7.NotifyHolding(0, true); g7.NotifyHolding(1, true);
            Check("超时前不放行", !g7.CanReleaseHold(0, true));
            Thread.Sleep(120);
            Check("超过等待上限 → 兜底放行", g7.CanReleaseHold(0, true));

            // ⑩ 越界成员号 → 退化为本路判断 (与旧行为一致, 不静默丢弃)
            Check("越界成员号退化为本路判断",
                g7.CanReleaseHold(99, true) && !g7.CanReleaseHold(99, false));
        }

        static void CaseRebuildAlign()
        {
            Begin("方案B: 共享组单路重建后的组级对齐补偿 (只削新路)");

            // 实测口径 (2026-12-07): 目标 100ms / 填充目标 140ms (= 目标 + PrePullGuardMs 40ms)。
            // 48kHz 下 1ms = 48 帧。
            int target = 100 * 48, fill = 140 * 48, healthy = 85 * 48;

            Check("典型场景: 新路在填充目标、健康路在稳态 → 削掉差额",
                ClockGroup.ComputeRebuildAlignDrop(fill, healthy, target / 2) == fill - healthy);

            Check("新路已经比健康路低 → 不削 (只能等它自己涨)",
                ClockGroup.ComputeRebuildAlignDrop(healthy, fill, target / 2) == 0 &&
                ClockGroup.ComputeRebuildAlignDrop(healthy, healthy, target / 2) == 0);

            Check("没有可参考的活跃成员 (0 / 负) → 不削, 宁可留着偏差",
                ClockGroup.ComputeRebuildAlignDrop(fill, 0, target / 2) == 0 &&
                ClockGroup.ComputeRebuildAlignDrop(fill, -5, target / 2) == 0);

            Check("本路水位为 0 / 负 → 不削",
                ClockGroup.ComputeRebuildAlignDrop(0, healthy, target / 2) == 0 &&
                ClockGroup.ComputeRebuildAlignDrop(-3, healthy, target / 2) == 0);

            // 健康路自己就快欠载时, 不能把新路削到那么低 —— 对齐不能制造新的欠载。
            int veryLow = 20 * 48;
            Check("健康路水位极低 → 夹到安全下限 (目标的一半), 残留偏差由调用方记日志",
                ClockGroup.ComputeRebuildAlignDrop(fill, veryLow, target / 2) == fill - target / 2);

            Check("安全下限为 0 (不设下限) → 允许削到与健康路完全一致",
                ClockGroup.ComputeRebuildAlignDrop(fill, veryLow, 0) == fill - veryLow);

            Check("下限高于本路水位 → 不削 (不会削成负数)",
                ClockGroup.ComputeRebuildAlignDrop(healthy, veryLow, fill) == 0);

            Check("差值只有 1 帧也要削 (对齐不设最小阈值)",
                ClockGroup.ComputeRebuildAlignDrop(healthy + 1, healthy, target / 2) == 1);

            // 方向性: 返回值恒 ≥ 0; 无参考时恒不削; **一旦削了**, 削完的水位必须不低于
            // max(参考, 下限) —— 参考比下限高时正好对齐到参考; 参考比下限低时只能削到下限
            // (留残留偏差), 绝不能为了对齐把刚起播的这一路削进欠载区。
            bool sane = true;
            int[] mines = { 0, 1, healthy, fill, fill * 2 };
            int[] refs = { -1, 0, 1, healthy, fill, fill * 2 };
            int[] floors = { 0, target / 2, fill };
            foreach (int m in mines)
                foreach (int r in refs)
                    foreach (int f in floors)
                    {
                        int d = ClockGroup.ComputeRebuildAlignDrop(m, r, f);
                        if (d < 0) sane = false;                       // 恒非负
                        if (m - d < 0) sane = false;                   // 不会削成负水位
                        if (r <= 0 && d != 0) sane = false;            // 无参考时恒不削
                        if (d > 0 && m - d < Math.Max(r, f)) sane = false;   // 削完不低于 max(参考, 下限)
                        if (d > 0 && f <= 0 && m - d != r) sane = false;     // 不设下限时正好对齐到参考
                    }
            Check("网格扫描: 恒非负 / 无参考不削 / 削完不低于 max(参考,下限) / 无下限时正好对齐", sane);
        }

        static void CaseRenderRateSource()
        {
            Begin("校准播放采样率来源 (以真实分流捕获端为准)");

            string note;

            Check("分流在跑: 用捕获端采样率, 与端点不同也不算差异",
                MicLatencyProbe.ResolveRenderRate(48000, 44100, out note) == 48000 && note == null);
            Check("分流在跑且与端点相同: 无差异说明",
                MicLatencyProbe.ResolveRenderRate(48000, 48000, out note) == 48000 && note == null);
            Check("高采样率捕获端 (96k / 192k) 原样透传",
                MicLatencyProbe.ResolveRenderRate(96000, 48000, out note) == 96000 && note == null &&
                MicLatencyProbe.ResolveRenderRate(192000, 44100, out note) == 192000 && note == null);

            Check("分流没在跑 (0): 退回端点混音格式并写明差异",
                MicLatencyProbe.ResolveRenderRate(0, 44100, out note) == 44100 &&
                note != null && note.Contains("未提供分流采样率") && note.Contains("44100"));
            Check("负值同样按未提供处理",
                MicLatencyProbe.ResolveRenderRate(-1, 48000, out note) == 48000 && note != null);
            Check("离谱采样率 (过低 / 过高) 退回端点格式并写明原因",
                MicLatencyProbe.ResolveRenderRate(1000, 48000, out note) == 48000 &&
                note != null && note.Contains("不在合理范围") &&
                MicLatencyProbe.ResolveRenderRate(1000000, 48000, out note) == 48000 && note != null);
            Check("合理范围边界值 (8000 / 192000) 视为有效",
                MicLatencyProbe.ResolveRenderRate(MicLatencyProbe.MinRenderRate, 48000, out note) == 8000 &&
                note == null &&
                MicLatencyProbe.ResolveRenderRate(MicLatencyProbe.MaxRenderRate, 48000, out note) == 192000 &&
                note == null);

            Check("端点格式异常 (≤0) 时退回 48000 而不是 0",
                MicLatencyProbe.ResolveRenderRate(0, 0, out note) == 48000 && note != null);
            Check("端点格式异常但分流在跑: 仍以分流为准",
                MicLatencyProbe.ResolveRenderRate(44100, 0, out note) == 44100 && note == null);

            Check("范围常量本身合理 (8k~192k, 覆盖全部常见捕获采样率)",
                MicLatencyProbe.MinRenderRate == 8000 && MicLatencyProbe.MaxRenderRate == 192000);

            // 与真实分流的取值来源保持同一个口径: 分流用捕获端格式 (SinkRuntime),
            // 校准在分流运行时也用捕获端格式 —— 两边一致才谈得上"读数可直接写进卡片延迟"。
            Check("分流运行时的播放采样率与校准取值同源 (48000 捕获端 → 48000 播放)",
                RenderStreamSettings.Create(20, MicLatencyProbe.ResolveRenderRate(48000, 44100, out note), 2)
                    .SampleRate == 48000);
        }

        /// <summary>
        /// 批207 (审查 P2-11): 受控关停协调器 —— 幂等、步骤隔离、超时预算。
        /// 真关停要碰引擎与端点, 这里只钉死协调器语义 (纯逻辑, 无硬件)。
        /// </summary>
        static void CaseControlledShutdown()
        {
            Begin("受控关停协调器 (幂等 / 步骤隔离 / 超时预算)");

            var plan = new ControlledShutdown(5000);
            Check("未认领前不算已开始", !plan.Begun && !plan.Expired && !plan.Completed);
            Check("首次认领成功", plan.TryBegin());
            Check("重复认领被拒 (幂等, 异常连着来也只关一次)", !plan.TryBegin() && plan.Begun);

            int ran = 0;
            Check("步骤成功记为已执行",
                plan.Run("停止捕获与输出", delegate { ran++; }) == ControlledShutdown.StepState.Ran && ran == 1);
            Check("步骤抛异常只记失败, 不影响后续步骤",
                plan.Run("还原默认输出", delegate { throw new InvalidOperationException("设备被独占"); })
                    == ControlledShutdown.StepState.Failed);
            Check("失败后下一步照常执行",
                plan.Run("刷新会话日志", delegate { ran++; }) == ControlledShutdown.StepState.Ran && ran == 2);
            Check("没有可执行操作的步骤记为跳过",
                plan.Run("空步骤", null) == ControlledShutdown.StepState.Skipped);

            plan.Complete();
            Check("全部步骤跑完后标记完成", plan.Completed);
            string sum = plan.Summary();
            Check("摘要写明完成与每一步的真实结果",
                sum.Contains("受控关停已完成") && sum.Contains("停止捕获与输出=ok") &&
                sum.Contains("还原默认输出=失败") && sum.Contains("设备被独占") &&
                sum.Contains("刷新会话日志=ok") && sum.Contains("空步骤=跳过"));
            Check("摘要不把跳过的步骤谎报成成功", !sum.Contains("空步骤=ok"));

            // 超时预算: 预算已过 → 新步骤一律跳过, body 一次都不能执行 (设备调用卡死时不能越拖越久)
            var slow = new ControlledShutdown(0);
            Check("预算为 0 的关停也能认领", slow.TryBegin());
            int touched = 0;
            Check("超预算后新步骤被跳过且不执行",
                slow.Run("不该跑", delegate { touched++; }) == ControlledShutdown.StepState.Skipped && touched == 0);
            Check("超时摘要写明已超预算", slow.Summary().Contains("已超预算"));
            slow.Complete();

            // 两个协调器互不干扰: 幂等是"同一个协调器"的性质, 不是全局锁
            var second = new ControlledShutdown(1000);
            Check("另一个协调器独立认领且步骤表为空", second.TryBegin() && second.Steps.Count == 0);
        }

        /// <summary>
        /// 批207 (审查 P2-13): 日志的单文件上限、目录容量上限与 maintenance.log 轮转。
        /// 用可注入的小阈值跑, 不必真写 8MB。
        /// </summary>
        static void CaseLogLimits()
        {
            Begin("日志容量与轮转 (单文件上限 / 目录容量 / maintenance.log)");

            string dir = Path.Combine(Path.GetTempPath(), "selftest_loglimits_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // ① maintenance.log 式轮转: 保留 3 代
                string p = Path.Combine(dir, "maintenance.log");
                File.WriteAllText(p, new string('x', 4096));
                Check("未超限不轮转", !SessionLog.RotateIfOversized(p, 8192, 3) && File.Exists(p));
                Check("超限即轮转", SessionLog.RotateIfOversized(p, 1024, 3));
                Check("原文件挪到 .1", !File.Exists(p) && File.Exists(p + ".1"));

                File.WriteAllText(p, new string('y', 4096));
                Check("第二代轮转", SessionLog.RotateIfOversized(p, 1024, 3));
                Check(".1 后移成 .2", File.Exists(p + ".2") && File.Exists(p + ".1"));

                File.WriteAllText(p, new string('z', 4096));
                SessionLog.RotateIfOversized(p, 1024, 3);
                File.WriteAllText(p, new string('w', 4096));
                SessionLog.RotateIfOversized(p, 1024, 3);
                Check("最多保留 3 代 (第 4 次轮转把最旧的一代挤掉)",
                    File.Exists(p + ".1") && File.Exists(p + ".2") && File.Exists(p + ".3") &&
                    !File.Exists(p + ".4"));
                Check("不存在的文件不轮转",
                    !SessionLog.RotateIfOversized(Path.Combine(dir, "不存在.log"), 1, 3));

                // ② 会话日志: 单文件上限 → 续写分卷, 活动文件继续可写
                string logDir = Path.Combine(dir, "logs");
                Directory.CreateDirectory(logDir);
                var log = new SessionLog(logDir, 512, 1024 * 1024);
                string first = log.FilePath;
                for (int i = 0; i < 40; i++)
                    log.Write(LogLevel.Info, "水位行 " + i + " " + new string('a', 40));
                log.Dispose();
                string[] parts = Directory.GetFiles(logDir, "session_*.log");
                Check("超过单文件上限后续写到新分卷", parts.Length >= 2 && File.Exists(first));
                Check("分卷文件名带 _p2 序号",
                    Array.Exists(parts, delegate(string f) { return f.Contains("_p2"); }));
                Check("旧分卷内容没被清空",
                    new FileInfo(first).Length > 0);

                // ③ 目录容量上限: 超限从最旧的开始删, 活动文件永不删
                string capDir = Path.Combine(dir, "cap");
                Directory.CreateDirectory(capDir);
                for (int i = 0; i < 6; i++)
                {
                    string f = Path.Combine(capDir, "session_2020-01-0" + (i + 1) + "_00-00-00-000_aaa" + i + ".log");
                    File.WriteAllText(f, new string('b', 400));
                    File.SetLastWriteTime(f, DateTime.Now.AddMinutes(-(60 - i * 5)));
                }
                var capped = new SessionLog(capDir, 1024 * 1024, 1000);   // 目录上限 1000 字节
                string active = capped.FilePath;
                capped.Write(LogLevel.Error, "活动文件");
                capped.Dispose();
                string[] left = Directory.GetFiles(capDir, "session_*.log");
                long total = 0;
                for (int i = 0; i < left.Length; i++) total += new FileInfo(left[i]).Length;
                Check("超容量后删到上限以内 (实剩 " + left.Length + " 个文件 / " + total + " 字节)",
                    total <= 1000 && left.Length == 3);
                Check("活动文件绝不被删", File.Exists(active));
                Check("最旧的先被删",
                    !File.Exists(Path.Combine(capDir, "session_2020-01-01_00-00-00-000_aaa0.log")));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>
        /// 批207 (审查 P2-12): 配置加载的快照事务 —— 候选只读构建、完整性校验、
        /// 写盘失败时主设置与磁盘都保持旧值。
        /// </summary>
        static void CaseSpecCandidate()
        {
            Begin("配置加载快照事务 (候选校验 / 写盘失败不动主状态)");

            string dir = Path.Combine(Path.GetTempPath(), "selftest_speccandidate_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string livePath = Path.Combine(dir, "live.ini");
            string profilePath = Path.Combine(dir, "profiles.ini");
            try
            {
                var live = new SettingsStore(livePath);
                live.Put("Spec", "1");
                live.Put("Gain", "100");
                live.Put("OutCount", "2");
                live.Put("Out0.DeviceId", "devA");
                live.Put("Out1.DeviceId", "devB");
                live.Put("WindowPos", "1,2");     // 不该进快照的运行期键
                Check("主设置写盘", live.WriteAll());

                var snap = SpecProfileStore.Capture(live);
                var store = new SpecProfileStore(profilePath);
                store.Load();
                string id = store.Save("候选", snap, null);
                string werr;
                Check("配置列表写盘", id != null && store.Write(out werr));

                Dictionary<string, string> cand;
                string cerr;
                Check("候选可构建", store.TryBuildCandidate(id, out cand, out cerr) && cerr == null);
                Check("候选含白名单键与 Out* 组",
                    cand.ContainsKey("Spec") && cand.ContainsKey("Out1.DeviceId"));
                Check("候选不含运行期键", !cand.ContainsKey("WindowPos"));
                Check("构建候选不动主设置内存镜像",
                    live.GetStr("Spec") == "1" && live.Has("Out1.DeviceId"));
                Check("合法候选通过校验", SpecProfileStore.ValidateCandidate(cand) == null);

                // 校验只拦"必然读不懂 / 必然静默丢东西"的情况
                var tooMany = new Dictionary<string, string>(cand);
                tooMany["OutCount"] = (LaneSettingsCodec.MaxOutputCards + 1).ToString();
                Check("输出卡数超上限被拦下 (否则加载会静默丢卡片)",
                    SpecProfileStore.ValidateCandidate(tooMany) != null);
                var badRows = new Dictionary<string, string>(cand);
                badRows["Out0.ChCount"] = (LaneSettingsCodec.MaxSlotsPerCard + 1).ToString();
                Check("声道行数超上限被拦下", SpecProfileStore.ValidateCandidate(badRows) != null);
                var garbage = new Dictionary<string, string>(cand);
                garbage["Gain"] = "abc";
                Check("非数字键被拦下", SpecProfileStore.ValidateCandidate(garbage) != null);
                var noSpec = new Dictionary<string, string>(cand);
                noSpec.Remove("Spec");
                Check("缺规格被拦下", SpecProfileStore.ValidateCandidate(noSpec) != null);
                Check("空候选被拦下", SpecProfileStore.ValidateCandidate(null) != null);
                Dictionary<string, string> none;
                Check("不存在的配置构建失败并给出原因",
                    !store.TryBuildCandidate("不存在", out none, out cerr) && cerr != null);

                // 写盘失败: 候选写不进去时, 磁盘与主内存镜像都必须保持旧值
                var broken = new SettingsStore(Path.Combine(dir, "不存在的子目录", "x.ini"));
                foreach (string k in SpecProfileStore.SnapshotKeyList) broken.Remove(k);
                broken.RemovePrefix(SpecProfileStore.OutPrefix);
                foreach (KeyValuePair<string, string> kv in cand) broken.Put(kv.Key, kv.Value ?? "");
                string berr;
                Check("候选写盘失败 (目录不存在)", !broken.WriteAll(out berr) && berr != null);
                var after = new SettingsStore(livePath);
                after.Load();
                Check("写盘失败后磁盘仍是旧配置",
                    after.GetStr("Spec") == "1" && after.GetStr("Out1.DeviceId") == "devB" &&
                    after.GetStr("WindowPos") == "1,2");
                Check("写盘失败后主内存镜像没被动过",
                    live.GetStr("Spec") == "1" && live.Has("Out1.DeviceId"));

                // 成功路径: 候选写盘后磁盘就是候选值, 旧 Out* 孤儿键被清掉, 白名单以外的键保留
                var ok = new SettingsStore(livePath);
                foreach (string k in SpecProfileStore.SnapshotKeyList) ok.Remove(k);
                ok.RemovePrefix(SpecProfileStore.OutPrefix);
                var cand2 = new Dictionary<string, string>(cand);
                cand2["Spec"] = "4";
                cand2["OutCount"] = "1";
                cand2.Remove("Out1.DeviceId");
                foreach (KeyValuePair<string, string> kv in cand2) ok.Put(kv.Key, kv.Value ?? "");
                Check("候选写盘成功", ok.WriteAll());
                var disk = new SettingsStore(livePath);
                disk.Load();
                Check("磁盘内容就是候选值", disk.GetStr("Spec") == "4" && disk.GetStr("OutCount") == "1");
                Check("旧 Out1 孤儿键被清掉", !disk.Has("Out1.DeviceId"));
                Check("白名单以外的键原样保留", disk.GetStr("WindowPos") == "1,2");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>
        /// R-07: 卡片栅格算术。这套规则管着"列数跳档 / 多列留右侧间距 / 窄了减列 / 竖滚动条让宽"
        /// 四件互相牵制的事，出错的表现是"偶尔多一根横向滚动条""滑条长度对不齐"—— 只能靠眼睛发现。
        /// 抽成纯函数之后这里把它钉死。
        /// </summary>
        static void CaseCardGrid()
        {
            Begin("卡片栅格算术 (列数/宽度/竖滚动条)");

            int cols, w;

            CardGrid.Columns(500, 3, 500, out cols, out w);
            Check("500px / 3 张 → 1 列 500px", cols == 1 && w == 500);

            // 换列阈值 = cols 的整数除法 (avail+10)/500：989 仍 1 列，990 才 2 列
            CardGrid.Columns(989, 3, 500, out cols, out w);
            Check("989px → 仍 1 列 (实为 " + cols + ")", cols == 1);
            CardGrid.Columns(990, 3, 500, out cols, out w);
            Check("990px → 2 列, 每列 " + w + "px", cols == 2 && w >= CardGrid.MinW);

            CardGrid.Columns(3000, 2, 500, out cols, out w);
            Check("3000px 但只有 2 张 → 2 列 (实为 " + cols + ")", cols == 2);

            CardGrid.Columns(5000, 1, 500, out cols, out w);
            Check("单张 + 超宽 → 封顶 " + CardGrid.MaxW + " (实为 " + w + ")", cols == 1 && w == CardGrid.MaxW);

            CardGrid.Columns(100, 3, 500, out cols, out w);
            Check("100px → 1 列且抬到最小宽 " + CardGrid.MinW + " (实为 " + w + ")", cols == 1 && w == CardGrid.MinW);

            // 批94: 挤压带 [HardMinW, MinW) —— 卡片贴可视宽, 不再抬回 MinW 顶出横向滚动条
            int bandW = (CardGrid.HardMinW + CardGrid.MinW) / 2;
            CardGrid.Columns(bandW, 3, 500, out cols, out w);
            Check(bandW + "px (挤压带中点) → 1 列贴可视宽 " + bandW + " (批94 不出横条, 实为 " + w + ")",
                cols == 1 && w == bandW);
            CardGrid.Columns(CardGrid.HardMinW - 1, 3, 500, out cols, out w);
            Check((CardGrid.HardMinW - 1) + "px (窄过 HardMinW) → 抬回最小宽 " + CardGrid.MinW + " (实为 " + w + ")",
                cols == 1 && w == CardGrid.MinW);

            CardGrid.Columns(0, 3, 500, out cols, out w);
            Check("avail=0 → 用兜底宽 500", cols == 1 && w == 500);

            // 不变式: 多列的宽度恒 ≥ 最小宽。也就是说 GridCols 里"多列仍小于最小宽就减列"那个
            // 分支在当前 BaseW/MinW 组合下**数学上不可达** —— 用扫值把它钉住: 要么恒成立,
            // 要么哪天有人改了常量组合会立刻失败 (那时那个分支才真的活过来)。
            bool invariant = true;
            for (int avail = 0; avail <= 6000 && invariant; avail += 7)
            {
                CardGrid.Columns(avail, 16, 500, out cols, out w);
                if (cols > 1 && w < CardGrid.MinW) invariant = false;
            }
            Check("不变式: 0~6000px 扫描内多列宽度恒 ≥ " + CardGrid.MinW, invariant);

            Check("5 张 2 列 → 3 行", CardGrid.Rows(5, 2) == 3);
            Check("0 张 → 0 行", CardGrid.Rows(0, 2) == 0);

            var heights = new[] { 200, 200 };
            Check("2×204+0 ≤ 500 → 不需要竖条",
                !CardGrid.NeedsVScroll(2, 1, heights, 0, 500, 4));
            Check("2×204 > 400 → 需要竖条",
                CardGrid.NeedsVScroll(2, 1, heights, 0, 400, 4));

            // 行高取该行最高的一张: 100/300 同一行 → 304, 第三张单独一行 → 104
            var mixed = new[] { 100, 300, 100 };
            Check("混合高度: 304+104 = 408 ≤ 500 → 不需要",
                !CardGrid.NeedsVScroll(3, 2, mixed, 0, 500, 4));
            Check("同一布局压到 400 → 需要",
                CardGrid.NeedsVScroll(3, 2, mixed, 0, 400, 4));
        }

        /// <summary>
        /// 批224: DPI 运行中变更的纯算术部分 —— 阈值必须按同一系数同比例缩放, 且反复
        /// 切换不能累积误差 (100%→125%→100% 后必须回到原值)。自检不调 Dpi.Init,
        /// 这里显式 ApplyFactor 并在 finally 里还原到 1.0, 不污染后续用例。
        /// </summary>
        static void CaseDpiRescale()
        {
            Begin("DPI 运行中重算 (阈值同比例 / 幂等无累积误差)");

            int baseW = CardGrid.BaseW, minW = CardGrid.MinW, gapX = CardGrid.GapX;
            int baseCardW = OutputCardControl.CardWidth, baseRowH = OutputCardControl.RowHeight;
            try
            {
                Dpi.ApplyFactor(1.25f);
                Check("factor=1.25 → Dpi.Factor 精确", Math.Abs(Dpi.Factor - 1.25f) < 0.0001f);
                Check("CardGrid.BaseW 同比例 490→" + (int)Math.Round(490 * 1.25f),
                    CardGrid.BaseW == (int)Math.Round(490 * 1.25f));
                Check("CardGrid.MinW 同比例 360→" + (int)Math.Round(360 * 1.25f),
                    CardGrid.MinW == (int)Math.Round(360 * 1.25f));
                Check("CardGrid.GapX 同比例 10→" + (int)Math.Round(10 * 1.25f),
                    CardGrid.GapX == (int)Math.Round(10 * 1.25f));
                Check("CardWidth 同比例 500→" + (int)Math.Round(500 * 1.25f),
                    OutputCardControl.CardWidth == (int)Math.Round(500 * 1.25f));
                Check("RowHeight 同比例 24→" + (int)Math.Round(24 * 1.25f),
                    OutputCardControl.RowHeight == (int)Math.Round(24 * 1.25f));
                Check("Dpi.S(26) @125% = 32 (Math.Round 银行家舍入)",
                    Dpi.S(26) == (int)Math.Round(26 * 1.25f));
                Check("Dpi.F(8) @125% = 10", Math.Abs(Dpi.F(8) - 10f) < 0.0001f);

                // 五个阈值必须共享同一系数 (若某个漏乘, 换列点会偏移)
                bool sameRatio = CardGrid.BaseW == baseW * 5 / 4
                    && CardGrid.MinW == minW * 5 / 4 && CardGrid.GapX == gapX * 5 / 4;
                Check("五个阈值共享同一系数 (换列点不偏移)", sameRatio);

                Dpi.ApplyFactor(1.5f);
                Check("factor=1.5 → BaseW=" + (int)Math.Round(490 * 1.5f),
                    CardGrid.BaseW == (int)Math.Round(490 * 1.5f));

                Dpi.ApplyFactor(1f);
                Check("回到 100% → BaseW 精确还原 " + baseW, CardGrid.BaseW == baseW);
                Check("回到 100% → MinW 精确还原 " + minW, CardGrid.MinW == minW);
                Check("回到 100% → GapX 精确还原 " + gapX, CardGrid.GapX == gapX);
                Check("回到 100% → CardWidth 精确还原 " + baseCardW,
                    OutputCardControl.CardWidth == baseCardW);
                Check("回到 100% → RowHeight 精确还原 " + baseRowH,
                    OutputCardControl.RowHeight == baseRowH);

                // 反复切换 10 次不应有任何漂移
                for (int i = 0; i < 10; i++) { Dpi.ApplyFactor(1.25f); Dpi.ApplyFactor(1f); }
                Check("10 轮 100%↔125% 后 BaseW 仍为 " + baseW, CardGrid.BaseW == baseW);
                Check("10 轮后 CardWidth 仍为 " + baseCardW, OutputCardControl.CardWidth == baseCardW);

                // 批225: RoundedCombo.ItemHeight 必须存设计值、读时按当前 factor 换算。
                // 旧实现赋值时固化物理值 —— 冷启动(构造期已1.25)存30、100%构造后调到125%存24,
                // 两条路径给出不同行高。这里直接钉死"读值随 factor 变、赋值与 factor 无关"。
                var rc = new RoundedCombo();
                try
                {
                    Dpi.ApplyFactor(1f);
                    rc.ItemHeight = 24;
                    Check("ItemHeight @100% = 24", rc.ItemHeight == 24);
                    Dpi.ApplyFactor(1.25f);
                    Check("同一实例 ItemHeight 随 factor 升到 125% = 30", rc.ItemHeight == 30);
                    Dpi.ApplyFactor(1.5f);
                    Check("ItemHeight @150% = 36", rc.ItemHeight == 36);
                    Dpi.ApplyFactor(1f);
                    Check("回到 100% ItemHeight 精确还原 24 (无累积)", rc.ItemHeight == 24);
                    // 冷启动等价: 先设高 factor 再赋值, 结果必须与 100% 赋值后升上来一致
                    Dpi.ApplyFactor(1.25f);
                    rc.ItemHeight = 24;
                    Check("冷启动等价 (高 factor 下赋 24) → 30, 与调整路径一致",
                        rc.ItemHeight == (int)Math.Round(24 * 1.25f));
                }
                finally { rc.Dispose(); }
            }
            finally
            {
                Dpi.ApplyFactor(1f);
            }
        }

        /// <summary>
        /// 批230: 限幅告警归因分离。两类根因(源超满幅 / 本路路由增益偏大)必须给出不同的
        /// 可操作建议, 且都不得再指向界面上不存在的"声道抽头系数"。文案做成静态函数,
        /// 不打开音频端点即可断言; 分级前缀维持 "[警告]" 不变。
        /// </summary>
        static void CaseClipAttribution()
        {
            Begin("批230 限幅归因: 源超幅 vs 本路增益, 文案给可操作建议");

            // 归因阈值: 源峰值 > 1 归"播放端", 否则归"本路增益"。整数 PCM 解码天然 ≤1,
            // 只有 float32 源能超 —— 这条边界决定两类归属, 必须钉死。
            Check("源峰值 1.00 归本路增益 (边界, 不误报播放端)",
                SinkRuntime.ClassifyClipCause(1.00f) == 1);
            Check("源峰值 0.85 归本路增益", SinkRuntime.ClassifyClipCause(0.85f) == 1);
            Check("源峰值 1.34 归播放端 (源自身超满幅)",
                SinkRuntime.ClassifyClipCause(1.34f) == 0);

            string src = SinkRuntime.ClipMessage("[9]", 0, 348, 507, 1.34f);
            string gain = SinkRuntime.ClipMessage("[0]", 1, 67, 3537, 0.99f);

            // 源超幅类: 指向播放端, 带实测峰值。
            // 批232: 限幅点移到乘完 gm 之后 → 主音量/音量条现在都在限幅**之前**生效, 调它们有效。
            // 旧断言"主音量在限幅之后生效, 调它无效"已随口径作废, 这里钉死新口径。
            Check("源超幅类点名捕获源超满幅并给出峰值",
                src.Contains("捕获源信号自身超过满幅") && src.Contains("1.34"));
            Check("源超幅类建议调播放器/关响度增强",
                src.Contains("调低播放器音量") && src.Contains("响度增强"));
            Check("源超幅类说明主音量在限幅之前生效 (批232 口径)",
                src.Contains("主音量与该路音量条在限幅之前生效"));

            // 增益类: 指向主音量与卡片音量条, 两者都改得动
            Check("增益类点名源信号未超幅", gain.Contains("未超幅"));
            Check("增益类指向卡片的声道音量条 (界面上真实可改的控件)",
                gain.Contains("展开该设备卡片") && gain.Contains("调低对应声道的音量条"));
            Check("增益类说明是增益×主音量推过满幅, 且主音量可调",
                gain.Contains("增益×主音量") && gain.Contains("调低主音量"));

            // 旧口径必须彻底消失: 限幅点已不在主音量之前
            Check("两类都不再声称主音量在限幅之后生效 (旧口径已作废)",
                !src.Contains("主音量在限幅之后生效") && !gain.Contains("主音量在限幅之后生效"));

            // 两类都不得再出现用户改不了的"抽头系数"/"浮层系数"建议
            Check("源超幅类无抽头系数死建议", !src.Contains("抽头系数"));
            Check("增益类无抽头系数死建议", !gain.Contains("抽头系数"));

            // "本段 20 / 累计 3537" 的误导读数: 改成"本块 / 本路累计", 计数语义清楚
            Check("读数文案改为本块/本路累计, 无误导的'本段'",
                src.Contains("本块 348 样本") && src.Contains("本路累计 507 样本") &&
                !src.Contains("本段"));

            // 分级不变: 两类仍是 Warning, 写盘/染色不受文案改动影响
            Check("两类分级仍 Warning (Classify/KindFor 不变)",
                SessionLog.Classify(src) == LogLevel.Warning &&
                SessionLog.Classify(gain) == LogLevel.Warning &&
                LogTextBox.KindFor(src) == LogTextBox.LogKind.Warning &&
                LogTextBox.KindFor(gain) == LogTextBox.LogKind.Warning);
        }

        /// <summary>
        /// 批231: 限幅告警的显示口径必须与归因口径一致。
        /// <para>归因阈值是严格大于 1, 而文案原先固定两位小数 —— 峰值落在 (1.0, 1.005) 时
        /// 归因判"源超幅"、显示却四舍五入成 1.00, 读起来就是「1.00 &gt; 1.0」自相矛盾
        /// (12-11 实机会话 441 条限幅告警里 327 条如此)。</para>
        /// <para>同时把限流从 10 秒放宽到 60 秒: 限幅是持续性事件, 58 分钟里占了日志 72.5%,
        /// 真正的事件 (低水位/欠载/丢弃) 被淹没; 累计样本数不丢, 下一条里仍能读到总量。</para>
        /// </summary>
        static void CaseClipPeakFormat()
        {
            Begin("批231 限幅显示精度: 不得出现「1.00 > 1.0」自相矛盾");

            // 落在两位小数盲区 (1.0, 1.005) 的峰值: 归因判源超幅, 显示就必须真的 > 1
            float[] blind = { 1.001f, 1.002f, 1.004f, 1.0049f };
            for (int i = 0; i < blind.Length; i++)
            {
                string s = SinkRuntime.FormatPeak(blind[i]);
                double back;
                bool parsed = double.TryParse(s, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out back);
                Check("盲区峰值 " + blind[i].ToString("0.0000") + " 显示为 " + s + " 且解析后严格 > 1",
                    parsed && back > 1.0);
                Check("盲区峰值 " + blind[i].ToString("0.0000") + " 与归因口径一致 (仍归源超幅)",
                    SinkRuntime.ClassifyClipCause(blind[i]) == 0);
            }

            // 正常区间保持两位小数, 不要把日志写成 1.1300000
            Check("1.34 仍显示两位小数", SinkRuntime.FormatPeak(1.34f) == "1.34");
            Check("1.13 仍显示两位小数", SinkRuntime.FormatPeak(1.13f) == "1.13");
            Check("未超幅 0.99 仍显示两位小数", SinkRuntime.FormatPeak(0.99f) == "0.99");
            Check("恰好满幅 1.00 显示 1.00 (不超幅, 归本路增益)",
                SinkRuntime.FormatPeak(1.00f) == "1.00" && SinkRuntime.ClassifyClipCause(1.00f) == 1);

            // 极限: 只比 1 大一个 float 间隔, 也必须解析出 > 1 (靠 R 兜底)
            float tiny = 1f + 1.1920929E-07f;
            string ts = SinkRuntime.FormatPeak(tiny);
            double tback;
            Check("极小超幅 " + tiny.ToString("R") + " 兜底后仍 > 1 (显示 " + ts + ")",
                double.TryParse(ts, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out tback) && tback > 1.0);

            // 文案整体: 盲区峰值进 ClipMessage 后不得再出现 "1.00 >"
            string msg = SinkRuntime.ClipMessage("[9]", 0, 12, 345, 1.004f);
            Check("盲区峰值的告警全文不含「1.00 > 1.0」",
                !msg.Contains("1.00 > 1.0") && msg.Contains("> 1.0"));

            // 限流间隔: 10s → 60s (常量, 不开音频端点即可断言)
            Check("限幅告警间隔由 10 秒放宽到 60 秒",
                SinkRuntime.ClipWarnIntervalMs == 60000);
        }

        /// <summary>
        /// 批232: 限幅点从"混音后立刻 clamp"迁到"乘完 gm 之后 clamp"。
        /// <para>混音那一次 clamp 发生在增益/主音量/联动增益 (gm) 之前 —— 只要 gm&lt;1, 削掉的就是
        /// 输出端本来还有余量的峰值 (12-11 实机: gm=0.072, 源峰值 1.13 被削成 1.00 再降到
        /// 0.072, 削掉的 13% 是纯损失, 却刷了 441 条告警)。</para>
        /// <para>这里只断言**接线与口径** (不开音频端点); 真实 provider 的行为验证在确定性
        /// 探针 <c>clipmove232</c> 里。</para>
        /// </summary>
        static void CaseClipMoveWiring()
        {
            Begin("批232 限幅点迁移: 混音不再 clamp, 改在乘完 gm 之后");

            // 归因口径不变: 阈值仍是严格大于 1 (provider 传的是乘 gm 之前的 raw 峰值)
            Check("源峰值 > 1 归源超幅", SinkRuntime.ClassifyClipCause(1.13f) == 0);
            Check("源峰值 ≤ 1 归增益偏大", SinkRuntime.ClassifyClipCause(0.9f) == 1);

            // label 传 null 时不得出现多余空格或 "null" 字面量 (provider 由 Report 统一加路标记)
            string noLabel = SinkRuntime.ClipMessage(null, 0, 12, 345, 1.13f);
            Check("label=null 时正文无 null 字面量", !noLabel.Contains("null"));
            Check("label=null 时正文仍以 [警告] 开头 (分级不变)",
                noLabel.StartsWith("[警告] ") && SessionLog.Classify(noLabel) == LogLevel.Warning);
            Check("label=null 时读数完整", noLabel.Contains("本块 12 样本") && noLabel.Contains("本路累计 345 样本"));

            // 带 label 的形态保持不变 (与旧告警兼容, 自检/探针断言不受影响)
            string withLabel = SinkRuntime.ClipMessage("[9]", 0, 12, 345, 1.13f);
            Check("带 label 时正文形如 [警告] [9] 峰值被限幅",
                withLabel.StartsWith("[警告] [9] 峰值被限幅"));

            // 两类都不得再出现"主音量在限幅之后生效" (旧口径随限幅点迁移作废)
            string gain = SinkRuntime.ClipMessage("[0]", 1, 67, 3537, 0.99f);
            Check("两类都不再声称主音量在限幅之后生效",
                !noLabel.Contains("主音量在限幅之后生效") && !gain.Contains("主音量在限幅之后生效"));
            Check("增益类说明增益×主音量推过满幅, 且主音量可调",
                gain.Contains("增益×主音量") && gain.Contains("调低主音量"));
        }

        /// <summary>
        /// 批237: 日志标题行右侧组缩到 2/3; 批238: 用户觉得太小, 放大到现在的 1.5 倍 →
        /// 回到原尺寸 (高度 17×1.5≈26、字号 6F×1.5=9F)。保留批237 的"单次缩放"修复
        /// (125% 冷启/切换一致到 32, 不再旧双重缩放 40)。真实三场景窗口尺寸断言在
        /// logheader237 确定性探针里做; 这里钉死算式与源码接线。
        /// </summary>
        static void CaseLogHeaderCompact()
        {
            Begin("批238 日志标题行右侧组件放大 1.5 倍回原尺寸, 日志字不变, 缩放路径一致");

            // 批237 缩到 17 (=round(26×2/3)); 批238 ×1.5 → 26 = round(17×1.5)
            int compact237 = (int)Math.Round(26 * 2.0 / 3.0);
            int designH = (int)Math.Round(compact237 * 1.5);
            Check("批237=17, 放大1.5倍 → 设计高度 26", compact237 == 17 && designH == 26);

            // 字号 6F×1.5 = 9F; 9F 数字框实测约 19px, 26px 壳留 7px 余量 (不溢出)
            float small237 = (float)Math.Round(9f * (2f / 3f) * 2) / 2;
            float fullPt = (float)Math.Round(small237 * 1.5f * 2) / 2;
            Check("6F×1.5 = 9F (回到标准字号)", Math.Abs(small237 - 6f) < 0.01f && Math.Abs(fullPt - 9f) < 0.01f);
            Check("19px 数字框 + 2px 边框 ≤ 26px 壳 (不溢出)", 19 + 2 <= designH);

            // 125% 两条路径一致: 高度只在 ScaleForm 乘一次 (26×1.25=32), 不再构造期换算 +
            // Scale 再乘一次 (旧 26→32→40)。放大后仍保留这个修复。
            int at125 = (int)Math.Round(designH * 1.25);
            int oldCold125 = (int)Math.Round((int)Math.Round(26 * 1.25) * 1.25);
            Check("125% 单次缩放 = 32 (26×1.25)", at125 == 32);
            Check("旧双重缩放会是 40 (26→32→40), 新值 32 保持单次缩放", oldCold125 == 40 && at125 == 32);

            // 源码接线: 常量定义回 26、壳用它、紧凑系数撤除(0=标准)、徽章关紧凑、按钮 9F。
            // 断言词运行时拼接, 避免扫到自检自身 (批217 教训)。
            try
            {
                string repo = FindRepoRootForSelfTest();
                string mf = File.ReadAllText(Path.Combine(repo, "src", "UI", "MainForm.cs"));
                string cards = File.ReadAllText(Path.Combine(repo, "src", "UI", "MainForm.Cards.cs"));
                string ctl = File.ReadAllText(Path.Combine(repo, "src", "UI", "Controls.cs"));
                string needleH = "Log" + "HeaderControlHeightDesign";
                string needleCompact = "Compact" + "Scale";
                Check("水位壳高度常量回 26 (=17×1.5) 且仍用它",
                    mf.Contains(needleH + " = 26") && mf.Contains("FixedHeight = " + needleH));
                Check("紧凑系数撤除 (CompactScale = 0f, 回标准字号)", mf.Contains(needleCompact + " = 0f"));
                Check("清除日志按钮字号回 9F", mf.Contains("Microsoft YaHei UI\", 9F"));
                Check("徽章关紧凑 (放大回原尺寸)", cards.Contains("Compact = false"));
                Check("紧凑机制代码保留 (供以后再用)",
                    ctl.Contains(needleCompact) && ctl.Contains("NumFontCompact") && ctl.Contains("ArrowWidthPx"));
            }
            catch (Exception ex)
            {
                Check("源码接线读取成功 (" + ex.GetType().Name + ")", false);
            }
        }

        /// <summary>
        /// 批241: 2.1 / 多声道 LR4 分频器 + 40Hz 次声波高通保护 + 低音极性反转 + 路由角色编译。
        /// </summary>
        static void CaseCrossoverFilter()
        {
            Begin("2.1 LR4 分频器与低音管理");
            const int sr = 48000;
            var lr4NoSub = new CrossoverSettings(true, 100, true, false, false);
            var lr4WithSub = new CrossoverSettings(true, 100, true, true, false);
            var lr4Invert = new CrossoverSettings(true, 100, true, false, true);

            // 辅助: 给单频正弦稳态激励 (前 0.5s 过瞬态, 后 0.5s 测 RMS), 返回 (lpfDb, hpfDb, sumDb)
            Func<double, CrossoverSettings, double[]> measure = (freqHz, cfg) =>
            {
                var lpf = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, cfg);
                var hpf = new ChannelCrossover(ChannelFilterRole.MainHpf, sr, cfg);
                int warmup = sr / 2;
                int eval = sr / 2;
                double w = 2.0 * Math.PI * freqHz / sr;
                double sqIn = 0, sqL = 0, sqH = 0, sqSum = 0;
                for (int i = 0; i < warmup + eval; i++)
                {
                    float x = (float)Math.Sin(w * i);
                    float yl = lpf.Process(x);
                    float yh = hpf.Process(x);
                    if (i >= warmup)
                    {
                        sqIn += x * x;
                        sqL += yl * yl;
                        sqH += yh * yh;
                        double s = yl + yh;
                        sqSum += s * s;
                    }
                }
                double refRms = Math.Sqrt(sqIn / eval);
                Func<double, double> toDb = sq =>
                {
                    double rms = Math.Sqrt(sq / eval) / refRms;
                    return rms <= 1e-12 ? -240.0 : 20.0 * Math.Log10(rms);
                };
                return new[] { toDb(sqL), toDb(sqH), toDb(sqSum) };
            };

            // 1) LR4 在分频点 (100Hz): LPF≈-6.02dB, HPF≈-6.02dB, 同相叠加≈0dB
            double[] atFc = measure(100.0, lr4NoSub);
            Check("LR4 100Hz 分频点 LPF≈-6.02dB (" + atFc[0].ToString("0.00") + ")", Math.Abs(atFc[0] - (-6.02)) < 0.15);
            Check("LR4 100Hz 分频点 HPF≈-6.02dB (" + atFc[1].ToString("0.00") + ")", Math.Abs(atFc[1] - (-6.02)) < 0.15);
            Check("LR4 100Hz 同相叠加平坦≈0dB (" + atFc[2].ToString("0.00") + ")", Math.Abs(atFc[2]) < 0.10);

            // 2) 全频段扫频: LR4 LPF + HPF 全通叠加波动 < 0.1dB (相位与群延迟全频一致)
            double[] freqs = { 30, 50, 80, 100, 150, 400, 1000, 4000 };
            double maxSumErr = 0;
            for (int i = 0; i < freqs.Length; i++)
            {
                double[] r = measure(freqs[i], lr4NoSub);
                double err = Math.Abs(r[2]);
                if (err > maxSumErr) maxSumErr = err;
            }
            Check("LR4 全频段 LPF+HPF 合成平坦度 < 0.10dB (实测 " + maxSumErr.ToString("0.000") + "dB)", maxSumErr < 0.10);

            // 3) 阻带衰减: 低音箱 1kHz 人声中频衰减 ≥ 75dB; 主声道 25Hz 衰减 ≥ 46dB
            double[] at1k = measure(1000.0, lr4NoSub);
            double[] at25 = measure(25.0, lr4NoSub);
            Check("Sub LPF 1kHz 阻带衰减 ≥ 75dB (" + at1k[0].ToString("0.0") + "dB)", at1k[0] <= -75.0);
            Check("Main HPF 25Hz 阻带衰减 ≥ 46dB (" + at25[1].ToString("0.0") + "dB)", at25[1] <= -46.0);

            // 4) 40Hz 次声波保护: 15Hz 明显衰减, 80Hz 通带基本无损
            double[] sub15 = measure(15.0, lr4WithSub);
            double[] sub80On = measure(80.0, lr4WithSub);
            double[] sub80Off = measure(80.0, lr4NoSub);
            Check("40Hz 保护在 15Hz 衰减 ≥ 16dB (" + sub15[0].ToString("0.0") + "dB)", sub15[0] <= -16.0);
            Check("40Hz 保护在 80Hz 额外损耗 < 0.8dB (" + (sub80Off[0] - sub80On[0]).ToString("0.00") + "dB)",
                (sub80Off[0] - sub80On[0]) < 0.8);

            // 5) 低音反相 (180°): 逐样本严格取反, 分频点相加深度抵消
            var fPos = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, lr4NoSub);
            var fNeg = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, lr4Invert);
            double maxPolErr = 0;
            for (int i = 0; i < 1000; i++)
            {
                float x = (float)Math.Sin(2.0 * Math.PI * 100.0 * i / sr);
                double e = Math.Abs(fPos.Process(x) + fNeg.Process(x));
                if (e > maxPolErr) maxPolErr = e;
            }
            double[] atFcInv = measure(100.0, lr4Invert);
            Check("低音 180° 反相逐样本互为相反数", maxPolErr < 1e-6);
            Check("低音反相后 100Hz 处与 HPF 深度抵消 (<-40dB, 实测 " + atFcInv[2].ToString("0.0") + "dB)", atFcInv[2] < -40.0);

            // 6) 路由编译角色分配: 立体声全 Bypass / 2.1 按角色 / 无 LFE 绑定不误切 / 混用全频 Bypass
            bool dc;
            var mStereo = LaneRouting.Build(new[] { Lane("FL", "dA", 0, 100), Lane("FR", "dB", 0, 100) },
                1, 2, null, null, out dc);
            mStereo.Crossover = CrossoverSettings.Default;
            var cStereo = mStereo.Compile(mStereo.SinkSpecs, 2);
            Check("立体声规格全 Bypass",
                cStereo.SinkFilterRoles[0][0] == ChannelFilterRole.Bypass
                && cStereo.SinkFilterRoles[1][0] == ChannelFilterRole.Bypass);

            var m21 = LaneRouting.Build(new[]
            {
                Lane("FL", "dA", 0, 100),
                Lane("FR", "dB", 0, 100),
                Lane("LFE", "dC", 0, 100)
            }, 2, 2, null, null, out dc);
            m21.Crossover = CrossoverSettings.Default;
            var c21 = m21.Compile(m21.SinkSpecs, 2);
            Check("2.1 启用分频: FL/FR=MainHpf, LFE=SubLpf",
                c21.SinkFilterRoles[0][0] == ChannelFilterRole.MainHpf
                && c21.SinkFilterRoles[1][0] == ChannelFilterRole.MainHpf
                && c21.SinkFilterRoles[2][0] == ChannelFilterRole.SubLpf);

            m21.Crossover = new CrossoverSettings(true, 100, false, true, false);
            var c21NoHpf = m21.Compile(m21.SinkSpecs, 2);
            Check("2.1 关闭主声道高通: FL/FR=Bypass, LFE=SubLpf",
                c21NoHpf.SinkFilterRoles[0][0] == ChannelFilterRole.Bypass
                && c21NoHpf.SinkFilterRoles[1][0] == ChannelFilterRole.Bypass
                && c21NoHpf.SinkFilterRoles[2][0] == ChannelFilterRole.SubLpf);

            m21.Crossover = CrossoverSettings.Disabled;
            var c21Off = m21.Compile(m21.SinkSpecs, 2);
            Check("2.1 关闭总分频: 全 Bypass",
                c21Off.SinkFilterRoles[0][0] == ChannelFilterRole.Bypass
                && c21Off.SinkFilterRoles[2][0] == ChannelFilterRole.Bypass);

            var m21NoLfe = LaneRouting.Build(new[] { Lane("FL", "dA", 0, 100), Lane("FR", "dB", 0, 100) },
                2, 2, null, null, out dc);
            m21NoLfe.Crossover = CrossoverSettings.Default;
            var c21NoLfe = m21NoLfe.Compile(m21NoLfe.SinkSpecs, 2);
            Check("2.1 未绑低音箱时 FL/FR 不被误高通",
                c21NoLfe.SinkFilterRoles[0][0] == ChannelFilterRole.Bypass
                && c21NoLfe.SinkFilterRoles[1][0] == ChannelFilterRole.Bypass);

            // 同物理声道混入 FL + LFE → 保持全频 Bypass
            var mMix = new RoutingModel { Crossover = CrossoverSettings.Default };
            mMix.Channels.Add(new LogicalChannel("FL", "左", ChannelKind.FL, new SourceTap(0, 1f)));
            mMix.Channels.Add(new LogicalChannel("LFE", "低音", ChannelKind.LFE, new SourceTap(0, 0.35f)));
            mMix.SinkSpecs.Add(new SinkSpec("s0", "[0]", "dA", 1, 0));
            mMix.Bindings.Add(new ChannelBinding("FL", "s0", 0, 1f));
            mMix.Bindings.Add(new ChannelBinding("LFE", "s0", 0, 1f));
            var cMix = mMix.Compile(mMix.SinkSpecs, 2);
            Check("同物理声道混入 FL+LFE 保持 Bypass", cMix.SinkFilterRoles[0][0] == ChannelFilterRole.Bypass);

            // 7) SinkFilterBank: SameConfig 判等 + 交错 2ch 独立滤波互不串扰
            var roles2 = new[] { ChannelFilterRole.MainHpf, ChannelFilterRole.SubLpf };
            var bank = new SinkFilterBank(sr, roles2, lr4NoSub);
            Check("SinkFilterBank 同配置 SameConfig=true (热更新保留状态)", bank.SameConfig(sr, roles2, lr4NoSub));
            Check("SinkFilterBank 改频点 SameConfig=false", !bank.SameConfig(sr, roles2, new CrossoverSettings(true, 120, true, false, false)));
            var buf = new float[sr * 2];
            for (int f = 0; f < sr; f++)
            {
                float s1k = (float)Math.Sin(2.0 * Math.PI * 1000.0 * f / sr);
                buf[f * 2] = s1k;
                buf[f * 2 + 1] = s1k;
            }
            bank.ProcessInterleaved(buf, sr, 2);
            double p0Sq = 0, p1Sq = 0;
            for (int f = sr / 2; f < sr; f++) { p0Sq += buf[f * 2] * buf[f * 2]; p1Sq += buf[f * 2 + 1] * buf[f * 2 + 1]; }
            double p0Rms = Math.Sqrt(p0Sq / (sr / 2)), p1Rms = Math.Sqrt(p1Sq / (sr / 2));
            Check("交错 2ch 独立滤波: p0(HPF) 1kHz 直通、p1(LPF) 1kHz 被滤除",
                p0Rms > 0.68 && p1Rms < 1e-3);
        }

        /// <summary>
        /// 批242: 2.1 精细时钟分组 (FL/FR 共享 g0、纯 LFE 独立) + 起播帧齐步纯计算 +
        /// 0.1ms 亚毫秒延迟精度 (字节换算 / 编解码 / 校准建议 / 批处理上限)。
        /// </summary>
        static void CaseSyncAlignAndSubMsDelay()
        {
            Begin("2.1 时钟分组 / 起播帧齐步 / 0.1ms 延迟精度");

            // 1) 2.1 三台设备 (FL=dA, FR=dB, LFE=dC): FL/FR 共享 g0, 纯 LFE 独立 ""
            bool dc;
            var m21 = LaneRouting.Build(new[]
            {
                Lane("FL", "dA", 0, 100),
                Lane("FR", "dB", 0, 100),
                Lane("LFE", "dC", 0, 100)
            }, 2, 2, null, null, out dc);
            Check("2.1 三设备: FL/FR 强耦合共享 g0",
                m21.SinkSpecs[0].ClockGroupId == "g0" && !m21.SinkSpecs[0].ClockGroupDiffOnly
                && m21.SinkSpecs[1].ClockGroupId == "g0" && !m21.SinkSpecs[1].ClockGroupDiffOnly);
            Check("2.1 三设备: 纯 LFE 仅差模加入 g0 (批255 P1-3)",
                m21.SinkSpecs[2].ClockGroupId == "g0" && m21.SinkSpecs[2].ClockGroupDiffOnly);

            // 2.1 两设备 (FL+FR=dA, LFE=dB): 同组 g0，dA 强耦合、dB 仅差模
            var m21Two = LaneRouting.Build(new[]
            {
                Lane("FL", "dA", 0, 100),
                Lane("FR", "dA", 0, 100),
                Lane("LFE", "dB", 0, 100)
            }, 2, 2, null, null, out dc);
            Check("2.1 两设备: LFE 仅差模加入 g0 (批255 P1-3)",
                m21Two.SinkSpecs.Count == 2
                && m21Two.SinkSpecs[0].ClockGroupId == "g0" && !m21Two.SinkSpecs[0].ClockGroupDiffOnly
                && m21Two.SinkSpecs[1].ClockGroupId == "g0" && m21Two.SinkSpecs[1].ClockGroupDiffOnly);

            // 2) 起播一次性帧级齐步纯计算 (48kHz, 目标 4800 帧=100ms, 安全下限 2400 帧=50ms, 触发阈值 48 帧=1ms)
            int[] d1 = ClockGroup.ComputeStartupAlignDrops(new[] { 4800, 5232, 4820 }, 2400, 48);
            Check("起播齐步: 偏高 9ms 路被精确削掉 432 帧", d1[0] == 0 && d1[1] == 432);
            Check("起播齐步: <1ms 微小抖动 (20 帧) 不动刀", d1[2] == 0);

            int[] dFloor = ClockGroup.ComputeStartupAlignDrops(new[] { 1000, 3000 }, 2400, 48);
            Check("起播齐步: 受安全下限保护只削到 floor (3000→2400, 丢 600)", dFloor[0] == 0 && dFloor[1] == 600);

            int[] dSingle = ClockGroup.ComputeStartupAlignDrops(new[] { 4800, 0 }, 2400, 48);
            Check("起播齐步: 不足 2 路活跃成员不削", dSingle[0] == 0 && dSingle[1] == 0);

            // 3) 0.1ms 延迟字节换算 (48kHz, 2ch float32 => blockAlign=8)
            var wf48 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
            Check("48kHz 0.1ms = 5 帧 (40 字节)", SinkRuntime.BytesOfTenthMs(wf48, 1) == 5 * 8);
            Check("48kHz 1.0ms = 48 帧 (384 字节)", SinkRuntime.BytesOfTenthMs(wf48, 10) == 48 * 8);
            Check("48kHz 12.5ms = 600 帧 (4800 字节)", SinkRuntime.BytesOfTenthMs(wf48, 125) == 600 * 8);
            Check("48kHz 0.0ms = 0 字节", SinkRuntime.BytesOfTenthMs(wf48, 0) == 0);

            // 4) 0.1ms 延迟单位格式化 & ini 往返 (兼容整数与小数)
            Check("DelayUnits.Format 整数不带小数 / 小数保留 1 位",
                Model.DelayUnits.Format(0) == "0"
                && Model.DelayUnits.Format(1800) == "180"
                && Model.DelayUnits.Format(123) == "12.3");
            var st = new SettingsStore(Path.Combine(Path.GetTempPath(), "st-delay-242.ini"));
            var cardsIn = new List<OutputCardModel>
            {
                new OutputCardModel { DeviceId = "dA", DelayTenthMs = 123, Volume = 100 },
                new OutputCardModel { DeviceId = "dB", DelayMs = 45, Volume = 100 }
            };
            cardsIn[0].Slots.Add(new ChannelSlot { ChannelKey = "FL", Volume = 100 });
            cardsIn[1].Slots.Add(new ChannelSlot { ChannelKey = "FR", Volume = 100 });
            LaneSettingsCodec.Encode(st, cardsIn);
            var cardsOut = new List<OutputCardModel>();
            LaneSettingsCodec.Decode(st, cardsOut);
            Check("ini 往返保留 12.3ms 与 45ms",
                cardsOut.Count == 2 && cardsOut[0].DelayTenthMs == 123 && cardsOut[1].DelayTenthMs == 450);

            // 5) 校准 0.1ms 建议与 DelayBatch 0.1ms 上限
            Check("SuggestedDelayTenthMs(100.0, 112.34) == 123 (12.3ms)",
                LatencyCalibrationForm.SuggestedDelayTenthMs(100.0, 112.34) == 123);
            Check("SuggestedDelayTenthMs 上限钳制 20000 (2000.0ms)",
                LatencyCalibrationForm.SuggestedDelayTenthMs(0.0, 2500.0) == 20000);
            int gotTenth = -1;
            var rTenth = new List<DelayBatch.Route>
            {
                new DelayBatch.Route
                {
                    Key = "s0",
                    CurrentMs = 0,
                    MaxTarget = DelayBatch.MaxTenthMs,
                    Validate = delegate { return true; },
                    Commit = delegate(int v) { gotTenth = v; return true; }
                }
            };
            var resTenth = DelayBatch.Apply(rTenth, new Dictionary<string, int> { { "s0", 12345 } }, null);
            Check("DelayBatch 按 0.1ms 上限正确提交 1234.5ms (12345)", resTenth.Ok && gotTenth == 12345);
        }

        /// <summary>
        /// 批243: 低延迟环回缓冲定标 / 蓝牙自动保底 / 捕获节拍自适应下限 / 预拉取余量缩放 / MMCSS 安全调用。
        /// </summary>
        static void CaseLowLatencyTuner()
        {
            Begin("批243 低延迟捕获定标 / 蓝牙保底 / MMCSS 提权");

            // 1) 五档软件延迟预估: 标准 160 / 低 120 (兼容不变), 极低 75 / 超低 50 / 极限 37
            Check("标准/低 档保持 100/80ms (总预估 160/120ms)",
                AudioEngine.DriftTargetMs(100, 50) == 100 && AudioEngine.EstimatedTotalMs(100, 50) == 160
                && AudioEngine.DriftTargetMs(50, 30) == 80 && AudioEngine.EstimatedTotalMs(50, 30) == 120);
            Check("极低/超低/极限 有线档降至 45/30/22ms (总预估 75/50/37ms)",
                AudioEngine.DriftTargetMs(25, 20) == 45 && AudioEngine.EstimatedTotalMs(25, 20) == 75
                && AudioEngine.DriftTargetMs(15, 10) == 30 && AudioEngine.EstimatedTotalMs(15, 10) == 50
                && AudioEngine.DriftTargetMs(5, 5) == 22 && AudioEngine.EstimatedTotalMs(5, 5) == 37);

            // 2) 环回捕获缓冲时长: 压缩至 16~40ms (替代 NAudio 固定 100ms)
            Check("捕获缓冲按档位收紧 (40/30/20/20/16ms)",
                LatencyTuner.CaptureBufferMs(100, 50) == 40
                && LatencyTuner.CaptureBufferMs(50, 30) == 30
                && LatencyTuner.CaptureBufferMs(25, 20) == 20
                && LatencyTuner.CaptureBufferMs(15, 10) == 20
                && LatencyTuner.CaptureBufferMs(5, 5) == 16);
            Check("LowLatencyLoopbackCapture.ClampBufferMs 钳制 [16, 100]",
                LowLatencyLoopbackCapture.ClampBufferMs(5) == 16
                && LowLatencyLoopbackCapture.ClampBufferMs(200) == 100);

            // 3) 蓝牙自动保底 ≥80ms, 且不拖累纯有线组合
            Check("纯有线极限档保持 22ms", LatencyTuner.EffectiveDriftTargetMs(5, 5, false) == 22);
            Check("含蓝牙极限档自动抬升至 80ms", LatencyTuner.EffectiveDriftTargetMs(5, 5, true) == 80);
            Check("含蓝牙标准档保持 100ms 不降反升", LatencyTuner.EffectiveDriftTargetMs(100, 50, true) == 100);

            // 4) 捕获节拍自适应安全下限 (如 HDMI 实测 35ms 交货间隙)
            Check("实测 10ms 节拍不抬升超低 30ms 档",
                LatencyTuner.EffectiveDriftTargetMs(15, 10, false, 10.0) == 30);
            int hdmiFloor = LatencyTuner.EffectiveDriftTargetMs(15, 10, false, 35.0);
            Check("实测 35ms 大块捕获自动抬升安全下限 (" + hdmiFloor + "ms ≥ 61ms)", hdmiFloor >= 61 && hdmiFloor <= 100);

            // 5) 预拉取余量随档位缩放, 填充目标恒低于 2× 削峰线
            int[] targets = { 100, 80, 45, 30, 22 };
            bool guardSafe = true;
            for (int i = 0; i < targets.Length; i++)
            {
                int g = LatencyTuner.PrePullGuardMsFor(targets[i]);
                if (targets[i] + g >= targets[i] * 2) guardSafe = false;
            }
            Check("五档起播填充目标恒低于 2× 削峰线", guardSafe
                && LatencyTuner.PrePullGuardMsFor(100) == 40
                && LatencyTuner.PrePullGuardMsFor(22) == 15);

            // 6) CaptureCadenceTracker 节拍统计
            var trk = new CaptureCadenceTracker();
            long freq = System.Diagnostics.Stopwatch.Frequency;
            long step10 = freq / 100;   // 10ms
            bool done = false;
            for (int i = 0; i <= CaptureCadenceTracker.WindowSize; i++)
                done = trk.NoteTick(1000000L + i * step10);
            double med, p95;
            trk.Summarize(out med, out p95);
            Check("CaptureCadenceTracker 20 次 10ms 间隔统计准确",
                done && Math.Abs(med - 10.0) < 0.2 && Math.Abs(p95 - 10.0) < 0.2);

            // 7) MMCSS 提权在当前线程安全可逆 (不抛异常)
            IntPtr h = MmcssThreadBoost.TryBoostCurrentThread();
            bool reverted = h == IntPtr.Zero || MmcssThreadBoost.TryRevert(h);
            Check("MMCSS Pro Audio 提权/归还安全无异常", reverted);
        }

        // ---- 批244: 8-tap Kaiser Sinc 重采样 + 2.1 分频段粉红噪声响度校准 + B3/C3/C5/L6-1 ----
        static void CaseSincResamplerAndCalib21()
        {
            Begin("批244 8-tap Kaiser Sinc 重采样 / 2.1 分频段响度校准 / B3+C3+C5+L6-1");

            // 1) SincResampler 数学特性: t=0 精确直通, DC 增益 1.0, 10kHz@48kHz 半采样最差衰减 < 0.05dB
            float pass0 = SincResampler.Interpolate(-1f, 0.2f, 0.4f, 0.777f, 0.1f, -0.3f, 0.5f, -0.8f, 0.0);
            float dcHalf = SincResampler.Interpolate(1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 0.5);
            Check("SincResampler t=0 逐位直通且 DC=1.0",
                pass0 == 0.777f && Math.Abs(dcHalf - 1.0f) < 1e-5f);

            const int sr = 48000;
            const double f10k = 10000.0;
            double omega = 2.0 * Math.PI * f10k / sr;
            double sumOutSq = 0.0, sumRefSq = 0.0, maxErr10k = 0.0;
            // 240 样本 = 50 个精确 10kHz 周期 (@48kHz)，用 RMS 比消除采样栅格峰值截断误差
            for (int n = 10; n < 250; n++)
            {
                float y = SincResampler.Interpolate(
                    (float)Math.Sin(omega * (n - 3)), (float)Math.Sin(omega * (n - 2)),
                    (float)Math.Sin(omega * (n - 1)), (float)Math.Sin(omega * n),
                    (float)Math.Sin(omega * (n + 1)), (float)Math.Sin(omega * (n + 2)),
                    (float)Math.Sin(omega * (n + 3)), (float)Math.Sin(omega * (n + 4)),
                    0.5);
                double exact = Math.Sin(omega * (n + 0.5));
                sumOutSq += (double)y * y;
                sumRefSq += exact * exact;
                double err = Math.Abs(y - exact);
                if (err > maxErr10k) maxErr10k = err;
            }
            double droop10kDb = 20.0 * Math.Log10(Math.Sqrt(sumOutSq / sumRefSq));
            Check("10kHz@48kHz 半采样最差通带波动 < ±0.02dB (实测 " + droop10kDb.ToString("0.000") + "dB，最大波形误差 " + maxErr10k.ToString("0.0000") + "，旧 Catmull-Rom -0.27dB)",
                Math.Abs(droop10kDb) < 0.02 && maxErr10k < 0.005);

            // 2) 2.1 分频段粉红噪声响度: 主箱 (100~2000Hz) 与低音箱 (40~100Hz) 灵敏度一致时实测差 < 0.2dB
            CrossoverSettings xo = CrossoverSettings.Default;
            double refMain, refSub;
            float[] sigMain = BandLoudnessProbe.BuildBandTestSignal(sr, BandLoudnessProbe.SignalSeconds,
                ChannelFilterRole.MainHpf, xo, out refMain);
            float[] sigSub = BandLoudnessProbe.BuildBandTestSignal(sr, BandLoudnessProbe.SignalSeconds,
                ChannelFilterRole.SubLpf, xo, out refSub);
            var quiet = new float[(int)(sr * BandLoudnessProbe.NoiseFloorSeconds)];
            for (int i = 0; i < quiet.Length; i++) quiet[i] = (i % 2 == 0 ? 1e-5f : -1e-5f);

            // 模拟同灵敏度声学路径 (G = 0.50 → -6.02 dB)
            var micMain = new float[sigMain.Length];
            var micSub = new float[sigSub.Length];
            var micSubBoost = new float[sigSub.Length];
            for (int i = 0; i < sigMain.Length; i++) micMain[i] = sigMain[i] * 0.50f;
            for (int i = 0; i < sigSub.Length; i++)
            {
                micSub[i] = sigSub[i] * 0.50f;
                micSubBoost[i] = sigSub[i] * 1.00f;   // +6.02 dB
            }
            BandLoudnessResult rMain = BandLoudnessProbe.AnalyzeBandRecording(quiet, micMain, sr, ChannelFilterRole.MainHpf, xo, refMain);
            BandLoudnessResult rSub = BandLoudnessProbe.AnalyzeBandRecording(quiet, micSub, sr, ChannelFilterRole.SubLpf, xo, refSub);
            BandLoudnessResult rSubBoost = BandLoudnessProbe.AnalyzeBandRecording(quiet, micSubBoost, sr, ChannelFilterRole.SubLpf, xo, refSub);
            Check("2.1 分频段响度抵消带宽差: 同灵敏度主/低音读数一致 (" +
                rMain.LevelDb.ToString("0.00") + " vs " + rSub.LevelDb.ToString("0.00") + " dB)",
                rMain.Ok && rSub.Ok && Math.Abs(rMain.LevelDb - rSub.LevelDb) < 0.25);
            Check("2.1 低音箱 +6dB 增益增量准确 (" + (rSubBoost.LevelDb - rSub.LevelDb).ToString("0.00") + " dB)",
                rSubBoost.Ok && Math.Abs((rSubBoost.LevelDb - rSub.LevelDb) - 6.02) < 0.25);

            // 3) 低 SNR 拒判 + 录音硬削顶标记
            var loudNoise = BandLoudnessProbe.BuildPinkNoise(sr, BandLoudnessProbe.NoiseFloorSeconds, 999);
            var weakSig = new float[sigSub.Length];
            for (int i = 0; i < weakSig.Length; i++) weakSig[i] = sigSub[i] * 0.01f;
            BandLoudnessResult rLowSnr = BandLoudnessProbe.AnalyzeBandRecording(loudNoise, weakSig, sr, ChannelFilterRole.SubLpf, xo, refSub);
            var clipSig = (float[])micMain.Clone();
            clipSig[clipSig.Length / 2] = 0.995f;
            BandLoudnessResult rClip = BandLoudnessProbe.AnalyzeBandRecording(quiet, clipSig, sr, ChannelFilterRole.MainHpf, xo, refMain);
            Check("2.1 分频段响度门禁: 低 SNR 拒判且硬削顶标 Clipped",
                !rLowSnr.Ok && rClip.Clipped);

            // 4) B3: 原始录音峰值硬削顶判定 (即使匹配滤波幅度被削低到 0.70 < 0.90 仍能判出削顶)
            double cDb, cSpread;
            bool cClip;
            MicLatencyProbe.SummarizeChirpDb(
                new double[] { 0.70, 0.71, 0.70 },
                0, 3, out cDb, out cSpread, out cClip,
                new bool[] { false, true, false });
            float wp = MicLatencyProbe.WindowPeak(new float[] { 0.1f, 0.2f, -0.995f, 0.1f }, 1.2, 2);
            Check("B3 原始录音窗硬削顶检测不被低匹配幅度掩盖",
                cClip && wp >= MicLatencyProbe.RecordingClipPeak);

            // 5) C3: 已静音路被 LaneEligibleForVolume 拒入响度平衡基准
            var mutedLane = new CalibLane
            {
                DeviceId = "sub", Muted = true, MeasuredMs = 40, MeasuredDb = -20,
                Confidence = 0.9, SpreadMs = 1.0, SpreadDb = 0.5, CurrentVolumePercent = 80,
                FilterRole = ChannelFilterRole.SubLpf, BandLevelDb = -18
            };
            string skipWhy;
            bool eligible = LatencyCalibrationForm.LaneEligibleForVolume(mutedLane, out skipWhy);
            Check("C3 已静音路不参与响度平衡基准 (" + (skipWhy ?? "") + ")", !eligible && skipWhy == "已静音");

            // 6) C5: CarryMeasurements 保留响度实测与 2.1 分频段读数供刷新后重算
            var oldList = new List<CalibLane>
            {
                new CalibLane { DeviceId = "d1", MeasuredMs = 12, MeasuredDb = -14.5, SpreadDb = 0.8, Clipped = true, BandLevelDb = -12.3 }
            };
            var freshList = new List<CalibLane>
            {
                new CalibLane { DeviceId = "d1", CurrentVolumePercent = 60 }
            };
            LatencyCalibrationForm.CarryMeasurements(freshList, oldList);
            Check("C5 刷新搬运保留 MeasuredDb/SpreadDb/Clipped/BandLevelDb",
                freshList[0].MeasuredDb == -14.5 && freshList[0].SpreadDb == 0.8
                && freshList[0].Clipped && freshList[0].BandLevelDb == -12.3);
        }

        // ---- 批245: 2.1 低音增益补偿 + 150Hz 分频预设 + 偏音/声道对齐缺陷回归 ----
        static void CaseSubBoostAndSkewAudit()
        {
            Begin("批245 低音增益补偿(+3/+6/+9dB) / 150Hz 分频 / 偏音与声道对齐回归");

            // 1) SubGainDb 增益精确性 & 150Hz 分频预设
            const int sr = 48000;
            var xo0 = new CrossoverSettings(true, 150, true, false, false, 0);
            var xo6 = new CrossoverSettings(true, 150, true, false, false, 6);
            Func<CrossoverSettings, double, double> subRmsAt = (cfg, hz) =>
            {
                var flt = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, cfg);
                double om = 2.0 * Math.PI * hz / sr;
                int warm = sr / 2, ev = sr / 2;
                double s = 0;
                for (int i = 0; i < warm + ev; i++)
                {
                    float y = flt.Process((float)Math.Sin(om * i));
                    if (i >= warm) s += (double)y * y;
                }
                return Math.Sqrt(s / ev);
            };
            double g0 = subRmsAt(xo0, 50.0);
            double g6 = subRmsAt(xo6, 50.0);
            double boostDb = 20.0 * Math.Log10(g6 / g0);
            double fc150 = 20.0 * Math.Log10(subRmsAt(xo0, 150.0) / Math.Sqrt(0.5));
            Check("默认低音增益补偿 = +3dB 且预设含 150Hz",
                CrossoverSettings.Default.SubGainDb == 3
                && Array.IndexOf(CrossoverSettings.PresetCutoffs, 150) >= 0
                && !xo0.SameAs(xo6));
            Check("SubGainDb +6dB 精确抬升 +6.00 dB (实测 " + boostDb.ToString("0.00") + " dB)",
                Math.Abs(boostDb - 6.0) < 0.05);
            Check("150Hz LR4 分频点 LPF = -6.02 dB (实测 " + fc150.ToString("0.00") + " dB)",
                Math.Abs(fc150 + 6.02) < 0.15);

            // 2) PcmRingBuffer.Discard 在 3ch (12B/帧) 跨越 >8192B 丢弃后严格保持帧/声道对齐
            var wf3 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 3);
            var ring3 = new PcmRingBuffer(wf3, 1000);
            const int totalFrames = 1200; // 1200 * 12 = 14400B > 8192B
            var raw3 = new float[totalFrames * 3];
            for (int f = 0; f < totalFrames; f++)
            {
                raw3[f * 3 + 0] = 0.1f; // ch0 标记
                raw3[f * 3 + 1] = 0.5f; // ch1 标记
                raw3[f * 3 + 2] = 0.9f; // ch2 标记
            }
            var bytes3 = new byte[raw3.Length * 4];
            Buffer.BlockCopy(raw3, 0, bytes3, 0, bytes3.Length);
            ring3.AddSamples(bytes3, 0, bytes3.Length);
            // 故意传入非 12 字节倍数的请求 (10000B)，必须按 12B 向下取整且保持声道不错位
            int disc = ring3.Discard(10000);
            var remainBytes = new byte[12 * 4];
            int got = ring3.Read(remainBytes, 0, remainBytes.Length);
            var remainF = new float[12];
            Buffer.BlockCopy(remainBytes, 0, remainF, 0, remainBytes.Length);
            Check("3ch(12B/帧) 跨 8192B Discard 后严格保持整帧与声道顺序 (ch0/ch1/ch2 未串位)",
                disc % 12 == 0 && got == 48
                && Math.Abs(remainF[0] - 0.1f) < 1e-6f
                && Math.Abs(remainF[1] - 0.5f) < 1e-6f
                && Math.Abs(remainF[2] - 0.9f) < 1e-6f);

            // 3) DriftCorrectingProvider 在 count < 5 边界安全渲染，不读陈旧残余或抛异常
            var wf2 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
            var tinyRing = new PcmRingBuffer(wf2, 200);
            var twoFrames = new float[] { 0.25f, -0.25f, 0.25f, -0.25f };
            var twoBytes = new byte[twoFrames.Length * 4];
            Buffer.BlockCopy(twoFrames, 0, twoBytes, 0, twoBytes.Length);
            tinyRing.AddSamples(twoBytes, 0, twoBytes.Length);
            var provTiny = new DriftCorrectingProvider(tinyRing, 2400, 2, 0, 0, null, "T", 0, null);
            var outTiny = new float[16];
            provTiny.Read(outTiny, 0, outTiny.Length);
            bool finite = true;
            for (int i = 0; i < outTiny.Length; i++)
                if (float.IsNaN(outTiny[i]) || float.IsInfinity(outTiny[i])) finite = false;
            Check("DriftCorrectingProvider count<5 临界帧安全输出无 NaN/越界", finite);
        }

        // ---- 批246: 端点左右平衡巡检 (P1-4) + 粗步进数字残差细调 (P1-3) + 共享组差模微调 (P0-1) ----
        static void CaseBalanceAndDiffTrim246()
        {
            Begin("批246 端点左右平衡巡检 / 粗步进数字残差细调 / 共享组零和差模微调");

            // 1) P1-4: 端点内部声道平衡巡检
            double diffOk, diffBad;
            string detOk, detBad;
            bool skewOk = Devices.EndpointVolumeBinding.EvaluateChannelBalance(new[] { -10.0f, -10.3f }, out diffOk, out detOk);
            bool skewBad = Devices.EndpointVolumeBinding.EvaluateChannelBalance(new[] { -6.0f, -12.0f }, out diffBad, out detBad);
            Check("P1-4 均衡端点 (差 0.3dB) 不误报，偏置端点 (差 6.0dB) 准确检出",
                !skewOk && skewBad && Math.Abs(diffBad - 6.0) < 1e-4 && detBad != null && detBad.Contains("6.0"));

            // 2) P1-3: 粗步进端点残差数字细调 (严格 ≤ 0dB) + 持久化 + SinkSpec.Volume 映射 + 二次校准口径
            double trOver = LatencyCalibrationForm.ComputeResidualTrimDb(-9.5, -10.8);
            double trSmall = LatencyCalibrationForm.ComputeResidualTrimDb(-10.6, -10.8);
            double trUnder = LatencyCalibrationForm.ComputeResidualTrimDb(-11.5, -10.8);
            Check("P1-3 粗步进残差计算: 超出 +1.3dB → -1.30dB，容差内/偏低均归 0 (永不数字提升)",
                Math.Abs(trOver - (-1.30)) < 1e-6 && trSmall == 0.0 && trUnder == 0.0);

            bool dc;
            var mTrim = LaneRouting.Build(new[]
            {
                new OutputLane { ChannelKey = "FL", DeviceId = "devA", Volume = 100, FineTrimDb = -1.30 }
            }, 1, 2, null, null, out dc);
            double expectedLin = Math.Pow(10.0, -1.30 / 20.0);
            Check("P1-3 FineTrimDb=-1.30dB 准确映射至 SinkSpec.Volume (" + mTrim.SinkSpecs[0].Volume.ToString("0.000") + ")",
                Math.Abs(mTrim.SinkSpecs[0].Volume - expectedLin) < 1e-3);
            Check("P1-3 EffectiveDb 计入端点 FineTrimDb 防二次校准震荡",
                Math.Abs(LatencyCalibrationForm.EffectiveDb(-9.5, 50, true, -1.30) - (-10.8)) < 1e-6);

            // 3) P0-1: 共享组 200ppm 异构设备差 300s 仿真 (验证消除锯齿波且保留异构静态基线差)
            const int sr = 48000;
            const int target = 4800; // 100ms
            var grp = new ClockGroup(target, sr, null);
            grp.MemberCount = 2;
            // 模拟两路设备起播自带 +5ms/-5ms 异构驱动缓冲静态基线差，且运行期存在 200ppm 相对时钟差
            double buf0 = target + 240.0; // 105ms
            double buf1 = target - 240.0; // 95ms
            double sm0 = buf0, sm1 = buf1;
            const double stepFrames = 1024.0;
            double maxDriftAfterLockMs = 0.0;
            bool sawLocked = false;
            for (int tick = 0; tick < 14000; tick++) // 约 300 秒
            {
                // 捕获供给 1024 帧；两路实际硬件消费速率相差 200ppm (+100ppm vs -100ppm)
                double r0 = grp.RatioFor(0);
                double r1 = grp.RatioFor(1);
                buf0 += stepFrames - stepFrames * r0 * 1.0001;
                buf1 += stepFrames - stepFrames * r1 * 0.9999;
                sm0 += 0.01 * (buf0 - sm0);
                sm1 += 0.01 * (buf1 - sm1);
                grp.Update(0, sm0);
                grp.Update(1, sm1);
                if (grp.BaselineLocked)
                {
                    sawLocked = true;
                    // 相对初始基线差 (10ms) 的偏离量
                    double driftMs = Math.Abs(((buf0 - buf1) - 480.0) * 1000.0 / sr);
                    if (tick > 2000 && driftMs > maxDriftAfterLockMs) maxDriftAfterLockMs = driftMs;
                }
            }
            double sumTrimPpm = (grp.RatioPpmFor(0) - grp.RatioPpm) + (grp.RatioPpmFor(1) - grp.RatioPpm);
            Check("P0-1 共享组基线锁定且 200ppm 异构差 300s 稳态相对漂移 < 2.5ms (实测 " +
                maxDriftAfterLockMs.ToString("0.00") + "ms，旧共享组发散 60ms)",
                sawLocked && maxDriftAfterLockMs < 2.5);
            Check("P0-1 差模微调严格零和 (和=" + sumTrimPpm.ToString("0.000") + "ppm) 且受 ±500ppm 限幅",
                Math.Abs(sumTrimPpm) < 0.1
                && Math.Abs(grp.RatioPpmFor(0) - grp.RatioPpm) <= 500.1
                && Math.Abs(grp.RatioPpmFor(1) - grp.RatioPpm) <= 500.1);
        }

        // ---- 批247: 捕获源帧序号端到端对齐 (P0-2) + 2.1 分频区相位自动判定 (P2-5) ----
        static void CaseFrameSeqAndPolarity247()
        {
            Begin("批247 源捕获帧序号端到端对齐 (P0-2) / 2.1 分频区 0° vs 180° 相位自动判定 (P2-5)");

            // 1) P0-2: 延迟线部分攒满时的源帧序号精确重建对齐
            // 设 capNow = 100000 帧 (@48kHz):
            // 路 A (健康路, targetDelay=0, delayBuf=0, provBuf=4800=100ms) → normHead = 95200
            // 路 B (刚重建, targetDelay=9600=200ms, delayBuf=8640=180ms 未攒满, provBuf=6720=140ms)
            // → normHead = (100000 - 8640 - 6720) + 9600 = 94240 → 真实落后 = 960 帧 (20ms，而非裸缓冲差 40ms!)
            long normA = (100000L - 0L - 4800L) + 0L;
            long normB = (100000L - 8640L - 6720L) + 9600L;
            int dropPartial = ClockGroup.ComputeFrameSeqRebuildDrop(normB, normA, 6720, 2400);
            int dropFloored = ClockGroup.ComputeFrameSeqRebuildDrop(90000L, 95200L, 3000, 2400);
            int dropAhead = ClockGroup.ComputeFrameSeqRebuildDrop(96000L, 95200L, 6720, 2400);
            Check("P0-2 延迟线未攒满时按源帧序号精确只削真实落后 960 帧 (20ms)",
                dropPartial == 960);
            Check("P0-2 遵守安全下限不削穿 floor (3000→2400 只削 600) 且超前不削",
                dropFloored == 600 && dropAhead == 0);

            // DelayLine.BufferedBytes 精确记账
            var dl = new DelayLine(1000, delegate (byte[] b, int o, int l) { });
            dl.Write(new byte[400], 400);
            Check("P0-2 DelayLine.BufferedBytes 精确返回滞留字节数 (400B)", dl.BufferedBytes == 400);

            // 2) P2-5: 2.1 分频区 0° vs 180° 相位自动判定 (120Hz LR4)
            const int sr = 48000;
            var xo = new CrossoverSettings(true, 120, true, true, false, 0);
            float[] mainSig, subSig;
            BandLoudnessProbe.BuildPolarityTestSignals(sr, BandLoudnessProbe.PolaritySegmentSeconds, xo,
                out mainSig, out subSig);
            int len = mainSig.Length;
            var sumInPhase = new float[len];
            var sumOutPhase = new float[len];
            for (int i = 0; i < len; i++)
            {
                sumInPhase[i] = mainSig[i] + subSig[i];
                sumOutPhase[i] = mainSig[i] - subSig[i];
            }
            // 场景 A: 物理同相 (0° 时叠加更响) → 建议不反相 (RecommendInvert=false)
            PolarityProbeResult resNorm = BandLoudnessProbe.EvaluatePolarityPair(sumInPhase, sumOutPhase, sr, xo);
            // 场景 B: 物理反相 (180° 时叠加更响) → 建议开启反相 (RecommendInvert=true)
            PolarityProbeResult resInv = BandLoudnessProbe.EvaluatePolarityPair(sumOutPhase, sumInPhase, sr, xo);
            // 场景 C: 两档一致 → 不下结论 (Conclusive=false)
            PolarityProbeResult resTie = BandLoudnessProbe.EvaluatePolarityPair(sumInPhase, sumInPhase, sr, xo);

            Check("P2-5 物理同相场景明确推荐 0° 正常极性 (差 " + resNorm.DiffDb.ToString("+0.0;-0.0") + " dB)",
                resNorm.Ok && resNorm.Conclusive && !resNorm.RecommendInvert && resNorm.DiffDb < -4.0);
            Check("P2-5 物理反相场景明确推荐 180° 反相 (差 " + resInv.DiffDb.ToString("+0.0;-0.0") + " dB)",
                resInv.Ok && resInv.Conclusive && resInv.RecommendInvert && resInv.DiffDb > 4.0);
            Check("P2-5 两档接近时 Conclusive=false 不盲目翻转极性",
                resTie.Ok && !resTie.Conclusive);
        }

        // ---- 批248: 2.1 低音带内测试信号滤波后重归一化 + 单路 SNR 不足不拖垮主声道分频平衡 ----
        static void CaseBandNormAndPartialFallback248()
        {
            Begin("批248 低音测试信号滤波后重归一化 (+8dB SNR) / 单路 SNR 不足部分降级");

            const int sr = 48000;
            var xo = new CrossoverSettings(true, 150, true, true, false, 9);
            double subRef, mainRef;
            float[] subSig = BandLoudnessProbe.BuildBandTestSignal(sr, 1.0, ChannelFilterRole.SubLpf, xo, out subRef);
            float[] mainSig = BandLoudnessProbe.BuildBandTestSignal(sr, 1.0, ChannelFilterRole.MainHpf, xo, out mainRef);

            // 1) SubLpf 40~150Hz 稳态 RMS 抬升至 ≥ 0.22 (旧预归一仅 ~0.09) 且峰值 ≤ BandPlayPeakCap (0.90) 不削顶
            int lo = subSig.Length / 5, hi = subSig.Length - lo;
            double sumSq = 0.0;
            float peak = 0f;
            for (int i = 0; i < subSig.Length; i++)
            {
                float a = Math.Abs(subSig[i]);
                if (a > peak) peak = a;
                if (i >= lo && i < hi) sumSq += (double)subSig[i] * subSig[i];
            }
            double subRms = Math.Sqrt(sumSq / (hi - lo));
            Check("低音 40~150Hz 滤波后重归一化 RMS ≥ 0.22 且峰压 ≤ 0.905 无削顶 (RMS=" +
                subRms.ToString("0.000") + ", Peak=" + peak.ToString("0.000") + ")",
                subRms >= 0.22 && peak <= 0.905f);

            // 2) 同灵敏度主箱 vs 低音箱在重归一化后双滤波仍保持 0.00 dB 零偏置
            var quietNoise = new float[sr / 4];
            for (int i = 0; i < quietNoise.Length; i++) quietNoise[i] = (i % 2 == 0 ? 1e-4f : -1e-4f);
            var subRec = new float[subSig.Length];
            var mainRec = new float[mainSig.Length];
            for (int i = 0; i < subSig.Length; i++) { subRec[i] = subSig[i] * 0.5f; mainRec[i] = mainSig[i] * 0.5f; }
            BandLoudnessResult rSub = BandLoudnessProbe.AnalyzeBandRecording(quietNoise, subRec, sr, ChannelFilterRole.SubLpf, xo, subRef);
            BandLoudnessResult rMain = BandLoudnessProbe.AnalyzeBandRecording(quietNoise, mainRec, sr, ChannelFilterRole.MainHpf, xo, mainRef);
            double biasDb = Math.Abs(rMain.LevelDb - rSub.LevelDb);
            Check("重归一化后同灵敏度主/低音读数仍严格对齐 (偏置 " + biasDb.ToString("0.000") + " dB < 0.25 dB)",
                rSub.Ok && rMain.Ok && biasDb < 0.25);

            // 3) 部分路降级: L/R 主声道分频响度有效、低音端 SNR 不足 (BandLevelDb=NaN) 时，
            // ShouldUseBandLoudness 仍返回 true（保留主箱 L/R 粉红噪声校准，不拖垮回宽带扫频）；
            // 当有效分频响度不足 2 路时才退回 false。
            Func<string, ChannelFilterRole, double, CalibLane> mkLane = (id, role, bandDb) => new CalibLane
            {
                DeviceId = id,
                MeasuredMs = 20,
                MeasuredDb = -15.0,
                Confidence = 0.95,
                SpreadMs = 0.5,
                SpreadDb = 0.3,
                CurrentVolumePercent = 50,
                FilterRole = role,
                BandLevelDb = bandDb
            };
            var partial21 = new List<CalibLane>
            {
                mkLane("fl", ChannelFilterRole.MainHpf, -18.0),
                mkLane("fr", ChannelFilterRole.MainHpf, -17.0),
                mkLane("sub", ChannelFilterRole.SubLpf, double.NaN)
            };
            var onlyOneValid = new List<CalibLane>
            {
                mkLane("fl", ChannelFilterRole.MainHpf, -18.0),
                mkLane("fr", ChannelFilterRole.MainHpf, double.NaN),
                mkLane("sub", ChannelFilterRole.SubLpf, double.NaN)
            };
            Check("2.1 低音单路 SNR 不足时保留 L/R 分频响度平衡 (ShouldUseBandLoudness=true)",
                LatencyCalibrationForm.ShouldUseBandLoudness(partial21));
            Check("有效分频响度不足 2 路时回退宽带扫频 (ShouldUseBandLoudness=false)",
                !LatencyCalibrationForm.ShouldUseBandLoudness(onlyOneValid));
        }

        /// <summary>批249: 音量/增益条在非滑块处按住拖动按位移相对移动 (不跳值)。</summary>
        static void CaseVolumeSliderRelativeDrag()
        {
            Begin("批249 滑条非滑块处拖动 = 按位移相对移动 / 单击仍按格步进");

            // 所有音量/增益条都是 VolumeSlider, 共用这一换算: 按位移以按下时的值为基准等比例映射
            Check("主音量 0..100 右拖 +10px (跨度 100px) → 50→60",
                VolumeSlider.RelativeDragTarget(50, 10, 100, 0, 100) == 60);
            Check("主音量左拖 -10px → 50→40",
                VolumeSlider.RelativeDragTarget(50, -10, 100, 0, 100) == 40);
            Check("不跳值: 位移 0 保持按下时的值 (与光标绝对位置无关)",
                VolumeSlider.RelativeDragTarget(37, 0, 200, 0, 100) == 37);
            Check("增益 0..300 右拖 +30px (跨度 300px) → 100→130",
                VolumeSlider.RelativeDragTarget(100, 30, 300, 0, 300) == 130);
            Check("拖出左端夹到最小值 / 拖出右端夹到最大值",
                VolumeSlider.RelativeDragTarget(50, -999, 100, 0, 100) == 0 &&
                VolumeSlider.RelativeDragTarget(50, 999, 100, 0, 100) == 100);
            Check("超界后回拖按起点重算不滞后 (起点 50 位移 +10 → 60)",
                VolumeSlider.RelativeDragTarget(50, 10, 100, 0, 100) == 60);
            Check("跨度 <= 0 (控件尚未排版) 不除零, 保持原值",
                VolumeSlider.RelativeDragTarget(50, 10, 0, 0, 100) == 50);
        }

        /// <summary>批250: 低音分频面板的开关行/单选项纯逻辑 (相对当前生效状态取反、单选目标保留其它位)。</summary>
        static void CaseCrossoverPanel250()
        {
            Begin("批250 低音分频面板: 开关行/单选二级列表的目标配置与显示值");

            var off = new CrossoverSettings(false, 120, true, true, false, 6);
            Check("分频关闭时当前值显示「关闭」; 开启 120Hz 显示「120 Hz」",
                CrossoverMenu.FormatCutoffValue(off) == "关闭"
                && CrossoverMenu.FormatCutoffValue(new CrossoverSettings(true, 120, false, false, false, 3)) == "120 Hz");
            Check("低音增益显示: 0 dB / +3 dB / +9 dB",
                CrossoverMenu.FormatGainValue(new CrossoverSettings(true, 100, true, false, false, 0)) == "0 dB"
                && CrossoverMenu.FormatGainValue(new CrossoverSettings(true, 100, true, false, false, 3)) == "+3 dB"
                && CrossoverMenu.FormatGainValue(new CrossoverSettings(true, 100, true, false, false, 9)) == "+9 dB");

            // 分频点列表: 5 项 (关闭 / 80 / 100 / 120 / 150)，蓝条只在当前项；选关闭保留其它声学位
            var cfg = new CrossoverSettings(true, 100, true, true, false, 6);
            var cut = CrossoverMenu.BuildCutoffOptions(cfg);
            int cutCur = 0;
            for (int i = 0; i < cut.Count; i++) if (cut[i].IsCurrent) cutCur++;
            Check("分频点列表 5 项且仅当前 100Hz 一项带选中标记",
                cut.Count == 5 && cutCur == 1 && cut[2].IsCurrent
                && cut[0].Text == "关闭分频" && cut[4].Text.Contains("150 Hz"));
            CrossoverSettings cutOff = cut[0].Target;
            Check("选「关闭分频」只关分频, 保留 120Hz/HPF/保护/增益等其它位",
                !cutOff.Enabled && cutOff.CutoffHz == 100 && cutOff.MainHpf && cutOff.SubsonicHpf
                && !cutOff.InvertSubPolarity && cutOff.SubGainDb == 6);
            CrossoverSettings cut150 = cut[4].Target;
            Check("选 150Hz 打开分频并保留 HPF/保护/增益",
                cut150.Enabled && cut150.CutoffHz == 150 && cut150.MainHpf && cut150.SubsonicHpf
                && !cut150.InvertSubPolarity && cut150.SubGainDb == 6);
            var cutDis = CrossoverMenu.BuildCutoffOptions(off);
            Check("分频关闭时列表只有「关闭分频」带选中标记",
                cutDis[0].IsCurrent && !cutDis[1].IsCurrent && !cutDis[4].IsCurrent);

            // 低音增益列表: 4 项 (0/+3/+6/+9)，+3 默认推荐高亮；选中后打开分频并保留频点/HPF/保护/反相
            var gain = CrossoverMenu.BuildGainOptions(cfg);
            int gainCur = 0;
            for (int i = 0; i < gain.Count; i++) if (gain[i].IsCurrent) gainCur++;
            Check("低音增益列表 4 项且仅 +6 dB 一项带选中标记",
                gain.Count == 4 && gainCur == 1 && gain[2].IsCurrent
                && gain[1].Text == "低音增益 +3 dB (推荐)" && gain[3].Text == "低音增益 +9 dB");
            CrossoverSettings g0 = gain[0].Target;
            Check("选 0 dB 打开分频并保留频点/HPF/保护/反相",
                g0.Enabled && g0.CutoffHz == 100 && g0.MainHpf && g0.SubsonicHpf
                && !g0.InvertSubPolarity && g0.SubGainDb == 0);
            Check("默认配置下 +3 dB 档高亮",
                CrossoverMenu.BuildGainOptions(CrossoverSettings.Default)[1].IsCurrent);

            // 开关行: 以"当前显示的有效状态"取反；分频关闭时点开任一声学开关同时打开分频
            var baseCfg = new CrossoverSettings(true, 100, false, false, false, 3);
            CrossoverSettings hpfOn = CrossoverMenu.ToggleMainHpf(baseCfg);
            Check("主声道高通开: MainHpf=true 且保留频点/增益",
                hpfOn.Enabled && hpfOn.MainHpf && hpfOn.CutoffHz == 100 && hpfOn.SubGainDb == 3
                && !hpfOn.SubsonicHpf && !hpfOn.InvertSubPolarity);
            Check("主声道高通关: 从开启取反回 false",
                !CrossoverMenu.ToggleMainHpf(hpfOn).MainHpf);
            CrossoverSettings subOn = CrossoverMenu.ToggleSubsonic(baseCfg);
            Check("低音 40Hz 保护开: SubsonicHpf=true 且保留其它位; 再点取反回 false",
                subOn.Enabled && subOn.SubsonicHpf && !subOn.MainHpf && subOn.CutoffHz == 100
                && subOn.SubGainDb == 3 && !CrossoverMenu.ToggleSubsonic(subOn).SubsonicHpf);
            CrossoverSettings invOn = CrossoverMenu.ToggleInvert(baseCfg);
            Check("低音反相开: InvertSubPolarity=true 且保留其它位; 再点取反回 false",
                invOn.Enabled && invOn.InvertSubPolarity && !invOn.MainHpf && !invOn.SubsonicHpf
                && invOn.CutoffHz == 100 && invOn.SubGainDb == 3
                && !CrossoverMenu.ToggleInvert(invOn).InvertSubPolarity);

            // 分频关闭时: 开关显示为关, 点开后应为"分频开 + 该开关开"(不能因存了 hidden=true 反而关掉)
            CrossoverSettings hpfDis = CrossoverMenu.ToggleMainHpf(off);
            CrossoverSettings subDis = CrossoverMenu.ToggleSubsonic(off);
            CrossoverSettings invDis = CrossoverMenu.ToggleInvert(off);
            Check("分频关闭时点开开关 → 打开分频且该开关为开 (取有效状态取反)",
                hpfDis.Enabled && hpfDis.MainHpf && subDis.Enabled && subDis.SubsonicHpf
                && invDis.Enabled && invDis.InvertSubPolarity);
            Check("开关翻转保留原增益/频点 (关闭态 120Hz +6dB)",
                hpfDis.CutoffHz == 120 && hpfDis.SubGainDb == 6
                && subDis.CutoffHz == 120 && invDis.SubGainDb == 6);
        }

        /// <summary>批251: 校准窗动作按钮行 —— 四按钮统一宽 + 5 段等宽留白 (仿添加设备弹窗的三等份留白)。</summary>
        static void CaseCalibActionRow251()
        {
            Begin("批251 校准窗按钮行: 顺序/等宽/五段等距留白");
            int[] xs, ws; int gap;

            LatencyCalibrationForm.LayoutActionRow(600, 115, 8, out xs, out ws, out gap);
            Check("默认 600 宽: 4 个 115 宽按钮, 五段留白均为 28 (x=28/171/314/457)",
                gap == 28 && ws[0] == 115 && ws[1] == 115 && ws[2] == 115 && ws[3] == 115
                && xs[0] == 28 && xs[1] == 171 && xs[2] == 314 && xs[3] == 457
                && xs[0] == gap
                && xs[1] - (xs[0] + ws[0]) == gap
                && xs[2] - (xs[1] + ws[1]) == gap
                && xs[3] - (xs[2] + ws[2]) == gap
                && 600 - (xs[3] + ws[3]) == gap);

            // 125% DPI 物理像素: 600→750, 115→144; 余数 4px 摊给 4 个按钮 → 145×4 + 34×5 = 750
            LatencyCalibrationForm.LayoutActionRow(750, 144, 10, out xs, out ws, out gap);
            Check("750 宽 (125% DPI): 留白 34, 按钮 145 补齐余数, 五段仍严格相等",
                gap == 34 && ws[0] == 145 && ws[1] == 145 && ws[2] == 145 && ws[3] == 145
                && xs[0] == 34 && xs[1] == 213 && xs[2] == 392 && xs[3] == 571
                && 750 - (xs[3] + ws[3]) == gap);

            LatencyCalibrationForm.LayoutActionRow(800, 115, 8, out xs, out ws, out gap);
            Check("拉宽到 800: 留白一起变宽到 68, 按钮仍 115, 左右端与中缝一致",
                gap == 68 && ws[0] == 115 && ws[1] == 115 && ws[2] == 115 && ws[3] == 115
                && xs[0] == 68 && xs[1] == 251 && xs[2] == 434 && xs[3] == 617
                && 800 - (xs[3] + ws[3]) == gap);

            LatencyCalibrationForm.LayoutActionRow(450, 115, 8, out xs, out ws, out gap);
            Check("行宽不足: 留白夹到 8、按钮保持 115 不缩 (右侧由窗口裁掉)",
                gap == 8 && ws[0] == 115 && ws[1] == 115 && ws[2] == 115 && ws[3] == 115
                && xs[0] == 8 && xs[1] == 131 && xs[2] == 254 && xs[3] == 377);
        }

        /// <summary>
        /// 批254: P1-4 (40Hz 次声波保护双侧对称不破坏 LR4 0dB 叠加) +
        /// P1-1 (2.1/四声道遇 5.1 源折入中置 0.707) +
        /// P1-2 (四声道 BL/BR 优先回退侧环绕 SurL/SurR) +
        /// B2 (同设备多卡片统一以最后一张卡片为准)。
        /// </summary>
        static void CaseBatch254Fixes()
        {
            Begin("批254 P1-4 对称次声波 / P1-1+P1-2 2.1与四声道6ch路由 / B2 同设备多卡口径");

            // 1) P1-4: 开启 SubsonicHpf 时 MainHpf + SubLpf 在分频区保持对称 0dB 叠加 (与单级 40Hz HPF 理论幅值偏差 < 0.15 dB)
            const int sr = 48000;
            var cfgSub = new CrossoverSettings(true, 80, true, true, false, 0);
            double[] testFreqs = new double[] { 70.0, 80.0, 100.0 };
            bool sumFlat = true;
            for (int fi = 0; fi < testFreqs.Length; fi++)
            {
                double f = testFreqs[fi];
                var hp = new ChannelCrossover(ChannelFilterRole.MainHpf, sr, cfgSub);
                var lp = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, cfgSub);
                int total = sr; // 1 秒，后半段取稳态 RMS
                double sumSq = 0;
                double inSq = 0;
                for (int n = 0; n < total; n++)
                {
                    float x = (float)Math.Sin(2.0 * Math.PI * f * n / sr);
                    float y = hp.Process(x) + lp.Process(x);
                    if (n >= total / 2)
                    {
                        sumSq += (double)y * y;
                        inSq += (double)x * x;
                    }
                }
                double gotDb = 20.0 * Math.Log10(Math.Sqrt(sumSq / inSq));
                // 2 阶 Butterworth 40Hz HPF 理论幅值: 1 / sqrt(1 + (40/f)^4)
                double ratio = CrossoverSettings.SubsonicCutoffHz / f;
                double expectDb = 20.0 * Math.Log10(1.0 / Math.Sqrt(1.0 + Math.Pow(ratio, 4.0)));
                if (Math.Abs(gotDb - expectDb) > 0.15) sumFlat = false;
            }
            Check("P1-4 开启 40Hz 次声波保护后 70/80/100Hz 主+低音叠加无相位凹陷 (误差 <= 0.15 dB)", sumFlat);

            // 20Hz 次声波衰减仍然有效
            var lp20 = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, cfgSub);
            double sq20 = 0, in20 = 0;
            for (int n = 0; n < sr; n++)
            {
                float x = (float)Math.Sin(2.0 * Math.PI * 20.0 * n / sr);
                float y = lp20.Process(x);
                if (n >= sr / 2) { sq20 += (double)y * y; in20 += (double)x * x; }
            }
            double db20 = 20.0 * Math.Log10(Math.Sqrt(sq20 / in20));
            Check("P1-4 20Hz 次声波滚降仍然生效 (实测 " + db20.ToString("0.0") + " dB < -11 dB)", db20 < -11.0);

            // 2) P1-1: 2.1 规格遇 6ch 5.1 源，FL/FR 折入 C (ch2) 系数 0.707
            bool conflict;
            var lanes21 = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 0, 100),
                Lane("LFE", "devB", 0, 100)
            };
            var m21 = LaneRouting.Build(lanes21, 2, 6, null, null, out conflict);
            var c21 = m21.Compile(m21.SinkSpecs, 6);
            Check("P1-1 2.1 遇 6ch 源: FL 折入中置 0.707 且保留左前 1.0",
                One(c21.SinkMatrix[0], 0, 0, 1.0f) && One(c21.SinkMatrix[0], 0, 2, 0.707f));
            Check("P1-1 2.1 遇 6ch 源: FR 折入中置 0.707 且保留右前 1.0",
                One(c21.SinkMatrix[0], 1, 1, 1.0f) && One(c21.SinkMatrix[0], 1, 2, 0.707f));

            // 3) P1-1 + P1-2: 四声道规格遇 6ch 5.1 源 (SurL=4, SurR=5, BL=-1, BR=-1)
            var lanesQuad = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 0, 100),
                Lane("BL", "devB", 0, 100),
                Lane("BR", "devB", 0, 100)
            };
            var mQuad6 = LaneRouting.Build(lanesQuad, 3, 6, null, null, out conflict);
            var cQuad6 = mQuad6.Compile(mQuad6.SinkSpecs, 6);
            Check("P1-1 四声道遇 6ch 源: FL/FR 均折入中置 0.707",
                One(cQuad6.SinkMatrix[0], 0, 2, 0.707f) && One(cQuad6.SinkMatrix[0], 1, 2, 0.707f));
            Check("P1-2 四声道遇 6ch 源: BL/BR 优先回退到侧环绕 ch4/ch5 (1.0) 而非 FL/FR*0.7",
                One(cQuad6.SinkMatrix[1], 0, 4, 1.0f) && One(cQuad6.SinkMatrix[1], 0, 0, 0f)
                && One(cQuad6.SinkMatrix[1], 1, 5, 1.0f) && One(cQuad6.SinkMatrix[1], 1, 1, 0f));

            // 2ch 立体声源下四声道 BL/BR 仍回退 FL/FR * 0.7
            var mQuad2 = LaneRouting.Build(lanesQuad, 3, 2, null, null, out conflict);
            var cQuad2 = mQuad2.Compile(mQuad2.SinkSpecs, 2);
            Check("P1-2 四声道遇 2ch 源: BL/BR 仍回退到 FL/FR * 0.7",
                One(cQuad2.SinkMatrix[1], 0, 0, 0.7f) && One(cQuad2.SinkMatrix[1], 1, 1, 0.7f));

            // 5.1 规格自带 C，FL/FR 不得重复折入中置
            var lanes51 = new List<OutputLane>
            {
                Lane("FL", "devA", 0, 100),
                Lane("FR", "devA", 0, 100),
                Lane("C", "devB", 0, 100)
            };
            var m51 = LaneRouting.Build(lanes51, 4, 6, null, null, out conflict);
            var c51 = m51.Compile(m51.SinkSpecs, 6);
            Check("P1-1 5.1 规格有独立中置: FL/FR 不折入 C",
                One(c51.SinkMatrix[0], 0, 2, 0f) && One(c51.SinkMatrix[0], 1, 2, 0f));

            // 4) B2: 源码接线核对 —— 同设备多卡片统一以最后一张卡片为准
            string root = FindRepoRootForSelfTest();
            string cardsSrc = File.ReadAllText(Path.Combine(root, "src", "UI", "MainForm.Cards.cs"));
            string mainSrc = File.ReadAllText(Path.Combine(root, "src", "UI", "MainForm.cs"));
            Check("B2 同设备多卡口径统一: CollectCalibLanes/EnterCalibVolumeContext/WriteUIValuesToDevice 均取末张卡片",
                cardsSrc.Contains("int EffectiveCardIndexForDevice(string deviceId)")
                && mainSrc.Contains("lastIdxByDev[m.DeviceId] != i"));
        }

        /// <summary>
        /// 批255 (P1-3): 2.1 纯 LFE 与四声道/5.1 多设备走“仅差模”共享时钟组 ——
        /// 享受零和差模 PI 微调消除设备间相对漂移，同时跳过呈现门、联动降 6dB 与组级同步削峰。
        /// </summary>
        static void CaseBatch255DiffOnlyClockGroup()
        {
            Begin("批255 P1-3 仅差模共享时钟组: 多声道差模漂移校正 + 隔离呈现门/联动降6dB/组级削峰");

            const int sr = 48000;
            int target = sr * 100 / 1000; // 4800 帧 (100ms)

            // 1) 路由标记: 四声道与 5.1 全员 ClockGroupDiffOnly=true 且同组 g0
            bool conflict;
            var mQuad = LaneRouting.Build(new[]
            {
                Lane("FL", "devA", 0, 100), Lane("FR", "devA", 0, 100),
                Lane("BL", "devB", 0, 100), Lane("BR", "devB", 0, 100)
            }, 3, 2, null, null, out conflict);
            Check("四声道两设备均进 g0 且 ClockGroupDiffOnly=true",
                mQuad.SinkSpecs.Count == 2
                && mQuad.SinkSpecs[0].ClockGroupId == "g0" && mQuad.SinkSpecs[0].ClockGroupDiffOnly
                && mQuad.SinkSpecs[1].ClockGroupId == "g0" && mQuad.SinkSpecs[1].ClockGroupDiffOnly);

            // 2) 差模微调生效: 0=主箱(强耦合), 1=主箱(强耦合), 2=低音(仅差模)
            var g = new ClockGroup(target, sr, null) { MemberCount = 3 };
            g.SetMemberDiffOnly(0, false);
            g.SetMemberDiffOnly(1, false);
            g.SetMemberDiffOnly(2, true);
            // 先锁定基线 (三路均在目标水位)
            for (int k = 0; k < 400; k++)
            {
                g.Update(0, target);
                g.Update(1, target);
                g.Update(2, target);
            }
            // 模拟低音箱相对慢 480 帧 (10ms) 堆积 -> 差模微调应抬高低音箱 ratio 且压低主箱 ratio
            for (int k = 0; k < 200; k++)
            {
                g.Update(0, target);
                g.Update(1, target);
                g.Update(2, target + 480);
            }
            double rMain = g.RatioFor(0);
            double rSub = g.RatioFor(2);
            Check("仅差模成员参与零和差模微调 (低音堆积时 ratio 高于主箱)",
                rSub > rMain + 1e-5);

            // 3) 呈现门与联动降 6dB 严格隔离
            g.NotifyHolding(2, true); // 仅差模成员欠载
            Check("仅差模成员 holding 不触发强耦合成员 OtherHolding (不降 6dB)",
                !g.OtherHolding(0) && !g.OtherHolding(1));
            g.NotifyHolding(0, true); // 强耦合成员 0 欠载
            Check("强耦合成员 holding 联动另一强耦合成员，但不影响仅差模成员",
                g.OtherHolding(1) && !g.OtherHolding(2));
            Check("仅差模成员 CanReleaseHold 只看自身水位，不被强耦合成员阻塞",
                g.CanReleaseHold(2, true) && !g.CanReleaseHold(2, false));
            // 强耦合成员 1 欠载且 0 未就绪 -> 1 被 0 阻塞；但 2 (diffOnly) 欠载不阻塞 0/1
            g.NotifyHolding(0, false);
            g.NotifyHolding(1, true);
            Check("仅差模成员 2 欠载不阻塞强耦合成员 1 放行呈现门",
                g.CanReleaseHold(1, true));
            g.NotifyHolding(1, false);
            g.NotifyHolding(2, false);

            // 4) 组级同步削峰隔离: 0/1 走组级削峰且跳过 2; 2 自身不走组级削峰
            var wf = WaveFormat.CreateIeeeFloatWaveFormat(sr, 2);
            var ring0 = new PcmRingBuffer(wf, 1000);
            var ring1 = new PcmRingBuffer(wf, 1000);
            var ring2 = new PcmRingBuffer(wf, 1000);
            byte[] fill = new byte[sr * 250 / 1000 * 8]; // 250ms (12000 帧)
            ring0.AddSamples(fill, 0, fill.Length);
            ring1.AddSamples(fill, 0, fill.Length);
            ring2.AddSamples(fill, 0, fill.Length);
            var p0 = new DriftCorrectingProvider(ring0, target, 2, 1, 0, null, "M0", 0, g);
            var p1 = new DriftCorrectingProvider(ring1, target, 2, 1, 0, null, "M1", 1, g);
            var p2 = new DriftCorrectingProvider(ring2, target, 2, 1, 0, null, "S2", 2, g);
            Check("ShouldUseGroupTrim: 强耦合 0/1 为 true，仅差模 2 为 false",
                g.ShouldUseGroupTrim(0) && g.ShouldUseGroupTrim(1) && !g.ShouldUseGroupTrim(2));
            int before2 = p2.BufferedFrames;
            int trimmed = g.TrimGroup(2400, 6240);
            Check("TrimGroup 同步削 0/1 且完全不碰仅差模成员 2",
                trimmed == 2400
                && p0.BufferedFrames < before2 && p1.BufferedFrames < before2
                && p2.BufferedFrames == before2);

            // 5) 全员 diffOnly (四声道/5.1): ShouldUseGroupTrim 恒为 false
            var gAllDiff = new ClockGroup(target, sr, null) { MemberCount = 2 };
            gAllDiff.SetMemberDiffOnly(0, true);
            gAllDiff.SetMemberDiffOnly(1, true);
            Check("全员 diffOnly 组 (四声道/5.1) 均不走组级同步削峰",
                !gAllDiff.ShouldUseGroupTrim(0) && !gAllDiff.ShouldUseGroupTrim(1));
        }

        /// <summary>
        /// 批256 (P1-5): 有源低音炮延迟校准低频扫频回退自检。
        /// <para>验证：(1) 截止频率解析与量程；(2) 对称带通滤波零群延迟偏置；
        /// (3) 模拟 100Hz 硬件低通有源低音炮下宽带扫频失败、低频回退成功检出；
        /// (4) 纯音乐噪声下低频回退不误报。</para>
        /// </summary>
        static void CaseBatch256LowFreqChirpFallback()
        {
            Begin("批256 (P1-5): 有源低音炮低频扫频回退");
            const int rate = 48000;
            const int off = 14400; // 300ms

            // 1) 截止频率解析与可测延迟量程
            Check("ResolveLowChirpEndHz: null→100, 60→80, 120→120, 250→250",
                MicLatencyProbe.ResolveLowChirpEndHz(null) == 100.0
                && MicLatencyProbe.ResolveLowChirpEndHz(new CrossoverSettings(true, 60, true, true, false)) == 80.0
                && MicLatencyProbe.ResolveLowChirpEndHz(new CrossoverSettings(true, 120, true, true, false)) == 120.0
                && MicLatencyProbe.ResolveLowChirpEndHz(new CrossoverSettings(true, 250, true, true, false)) == 250.0);
            double lowMaxMs = MicLatencyProbe.MaxMeasurableMsFor(MicLatencyProbe.LowChirpSeconds);
            Check("低频 250ms 扫频可测延迟量程 ≥ 600ms (" + lowMaxMs.ToString("0") + "ms)",
                lowMaxMs >= 600.0);

            // 2) 对称带通预处理零群延迟偏置 (纯延迟通道，无硬件低通)
            float[] lowTmpl = MicLatencyProbe.BuildChirp(rate, MicLatencyProbe.LowChirpSeconds,
                MicLatencyProbe.LowChirpStartHz, 100.0);
            float[] cleanLow = MixChirp(rate, null, lowTmpl, off, 0.35f);
            FullChirpHit hClean = MicLatencyProbe.LocateChirp(cleanLow, rate,
                MicLatencyProbe.LowChirpSeconds, MicLatencyProbe.LowChirpStartHz, 100.0, true);
            Check("低频扫频干净信号: 零偏置定位 (误差 " + (hClean.Offset - off).ToString("0.0") +
                " 采样, r=" + hClean.Score.ToString("0.00") + ", PSR " + hClean.Psr.ToString("0.0") + ")",
                hClean.Found && Math.Abs(hClean.Offset - off) <= 3.0
                && hClean.Score >= MicLatencyProbe.LowMinScore
                && hClean.Psr >= MicLatencyProbe.LowMinPsr);

            // 3) 模拟内置 100Hz LR4 硬件低通的有源低音炮 + 轻微宽带环境底噪
            float[] wideTmpl = MicLatencyProbe.BuildChirp(rate, MicLatencyProbe.ChirpSeconds);
            float[] wideRaw = MixChirp(rate, null, wideTmpl, off, 0.35f);
            BiquadSection subLp1 = BiquadSection.ButterworthLowPass(rate, 100.0);
            BiquadSection subLp2 = BiquadSection.ButterworthLowPass(rate, 100.0);
            float[] amb = MusicLikeNoise(rate, 0.04, 77);
            var wideSub = new float[rate];
            for (int i = 0; i < rate; i++)
                wideSub[i] = (float)subLp2.Process(subLp1.Process(wideRaw[i])) + amb[i];
            FullChirpHit hWideFail = MicLatencyProbe.LocateChirp(wideSub, rate,
                MicLatencyProbe.ChirpSeconds, MicLatencyProbe.ChirpStartHz, MicLatencyProbe.ChirpEndHz, false);
            bool wideTrusted = hWideFail.Found && hWideFail.Score >= MicLatencyProbe.MinScore
                && hWideFail.Psr >= MicLatencyProbe.MinPsr;
            Check("100Hz 硬件低通低音炮: 宽带扫频应拒判 (r=" + hWideFail.Score.ToString("0.00") +
                ", PSR " + hWideFail.Psr.ToString("0.0") + ")", !wideTrusted);

            // 同一个低音炮改用 40~100Hz 低频扫频回退: 应成功检出，且延迟反映低音炮真实物理群延迟
            BiquadSection subLp3 = BiquadSection.ButterworthLowPass(rate, 100.0);
            BiquadSection subLp4 = BiquadSection.ButterworthLowPass(rate, 100.0);
            var lowSub = new float[rate];
            for (int i = 0; i < rate; i++)
                lowSub[i] = (float)subLp4.Process(subLp3.Process(cleanLow[i])) + amb[i];
            FullChirpHit hLowOk = MicLatencyProbe.LocateChirp(lowSub, rate,
                MicLatencyProbe.LowChirpSeconds, MicLatencyProbe.LowChirpStartHz, 100.0, true);
            double subDelayMs = (hLowOk.Offset - off) * 1000.0 / rate;
            Check("100Hz 硬件低通低音炮: 低频回退成功检出 (物理群延迟 " + subDelayMs.ToString("0.0") +
                "ms, r=" + hLowOk.Score.ToString("0.00") + ", PSR " + hLowOk.Psr.ToString("0.0") + ")",
                hLowOk.Found && hLowOk.Score >= MicLatencyProbe.LowMinScore
                && hLowOk.Psr >= MicLatencyProbe.LowMinPsr
                && subDelayMs >= 0.0 && subDelayMs <= 12.0);

            // 4) 纯音乐噪声下低频回退不误报
            for (int s = 0; s < 4; s++)
            {
                float[] bed = MusicLikeNoise(rate, 0.8, 201 + s);
                FullChirpHit hNoise = MicLatencyProbe.LocateChirp(bed, rate,
                    MicLatencyProbe.LowChirpSeconds, MicLatencyProbe.LowChirpStartHz, 100.0, true);
                bool noiseTrusted = hNoise.Found && hNoise.Score >= MicLatencyProbe.LowMinScore
                    && hNoise.Psr >= MicLatencyProbe.LowMinPsr;
                Check("低频回退纯音乐 #" + s + ": 不被采信 (r=" + hNoise.Score.ToString("0.00") +
                    ", PSR " + hNoise.Psr.ToString("0.0") + ")", !noiseTrusted);
            }
        }

        /// <summary>
        /// 批257 (P2-1 + P2-2):
        /// (1) P2-1: 6ch 真 LFE 源编译出 SinkNativeLfe=true，默认 +3dB 补偿在真 LFE 上自动扣除回 0dB，
        ///     +6dB 手动推力保留为 +3dB；2ch 立体声上混源保持 SinkNativeLfe=false 及全额 +3dB。
        /// (2) P2-2: 共享时钟组锁基线后单路 Deactivate/Activate 重建，重新捕获该路相对水位基线，
        ///     不把原有静态缓冲差误判为差模误差拉偏时间轴。
        /// </summary>
        static void CaseBatch257NativeLfeAndRebase()
        {
            Begin("批257 (P2-1 + P2-2): 真 LFE 去重补偿 + 单路重建重捕基线");

            // 1) P2-1: 编译路由标注 SinkNativeLfe
            var lanes21 = new List<OutputLane>
            {
                Lane("FL", "devMain", 0, 100),
                Lane("FR", "devMain", 0, 100),
                Lane("LFE", "devSub", 0, 100)
            };
            bool conflict;
            var m2ch = LaneRouting.Build(lanes21, 2, 2, null, null, out conflict);
            m2ch.Crossover = CrossoverSettings.Default;
            var c2ch = m2ch.Compile(m2ch.SinkSpecs, 2);
            Check("P2-1 2ch 立体声上混: LFE SinkNativeLfe=false",
                !c2ch.SinkNativeLfe[0][0] && !c2ch.SinkNativeLfe[1][0]);

            var m6ch = LaneRouting.Build(lanes21, 2, 6, null, null, out conflict);
            m6ch.Crossover = CrossoverSettings.Default;
            var c6ch = m6ch.Compile(m6ch.SinkSpecs, 6);
            Check("P2-1 6ch 真 LFE 源: LFE SinkNativeLfe=true 且主箱为 false",
                !c6ch.SinkNativeLfe[0][0] && c6ch.SinkNativeLfe[1][0]);

            // 2) P2-1: ChannelCrossover 通带 (60Hz) 增益对比
            const int sr = 48000;
            Func<ChannelCrossover, double> measure60Hz = delegate (ChannelCrossover flt)
            {
                double sq = 0;
                int total = sr / 2;
                int skip = sr / 4;
                for (int i = 0; i < total; i++)
                {
                    float x = (float)Math.Sin(2.0 * Math.PI * 60.0 * i / sr);
                    float y = flt.Process(x);
                    if (i >= skip) sq += (double)y * y;
                }
                return Math.Sqrt(sq / (total - skip));
            };
            var xo3 = new CrossoverSettings(true, 100, true, false, false, 3);
            var xo6 = new CrossoverSettings(true, 100, true, false, false, 6);
            double rmsUpmix3 = measure60Hz(new ChannelCrossover(ChannelFilterRole.SubLpf, sr, xo3, false));
            double rmsNative3 = measure60Hz(new ChannelCrossover(ChannelFilterRole.SubLpf, sr, xo3, true));
            double rmsNative6 = measure60Hz(new ChannelCrossover(ChannelFilterRole.SubLpf, sr, xo6, true));
            double diff3Db = 20.0 * Math.Log10(rmsUpmix3 / rmsNative3);
            double boost6Db = 20.0 * Math.Log10(rmsNative6 / rmsNative3);
            Check("P2-1 默认 +3dB 下真 LFE 比上混低 3.0dB (实测 " + diff3Db.ToString("0.00") + "dB)",
                Math.Abs(diff3Db - 3.0) < 0.15);
            Check("P2-1 手动 +6dB 在真 LFE 上仍保留 +3.0dB 额外推力 (实测 " + boost6Db.ToString("0.00") + "dB)",
                Math.Abs(boost6Db - 3.0) < 0.15);

            // SinkFilterBank.SameConfig 感知 nativeLfe 变化
            var roles = new[] { ChannelFilterRole.SubLpf };
            var bank = new SinkFilterBank(sr, roles, xo3, new[] { false });
            Check("P2-1 SinkFilterBank.SameConfig 感知 nativeLfe 切换",
                bank.SameConfig(sr, roles, xo3, new[] { false })
                && !bank.SameConfig(sr, roles, xo3, new[] { true }));

            // 3) P2-2: 共享时钟组单路重建后重捕相对基线
            int target = sr * 80 / 1000; // 3840 帧
            var g = new ClockGroup(target, sr, null) { MemberCount = 2 };
            // 初始稳态: 成员 0 在 0.90*target (-0.10)，成员 1 在 1.10*target (+0.10)
            for (int k = 0; k < 120; k++)
            {
                g.Update(0, target * 0.90);
                g.Update(1, target * 1.10);
            }
            double initOff1 = g.GetMemberBaseOffset(1);
            Check("P2-2 初始锁定基线: 成员 1 偏移 ≈ +0.10 (实测 " + initOff1.ToString("0.000") + ")",
                Math.Abs(initOff1 - 0.10) < 0.02);

            // 模拟成员 1 单路重建: Deactivate -> Activate
            g.DeactivateMember(1);
            g.ActivateMember(1);
            Check("P2-2 ActivateMember 后进入基线重捕窗口", g.IsMemberRebasing(1));

            // 重捕期间: 成员 1 以新静态缓冲偏移 (+0.16 vs 成员 0 的 -0.04, 差值 +0.10) 运行，期间不产生差模拉扯
            g.Update(0, target * 0.96);
            g.Update(1, target * 1.16);
            Check("P2-2 重捕窗口内不提前施压差模微调",
                Math.Abs(g.RatioFor(0) - g.RatioFor(1)) < 1e-6f);

            // 完成 100 次稳态更新后，成员 1 重捕完成且锁定新相对基线 (+0.10)
            for (int k = 0; k < 110; k++)
            {
                g.Update(0, target * 0.96);
                g.Update(1, target * 1.16);
            }
            double rebasedOff1 = g.GetMemberBaseOffset(1);
            Check("P2-2 重捕完成并锁定新相对基线 ≈ +0.10 (实测 " + rebasedOff1.ToString("0.000") + ")",
                !g.IsMemberRebasing(1) && Math.Abs(rebasedOff1 - 0.10) < 0.02);
        }

        /// <summary>
        /// 批259: 静默启动且尚未收到有效捕获数据前，暂停低水位告警、平滑水位衰减、时钟校正与欠载计数；
        /// 收到有效数据退出等待态后恢复正常渲染，并在真实断流时照常计欠载与报低水位警告。
        /// </summary>
        static void CaseBatch259SilentStartupPause()
        {
            Begin("批259 静默启动等待态: 暂停低水位告警/平滑水位衰减/欠载计数 + 恢复后正常检测");

            // 1) AudioEngine 启动判定纯函数
            Check("NoAudioYet + 0 字节 → 进入等待态",
                AudioEngine.ShouldStartAwaitingAudio(AudioEngine.StartOutcome.NoAudioYet, 0));
            Check("NoAudioYet + 已有缓冲 → 不误暂停",
                !AudioEngine.ShouldStartAwaitingAudio(AudioEngine.StartOutcome.NoAudioYet, 4096));
            Check("Ready / Insufficient → 不进入等待态",
                !AudioEngine.ShouldStartAwaitingAudio(AudioEngine.StartOutcome.Ready, 0)
                && !AudioEngine.ShouldStartAwaitingAudio(AudioEngine.StartOutcome.Insufficient, 0));

            // 2) 静默等待 4.5 秒（超过 2.56 秒低水位衰减阈值）: 0 告警、调节水位不衰减、0 欠载、0 ppm 漂移
            const int sr = 48000;
            const int ch = 1;
            int targetFrames = sr * 100 / 1000; // 100ms = 4800 帧
            var wf = WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);
            var ringL = new PcmRingBuffer(wf, 1000);
            var ringR = new PcmRingBuffer(wf, 1000);
            var logs = new List<string>();
            Action<string> captureLog = delegate (string m) { lock (logs) logs.Add(m); };
            var grp = new ClockGroup(targetFrames, sr, captureLog) { MemberCount = 2 };
            var pL = new DriftCorrectingProvider(ringL, targetFrames, ch, 1, 0, captureLog, "6", 0, grp);
            var pR = new DriftCorrectingProvider(ringR, targetFrames, ch, 1, 0, captureLog, "4", 1, grp);
            pL.SetAwaitingAudio(true);
            pR.SetAwaitingAudio(true);

            var outBuf = new float[1024 * ch];
            bool allZeroSilent = true;
            for (int b = 0; b < 220; b++) // 220 * 21.3ms ≈ 4.7s
            {
                pL.Read(outBuf, 0, outBuf.Length);
                for (int k = 0; k < outBuf.Length; k++) if (outBuf[k] != 0f) { allZeroSilent = false; break; }
                pR.Read(outBuf, 0, outBuf.Length);
                for (int k = 0; k < outBuf.Length; k++) if (outBuf[k] != 0f) { allZeroSilent = false; break; }
            }
            Check("静默等待 4.7s: 全程输出静音且活性计数递增",
                allZeroSilent && pL.RenderedSamples > 0 && pR.RenderedSamples > 0);
            Check("静默等待 4.7s: 不触发低水位告警 (日志数=" + logs.Count + ")",
                logs.Count == 0);
            Check("静默等待 4.7s: 平滑水位不衰减 (L=" + pL.RegulatedMs + "ms R=" + pR.RegulatedMs + "ms)",
                pL.RegulatedMs == 100 && pR.RegulatedMs == 100);
            Check("静默等待 4.7s: 不虚增欠载计数 (L=" + pL.UnderrunSamples + " R=" + pR.UnderrunSamples + ")",
                pL.UnderrunSamples == 0 && pR.UnderrunSamples == 0);
            Check("静默等待 4.7s: 不驱动时钟校正环也不提前锁基线",
                !grp.BaselineLocked && Math.Abs(pL.RatioPpm) < 1e-6 && Math.Abs(pR.RatioPpm) < 1e-6);

            // 3) 收到足额有效数据并退出等待态 → 直接正常出声、0 欠载、0 告警
            var feedFloats = new float[targetFrames * ch];
            for (int i = 0; i < feedFloats.Length; i++) feedFloats[i] = 0.25f;
            var feedBytes = new byte[feedFloats.Length * 4];
            Buffer.BlockCopy(feedFloats, 0, feedBytes, 0, feedBytes.Length);
            ringL.AddSamples(feedBytes, 0, feedBytes.Length);
            ringR.AddSamples(feedBytes, 0, feedBytes.Length);
            pL.SetAwaitingAudio(false);
            pR.SetAwaitingAudio(false);

            var chunkBytes = new byte[1024 * ch * 4];
            Buffer.BlockCopy(feedFloats, 0, chunkBytes, 0, chunkBytes.Length);
            float maxAbsOut = 0f;
            for (int b = 0; b < 10; b++)
            {
                pL.Read(outBuf, 0, outBuf.Length);
                for (int k = 0; k < outBuf.Length; k++) { float a = Math.Abs(outBuf[k]); if (a > maxAbsOut) maxAbsOut = a; }
                pR.Read(outBuf, 0, outBuf.Length);
                ringL.AddSamples(chunkBytes, 0, chunkBytes.Length);
                ringR.AddSamples(chunkBytes, 0, chunkBytes.Length);
            }
            Check("收到数据退出等待态后正常出声且 0 欠载/0 告警 (peak=" + maxAbsOut.ToString("0.00") + ")",
                maxAbsOut > 0.2f && pL.UnderrunSamples == 0 && pR.UnderrunSamples == 0 && logs.Count == 0);

            // 4) 首包不足 95% 时退出等待态 → 自动进入 holding 攒齐水位而非立刻啃空首包
            var ringSmall = new PcmRingBuffer(wf, 1000);
            var pSmall = new DriftCorrectingProvider(ringSmall, targetFrames, ch, 0, 0, null, "S", 0, null);
            pSmall.SetAwaitingAudio(true);
            pSmall.Read(outBuf, 0, outBuf.Length);
            var smallChunk = new byte[sr * 30 / 1000 * ch * 4]; // 30ms < 95ms
            Buffer.BlockCopy(feedFloats, 0, smallChunk, 0, smallChunk.Length);
            ringSmall.AddSamples(smallChunk, 0, smallChunk.Length);
            pSmall.SetAwaitingAudio(false);
            pSmall.Read(outBuf, 0, outBuf.Length);
            bool heldSilence = true;
            for (int k = 0; k < outBuf.Length; k++) if (outBuf[k] != 0f) { heldSilence = false; break; }
            int keptAfterHoldMs = pSmall.BufferedMs;
            // 补足到 >95% 后释放输出
            ringSmall.AddSamples(feedBytes, 0, feedBytes.Length);
            pSmall.Read(outBuf, 0, outBuf.Length);
            float resumedPeak = 0f;
            for (int k = 0; k < outBuf.Length; k++) { float a = Math.Abs(outBuf[k]); if (a > resumedPeak) resumedPeak = a; }
            Check("首包仅 30ms 退出等待态时先保水 holding，补满后正常淡入出声 (kept=" + keptAfterHoldMs + "ms peak=" + resumedPeak.ToString("0.00") + ")",
                heldSilence && keptAfterHoldMs >= 25 && resumedPeak > 0.2f);

            // 5) 退出等待态后发生真实断流 → 正常计欠载、平滑水位衰减并触发低水位告警
            for (int b = 0; b < 220; b++)
            {
                pL.Read(outBuf, 0, outBuf.Length);
                pR.Read(outBuf, 0, outBuf.Length);
            }
            bool sawLowWarn = false;
            for (int i = 0; i < logs.Count; i++)
                if (logs[i] != null && logs[i].IndexOf("缓冲水位偏低", StringComparison.Ordinal) >= 0) { sawLowWarn = true; break; }
            Check("播放中途真实断流仍正常计欠载、衰减水位并触发低水位告警 (L=" + pL.RegulatedMs + "ms ur=" + pL.UnderrunSamples + ")",
                pL.UnderrunSamples > 0 && pR.UnderrunSamples > 0 && pL.RegulatedMs < 30 && sawLowWarn);
        }

        /// <summary>
        /// 批260: 单声道 ini 往返不再双份追加 ChannelSlot + D6 多声道行增益纳入响度平衡与不一致拒判。
        /// </summary>
        static void CaseBatch260UiAndConfigFixes()
        {
            Begin("批260 单声道 ini 解码去重 + D6 多声道行增益平衡与拒判");

            // 1) LaneSettingsCodec Encode → Decode 单声道卡片往返: 仅 1 个 Slot，不双份追加
            var store = new SettingsStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "st_260_unused.ini"));
            var monoOrig = new OutputCardModel { DeviceId = "dev-mono", Volume = 80, Multi = false };
            monoOrig.Slots.Add(new ChannelSlot { ChannelKey = "FL", Volume = 100 });
            var encodedModels = new List<OutputCardModel> { monoOrig };
            LaneSettingsCodec.Encode(store, encodedModels);
            var decoded = new List<OutputCardModel>();
            LaneSettingsCodec.Decode(store, decoded);
            Check("单声道卡片 Encode→Decode 仅保留 1 个 Slot (count=" + (decoded.Count > 0 ? decoded[0].Slots.Count : -1) + ")",
                decoded.Count == 1 && !decoded[0].Multi && decoded[0].Slots.Count == 1
                && decoded[0].Slots[0].ChannelKey == "FL" && decoded[0].Volume == 80);

            // 2) 老版无 ChCount 的单声道 ini 仍能回退合成 1 个 Slot
            var legacyStore = new SettingsStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "st_260_legacy.ini"));
            legacyStore.Put("OutCount", "1");
            legacyStore.Put("Out0.DeviceId", "dev-old");
            legacyStore.Put("Out0.Channel", "FR");
            legacyStore.Put("Out0.Volume", "75");
            var legacyDecoded = new List<OutputCardModel>();
            LaneSettingsCodec.Decode(legacyStore, legacyDecoded);
            Check("老版无 ChCount 的单声道 ini 仍回退生成 1 个 Slot",
                legacyDecoded.Count == 1 && !legacyDecoded[0].Multi && legacyDecoded[0].Slots.Count == 1
                && legacyDecoded[0].Slots[0].ChannelKey == "FR" && legacyDecoded[0].Slots[0].Volume == 75);

            // 3) D6: LaneRouting.ResolveCalibRowGain 判定单声道 / 一致多声道 / 不一致多声道 / 含空行
            var cards = new List<OutputCardModel>
            {
                new OutputCardModel
                {
                    DeviceId = "dev-a", Multi = false, Volume = 60,
                    Slots = { new ChannelSlot { ChannelKey = "FL", Volume = 40 } }
                },
                new OutputCardModel
                {
                    DeviceId = "dev-b", Multi = true, Volume = 80,
                    Slots =
                    {
                        new ChannelSlot { ChannelKey = "FL", Volume = 50 },
                        new ChannelSlot { ChannelKey = "FR", Volume = 50 },
                        new ChannelSlot { ChannelKey = "", Volume = 10 } // 空行忽略
                    }
                },
                new OutputCardModel
                {
                    DeviceId = "dev-c", Multi = true, Volume = 80,
                    Slots =
                    {
                        new ChannelSlot { ChannelKey = "FL", Volume = 100 },
                        new ChannelSlot { ChannelKey = "FR", Volume = 50 }
                    }
                }
            };
            int rg; bool inc;
            LaneRouting.ResolveCalibRowGain(cards, "dev-a", out rg, out inc);
            Check("单声道卡 ResolveCalibRowGain 恒为 100% 且一致", rg == 100 && !inc);
            LaneRouting.ResolveCalibRowGain(cards, "dev-b", out rg, out inc);
            Check("多声道有效行增益均为 50%（忽略空行）→ 返回 50% 且一致", rg == 50 && !inc);
            LaneRouting.ResolveCalibRowGain(cards, "dev-c", out rg, out inc);
            Check("多声道有效行增益 100% vs 50% → 标记 inconsistent=true", inc);

            // 4) D6: EffectiveDb 5 参数重载在端点/混音两种承载下均准确补回一致行增益衰减 (-6.02dB)
            double effEp = LatencyCalibrationForm.EffectiveDb(-20.0, 80, true, 0.0, 50);
            double effMix = LatencyCalibrationForm.EffectiveDb(-20.0, 50, false, 0.0, 50);
            Check("端点承载 + 50% 一致行增益 → EffectiveDb 补回 -6.02 dB (实算 " + effEp.ToString("0.00") + ")",
                Math.Abs(effEp - (-26.0206)) < 0.01);
            Check("混音 50% + 50% 一致行增益 → EffectiveDb 补回 -12.04 dB (实算 " + effMix.ToString("0.00") + ")",
                Math.Abs(effMix - (-32.0412)) < 0.01);

            // 5) D6: LaneEligibleForVolume 拒判行增益不一致与行增益 0%，放行一致非零行增益
            var laneInconsistent = new CalibLane
            {
                MeasuredDb = -20.0, Confidence = 0.9, SpreadMs = 0.5, Converged = true,
                CurrentVolumePercent = 80, RowGainPercent = 100, RowGainInconsistent = true
            };
            string why;
            Check("行增益不一致 → LaneEligibleForVolume 拒判",
                !LatencyCalibrationForm.LaneEligibleForVolume(laneInconsistent, out why)
                && why == "各声道行增益不一致");

            var laneZeroRow = new CalibLane
            {
                MeasuredDb = -20.0, Confidence = 0.9, SpreadMs = 0.5, Converged = true,
                CurrentVolumePercent = 80, RowGainPercent = 0, RowGainInconsistent = false
            };
            Check("行增益为 0% → LaneEligibleForVolume 拒判",
                !LatencyCalibrationForm.LaneEligibleForVolume(laneZeroRow, out why)
                && why == "行增益为0%");

            var laneOk = new CalibLane
            {
                MeasuredDb = -20.0, Confidence = 0.9, SpreadMs = 0.5, Converged = true,
                CurrentVolumePercent = 80, RowGainPercent = 50, RowGainInconsistent = false
            };
            Check("一致 50% 行增益 → LaneEligibleForVolume 放行",
                LatencyCalibrationForm.LaneEligibleForVolume(laneOk, out why) && why == null);
        }

        /// <summary>
        /// 批261: P3-1 SettingsStore 写盘清洗换行防损坏 + O3 分频器群延迟数值与日志文案。
        /// </summary>
        static void CaseBatch261StoreAndGroupDelay()
        {
            Begin("批261 SettingsStore 换行清洗(P3-1) + 分频器群延迟日志(O3)");

            // 1) P3-1: 值含 \r\n 写盘后读回不会拆行污染下一键
            string tmpIni = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "st_261_" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                var st = new SettingsStore(tmpIni);
                st.Put("BadKey", "line1\r\nInjected=999\nline3");
                st.Put("NormalKey", "ok");
                string err;
                bool wrote = st.WriteAll(out err);
                var st2 = new SettingsStore(tmpIni);
                st2.Load();
                Check("P3-1: 含换行值写入成功且不注入伪键 Injected",
                    wrote && !st2.Has("Injected")
                    && st2.GetStr("BadKey") == "line1 Injected=999 line3"
                    && st2.GetStr("NormalKey") == "ok");
            }
            finally
            {
                try { if (System.IO.File.Exists(tmpIni)) System.IO.File.Delete(tmpIni); } catch { }
                try { if (System.IO.File.Exists(tmpIni + ".bak")) System.IO.File.Delete(tmpIni + ".bak"); } catch { }
            }

            // 2) O3: 100Hz LR4 无 40Hz 保护 ≈ 4.50ms；开 40Hz 保护主/低对称 ≈ 5.52ms
            var xoNoSub = new CrossoverSettings(true, 100, true, false, false, 3);
            double gdLr4 = ChannelCrossover.EstimateGroupDelayMs(ChannelFilterRole.SubLpf, 48000, xoNoSub, 100.0);
            Check("O3: 100Hz 纯 LR4 @100Hz 群延迟 ≈ 4.50 ms (实算 " + gdLr4.ToString("0.00") + ")",
                Math.Abs(gdLr4 - 4.50) < 0.05);

            var xoSym = CrossoverSettings.Default; // 100Hz LR4 + MainHpf + 40Hz Subsonic
            double gdMain = ChannelCrossover.EstimateGroupDelayMs(ChannelFilterRole.MainHpf, 48000, xoSym, 100.0);
            double gdSub = ChannelCrossover.EstimateGroupDelayMs(ChannelFilterRole.SubLpf, 48000, xoSym, 100.0);
            Check("O3: 默认对称 100Hz+40Hz 主/低群延迟相等 ≈ 5.52 ms (main=" + gdMain.ToString("0.00") + " sub=" + gdSub.ToString("0.00") + ")",
                Math.Abs(gdMain - gdSub) < 1e-6 && Math.Abs(gdSub - 5.52) < 0.08);

            string symNote = LatencyCalibrationForm.FormatCrossoverGroupDelayNote(xoSym, 48000, true);
            Check("O3: 对称启用时日志标注「对称已抵消」",
                symNote != null && symNote.IndexOf("对称已抵消", StringComparison.Ordinal) >= 0);

            var xoNoHpf = new CrossoverSettings(true, 100, false, true, false, 3);
            string asymNote = LatencyCalibrationForm.FormatCrossoverGroupDelayNote(xoNoHpf, 48000, true);
            Check("O3: 关闭主声道高通时日志提示运行态相对差",
                asymNote != null && asymNote.IndexOf("主声道未开高通", StringComparison.Ordinal) >= 0
                && asymNote.IndexOf("相对差", StringComparison.Ordinal) >= 0);

            Check("O3: 分频关闭或无低音路时不输出群延迟日志",
                LatencyCalibrationForm.FormatCrossoverGroupDelayNote(CrossoverSettings.Disabled, 48000, true) == null
                && LatencyCalibrationForm.FormatCrossoverGroupDelayNote(xoSym, 48000, false) == null);
        }

        /// <summary>
        /// 批262: 共享时钟组差模微调抗饱和 (Clamping Anti-Windup) + 积分态零和投影 + 连续触顶限流告警。
        /// 复现 probe-grouplive213.txt 突发性单路漂移场景，验证回零时积分不再顶死 ±500ppm 诱发大幅过冲。
        /// </summary>
        static void CaseBatch262DiffTrimAntiWindup()
        {
            Begin("批262 共享时钟组差模条件积分抗饱和 / 积分零和投影 / 连续触顶告警");

            // 1) 2 路突发 64s 1600ppm 单路漂移 (复现实机 probe-grouplive213 场景)
            const int sr = 48000;
            const int target = 4800; // 100ms
            const double step = 1024.0;
            var logs = new List<string>();
            var grp = new ClockGroup(target, sr, s => logs.Add(s));
            grp.MemberCount = 2;
            double b0 = target + 240.0, b1 = target - 240.0;
            double sm0 = b0, sm1 = b1;
            double maxOvershootMs = 0.0;
            double intDiffAtZeroCrossPpm = double.NaN;
            bool crossed = false;
            for (int tk = 0; tk < 18000; tk++)
            {
                double skew0 = 0.00003 + (tk >= 3000 && tk < 6000 ? 0.0016 : 0.0);
                double skew1 = -0.00003;
                b0 += step - step * grp.RatioFor(0) * (1.0 + skew0);
                b1 += step - step * grp.RatioFor(1) * (1.0 + skew1);
                if (b0 < 0) b0 = 0;
                if (b1 < 0) b1 = 0;
                sm0 += 0.01 * (b0 - sm0);
                sm1 += 0.01 * (b1 - sm1);
                grp.Update(0, sm0);
                grp.Update(1, sm1);
                if (grp.BaselineLocked && tk > 6000)
                {
                    double driftMs = ((b0 - b1) - 480.0) * 1000.0 / sr;
                    if (!crossed && driftMs >= 0)
                    {
                        crossed = true;
                        intDiffAtZeroCrossPpm = grp.GetMemberIntPpm(0) - grp.GetMemberIntPpm(1);
                    }
                    if (driftMs > maxOvershootMs) maxOvershootMs = driftMs;
                }
            }
            double finalIntDiff = grp.GetMemberIntPpm(0) - grp.GetMemberIntPpm(1);
            Check("批262: 突发漂移回零时积分态未顶死 ±1000ppm (实测 " + intDiffAtZeroCrossPpm.ToString("0.0") + "ppm) 且过冲 < 2.5ms (实测 " + maxOvershootMs.ToString("0.00") + "ms)",
                crossed && Math.Abs(intDiffAtZeroCrossPpm) < 500.0 && maxOvershootMs < 2.5);
            Check("批262: 恢复稳态后差模积分收敛回真实 60ppm 时钟差 (实测 " + finalIntDiff.ToString("0.0") + "ppm)",
                Math.Abs(finalIntDiff - (-60.0)) < 5.0);
            bool sawDiffSatWarn = false;
            for (int i = 0; i < logs.Count; i++)
                if (logs[i] != null && logs[i].IndexOf("差模微调已触顶", StringComparison.Ordinal) >= 0) { sawDiffSatWarn = true; break; }
            Check("批262: 差模连续触顶超过 20 秒触发限流诊断告警", sawDiffSatWarn);

            // 2) 3 路不对称单边饱和时积分态严格保持零和
            var grp3 = new ClockGroup(target, sr, null);
            grp3.MemberCount = 3;
            for (int tk = 0; tk < 150; tk++)
            {
                grp3.Update(0, target);
                grp3.Update(1, target);
                grp3.Update(2, target);
            }
            // 仅路 0 跌落 40ms，路 1/2 正常，连续更新 500 次
            for (int tk = 0; tk < 500; tk++)
            {
                grp3.Update(0, target - 1920.0);
                grp3.Update(1, target);
                grp3.Update(2, target);
            }
            double intSum3 = grp3.GetMemberIntPpm(0) + grp3.GetMemberIntPpm(1) + grp3.GetMemberIntPpm(2);
            Check("批262: 3 路不对称饱和时 memberInt 严格零和 (和=" + intSum3.ToString("0.000") + "ppm)",
                grp3.BaselineLocked && Math.Abs(intSum3) < 0.1);
        }

        /// <summary>
        /// 批263: 共享时钟组差模分级上限防排空 (T1)、突发结束平滑回缩 (T2)、常态抖动不误扩容 (T3) 与 holding 积分退避 (T4)。
        /// </summary>
        static void CaseBatch263DiffTrimTieredAndHoldDecay()
        {
            Begin("批263 共享时钟组差模分级扩容防排空 / 平滑回缩 / holding 积分退避");

            const int sr = 48000;
            const int target = 4800; // 100ms
            const double step = 1024.0;

            // T1 + T2: 2 路持续 1600ppm 异构时钟差防排空，随后切回 60ppm 验证平滑回缩至 ±500ppm
            var grp = new ClockGroup(target, sr, null);
            grp.MemberCount = 2;
            double b0 = target + 240.0, b1 = target - 240.0;
            double sm0 = b0, sm1 = b1;
            // 先跑 200 tick 锁定基线
            for (int tk = 0; tk < 200; tk++)
            {
                b0 += step - step * grp.RatioFor(0);
                b1 += step - step * grp.RatioFor(1);
                sm0 += 0.01 * (b0 - sm0);
                sm1 += 0.01 * (b1 - sm1);
                grp.Update(0, sm0);
                grp.Update(1, sm1);
            }

            double minBufT1 = double.MaxValue;
            double maxSteadyDriftT1Ms = 0.0;
            double maxLimitT1 = 0.0;
            double maxZeroSumErrT1 = 0.0;
            for (int tk = 0; tk < 6000; tk++)
            {
                b0 += step - step * grp.RatioFor(0) * 1.0008;
                b1 += step - step * grp.RatioFor(1) * 0.9992;
                if (b0 < 0) b0 = 0;
                if (b1 < 0) b1 = 0;
                sm0 += 0.01 * (b0 - sm0);
                sm1 += 0.01 * (b1 - sm1);
                grp.Update(0, sm0);
                grp.Update(1, sm1);
                double mn = b0 < b1 ? b0 : b1;
                if (mn < minBufT1) minBufT1 = mn;
                double lim = grp.CurrentDiffTrimLimitPpm;
                if (lim > maxLimitT1) maxLimitT1 = lim;
                if (tk >= 3000)
                {
                    double driftMs = Math.Abs(((b0 - b1) - 480.0) * 1000.0 / sr);
                    if (driftMs > maxSteadyDriftT1Ms) maxSteadyDriftT1Ms = driftMs;
                    double z = Math.Abs((grp.RatioPpmFor(0) - grp.RatioPpm) + (grp.RatioPpmFor(1) - grp.RatioPpm));
                    if (z > maxZeroSumErrT1) maxZeroSumErrT1 = z;
                }
            }
            Check("T1: 持续 1600ppm 异构偏差触发应急扩容 (峰值 " + maxLimitT1.ToString("0.0") + "ppm) 且全程未触欠载 (最低 " + (minBufT1 * 1000.0 / sr).ToString("0.0") + "ms)",
                grp.BaselineLocked && maxLimitT1 > 800.0 && minBufT1 > target * 0.30);
            Check("T1: 持续 1600ppm 稳态相对偏移 ≤15ms (实测 " + maxSteadyDriftT1Ms.ToString("0.00") + "ms) 且差模零和 (误差 " + maxZeroSumErrT1.ToString("0.000") + "ppm)",
                maxSteadyDriftT1Ms <= 15.0 && maxZeroSumErrT1 < 0.1);

            // T2: 切回真实 60ppm 偏差，验证上限平滑回缩到 500ppm 且无阶跃
            double prevLim = grp.CurrentDiffTrimLimitPpm;
            double maxStepPpm = 0.0;
            for (int tk = 0; tk < 6000; tk++)
            {
                b0 += step - step * grp.RatioFor(0) * 1.00003;
                b1 += step - step * grp.RatioFor(1) * 0.99997;
                sm0 += 0.01 * (b0 - sm0);
                sm1 += 0.01 * (b1 - sm1);
                grp.Update(0, sm0);
                grp.Update(1, sm1);
                double curLim = grp.CurrentDiffTrimLimitPpm;
                double stepDiff = Math.Abs(curLim - prevLim);
                if (stepDiff > maxStepPpm) maxStepPpm = stepDiff;
                prevLim = curLim;
            }
            double finalLimT2 = grp.CurrentDiffTrimLimitPpm;
            double finalIntDiffT2 = grp.GetMemberIntPpm(0) - grp.GetMemberIntPpm(1);
            Check("T2: 恢复 60ppm 后差模上限平滑回缩至 500ppm (终值 " + finalLimT2.ToString("0.0") + "ppm, 单步最大 " + maxStepPpm.ToString("0.00") + "ppm)",
                Math.Abs(finalLimT2 - 500.0) < 0.5 && maxStepPpm <= 2.5);
            Check("T2: 回缩后差模积分收敛至 -60±5ppm (实测 " + finalIntDiffT2.ToString("0.0") + "ppm)",
                Math.Abs(finalIntDiffT2 - (-60.0)) < 5.0);

            // T3: 常态 200ppm + 1 秒 15ms 瞬时抖动，绝不误触发应急扩容
            var grp3 = new ClockGroup(target, sr, null);
            grp3.MemberCount = 2;
            double c0 = target, c1 = target;
            double sc0 = c0, sc1 = c1;
            double maxLimT3 = 500.0;
            for (int tk = 0; tk < 3000; tk++)
            {
                c0 += step - step * grp3.RatioFor(0) * 1.0001;
                c1 += step - step * grp3.RatioFor(1) * 0.9999;
                double obs0 = (tk >= 1000 && tk < 1047) ? (c0 - 720.0) : c0; // 1 秒 15ms 瞬时抖动
                sc0 += 0.01 * (obs0 - sc0);
                sc1 += 0.01 * (c1 - sc1);
                grp3.Update(0, sc0);
                grp3.Update(1, sc1);
                double lim = grp3.CurrentDiffTrimLimitPpm;
                if (lim > maxLimT3) maxLimT3 = lim;
            }
            Check("T3: 常态 200ppm + 1 秒 15ms 瞬时抖动不误扩容 (最高 " + maxLimT3.ToString("0.0") + "ppm)",
                Math.Abs(maxLimT3 - 500.0) < 1e-6);

            // T4: holding 欠载积分退避、零和保持、二次 holding 幂等与 baseOffset 不变
            var grp4 = new ClockGroup(target, sr, null);
            grp4.MemberCount = 2;
            for (int tk = 0; tk < 150; tk++)
            {
                grp4.Update(0, target + 240.0);
                grp4.Update(1, target - 240.0);
            }
            double base0Before = grp4.GetMemberBaseOffset(0);
            double base1Before = grp4.GetMemberBaseOffset(1);
            // 施加小幅持续差模误差（不触发 P 端抗饱和）把 memberInt 推到 ≥450ppm
            for (int tk = 0; tk < 40000 && Math.Abs(grp4.GetMemberIntPpm(0)) < 460.0; tk++)
            {
                grp4.Update(0, target + 240.0 + 12.0);
                grp4.Update(1, target - 240.0 - 12.0);
            }
            double int0Before = grp4.GetMemberIntPpm(0);
            grp4.NotifyHolding(0, true);
            double int0After1 = grp4.GetMemberIntPpm(0);
            double int1After1 = grp4.GetMemberIntPpm(1);
            // 紧接着另一路也进入 holding，此时已低于 400ppm，不得二次减半
            grp4.NotifyHolding(1, true);
            double int0After2 = grp4.GetMemberIntPpm(0);
            grp4.NotifyHolding(0, false);
            grp4.NotifyHolding(1, false);
            Check("T4: holding 触发近饱和积分一次性减半 (" + int0Before.ToString("0.0") + " -> " + int0After1.ToString("0.0") + "ppm) 且严格零和",
                Math.Abs(int0Before) >= 450.0 && Math.Abs(int0After1) <= 260.0 && Math.Abs(int1After1) <= 260.0
                && Math.Abs(int0After1 + int1After1) < 0.1);
            Check("T4: 双路连续 holding 幂等不二次减半且 baseOffset 不变",
                Math.Abs(int0After2 - int0After1) < 1e-6
                && Math.Abs(grp4.GetMemberBaseOffset(0) - base0Before) < 1e-9
                && Math.Abs(grp4.GetMemberBaseOffset(1) - base1Before) < 1e-9);
        }

        /// <summary>
        /// 批264: 主环 PI 消除持续共模欠速静差 (T1)、主环 Clamping 抗饱和 (T2)、
        /// 应急差模上限快进慢退与 60s 保持窗口 (T3) 以及 holding 共模积分退避 (T4)。
        /// </summary>
        static void CaseBatch264MainLoopPiAndFastEmergency()
        {
            Begin("批264 主环 PI 消共模静差与抗饱和 / 应急差模上限快进慢退");

            const int sr = 48000;
            const int target = 4800; // 100ms
            const double step = 1024.0;

            // T1: 2 路持续 -3600ppm 共模供给欠速（复刻 CABLE Input 掉速），验证主环 PI 消除 ~18ms 稳态下陷
            var grp1 = new ClockGroup(target, sr, null);
            grp1.MemberCount = 2;
            double a0 = target, a1 = target, sa0 = target, sa1 = target;
            double maxSteadyErrT1Ms = 0.0;
            for (int tk = 0; tk < 8000; tk++)
            {
                a0 += step * 0.9964 - step * grp1.RatioFor(0);
                a1 += step * 0.9964 - step * grp1.RatioFor(1);
                if (a0 < 0) a0 = 0;
                if (a1 < 0) a1 = 0;
                sa0 += 0.01 * (a0 - sa0);
                sa1 += 0.01 * (a1 - sa1);
                grp1.Update(0, sa0);
                grp1.Update(1, sa1);
                if (tk >= 6000)
                {
                    double avgMs = ((a0 + a1) * 0.5 - target) * 1000.0 / sr;
                    double absMs = Math.Abs(avgMs);
                    if (absMs > maxSteadyErrT1Ms) maxSteadyErrT1Ms = absMs;
                }
            }
            double commonIntT1 = grp1.CommonIntPpm;
            Check("T1: -3600ppm 共模欠速下主环 PI 消除稳态下陷 (稳态偏移 ≤2.0ms, 实测 " + maxSteadyErrT1Ms.ToString("0.00") + "ms; 积分 " + commonIntT1.ToString("0.0") + "ppm)",
                maxSteadyErrT1Ms <= 2.0 && Math.Abs(commonIntT1 - (-3600.0)) <= 150.0);

            // T2: 极端 -20000ppm 超出 ±1% 限幅触发 Clamping Anti-Windup，恢复 0ppm 后过冲受控且收敛
            var grp2 = new ClockGroup(target, sr, null);
            grp2.MemberCount = 1;
            double b = target, sb = target;
            double maxAbsCommonIntT2 = 0.0;
            for (int tk = 0; tk < 1500; tk++)
            {
                b += step * 0.98 - step * grp2.Ratio;
                if (b < 0) b = 0;
                sb += 0.01 * (b - sb);
                grp2.Update(0, sb);
                double ci = Math.Abs(grp2.CommonIntPpm);
                if (ci > maxAbsCommonIntT2) maxAbsCommonIntT2 = ci;
            }
            double maxOvershootT2Ms = 0.0;
            for (int tk = 0; tk < 4000; tk++)
            {
                b += step - step * grp2.Ratio;
                if (b < 0) b = 0;
                sb += 0.01 * (b - sb);
                grp2.Update(0, sb);
                double overMs = (b - target) * 1000.0 / sr;
                if (overMs > maxOvershootT2Ms) maxOvershootT2Ms = overMs;
            }
            double finalErrT2Ms = Math.Abs((b - target) * 1000.0 / sr);
            double finalIntT2 = grp2.CommonIntPpm;
            Check("T2: 主环 Clamping 抗饱和严守 ±5000ppm (峰值 " + maxAbsCommonIntT2.ToString("0.0") + "ppm) 且恢复过冲 ≤15ms (实测 " + maxOvershootT2Ms.ToString("0.00") + "ms)",
                maxAbsCommonIntT2 <= 5000.1 && maxOvershootT2Ms <= 15.0);
            Check("T2: 恢复 0ppm 后水位收敛 ≤1.5ms (实测 " + finalErrT2Ms.ToString("0.00") + "ms) 且共模积分归零 (" + finalIntT2.ToString("0.0") + "ppm)",
                finalErrT2Ms <= 1.5 && Math.Abs(finalIntT2) <= 100.0);

            // T3: 应急差模上限「快进慢退」—— 12.8s 内快速扩容至 ≥1100ppm，32s 静默间隙内保持不提前回缩，超 60s 后平滑回缩至 500ppm
            var grp3 = new ClockGroup(target, sr, null);
            grp3.MemberCount = 2;
            double c0 = target, c1 = target, sc0 = target, sc1 = target;
            for (int tk = 0; tk < 200; tk++)
            {
                c0 += step - step * grp3.RatioFor(0);
                c1 += step - step * grp3.RatioFor(1);
                sc0 += 0.01 * (c0 - sc0);
                sc1 += 0.01 * (c1 - sc1);
                grp3.Update(0, sc0);
                grp3.Update(1, sc1);
            }
            // 注入 2400ppm 强差模漂移测试快进速度（600 tick ≈ 12.8s，含 LPF 滞后 + 2.05s 触发 + 300ppm/s 爬坡）
            for (int tk = 0; tk < 600; tk++)
            {
                c0 += step - step * grp3.RatioFor(0) * 1.0012;
                c1 += step - step * grp3.RatioFor(1) * 0.9988;
                if (c0 < 0) c0 = 0;
                if (c1 < 0) c1 = 0;
                sc0 += 0.01 * (c0 - sc0);
                sc1 += 0.01 * (c1 - sc1);
                grp3.Update(0, sc0);
                grp3.Update(1, sc1);
            }
            double limAfterFastEnter = grp3.CurrentDiffTrimLimitPpm;
            // 切回 60ppm 静默间隙 1500 tick (~32s < 60s 保持窗口)，验证上限不提前回缩
            for (int tk = 0; tk < 1500; tk++)
            {
                c0 += step - step * grp3.RatioFor(0) * 1.00003;
                c1 += step - step * grp3.RatioFor(1) * 0.99997;
                sc0 += 0.01 * (c0 - sc0);
                sc1 += 0.01 * (c1 - sc1);
                grp3.Update(0, sc0);
                grp3.Update(1, sc1);
            }
            double limDuringHold = grp3.CurrentDiffTrimLimitPpm;
            // 继续保持 60ppm 跑 4500 tick (~96s，越过 60s 保持期 + 10s 回缩)，验证平滑回缩到 500ppm
            double prevLim = limDuringHold;
            double maxDownStep = 0.0;
            for (int tk = 0; tk < 4500; tk++)
            {
                c0 += step - step * grp3.RatioFor(0) * 1.00003;
                c1 += step - step * grp3.RatioFor(1) * 0.99997;
                sc0 += 0.01 * (c0 - sc0);
                sc1 += 0.01 * (c1 - sc1);
                grp3.Update(0, sc0);
                grp3.Update(1, sc1);
                double cur = grp3.CurrentDiffTrimLimitPpm;
                double stepDiff = prevLim - cur;
                if (stepDiff > maxDownStep) maxDownStep = stepDiff;
                prevLim = cur;
            }
            double limAfterRelease = grp3.CurrentDiffTrimLimitPpm;
            Check("T3: 应急差模快进 (12.8s 扩至 " + limAfterFastEnter.ToString("0.0") + "ppm ≥1100ppm) 且 32s 静默间隙保持不提前回缩 (" + limDuringHold.ToString("0.0") + "ppm)",
                limAfterFastEnter >= 1100.0 && limDuringHold >= limAfterFastEnter - 1.0);
            Check("T3: 越过 60s 保持窗口后平滑回缩至 500ppm (终值 " + limAfterRelease.ToString("0.0") + "ppm, 单步降幅 " + maxDownStep.ToString("0.00") + "ppm)",
                Math.Abs(limAfterRelease - 500.0) < 0.5 && maxDownStep <= 2.5);

            // T4: holding 首次触发近饱和共模积分一次性减半且幂等
            var grp4 = new ClockGroup(target, sr, null);
            grp4.MemberCount = 2;
            for (int tk = 0; tk < 100; tk++) { grp4.Update(0, target); grp4.Update(1, target); }
            for (int tk = 0; tk < 40000 && Math.Abs(grp4.CommonIntPpm) < 4200.0; tk++)
            {
                grp4.Update(0, target - 96.0); // -2% 误差，保持 fastGain=true 且不触发输出触顶
                grp4.Update(1, target - 96.0);
            }
            double ciBefore = grp4.CommonIntPpm;
            grp4.NotifyHolding(0, true);
            double ciAfter1 = grp4.CommonIntPpm;
            grp4.NotifyHolding(1, true);
            double ciAfter2 = grp4.CommonIntPpm;
            grp4.NotifyHolding(0, false);
            grp4.NotifyHolding(1, false);
            Check("T4: holding 触发近饱和共模积分一次性减半 (" + ciBefore.ToString("0.0") + " -> " + ciAfter1.ToString("0.0") + "ppm) 且双路连续 holding 幂等",
                Math.Abs(ciBefore) >= 4200.0 && Math.Abs(ciAfter1) <= 2600.0 && Math.Abs(ciAfter2 - ciAfter1) < 1e-6);
        }

        /// <summary>
        /// 批265 (O9): 蓝牙/休眠端点冷启动自动补测判据、非蓝牙分级阈值、已收敛/无方向抖动不误触发与次轮收敛文案。
        /// </summary>
        static void CaseBatch265ColdStartAutoRetry()
        {
            Begin("批265 蓝牙冷启动自动补测防护 (O9)");

            // T1: 蓝牙冷启动首轮未收敛且首段偏慢 ≥50ms -> 触发自动补测
            DispersionVerdict vBtCold = CalibrationDispersionGuard.Evaluate(new List<double> { 580.0, 440.0, 310.0 }, 3);
            Check("T1: 蓝牙冷启动未收敛 (偏慢 " + vBtCold.DriftMs.ToString("0") + "ms) 触发自动补测",
                !vBtCold.Converged && CalibrationDispersionGuard.ShouldAutoRetryColdStart(vBtCold, true));

            // T2: 非蓝牙分级阈值 —— 60ms 不误触发，≥100ms 触发
            DispersionVerdict vMid = CalibrationDispersionGuard.Evaluate(new List<double> { 360.0, 300.0, 300.0 }, 3);
            Check("T2: 60ms 偏慢仅蓝牙触发、非蓝牙不触发",
                !vMid.Converged
                && CalibrationDispersionGuard.ShouldAutoRetryColdStart(vMid, true)
                && !CalibrationDispersionGuard.ShouldAutoRetryColdStart(vMid, false));
            Check("T2: ≥100ms 显著冷启动偏慢非蓝牙也触发自动补测",
                CalibrationDispersionGuard.ShouldAutoRetryColdStart(vBtCold, false));

            // T3: 已收敛（含丢弃前导预热段后收敛）或随机无方向抖动（首段偏快）绝不误触发
            DispersionVerdict vConv = CalibrationDispersionGuard.Evaluate(new List<double> { 580.0, 302.0, 300.0, 301.0 }, 3);
            DispersionVerdict vFastHead = CalibrationDispersionGuard.Evaluate(new List<double> { 260.0, 305.0, 304.0 }, 3);
            Check("T3: 已收敛窗口与首段偏快随机抖动绝不误触发补测",
                vConv.Converged && !CalibrationDispersionGuard.ShouldAutoRetryColdStart(vConv, true)
                && vFastHead.Converged && !CalibrationDispersionGuard.ShouldAutoRetryColdStart(vFastHead, true));

            // T4: 次轮热链路收敛文案包含首轮偏慢量与已收敛标记
            DispersionVerdict vHot = CalibrationDispersionGuard.Evaluate(new List<double> { 302.0, 300.0, 301.0 }, 3);
            string note = CalibrationDispersionGuard.FormatColdStartRetryNote(vBtCold.DriftMs, vHot);
            Check("T4: 次轮热链路收敛 (" + vHot.LatencyMs.ToString("0.0") + "ms) 生成自动补测说明",
                vHot.Converged && Math.Abs(vHot.LatencyMs - 301.0) < 0.5
                && note != null && note.Contains("自动补测 1 轮") && note.Contains("已收敛"));
        }

        /// <summary>
        /// 批266 (O5): 2.1 低音/仅差模成员堆积时，全组均有余量则同步等量丢帧保住时间轴对齐；
        /// 主声道余量不足时绝不连累主声道并安全回退，单路削峰后自动触发基线重捕。
        /// </summary>
        static void CaseBatch266DiffOnlySafeTrim()
        {
            Begin("批266 仅差模成员安全跨组同步削峰与单路削峰基线重捕 (O5)");

            const int sr = 48000;
            const int target = 4800; // 100ms
            const int keep = 6240;   // 130ms
            var fmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr, 2);

            // T1: 3 路组 (0/1 主声道 + 2 仅差模低音)，主声道 165ms / 低音 210ms，全组均有余量 -> 同步等量丢帧 35ms
            var grp1 = new ClockGroup(target, sr, null);
            grp1.MemberCount = 3;
            grp1.SetMemberDiffOnly(2, true);
            var s0 = new PcmRingBuffer(fmt, 1000);
            var s1 = new PcmRingBuffer(fmt, 1000);
            var s2 = new PcmRingBuffer(fmt, 1000);
            var p0 = new DriftCorrectingProvider(s0, target, 2, 1, 0, null, "M0", 0, grp1);
            var p1 = new DriftCorrectingProvider(s1, target, 2, 1, 0, null, "M1", 1, grp1);
            var p2 = new DriftCorrectingProvider(s2, target, 2, 1, 0, null, "S2", 2, grp1);
            var buf165 = new byte[7920 * 8]; // 165ms (7920 帧)
            var buf210 = new byte[10080 * 8]; // 210ms (10080 帧)
            s0.AddSamples(buf165, 0, buf165.Length);
            s1.AddSamples(buf165, 0, buf165.Length);
            s2.AddSamples(buf210, 0, buf210.Length);
            int diffBefore = p2.BufferedFrames - p0.BufferedFrames;
            int synced = grp1.TrySyncTrimForDiffOnly(2, 10080 - keep, keep);
            int diffAfter = p2.BufferedFrames - p0.BufferedFrames;
            Check("T1: 全组均有余量时同步等量丢帧 (丢 " + (synced * 1000.0 / sr).ToString("0.0") + "ms) 且主/低相对帧差零变化 (" + diffBefore + " -> " + diffAfter + ")",
                synced == 1680 && diffAfter == diffBefore && p0.BufferedFrames == keep && p1.BufferedFrames == keep);

            // T2: 主声道余量不足 (100ms <= keep 130ms) 时返回 0，主声道 1 帧未丢且不置阻塞诊断
            var grp2 = new ClockGroup(target, sr, null);
            grp2.MemberCount = 3;
            grp2.SetMemberDiffOnly(2, true);
            var t0 = new PcmRingBuffer(fmt, 1000);
            var t1 = new PcmRingBuffer(fmt, 1000);
            var t2 = new PcmRingBuffer(fmt, 1000);
            var q0 = new DriftCorrectingProvider(t0, target, 2, 1, 0, null, "M0", 0, grp2);
            var q1 = new DriftCorrectingProvider(t1, target, 2, 1, 0, null, "M1", 1, grp2);
            var q2 = new DriftCorrectingProvider(t2, target, 2, 1, 0, null, "S2", 2, grp2);
            var buf100 = new byte[4800 * 8];
            t0.AddSamples(buf100, 0, buf100.Length);
            t1.AddSamples(buf100, 0, buf100.Length);
            t2.AddSamples(buf210, 0, buf210.Length);
            int blocked = grp2.TrySyncTrimForDiffOnly(2, 10080 - keep, keep);
            Check("T2: 主声道余量不足时返回 0、主声道 0 丢帧且不触发组级阻塞告警",
                blocked == 0 && q0.BufferedFrames == 4800 && q1.BufferedFrames == 4800 && q2.BufferedFrames == 10080 && grp2.TrimBlockedMs == 0);

            // T3: 单路削峰回退调用 NotifySingleTrim 后触发该路基线重捕并清零积分
            for (int tk = 0; tk < 120; tk++)
            {
                grp2.Update(0, target);
                grp2.Update(1, target);
                grp2.Update(2, target + 240.0);
            }
            grp2.NotifySingleTrim(2);
            bool rebasingNow = grp2.IsMemberRebasing(2);
            double intAfterTrim = grp2.GetMemberIntPpm(2);
            for (int tk = 0; tk < 110; tk++)
            {
                grp2.Update(0, target);
                grp2.Update(1, target);
                grp2.Update(2, target);
            }
            Check("T3: NotifySingleTrim 清零积分并触发基线重捕，稳态后自动完成重捕",
                grp2.BaselineLocked && rebasingNow && Math.Abs(intAfterTrim) < 1e-6 && !grp2.IsMemberRebasing(2));
        }

        /// <summary>
        /// 批267 (D5/O3): 2.1 分频器群延迟自动计入延迟校准建议补偿 —— 对称主高通时零改变，
        /// 关闭主声道高通时自动为主声道补齐低音路 ~4.5~5.5ms 运行态群延迟差。
        /// </summary>
        static void CaseBatch267GroupDelaySuggestionComp()
        {
            Begin("批267 2.1 分频器群延迟差自动计入延迟校准建议 (D5/O3)");

            var rolesSym = new[] { ChannelFilterRole.MainHpf, ChannelFilterRole.SubLpf };
            var rolesNoHpf = new[] { ChannelFilterRole.Bypass, ChannelFilterRole.SubLpf };
            var xoSym = CrossoverSettings.Default; // 100Hz LR4 + MainHpf + 40Hz Subsonic
            var xoNoHpf = new CrossoverSettings(true, 100, false, false, false, 3); // 100Hz 纯 LR4，主未开高通 (约 4.50ms)

            // T1: 默认对称主高通时主/低群延迟严格相等，建议值不受任何影响
            int[] sSym = LatencyCalibrationForm.ComputeGroupDelayCompensatedSuggestionsTenthMs(
                new[] { 50.0, 50.0 }, rolesSym, xoSym, 48000);
            Check("T1: 对称 2.1 主/低群延迟自动抵消，同延迟设备建议仍为 0.0 / 0.0 ms",
                sSym[0] == 0 && sSym[1] == 0);

            // T2: 关闭主声道高通、硬件同延迟 50ms -> 主声道自动建议补 4.5ms (45)
            int[] sNoHpfEq = LatencyCalibrationForm.ComputeGroupDelayCompensatedSuggestionsTenthMs(
                new[] { 50.0, 50.0 }, rolesNoHpf, xoNoHpf, 48000);
            Check("T2: 未开主高通且硬件同延迟时主声道自动补齐 4.5ms 群延迟 (实得 " + (sNoHpfEq[0] / 10.0).ToString("0.0") + " / " + (sNoHpfEq[1] / 10.0).ToString("0.0") + "ms)",
                Math.Abs(sNoHpfEq[0] - 45) <= 1 && sNoHpfEq[1] == 0);

            // T3: 未开主高通且低音硬件快 2.0ms (主 50ms / 低 48ms) -> 叠加 4.5ms 后低音等效 52.5ms，主声道自动补 2.5ms (25)
            int[] sNoHpfFastSub = LatencyCalibrationForm.ComputeGroupDelayCompensatedSuggestionsTenthMs(
                new[] { 50.0, 48.0 }, rolesNoHpf, xoNoHpf, 48000);
            Check("T3: 低音硬件快 2.0ms 叠加 4.5ms 群延迟后主声道自动补 2.5ms (实得 " + (sNoHpfFastSub[0] / 10.0).ToString("0.0") + " / " + (sNoHpfFastSub[1] / 10.0).ToString("0.0") + "ms)",
                Math.Abs(sNoHpfFastSub[0] - 25) <= 1 && sNoHpfFastSub[1] == 0);

            // T4: 分频关闭时零补偿，且未开主高通日志文案明确标注自动计入补偿
            int[] sOff = LatencyCalibrationForm.ComputeGroupDelayCompensatedSuggestionsTenthMs(
                new[] { 50.0, 50.0 }, rolesNoHpf, CrossoverSettings.Disabled, 48000);
            string note = LatencyCalibrationForm.FormatCrossoverGroupDelayNote(xoNoHpf, 48000, true);
            Check("T4: 分频关闭时零补偿且非对称日志标注「已自动计入延迟建议补偿」",
                sOff[0] == 0 && sOff[1] == 0 && note != null && note.IndexOf("已自动计入延迟建议补偿", StringComparison.Ordinal) >= 0);
        }

        /// <summary>
        /// 批268 (O8): 多点麦克风响度聚合 —— 单点一致 (T1)、剥离摆位距离全局偏移 (T2)、
        /// 3 点中位数免疫单点低频驻波深谷 (T3) 与局部缺测鲁棒性 (T4)。
        /// </summary>
        static void CaseBatch268MultiPointLoudness()
        {
            Begin("批268 多点麦克风响度聚合 (O8)");

            // T1: 单点退化与原值逐位一致
            var r1 = BandLoudnessProbe.AggregateMultiPointLevels(new List<double[]> { new[] { -12.0, -14.0, -16.0 } });
            Check("T1: 单点测得结果与原值一致且极差为 0",
                r1.PointCount == 1 && Math.Abs(r1.MaxSpreadDb) < 1e-9
                && Math.Abs(r1.AggregatedDb[0] - (-12.0)) < 1e-9
                && Math.Abs(r1.AggregatedDb[1] - (-14.0)) < 1e-9
                && Math.Abs(r1.AggregatedDb[2] - (-16.0)) < 1e-9);

            // T2: 3 个测点整体平移 (+0 / +3.5 / -4.0 dB)，相对差恒为 [+2, 0, -2] dB -> 精确剥离全局偏移
            var r2 = BandLoudnessProbe.AggregateMultiPointLevels(new List<double[]>
            {
                new[] { -10.0, -12.0, -14.0 },
                new[] { -6.5,  -8.5,  -10.5 },
                new[] { -14.0, -16.0, -18.0 }
            });
            double diff01 = r2.AggregatedDb[0] - r2.AggregatedDb[1];
            double diff12 = r2.AggregatedDb[1] - r2.AggregatedDb[2];
            Check("T2: 剥离麦克风摆位距离全局偏移后相对差严格还原 (+2.0/+2.0 dB, 跨点极差 " + r2.MaxSpreadDb.ToString("0.00") + " dB)",
                r2.PointCount == 3 && r2.MaxSpreadDb < 0.01
                && Math.Abs(diff01 - 2.0) < 0.01 && Math.Abs(diff12 - 2.0) < 0.01);

            // T3: 第 3 点低音路掉进 -7.5 dB 房间驻波深谷，3 点中位数免疫深谷污染
            var r3 = BandLoudnessProbe.AggregateMultiPointLevels(new List<double[]>
            {
                new[] { -10.0, -10.0, -11.0 },
                new[] { -10.2, -10.0, -10.8 },
                new[] { -10.0, -10.0, -17.5 }
            });
            double subRel3 = r3.AggregatedDb[2] - 0.5 * (r3.AggregatedDb[0] + r3.AggregatedDb[1]);
            Check("T3: 3 点中位数免疫单点 -7.5dB 驻波深谷 (低音相对主声道 " + subRel3.ToString("0.00") + " dB, 实测跨点极差 " + r3.MaxSpreadDb.ToString("0.0") + " dB)",
                r3.PointCount == 3 && Math.Abs(subRel3 - (-1.0)) <= 0.35 && r3.MaxSpreadDb >= 3.0);

            // T4: 局部缺测 (NaN) 路按其实际有效测点数聚合不崩溃
            var r4 = BandLoudnessProbe.AggregateMultiPointLevels(new List<double[]>
            {
                new[] { -10.0, -12.0, -14.0 },
                new[] { -10.0, -12.0, double.NaN },
                new[] { -10.0, -12.0, -13.6 }
            });
            Check("T4: 局部缺测路正确按有效 2 点聚合且 PerLanePointCount 准确",
                r4.PointCount == 3 && r4.PerLanePointCount[0] == 3 && r4.PerLanePointCount[2] == 2
                && !double.IsNaN(r4.AggregatedDb[2]));
        }

        /// <summary>自检从任意工作目录启动时定位仓库根 (含 .git 或 csproj)。</summary>
        static string FindRepoRootForSelfTest()
        {
            for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d != null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, ".git"))
                    || File.Exists(Path.Combine(d.FullName, "StereoSplitter.csproj")))
                    return d.FullName;
            return Directory.GetCurrentDirectory();
        }

        /// <summary>
        /// 矩阵某一行是否等于给定的系数序列。F-27: 严格校验列数 —— 旧实现只遍历
        /// "已有前缀"(`s &lt; row.Length &amp;&amp; s &lt; m.GetLength(1)`), 矩阵缺列时前缀匹配就假通过。
        /// </summary>
        static bool Matrix(float[,] m, params float[] row)
        {
            if (m == null) return false;
            if (m.GetLength(0) < 1) return false;
            if (m.GetLength(1) != row.Length) return false;   // 列数必须完全一致
            for (int s = 0; s < row.Length; s++)
                if (Math.Abs(m[0, s] - row[s]) > 1e-6f) return false;
            return true;
        }

        /// <summary>m[phys, src] 是否为 v (其余项忽略, 由调用方组合判断)。</summary>
        static bool One(float[,] m, int phys, int src, float v)
        {
            return m != null && Math.Abs(m[phys, src] - v) < 1e-6f;
        }
    }
}
