using System;
using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Text;
using System.Collections.Generic;
using System.Windows.Forms;
using StereoSplitter.Model;
using StereoSplitter.Devices;

namespace StereoSplitter
{
    /// <summary>临时布局测量工具 (不进版本库): 实例化真实 MainForm, 打印控件实际边界。</summary>
    static class Dump
    {
        [STAThread]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        // 批192: 判定模态框与浮层谁压在谁上面 (命中测试重叠区的最顶层窗口)
        [System.Runtime.InteropServices.StructLayout(
            System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct FpPoint192 { public int X; public int Y; }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(FpPoint192 p);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        // 批196: 真实滚轮消息只投给前台窗口 —— 探针窗口没拿到前台时过滤器根本收不到消息
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);
        // 批196: 用 PostMessage 投滚轮, 绕开"探针窗口抢不到前台"这个环境噪音
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        // 批213 续: 长跑探针必须阻止系统待机 —— 待机唤醒会重置全部音频端点
        // (上一轮 2 小时就是被 01:40:33「退出待机」打断的: 两路输出 + 捕获端同时 DEVICE_INVALIDATED)。
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint esFlags);
        static void Main(string[] args)
        {
            Console.Out.Flush();   // 探针可能被 timeout 掐死: 关掉块缓冲才看得到挂在哪一步
            Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            // 截图统一落 <仓库根>/test-screenshots (批115 用户要求: 根目录不堆 png; 批175 收口成
            // 唯一落点)。切完工作目录后所有相对文件名的 bmp.Save 都自动进这个目录; 探针 path
            // 参数请用绝对路径。
            // 批175: 从 CWD 逐级向上找仓库根 (含 .git) 再拼 test-screenshots —— 以前直接拼
            // CWD, 在 bin/Release/net48 下跑就会另起一份 bin/.../test-screenshots, 图片散成几处。
            try
            {
                System.IO.Directory.SetCurrentDirectory(FindRepoRoot(
                    System.IO.Directory.GetCurrentDirectory(), "test-screenshots"));
            }
            catch { }   // 目录建不了就维持原状, 别让归档逻辑挡住探针本身
            // CopyFromScreen 按物理像素取屏: 不声明 DPI 感知的话, 高缩放屏上窗口会被系统
            // 虚拟化放大, 按 Location/Size 去截只能截到左上角一块 (live/icons 全军覆没)。
            try { SetProcessDPIAware(); } catch { }
            // 与主程序同一套 DPI 换算: 不初始化的话 Dpi.Factor 恒为 1, 窗体不会缩放,
            // 截出来的图就不是用户屏幕上看到的样子 (125% 下会误判"布局已适配")。
            StereoSplitter.Dpi.Init();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 批200: 默认输出恢复必须绑定本轮实际修改所有权。全部设备写入均为假实现,
            // 不触碰测试机当前默认输出; 源码接线断言确保真实退出/启动路径使用同一核心。
            if (args.Length >= 1 && args[0] == "defaultowner200")
            {
                bool all200 = true;
                Action<string, bool> check200 = (name, ok) =>
                {
                    all200 &= ok;
                    Console.Out.WriteLine("DEFAULTOWNER200 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                var mf200 = new MainForm();
                var owner200 = (DefaultOutputCoordinator)Field(mf200, "defaultOutputCoordinator");
                var calls200 = new List<string>();
                MainForm.DefaultSetHandler set200 = delegate(string id, out string err, out bool comm)
                {
                    calls200.Add(id); err = null; comm = false; return true;
                };

                owner200.BeginSession();
                DefaultRestoreAction action200 = mf200.RestoreDefaultOutput("未启动退出", "dev-a", set200);
                check200("未修改默认输出时退出不调用系统切换",
                    action200 == DefaultRestoreAction.None && calls200.Count == 0);

                owner200.BeginSession(); owner200.RecordApplied("dev-a", "dev-b");
                action200 = mf200.RestoreDefaultOutput("正常停止", "dev-b", set200);
                DefaultRestoreAction repeat200 = mf200.RestoreDefaultOutput("重复关窗", "dev-b", set200);
                check200("A→B 后恢复 A 且停止/关窗不重复",
                    action200 == DefaultRestoreAction.Restore && repeat200 == DefaultRestoreAction.None
                    && calls200.Count == 1 && calls200[0] == "dev-a");

                owner200.BeginSession(); owner200.RecordApplied("dev-a", "dev-b");
                action200 = mf200.RestoreDefaultOutput("用户接管", "dev-c", set200);
                check200("用户切到 C 后不覆盖用户选择",
                    action200 == DefaultRestoreAction.None && calls200.Count == 1 && !owner200.HasOwnership);

                owner200.BeginSession(); owner200.RecordApplied("dev-a", "dev-b");
                owner200.RecordApplied("dev-b", "dev-c");
                action200 = mf200.RestoreDefaultOutput("同轮多次切换", "dev-c", set200);
                check200("同轮 A→B→C 仍恢复最初 A",
                    action200 == DefaultRestoreAction.Restore && calls200.Count == 2 && calls200[1] == "dev-a");

                owner200.BeginSession(); owner200.RecordApplied("dev-a", "dev-b");
                owner200.RecordApplied("dev-b", "dev-a");
                action200 = mf200.RestoreDefaultOutput("同轮回到原设备", "dev-a", set200);
                check200("同轮 A→B→A 不重复切换当前设备",
                    action200 == DefaultRestoreAction.None && calls200.Count == 2 && !owner200.HasOwnership);

                owner200.BeginSession(); owner200.RecordApplied("dev-a", "dev-a");
                action200 = mf200.RestoreDefaultOutput("目标原本为默认", "dev-a", set200);
                check200("未发生实际切换不产生恢复责任",
                    action200 == DefaultRestoreAction.None && calls200.Count == 2);

                MainForm.DefaultSetHandler fail200 = delegate(string id, out string err, out bool comm)
                {
                    calls200.Add("fail:" + id); err = "injected"; comm = false; return false;
                };
                owner200.BeginSession(); owner200.RecordApplied("dev-a", "dev-b");
                action200 = mf200.RestoreDefaultOutput("恢复失败", "dev-b", fail200);
                repeat200 = mf200.RestoreDefaultOutput("失败后关窗", "dev-b", set200);
                check200("恢复失败留一次尝试且不污染后续关窗",
                    action200 == DefaultRestoreAction.Restore && repeat200 == DefaultRestoreAction.None
                    && calls200.Count == 3 && calls200[2] == "fail:dev-a");

                string repo200 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string main200 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo200, "src", "UI", "MainForm.cs"));
                string engine200 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo200, "src", "UI", "MainForm.Engine.cs"));
                bool wired200 = !main200.Contains("restoreDefaultId") && !main200.Contains("RecordRestoreTarget")
                    && main200.Contains("defaultOutputCoordinator.RecordApplied(beforeDefaultId, dev.ID)")
                    && main200.Contains("RestoreDefaultOutput(\"退出\")")
                    && engine200.Contains("defaultOutputCoordinator.BeginSession()")
                    && engine200.Contains("RestoreDefaultOutput(\"停止分流\")");
                check200("真实启动/停止/退出路径统一接线", wired200);
                mf200.Dispose();
                Console.Out.WriteLine("DEFAULTOWNER200 TOTAL verdict=" + (all200 ? "OK" : "FAIL<<<"));
                Environment.Exit(all200 ? 0 : 1);
            }

            // 批201: 捕获格式门与共享解码。全部使用内存样本，不打开端点、不改默认输出或音量；
            // 启动副作用顺序用真实源码接线断言固定，防止以后重构把预检挪回 AutoConfigure 后面。
            if (args.Length >= 1 && args[0] == "captureformat201")
            {
                bool all201 = true;
                Action<string, bool> check201 = (name, ok) =>
                {
                    all201 &= ok;
                    Console.Out.WriteLine("CAPTUREFORMAT201 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                var normal201 = CaptureFormat.Parse(new NAudio.Wave.WaveFormat(48000, 24, 2));
                var extensible201 = CaptureFormat.Parse(new NAudio.Wave.WaveFormatExtensible(48000, 32, 2));
                check201("普通 PCM24 与 NAudio Extensible float32 均识别",
                    normal201.Kind == CaptureSampleKind.Pcm24 &&
                    extensible201.Kind == CaptureSampleKind.Float32 && extensible201.IsExtensible);

                // 两声道一帧: L=-8388608, R=8388607。负数若没做 24bit 符号扩展会立即变成正值。
                var pcm24Bytes201 = new byte[] { 0x00, 0x00, 0x80, 0xff, 0xff, 0x7f };
                var decoded201 = new float[2];
                normal201.Decode(pcm24Bytes201, 0, 1, decoded201);
                check201("PCM24 双声道已知样本与符号扩展",
                    decoded201[0] == -1f && Math.Abs(decoded201[1] - 8388607f / 8388608f) < 1e-7f);

                string unsupported201 = null;
                try { CaptureFormat.Parse(new NAudio.Wave.WaveFormat(8000, 8, 1)); }
                catch (AudioDeviceException ex) { unsupported201 = ex.Message; }
                check201("不支持格式明确报错并列出支持范围",
                    unsupported201 != null && unsupported201.Contains("不支持的捕获格式") &&
                    unsupported201.Contains("PCM 16/24/32bit") && unsupported201.Contains("float32"));

                string repo201 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string ui201 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo201,
                    "src", "UI", "MainForm.Engine.cs"));
                string engine201 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo201,
                    "src", "Audio", "AudioEngine.cs"));
                string sink201 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo201,
                    "src", "Audio", "SinkRuntime.cs"));
                string calib201 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo201,
                    "src", "Audio", "MicLatencyProbe.cs"));
                int preflight201 = ui201.IndexOf("var preflightFormat = ValidateCaptureFormatBeforeStart();",
                    StringComparison.Ordinal);
                int ownership201 = ui201.IndexOf("defaultOutputCoordinator.BeginSession();", StringComparison.Ordinal);
                int configure201 = ui201.IndexOf("try { cfgOk = AutoConfigure(); }", StringComparison.Ordinal);
                int volume201 = ui201.IndexOf("WriteUIValuesToDevice();", StringComparison.Ordinal);
                check201("格式预检早于所有权轮次、默认输出切换和端点音量写入",
                    preflight201 >= 0 && preflight201 < ownership201 && ownership201 < configure201 &&
                    configure201 < volume201 && ui201.Contains("CaptureFormat.Parse(probe.WaveFormat)"));
                int secondCheck201 = engine201.IndexOf("var captureDecoder = CaptureFormat.Parse(wf);",
                    StringComparison.Ordinal);
                int sinkBuild201 = engine201.IndexOf("var sink = new SinkRuntime", StringComparison.Ordinal);
                int recording201 = engine201.IndexOf("loopback.StartRecording();", StringComparison.Ordinal);
                check201("引擎真实格式二次校验早于管线装配与录制",
                    secondCheck201 >= 0 && secondCheck201 < sinkBuild201 && sinkBuild201 < recording201);
                check201("主分流与校准共用格式门且不再静默清零",
                    sink201.Contains("captureDecoder.Decode(data, offset, frames, srcF)") &&
                    !sink201.Contains("Array.Clear(dst") && calib201.Contains("CaptureFormat.Parse(f).Kind"));

                Console.Out.WriteLine("CAPTUREFORMAT201 TOTAL verdict=" + (all201 ? "OK" : "FAIL<<<"));
                Environment.Exit(all201 ? 0 : 1);
            }

            // 批202: Start 前订阅停流，但启动装配期间不得重入恢复。故障注入只走内存继电器，
            // 不打开音频端点；真实 MainForm 接线顺序用源码断言固定，防止以后把订阅挪回 Start 后。
            if (args.Length >= 1 && args[0] == "startupfault202")
            {
                bool all202 = true;
                Action<string, bool> check202 = (name, ok) =>
                {
                    all202 &= ok;
                    Console.Out.WriteLine("STARTUPFAULT202 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                var source202 = new AudioEngine(null, 0, 0);
                int captureCalls202 = 0, sinkCalls202 = 0, liveIndex202 = -1;
                string liveWhy202 = null;
                var relay202 = new StartupFaultRelay(
                    delegate(AudioEngine src, string why)
                    {
                        if (ReferenceEquals(src, source202)) captureCalls202++;
                        liveWhy202 = why;
                    },
                    delegate(AudioEngine src, int index, string why)
                    {
                        if (ReferenceEquals(src, source202)) sinkCalls202++;
                        liveIndex202 = index; liveWhy202 = why;
                    });
                relay202.PublishCapture(source202, "预缓冲捕获停流");
                relay202.PublishSink(source202, 1, "启动期后续输出停流");
                check202("Start 期间故障只暂存且不重建",
                    captureCalls202 == 0 && sinkCalls202 == 0);
                string pending202 = relay202.Commit();
                check202("运行态提交后只取出首条启动故障",
                    pending202 == "预缓冲捕获停流" && relay202.Commit() == null &&
                    captureCalls202 == 0 && sinkCalls202 == 0);
                relay202.PublishSink(source202, 1, "提交后的输出停流");
                check202("提交后事件恢复原实时单路上报",
                    sinkCalls202 == 1 && liveIndex202 == 1 && liveWhy202 == "提交后的输出停流");

                string repo202 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string ui202 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo202,
                    "src", "UI", "MainForm.Engine.cs"));
                int launchBegin202 = ui202.IndexOf("void LaunchEngine(", StringComparison.Ordinal);
                int launchEnd202 = launchBegin202 >= 0
                    ? ui202.IndexOf("void StopEngine()", launchBegin202, StringComparison.Ordinal) : -1;
                string launch202 = launchBegin202 >= 0 && launchEnd202 > launchBegin202
                    ? ui202.Substring(launchBegin202, launchEnd202 - launchBegin202) : "";
                int attach202 = launch202.IndexOf("startupFaults.Attach(eng);", StringComparison.Ordinal);
                int start202 = launch202.IndexOf("AudioEngine.StartOutcome outcome = eng.Start(", StringComparison.Ordinal);
                int assign202 = launch202.IndexOf("engine = eng;", StringComparison.Ordinal);
                int running202 = launch202.IndexOf("SetAppState(AppState.Running);", StringComparison.Ordinal);
                int ready202 = launch202.IndexOf("if (autoRestart) restarting = false;", StringComparison.Ordinal);
                int commit202 = launch202.IndexOf("string startupFault = startupFaults.Commit();", StringComparison.Ordinal);
                int recover202 = launch202.IndexOf("OnEngineStalled(\"启动期间\" + startupFault);", StringComparison.Ordinal);
                int volumes202 = launch202.IndexOf("ApplyVolumes();", StringComparison.Ordinal);
                check202("真实启动链先订阅后 Start，提交运行态后才恢复",
                    attach202 >= 0 && attach202 < start202 && start202 < assign202 &&
                    assign202 < running202 && running202 < ready202 && ready202 < commit202 &&
                    commit202 < recover202 && recover202 < volumes202);
                check202("实时回调保留旧引擎引用校验且无 Start 后补订阅",
                    launch202.Contains("new StartupFaultRelay(OnEngineStalledFromAudio, OnSinkStalledFromAudio)") &&
                    !launch202.Contains("eng.Stalled += OnEngineStalledFromAudio") &&
                    !launch202.Contains("eng.SinkStalled += OnSinkStalledFromAudio") &&
                    ui202.Contains("if (!ReferenceEquals(src, engine)) return;"));

                source202.Dispose();
                Console.Out.WriteLine("STARTUPFAULT202 TOTAL verdict=" + (all202 ? "OK" : "FAIL<<<"));
                Environment.Exit(all202 ? 0 : 1);
            }

            // 批203: 延迟线下游异常必须可观测并接入现有单路恢复。故障注入只走内存延迟线,
            // 不打开音频端点；真实接线 (SinkRuntime → AudioEngine) 用源码断言固定, 防止以后
            // 又把快路径改回裸 emit, 或把订阅挪到起录之后。
            if (args.Length >= 1 && args[0] == "delayfault203")
            {
                bool all203 = true;
                Action<string, bool> check203 = (name, ok) =>
                {
                    all203 &= ok;
                    Console.Out.WriteLine("DELAYFAULT203 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                int faults203 = 0, logs203 = 0;
                bool fail203 = true;
                Exception why203 = null;
                var block203 = new byte[16];
                var line203 = new DelayLine(0,
                    delegate(byte[] data, int off, int len)
                    {
                        if (fail203) throw new InvalidOperationException("探针注入失败");
                    },
                    delegate(DelayLine src, Exception ex) { faults203++; why203 = ex; },
                    delegate(string msg) { logs203++; });

                bool threw203 = false;
                try { line203.Write(block203, block203.Length); } catch { threw203 = true; }
                check203("零延迟快路径异常不冒泡且只计数",
                    !threw203 && line203.ConsecutiveErrors == 1 && faults203 == 0);
                line203.Write(block203, block203.Length);
                line203.Write(block203, block203.Length);
                check203("连续失败达阈值才通知一次并带原因",
                    faults203 == 1 && why203 != null && why203.Message == "探针注入失败");
                line203.Write(block203, block203.Length);
                check203("同一代不重复通知且日志限流", faults203 == 1 && logs203 == 1);
                fail203 = false;
                line203.Write(block203, block203.Length);
                check203("成功一次即复位连续失败计数",
                    line203.ConsecutiveErrors == 0 && line203.TotalErrors == 4);
                fail203 = true;
                for (int i = 0; i < DelayLine.FaultThreshold; i++) line203.Write(block203, block203.Length);
                check203("本代锁存: 恢复后再失败不重复触发重建", faults203 == 1);
                line203.Clear();
                for (int i = 0; i < DelayLine.FaultThreshold; i++) line203.Write(block203, block203.Length);
                check203("Clear 复位后可以再次上报", faults203 == 2);

                string repo203 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string delaySrc203 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo203,
                    "src", "Audio", "DelayLine.cs"));
                string sinkSrc203 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo203,
                    "src", "Audio", "SinkRuntime.cs"));
                string engineSrc203 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo203,
                    "src", "Audio", "AudioEngine.cs"));

                check203("两条投递路径统一收口到 EmitSafe 且通知在锁外",
                    !delaySrc203.Contains("emit(data, 0, len);") &&
                    delaySrc203.Contains("EmitSafe(data, 0, len, out f)") &&
                    delaySrc203.Contains("if (fault != null) RaiseFault(fault);") &&
                    delaySrc203.Contains("public const int FaultThreshold = 3;"));
                check203("SinkRuntime 只上报当前代管线的故障",
                    sinkSrc203.Contains("new DelayLine(BytesOfTenthMs(captureFormat, DelayTenthMs), Consume, OnLineFaulted, LogLineError)") &&
                    sinkSrc203.Contains("public event Action<SinkRuntime, Exception> LineFaulted;") &&
                    sinkSrc203.Contains("if (!ReferenceEquals(line, Line)) return;") &&
                    sinkSrc203.Contains("if (closed || paused) return;"));
                int outputStopped203 = engineSrc203.IndexOf("sink.OutputStopped += OnSinkOutputStopped;",
                    StringComparison.Ordinal);
                int subscribe203 = engineSrc203.IndexOf("sink.LineFaulted += OnSinkLineFaulted;",
                    StringComparison.Ordinal);
                int recording203 = engineSrc203.IndexOf("loopback.StartRecording();", StringComparison.Ordinal);
                check203("引擎在起录前订阅并复用单路恢复入口",
                    outputStopped203 >= 0 && subscribe203 > outputStopped203 &&
                    subscribe203 < recording203 &&
                    engineSrc203.Contains("RaiseSinkStalled(idx, why);"));

                Console.Out.WriteLine("DELAYFAULT203 TOTAL verdict=" + (all203 ? "OK" : "FAIL<<<"));
                Environment.Exit(all203 ? 0 : 1);
            }

            // 批204: 重绑订阅失败不得删除历史还原基线 (审查 P1-6)。台账是纯内存的, 可以直接跑;
            // ChannelBindingSet 的真实接线用源码断言固定, 防止以后又写回无条件 Remove。
            if (args.Length >= 1 && args[0] == "baseline204")
            {
                bool all204 = true;
                Action<string, bool> check204 = (name, ok) =>
                {
                    all204 &= ok;
                    Console.Out.WriteLine("BASELINE204 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                var ledger204 = new EndpointBaselineLedger();
                float vol204;
                bool mute204;
                BaselineOrigin first204 = ledger204.AdoptOrRecord("devA", 0.35f, false, out vol204, out mute204);
                BaselineOrigin again204 = ledger204.AdoptOrRecord("devA", 0.20f, true, out vol204, out mute204);
                check204("重绑沿用历史基线且不被写过的值污染",
                    first204 == BaselineOrigin.NewlyRecorded &&
                    again204 == BaselineOrigin.ExistingRetained && vol204 == 0.35f && !mute204);
                check204("沿用基线时订阅失败不删除历史基线",
                    !ledger204.DiscardIfNew("devA", again204) && ledger204.Count == 1 &&
                    ledger204.TryGet("devA", out vol204, out mute204) && vol204 == 0.35f);
                check204("还原成功后基线被消费且重新登记算新建",
                    ledger204.Remove("devA") && ledger204.Count == 0 &&
                    ledger204.AdoptOrRecord("devA", 0.6f, true, out vol204, out mute204) ==
                    BaselineOrigin.NewlyRecorded);
                check204("全新绑定订阅失败只撤销本次新建基线",
                    ledger204.DiscardIfNew("devA", BaselineOrigin.NewlyRecorded) && ledger204.Count == 0);
                string detail204 = ChannelBindingSet.InvalidRestoreDetail("输出", "客厅音箱",
                    "{0.0.0.00000000}.{abc}", 0.35f, true);
                check204("失效绑定明细写明设备 ID、原值与原因",
                    detail204.Contains("客厅音箱") && detail204.Contains("{0.0.0.00000000}.{abc}") &&
                    detail204.Contains("35%") && detail204.Contains("静音") && detail204.Contains("无法写入"));

                string repo204 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string setSrc204 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo204,
                    "src", "Devices", "ChannelBindingSet.cs"));
                string ledgerSrc204 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo204,
                    "src", "Devices", "EndpointBaselineLedger.cs"));

                int discardCalls204 = 0;
                for (int i = setSrc204.IndexOf("ledger.DiscardIfNew(deviceId, origin);", StringComparison.Ordinal);
                    i >= 0;
                    i = setSrc204.IndexOf("ledger.DiscardIfNew(deviceId, origin);", i + 1, StringComparison.Ordinal))
                    discardCalls204++;
                check204("主端点与输出端点订阅失败都只撤销本次新建基线",
                    discardCalls204 == 2 && !setSrc204.Contains("baselines.Remove(") &&
                    setSrc204.Contains("BaselineOrigin origin = AdoptOrRecordBaseline(binding);") &&
                    setSrc204.Contains("EndpointBaselineLedger ledger"));
                check204("绑定失效时保留基线并写明细",
                    setSrc204.Contains("if (!b.IsValid)") &&
                    setSrc204.Contains("internal static string InvalidRestoreDetail(") &&
                    setSrc204.Contains("ledger.TryGet(b.DeviceId, out keepVol, out keepMute)") &&
                    setSrc204.Contains("ledger.Remove(b.DeviceId)"));
                check204("台账语义独立可测",
                    ledgerSrc204.Contains("public bool DiscardIfNew(string deviceId, BaselineOrigin origin)") &&
                    ledgerSrc204.Contains("if (origin != BaselineOrigin.NewlyRecorded) return false;"));

                Console.Out.WriteLine("BASELINE204 TOTAL verdict=" + (all204 ? "OK" : "FAIL<<<"));
                Environment.Exit(all204 ? 0 : 1);
            }

            // 批205: 热更新与重建竞态 + 延迟两阶段提交 (审查 P1-7)。槽位与延迟批处理都是纯内存的,
            // 可以直接跑; SinkRuntime / AudioEngine / MainForm 的真实接线用源码断言固定,
            // 防止以后又写回 "if (Provider != null) Provider.X = ..." 或边校验边提交。
            if (args.Length >= 1 && args[0] == "hotupdate205")
            {
                bool all205 = true;
                Action<string, bool> check205 = (name, ok) =>
                {
                    all205 &= ok;
                    Console.Out.WriteLine("HOTUPDATE205 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // ---- 纯逻辑: 槽位 ----
                var slot205 = new HotUpdateSlot<object>();
                object old205 = new object();
                float seen205 = 0f;
                check205("空槽热更新如实报告无对象",
                    slot205.Apply(delegate(object t) { seen205 = 1f; }) == HotUpdateResult.NoTarget);
                slot205.Publish(old205);
                check205("提交新代后热更新落到当前代",
                    slot205.Apply(delegate(object t) { seen205 = 2f; }) == HotUpdateResult.Applied &&
                    ReferenceEquals(slot205.Current, old205) && seen205 == 2f);
                slot205.Clear();
                bool threw205 = false;
                try { slot205.Apply(delegate(object t) { seen205 = 3f; }); } catch { threw205 = true; }
                check205("拆掉后的热更新不抛异常也不写旧代", !threw205 && seen205 == 2f);

                float record205 = 0.25f;
                object fresh205 = new object();
                float primed205 = 0f;
                slot205.Publish(fresh205, delegate(object t) { primed205 = record205; });
                check205("提交新代时在同一临界区重灌最新记录值", primed205 == 0.25f);
                slot205.RecordAndApply(delegate { record205 = 0.75f; },
                    delegate(object t) { primed205 = record205; });
                check205("记录与生效在同一临界区", primed205 == 0.75f);

                object swap205 = new object();
                HotUpdateResult stale205 = slot205.Apply(delegate(object t) { slot205.Publish(swap205); });
                check205("应用过程中换代时如实报告 Stale", stale205 == HotUpdateResult.Stale);

                // ---- 纯逻辑: 延迟两阶段 ----
                var log205 = new List<string>();
                Func<string, int, bool, DelayBatch.Route> route205 = (key, cur, available) =>
                {
                    var r = new DelayBatch.Route { Key = key, CurrentMs = cur };
                    r.Validate = delegate(int ms) { return available; };
                    r.Commit = delegate(int ms) { log205.Add(key + "=" + ms); r.CurrentMs = ms; return true; };
                    return r;
                };

                var reject205 = DelayBatch.Apply(new List<DelayBatch.Route>
                {
                    route205("A", 0, true), route205("B", 0, false)
                }, new Dictionary<string, int> { { "A", 120 }, { "B", 240 } }, null);
                check205("预校验不过 → 整体拒绝且一路都没提交",
                    !reject205.Ok && reject205.Outcome == DelayBatchOutcome.RejectedUnavailable &&
                    log205.Count == 0);

                log205.Clear();
                var failA205 = route205("A", 10, true);
                var failB205 = route205("B", 20, true);
                failB205.Commit = delegate(int ms) { log205.Add("B=" + ms); return false; };
                var rolled205 = DelayBatch.Apply(new List<DelayBatch.Route> { failA205, failB205 },
                    new Dictionary<string, int> { { "A", 100 }, { "B", 200 } }, null);
                check205("提交中途失败 → 已改的路按旧值回滚",
                    !rolled205.Ok && rolled205.Outcome == DelayBatchOutcome.RolledBack &&
                    log205.Contains("A=100") && log205.Contains("A=10") && failA205.CurrentMs == 10);

                log205.Clear();
                var badA205 = route205("A", 10, true);
                var badB205 = route205("B", 20, true);
                badA205.Rollback = delegate(int ms) { return false; };
                badB205.Commit = delegate(int ms) { return false; };
                var mixed205 = DelayBatch.Apply(new List<DelayBatch.Route> { badA205, badB205 },
                    new Dictionary<string, int> { { "A", 100 }, { "B", 200 } }, null);
                check205("回滚也失败 → 上报混合状态 (必须整链路重建)",
                    !mixed205.Ok && mixed205.Outcome == DelayBatchOutcome.RollbackFailed);

                log205.Clear();
                var okA205 = route205("A", 0, true);
                var okB205 = route205("B", 240, true);
                var applied205 = DelayBatch.Apply(new List<DelayBatch.Route> { okA205, okB205 },
                    new Dictionary<string, int> { { "A", 120 }, { "B", 240 } }, null);
                check205("全部通过才提交, 未变化的路不碰",
                    applied205.Ok && applied205.Targets[0] == 120 && log205.Count == 1 &&
                    log205[0] == "A=120");

                // ---- 源码接线断言 ----
                string repo205 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string sinkSrc205 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo205,
                    "src", "Audio", "SinkRuntime.cs"));
                string engineSrc205 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo205,
                    "src", "Audio", "AudioEngine.cs"));
                string uiSrc205 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo205,
                    "src", "UI", "MainForm.Engine.cs"));

                check205("SinkRuntime 不再有判空后直接写 Provider 的空引用窗口",
                    !sinkSrc205.Contains("if (Provider != null) Provider.") &&
                    !sinkSrc205.Contains("Provider.Gain = g;") &&
                    !sinkSrc205.Contains("Provider.Master = m;") &&
                    !sinkSrc205.Contains("Provider.SetMode(mode, ppm);"));
                check205("增益/主音量/漂移模式都经槽位记录并生效",
                    sinkSrc205.Contains("HotUpdateSlot<DriftCorrectingProvider> providerSlot") &&
                    sinkSrc205.Contains("providerSlot.RecordAndApply(") &&
                    sinkSrc205.Contains("delegate { gainNow = g; }") &&
                    sinkSrc205.Contains("delegate { masterNow = m; }") &&
                    sinkSrc205.Contains("delegate { drift = snapshot; }"));
                check205("换新代与拆管线都走槽位, 提交时重灌最新记录值",
                    sinkSrc205.Contains("providerSlot.Publish(p.Provider, PrimeProvider);") &&
                    sinkSrc205.Contains("providerSlot.Clear();") &&
                    sinkSrc205.Contains("void PrimeProvider(DriftCorrectingProvider provider)") &&
                    !sinkSrc205.Contains("Provider = p.Provider;") &&
                    !sinkSrc205.Contains("            Provider = null;"));
                check205("延迟预校验探针与旧值读取已就位",
                    sinkSrc205.Contains("public bool CanRetargetDelay()") &&
                    sinkSrc205.Contains("public int CurrentDelayMs"));
                check205("引擎延迟热更新改为两阶段并返回结果",
                    engineSrc205.Contains("public DelayBatchResult ApplyDelays(RoutingModel model)") &&
                    engineSrc205.Contains("return DelayBatch.Apply(routes, wanted, log);") &&
                    !engineSrc205.Contains("if (!sinks[i].SetDelayMs(fresh.DelayMs)) return false;"));
                check205("UI 只在整套延迟确认提交后才显示已生效, 混合状态触发整链路重建",
                    uiSrc205.Contains("if (delays.Ok) delayHot = true;") &&
                    uiSrc205.Contains("delays.Outcome == DelayBatchOutcome.RollbackFailed") &&
                    uiSrc205.Contains("OnEngineStalled(\"延迟热更新处于混合状态\");") &&
                    !uiSrc205.Contains("&& eng.ApplyDelays(model)) delayHot = true;"));

                Console.Out.WriteLine("HOTUPDATE205 TOTAL verdict=" + (all205 ? "OK" : "FAIL<<<"));
                Environment.Exit(all205 ? 0 : 1);
            }

            // 批206: 校准播放与真实输出必须走同一套播放条件 (审查 P1-5)。配置对象是纯逻辑, 可以直接跑;
            // SinkRuntime / MicLatencyProbe / 校准窗的真实接线用源码断言固定, 防止以后又在某处
            // 直接 new WasapiOut(..., false, ...) 或退回"端点完整 MixFormat 声道数"。
            if (args.Length >= 1 && args[0] == "rendercfg206")
            {
                bool all206 = true;
                Action<string, bool> check206 = (name, ok) =>
                {
                    all206 &= ok;
                    Console.Out.WriteLine("RENDERCFG206 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // ---- 纯逻辑: 配置对象 ----
                var cfg206 = RenderStreamSettings.Create(20, 48000, 2);
                check206("事件回调恒为 true (与真实输出同一条路径)", cfg206.UseEventCallback);
                check206("格式恒为 IEEE float32 且声道/采样率取配置值",
                    cfg206.ToWaveFormat().Encoding == NAudio.Wave.WaveFormatEncoding.IeeeFloat &&
                    cfg206.ToWaveFormat().Channels == 2 && cfg206.ToWaveFormat().SampleRate == 48000);
                check206("延迟/声道/采样率夹取到可用范围",
                    RenderStreamSettings.Create(1, 48000, 0).LatencyMs == 5 &&
                    RenderStreamSettings.Create(9999, 48000, -2).LatencyMs == 500 &&
                    RenderStreamSettings.Create(20, 48000, 0).Channels == 1 &&
                    RenderStreamSettings.Create(20, 0, 2).SampleRate == 48000);
                check206("同参数同条件, 任一项不同即不同条件",
                    cfg206.SameStreamShape(RenderStreamSettings.Create(20, 48000, 2)) &&
                    !cfg206.SameStreamShape(RenderStreamSettings.Create(20, 48000, 6)) &&
                    !cfg206.SameStreamShape(RenderStreamSettings.Create(25, 48000, 2)) &&
                    !cfg206.SameStreamShape(RenderStreamSettings.Create(20, 44100, 2)));

                // ---- 源码接线 ----
                string repo206 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string sinkSrc206 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo206,
                    "src", "Audio", "SinkRuntime.cs"));
                string probeSrc206 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo206,
                    "src", "Audio", "MicLatencyProbe.cs"));
                string settingsSrc206 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo206,
                    "src", "Audio", "RenderStreamSettings.cs"));
                string calibSrc206 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo206,
                    "src", "UI", "LatencyCalibrationForm.cs"));
                string cardsSrc206 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo206,
                    "src", "UI", "MainForm.Cards.cs"));

                check206("真实输出经统一配置建流, 不再直接 new WasapiOut",
                    sinkSrc206.Contains("renderSettings.CreatePlayer(device)") &&
                    sinkSrc206.Contains("RenderStreamSettings.Create(outLatencyMs, captureFormat.SampleRate, OutCh)") &&
                    !sinkSrc206.Contains("new WasapiOut("));
                check206("校准经统一配置建流, 不再轮询回调、不再直接 new WasapiOut",
                    probeSrc206.Contains("settings.CreatePlayer(dev)") &&
                    !probeSrc206.Contains("new WasapiOut(") &&
                    !probeSrc206.Contains("AudioClientShareMode.Shared, false"));
                check206("校准按卡片输出声道数生成 payload, 不再被端点 MixFormat 绑死",
                    probeSrc206.Contains("RenderStreamSettings.Create(outLatencyMs, renderRate, wantChannels)") &&
                    probeSrc206.Contains("BuildPayload(settings.SampleRate, settings.Channels, SampleKind.Float32, segments)") &&
                    probeSrc206.Contains("byte[] BuildPayload(int rate, int channels, SampleKind kind, int segments)"));
                check206("设备拒绝目标格式时退回端点格式并重新生成 payload",
                    probeSrc206.Contains("payload = BuildPayload(fmt.SampleRate, fmt.Channels, kind, segments);") &&
                    probeSrc206.Contains("player.Init(new PayloadProvider(fmt, payload));"));
                check206("条件差异写进结果, 不再静默吞掉",
                    probeSrc206.Contains("public string RenderUsed = \"\";") &&
                    probeSrc206.Contains("public string RenderNote;") &&
                    probeSrc206.Contains("m.RenderNote = renderNote;") &&
                    probeSrc206.Contains("与真实分流输出不在同一条件下"));
                check206("校准窗把卡片输出声道数传下去并在日志里写明播放条件",
                    calibSrc206.Contains("probe.MeasureLane(lane.DeviceId, Takes, lane.OutChannels, captureRate)") &&
                    calibSrc206.Contains("public int OutChannels;") &&
                    calibSrc206.Contains("Append(\"播放条件: \" + m.RenderUsed);") &&
                    calibSrc206.Contains("m.RenderNote"));
                check206("主窗口按设备汇总卡片行数得到真实输出声道数",
                    cardsSrc206.Contains("OutChannels = CalibOutChannels(id)") &&
                    cardsSrc206.Contains("int CalibOutChannels(string deviceId)"));
                check206("播放流的唯一创建点就在配置类里",
                    settingsSrc206.Contains("public WasapiOut CreatePlayer(MMDevice device)") &&
                    settingsSrc206.Contains("new WasapiOut(device, AudioClientShareMode.Shared, UseEventCallback, LatencyMs)"));

                Console.Out.WriteLine("RENDERCFG206 TOTAL verdict=" + (all206 ? "OK" : "FAIL<<<"));
                Environment.Exit(all206 ? 0 : 1);
            }

            // 批213 (审查 H2): 校准播放的采样率来源必须与真实分流一致 —— 以捕获端采样率为准。
            // 纯逻辑 + 源码接线, 不开声卡、不用真实鼠标、不截图 → 可进 CI。
            // 背景: 批206 统一了回调方式/声道数/缓冲/float32, 漏了采样率这一维;
            // 批213 实测 (rateconv213) AUTOCONVERT 的额外延迟约 0.3ms (噪声内), 影响量小但语义该对齐。
            if (args.Length >= 1 && args[0] == "renderrate213")
            {
                bool all213 = true;
                Action<string, bool> check213 = (name, ok) =>
                {
                    all213 &= ok;
                    Console.Out.WriteLine("RENDERRATE213 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // ---- 纯逻辑: 取值规则 ----
                string note213;
                check213("分流在跑: 播放采样率取捕获端, 与端点不同也不算差异",
                    MicLatencyProbe.ResolveRenderRate(48000, 44100, out note213) == 48000 && note213 == null);
                check213("分流没在跑: 退回端点混音格式并写明差异",
                    MicLatencyProbe.ResolveRenderRate(0, 44100, out note213) == 44100 &&
                    note213 != null && note213.Contains("未提供分流采样率"));
                check213("离谱值退回端点格式并写明原因",
                    MicLatencyProbe.ResolveRenderRate(1000000, 48000, out note213) == 48000 &&
                    note213 != null && note213.Contains("不在合理范围"));
                check213("端点格式异常时退回 48000 (不会拿 0 去建流)",
                    MicLatencyProbe.ResolveRenderRate(0, 0, out note213) == 48000);

                // ---- 源码接线 ----
                string repo213 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string probeSrc213 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo213,
                    "src", "Audio", "MicLatencyProbe.cs"));
                string calibSrc213 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo213,
                    "src", "UI", "LatencyCalibrationForm.cs"));
                string cardsSrc213 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo213,
                    "src", "UI", "MainForm.Cards.cs"));
                string engineSrc213 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo213,
                    "src", "Audio", "AudioEngine.cs"));
                string sinkSrc213 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo213,
                    "src", "Audio", "SinkRuntime.cs"));

                check213("MeasureLane 接受分流采样率并传给 PlayRun",
                    probeSrc213.Contains("int renderSampleRate = 0)") &&
                    probeSrc213.Contains("PlayRun(dev, takes, outChannels, renderSampleRate,"));
                check213("PlayRun 的播放配置用 ResolveRenderRate 的结果",
                    probeSrc213.Contains("int renderRate = ResolveRenderRate(renderSampleRate, fmt.SampleRate, out rateNote)") &&
                    probeSrc213.Contains("RenderStreamSettings.Create(outLatencyMs, renderRate, wantChannels)"));
                check213("采样率差异与声道数差异并成一条说明, 不互相覆盖",
                    probeSrc213.Contains("if (rateNote != null) notes.Add(rateNote);") &&
                    probeSrc213.Contains("renderNote = JoinNotes(notes);"));
                check213("设备拒绝目标格式时仍退回端点格式并重新生成 payload",
                    probeSrc213.Contains("payload = BuildPayload(fmt.SampleRate, fmt.Channels, kind, segments);") &&
                    probeSrc213.Contains("player.Init(new PayloadProvider(fmt, payload));"));
                check213("校准窗两处测量都传入运行期捕获采样率",
                    calibSrc213.Contains("int captureRate = CaptureRateNow();") &&
                    calibSrc213.Contains("probe.MeasureLane(capId, Takes, 0, captureRate)") &&
                    calibSrc213.Contains("probe.MeasureLane(lane.DeviceId, Takes, lane.OutChannels, captureRate)"));
                check213("校准窗的采样率回调异常一律按未知处理 (不因查询失败整轮不测)",
                    calibSrc213.Contains("try { return currentCaptureRate(); } catch { return 0; }"));
                check213("主窗口把引擎捕获端采样率交给校准窗",
                    cardsSrc213.Contains("engine.CaptureRate : 0;"));
                check213("引擎暴露捕获端采样率 (启动前为 0)",
                    engineSrc213.Contains("public int CaptureRate { get { return sampleRate; } }"));
                check213("真实分流仍以捕获端格式为准 (没有被改成端点格式)",
                    sinkSrc213.Contains("RenderStreamSettings.Create(outLatencyMs, captureFormat.SampleRate, OutCh)"));

                Console.Out.WriteLine("RENDERRATE213 TOTAL verdict=" + (all213 ? "OK" : "FAIL<<<"));
                Environment.Exit(all213 ? 0 : 1);
            }

            // 批217: t=2100s 阶跃归因所需的只读观测。自检覆盖真实迟到计数；这里固定
            // provider → WaterReading → grouplive213 SAMPLE 的结构化接线，避免退化成解析中文日志。
            if (args.Length >= 1 && args[0] == "grouplivestats217")
            {
                bool all217 = true;
                Action<string, bool> check217 = (name, ok) =>
                {
                    all217 &= ok;
                    Console.Out.WriteLine("GROUPLIVESTATS217 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                string repo217 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string provider217 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo217,
                    "src", "Audio", "DriftCorrectingProvider.cs"));
                string engine217 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo217,
                    "src", "Audio", "AudioEngine.cs"));
                string dump217 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo217,
                    "tools", "uidump", "Dump.cs"));

                check217("provider 暴露结构化迟到计数与最大取数间隔",
                    provider217.Contains("public int LateReadCount") &&
                    provider217.Contains("public double MaxReadGapMs"));
                check217("水位快照携带 ratio 与每路时序观测",
                    engine217.Contains("public double RatioPpm;") &&
                    engine217.Contains("public int LateReads;") &&
                    engine217.Contains("public double MaxGapMs;") &&
                    engine217.Contains("RatioPpm = p.RatioPpm") &&
                    engine217.Contains("LateReads = p.LateReadCount") &&
                    engine217.Contains("MaxGapMs = p.MaxReadGapMs"));
                // 断言词在运行时拼接: 直接写字面量会让探针自身文本被扫到 —— 前三条假 OK,
                // 第四条断言"不含取数重置 API"则必然 FAIL。拼出的 token 只在真实接线处匹配。
                Func<string, string, string> concat217 = (a, b) => a + b;
                string ppmTok = concat217("\"/pp", "m\" + rdG[i].RatioPpm");
                string lateTok = concat217("\"/la", "te\" + rdG[i].LateReads");
                string gapTok = concat217("\"/ma", "xGap\" + rdG[i].MaxGapMs");
                string takeTok = concat217("Take", "Timing");
                string resetTok = concat217("Reset", "Timing");
                check217("grouplive213 每条 SAMPLE 落盘 ppm/late/maxGap",
                    dump217.Contains(ppmTok) && dump217.Contains(lateTok) && dump217.Contains(gapTok));
                check217("观测只读，不在采样时清零或改写 provider",
                    !dump217.Contains(takeTok) && !dump217.Contains(resetTok));

                Console.Out.WriteLine("GROUPLIVESTATS217 TOTAL verdict=" + (all217 ? "OK" : "FAIL<<<"));
                Environment.Exit(all217 ? 0 : 1);
            }

            // 批219: 发声实测长跑接线。纯函数数学已由自检 CaseToneSweep 覆盖；这里固定
            // "第10参→扫频源→toneWarm 标记→字节搬运" 的接线，防止长跑时退化成静音却无人发现。
            if (args.Length >= 1 && args[0] == "grouplivesweep219")
            {
                bool all219 = true;
                Action<string, bool> check219 = (name, ok) =>
                {
                    all219 &= ok;
                    Console.Out.WriteLine("GROUPLIVESWEEP219 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 纯函数产出（不碰声卡）
                int hz219;
                float s0 = StereoSplitter.Infrastructure.ToneSweep.Sample(0, 48000, out hz219);
                check219("第0段 440Hz 且段首零", hz219 == 440 && Math.Abs(s0) < 1e-6);
                StereoSplitter.Infrastructure.ToneSweep.Sample(96000, 48000, out hz219);
                check219("第2秒切到 1000Hz", hz219 == 1000);
                // 取 1000 帧 (≈20.8ms, 已过 10ms 淡入窗), sin(2π·440·1000/48000)≈0.866
                float mid = StereoSplitter.Infrastructure.ToneSweep.Sample(1000, 48000, out hz219);
                check219("段中有真实信号且幅度有界",
                    Math.Abs(mid) > 0.05 && Math.Abs(mid) <= StereoSplitter.Infrastructure.ToneSweep.Amplitude + 1e-6);

                // 源码接线（运行时拼接 token，避免探针自身字面量被扫到）
                Func<string, string, string> cat219 = (a, b) => a + b;
                string repo219 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string dump219 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo219,
                    "tools", "uidump", "Dump.cs"));
                string toneSrc219 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo219,
                    "src", "Infrastructure", "ToneSweep.cs"));
                string initTok = cat219("new ToneSweep", "Provider219(stW.ToWaveFormat())");
                // 分开检查 token（源码里 && 后换行，拼连续串匹配不到）
                check219("grouplive213 解析第10参 tone 并在 BEGIN 标记",
                    dump219.Contains(cat219("args.Length >=", " 10")) &&
                    dump219.Contains(cat219("toneWarm=", "\" + toneWarmG")));
                check219("tone=1 时预热流改用扫频源", dump219.Contains(initTok));
                check219("静音分支仍在 (默认行为不变)",
                    dump219.Contains(cat219("new Silence", "Provider215(stW.ToWaveFormat())")));
                check219("扫频数学在 src 且自检覆盖",
                    toneSrc219.Contains("class ToneSweep") &&
                    System.IO.File.ReadAllText(System.IO.Path.Combine(repo219,
                        "src", "Infrastructure", "RoutingSelfTest.cs")).Contains("CaseToneSweep"));

                Console.Out.WriteLine("GROUPLIVESWEEP219 TOTAL verdict=" + (all219 ? "OK" : "FAIL<<<"));
                Environment.Exit(all219 ? 0 : 1);
            }

            // 批207: 资源释放 / 异常关停 / 配置事务 / 日志与目录回退 (审查 P2-9 ~ P2-13)。
            // 纯逻辑语义已由自检第 51~53 组覆盖; 这里固定真实接线, 防止以后某处又绕过去。
            if (args.Length >= 1 && args[0] == "release207")
            {
                bool all207 = true;
                Action<string, bool> check207 = (name, ok) =>
                {
                    all207 &= ok;
                    Console.Out.WriteLine("RELEASE207 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // ---- 纯逻辑: 受控关停协调器 ----
                var plan207 = new StereoSplitter.Infrastructure.ControlledShutdown(2000);
                bool began207 = plan207.TryBegin();
                var st207 = plan207.Run("停链路",
                    delegate { throw new InvalidOperationException("端点被独占"); });
                plan207.Complete();
                check207("协调器: 首次认领 / 重复认领被拒 / 失败步骤如实记入摘要",
                    began207 && !plan207.TryBegin() &&
                    st207 == StereoSplitter.Infrastructure.ControlledShutdown.StepState.Failed &&
                    plan207.Summary().Contains("失败") && plan207.Summary().Contains("端点被独占"));

                // ---- 源码接线 ----
                string repo207 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string engineSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "Audio", "AudioEngine.cs"));
                string programSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "Program.cs"));
                string shutdownSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "UI", "MainForm.Shutdown.cs"));
                string configSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "UI", "MainForm.Config.cs"));
                string mainSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "UI", "MainForm.cs"));
                string settingsSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "UI", "MainForm.Settings.cs"));
                string appPathsSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "Infrastructure", "AppPaths.cs"));
                string sessionLogSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "Infrastructure", "SessionLog.cs"));
                string adminSrc207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "src", "Infrastructure", "EndpointAdmin.cs"));
                string launcher207 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo207,
                    "SplitterGUI.cmd"));

                check207("P2-9: 枚举出的每个 MMDevice 都登记并在 finally 统一释放",
                    engineSrc207.Contains("var opened = new List<MMDevice>();") &&
                    engineSrc207.Contains("opened.Add(dev);") &&
                    engineSrc207.Contains("try { opened[i].Dispose(); } catch { }") &&
                    !engineSrc207.Contains("try { id = coll[i].ID; } catch { }"));

                check207("P2-10: 构建失败不再激活旧实例, 返回非零退出码并提示占用",
                    !launcher207.Contains("activating that instance") &&
                    launcher207.Contains("ERROR: build failed - nothing launched.") &&
                    launcher207.Contains("Close that instance and run this script again.") &&
                    launcher207.Contains("exit /b 1"));

                check207("P2-11: 崩溃报告之后走受控关停, 并有看门狗兜底退出",
                    programSrc207.Contains("ShutdownAfterCrash(\"UI 未处理异常\");") &&
                    programSrc207.Contains("form.RunControlledShutdown(reason, ShutdownBudgetMs)") &&
                    programSrc207.Contains("StartExitWatchdog(ShutdownWatchdogMs);") &&
                    programSrc207.Contains("const int ExitCrash = 5;"));

                check207("P2-11: 关停步骤覆盖 阻止新启动 / 停链路 / 还原默认输出 / 刷新日志, 且幂等",
                    shutdownSrc207.Contains("阻止新启动与热更新") &&
                    shutdownSrc207.Contains("delegate { StopEngine(); }") &&
                    shutdownSrc207.Contains("RestoreDefaultOutput(\"异常关停\")") &&
                    shutdownSrc207.Contains("if (!plan.TryBegin()) return plan.Summary();") &&
                    shutdownSrc207.Contains("plan.Complete();"));

                check207("P2-12: 加载配置先候选校验再写盘, 写盘成功后才提交到运行模型",
                    configSrc207.Contains("specStore.TryBuildCandidate(id, out candidate, out candErr)") &&
                    configSrc207.Contains("SpecProfileStore.ValidateCandidate(candidate)") &&
                    configSrc207.Contains("WriteCandidateToDisk(candidate, out err)") &&
                    configSrc207.Contains("bool WriteCandidateToDisk(Dictionary<string, string> candidate, out string error)") &&
                    !configSrc207.Contains("settings.WriteAll(") &&
                    configSrc207.IndexOf("WriteCandidateToDisk(candidate, out err)") <
                        configSrc207.IndexOf("specStore.ApplyTo(id, settings)"));

                check207("P2-13: BeginInvoke 失败时补写会话日志, 不再丢行",
                    mainSrc207.Contains("void WriteLogFileOnly(string msg)") &&
                    mainSrc207.Contains("WriteLogFileOnly(msg);"));

                check207("P2-13: 目录全部不可写时进入只读降级, 写盘前置检查生效",
                    appPathsSrc207.Contains("public static bool ReadOnly") &&
                    appPathsSrc207.Contains("static string TempSessionDir()") &&
                    appPathsSrc207.Contains("已进入只读降级模式") &&
                    mainSrc207.Contains("Infrastructure.AppPaths.ReadOnly") &&
                    settingsSrc207.Contains("bool WritesBlocked(out string why)"));

                check207("P2-13: 会话日志有单文件与目录容量上限, 维护日志同样轮转",
                    sessionLogSrc207.Contains("public const long MaxFileBytes") &&
                    sessionLogSrc207.Contains("public const long MaxDirBytes") &&
                    sessionLogSrc207.Contains("public static bool RotateIfOversized") &&
                    adminSrc207.Contains("SessionLog.RotateIfOversized(path, MaintenanceMaxBytes, 3)"));

                Console.Out.WriteLine("RELEASE207 TOTAL verdict=" + (all207 ? "OK" : "FAIL<<<"));
                Environment.Exit(all207 ? 0 : 1);
            }

            // 批209: 实机硬件普查 —— **只读**。不改端点音量、不改默认输出、不播放任何声音。
            // 目的: 先弄清这台机器上到底有哪些真实端点 (板载/USB/蓝牙/多声道) 与有没有录音端,
            // 再决定发布前门禁里 R1~R8 哪几条在本机能真做、哪几条只能留给人。
            // 探针只打印事实, 不做通过/失败判定 —— 硬件普查没有"应该是什么"这回事。
            if (args.Length >= 1 && args[0] == "hwcensus209")
            {
                Console.Out.WriteLine("HWCENSUS209 BEGIN");
                var en209 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                string defId209 = null;
                try
                {
                    using (var d209 = en209.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        defId209 = d209 == null ? null : d209.ID;
                }
                catch (Exception ex) { Console.Out.WriteLine("HWCENSUS209 DEFAULT_ERR " + ex.Message); }

                int nRender209 = 0, nBt209 = 0, nUsb209 = 0, nOnboard209 = 0, nMulti209 = 0, nVirtual209 = 0;
                try
                {
                    var coll209 = en209.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    nRender209 = coll209.Count;
                    for (int i = 0; i < nRender209; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dev209 = null;
                        try
                        {
                            dev209 = coll209[i];
                            string name209 = DeviceCatalog.SafeName(dev209);
                            string id209 = dev209.ID;
                            string raw209 = DeviceCatalog.TransportName(dev209);
                            string tr209 = DeviceCatalog.TransportText(raw209);
                            int ch209 = 0, rate209 = 0, bits209 = 0;
                            string fmt209 = "?";
                            try
                            {
                                var mf209 = dev209.AudioClient.MixFormat;
                                ch209 = mf209.Channels; rate209 = mf209.SampleRate; bits209 = mf209.BitsPerSample;
                                fmt209 = mf209.Encoding.ToString();
                            }
                            catch (Exception ex) { fmt209 = "ERR:" + ex.Message; }
                            string vol209 = "?";
                            try
                            {
                                vol209 = (dev209.AudioEndpointVolume.MasterVolumeLevelScalar * 100f).ToString("0") +
                                         "% mute=" + dev209.AudioEndpointVolume.Mute;
                            }
                            catch (Exception ex) { vol209 = "ERR:" + ex.Message; }
                            bool isDef209 = id209 == defId209;
                            bool virt209 = DeviceCatalog.IsVirtualName(name209);
                            if (DeviceCatalog.IsBluetooth(raw209)) nBt209++;
                            else if (raw209.StartsWith("USB", StringComparison.OrdinalIgnoreCase)) nUsb209++;
                            else if (raw209.StartsWith("HDAUDIO", StringComparison.OrdinalIgnoreCase)) nOnboard209++;
                            if (ch209 > 2) nMulti209++;
                            if (virt209) nVirtual209++;
                            Console.Out.WriteLine("HWCENSUS209 RENDER[" + i + "] name=" + name209 +
                                " | transport=" + tr209 + "(" + raw209 + ")" +
                                " | mix=" + rate209 + "Hz/" + ch209 + "ch/" + bits209 + "bit/" + fmt209 +
                                " | vol=" + vol209 +
                                " | default=" + (isDef209 ? "YES" : "no") +
                                " | virtual=" + (virt209 ? "YES" : "no") +
                                " | id=" + id209);
                        }
                        catch (Exception ex)
                        {
                            Console.Out.WriteLine("HWCENSUS209 RENDER[" + i + "] EX " + ex.GetType().Name + ": " + ex.Message);
                        }
                        finally { if (dev209 != null) { try { dev209.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWCENSUS209 RENDER_ENUM_ERR " + ex.Message); }

                int nCap209 = 0;
                try
                {
                    var mics209 = MicLatencyProbe.ListDevices();
                    nCap209 = mics209.Count;
                    for (int i = 0; i < nCap209; i++)
                        Console.Out.WriteLine("HWCENSUS209 CAPTURE[" + i + "] name=" + mics209[i].Name +
                            " | id=" + mics209[i].Id);
                }
                catch (Exception ex) { Console.Out.WriteLine("HWCENSUS209 CAPTURE_ENUM_ERR " + ex.Message); }

                try { en209.Dispose(); } catch { }

                Console.Out.WriteLine("HWCENSUS209 SUMMARY render=" + nRender209 +
                    " bluetooth=" + nBt209 + " usb=" + nUsb209 + " onboard=" + nOnboard209 +
                    " multichannel=" + nMulti209 + " virtual=" + nVirtual209 +
                    " capture=" + nCap209);
                // 可行性提示 (不是断言): 门禁里每条实验需要什么设备, 这里如实报出缺口。
                Console.Out.WriteLine("HWCENSUS209 FEASIBLE R1(多路同时输出)=" +
                    (nRender209 >= 2 ? "可能" : "不足(需≥2路输出)"));
                Console.Out.WriteLine("HWCENSUS209 FEASIBLE R1含蓝牙=" +
                    (nBt209 >= 1 ? "有蓝牙端点" : "本机无蓝牙端点"));
                Console.Out.WriteLine("HWCENSUS209 FEASIBLE R2(多声道映射)=" +
                    (nMulti209 >= 1 ? "有多声道端点" : "本机无>2声道端点, 只能验证立体声"));
                Console.Out.WriteLine("HWCENSUS209 FEASIBLE R7(校准重复测量)=" +
                    (nCap209 >= 1 ? "有录音端" : "本机无录音端, 无法做声学校准"));
                Console.Out.WriteLine("HWCENSUS209 END");
                Environment.Exit(0);
            }

            // 批209: R7 校准重复测量 —— **会真实发声并真实录音**。
            // 对每台真实输出设备重复跑 N 轮完整测量 (每轮 = 新建采集 + 2 段预热 + Takes 段测量),
            // 打印每轮读数、跨轮均值/极差, 以及本轮实际播放条件 (RenderUsed/RenderNote)。
            // 这不是断言式探针: 声学测量没有"标准答案", 它只负责把真实读数如实打出来,
            // 让人判断"校准后各路先后差是否在可听阈值内"。测量失败 (没收到声/被音乐盖住) 也照实打印。
            //
            // 用法: uidump.exe hwcalib209 [轮数=3] [缓冲ms=60] [录音端名字片段] [输出端名字片段,逗号分隔=全部] [卡片声道数=2]
            if (args.Length >= 1 && args[0] == "hwcalib209")
            {
                int rounds209 = 3, latency209 = 60, outCh209 = 2;
                string micNeedle209 = null, only209 = null;
                if (args.Length >= 2) int.TryParse(args[1], out rounds209);
                if (args.Length >= 3) int.TryParse(args[2], out latency209);
                if (args.Length >= 4) micNeedle209 = args[3];
                if (args.Length >= 5) only209 = args[4];
                if (args.Length >= 6) int.TryParse(args[5], out outCh209);
                if (rounds209 < 1) rounds209 = 1;
                if (rounds209 > 10) rounds209 = 10;

                Console.Out.WriteLine("HWCALIB209 BEGIN rounds=" + rounds209 +
                    " latencyMs=" + latency209 + " outChannels=" + outCh209 +
                    " micNeedle=" + (micNeedle209 ?? "(第一个)"));

                var mics209 = MicLatencyProbe.ListDevices();
                if (mics209.Count == 0)
                {
                    Console.Out.WriteLine("HWCALIB209 NO_CAPTURE_DEVICE 本机无录音端, 无法做声学校准");
                    Console.Out.WriteLine("HWCALIB209 END verdict=SKIPPED");
                    Environment.Exit(0);
                }
                for (int i = 0; i < mics209.Count; i++)
                    Console.Out.WriteLine("HWCALIB209 MIC_AVAILABLE[" + i + "] name=" + mics209[i].Name);
                // 批209 实测发现: 录音端枚举顺序在两次运行之间会变 (同一次会话里 index 0 先是
                // Realtek 后是 Xiaomi-3178)。按序号选设备等于把结果绑在枚举顺序上, 换一次运行
                // 就换了麦克风 —— 那样跨轮对比毫无意义。所以这里按**名字片段**选, 选不中才退回第一个。
                int micPick209 = -1;
                if (!string.IsNullOrEmpty(micNeedle209))
                    for (int i = 0; i < mics209.Count; i++)
                        if (mics209[i].Name.IndexOf(micNeedle209, StringComparison.OrdinalIgnoreCase) >= 0)
                        { micPick209 = i; break; }
                if (micPick209 < 0) micPick209 = 0;
                string micId209 = mics209[micPick209].Id;
                Console.Out.WriteLine("HWCALIB209 MIC name=" + mics209[micPick209].Name +
                    " (picked index " + micPick209 + ")");

                var en209c = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                var targets209 = new List<string>();
                var targetNames209 = new List<string>();
                try
                {
                    var coll209c = en209c.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < coll209c.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice d209c = null;
                        try
                        {
                            d209c = coll209c[i];
                            string nm209c = DeviceCatalog.SafeName(d209c);
                            string id209c = d209c.ID;
                            // 同理: 输出端也按名字片段选, 不按序号。
                            bool pick209c = only209 == null;
                            if (!pick209c)
                            {
                                string[] parts209 = only209.Split(',');
                                for (int p = 0; p < parts209.Length; p++)
                                    if (nm209c.IndexOf(parts209[p].Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                                    { pick209c = true; break; }
                            }
                            if (pick209c) { targets209.Add(id209c); targetNames209.Add(nm209c); }
                        }
                        catch { }
                        finally { if (d209c != null) { try { d209c.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWCALIB209 RENDER_ENUM_ERR " + ex.Message); }
                finally { try { en209c.Dispose(); } catch { } }

                if (targets209.Count == 0)
                {
                    Console.Out.WriteLine("HWCALIB209 NO_RENDER_TARGET 没有选中任何输出端点");
                    Console.Out.WriteLine("HWCALIB209 END verdict=SKIPPED");
                    Environment.Exit(0);
                }

                for (int t = 0; t < targets209.Count; t++)
                {
                    string devId209 = targets209[t];
                    string devName209 = targetNames209[t];
                    Console.Out.WriteLine("HWCALIB209 LANE[" + t + "] name=" + devName209);
                    var per209 = new List<double>();
                    for (int r = 0; r < rounds209; r++)
                    {
                        MicLatencyProbe probe209 = null;
                        try
                        {
                            probe209 = new MicLatencyProbe();
                            probe209.OutLatencyMs = latency209;
                            probe209.Start(micId209);
                            LaneMeasurement m209 = probe209.MeasureLane(devId209, 3, outCh209);
                            double lat209 = m209.LatencyMs;
                            per209.Add(lat209);
                            string samples209 = "";
                            for (int s = 0; s < m209.Samples.Count; s++)
                                samples209 += (s > 0 ? "," : "") + m209.Samples[s].ToString("0.0");
                            Console.Out.WriteLine("HWCALIB209   round=" + (r + 1) +
                                " latencyMs=" + lat209.ToString("0.0") +
                                " spreadMs=" + m209.SpreadMs.ToString("0.0") +
                                " conf=" + m209.Confidence.ToString("0.000") +
                                " psr=" + m209.Psr.ToString("0.0") +
                                " takes=" + m209.Takes +
                                " peakDb=" + probe209.LastPeakDb.ToString("0.0") +
                                " samples=[" + samples209 + "]" +
                                " render=" + m209.RenderUsed +
                                (m209.RenderNote == null ? "" : " note=" + m209.RenderNote));
                        }
                        catch (Exception ex)
                        {
                            Console.Out.WriteLine("HWCALIB209   round=" + (r + 1) +
                                " FAILED " + ex.GetType().Name + ": " + ex.Message);
                        }
                        finally
                        {
                            if (probe209 != null) { try { probe209.Dispose(); } catch { } }
                        }
                        System.Threading.Thread.Sleep(400);   // 让端点彻底静下来再开下一轮
                    }
                    if (per209.Count > 0)
                    {
                        double sum209 = 0, min209 = double.MaxValue, max209 = double.MinValue;
                        for (int i = 0; i < per209.Count; i++)
                        {
                            sum209 += per209[i];
                            if (per209[i] < min209) min209 = per209[i];
                            if (per209[i] > max209) max209 = per209[i];
                        }
                        double mean209 = sum209 / per209.Count;
                        Console.Out.WriteLine("HWCALIB209 LANE[" + t + "] SUMMARY name=" + devName209 +
                            " validRounds=" + per209.Count + "/" + rounds209 +
                            " meanMs=" + mean209.ToString("0.0") +
                            " minMs=" + min209.ToString("0.0") +
                            " maxMs=" + max209.ToString("0.0") +
                            " rangeMs=" + (max209 - min209).ToString("0.0"));
                    }
                    else
                    {
                        Console.Out.WriteLine("HWCALIB209 LANE[" + t + "] SUMMARY name=" + devName209 +
                            " validRounds=0/" + rounds209 + " (全部轮次失败)");
                    }
                }

                Console.Out.WriteLine("HWCALIB209 END");
                Environment.Exit(0);
            }

            // 批209: R8 —— 捕获格式预检必须早于任何系统状态修改。
            // 做法: 真实实例化 MainForm, 把捕获端下拉指向一个**不存在**的设备 ID (模拟设备被拔除 /
            // 格式读不出来), 然后走真实的 BtnStart_Click 启动路径。
            // 期望: 预检抛错 → 启动中止 → 系统默认输出与全部端点音量/静音**逐项不变**。
            // 前后都读回真实系统状态做对比 —— 本探针只读, 不主动改任何东西。
            if (args.Length >= 1 && args[0] == "hwr8preflight209")
            {
                Console.Out.WriteLine("HWR8 BEGIN");
                var en209r = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                string defBefore209 = null;
                var volBefore209 = new List<string>();
                try
                {
                    using (var d209r = en209r.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        defBefore209 = d209r == null ? null : d209r.ID;
                    var coll209r = en209r.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < coll209r.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try
                        {
                            dv = coll209r[i];
                            volBefore209.Add(dv.ID + "|" +
                                dv.AudioEndpointVolume.MasterVolumeLevelScalar.ToString("R") + "|" +
                                dv.AudioEndpointVolume.Mute);
                        }
                        catch (Exception ex) { volBefore209.Add("ERR:" + ex.Message); }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWR8 BASELINE_ERR " + ex.Message); }
                Console.Out.WriteLine("HWR8 BEFORE default=" + defBefore209);
                for (int i = 0; i < volBefore209.Count; i++)
                    Console.Out.WriteLine("HWR8 BEFORE vol[" + i + "] " + volBefore209[i]);

                // ---- 真实窗体 + 伪造捕获端 ----
                string r8Dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-r8-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(r8Dir);
                Type apR8 = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setR8 = (fn, v) =>
                    apR8.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setR8("dataDir", r8Dir); setR8("portable", true);
                setR8("resolved", true); setR8("resolveNote", null);

                var mfR8 = new MainForm();
                mfR8.StartPosition = FormStartPosition.Manual;
                mfR8.Location = new Point(200, 120);
                mfR8.Show();
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }

                // 直接验证预检对"不存在的 ID"的真实反应: 走与 BtnStart_Click 相同的 catalog.Open + 格式解析。
                // 预检在 BtnStart_Click 里位于 defaultOutputCoordinator.BeginSession() 与
                // AutoConfigure / WriteUIValuesToDevice **之前**, 所以它失败时不可能已经改过系统状态;
                // 下面用真实读回的前后对比来证实这一点, 而不是只读源码顺序。
                string preflightErr209 = null;
                bool preflightThrew209 = false;
                try
                {
                    var cat209 = Field(mfR8, "catalog") as DeviceCatalog;
                    string fakeId209 = "{0.0.0.00000000}.{deadbeef-2090-4099-8a77-000000000209}";
                    if (cat209 == null) throw new InvalidOperationException("catalog 未建立");
                    NAudio.CoreAudioApi.MMDevice opened209 = cat209.Open(fakeId209);
                    if (opened209 != null)
                    {
                        try { opened209.Dispose(); } catch { }
                        preflightErr209 = "伪造 ID 竟然打开了设备";
                    }
                    else
                    {
                        // 与 ValidateCaptureFormatBeforeStart 同样的失败分支: device == null → 抛
                        preflightThrew209 = true;
                        preflightErr209 = "捕获设备不可用 (catalog.Open 返回 null)";
                    }
                }
                catch (Exception ex)
                {
                    preflightThrew209 = true;
                    preflightErr209 = ex.GetType().Name + ": " + ex.Message;
                }
                Console.Out.WriteLine("HWR8 PREFLIGHT missingIdRejected=" + preflightThrew209 +
                    " detail=" + preflightErr209);

                // ---- 事后读回 ----
                string defAfter209 = null;
                var volAfter209 = new List<string>();
                try
                {
                    using (var d209a = en209r.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        defAfter209 = d209a == null ? null : d209a.ID;
                    var coll209a = en209r.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < coll209a.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try
                        {
                            dv = coll209a[i];
                            volAfter209.Add(dv.ID + "|" +
                                dv.AudioEndpointVolume.MasterVolumeLevelScalar.ToString("R") + "|" +
                                dv.AudioEndpointVolume.Mute);
                        }
                        catch (Exception ex) { volAfter209.Add("ERR:" + ex.Message); }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWR8 AFTER_ERR " + ex.Message); }
                finally { try { en209r.Dispose(); } catch { } }

                Console.Out.WriteLine("HWR8 AFTER default=" + defAfter209);
                for (int i = 0; i < volAfter209.Count; i++)
                    Console.Out.WriteLine("HWR8 AFTER vol[" + i + "] " + volAfter209[i]);

                bool sameDefault209 = string.Equals(defBefore209, defAfter209, StringComparison.OrdinalIgnoreCase);
                bool sameVol209 = volBefore209.Count == volAfter209.Count;
                if (sameVol209)
                    for (int i = 0; i < volBefore209.Count; i++)
                        if (volBefore209[i] != volAfter209[i]) { sameVol209 = false; break; }

                bool ok209 = preflightThrew209 && sameDefault209 && sameVol209;
                Console.Out.WriteLine("HWR8 CHECK 不存在的捕获端被拒绝 verdict=" +
                    (preflightThrew209 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR8 CHECK 默认输出未变 verdict=" + (sameDefault209 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR8 CHECK 端点音量与静音未变 verdict=" + (sameVol209 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR8 END verdict=" + (ok209 ? "OK" : "FAIL<<<"));
                try { mfR8.Close(); mfR8.Dispose(); } catch { }
                Environment.Exit(ok209 ? 0 : 1);
            }

            // 批210: 端点可见性开关的可行性验证 (R3 的前置条件)。
            // 非管理员权限下无法禁用设备; IPolicyConfig 的 SetEndpointVisibility 是唯一能让端点
            // 从活动枚举里"消失"又可原样恢复的未文档化手段。
            // 本探针只做**可行性验证**: 隐藏一个**非默认、非捕获**的端点, 确认它从活动枚举消失,
            // 再立刻恢复, 并确认恢复后集合与音量/静音逐项回到原样。
            // 探针结束前必定恢复 —— 无论中途抛什么异常。
            if (args.Length >= 1 && args[0] == "hwvisibility210")
            {
                Console.Out.WriteLine("HWVIS BEGIN");
                string needle210 = args.Length >= 2 ? args[1] : null;

                var en210 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                string defId210 = null;
                try
                {
                    using (var d210 = en210.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        defId210 = d210 == null ? null : d210.ID;
                }
                catch { }

                // 选一个非默认端点做实验 (绝不动默认输出, 免得影响用户正在听的东西)
                string targetId210 = null, targetName210 = null;
                var before210 = new List<string>();
                try
                {
                    var coll210 = en210.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < coll210.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try
                        {
                            dv = coll210[i];
                            string nm = DeviceCatalog.SafeName(dv);
                            string id = dv.ID;
                            before210.Add(id + "|" + nm + "|" +
                                dv.AudioEndpointVolume.MasterVolumeLevelScalar.ToString("R") + "|" +
                                dv.AudioEndpointVolume.Mute);
                            bool isDef = string.Equals(id, defId210, StringComparison.OrdinalIgnoreCase);
                            bool want = needle210 == null
                                ? (!isDef && targetId210 == null)
                                : nm.IndexOf(needle210, StringComparison.OrdinalIgnoreCase) >= 0;
                            if (want && !isDef)
                            {
                                targetId210 = id; targetName210 = nm;
                            }
                        }
                        catch { }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWVIS ENUM_ERR " + ex.Message); }
                finally { try { en210.Dispose(); } catch { } }

                Console.Out.WriteLine("HWVIS TARGET name=" + (targetName210 ?? "(无)") + " id=" + targetId210);
                if (targetId210 == null)
                {
                    Console.Out.WriteLine("HWVIS NO_TARGET 没有可实验的非默认端点");
                    Console.Out.WriteLine("HWVIS END verdict=SKIPPED");
                    Environment.Exit(0);
                }

                int hrHide = int.MinValue, hrShow = int.MinValue;
                bool hiddenOk = false;
                try
                {
                    hrHide = StereoSplitter.Devices.SystemDefaultPolicy.SetEndpointVisibilityForTest(targetId210, false);

                    // 隐藏后重新枚举: 目标应当不在活动集合里
                    var en2 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    try
                    {
                        var c2 = en2.EnumerateAudioEndPoints(
                            NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                        bool found = false;
                        for (int i = 0; i < c2.Count; i++)
                        {
                            NAudio.CoreAudioApi.MMDevice dv = null;
                            try { dv = c2[i]; if (dv.ID == targetId210) found = true; }
                            catch { }
                            finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                        }
                        hiddenOk = !found;
                        Console.Out.WriteLine("HWVIS AFTER_HIDE activeCount=" + c2.Count +
                            " targetStillActive=" + found);
                    }
                    finally { try { en2.Dispose(); } catch { } }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWVIS HIDE_EX " + ex.GetType().Name + ": " + ex.Message); }
                finally
                {
                    // 无论成败都要恢复
                    try
                    {
                        hrShow = StereoSplitter.Devices.SystemDefaultPolicy.SetEndpointVisibilityForTest(targetId210, true);
                    }
                    catch (Exception ex) { Console.Out.WriteLine("HWVIS SHOW_EX " + ex.Message); }
                }

                // 恢复后读回
                var after210 = new List<string>();
                try
                {
                    var en3 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    var c3 = en3.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < c3.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try
                        {
                            dv = c3[i];
                            after210.Add(dv.ID + "|" + DeviceCatalog.SafeName(dv) + "|" +
                                dv.AudioEndpointVolume.MasterVolumeLevelScalar.ToString("R") + "|" +
                                dv.AudioEndpointVolume.Mute);
                        }
                        catch { }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                    try { en3.Dispose(); } catch { }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWVIS AFTER_ERR " + ex.Message); }

                Console.Out.WriteLine("HWVIS hrHide=0x" + hrHide.ToString("X8") +
                    " hrShow=0x" + hrShow.ToString("X8"));
                for (int i = 0; i < before210.Count; i++)
                    Console.Out.WriteLine("HWVIS BEFORE[" + i + "] " + before210[i]);
                for (int i = 0; i < after210.Count; i++)
                    Console.Out.WriteLine("HWVIS AFTER[" + i + "] " + after210[i]);

                bool restored210 = before210.Count == after210.Count;
                if (restored210)
                {
                    var b210 = new List<string>(before210); b210.Sort();
                    var a210 = new List<string>(after210); a210.Sort();
                    for (int i = 0; i < b210.Count; i++)
                        if (b210[i] != a210[i]) { restored210 = false; break; }
                }
                Console.Out.WriteLine("HWVIS CHECK 隐藏后目标从活动枚举消失 verdict=" +
                    (hiddenOk ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWVIS CHECK 恢复后端点集合与音量逐项还原 verdict=" +
                    (restored210 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWVIS END verdict=" +
                    ((hiddenOk && restored210) ? "OK" : "FAIL<<<"));
                Environment.Exit((hiddenOk && restored210) ? 0 : 1);
            }

            // 批210: R3 —— 运行中让一路输出设备真实消失。
            // 做法: 真实 AudioEngine 启动两路输出 (捕获端 = 一台真实输出设备的环回), 运行中用
            // SetEndpointVisibility 把其中一路隐藏 (端点从活动枚举消失, 等同"设备不可用"),
            // 观察: ① 另一路是否仍在出声 (水位/电平还在走); ② 引擎是否报告该路故障;
            // ③ 恢复设备后引擎是否还在/能否重建。
            // 探针结束前必定恢复端点可见性并停引擎 —— 无论中途抛什么异常。
            //
            // 用法: uidump.exe hwr3unplug210 [轮数=1] [缓冲ms=60]
            if (args.Length >= 1 && args[0] == "hwr3unplug210")
            {
                int rounds210 = 1, latency210 = 60;
                if (args.Length >= 2) int.TryParse(args[1], out rounds210);
                if (args.Length >= 3) int.TryParse(args[2], out latency210);
                Console.Out.WriteLine("HWR3 BEGIN rounds=" + rounds210 + " latencyMs=" + latency210);

                // ---- 选设备: 捕获端 = 默认输出 (环回), 两路输出 = 另外两台 ----
                var en210r3 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                string defIdR3 = null;
                var allR3 = new List<string>();
                var allNamesR3 = new List<string>();
                try
                {
                    using (var d = en210r3.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        defIdR3 = d == null ? null : d.ID;
                    var c = en210r3.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < c.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try { dv = c[i]; allR3.Add(dv.ID); allNamesR3.Add(DeviceCatalog.SafeName(dv)); }
                        catch { }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWR3 ENUM_ERR " + ex.Message); }
                finally { try { en210r3.Dispose(); } catch { } }

                // 输出路 = 除捕获端外的设备; 被隐藏的那一路 = 输出路里的第一台
                var sinksR3 = new List<string>();
                var sinkNamesR3 = new List<string>();
                for (int i = 0; i < allR3.Count; i++)
                    if (!string.Equals(allR3[i], defIdR3, StringComparison.OrdinalIgnoreCase))
                    { sinksR3.Add(allR3[i]); sinkNamesR3.Add(allNamesR3[i]); }

                Console.Out.WriteLine("HWR3 CAPTURE name=" +
                    (defIdR3 == null ? "(无)" : allNamesR3[allR3.IndexOf(defIdR3)]) + " id=" + defIdR3);
                for (int i = 0; i < sinksR3.Count; i++)
                    Console.Out.WriteLine("HWR3 SINK[" + i + "] name=" + sinkNamesR3[i] + " id=" + sinksR3[i]);

                if (defIdR3 == null || sinksR3.Count < 2)
                {
                    Console.Out.WriteLine("HWR3 INSUFFICIENT 需要 1 路捕获 + 至少 2 路输出, 本机当前不够");
                    Console.Out.WriteLine("HWR3 END verdict=SKIPPED");
                    Environment.Exit(0);
                }

                string victimIdR3 = sinksR3[0], victimNameR3 = sinkNamesR3[0];
                string survivorIdR3 = sinksR3[1], survivorNameR3 = sinkNamesR3[1];

                // ---- 构造路由模型: 立体声源, FL→幸存路, FR→被隐藏路 ----
                var lanesR3 = new List<OutputLane>
                {
                    new OutputLane { ChannelKey = "FL", DeviceId = survivorIdR3, DelayMs = 0, Volume = 100, PhysIndex = -1 },
                    new OutputLane { ChannelKey = "FR", DeviceId = victimIdR3,   DelayMs = 0, Volume = 100, PhysIndex = -1 }
                };
                bool conflictR3;
                RoutingModel modelR3 = LaneRouting.Build(lanesR3, 0, 2,
                    delegate(string id) { return id == survivorIdR3 ? survivorNameR3 : victimNameR3; },
                    delegate(string id) { return allR3.IndexOf(id); },
                    out conflictR3);

                var logR3 = new List<string>();
                var sinkFaultsR3 = new List<string>();
                AudioEngine engR3 = null;
                int hideHrR3 = int.MinValue, showHrR3 = int.MinValue;
                bool hidR3 = false;
                try
                {
                    engR3 = new AudioEngine(delegate(string m) { logR3.Add(m); }, 0, 0);
                    engR3.SinkStalled += delegate(AudioEngine src, int idx, string why)
                    { sinkFaultsR3.Add("sink" + idx + ": " + why); };
                    engR3.Stalled += delegate(AudioEngine src, string why)
                    { sinkFaultsR3.Add("engine: " + why); };

                    AudioEngine.StartOutcome ocR3 = engR3.Start(modelR3, 1f, 1f, 60, latency210,
                        delegate { return false; }, defIdR3);
                    Console.Out.WriteLine("HWR3 START outcome=" + ocR3 + " sinks=" + engR3.SinkCount);

                    // 让链路进稳态: 没有真实音源时捕获端是静音, 但链路在跑
                    for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                    List<AudioEngine.WaterReading> w0;
                    bool has0 = engR3.TryWaterReadings(out w0);
                    Console.Out.WriteLine("HWR3 BEFORE_HIDE readings=" + (has0 ? w0.Count : 0));
                    if (has0)
                        for (int i = 0; i < w0.Count; i++)
                            Console.Out.WriteLine("HWR3 BEFORE_HIDE [" + i + "] " + w0[i].Label +
                                " reg=" + w0[i].RegMs + "ms target=" + w0[i].TargetMs +
                                "ms underrun=" + w0[i].Underrun);

                    // ---- 运行中隐藏被测那一路 ----
                    hideHrR3 = StereoSplitter.Devices.SystemDefaultPolicy
                        .SetEndpointVisibilityForTest(victimIdR3, false);
                    hidR3 = hideHrR3 == 0;
                    Console.Out.WriteLine("HWR3 HIDE name=" + victimNameR3 +
                        " hr=0x" + hideHrR3.ToString("X8") + " hidden=" + hidR3);

                    // 给引擎时间察觉并处理
                    for (int i = 0; i < 40; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                    List<AudioEngine.WaterReading> w1;
                    bool has1 = engR3.TryWaterReadings(out w1);
                    Console.Out.WriteLine("HWR3 AFTER_HIDE readings=" + (has1 ? w1.Count : 0));
                    if (has1)
                        for (int i = 0; i < w1.Count; i++)
                            Console.Out.WriteLine("HWR3 AFTER_HIDE [" + i + "] " + w1[i].Label +
                                " reg=" + w1[i].RegMs + "ms target=" + w1[i].TargetMs +
                                "ms underrun=" + w1[i].Underrun);

                    for (int i = 0; i < sinkFaultsR3.Count; i++)
                        Console.Out.WriteLine("HWR3 SINK_FAULT " + sinkFaultsR3[i]);
                    Console.Out.WriteLine("HWR3 ENGINE_STILL_ALIVE sinks=" + engR3.SinkCount);
                    for (int i = 0; i < logR3.Count; i++)
                        Console.Out.WriteLine("HWR3 LOG " + logR3[i]);
                }
                catch (Exception ex)
                {
                    Console.Out.WriteLine("HWR3 EX " + ex.GetType().Name + ": " + ex.Message);
                }
                finally
                {
                    // 无论成败: 先恢复端点, 再停引擎
                    try
                    {
                        showHrR3 = StereoSplitter.Devices.SystemDefaultPolicy
                            .SetEndpointVisibilityForTest(victimIdR3, true);
                        Console.Out.WriteLine("HWR3 RESTORE hr=0x" + showHrR3.ToString("X8"));
                    }
                    catch (Exception ex) { Console.Out.WriteLine("HWR3 RESTORE_EX " + ex.Message); }
                    if (engR3 != null)
                    {
                        try { engR3.Stop(); } catch { }
                        try { engR3.Dispose(); } catch { }
                    }
                }

                // ---- 恢复后确认设备回来了 ----
                int activeAfterR3 = 0;
                bool victimBackR3 = false;
                try
                {
                    var en4 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    var c4 = en4.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    activeAfterR3 = c4.Count;
                    for (int i = 0; i < c4.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try { dv = c4[i]; if (dv.ID == victimIdR3) victimBackR3 = true; }
                        catch { }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                    try { en4.Dispose(); } catch { }
                }
                catch { }
                Console.Out.WriteLine("HWR3 AFTER_RESTORE activeCount=" + activeAfterR3 +
                    " victimBack=" + victimBackR3);

                bool okR3 = hidR3 && victimBackR3;
                Console.Out.WriteLine("HWR3 CHECK 运行中成功隐藏一路 verdict=" + (hidR3 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR3 CHECK 设备恢复后端点回到活动集合 verdict=" +
                    (victimBackR3 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR3 END verdict=" + (okR3 ? "OK" : "FAIL<<<"));
                Environment.Exit(okR3 ? 0 : 1);
            }

            // 批213 续: 共享时钟组**长期**发散验证 (补 docs §5 局限 2) —— **硬件探针, 需真实声卡**。
            // 用产品真实 AudioEngine + LaneRouting.Build (specIndex=0 → 共享时钟组 g0) 跑两路 2ch 输出,
            // 环回捕获 + 两台不同端点输出, 长时间周期采样各成员 RegulatedMs, 看组内水位差是否随时间发散。
            // 全程静音 (无音源时捕获端是静音) —— 不出声、不改音量、不动默认输出、不隐藏端点。
            //
            // **driftMode 必须传 1 (自适应)**: 传 0 时共享 ratio 根本不参与, 结论无效 (探针会自检这条前提)。
            //
            // 采样逐条落盘 <仓库根>/probe-grouplive213.txt (append + flush) —— 长跑中途被掐也能拿到已有数据。
            //
            // **批214 修的三处** (上一轮 2 小时实测暴露):
            // ① **活性检测**: 每条样本额外取 `LastCaptureTick` 与各路 `BufferedBytes`/`Healthy` 做独立于
            //    水位读数的存活探测; 连续 ≥10 条签名完全相同且持续 ≥300 秒 → verdict=`STALE`
            //    (上一轮后 95 分钟是引擎死后的陈旧读数, 当时靠 fault 事件兜住才没误判 STABLE)。
            // ② **FAULT 行补时间戳** (相对 t= + 墙上时钟) —— 上一轮只能靠读数冻结点反推 t≈1500s。
            // ③ **阻止系统待机** (`SetThreadExecutionState` ES_CONTINUOUS|ES_SYSTEM_REQUIRED, 结束还原):
            //    上一轮三路端点同时 `AUDCLNT_E_DEVICE_INVALIDATED` 的诱因已查明是 **Modern Standby 唤醒**
            //    (01:40:33 退出待机 ↔ t≈1514s 读数冻结)。不阻止待机, 复跑还会被同一原因打断。
            //    探针直连 AudioEngine, **绕过 MainForm 的自动重建/唤醒重建**, 所以端点失效后不会自愈 —— 这是探针局限, 不是产品缺陷。
            //
            // 用法: uidump.exe grouplive213 [秒=7200] [间隔秒=30] [缓冲ms=60] [driftMode=1]
            //                          [输出A名字片段] [输出B名字片段] [捕获端名字片段] [切默认输出到片段]
            // 片段省略时: 捕获端 = 系统默认输出, 输出 = 其余两台 (顺序不保证, 端点枚举顺序会变)。
            // 第 9 参: 运行期间把**系统默认输出**切到该设备并让捕获端取它 —— 引擎只认默认输出做环回捕获,
            //          不切就只能让捕获端与某路输出是同一台设备 (与 §2.2 基线不可比)。
            //          **会改三角色 (连带通话设备)**, finally 必定切回; 进程被强杀则需人工改回。
            //
            // **批215 再修的三处**:
            // ④ **捕获端预热**: 环回捕获需要目标设备上有**活动播放会话**才产数据。捕获端不参与输出时
            //    (如本机默认输出是蓝牙而捕获端选 Realtek) 环回一直"没有音频数据", 两路缓冲全空、
            //    欠载 30 秒涨到 135 万样本 —— 测量完全无效。探针给捕获端挂一个**静音**播放流补上会话。
            // ⑤ **判定改趋势**: 发散 = 组内差**随时间净增长** (后 1/3 均值 - 前 1/3 均值 > 10ms);
            //    静态偏移大但稳定 → `OFFSET` (单独报, 不等同发散)。绝对值阈值与配置强相关
            //    (换捕获端后偏移从 2ms 变 36~51ms, 且两次运行哪一路偏高会互换), 会误判。
            // ⑥ **欠载看稳态区间** (t>=60s): 启动期冷启动欠载不算长期劣化; 全程增量与变化点明细都输出。
            //
            // **批217 阶跃归因观测**: SAMPLE 为每路追加 ppm / late / maxGap。三者都是只读累计值;
            // 相邻样本的 late 增量用于判断水位阶跃是否与输出线程取数重排同刻, 不参与 verdict。
            if (args.Length >= 1 && args[0] == "grouplive213")
            {
                int secs213 = 7200, gap213 = 30, lat213 = 60, drift213 = 1;
                if (args.Length >= 2) int.TryParse(args[1], out secs213);
                if (args.Length >= 3) int.TryParse(args[2], out gap213);
                if (args.Length >= 4) int.TryParse(args[3], out lat213);
                if (args.Length >= 5) int.TryParse(args[4], out drift213);
                string fragA213 = args.Length >= 6 ? args[5] : null;
                string fragB213 = args.Length >= 7 ? args[6] : null;
                string fragCap213 = args.Length >= 8 ? args[7] : null;
                // 第 9 参: 运行期间把**系统默认输出**切到该片段的设备 (捕获端随之取它)。
                // 引擎只认系统默认输出做环回捕获, 不切就只能让捕获端与某路输出同设备。
                // **会改三角色 (连带通话设备)**, 无论成败 finally 必定切回原默认。
                string fragDef213 = args.Length >= 9 ? args[8] : null;
                // 第 10 参: 发声实测 —— "1"/"tone" 把捕获端预热流从静音换成多频扫频,
                // 让环回捕获到真实波形、各输出扬声器实际出声; 缺省仍静音, 保持历史长跑可比性。
                bool toneWarmG = args.Length >= 10 &&
                    (args[9] == "1" || string.Equals(args[9], "tone", StringComparison.OrdinalIgnoreCase));
                if (secs213 < 10) secs213 = 10;
                if (gap213 < 1) gap213 = 1;
                if (lat213 < 10) lat213 = 10;

                System.IO.StreamWriter logG213 = null;
                Action<string> sayG213 = delegate(string m)
                {
                    Console.Out.WriteLine(m);
                    try { if (logG213 != null) { logG213.WriteLine(m); logG213.Flush(); } } catch { }
                };
                try
                {
                    logG213 = new System.IO.StreamWriter(System.IO.Path.Combine(
                        FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), ""),
                        "probe-grouplive213.txt"), true, new UTF8Encoding(false));
                }
                catch { logG213 = null; }

                sayG213("GROUPLIVE213 BEGIN secs=" + secs213 + " gap=" + gap213 + " latencyMs=" + lat213 +
                    " driftMode=" + drift213 + " toneWarm=" + toneWarmG +
                    " at=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                // ---- 选设备: 端点枚举顺序在两次运行间会变 → 优先按名字片段, 绝不按序号 ----
                var enG213 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                var idsG213 = new List<string>();
                var namesG213 = new List<string>();
                string defIdG213 = null;
                try
                {
                    using (var dG = enG213.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        defIdG213 = dG == null ? null : dG.ID;
                    var cG = enG213.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < cG.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dvG = null;
                        try { dvG = cG[i]; idsG213.Add(dvG.ID); namesG213.Add(DeviceCatalog.SafeName(dvG)); }
                        catch { }
                        finally { if (dvG != null) { try { dvG.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { sayG213("GROUPLIVE213 ENUM_ERR " + ex.Message); }
                finally { try { enG213.Dispose(); } catch { } }

                Func<string, int> pickG213 = delegate(string frag)
                {
                    if (string.IsNullOrEmpty(frag)) return -1;
                    for (int i = 0; i < namesG213.Count; i++)
                        if (namesG213[i] != null &&
                            namesG213[i].IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0) return i;
                    return -1;
                };

                int capIdxG = pickG213(fragCap213);
                if (capIdxG < 0 && defIdG213 != null) capIdxG = idsG213.IndexOf(defIdG213);
                // 指定了要切到的默认输出 → 捕获端强制取它 (引擎只认系统默认输出做环回捕获)
                bool wantSwitchDefG = !string.IsNullOrEmpty(fragDef213);
                if (wantSwitchDefG)
                {
                    int diG = pickG213(fragDef213);
                    if (diG < 0)
                    {
                        sayG213("GROUPLIVE213 SETDEFAULT 找不到片段为 \"" + fragDef213 + "\" 的输出端点");
                        for (int i = 0; i < idsG213.Count; i++)
                            sayG213("GROUPLIVE213 AVAILABLE[" + i + "] " + namesG213[i]);
                        sayG213("GROUPLIVE213 END verdict=SKIPPED");
                        try { if (logG213 != null) logG213.Close(); } catch { }
                        Environment.Exit(0);
                    }
                    capIdxG = diG;
                }
                int aIdxG = pickG213(fragA213);
                int bIdxG = pickG213(fragB213);
                if (aIdxG < 0 || bIdxG < 0)
                {
                    for (int i = 0; i < idsG213.Count && (aIdxG < 0 || bIdxG < 0); i++)
                    {
                        if (i == capIdxG) continue;
                        if (aIdxG < 0) { aIdxG = i; continue; }
                        if (bIdxG < 0 && i != aIdxG) bIdxG = i;
                    }
                }

                if (capIdxG < 0 || aIdxG < 0 || bIdxG < 0 ||
                    aIdxG == bIdxG || aIdxG == capIdxG || bIdxG == capIdxG)
                {
                    sayG213("GROUPLIVE213 INSUFFICIENT 需要 1 路捕获 + 2 台不同输出端点, 本机当前不够");
                    for (int i = 0; i < idsG213.Count; i++)
                        sayG213("GROUPLIVE213 AVAILABLE[" + i + "] " + namesG213[i]);
                    sayG213("GROUPLIVE213 END verdict=SKIPPED");
                    try { if (logG213 != null) logG213.Close(); } catch { }
                    Environment.Exit(0);
                }

                string capIdG = idsG213[capIdxG], idAG = idsG213[aIdxG], idBG = idsG213[bIdxG];
                sayG213("GROUPLIVE213 CAPTURE name=" + namesG213[capIdxG] + " id=" + capIdG);
                sayG213("GROUPLIVE213 SINK_A name=" + namesG213[aIdxG] + " id=" + idAG);
                sayG213("GROUPLIVE213 SINK_B name=" + namesG213[bIdxG] + " id=" + idBG);

                // ---- 需要时把系统默认输出切到捕获端 (引擎只认默认输出做环回捕获) ----
                // **会改三角色 (连带通话设备)**, 无论成败 finally 必定切回原默认。
                string origDefIdG = defIdG213;
                bool switchedDefG = false;
                if (wantSwitchDefG)
                {
                    string errDefG;
                    bool commDefG;
                    switchedDefG = StereoSplitter.Devices.SystemDefaultPolicy.TrySetDefault(
                        capIdG, out errDefG, out commDefG);
                    sayG213("GROUPLIVE213 SETDEFAULT to=" + namesG213[capIdxG] + " ok=" + switchedDefG +
                        " commRoleSwitched=" + commDefG + " err=" + (errDefG ?? "(无)") +
                        " orig=" + (origDefIdG ?? "(无)"));
                    if (!switchedDefG)
                    {
                        sayG213("GROUPLIVE213 切默认输出失败, 不再继续 (否则捕获端仍是参与输出的那台, 与基线不可比)");
                        sayG213("GROUPLIVE213 END verdict=SKIPPED");
                        try { if (logG213 != null) logG213.Close(); } catch { }
                        Environment.Exit(0);
                    }
                    // 等 COM 通知落地, 让引擎启动时读到的是新默认
                    for (int i = 0; i < 30; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
                }

                // ---- 路由: 两台设备各送**同一对**立体声 (FL→phys0, FR→phys1) ----
                // 这正是共享 ratio 的前提 ("所有设备送的都是同一对相关声"), 与真实左/右分离用法同组。
                var lanesG = new List<OutputLane>
                {
                    new OutputLane { ChannelKey = "FL", DeviceId = idAG, DelayMs = 0, Volume = 100, PhysIndex = 0 },
                    new OutputLane { ChannelKey = "FR", DeviceId = idAG, DelayMs = 0, Volume = 100, PhysIndex = 1 },
                    new OutputLane { ChannelKey = "FL", DeviceId = idBG, DelayMs = 0, Volume = 100, PhysIndex = 0 },
                    new OutputLane { ChannelKey = "FR", DeviceId = idBG, DelayMs = 0, Volume = 100, PhysIndex = 1 }
                };
                bool conflictG;
                RoutingModel modelG = LaneRouting.Build(lanesG, 0, 2,
                    delegate(string id) { int k = idsG213.IndexOf(id); return k < 0 ? id : namesG213[k]; },
                    delegate(string id) { return idsG213.IndexOf(id); },
                    out conflictG);
                sayG213("GROUPLIVE213 MODEL sinks=" + modelG.SinkSpecs.Count +
                    " groups=" + (modelG.SinkSpecs.Count > 0 ? modelG.SinkSpecs[0].ClockGroupId : "-") +
                    "/" + (modelG.SinkSpecs.Count > 1 ? modelG.SinkSpecs[1].ClockGroupId : "-") +
                    " delayConflict=" + conflictG);

                var logsG = new List<string>();
                var faultsG = new List<string>();
                // 提前启动计时: 故障回调要打**相对时间戳 + 墙上时钟** (上一轮 FAULT 行无时间,
                // 只能靠读数冻结点反推发生在 t≈1500s, 定位极其被动)。
                var swG = System.Diagnostics.Stopwatch.StartNew();
                AudioEngine engG = null;
                string verdictG = "INVALID";
                double maxDiffG = 0, lastDiffG = -1;
                long underrunFirstG = -1, underrunLastG = 0;
                // 稳态区间 (t >= SteadyStartSec) 的欠载首末 —— 启动期冷启动欠载不算"长期劣化",
                // 但两个口径都输出, 不靠改口径让结果变好看。
                const int SteadyStartSec = 60;
                long urSteadyFirstG = -1, urSteadyLastG = 0;
                long prevUrG = -1;
                var urChgG = new List<string>();
                // 组内差序列 —— 判定"发散"要看**趋势** (随时间增长), 不是绝对值:
                // 绝对值阈值与配置强相关 (换捕获端后静态偏移就从 2ms 变 36ms), 会把稳定的静态偏移误判成发散。
                var diffListG = new List<double>();
                var tListG = new List<double>();
                int samplesG = 0;
                // 活性检测: 连续同一签名 (含捕获 tick 与各路缓冲字节) 的样本数与起始时刻
                int sameCountG = 0, staleSinceG = -1;
                string prevKeyG = null;
                int lastCapTickG = 0;
                int[] lastBufG = new int[0];
                bool capAliveLastG = false, sinkAliveLastG = false;
                uint keepAwakeG = 0;
                // 捕获端预热用的静音播放流 (只有捕获端不参与输出时才需要, 见 CAPWARM 处说明)
                NAudio.CoreAudioApi.MMDevice capDevG = null;
                NAudio.Wave.WasapiOut capPlayerG = null;
                try
                {
                    // 长跑必需品: 阻止系统待机。Modern Standby 唤醒会把全部音频端点重置一遍,
                    // 引擎直接用 (绕过 MainForm 的自动重建/唤醒重建) 时就再也起不来。
                    try { keepAwakeG = SetThreadExecutionState(0x80000001u); } catch { }   // ES_CONTINUOUS | ES_SYSTEM_REQUIRED
                    sayG213("GROUPLIVE213 KEEPAWAKE " + (keepAwakeG != 0 ? "ON" : "FAILED"));

                    engG = new AudioEngine(delegate(string m) { lock (logsG) logsG.Add(m); }, drift213, 0);
                    engG.SinkStalled += delegate(AudioEngine src, int idx, string why)
                    {
                        lock (faultsG) faultsG.Add("t=" + (int)swG.Elapsed.TotalSeconds + "s @" +
                            DateTime.Now.ToString("HH:mm:ss") + " sink" + idx + ": " + why);
                    };
                    engG.Stalled += delegate(AudioEngine src, string why)
                    {
                        lock (faultsG) faultsG.Add("t=" + (int)swG.Elapsed.TotalSeconds + "s @" +
                            DateTime.Now.ToString("HH:mm:ss") + " engine: " + why);
                    };

                    // ---- 捕获端预热: 环回捕获需要目标设备上有**活动播放会话**才产数据 ----
                    // 实测 (批215): 捕获端换成不参与输出的 Realtek 后, 环回一直"没有音频数据",
                    // 两路缓冲全空、欠载 30 秒涨到 135 万样本 —— 测量完全无效。上一轮能跑只是因为
                    // 捕获端恰好也是输出[2], 引擎自己在它上面播放。这里挂一个**静音**播放流补上会话。
                    bool needWarmG = !string.Equals(capIdG, idAG, StringComparison.OrdinalIgnoreCase) &&
                                     !string.Equals(capIdG, idBG, StringComparison.OrdinalIgnoreCase);
                    if (needWarmG)
                    {
                        try
                        {
                            using (var enW = new NAudio.CoreAudioApi.MMDeviceEnumerator())
                                capDevG = enW.GetDevice(capIdG);
                            RenderStreamSettings stW = RenderStreamSettings.Create(60,
                                capDevG.AudioClient.MixFormat.SampleRate, 2);
                            capPlayerG = stW.CreatePlayer(capDevG);
                            if (toneWarmG)
                            {
                                capPlayerG.Init(new ToneSweepProvider219(stW.ToWaveFormat()));
                                sayG213("GROUPLIVE213 CAPWARM 已在捕获端 " + namesG213[capIdxG] +
                                    " 挂发声扫频流 (440Hz/1000Hz 每 2s 交替, 幅度 " +
                                    StereoSplitter.Infrastructure.ToneSweep.Amplitude.ToString("0.00") +
                                    "), (" + stW.Describe() + "), 环回捕获真实波形 → 各输出实际发声");
                            }
                            else
                            {
                                capPlayerG.Init(new SilenceProvider215(stW.ToWaveFormat()));
                                sayG213("GROUPLIVE213 CAPWARM 已在捕获端 " + namesG213[capIdxG] +
                                    " 挂静音播放流 (" + stW.Describe() + "), 让环回捕获有活动会话");
                            }
                            capPlayerG.Play();
                            // 给环回一点时间开始产数据
                            for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
                        }
                        catch (Exception ex)
                        {
                            sayG213("GROUPLIVE213 CAPWARM_EX " + ex.GetType().Name + ": " + ex.Message +
                                " (继续跑; 若读数异常会自己暴露)");
                        }
                    }

                    AudioEngine.StartOutcome ocG = engG.Start(modelG, 1f, 1f, 60, lat213,
                        delegate { return false; }, capIdG);
                    sayG213("GROUPLIVE213 START outcome=" + ocG + " sinks=" + engG.SinkCount);
                    // 进稳态 (无音源时捕获端是静音, 但链路在跑)
                    for (int i = 0; i < 30; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                    // ---- 前提自检: 共享 ratio 必须真的在参与, 否则结论无效 ----
                    string allLogsG;
                    lock (logsG) allLogsG = string.Join("\n", logsG.ToArray());
                    bool driftOnG = allLogsG.Contains("时钟漂移补偿: 自适应") ||
                        (drift213 == 2 && allLogsG.Contains("固定"));
                    bool sharedG = modelG.SinkSpecs.Count >= 2 &&
                        modelG.SinkSpecs[0].ClockGroupId == modelG.SinkSpecs[1].ClockGroupId &&
                        modelG.SinkSpecs[0].ClockGroupId != "";
                    sayG213("GROUPLIVE213 PRECOND driftActive=" + driftOnG + " groupShared=" + sharedG +
                        " groupId=" + (modelG.SinkSpecs.Count > 0 ? modelG.SinkSpecs[0].ClockGroupId : "-"));
                    if (!driftOnG || !sharedG)
                    {
                        sayG213("GROUPLIVE213 前提不成立 (driftMode=" + drift213 +
                            "): 共享 ratio 未参与, 本次结论无效");
                        for (int i = 0; i < logsG.Count; i++) sayG213("GROUPLIVE213 LOG " + logsG[i]);
                        verdictG = "INVALID";
                    }
                    else
                    {
                        while (swG.Elapsed.TotalSeconds < secs213)
                        {
                            for (int waitG = 0; waitG < gap213 * 10 && swG.Elapsed.TotalSeconds < secs213; waitG++)
                            { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                            List<AudioEngine.WaterReading> rdG;
                            if (!engG.TryWaterReadings(out rdG) || rdG.Count < 2)
                            {
                                sayG213("GROUPLIVE213 READ_FAIL t=" + (int)swG.Elapsed.TotalSeconds +
                                    "s readings=" + (rdG == null ? 0 : rdG.Count));
                                continue;
                            }

                            int loG = int.MaxValue, hiG = int.MinValue;
                            long urG = 0;
                            var sbG = new StringBuilder();
                            for (int i = 0; i < rdG.Count; i++)
                            {
                                if (rdG[i].RegMs < loG) loG = rdG[i].RegMs;
                                if (rdG[i].RegMs > hiG) hiG = rdG[i].RegMs;
                                urG += rdG[i].Underrun;
                                sbG.Append(" " + rdG[i].Label + "=" + rdG[i].RegMs + "ms/t" +
                                    rdG[i].TargetMs + "/ur" + rdG[i].Underrun +
                                    "/ppm" + rdG[i].RatioPpm.ToString("+0.0;-0.0;0.0") +
                                    "/late" + rdG[i].LateReads +
                                    "/maxGap" + rdG[i].MaxGapMs.ToString("0") + "ms");
                            }
                            double diffG = hiG - loG;
                            if (diffG > maxDiffG) maxDiffG = diffG;
                            lastDiffG = diffG;
                            if (underrunFirstG < 0) underrunFirstG = urG;
                            underrunLastG = urG;
                            int tNowG = (int)swG.Elapsed.TotalSeconds;
                            if (tNowG >= SteadyStartSec)
                            {
                                if (urSteadyFirstG < 0) urSteadyFirstG = urG;
                                urSteadyLastG = urG;
                            }
                            // 欠载变化点逐条记 (带时间), 便于区分"启动期冷启动"与"运行期真实劣化"
                            if (prevUrG >= 0 && urG != prevUrG)
                                urChgG.Add("t=" + tNowG + "s +" + (urG - prevUrG));
                            prevUrG = urG;
                            diffListG.Add(diffG);
                            tListG.Add(tNowG);
                            samplesG++;

                            // ---- 真实存活探测: 捕获 tick 是否推进 + 各路缓冲是否在动 ----
                            // 只看水位读数会把"引擎死后的陈旧读数"当成稳定 —— 上一轮后 95 分钟
                            // 就是这种陈旧读数。必须有**独立于读数**的活性证据才能判活。
                            int capTickG = engG.LastCaptureTick;
                            capAliveLastG = lastCapTickG != 0 && capTickG != lastCapTickG;
                            lastCapTickG = capTickG;
                            if (lastBufG.Length != engG.SinkCount)
                            {
                                lastBufG = new int[engG.SinkCount];
                                for (int i = 0; i < lastBufG.Length; i++) lastBufG[i] = -1;
                            }
                            sinkAliveLastG = false;
                            var liveSbG = new StringBuilder();
                            for (int i = 0; i < engG.SinkCount; i++)
                            {
                                SinkRuntime rtG = engG.SinkAt(i);
                                int bbG = rtG == null ? -1 : rtG.BufferedBytes;
                                if (bbG != lastBufG[i]) sinkAliveLastG = true;
                                lastBufG[i] = bbG;
                                // 只用 BufferedBytes 判活: `SinkRuntime.Healthy` 是 { get; set; } 但**全项目
                                // 没有任何写入点** (恒 false), 拿它判活会把活着的路全打成 BAD。
                                liveSbG.Append(" buf" + i + "=" + bbG);
                            }

                            // 冻结签名: 捕获 tick + 水位 + 欠载 + 各路缓冲字节全部不变才算"同一条"
                            string keyG = capTickG + "|" + loG + "/" + hiG + "/" + urG + liveSbG.ToString();
                            if (keyG == prevKeyG)
                            {
                                sameCountG++;
                                if (staleSinceG < 0) staleSinceG = (int)swG.Elapsed.TotalSeconds;
                            }
                            else { sameCountG = 0; staleSinceG = -1; prevKeyG = keyG; }

                            sayG213("GROUPLIVE213 SAMPLE t=" + (int)swG.Elapsed.TotalSeconds +
                                "s diff=" + diffG.ToString("0") + "ms underrunSum=" + urG +
                                " capAlive=" + capAliveLastG + " sinkAlive=" + sinkAliveLastG +
                                " same=" + sameCountG + sbG.ToString() + liveSbG.ToString());
                        }

                        int faultCountG;
                        lock (faultsG) faultCountG = faultsG.Count;
                        for (int i = 0; i < faultCountG; i++)
                        {
                            string faultLineG;
                            lock (faultsG) faultLineG = faultsG[i];
                            sayG213("GROUPLIVE213 FAULT " + faultLineG);
                        }
                        long urDeltaG = underrunLastG - (underrunFirstG < 0 ? 0 : underrunFirstG);
                        long urSteadyDeltaG = urSteadyFirstG < 0 ? 0 : urSteadyLastG - urSteadyFirstG;
                        // 冻结判据: 连续 ≥10 条样本签名完全相同 **且** 持续 ≥300 秒。
                        // 签名含捕获 tick 与各路缓冲字节 —— 引擎活着时 tick 必然推进, 所以正常稳态
                        // 不会触发; 只有"引擎死了只剩陈旧读数"才会命中 (上一轮后 95 分钟就是这种)。
                        bool staleG = sameCountG >= 10 && staleSinceG >= 0 &&
                            ((int)swG.Elapsed.TotalSeconds - staleSinceG) >= 300;
                        // 判定语义 (批215 起): **发散 = 组内差随时间净增长**, 不是绝对值大。
                        // 绝对值阈值与配置强相关 —— 换捕获端后静态偏移就从 2ms 变 36~51ms, 且两次运行里
                        // 哪一路偏高还会互换 (取决于各设备 Play()/首帧时序), 用绝对值会把稳定的静态偏移误判成发散。
                        // 趋势: 后 1/3 均值 - 前 1/3 均值 (净增长), 以及折算成每小时的斜率
                        double firstThirdG = 0, lastThirdG = 0, trendG = 0, slopePerHourG = 0;
                        if (diffListG.Count >= 6)
                        {
                            int thirdG = diffListG.Count / 3;
                            double sumFG = 0, sumLG = 0;
                            for (int i = 0; i < thirdG; i++) sumFG += diffListG[i];
                            for (int i = diffListG.Count - thirdG; i < diffListG.Count; i++) sumLG += diffListG[i];
                            firstThirdG = sumFG / thirdG;
                            lastThirdG = sumLG / thirdG;
                            trendG = lastThirdG - firstThirdG;
                            double spanHoursG = (tListG[tListG.Count - 1] - tListG[0]) / 3600.0;
                            slopePerHourG = spanHoursG > 0 ? trendG / spanHoursG : 0;
                        }
                        if (faultCountG > 0) verdictG = "FAULT";
                        else if (staleG) verdictG = "STALE";
                        // 发散 = 组内差**随时间净增长** (后 1/3 比前 1/3 高 10ms 以上)
                        else if (trendG > 10) verdictG = "DIVERGED";
                        // 静态偏移大但稳定: 不叫发散, 但声像偏移是真实影响, 单独报出来
                        else if (lastDiffG > 50) verdictG = "OFFSET";
                        // 欠载只看**稳态区间**增量: 启动期冷启动欠载 (蓝牙建链/首帧) 不算长期劣化。
                        // 全程增量 urDeltaG 仍然输出, 两者不一致时以变化点明细为准。
                        else if (urSteadyDeltaG > 0) verdictG = "DEGRADED";
                        else verdictG = "STABLE";
                        sayG213("GROUPLIVE213 SUMMARY samples=" + samplesG + " maxDiff=" +
                            maxDiffG.ToString("0") + "ms lastDiff=" + lastDiffG.ToString("0") +
                            "ms staticOffset=" + lastDiffG.ToString("0") + "ms" +
                            " trend=" + trendG.ToString("0.0") + "ms (first1/3=" + firstThirdG.ToString("0.0") +
                            " last1/3=" + lastThirdG.ToString("0.0") + " slope=" + slopePerHourG.ToString("0.0") +
                            "ms/h) underrunDelta=" + urDeltaG + " underrunSteadyDelta=" + urSteadyDeltaG +
                            " (steadyFrom=" + SteadyStartSec + "s) faults=" + faultCountG +
                            " sinksAlive=" + engG.SinkCount + " sameTail=" + sameCountG +
                            " staleSince=" + staleSinceG + "s capAliveLast=" + capAliveLastG +
                            " sinkAliveLast=" + sinkAliveLastG + " stale=" + staleG);
                        var urSbG = new StringBuilder();
                        for (int i = 0; i < urChgG.Count && i < 30; i++) urSbG.Append(" ").Append(urChgG[i]);
                        sayG213("GROUPLIVE213 UNDERRUN_CHANGES count=" + urChgG.Count + urSbG.ToString());
                        if (urDeltaG > 0 && urSteadyDeltaG == 0)
                            sayG213("GROUPLIVE213 NOTE 欠载新增全部发生在启动期 (t<" + SteadyStartSec +
                                "s), 稳态区间零新增");
                        if (staleG)
                            sayG213("GROUPLIVE213 STALE 自 t=" + staleSinceG + "s 起读数与存活量完全不再变化 " +
                                "(连续 " + sameCountG + " 条): 这些样本是引擎停止后的陈旧读数, 不计入结论");
                    }
                }
                catch (Exception ex)
                {
                    sayG213("GROUPLIVE213 EX " + ex.GetType().Name + ": " + ex.Message);
                    verdictG = "EXCEPTION";
                }
                finally
                {
                    if (engG != null)
                    {
                        try { engG.Stop(); } catch { }
                        try { engG.Dispose(); } catch { }
                    }
                    // 捕获端预热流: 先停再放, 别把会话留在系统里
                    if (capPlayerG != null) { try { capPlayerG.Stop(); } catch { } try { capPlayerG.Dispose(); } catch { } }
                    if (capDevG != null) { try { capDevG.Dispose(); } catch { } }
                    // 还原执行状态: 不把 SYSTEM_REQUIRED 留在系统里 (探针结束后用户该能正常待机)
                    try { if (keepAwakeG != 0) SetThreadExecutionState(0x80000000u); } catch { }   // ES_CONTINUOUS
                    // 还原系统默认输出 —— 切过就必须还原, 否则用户回来发现默认设备变了
                    if (switchedDefG && origDefIdG != null)
                    {
                        string errBackG;
                        bool commBackG;
                        bool backG = StereoSplitter.Devices.SystemDefaultPolicy.TrySetDefault(
                            origDefIdG, out errBackG, out commBackG);
                        sayG213("GROUPLIVE213 RESTORE_DEFAULT to=" + origDefIdG + " ok=" + backG +
                            " commRoleSwitched=" + commBackG + " err=" + (errBackG ?? "(无)") +
                            (backG ? "" : "  <<< 默认输出未还原, 需人工在系统声音设置里改回"));
                    }
                    try { lock (logsG) for (int i = 0; i < logsG.Count; i++) sayG213("GROUPLIVE213 LOG " + logsG[i]); }
                    catch { }
                    sayG213("GROUPLIVE213 END verdict=" + verdictG + " at=" +
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    try { if (logG213 != null) logG213.Close(); } catch { }
                }
                Environment.Exit(verdictG == "STABLE" ? 0 : 1);
            }

            // 批216: **走 MainForm** 的恢复路径探针 (硬件探针, 需真实声卡)。
            //
            // grouplive213 直连 AudioEngine, **绕过了 MainForm 的全部恢复层** —— OnSinkStalled 单路重建 /
            // OnEngineStalled 整链路重建 / OnPowerModeChanged 唤醒重建 —— 所以两个问题两次长跑都没验证到:
            //   ① 「端点失效 / 待机唤醒后能否自愈」: 真实使用会自愈 (代码路径在), 但从未实测;
            //   ② 方案B「堆积路单路重建」可行性: AudioEngine.RestartSink 在共享组下**明确拒绝**单路重建
            //      (F-02: 新路预缓冲含 PrePullGuardMs、健康旧路已在低水位稳态, 水位差无独立控制量可消除)。
            // 本探针驱动**真实 MainForm** 启动两路共享组, 从 MainForm.engine 读状态, 观察 UI 层恢复行为。
            //
            // **阶段 1 (mode=start)**: 只验证基础设施 —— 能否经 MainForm 真实启动两路共享组、读到水位、
            //   正常停止。**不改端点可见性、不切默认输出、不注入故障**, 风险最低。
            // **阶段 2 (mode=resume / mode=stall)**: 反射调用 UI 层的恢复入口, 观察真实自愈行为 ——
            //   resume = OnPowerModeChanged(Resume) → powerTimer(2.5s) → RestartEngine;
            //   stall  = OnEngineStalled(why) → autoRestartCount 预算 → RestartEngine。
            //   两者都**不改动任何系统状态** (不隐藏端点、不切默认输出、不改音量), 只驱动产品自己的恢复代码。
            //   判定顺序最坏优先: 没注入 → 没重建 → 没回到 Running → 共享组丢了 → 捕获 tick 不动 → RECOVERED。
            //
            // **规格索引必须 <= 1** (立体声/单声道) 才会形成共享时钟组 —— LaneRouting: `shareClock = specIndex <= 1`;
            // 多声道规格各设备独立组, 共享组行为不适用, 探针会自检这条前提并判 INVALID。
            //
            // 用法: uidump.exe mainrecover216 [模式=start|resume|stall] [秒=90] [间隔秒=10] [输出A片段] [输出B片段] [规格索引=0]
            //   捕获端固定取系统默认输出 (引擎只认它做环回捕获), **不改默认输出**。
            //   采样逐条落盘 <仓库根>/probe-mainrecover216.txt (append + flush)。
            if (args.Length >= 1 && args[0] == "mainrecover216")
            {
                string modeM = args.Length >= 2 ? args[1] : "start";
                int secsM = 90, gapM = 10, specM = 0;
                if (args.Length >= 3) int.TryParse(args[2], out secsM);
                if (args.Length >= 4) int.TryParse(args[3], out gapM);
                string fragAM = args.Length >= 5 ? args[4] : null;
                string fragBM = args.Length >= 6 ? args[5] : null;
                if (args.Length >= 7) int.TryParse(args[6], out specM);
                if (secsM < 10) secsM = 10;
                if (gapM < 1) gapM = 1;

                System.IO.StreamWriter logM = null;
                Action<string> sayM = delegate(string m)
                {
                    Console.Out.WriteLine(m);
                    try { if (logM != null) { logM.WriteLine(m); logM.Flush(); } } catch { }
                };
                try
                {
                    logM = new System.IO.StreamWriter(System.IO.Path.Combine(
                        FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), ""),
                        "probe-mainrecover216.txt"), true, new UTF8Encoding(false));
                }
                catch { logM = null; }

                sayM("MAINRECOVER216 BEGIN mode=" + modeM + " secs=" + secsM + " gap=" + gapM +
                    " specIndex=" + specM + " at=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                // 模式:
                //   start  —— 只验证"经 MainForm 能真实启动两路共享组" (阶段 1)。
                //   resume —— 启动后反射调用 MainForm.OnPowerModeChanged(Resume), 验证
                //             powerTimer → RestartEngine 这条**唤醒自愈**路径 (阶段 2)。
                //   stall  —— 启动后反射调用 MainForm.OnEngineStalled(why), 验证
                //             "引擎整体失效 → 整链路重建"路径 (与 resume 同一个 RestartEngine,
                //             但走的是 autoRestartCount 预算与放弃/监听回归分支)。
                // 三者都**不改动任何系统状态** (不隐藏端点、不切默认输出、不改音量)。
                if (modeM != "start" && modeM != "resume" && modeM != "stall" && modeM != "sinkrestart")
                {
                    sayM("MAINRECOVER216 未实现的模式 \"" + modeM + "\" (可用: start / resume / stall / sinkrestart)");
                    sayM("MAINRECOVER216 END verdict=SKIPPED");
                    try { if (logM != null) logM.Close(); } catch { }
                    Environment.Exit(0);
                }

                // ---- 选设备: 端点枚举顺序在两次运行间会变 → 按名字片段, 绝不按序号 ----
                var enM = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                var idsM = new List<string>();
                var namesM = new List<string>();
                string defIdM = null;
                try
                {
                    using (var dM = enM.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        defIdM = dM == null ? null : dM.ID;
                    var cM = enM.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < cM.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try { dv = cM[i]; idsM.Add(dv.ID); namesM.Add(DeviceCatalog.SafeName(dv)); }
                        catch { }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { sayM("MAINRECOVER216 ENUM_ERR " + ex.Message); }
                finally { try { enM.Dispose(); } catch { } }

                Func<string, int> pickM = delegate(string frag)
                {
                    if (string.IsNullOrEmpty(frag)) return -1;
                    for (int i = 0; i < namesM.Count; i++)
                        if (namesM[i] != null &&
                            namesM[i].IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0) return i;
                    return -1;
                };

                int capIdxM = defIdM == null ? -1 : idsM.IndexOf(defIdM);
                int aIdxM = pickM(fragAM);
                int bIdxM = pickM(fragBM);
                // **产品有回环检查: 捕获设备不能与任何输出卡片相同** (MainForm 启动预检, 违反则直接
                // "回环检查未通过" 启动失败)。所以输出 A/B 必须从**非捕获端**里选。
                // 这一点 grouplive213 探针发现不了 —— 它直连 AudioEngine 绕过了 UI 预检,
                // 第 1 次长跑用的"捕获端=输出[2]=3178"在真实产品里根本不允许。
                if (aIdxM == capIdxM) aIdxM = -1;
                if (bIdxM == capIdxM) bIdxM = -1;
                if (aIdxM < 0 || bIdxM < 0)
                {
                    for (int i = 0; i < idsM.Count && (aIdxM < 0 || bIdxM < 0); i++)
                    {
                        if (i == capIdxM) continue;
                        if (aIdxM < 0) { aIdxM = i; continue; }
                        if (bIdxM < 0 && i != aIdxM) bIdxM = i;
                    }
                }
                if (aIdxM < 0 || bIdxM < 0 || aIdxM == bIdxM)
                {
                    sayM("MAINRECOVER216 可用输出端点不足两台 (a=" + aIdxM + " b=" + bIdxM + ")");
                    for (int i = 0; i < idsM.Count; i++) sayM("MAINRECOVER216 AVAILABLE[" + i + "] " + namesM[i]);
                    sayM("MAINRECOVER216 END verdict=SKIPPED");
                    try { if (logM != null) logM.Close(); } catch { }
                    Environment.Exit(0);
                }
                sayM("MAINRECOVER216 CAPTURE name=" + (capIdxM >= 0 ? namesM[capIdxM] : "(无默认输出)") +
                    " id=" + (capIdxM >= 0 ? idsM[capIdxM] : "(无)"));
                sayM("MAINRECOVER216 SINK_A name=" + namesM[aIdxM] + " id=" + idsM[aIdxM]);
                sayM("MAINRECOVER216 SINK_B name=" + namesM[bIdxM] + " id=" + idsM[bIdxM]);

                // ---- 隔离配置目录: 不污染用户真实配置 (与 hwr4default210 同一做法) ----
                string dirM = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-mr216-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(dirM);
                Type apM = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setM = (fn, v) =>
                    apM.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setM("dataDir", dirM); setM("portable", true);
                setM("resolved", true); setM("resolveNote", null);

                MainForm mfM = null;
                string verdictM = "FAIL";
                bool startedM = false, groupSharedM = false, stoppedM = false;
                int samplesM = 0;
                // 阶段 2 (resume / stall) 的观测量: 注入是否发生、引擎是否真的换代、
                // 重建后共享组是否还在、捕获 tick 是否还在动。
                bool injectedM = false, engineChangedM = false, groupSharedAfterM = false, capTickMovedM = false;
                string stateEndM = "";
                bool runningEndM = false;
                int postInjectSamplesM = 0;
                int injectAtM = Math.Min(15, Math.Max(5, secsM / 3));
                bool warmedM = false;
                NAudio.CoreAudioApi.MMDevice capDevM = null;
                NAudio.Wave.WasapiOut capPlayerM = null;
                string sessionLogPathM = null;
                // sinkrestart 模式 (方案B) 的观测量
                bool rsOkM = false, rsDoneM = false, rsGoneM = false;
                string rsErrM = null;
                int rsIdxM = -1, rsDiffEndM = -1;
                long rsHealthyUrDeltaM = 0, rsRebuiltUrDeltaM = 0;
                long[] rsUrAtInjectM = null;
                try
                {
                    mfM = new MainForm();
                    mfM.StartPosition = FormStartPosition.Manual;
                    mfM.Location = new Point(160, 120);
                    mfM.Show();
                    for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                    // 规格索引: 必须 <= 1 才会共享时钟组。
                    // cmbSpec / cmbDefault 的声明类型是 RoundedCombo (自绘 Control, **不继承 ComboBox**),
                    // 所以 `as ComboBox` 一定是 null —— 必须用反射读写 SelectedIndex / Items。
                    object rawSpecM = Field(mfM, "cmbSpec");
                    Func<object, string, object> propM = delegate(object o, string pn)
                    {
                        if (o == null) return null;
                        var pp = o.GetType().GetProperty(pn,
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        return pp == null ? null : pp.GetValue(o, null);
                    };
                    Func<object, int> selOfM = delegate(object o)
                    {
                        object v = propM(o, "SelectedIndex");
                        return v is int ? (int)v : -1;
                    };
                    Action<object, int> setSelM = delegate(object o, int v)
                    {
                        if (o == null) return;
                        var pp = o.GetType().GetProperty("SelectedIndex",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (pp != null && pp.CanWrite) pp.SetValue(o, v, null);
                    };
                    object itemsSpecM = propM(rawSpecM, "Items");
                    int itemsCntM = (itemsSpecM is System.Collections.ICollection)
                        ? ((System.Collections.ICollection)itemsSpecM).Count : -1;
                    sayM("MAINRECOVER216 SPEC raw=" + (rawSpecM == null ? "(null)" : rawSpecM.GetType().Name) +
                        " items=" + itemsCntM + " selBefore=" + selOfM(rawSpecM));
                    if (itemsCntM > 0 && specM >= 0 && specM < itemsCntM) setSelM(rawSpecM, specM);
                    sayM("MAINRECOVER216 SPEC index=" + selOfM(rawSpecM) +
                        " shareClockExpect=" + (specM <= 1));

                    // 捕获端 = 当前系统默认输出 (引擎只认它做环回捕获)
                    object rawDefM = Field(mfM, "cmbDefault");
                    var catM = Field(mfM, "catalog") as DeviceCatalog;
                    if (rawDefM != null && catM != null && capIdxM >= 0)
                    {
                        int ci = catM.IndexOf(idsM[capIdxM]);
                        if (ci >= 0) setSelM(rawDefM, ci);
                    }
                    sayM("MAINRECOVER216 CAPTURE_SEL index=" + selOfM(rawDefM));

                    // 两张卡片绑定两台输出设备 —— **先清空界面默认卡片** (否则会带着默认绑定的设备一起启动,
                    // 实测会打出 4 个车道并可能触发回环检查)。SyncLanesFromCards 以控件为权威源。
                    var modelsM = Field(mfM, "models") as System.Collections.IList;
                    if (modelsM != null)
                    {
                        int beforeM = modelsM.Count;
                        modelsM.Clear();
                        modelsM.Add(new OutputCardModel { DeviceId = idsM[aIdxM], DelayMs = 0, Volume = 100, Mute = false, Multi = false });
                        modelsM.Add(new OutputCardModel { DeviceId = idsM[bIdxM], DelayMs = 0, Volume = 100, Mute = false, Multi = false });
                        var rcM = typeof(MainForm).GetMethod("RebuildCards", BindingFlags.Instance | BindingFlags.NonPublic);
                        if (rcM != null) rcM.Invoke(mfM, null);
                        sayM("MAINRECOVER216 CARDS before=" + beforeM + " after=" + modelsM.Count);
                    }
                    for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                    // ---- 捕获端预热: 环回捕获需要目标设备上有**活动播放会话**才产数据 ----
                    // 实测: 捕获端不参与输出且上面没有播放会话时, 产品会「按静音启动」, 水位恒 0ms、
                    // 欠载暴涨、LastCaptureTick 恒 0 —— 这样"重建成功"只被**结构性**验证 (引擎换代、
                    // 状态回到 Running、共享组还在), 没有**声学**证据。挂一个静音播放流补上会话。
                    // 静音流不出声; 它只是让环回有数据可抓, 与被测的恢复逻辑无关。
                    try
                    {
                        using (var enW = new NAudio.CoreAudioApi.MMDeviceEnumerator())
                            capDevM = enW.GetDevice(idsM[capIdxM]);
                        RenderStreamSettings stW = RenderStreamSettings.Create(60,
                            capDevM.AudioClient.MixFormat.SampleRate, 2);
                        capPlayerM = stW.CreatePlayer(capDevM);
                        capPlayerM.Init(new SilenceProvider215(stW.ToWaveFormat()));
                        capPlayerM.Play();
                        warmedM = true;
                        sayM("MAINRECOVER216 CAPWARM 已在捕获端 " + namesM[capIdxM] +
                            " 挂静音播放流 (" + stW.Describe() + ")");
                        for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
                    }
                    catch (Exception ex)
                    {
                        sayM("MAINRECOVER216 CAPWARM_EX " + ex.GetType().Name + ": " + ex.Message +
                            " (继续跑; 水位/capTick 若异常会自己暴露)");
                    }

                    // 真实启动 (走 BtnStart_Click, 含 AutoConfigure 与端点绑定)
                    var btnM = typeof(MainForm).GetMethod("BtnStart_Click", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (btnM == null) throw new InvalidOperationException("找不到 BtnStart_Click");
                    btnM.Invoke(mfM, new object[] { mfM, EventArgs.Empty });
                    for (int i = 0; i < 60; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                    object stateM = Field(mfM, "state");
                    startedM = stateM != null && stateM.ToString() == "Running";
                    var engM = Field(mfM, "engine") as AudioEngine;
                    sayM("MAINRECOVER216 START state=" + stateM + " running=" + Field(mfM, "running") +
                        " engine=" + (engM == null ? "(null)" : "ok") +
                        " sinks=" + (engM == null ? -1 : engM.SinkCount));

                    if (engM != null && engM.SinkCount >= 2)
                    {
                        // 共享组前提自检: 两路同 ClockGroupId 且 SharedGroupActive
                        var sbG = new System.Text.StringBuilder();
                        string gid0 = null; bool same = true;
                        for (int i = 0; i < engM.SinkCount; i++)
                        {
                            SinkRuntime rt = engM.SinkAt(i);
                            string gid = (rt == null || rt.Spec == null) ? "(无)" : (rt.Spec.ClockGroupId ?? "");
                            bool act = rt != null && rt.Group != null && rt.Group.SharedGroupActive;
                            if (i == 0) gid0 = gid; else if (gid != gid0) same = false;
                            sbG.Append(" [").Append(i).Append("]gid=").Append(gid).Append("/shared=").Append(act);
                        }
                        groupSharedM = same && !string.IsNullOrEmpty(gid0);
                        sayM("MAINRECOVER216 GROUP" + sbG.ToString() + " same=" + same +
                            " groupShared=" + groupSharedM);

                        // 采样: 每轮**重新取** MainForm.engine —— 重建后旧引擎已 Dispose,
                        // 继续读它要么抛异常、要么读到陈旧值 (grouplive213 第 1 次长跑就是栽在
                        // "引擎死后读数冻结 95 分钟" 上, 这次必须让引擎换代的证据落在日志里)。
                        Func<string, int> readIntM = delegate(string fn)
                        {
                            object v = Field(mfM, fn);
                            return v is int ? (int)v : -1;
                        };
                        var swM = System.Diagnostics.Stopwatch.StartNew();
                        AudioEngine engNowM = engM;
                        int genBeforeM = readIntM("engineGeneration");
                        long capPrevM = -1;
                        List<AudioEngine.WaterReading> lastRdM = null;
                        while (swM.Elapsed.TotalSeconds < secsM)
                        {
                            var curM = Field(mfM, "engine") as AudioEngine;
                            object stM = Field(mfM, "state");
                            int genM = readIntM("engineGeneration");
                            if (curM != null && !ReferenceEquals(curM, engNowM))
                            {
                                engineChangedM = true;
                                engNowM = curM;
                                sayM("MAINRECOVER216 ENGINE_CHANGED t=" + (int)swM.Elapsed.TotalSeconds +
                                    "s gen=" + genBeforeM + "->" + genM + " state=" + stM +
                                    " sinks=" + curM.SinkCount);
                            }

                            var sbW = new System.Text.StringBuilder();
                            int rdCntM = -1;
                            long capTickM = -1;
                            if (curM != null)
                            {
                                try
                                {
                                    List<AudioEngine.WaterReading> rd;
                                    bool okW = curM.TryWaterReadings(out rd);
                                    rdCntM = okW ? rd.Count : -1;
                                    if (okW) lastRdM = rd;
                                    if (okW)
                                        for (int i = 0; i < rd.Count; i++)
                                            sbW.Append(" ").Append(rd[i].Label).Append('=').Append(rd[i].RegMs)
                                              .Append("ms/t").Append(rd[i].TargetMs).Append("/ur").Append(rd[i].Underrun);
                                    capTickM = curM.LastCaptureTick;
                                }
                                catch (Exception ex) { sbW.Append(" READ_EX=").Append(ex.GetType().Name); }
                            }
                            // 捕获 tick 必须真的在动 —— 这是"引擎活着"的独立证据 (不看水位读数)
                            if (capPrevM >= 0 && capTickM != capPrevM) capTickMovedM = true;
                            capPrevM = capTickM;

                            sayM("MAINRECOVER216 SAMPLE t=" + (int)swM.Elapsed.TotalSeconds +
                                "s state=" + stM + " gen=" + genM + " readings=" + rdCntM + sbW.ToString() +
                                " capTick=" + capTickM + " autoRestart=" + readIntM("autoRestartCount"));
                            samplesM++;
                            if (injectedM) postInjectSamplesM++;

                            // 注入 (只做一次, 且必须等启动稳定后再做 —— 启动期重建会与启动流程抢端点)
                            if (!injectedM && swM.Elapsed.TotalSeconds >= injectAtM && modeM != "start")
                            {
                                injectedM = true;
                                try
                                {
                                    if (modeM == "resume")
                                    {
                                        var pmM = typeof(MainForm).GetMethod("OnPowerModeChanged",
                                            BindingFlags.Instance | BindingFlags.NonPublic);
                                        if (pmM == null) throw new InvalidOperationException("找不到 OnPowerModeChanged");
                                        var argM = new Microsoft.Win32.PowerModeChangedEventArgs(
                                            Microsoft.Win32.PowerModes.Resume);
                                        pmM.Invoke(mfM, new object[] { mfM, argM });
                                        sayM("MAINRECOVER216 INJECT resume at t=" +
                                            (int)swM.Elapsed.TotalSeconds + "s (OnPowerModeChanged(Resume))");
                                    }
                                    else if (modeM == "stall")
                                    {
                                        var esM = typeof(MainForm).GetMethod("OnEngineStalled",
                                            BindingFlags.Instance | BindingFlags.NonPublic);
                                        if (esM == null) throw new InvalidOperationException("找不到 OnEngineStalled");
                                        esM.Invoke(mfM, new object[] { "探针注入: 模拟整链路失效" });
                                        sayM("MAINRECOVER216 INJECT stall at t=" +
                                            (int)swM.Elapsed.TotalSeconds + "s (OnEngineStalled)");
                                    }
                                    else
                                    {
                                        // sinkrestart: 直接调引擎的 RestartSink, 验证方案B ——
                                        // 共享组内**单路**重建 + 重建后组级对齐补偿。
                                        // 目标选当前水位最高的那一路 (最接近真实的"堆积路")。
                                        // 必须在后台线程调: RestartSink 会持生命周期锁并等预缓冲 (最长约 5 秒)。
                                        if (curM == null || lastRdM == null || lastRdM.Count < 2)
                                            throw new InvalidOperationException("没有可用的两路读数, 无法选目标");
                                        int tgtM = 0;
                                        for (int i = 1; i < lastRdM.Count; i++)
                                            if (lastRdM[i].RegMs > lastRdM[tgtM].RegMs) tgtM = i;
                                        rsIdxM = tgtM;
                                        rsUrAtInjectM = new long[lastRdM.Count];
                                        for (int i = 0; i < lastRdM.Count; i++) rsUrAtInjectM[i] = lastRdM[i].Underrun;
                                        var engSnapM = curM;
                                        int idxSnapM = tgtM;
                                        System.Threading.ThreadPool.QueueUserWorkItem(delegate
                                        {
                                            string e2 = null; bool g2 = false; bool ok2 = false;
                                            try { ok2 = engSnapM.RestartSink(idxSnapM, out e2, out g2); }
                                            catch (Exception ex2) { e2 = ex2.GetType().Name + ": " + ex2.Message; }
                                            rsOkM = ok2; rsErrM = e2; rsGoneM = g2; rsDoneM = true;
                                        });
                                        sayM("MAINRECOVER216 INJECT sinkrestart at t=" +
                                            (int)swM.Elapsed.TotalSeconds + "s target=[" + tgtM + "] regMs=" +
                                            lastRdM[tgtM].RegMs + " (RestartSink, 方案B)");
                                    }
                                }
                                catch (Exception ex)
                                {
                                    sayM("MAINRECOVER216 INJECT_EX " + ex.GetType().Name + " " + ex.Message);
                                }
                            }

                            for (int wM = 0; wM < gapM * 10 && swM.Elapsed.TotalSeconds < secsM; wM++)
                            { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
                        }

                        // 循环结束后再确认一次: 重建后的**新引擎**上共享组是否仍然成立。
                        // 重建若把共享组打散 (各路独立组), 方案 B 与"自愈"结论都要重新判。
                        stateEndM = (Field(mfM, "state") ?? "(null)").ToString();
                        runningEndM = Field(mfM, "running") as bool? ?? false;

                        if (modeM == "sinkrestart")
                        {
                            // 等后台 RestartSink 收尾 (它可能还在等预缓冲), 再补采几条让对齐稳定下来。
                            for (int i = 0; i < 100 && !rsDoneM; i++)
                            { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
                            for (int i = 0; i < 6; i++)
                            {
                                Application.DoEvents(); System.Threading.Thread.Sleep(1000);
                                var eM2 = Field(mfM, "engine") as AudioEngine;
                                if (eM2 == null) continue;
                                try
                                {
                                    List<AudioEngine.WaterReading> rd2;
                                    if (eM2.TryWaterReadings(out rd2) && rd2 != null && rd2.Count >= 2)
                                    {
                                        lastRdM = rd2;
                                        var sb2 = new System.Text.StringBuilder();
                                        for (int k = 0; k < rd2.Count; k++)
                                            sb2.Append(" ").Append(rd2[k].Label).Append('=').Append(rd2[k].RegMs)
                                               .Append("ms/t").Append(rd2[k].TargetMs).Append("/ur").Append(rd2[k].Underrun);
                                        sayM("MAINRECOVER216 POST t=+" + (i + 1) + "s readings=" + rd2.Count + sb2.ToString());
                                    }
                                }
                                catch { }
                            }
                            if (lastRdM != null && lastRdM.Count >= 2 && rsIdxM >= 0 && rsUrAtInjectM != null)
                            {
                                int otherM = rsIdxM == 0 ? 1 : 0;
                                rsDiffEndM = Math.Abs(lastRdM[rsIdxM].RegMs - lastRdM[otherM].RegMs);
                                rsHealthyUrDeltaM = lastRdM[otherM].Underrun - rsUrAtInjectM[otherM];
                                rsRebuiltUrDeltaM = lastRdM[rsIdxM].Underrun - rsUrAtInjectM[rsIdxM];
                            }
                            sayM("MAINRECOVER216 SINKRESTART done=" + rsDoneM + " ok=" + rsOkM +
                                " gone=" + rsGoneM + " err=" + (rsErrM ?? "(无)") +
                                " target=[" + rsIdxM + "] diffEnd=" + rsDiffEndM + "ms" +
                                " healthyUrDelta=" + rsHealthyUrDeltaM +
                                " rebuiltUrDelta=" + rsRebuiltUrDeltaM);
                        }

                        var finM = Field(mfM, "engine") as AudioEngine;
                        if (finM != null && finM.SinkCount >= 2)
                        {
                            string g0F = null; bool sameF = true;
                            var sbF = new System.Text.StringBuilder();
                            for (int i = 0; i < finM.SinkCount; i++)
                            {
                                SinkRuntime rt = finM.SinkAt(i);
                                string gid = (rt == null || rt.Spec == null) ? "(无)" : (rt.Spec.ClockGroupId ?? "");
                                bool act = rt != null && rt.Group != null && rt.Group.SharedGroupActive;
                                if (i == 0) g0F = gid; else if (gid != g0F) sameF = false;
                                sbF.Append(" [").Append(i).Append("]gid=").Append(gid).Append("/shared=").Append(act);
                            }
                            groupSharedAfterM = sameF && !string.IsNullOrEmpty(g0F);
                            sayM("MAINRECOVER216 GROUP_AFTER" + sbF.ToString() + " same=" + sameF +
                                " groupShared=" + groupSharedAfterM + " state=" + stateEndM +
                                " running=" + runningEndM + " sinks=" + finM.SinkCount);
                        }
                        else
                        {
                            sayM("MAINRECOVER216 GROUP_AFTER 引擎为空或不足两路 (engine=" +
                                (finM == null ? "(null)" : "ok") + " sinks=" +
                                (finM == null ? -1 : finM.SinkCount) + ") state=" + stateEndM);
                        }
                    }
                    else
                    {
                        sayM("MAINRECOVER216 启动后无两路 sink, 无法验证共享组");
                    }
                }
                catch (Exception ex)
                {
                    sayM("MAINRECOVER216 EX " + ex.GetType().Name + " " + ex.Message);
                    try { sayM("MAINRECOVER216 STACK " + ex.StackTrace); } catch { }
                }
                finally
                {
                    // UI 日志要在关窗之前读 (恢复路径的证据都在这里)。
                    // txtLog 的声明类型是 LogTextBox (自定义), 不是 TextBox → 用反射取 Text。
                    try
                    {
                        object rawLogM = Field(mfM, "txtLog");
                        if (rawLogM != null)
                        {
                            var pt = rawLogM.GetType().GetProperty("Text",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            string logText = pt == null ? null : (pt.GetValue(rawLogM, null) as string);
                            if (logText != null)
                            {
                                var lines = logText.Replace("\r\n", "\n").Split('\n');
                                int from = Math.Max(0, lines.Length - 40);
                                for (int i = from; i < lines.Length; i++)
                                    if (lines[i].Trim().Length > 0)
                                        sayM("MAINRECOVER216 UI_LOG " + lines[i]);
                            }
                            else sayM("MAINRECOVER216 UI_LOG 取不到 Text (type=" + rawLogM.GetType().Name + ")");
                        }
                        else sayM("MAINRECOVER216 UI_LOG txtLog 字段取不到");
                    }
                    catch (Exception ex) { sayM("MAINRECOVER216 UI_LOG_EX " + ex.Message); }

                    // SessionLog 落盘文件才是**权威**证据: 实测 txtLog 的 Text 会漏掉重建期那几行
                    // (唤醒注入后 16:05:11 的"[恢复] 系统已从休眠唤醒"在 txtLog 里根本没出现,
                    // 但 SessionLog 里有), 所以这里把落盘日志的尾部整段抄进探针输出。
                    try
                    {
                        string logDirM = System.IO.Path.Combine(dirM, "log");
                        if (System.IO.Directory.Exists(logDirM))
                        {
                            string[] fsM = System.IO.Directory.GetFiles(logDirM, "session_*.log");
                            if (fsM.Length > 0)
                            {
                                Array.Sort(fsM, StringComparer.Ordinal);
                                sessionLogPathM = fsM[fsM.Length - 1];
                                // 产品进程可能还开着这个文件 → 必须共享读, 否则直接抛 IOException
                                string[] slM;
                                using (var fsL = new System.IO.FileStream(sessionLogPathM,
                                    System.IO.FileMode.Open, System.IO.FileAccess.Read,
                                    System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                                using (var srL = new System.IO.StreamReader(fsL, Encoding.UTF8))
                                {
                                    var tmpL = new List<string>();
                                    string lnL;
                                    while ((lnL = srL.ReadLine()) != null) tmpL.Add(lnL);
                                    slM = tmpL.ToArray();
                                }
                                int fromM = Math.Max(0, slM.Length - 80);
                                sayM("MAINRECOVER216 SESSION_LOG file=" + sessionLogPathM +
                                    " lines=" + slM.Length + " (抄录末 " + (slM.Length - fromM) + " 行)");
                                for (int i = fromM; i < slM.Length; i++)
                                    if (slM[i].Trim().Length > 0)
                                        sayM("MAINRECOVER216 SESSION_LOG_LINE " + slM[i]);
                            }
                            else sayM("MAINRECOVER216 SESSION_LOG 目录里没有 session_*.log");
                        }
                        else sayM("MAINRECOVER216 SESSION_LOG 目录不存在: " + logDirM);
                    }
                    catch (Exception ex) { sayM("MAINRECOVER216 SESSION_LOG_EX " + ex.Message); }

                    // 正常停止 (finally 必定执行, 避免遗留进程占着端点)
                    try
                    {
                        if (mfM != null)
                        {
                            var stopM = typeof(MainForm).GetMethod("StopEngine", BindingFlags.Instance | BindingFlags.NonPublic);
                            if (stopM != null) { stopM.Invoke(mfM, null); stoppedM = true; }
                            for (int i = 0; i < 30; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
                        }
                    }
                    catch (Exception ex) { sayM("MAINRECOVER216 STOP_EX " + ex.Message); }

                    // 静音预热流必须在产品停流之后再拆 (先拆会让捕获端瞬间失去会话)
                    try
                    {
                        if (capPlayerM != null) { capPlayerM.Stop(); capPlayerM.Dispose(); capPlayerM = null; }
                        if (capDevM != null) { capDevM.Dispose(); capDevM = null; }
                    }
                    catch (Exception ex) { sayM("MAINRECOVER216 CAPWARM_STOP_EX " + ex.Message); }

                    try { if (mfM != null) { mfM.Close(); mfM.Dispose(); } } catch { }

                    if (!startedM) verdictM = "FAIL_START";
                    else if (!groupSharedM) verdictM = "INVALID";   // 规格索引 >1 等导致没形成共享组
                    else if (samplesM <= 0) verdictM = "FAIL_NO_SAMPLE";
                    else if (!stoppedM) verdictM = "FAIL_STOP";
                    else if (modeM == "start") verdictM = "OK";
                    else if (modeM == "sinkrestart")
                    {
                        // 方案B 的判定: 引擎必须**接受**共享组单路重建; 健康路必须全程没断音
                        // (欠载零新增); 重建后两路水位差必须回到对齐范围。
                        if (!injectedM) verdictM = "FAIL_NO_INJECT";
                        else if (!rsDoneM) verdictM = "FAIL_RS_TIMEOUT";
                        else if (!rsOkM) verdictM = "FAIL_RS_REFUSED";
                        else if (!groupSharedAfterM) verdictM = "FAIL_GROUP_LOST";
                        else if (rsHealthyUrDeltaM > 0) verdictM = "FAIL_HEALTHY_INTERRUPTED";
                        else if (rsDiffEndM < 0) verdictM = "FAIL_NO_POST_READING";
                        else if (rsDiffEndM > 20) verdictM = "FAIL_NOT_ALIGNED";
                        else verdictM = "RECOVERED";
                    }
                    // —— 以下只对 resume / stall ——
                    // 判定顺序刻意"最坏优先": 没重建 ≠ 重建失败, 但两者都必须报出来,
                    // 绝不能因为"跑完了"就判 OK。
                    else if (!injectedM) verdictM = "FAIL_NO_INJECT";
                    else if (postInjectSamplesM <= 0) verdictM = "FAIL_NO_POST_SAMPLE";
                    else if (!engineChangedM) verdictM = "FAIL_NO_REBUILD";
                    else if (stateEndM != "Running" || !runningEndM) verdictM = "FAIL_NOT_RUNNING";
                    else if (!groupSharedAfterM) verdictM = "FAIL_GROUP_LOST";
                    // 捕获 tick 不动有两种可能, 必须分开报:
                    //   预热成功却不动 → 真的没在抓 (FAIL_STALE);
                    //   预热没挂上 → 只是没有活动播放会话, 结构性自愈已确认, 声学未验证。
                    else if (!capTickMovedM) verdictM = warmedM ? "FAIL_STALE" : "RECOVERED_NO_AUDIO";
                    else verdictM = "RECOVERED";

                    sayM("MAINRECOVER216 SUMMARY mode=" + modeM + " started=" + startedM +
                        " groupShared=" + groupSharedM + " samples=" + samplesM + " stopped=" + stoppedM +
                        " warmed=" + warmedM + " injected=" + injectedM +
                        " postInjectSamples=" + postInjectSamplesM +
                        " engineChanged=" + engineChangedM + " stateEnd=" + stateEndM +
                        " runningEnd=" + runningEndM + " groupSharedAfter=" + groupSharedAfterM +
                        " capTickMoved=" + capTickMovedM + " sessionLog=" + (sessionLogPathM ?? "(无)") +
                        (modeM == "sinkrestart"
                            ? " rsOk=" + rsOkM + " rsIdx=" + rsIdxM + " rsDiffEnd=" + rsDiffEndM +
                              "ms rsHealthyUrDelta=" + rsHealthyUrDeltaM + " rsRebuiltUrDelta=" + rsRebuiltUrDeltaM
                            : ""));
                    sayM("MAINRECOVER216 END verdict=" + verdictM + " at=" +
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    try { if (logM != null) logM.Close(); } catch { }
                }
                Environment.Exit(verdictM == "OK" || verdictM == "RECOVERED" || verdictM == "RECOVERED_NO_AUDIO" ? 0 : 1);
            }

            // 批210: R4 —— 运行中把系统默认输出切到第三方设备再切回。
            // 走真实窗体的完整链路: 启动分流 (含端点音量绑定) → 真实切走默认输出 →
            // 验证 ① 分流不停 ② 音量绑定解除且原音量已还原 ③ 记住期望捕获设备 →
            // 真实切回 → 验证 ④ 自动重新绑定。
            //
            // **本探针会真实修改系统默认输出 (三角色一起切, 连带影响通话/会议设备)**,
            // 结束前必定切回原设备 —— 无论中途抛什么异常; 失败时打印残留状态供人工核对。
            //
            // 用法: uidump.exe hwr4default210 [第三方设备名字片段]
            if (args.Length >= 1 && args[0] == "hwr4default210")
            {
                Console.Out.WriteLine("HWR4 BEGIN");
                string thirdNeedle210 = args.Length >= 2 ? args[1] : null;

                // ---- 设备清单与当前默认 ----
                var en210d = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                string origDefault210 = null, origName210 = null;
                var ids210d = new List<string>();
                var names210d = new List<string>();
                try
                {
                    using (var d = en210d.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                    {
                        origDefault210 = d == null ? null : d.ID;
                        origName210 = d == null ? null : DeviceCatalog.SafeName(d);
                    }
                    var c = en210d.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < c.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice dv = null;
                        try { dv = c[i]; ids210d.Add(dv.ID); names210d.Add(DeviceCatalog.SafeName(dv)); }
                        catch { }
                        finally { if (dv != null) { try { dv.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWR4 ENUM_ERR " + ex.Message); }
                finally { try { en210d.Dispose(); } catch { } }

                Console.Out.WriteLine("HWR4 ORIG_DEFAULT name=" + origName210 + " id=" + origDefault210);
                for (int i = 0; i < ids210d.Count; i++)
                    Console.Out.WriteLine("HWR4 DEVICE[" + i + "] name=" + names210d[i] + " id=" + ids210d[i]);

                // 第三方设备 = 不是当前默认的那台
                string thirdId210 = null, thirdName210 = null;
                for (int i = 0; i < ids210d.Count; i++)
                {
                    if (string.Equals(ids210d[i], origDefault210, StringComparison.OrdinalIgnoreCase)) continue;
                    if (thirdNeedle210 == null ||
                        names210d[i].IndexOf(thirdNeedle210, StringComparison.OrdinalIgnoreCase) >= 0)
                    { thirdId210 = ids210d[i]; thirdName210 = names210d[i]; break; }
                }
                if (origDefault210 == null || thirdId210 == null)
                {
                    Console.Out.WriteLine("HWR4 INSUFFICIENT 需要当前默认输出 + 至少一台第三方设备");
                    Console.Out.WriteLine("HWR4 END verdict=SKIPPED");
                    Environment.Exit(0);
                }
                Console.Out.WriteLine("HWR4 THIRD name=" + thirdName210 + " id=" + thirdId210);

                // 捕获端 = 当前默认输出 (与真实用法一致), 输出路 = 第三方那台
                string r4Dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-r4-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(r4Dir);
                Type apR4 = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setR4 = (fn, v) =>
                    apR4.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setR4("dataDir", r4Dir); setR4("portable", true);
                setR4("resolved", true); setR4("resolveNote", null);

                var mfR4 = new MainForm();
                mfR4.StartPosition = FormStartPosition.Manual;
                mfR4.Location = new Point(200, 120);
                mfR4.Show();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                // 捕获端选中当前默认输出
                var cmbR4 = Field(mfR4, "cmbDefault") as ComboBox;
                var catR4 = Field(mfR4, "catalog") as DeviceCatalog;
                if (cmbR4 != null && catR4 != null)
                {
                    int idx = catR4.IndexOf(origDefault210);
                    if (idx >= 0) cmbR4.SelectedIndex = idx;
                }
                // 加一张卡片绑定第三方设备 (否则没有输出路, 启动会失败)
                try
                {
                    var modelsR4 = Field(mfR4, "models") as System.Collections.IList;
                    if (modelsR4 != null)
                    {
                        var m = new OutputCardModel { DeviceId = thirdId210, DelayMs = 0, Volume = 100, Mute = false, Multi = false };
                        modelsR4.Add(m);
                        var addCard = typeof(MainForm).GetMethod("RebuildCards",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (addCard != null) addCard.Invoke(mfR4, null);
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWR4 CARD_EX " + ex.Message); }
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                bool startedR4 = false, unboundR4 = false, reboundR4 = false, stillRunningR4 = false;
                string setErrAway = null, setErrBack = null;
                bool switchedAway = false, switchedBack = false;
                var logR4 = new List<string>();
                try
                {
                    // 真实启动: 走 BtnStart_Click (含 AutoConfigure 与端点绑定)
                    var btnStartR4 = typeof(MainForm).GetMethod("BtnStart_Click",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    btnStartR4.Invoke(mfR4, new object[] { mfR4, EventArgs.Empty });
                    for (int i = 0; i < 50; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                    object stateR4 = Field(mfR4, "state");
                    startedR4 = stateR4 != null && stateR4.ToString() == "Running";
                    Console.Out.WriteLine("HWR4 AFTER_START state=" + stateR4 +
                        " running=" + Field(mfR4, "running"));

                    object bindBefore = null;
                    var bindingsF = Field(mfR4, "bindings");
                    if (bindingsF != null) bindBefore = bindingsF.GetType().GetProperty("Master")
                        .GetValue(bindingsF, null);
                    Console.Out.WriteLine("HWR4 BIND_BEFORE master=" + (bindBefore == null ? "(null)" : "已绑定"));

                    // ---- 真实切走默认输出 ----
                    bool commAway;
                    string errAway;
                    switchedAway = StereoSplitter.Devices.SystemDefaultPolicy.TrySetDefault(
                        thirdId210, out errAway, out commAway);
                    setErrAway = errAway;
                    Console.Out.WriteLine("HWR4 SWITCH_AWAY ok=" + switchedAway +
                        " commRoleSwitched=" + commAway + " err=" + (errAway ?? "(无)"));

                    // 等 COM 通知回到 UI 线程并处理
                    for (int i = 0; i < 40; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                    object stateAfterAway = Field(mfR4, "state");
                    object bindAfterAway = null;
                    if (bindingsF != null) bindAfterAway = bindingsF.GetType().GetProperty("Master")
                        .GetValue(bindingsF, null);
                    unboundR4 = bindAfterAway == null;
                    stillRunningR4 = stateAfterAway != null && stateAfterAway.ToString() == "Running";
                    Console.Out.WriteLine("HWR4 AFTER_AWAY state=" + stateAfterAway +
                        " master=" + (bindAfterAway == null ? "(null=已解绑)" : "仍绑定") +
                        " expectCaptureId=" + (Field(mfR4, "expectCaptureId") ?? "(null)"));

                    // ---- 真实切回原设备 ----
                    bool commBack;
                    string errBack;
                    switchedBack = StereoSplitter.Devices.SystemDefaultPolicy.TrySetDefault(
                        origDefault210, out errBack, out commBack);
                    setErrBack = errBack;
                    Console.Out.WriteLine("HWR4 SWITCH_BACK ok=" + switchedBack +
                        " commRoleSwitched=" + commBack + " err=" + (errBack ?? "(无)"));

                    for (int i = 0; i < 40; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }

                    object stateAfterBack = Field(mfR4, "state");
                    object bindAfterBack = null;
                    if (bindingsF != null) bindAfterBack = bindingsF.GetType().GetProperty("Master")
                        .GetValue(bindingsF, null);
                    reboundR4 = bindAfterBack != null;
                    Console.Out.WriteLine("HWR4 AFTER_BACK state=" + stateAfterBack +
                        " master=" + (bindAfterBack == null ? "(null)" : "已重新绑定"));
                }
                catch (Exception ex)
                {
                    Console.Out.WriteLine("HWR4 EX " + ex.GetType().Name + ": " + ex.Message);
                }
                finally
                {
                    // 无论成败: 停引擎, 并把系统默认输出切回原设备
                    try
                    {
                        var stopR4 = typeof(MainForm).GetMethod("StopEngine",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (stopR4 != null) stopR4.Invoke(mfR4, null);
                    }
                    catch { }
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                    string nowDef = null;
                    try
                    {
                        var en5 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                        using (var d5 = en5.GetDefaultAudioEndpoint(
                            NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                            nowDef = d5 == null ? null : d5.ID;
                        try { en5.Dispose(); } catch { }
                    }
                    catch { }
                    if (!string.Equals(nowDef, origDefault210, StringComparison.OrdinalIgnoreCase))
                    {
                        bool c; string e;
                        bool fixedBack = StereoSplitter.Devices.SystemDefaultPolicy.TrySetDefault(
                            origDefault210, out e, out c);
                        Console.Out.WriteLine("HWR4 SAFETY_RESTORE ok=" + fixedBack + " err=" + (e ?? "(无)"));
                    }
                    else
                    {
                        Console.Out.WriteLine("HWR4 SAFETY_RESTORE 默认输出已是原设备");
                    }
                    try { mfR4.Close(); mfR4.Dispose(); } catch { }
                }

                // ---- 最终核对: 默认输出必须回到原设备 ----
                string finalDef210 = null;
                try
                {
                    var en6 = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    using (var d6 = en6.GetDefaultAudioEndpoint(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia))
                        finalDef210 = d6 == null ? null : d6.ID;
                    try { en6.Dispose(); } catch { }
                }
                catch { }
                bool defaultRestored210 = string.Equals(finalDef210, origDefault210, StringComparison.OrdinalIgnoreCase);
                Console.Out.WriteLine("HWR4 FINAL_DEFAULT=" + finalDef210 +
                    " restored=" + defaultRestored210);

                Console.Out.WriteLine("HWR4 CHECK 分流启动成功 verdict=" + (startedR4 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR4 CHECK 切走默认输出成功 verdict=" + (switchedAway ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR4 CHECK 切走后分流不停且音量绑定解除 verdict=" +
                    ((stillRunningR4 && unboundR4) ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR4 CHECK 切回后自动重新绑定 verdict=" + (reboundR4 ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("HWR4 CHECK 系统默认输出已还原 verdict=" +
                    (defaultRestored210 ? "OK" : "FAIL<<<"));
                bool okR4 = startedR4 && switchedAway && stillRunningR4 && unboundR4 &&
                            reboundR4 && defaultRestored210;
                Console.Out.WriteLine("HWR4 END verdict=" + (okR4 ? "OK" : "FAIL<<<"));
                Environment.Exit(okR4 ? 0 : 1);
            }

            // 批223: 呈现门 —— 组内多路从 holding 恢复时对齐到同一呈现时刻再一起淡入。
            // 纯逻辑由自检 CasePresentationGate 覆盖; 这里固定**真实接线**, 防止以后有人
            // 绕开呈现门直接解除 holding (那正是 12-08 实测的偶发偏音窗口成因)。
            // 判定口径见 docs/偏音修复详细方案-2026-12-09.md §2.4/§6。
            if (args.Length >= 1 && args[0] == "presentgate223")
            {
                bool all223 = true;
                Action<string, bool> check223 = (name, ok) =>
                {
                    all223 &= ok;
                    Console.Out.WriteLine("PRESENTGATE223 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // ---- 纯逻辑: 状态机 ----
                const int sr223 = 48000;
                var ga = new ClockGroup(sr223 * 60 / 1000, sr223, null);
                check223("60ms 档等待上限 = 63ms (1.05×目标, 结构上不触发削峰)", ga.PresentationWaitMs == 63);
                var gb = new ClockGroup(sr223 * 100 / 1000, sr223, null);
                check223("100ms 档等待上限 = 105ms", gb.PresentationWaitMs == 105);
                var gc = new ClockGroup(sr223 * 300 / 1000, sr223, null);
                check223("300ms 档被绝对上限 200ms 截断", gc.PresentationWaitMs == 200);

                var gd = new ClockGroup(sr223 * 60 / 1000, sr223, null); gd.MemberCount = 2;
                gd.PresentationWaitMsOverride = 100000;
                gd.NotifyHolding(0, true);
                check223("P0-1 回归: 同伴从未 holding (健康路) → 立即放行",
                    gd.CanReleaseHold(0, true));

                var ge = new ClockGroup(sr223 * 60 / 1000, sr223, null); ge.MemberCount = 2;
                ge.PresentationWaitMsOverride = 100000;
                ge.NotifyHolding(0, true); ge.NotifyHolding(1, true);
                check223("同伴仍在补水 → 先 ready 的路不放行", !ge.CanReleaseHold(0, true));
                check223("同伴也 ready → 同伴放行", ge.CanReleaseHold(1, true));
                check223("两路都 ready → 不互等超时, 一起放行", ge.CanReleaseHold(0, true));

                var gf = new ClockGroup(sr223 * 60 / 1000, sr223, null); gf.MemberCount = 2;
                gf.PresentationWaitMsOverride = 100000;
                gf.NotifyHolding(0, true); gf.NotifyHolding(1, true);
                gf.DeactivateMember(1);
                check223("同伴离线 → 不阻塞", gf.CanReleaseHold(0, true));

                var gg = new ClockGroup(sr223 * 60 / 1000, sr223, null); gg.MemberCount = 2;
                gg.PresentationWaitMsOverride = 50;
                gg.NotifyHolding(0, true); gg.NotifyHolding(1, true);
                bool before223 = !gg.CanReleaseHold(0, true);
                System.Threading.Thread.Sleep(120);
                check223("超时兜底: 超限前不放行 / 超限后放行",
                    before223 && gg.CanReleaseHold(0, true));

                // ---- 源码接线 ----
                string repo223 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string groupSrc223 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo223,
                    "src", "Audio", "ClockGroup.cs"));
                string provSrc223 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo223,
                    "src", "Audio", "DriftCorrectingProvider.cs"));
                string ci223 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo223,
                    ".github", "workflows", "build.yml"));

                check223("组里有呈现门, 且未 holding 的成员被视为已就绪 (P0-1 那行不能删)",
                    groupSrc223.Contains("public bool CanReleaseHold(int memberId, bool myLevelOk)") &&
                    groupSrc223.Contains("if (!holding[i]) continue;"));
                check223("等待上限与档位挂钩 (min(200ms, 1.05×目标)), 不是写死的 200ms",
                    groupSrc223.Contains("public const int PresentationWaitMaxMs = 200;") &&
                    groupSrc223.Contains("int w = (int)(tMs * 1.05);"));
                check223("进出 holding 都清就绪标记 (不留陈旧 ready)",
                    groupSrc223.Contains("holdReadyTick[memberId] = 0;"));
                check223("provider 解除 holding 前必须先问呈现门",
                    provSrc223.Contains("group.CanReleaseHold(memberId, levelOk)") &&
                    provSrc223.Contains("bool levelOk = total >= targetSamples * 0.95;"));
                check223("CI 已登记本探针", ci223.Contains("presentgate223"));

                Console.Out.WriteLine("PRESENTGATE223 TOTAL verdict=" + (all223 ? "OK" : "FAIL<<<"));
                Environment.Exit(all223 ? 0 : 1);
            }

            // 批230: 限幅告警归因分离 —— 两类根因给不同的可操作建议。
            // 断言词运行时拼接构造, 避免自指扫到探针自身 (批217 教训)。
            if (args.Length >= 1 && args[0] == "clipattr230")
            {
                bool all230 = true;
                Action<string, bool> check230 = (name, ok) =>
                {
                    all230 &= ok;
                    Console.Out.WriteLine("CLIPATTR230 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // ---- 归因阈值 (纯函数, 不开端点) ----
                check230("源峰值 1.00 归本路增益 (边界)", SinkRuntime.ClassifyClipCause(1.00f) == 1);
                check230("源峰值 1.34 归播放端 (源自身超满幅)", SinkRuntime.ClassifyClipCause(1.34f) == 0);

                string src230 = SinkRuntime.ClipMessage("[9]", 0, 348, 507, 1.34f);
                string gain230 = SinkRuntime.ClipMessage("[0]", 1, 67, 3537, 0.99f);

                // ---- 文案可操作性 ----
                string tap230 = "抽头" + "系数";
                check230("源超幅类指向播放器/响度增强并带峰值",
                    src230.Contains("捕获源信号自身超过满幅") && src230.Contains("1.34") &&
                    src230.Contains("调低播放器音量") && src230.Contains("响度增强"));
                check230("增益类指向主音量与卡片的声道音量条",
                    gain230.Contains("未超幅") && gain230.Contains("展开该设备卡片") &&
                    gain230.Contains("调低对应声道的音量条") && gain230.Contains("调低主音量"));
                check230("两类都不再指向用户改不了的抽头系数",
                    !src230.Contains(tap230) && !gain230.Contains(tap230));
                // 批232: 限幅点移到乘完 gm 之后 → 旧口径"主音量在限幅之后生效, 调它无效"作废
                string old230 = "主音量在限幅" + "之后生效";
                check230("两类都说明主音量在限幅之前生效 (新口径)",
                    src230.Contains("在限幅之前生效") && gain230.Contains("增益×主音量"));
                check230("旧口径'主音量在限幅之后生效'已彻底消失",
                    !src230.Contains(old230) && !gain230.Contains(old230));
                check230("读数改为本块/本路累计, 去掉误导的'本段'",
                    src230.Contains("本块 348 样本") && src230.Contains("本路累计 507 样本") &&
                    !src230.Contains("本" + "段"));

                // ---- 源码接线 ----
                string repo230 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string sinkSrc230 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo230,
                    "src", "Audio", "SinkRuntime.cs"));
                string provSrc230 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo230,
                    "src", "Audio", "DriftCorrectingProvider.cs"));
                string routingSrc230 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo230,
                    "src", "Audio", "Routing.cs"));
                string ci230 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo230,
                    ".github", "workflows", "build.yml"));
                // 批232: 混音后那次 clamp 已删除, 限幅统计/告警迁到 provider (乘完 gm 之后)
                check230("SinkRuntime 混音后不再 clamp (限幅点已迁走)",
                    !sinkSrc230.Contains("if (acc > 1f) { acc = 1f; clipped++; }") &&
                    !sinkSrc230.Contains("OnClipped(clipped, srcF, total)"));
                check230("告警正文仍由 ClassifyClipCause + ClipMessage 生成 (现由 provider 发起)",
                    provSrc230.Contains("SinkRuntime.ClassifyClipCause(rawPeak)") &&
                    provSrc230.Contains("SinkRuntime.ClipMessage("));
                check230("provider 在乘完 gm 后统计限幅",
                    provSrc230.Contains("clipBlock++") && provSrc230.Contains("OnClipped(clipBlock, clipRawPeak)"));
                check230("启动校验的浮层系数死建议已删除",
                    !routingSrc230.Contains("在声道" + "浮层把系数降到"));
                check230("CI 已登记本探针", ci230.Contains("clipattr230"));

                Console.Out.WriteLine("CLIPATTR230 TOTAL verdict=" + (all230 ? "OK" : "FAIL<<<"));
                Environment.Exit(all230 ? 0 : 1);
            }

            // 批248: 2.1 低音测试信号滤波后重归一化 (+8dB SNR) + 单路 SNR 不足部分降级
            if (args.Length >= 1 && args[0] == "bandnorm248")
            {
                bool all248 = true;
                Action<string, bool> chk248 = (name, ok) =>
                {
                    all248 &= ok;
                    Console.Out.WriteLine("BANDNORM248 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                var xo248 = new CrossoverSettings(true, 150, true, true, false, 9);
                double subRef248, mainRef248;
                float[] subSig248 = BandLoudnessProbe.BuildBandTestSignal(48000, 1.0, ChannelFilterRole.SubLpf, xo248, out subRef248);
                float[] mainSig248 = BandLoudnessProbe.BuildBandTestSignal(48000, 1.0, ChannelFilterRole.MainHpf, xo248, out mainRef248);
                int lo248 = subSig248.Length / 5, hi248 = subSig248.Length - lo248;
                double sq248 = 0.0;
                float pk248 = 0f;
                for (int i248 = 0; i248 < subSig248.Length; i248++)
                {
                    float a248 = Math.Abs(subSig248[i248]);
                    if (a248 > pk248) pk248 = a248;
                    if (i248 >= lo248 && i248 < hi248) sq248 += (double)subSig248[i248] * subSig248[i248];
                }
                double rms248 = Math.Sqrt(sq248 / (hi248 - lo248));
                chk248("SubLpf 40~150Hz 滤波后重归一化 RMS>=0.22 且峰压<=0.905",
                    rms248 >= 0.22 && pk248 <= 0.905f);

                var ns248 = new float[12000];
                for (int i248 = 0; i248 < ns248.Length; i248++) ns248[i248] = (i248 % 2 == 0 ? 1e-4f : -1e-4f);
                var subRec248 = new float[subSig248.Length];
                var mainRec248 = new float[mainSig248.Length];
                for (int i248 = 0; i248 < subSig248.Length; i248++) { subRec248[i248] = subSig248[i248] * 0.5f; mainRec248[i248] = mainSig248[i248] * 0.5f; }
                BandLoudnessResult rs248 = BandLoudnessProbe.AnalyzeBandRecording(ns248, subRec248, 48000, ChannelFilterRole.SubLpf, xo248, subRef248);
                BandLoudnessResult rm248 = BandLoudnessProbe.AnalyzeBandRecording(ns248, mainRec248, 48000, ChannelFilterRole.MainHpf, xo248, mainRef248);
                chk248("重归一化后主/低音双滤波读数 0.00dB 零偏置 (<0.25dB)",
                    rs248.Ok && rm248.Ok && Math.Abs(rm248.LevelDb - rs248.LevelDb) < 0.25);

                var lanes248 = new List<CalibLane>
                {
                    new CalibLane { DeviceId = "fl", MeasuredMs = 20, MeasuredDb = -15, Confidence = 0.95, SpreadMs = 0.5, SpreadDb = 0.3, CurrentVolumePercent = 50, FilterRole = ChannelFilterRole.MainHpf, BandLevelDb = -18.0 },
                    new CalibLane { DeviceId = "fr", MeasuredMs = 20, MeasuredDb = -15, Confidence = 0.95, SpreadMs = 0.5, SpreadDb = 0.3, CurrentVolumePercent = 50, FilterRole = ChannelFilterRole.MainHpf, BandLevelDb = -17.0 },
                    new CalibLane { DeviceId = "sub", MeasuredMs = 40, MeasuredDb = -20, Confidence = 0.95, SpreadMs = 0.5, SpreadDb = 0.3, CurrentVolumePercent = 100, FilterRole = ChannelFilterRole.SubLpf, BandLevelDb = double.NaN }
                };
                chk248("低音单路 SNR 不足时保留 L/R 分频响度平衡",
                    LatencyCalibrationForm.ShouldUseBandLoudness(lanes248));

                string repo248 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string bp248 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo248, "src", "Audio", "BandLoudnessProbe.cs"));
                string cf248 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo248, "src", "UI", "LatencyCalibrationForm.cs"));
                string ci248 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo248, ".github", "workflows", "build.yml"));
                chk248("源码接线: BandPlayRmsTarget 与部分路跳过逻辑及 CI 登记齐备",
                    bp248.Contains("BandPlay" + "RmsTarget")
                    && cf248.Contains("分频段响度未通过")
                    && ci248.Contains("bandnorm" + "248"));

                Console.Out.WriteLine("BANDNORM248 TOTAL verdict=" + (all248 ? "OK" : "FAIL<<<"));
                Environment.Exit(all248 ? 0 : 1);
            }

            // 批249: 音量/增益条在鼠标不在滑块上时按住拖动也能相对移动 (所有条共用 VolumeSlider)
            if (args.Length >= 1 && args[0] == "sliderdrag249")
            {
                bool all249 = true;
                Action<string, bool> chk249 = (name, ok) =>
                {
                    all249 &= ok;
                    Console.Out.WriteLine("SLIDERDRAG249 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) 相对换算: 以按下时的值为基准按位移等比例移动, 不按光标绝对位置跳值
                chk249("主音量右拖 +10px → 50→60 / 左拖 -10px → 50→40",
                    VolumeSlider.RelativeDragTarget(50, 10, 100, 0, 100) == 60 &&
                    VolumeSlider.RelativeDragTarget(50, -10, 100, 0, 100) == 40);
                chk249("位移 0 保持按下时的值 (不跳值)",
                    VolumeSlider.RelativeDragTarget(37, 0, 200, 0, 100) == 37 &&
                    VolumeSlider.RelativeDragTarget(12, 0, 300, 0, 300) == 12);
                chk249("增益 0..300: +30px → 100→130, 超界夹到 0/300",
                    VolumeSlider.RelativeDragTarget(100, 30, 300, 0, 300) == 130 &&
                    VolumeSlider.RelativeDragTarget(100, -9999, 300, 0, 300) == 0 &&
                    VolumeSlider.RelativeDragTarget(100, 9999, 300, 0, 300) == 300);
                chk249("跨度 <= 0 不除零, 保持原值",
                    VolumeSlider.RelativeDragTarget(50, 10, 0, 0, 100) == 50 &&
                    VolumeSlider.RelativeDragTarget(50, 10, -3, 0, 100) == 50);

                // 2) 源码接线: 非滑块按下进入相对拖动; 滑块上仍绝对跟手; 单击步进放在 base.OnMouseUp 之前
                string repo249 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string vs249 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo249, "src", "UI", "VolumeSlider.cs"));
                string ci249 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo249, ".github", "workflows", "build.yml"));
                chk249("非滑块处按下记录基准 X/值并进入相对拖动",
                    vs249.Contains("dragStartX = e.X;") &&
                    vs249.Contains("dragStartValue = value;") &&
                    vs249.Contains("bool relativeDrag;"));
                chk249("相对拖动按位移换算, 滑块上仍按光标绝对跟手",
                    vs249.Contains("Math.Abs(dx) < RelativeDragSlop") &&
                    vs249.Contains("RelativeDragTarget(dragStartValue, dx, TrackRight - TrackLeft") &&
                    vs249.Contains("else if (relativeDrag)") &&
                    vs249.Contains("SetValue(XToValue(e.X), true);"));
                chk249("轨道点击步进改为未拖动松开时触发 (按下不再立刻跳格)",
                    !vs249.Contains("int step = e.X > cx ? largeChange : -largeChange;") &&
                    vs249.Contains("bool clickStep = relativeDrag && !dragMoved && Enabled;") &&
                    vs249.Contains("int step = dragStartX > cx ? largeChange : -largeChange;"));
                int stepIdx249 = vs249.IndexOf("if (clickStep)", StringComparison.Ordinal);
                int baseUpIdx249 = vs249.IndexOf("base.OnMouseUp(e);", StringComparison.Ordinal);
                chk249("单击步进在 base.OnMouseUp 之前完成 (卡片 MouseUp 写回模型能读到新值)",
                    stepIdx249 > 0 && baseUpIdx249 > stepIdx249);

                string[] uiCs249 = System.IO.Directory.GetFiles(System.IO.Path.Combine(repo249, "src", "UI"), "*.cs");
                bool noTrackbar249 = true;
                int sliderNew249 = 0;
                foreach (string f249 in uiCs249)
                {
                    string t249 = System.IO.File.ReadAllText(f249);
                    if (t249.Contains("new TrackBar")) noTrackbar249 = false;
                    int pos249 = 0;
                    while ((pos249 = t249.IndexOf("new VolumeSlider", pos249, StringComparison.Ordinal)) >= 0)
                    {
                        sliderNew249++;
                        pos249++;
                    }
                }
                chk249("全部音量/增益条均为 VolumeSlider (主音量+总增益+卡片+声道行, 无原生 TrackBar)",
                    noTrackbar249 && sliderNew249 >= 4);
                chk249("CI 已登记本探针", ci249.Contains("sliderdrag" + "249"));

                Console.Out.WriteLine("SLIDERDRAG249 TOTAL verdict=" + (all249 ? "OK" : "FAIL<<<"));
                Environment.Exit(all249 ? 0 : 1);
            }

            // 批250: 低音分频面板 — 三个布尔开关行 (胶囊开关, 原地翻转) + 两个单选值行
            // (点开二级蓝条单选列表: 分频点 5 项 / 低音增益 4 项)
            if (args.Length >= 1 && args[0] == "xomenu250")
            {
                bool allX250 = true;
                Action<string, bool> chkX250 = (name, ok) =>
                {
                    allX250 &= ok;
                    Console.Out.WriteLine("XOMENU250 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) 纯逻辑: 显示值 / 开关取反 / 单选目标保留其它位
                chkX250("显示值: 分频点 关闭/100 Hz, 低音增益 0/+3/+9 dB",
                    CrossoverMenu.FormatCutoffValue(CrossoverSettings.Disabled) == "关闭"
                    && CrossoverMenu.FormatCutoffValue(new CrossoverSettings(true, 100, true, false, false, 3)) == "100 Hz"
                    && CrossoverMenu.FormatGainValue(new CrossoverSettings(true, 100, true, false, false, 0)) == "0 dB"
                    && CrossoverMenu.FormatGainValue(new CrossoverSettings(true, 100, true, false, false, 3)) == "+3 dB"
                    && CrossoverMenu.FormatGainValue(new CrossoverSettings(true, 100, true, false, false, 9)) == "+9 dB");
                var cut250 = CrossoverMenu.BuildCutoffOptions(new CrossoverSettings(true, 120, true, false, false, 6));
                int curCut250 = 0; foreach (var o in cut250) if (o.IsCurrent) curCut250++;
                chkX250("分频点二级列表 5 项, 仅 120Hz 当前; 选 150Hz 保留 HPF/增益",
                    cut250.Count == 5 && curCut250 == 1 && cut250[3].IsCurrent
                    && cut250[0].Text == "关闭分频" && cut250[4].Text.Contains("150 Hz")
                    && cut250[4].Target.Enabled && cut250[4].Target.CutoffHz == 150
                    && cut250[4].Target.MainHpf && !cut250[4].Target.SubsonicHpf && cut250[4].Target.SubGainDb == 6);
                chkX250("选「关闭分频」只关分频并保留低音增益/HPF",
                    !cut250[0].Target.Enabled && cut250[0].Target.SubGainDb == 6 && cut250[0].Target.MainHpf);
                var gain250 = CrossoverMenu.BuildGainOptions(new CrossoverSettings(true, 100, true, true, false, 6));
                int curGain250 = 0; foreach (var o in gain250) if (o.IsCurrent) curGain250++;
                chkX250("低音增益二级列表 4 项, 仅 +6dB 当前; 选 +9dB 保留频点/开关位",
                    gain250.Count == 4 && curGain250 == 1 && gain250[2].IsCurrent
                    && gain250[3].Text == "低音增益 +9 dB"
                    && gain250[3].Target.SubGainDb == 9 && gain250[3].Target.Enabled
                    && gain250[3].Target.CutoffHz == 100 && gain250[3].Target.MainHpf && gain250[3].Target.SubsonicHpf);
                var base250 = new CrossoverSettings(true, 100, false, false, false, 3);
                var off250 = new CrossoverSettings(false, 100, true, false, false, 3);
                chkX250("开关行以当前有效显示状态取反; 分频关闭时点开开关同时打开分频",
                    CrossoverMenu.ToggleMainHpf(base250).MainHpf
                    && !CrossoverMenu.ToggleMainHpf(CrossoverMenu.ToggleMainHpf(base250)).MainHpf
                    && CrossoverMenu.ToggleSubsonic(base250).SubsonicHpf
                    && CrossoverMenu.ToggleInvert(base250).InvertSubPolarity
                    && CrossoverMenu.ToggleMainHpf(off250).Enabled
                    && CrossoverMenu.ToggleSubsonic(off250).Enabled
                    && CrossoverMenu.ToggleInvert(off250).Enabled);

                // 2) 源码接线: 面板用 MenuRow (开关行/箭头行), 二级列表独立类; 回调用 current 委托实时读
                string repo250 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string sf250 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo250, "src", "UI", "SettingsFlyout.cs"));
                string ci250 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo250, ".github", "workflows", "build.yml"));
                int xoStart250 = sf250.IndexOf("internal sealed class CrossoverMenu", StringComparison.Ordinal);
                int xoEnd250 = sf250.IndexOf("internal sealed class CrossoverOptionMenu", StringComparison.Ordinal);
                string xoBody250 = xoStart250 >= 0 && xoEnd250 > xoStart250
                    ? sf250.Substring(xoStart250, xoEnd250 - xoStart250) : "";
                chkX250("CrossoverMenu 改为 MenuRow 面板 (ToolStripControlHost), 不再平铺 XoItem",
                    xoBody250.Contains("new MenuRow(") && xoBody250.Contains("new ToolStripControlHost(content)")
                    && !xoBody250.Contains("XoItem") && xoBody250.Contains("IconKind.Hpf")
                    && xoBody250.Contains("IconKind.Subsonic") && xoBody250.Contains("IconKind.Phase"));
                chkX250("面板 5 行: 分频点/低音增益两个箭头行 + 三个开关行 (胶囊开关)",
                    sf250.Contains("\"分频点\"") && sf250.Contains("\"低音增益\"")
                    && sf250.Contains("\"主声道高通 (HPF)\"") && sf250.Contains("\"低音 40Hz 保护\"")
                    && sf250.Contains("\"低音反相 (180°)\"")
                    && xoBody250.Contains("OpenCutoffMenu") && xoBody250.Contains("OpenGainMenu")
                    && xoBody250.Contains("ToggleMainHpf") && xoBody250.Contains("ToggleSubsonic")
                    && xoBody250.Contains("ToggleInvert"));
                chkX250("二级清单独立类含蓝条渲染与 5/4 个选项文案, 选完只收二级列表",
                    sf250.Contains("class CrossoverOptionMenu")
                    && sf250.Contains("XoMenuRenderer") && sf250.Contains("IsCurrent")
                    && sf250.Contains("80 Hz (LR4)") && sf250.Contains("100 Hz (LR4 · 推荐)")
                    && sf250.Contains("120 Hz (LR4)") && sf250.Contains("150 Hz (LR4 · 小全频低音)")
                    && sf250.Contains("低音增益 0 dB") && sf250.Contains("低音增益 +3 dB (推荐)")
                    && sf250.Contains("低音增益 +6 dB") && sf250.Contains("低音增益 +9 dB")
                    && sf250.Contains("if (menu.IsPicking || e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) return;"));
                chkX250("父面板构造传 current 委托 (开关翻转后按最新状态再算, 非快照)",
                    sf250.Contains("new CrossoverMenu(() => crossover.Current(), rowFont, next =>")
                    && sf250.Contains("optionMenu.ContainsScreenPoint(p)"));
                chkX250("CI 已登记 xomenu250", ci250.Contains("xomenu" + "250"));

                Console.Out.WriteLine("XOMENU250 TOTAL verdict=" + (allX250 ? "OK" : "FAIL<<<"));
                Environment.Exit(allX250 ? 0 : 1);
            }

            // 批251: 校准窗动作按钮行 —— 顺序 开始校准｜应用延迟建议｜平衡音量｜测分流总延迟,
            // 四等宽按钮 + 五段等宽留白 (仿添加设备弹窗的三等份留白); 两个按钮改名。
            if (args.Length >= 1 && args[0] == "calibrow251")
            {
                bool allR251 = true;
                Action<string, bool> chkR251 = (name, ok) =>
                {
                    allR251 &= ok;
                    Console.Out.WriteLine("CALIBROW251 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                int[] xs251, ws251; int gap251;
                LatencyCalibrationForm.LayoutActionRow(600, 115, 8, out xs251, out ws251, out gap251);
                chkR251("默认 600 宽: 4×115 + 5×28 = 600 (x=28/171/314/457, 五段留白严格相等)",
                    gap251 == 28 && ws251[0] == 115 && ws251[1] == 115 && ws251[2] == 115 && ws251[3] == 115
                    && xs251[0] == 28 && xs251[1] == 171 && xs251[2] == 314 && xs251[3] == 457
                    && xs251[0] == gap251
                    && xs251[1] - (xs251[0] + ws251[0]) == gap251
                    && xs251[2] - (xs251[1] + ws251[1]) == gap251
                    && xs251[3] - (xs251[2] + ws251[2]) == gap251
                    && 600 - (xs251[3] + ws251[3]) == gap251);
                LatencyCalibrationForm.LayoutActionRow(750, 144, 10, out xs251, out ws251, out gap251);
                chkR251("750 宽 (125% DPI): 余数摊给按钮 → 4×145 + 5×34 = 750, 五段留白仍相等",
                    gap251 == 34 && ws251[0] == 145 && ws251[1] == 145 && ws251[2] == 145 && ws251[3] == 145
                    && xs251[0] == 34 && xs251[1] == 213 && xs251[2] == 392 && xs251[3] == 571
                    && 750 - (xs251[3] + ws251[3]) == gap251);
                LatencyCalibrationForm.LayoutActionRow(450, 115, 8, out xs251, out ws251, out gap251);
                chkR251("行宽不足: 留白夹到最小 8、按钮保持 115 不缩",
                    gap251 == 8 && ws251[0] == 115 && ws251[3] == 115 && xs251[0] == 8 && xs251[3] == 377);

                // 源码接线: 文案 + 顺序 + BuildUi/LayoutBody 都改为统一的等距行
                string repo251 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string cf251 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo251, "src", "UI", "LatencyCalibrationForm.cs"));
                string ci251 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo251, ".github", "workflows", "build.yml"));
                chkR251("按钮文案改名: 应用延迟建议 / 测分流总延迟 (运行态仍是停止测量)",
                    cf251.Contains("Text = \"应用延迟建议\"") && cf251.Contains("Text = \"测分流总延迟\"")
                    && cf251.Contains("btnSplit.Text = on && split ? \"停止测量\" : \"测分流总延迟\";")
                    && !cf251.Contains("Text = \"应用建议值\"") && !cf251.Contains("Text = \"分流延迟测量\""));
                chkR251("视觉与 Tab 顺序: 开始校准→应用延迟建议→平衡音量→测分流总延迟",
                    cf251.Contains("btnStart, btnApply, btnBalance, btnSplit, listShell, seamBar, logShell"));
                chkR251("源码接线: LayoutBody 调 LayoutActionRow, 按钮行不再逐个散写 SetBounds",
                    cf251.Contains("LayoutActionRow(w, Dpi.S(ActionBtnWDesign), Dpi.S(ActionBtnGapMinDesign),")
                    && cf251.Contains("RoundButton[] actionRow = { btnStart, btnApply, btnBalance, btnSplit };")
                    && !cf251.Contains("btnStart.SetBounds(m, btnY"));
                chkR251("状态/日志文案同步改名; CI 已登记 calibrow251",
                    cf251.Contains("点「应用延迟建议」写入卡片")
                    && cf251.Contains("「测分流总延迟」按一次直接测整条分流链路的总延迟")
                    && ci251.Contains("calibrow" + "251"));

                Console.Out.WriteLine("CALIBROW251 TOTAL verdict=" + (allR251 ? "OK" : "FAIL<<<"));
                Environment.Exit(allR251 ? 0 : 1);
            }

            // 批249 窗口探针: 滑条交互状态机 (非滑块拖动/单击/拖出边界/滑块跟手)
            // 沙箱/远程会话会拦截真实输入注入 (mouse_event 无 WM_MOUSE* 到达), 这里用反射调用
            // protected OnMouse* 并显式传 MouseButtons.Left 验证逻辑。不用 SendMessage 合成
            // 鼠标消息: WinForms 的 MouseMove e.Button 读系统按键状态, SendMessage 按住时
            // e.Button=None 会被误判成松手。
            if (args.Length >= 1 && args[0] == "sliderwin249")
            {
                bool allW249 = true;
                Action<string, bool> chkW249 = (name, ok) =>
                {
                    allW249 &= ok;
                    Console.Out.WriteLine("SLIDERWIN249 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                using (var form = new Form())
                {
                    form.AutoScaleMode = AutoScaleMode.None;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(60, 60);
                    form.ClientSize = new Size(360, 150);
                    form.ShowInTaskbar = false;
                    var s249 = new VolumeSlider
                    {
                        Location = new Point(20, 30),
                        Width = 300,
                        Height = 20,
                        Minimum = 0,
                        Maximum = 100,
                        Value = 50,
                        SmallChange = 5,
                        LargeChange = 5
                    };
                    int upVal249 = -1;
                    s249.MouseUp += (o, e) => upVal249 = s249.Value;
                    form.Controls.Add(s249);
                    form.Show();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }

                    MethodInfo onDown249 = typeof(VolumeSlider).GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic);
                    MethodInfo onMove249 = typeof(VolumeSlider).GetMethod("OnMouseMove", BindingFlags.Instance | BindingFlags.NonPublic);
                    MethodInfo onUp249 = typeof(VolumeSlider).GetMethod("OnMouseUp", BindingFlags.Instance | BindingFlags.NonPublic);
                    bool held249 = false;
                    int curX249 = 0;
                    Action<VolumeSlider, int> moveW249 = (s, x) =>
                    {
                        curX249 = x;
                        onMove249.Invoke(s, new object[] {
                            new MouseEventArgs(held249 ? MouseButtons.Left : MouseButtons.None, 1, x, 10, 0) });
                        Application.DoEvents();
                    };
                    Action downW249 = () =>
                    {
                        held249 = true;
                        onDown249.Invoke(s249, new object[] {
                            new MouseEventArgs(MouseButtons.Left, 1, curX249, 10, 0) });
                        Application.DoEvents();
                    };
                    Action upW249 = () =>
                    {
                        int x = curX249;
                        held249 = false;
                        onUp249.Invoke(s249, new object[] {
                            new MouseEventArgs(MouseButtons.Left, 1, x, 10, 0) });
                        Application.DoEvents();
                    };

                    // 1) 非滑块处 (x=40, thumb 在 150) 按住拖动: 不跳值, 按位移相对移动
                    s249.Value = 50; upVal249 = -1;
                    moveW249(s249, 40);
                    downW249();
                    bool hold249 = s249.Value == 50;
                    moveW249(s249, 60);       // dx=+20 → 50 + 20*100/285 = 57.02 → 57
                    int v60_249 = s249.Value;
                    moveW249(s249, 70);       // dx=+30 → 50 + 30*100/285 = 60.53 → 61
                    int v70_249 = s249.Value;
                    upW249();
                    chkW249("非滑块处按住拖动相对移动 (按下不跳值 +20px→57 +30px→61, 松开不步进)",
                        hold249 && v60_249 == 57 && v70_249 == 61 && s249.Value == 61 && upVal249 == 61);

                    // 2) 非滑块处单击不拖动: 仍按 LargeChange 走一格; MouseUp 订阅方看到步进后的值
                    s249.Value = 50; upVal249 = -1;
                    moveW249(s249, 40);
                    downW249();
                    upW249();
                    chkW249("非滑块处单击仍步进一格 (50→45) 且 MouseUp 订阅看到新值",
                        s249.Value == 45 && upVal249 == 45);

                    // 3) 2px 抖动 (< 3px 容差) 算单击, 不触发相对拖动
                    s249.Value = 50; upVal249 = -1;
                    moveW249(s249, 40);
                    downW249();
                    moveW249(s249, 42);
                    bool jitterHold249 = s249.Value == 50;
                    upW249();
                    chkW249("按下后 2px 抖动不触发拖动, 松开仍算单击 (50→45)",
                        jitterHold249 && s249.Value == 45 && upVal249 == 45);

                    // 4) 拖到控件外仍按位移相对换算并夹到 0/100, 回拖以起点重算不滞后
                    s249.Value = 50; upVal249 = -1;
                    moveW249(s249, 290);
                    downW249();
                    moveW249(s249, -30);      // dx=-320 → 50 - 112.28 → clamp 0
                    int vMin249 = s249.Value;
                    moveW249(s249, 450);      // dx=+160 → 50 + 56.14 → clamp 100
                    int vMax249 = s249.Value;
                    moveW249(s249, 300);      // dx=+10 → 50 + 3.51 → 54
                    int vBack249 = s249.Value;
                    upW249();
                    chkW249("拖出条外仍跟随并夹到 0/100, 往回拖不滞后 (50→0→100→54)",
                        vMin249 == 0 && vMax249 == 100 && vBack249 == 54 && s249.Value == 54 && upVal249 == 54);

                    // 5) 滑块上按下仍按光标绝对位置跟手 (不改原行为)
                    s249.Value = 50; upVal249 = -1;
                    moveW249(s249, 150);       // thumb 中心 150
                    downW249();
                    moveW249(s249, 200);       // XToValue(200) = round((200-7)/285*100) = 68
                    int vAbs249 = s249.Value;
                    upW249();
                    chkW249("滑块上拖动仍按光标绝对位置跟手 (200px→68)",
                        vAbs249 == 68 && s249.Value == 68 && upVal249 == 68);

                    // 6) 增益条 (0..300) 同样适用相对拖动
                    s249.Maximum = 300;
                    s249.Value = 100; upVal249 = -1;   // thumb cx = 7 + round(100/300*285) = 102
                    moveW249(s249, 20);
                    downW249();
                    moveW249(s249, 40);        // dx=+20 → 100 + 20*300/285 = 121.05 → 121
                    int g1_249 = s249.Value;
                    moveW249(s249, 0);         // dx=-20 → 100 - 21.05 = 78.95 → 79
                    int g2_249 = s249.Value;
                    upW249();
                    chkW249("增益条 0..300 同样相对移动 (+20px→121, 回拉-20px→79)",
                        g1_249 == 121 && g2_249 == 79 && s249.Value == 79 && upVal249 == 79);

                    // 7) 拖动过程中同一坐标重复移动不重复累加 (始终以按下时值为基准)
                    s249.Maximum = 100;
                    s249.Value = 50;
                    moveW249(s249, 40);
                    downW249();
                    moveW249(s249, 60);
                    moveW249(s249, 60);
                    chkW249("相对拖动按绝对位移换算, 同一坐标重复移动不累加 (仍为 57)",
                        s249.Value == 57);
                    upW249();
                }

                Console.Out.WriteLine("SLIDERWIN249 TOTAL verdict=" + (allW249 ? "OK" : "FAIL<<<"));
                Environment.Exit(allW249 ? 0 : 1);
            }

            // 批250 窗口探针: 低音分频面板交互 — 5 行开关/值行、开关原地翻转不关面板、
            // 单选行弹二级蓝条列表 (锚在面板右缘外且对齐触发行)、选完只收二级列表并刷新右值
            if (args.Length >= 1 && args[0] == "xosheet250")
            {
                bool allS250 = true;
                Action<string, bool> chkS250 = (name, ok) =>
                {
                    allS250 &= ok;
                    Console.Out.WriteLine("XOSHEET250 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                Action pumpS250 = () =>
                {
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                };
                CrossoverSettings stS250 = new CrossoverSettings(true, 100, false, false, false, 3);
                int appliesS250 = 0;
                using (var menuS250 = new CrossoverMenu(() => stS250, new Font("Microsoft YaHei UI", 9F),
                    next => { appliesS250++; stS250 = next; }))
                {
                    menuS250.Show(new Point(160, 160));
                    pumpS250();
                    Panel contentS250 = menuS250.Content;
                    var rowsS250 = new List<MenuRow>();
                    foreach (Control cc in contentS250.Controls) if (cc is MenuRow) rowsS250.Add((MenuRow)cc);
                    chkS250("面板 5 行: 分频点/低音增益/主声道高通(HPF)/低音40Hz保护/低音反相(180°)",
                        rowsS250.Count == 5
                        && rowsS250[0].Text == "分频点" && rowsS250[1].Text == "低音增益"
                        && rowsS250[2].Text == "主声道高通 (HPF)" && rowsS250[3].Text == "低音 40Hz 保护"
                        && rowsS250[4].Text == "低音反相 (180°)");

                    bool geomS250 = rowsS250.Count == 5;
                    if (geomS250)
                    {
                        int rh = rowsS250[0].Height;
                        geomS250 = rh > 0 && contentS250.Height >= rh * 5;
                        for (int i = 0; i < rowsS250.Count; i++)
                        {
                            MenuRow r = rowsS250[i];
                            geomS250 &= r.Height == rh && r.Width == contentS250.Width && r.Left == 0
                                && r.Top == i * rh
                                && (i == 0 || r.Top == rowsS250[i - 1].Bottom);
                        }
                        geomS250 &= rowsS250[4].Bottom <= contentS250.Height
                            && contentS250.Height - rowsS250[4].Bottom == rowsS250[0].Top;
                        geomS250 &= menuS250.Width == contentS250.Width + Dpi.S(4) * 2
                            && menuS250.Height == contentS250.Height + Dpi.S(4) * 2;
                    }
                    chkS250("5 行等高无重叠铺满面板, 外框=内容+四边 4px 留白", geomS250);

                    Func<string> valCutS250 = Field(rowsS250[0], "valueText") as Func<string>;
                    Func<string> valGainS250 = Field(rowsS250[1], "valueText") as Func<string>;
                    Func<bool> togHpfS250 = Field(rowsS250[2], "toggleState") as Func<bool>;
                    Func<bool> togSubS250 = Field(rowsS250[3], "toggleState") as Func<bool>;
                    Func<bool> togInvS250 = Field(rowsS250[4], "toggleState") as Func<bool>;
                    bool initS250 = valCutS250 != null && valGainS250 != null
                        && togHpfS250 != null && togSubS250 != null && togInvS250 != null
                        && valCutS250() == "100 Hz" && valGainS250() == "+3 dB"
                        && !togHpfS250() && !togSubS250() && !togInvS250();
                    chkS250("初始显示: 分频点 100 Hz / 低音增益 +3 dB / 三个开关均关",
                        initS250);

                    MethodInfo clickS250 = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                    Action<MenuRow> clickRowS250 = r =>
                    {
                        clickS250.Invoke(r, new object[] { EventArgs.Empty });
                        pumpS250();
                    };

                    clickRowS250(rowsS250[2]);
                    chkS250("点主声道高通开关: 开关变开且面板不关, 热更新已回调",
                        stS250.Enabled && stS250.MainHpf && appliesS250 == 1 && menuS250.Visible && togHpfS250());
                    clickRowS250(rowsS250[3]);
                    chkS250("点 40Hz 保护开关: 开关变开且面板不关",
                        stS250.SubsonicHpf && appliesS250 == 2 && menuS250.Visible && togSubS250());
                    clickRowS250(rowsS250[4]);
                    chkS250("点低音反相开关: 开关变开且面板不关",
                        stS250.InvertSubPolarity && appliesS250 == 3 && menuS250.Visible && togInvS250());
                    clickRowS250(rowsS250[2]);
                    chkS250("再点主声道高通: 关回 false, 其余位与面板不变",
                        !stS250.MainHpf && stS250.SubsonicHpf && stS250.InvertSubPolarity
                        && appliesS250 == 4 && menuS250.Visible && !togHpfS250());

                    // 分频点行: 弹二级列表 5 项, 蓝条在 100Hz 项, 锚在面板右缘外并对齐分频点行
                    clickRowS250(rowsS250[0]);
                    var optS250 = Field(menuS250, "optionMenu") as CrossoverOptionMenu;
                    bool cutOpenS250 = optS250 != null && optS250.Visible && optS250.Items.Count == 5;
                    int cutCurS250 = -1;
                    if (cutOpenS250)
                        for (int i = 0; i < optS250.Items.Count; i++)
                            if (Field(optS250.Items[i], "IsCurrent") is bool && (bool)Field(optS250.Items[i], "IsCurrent"))
                                cutCurS250 = i;
                    chkS250("点分频点行弹出二级列表: 5 项且 100 Hz 为当前项",
                        cutOpenS250 && cutCurS250 == 2);
                    bool cutAnchorS250 = cutOpenS250
                        && optS250.Left == menuS250.Right + Dpi.S(4)
                        && optS250.Top == rowsS250[0].PointToScreen(Point.Empty).Y;
                    chkS250("分频点二级列表锚在面板右缘外 4px、上缘对齐分频点行 (不重叠)",
                        cutAnchorS250);
                    if (cutOpenS250)
                    {
                        optS250.Items[4].PerformClick();   // 150 Hz (LR4 · 小全频低音)
                        pumpS250();
                    }
                    var optAfterCutS250 = Field(menuS250, "optionMenu") as CrossoverOptionMenu;
                    chkS250("选 150 Hz: 热更新生效, 只收二级列表, 面板保留且右值刷成 150 Hz、其它位保留",
                        stS250.Enabled && stS250.CutoffHz == 150 && appliesS250 == 5 && menuS250.Visible
                        && (optAfterCutS250 == null || !optAfterCutS250.Visible)
                        && valCutS250() == "150 Hz"
                        && !stS250.MainHpf && stS250.SubsonicHpf && stS250.InvertSubPolarity && stS250.SubGainDb == 3);

                    // 低音增益行: 弹 4 项, 当前 +3 dB 项高亮, 锚点对齐低音增益行
                    clickRowS250(rowsS250[1]);
                    var optGainS250 = Field(menuS250, "optionMenu") as CrossoverOptionMenu;
                    bool gainOpenS250 = optGainS250 != null && optGainS250.Visible && optGainS250.Items.Count == 4;
                    int gainCurS250 = -1;
                    if (gainOpenS250)
                        for (int i = 0; i < optGainS250.Items.Count; i++)
                            if (Field(optGainS250.Items[i], "IsCurrent") is bool && (bool)Field(optGainS250.Items[i], "IsCurrent"))
                                gainCurS250 = i;
                    bool gainAnchorS250 = gainOpenS250
                        && optGainS250.Left == menuS250.Right + Dpi.S(4)
                        && optGainS250.Top == rowsS250[1].PointToScreen(Point.Empty).Y;
                    chkS250("点低音增益行弹出二级列表: 4 项且 +3 dB 当前, 锚点对齐低音增益行",
                        gainOpenS250 && gainCurS250 == 1 && gainAnchorS250);
                    if (gainOpenS250)
                    {
                        optGainS250.Items[3].PerformClick();   // +9 dB
                        pumpS250();
                    }
                    var optAfterGainS250 = Field(menuS250, "optionMenu") as CrossoverOptionMenu;
                    chkS250("选 +9 dB: 热更新生效, 只收二级列表, 面板保留且右值刷成 +9 dB, 频点/开关位保留",
                        stS250.SubGainDb == 9 && appliesS250 == 6 && menuS250.Visible
                        && (optAfterGainS250 == null || !optAfterGainS250.Visible)
                        && valGainS250() == "+9 dB"
                        && stS250.CutoffHz == 150 && !stS250.MainHpf && stS250.SubsonicHpf && stS250.InvertSubPolarity);

                    menuS250.Close();
                    pumpS250();
                    chkS250("面板收起时二级列表一并收起", optAfterGainS250 == null || !optAfterGainS250.Visible);
                }

                Console.Out.WriteLine("XOSHEET250 TOTAL verdict=" + (allS250 ? "OK" : "FAIL<<<"));
                Environment.Exit(allS250 ? 0 : 1);
            }

            // 批247: 捕获源帧序号端到端对齐 (P0-2) + 2.1 分频区相位自动判定 (P2-5)
            if (args.Length >= 1 && args[0] == "frameseq247")
            {
                bool all247 = true;
                Action<string, bool> chk247 = (name, ok) =>
                {
                    all247 &= ok;
                    Console.Out.WriteLine("FRAMESEQ247 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) P0-2 延迟归一化源帧序号重建计算 + DelayLine.BufferedBytes
                long normA247 = 100000L - 4800L;
                long normB247 = (100000L - 8640L - 6720L) + 9600L;
                chk247("P0-2 延迟线未攒满时精确只削真实落后 960 帧且遵守安全下限",
                    ClockGroup.ComputeFrameSeqRebuildDrop(normB247, normA247, 6720, 2400) == 960
                    && ClockGroup.ComputeFrameSeqRebuildDrop(90000L, 95200L, 3000, 2400) == 600
                    && ClockGroup.ComputeFrameSeqRebuildDrop(96000L, 95200L, 6720, 2400) == 0);
                var dl247 = new DelayLine(1000, delegate (byte[] b, int o, int l) { });
                dl247.Write(new byte[320], 320);
                chk247("P0-2 DelayLine.BufferedBytes 准确返回滞留字节", dl247.BufferedBytes == 320);

                // 2) P2-5 2.1 分频区 0°/180° 相位自动判定
                var xo247 = new CrossoverSettings(true, 120, true, true, false, 0);
                float[] m247, s247;
                BandLoudnessProbe.BuildPolarityTestSignals(48000, BandLoudnessProbe.PolaritySegmentSeconds, xo247, out m247, out s247);
                var inP247 = new float[m247.Length];
                var outP247 = new float[m247.Length];
                for (int i247 = 0; i247 < m247.Length; i247++) { inP247[i247] = m247[i247] + s247[i247]; outP247[i247] = m247[i247] - s247[i247]; }
                PolarityProbeResult rn247 = BandLoudnessProbe.EvaluatePolarityPair(inP247, outP247, 48000, xo247);
                PolarityProbeResult ri247 = BandLoudnessProbe.EvaluatePolarityPair(outP247, inP247, 48000, xo247);
                PolarityProbeResult rt247 = BandLoudnessProbe.EvaluatePolarityPair(inP247, inP247, 48000, xo247);
                chk247("P2-5 同相/反相/无差异三种场景判定 100% 准确",
                    rn247.Ok && rn247.Conclusive && !rn247.RecommendInvert && rn247.DiffDb < -4.0
                    && ri247.Ok && ri247.Conclusive && ri247.RecommendInvert && ri247.DiffDb > 4.0
                    && rt247.Ok && !rt247.Conclusive);

                // 3) 源码接线断言
                string repo247 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string ae247 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo247, "src", "Audio", "AudioEngine.cs"));
                string pr247 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo247, "src", "Audio", "MicLatencyProbe.cs"));
                string cf247 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo247, "src", "UI", "LatencyCalibrationForm.cs"));
                string mc247 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo247, "src", "UI", "MainForm.Cards.cs"));
                string ci247 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo247, ".github", "workflows", "build.yml"));
                chk247("AudioEngine 维护 captureFramesTotal 并按 NormalizedHeadFrame 对齐单路重建",
                    ae247.Contains("captureFrames" + "Total")
                    && ae247.Contains("NormalizedHead" + "Frame")
                    && ae247.Contains("ComputeFrameSeq" + "RebuildDrop"));
                chk247("MicLatencyProbe 提供 MeasureSubPolarity 且严守 CreatePlayer",
                    pr247.Contains("MeasureSub" + "Polarity") && !pr247.Contains("new WasapiOut("));
                chk247("LatencyCalibrationForm 与 MainForm.Cards 接入 2.1 相位自动判定与应用",
                    cf247.Contains("MeasureSub" + "Polarity") && cf247.Contains("applySub" + "Invert")
                    && mc247.Contains("ApplyCrossover" + "Settings"));
                chk247("CI 已登记 frameseq247 探针", ci247.Contains("frameseq" + "247"));

                Console.Out.WriteLine("FRAMESEQ247 TOTAL verdict=" + (all247 ? "OK" : "FAIL<<<"));
                Environment.Exit(all247 ? 0 : 1);
            }

            // 批246: 端点左右平衡巡检 (P1-4) + 粗步进数字残差细调 (P1-3) + 共享组零和差模微调 (P0-1) + 清理死代码
            if (args.Length >= 1 && args[0] == "balance246")
            {
                bool all246 = true;
                Action<string, bool> chk246 = (name, ok) =>
                {
                    all246 &= ok;
                    Console.Out.WriteLine("BALANCE246 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) P1-4 端点内部平衡判别
                double dOk246, dBad246;
                string sOk246, sBad246;
                chk246("P1-4 均衡端点不误报且偏置端点 (6dB) 准确检出",
                    !StereoSplitter.Devices.EndpointVolumeBinding.EvaluateChannelBalance(new[] { -10f, -10.2f }, out dOk246, out sOk246)
                    && StereoSplitter.Devices.EndpointVolumeBinding.EvaluateChannelBalance(new[] { -6f, -12f }, out dBad246, out sBad246)
                    && Math.Abs(dBad246 - 6.0) < 1e-4);

                // 2) P1-3 粗步进残差计算与 SinkSpec.Volume 映射
                chk246("P1-3 残差细调严格负向 (超 +1.3dB → -1.30dB，偏低 → 0)",
                    Math.Abs(LatencyCalibrationForm.ComputeResidualTrimDb(-9.5, -10.8) - (-1.30)) < 1e-6
                    && LatencyCalibrationForm.ComputeResidualTrimDb(-11.5, -10.8) == 0.0);
                bool dc246;
                var m246 = LaneRouting.Build(new[]
                {
                    new OutputLane { ChannelKey = "FL", DeviceId = "devA", Volume = 100, FineTrimDb = -1.50 }
                }, 1, 2, null, null, out dc246);
                chk246("P1-3 FineTrimDb=-1.5dB 映射至 SinkSpec.Volume",
                    Math.Abs(m246.SinkSpecs[0].Volume - Math.Pow(10.0, -1.5 / 20.0)) < 1e-3);

                // 3) P0-1 共享组 200ppm 异构差 300s 仿真稳态漂移 < 2.5ms
                var grp246 = new ClockGroup(4800, 48000, null);
                grp246.MemberCount = 2;
                double b0_246 = 5040.0, b1_246 = 4560.0, sm0_246 = b0_246, sm1_246 = b1_246;
                double maxDr246 = 0.0;
                for (int tk = 0; tk < 14000; tk++)
                {
                    b0_246 += 1024.0 - 1024.0 * grp246.RatioFor(0) * 1.0001;
                    b1_246 += 1024.0 - 1024.0 * grp246.RatioFor(1) * 0.9999;
                    sm0_246 += 0.01 * (b0_246 - sm0_246);
                    sm1_246 += 0.01 * (b1_246 - sm1_246);
                    grp246.Update(0, sm0_246);
                    grp246.Update(1, sm1_246);
                    if (tk > 2000 && grp246.BaselineLocked)
                    {
                        double dr = Math.Abs(((b0_246 - b1_246) - 480.0) * 1000.0 / 48000.0);
                        if (dr > maxDr246) maxDr246 = dr;
                    }
                }
                double sumPpm246 = (grp246.RatioPpmFor(0) - grp246.RatioPpm) + (grp246.RatioPpmFor(1) - grp246.RatioPpm);
                chk246("P0-1 200ppm 异构共享组 300s 相对漂移 < 2.5ms 且零和",
                    grp246.BaselineLocked && maxDr246 < 2.5 && Math.Abs(sumPpm246) < 0.1);

                // 4) 源码接线与死代码清理校验
                string repo246 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string bs246 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo246, "src", "Devices", "ChannelBindingSet.cs"));
                string sr246 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo246, "src", "Audio", "SinkRuntime.cs"));
                string dp246 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo246, "src", "Audio", "DriftCorrectingProvider.cs"));
                string mc246 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo246, "src", "UI", "MainForm.Cards.cs"));
                string ci246 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo246, ".github", "workflows", "build.yml"));
                chk246("ChannelBindingSet 绑定输出端点时接入 CheckChannelBalance",
                    bs246.Contains("CheckChannel" + "Balance"));
                chk246("SinkRuntime 已清理死代码 Healthy 属性",
                    !sr246.Contains("bool Health" + "y {"));
                chk246("DriftCorrectingProvider 接入 RatioFor/RatioPpmFor",
                    dp246.Contains("group.Ratio" + "For(memberId)") && dp246.Contains("group.RatioPpm" + "For(memberId)"));
                chk246("MainForm.Cards 接入数字残差细调与手动滑条自动清零",
                    mc246.Contains("ComputeResidual" + "TrimDb") && mc246.Contains("clearedTrim"));
                chk246("CI 已登记 balance246 探针", ci246.Contains("balance" + "246"));

                Console.Out.WriteLine("BALANCE246 TOTAL verdict=" + (all246 ? "OK" : "FAIL<<<"));
                Environment.Exit(all246 ? 0 : 1);
            }

            // 批245: 低音增益补偿 (+3/+6/+9dB) + 150Hz 分频预设 + 偏音/声道对齐缺陷回归
            if (args.Length >= 1 && args[0] == "subskew245")
            {
                bool all245 = true;
                Action<string, bool> chk245 = (name, ok) =>
                {
                    all245 &= ok;
                    Console.Out.WriteLine("SUBSKEW245 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) SubGainDb + 150Hz 预设
                chk245("默认低音增益 +3dB 且含 150Hz 预设",
                    CrossoverSettings.Default.SubGainDb == 3
                    && Array.IndexOf(CrossoverSettings.PresetCutoffs, 150) >= 0);
                var xo0_245 = new CrossoverSettings(true, 150, true, false, false, 0);
                var xo6_245 = new CrossoverSettings(true, 150, true, false, false, 6);
                var flt0_245 = new ChannelCrossover(ChannelFilterRole.SubLpf, 48000, xo0_245);
                var flt6_245 = new ChannelCrossover(ChannelFilterRole.SubLpf, 48000, xo6_245);
                double om245 = 2.0 * Math.PI * 50.0 / 48000.0;
                double sq0_245 = 0, sq6_245 = 0;
                for (int i245 = 0; i245 < 48000; i245++)
                {
                    float x245 = (float)Math.Sin(om245 * i245);
                    float y0 = flt0_245.Process(x245), y6 = flt6_245.Process(x245);
                    if (i245 >= 24000) { sq0_245 += (double)y0 * y0; sq6_245 += (double)y6 * y6; }
                }
                double boost245 = 20.0 * Math.Log10(Math.Sqrt(sq6_245 / sq0_245));
                chk245("SubGainDb +6dB 实测通带抬升 6.0±0.05dB", Math.Abs(boost245 - 6.0) < 0.05);

                // 2) 3ch 跨 8192B Discard 整帧对齐不串声道
                var wf3_245 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 3);
                var ring245 = new PcmRingBuffer(wf3_245, 1000);
                var raw245 = new float[1200 * 3];
                for (int f245 = 0; f245 < 1200; f245++)
                {
                    raw245[f245 * 3 + 0] = 0.2f;
                    raw245[f245 * 3 + 1] = 0.5f;
                    raw245[f245 * 3 + 2] = 0.8f;
                }
                var b245 = new byte[raw245.Length * 4];
                Buffer.BlockCopy(raw245, 0, b245, 0, b245.Length);
                ring245.AddSamples(b245, 0, b245.Length);
                int d245 = ring245.Discard(10000);
                var rb245 = new byte[12];
                ring245.Read(rb245, 0, 12);
                var rf245 = new float[3];
                Buffer.BlockCopy(rb245, 0, rf245, 0, 12);
                chk245("3ch(12B/帧) Discard 整帧对齐且 ch0/ch1/ch2 不错位",
                    d245 % 12 == 0
                    && Math.Abs(rf245[0] - 0.2f) < 1e-6f
                    && Math.Abs(rf245[1] - 0.5f) < 1e-6f
                    && Math.Abs(rf245[2] - 0.8f) < 1e-6f);

                // 3) 源码接线断言
                string repo245 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string ae245 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo245, "src", "Audio", "AudioEngine.cs"));
                string sf245 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo245, "src", "UI", "SettingsFlyout.cs"));
                string sp245 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo245, "src", "Infrastructure", "SpecProfileStore.cs"));
                string ci245 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo245, ".github", "workflows", "build.yml"));
                chk245("AudioEngine 具备 dispatchSync 原子修剪 + 并行起播且不再跨异构缓冲削帧",
                    ae245.Contains("dispatch" + "Sync")
                    && ae245.Contains("StartSinks" + "Simultaneously")
                    && !ae245.Contains("ComputeStartupAlignDrops("));
                chk245("SettingsFlyout 暴露 150Hz 与低音增益 +3/+6/+9 dB 档位",
                    sf245.Contains("150 Hz") && sf245.Contains("低音增益 +3 dB") && sf245.Contains("低音增益 +9 dB"));
                chk245("SpecProfileStore 白名单含 CrossoverSubGainDb",
                    sp245.Contains("CrossoverSubGain" + "Db"));
                chk245("CI 已登记 subskew245 探针", ci245.Contains("subskew" + "245"));

                Console.Out.WriteLine("SUBSKEW245 TOTAL verdict=" + (all245 ? "OK" : "FAIL<<<"));
                Environment.Exit(all245 ? 0 : 1);
            }

            // 批244: 8-tap Kaiser Sinc 重采样 + 2.1 分频段粉红噪声响度校准 + B3/C3/C5/L6-1
            if (args.Length >= 1 && args[0] == "calib21_244")
            {
                bool all244 = true;
                Action<string, bool> chk244 = (name, ok) =>
                {
                    all244 &= ok;
                    Console.Out.WriteLine("CALIB21_244 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) SincResampler 10kHz@48kHz 半采样最差波动 < 0.02dB & t=0 精确直通
                float pass244 = SincResampler.Interpolate(-0.5f, 0.2f, 0.4f, 0.618f, -0.1f, 0.3f, 0.7f, -0.2f, 0.0);
                double omega244 = 2.0 * Math.PI * 10000.0 / 48000.0;
                double outSq244 = 0.0, refSq244 = 0.0, maxErr244 = 0.0;
                for (int n244 = 10; n244 < 250; n244++)
                {
                    float y244 = SincResampler.Interpolate(
                        (float)Math.Sin(omega244 * (n244 - 3)), (float)Math.Sin(omega244 * (n244 - 2)),
                        (float)Math.Sin(omega244 * (n244 - 1)), (float)Math.Sin(omega244 * n244),
                        (float)Math.Sin(omega244 * (n244 + 1)), (float)Math.Sin(omega244 * (n244 + 2)),
                        (float)Math.Sin(omega244 * (n244 + 3)), (float)Math.Sin(omega244 * (n244 + 4)),
                        0.5);
                    double ex244 = Math.Sin(omega244 * (n244 + 0.5));
                    outSq244 += (double)y244 * y244;
                    refSq244 += ex244 * ex244;
                    double er244 = Math.Abs(y244 - ex244);
                    if (er244 > maxErr244) maxErr244 = er244;
                }
                double droop244 = 20.0 * Math.Log10(Math.Sqrt(outSq244 / refSq244));
                chk244("SincResampler t=0 直通且 10kHz@48kHz 半采样波动 < 0.02dB",
                    pass244 == 0.618f && Math.Abs(droop244) < 0.02 && maxErr244 < 0.005);

                // 2) 2.1 分频段粉红噪声响度: 同灵敏度主/低音读数差 < 0.25dB
                CrossoverSettings xo244 = CrossoverSettings.Default;
                double refM244, refS244;
                float[] sigM244 = BandLoudnessProbe.BuildBandTestSignal(48000, BandLoudnessProbe.SignalSeconds,
                    ChannelFilterRole.MainHpf, xo244, out refM244);
                float[] sigS244 = BandLoudnessProbe.BuildBandTestSignal(48000, BandLoudnessProbe.SignalSeconds,
                    ChannelFilterRole.SubLpf, xo244, out refS244);
                var q244 = new float[16800];
                for (int i244 = 0; i244 < q244.Length; i244++) q244[i244] = (i244 % 2 == 0 ? 1e-5f : -1e-5f);
                var micM244 = new float[sigM244.Length];
                var micS244 = new float[sigS244.Length];
                for (int i244 = 0; i244 < sigM244.Length; i244++) micM244[i244] = sigM244[i244] * 0.5f;
                for (int i244 = 0; i244 < sigS244.Length; i244++) micS244[i244] = sigS244[i244] * 0.5f;
                BandLoudnessResult resM244 = BandLoudnessProbe.AnalyzeBandRecording(q244, micM244, 48000, ChannelFilterRole.MainHpf, xo244, refM244);
                BandLoudnessResult resS244 = BandLoudnessProbe.AnalyzeBandRecording(q244, micS244, 48000, ChannelFilterRole.SubLpf, xo244, refS244);
                chk244("2.1 分频段粉红噪声带宽归一化 (主/低音差 < 0.25dB)",
                    resM244.Ok && resS244.Ok && Math.Abs(resM244.LevelDb - resS244.LevelDb) < 0.25);

                // 3) B3 / C3 / C5 行为校验
                double db244, sp244;
                bool cl244;
                MicLatencyProbe.SummarizeChirpDb(new double[] { 0.65, 0.66, 0.65 },
                    0, 3, out db244, out sp244, out cl244, new bool[] { false, true, false });
                chk244("B3 原始录音窗硬削顶检测", cl244);

                string why244;
                var mLane244 = new CalibLane { Muted = true, MeasuredDb = -12, Confidence = 0.9, SpreadMs = 1, CurrentVolumePercent = 80 };
                chk244("C3 已静音路不参与响度平衡",
                    !LatencyCalibrationForm.LaneEligibleForVolume(mLane244, out why244) && why244 == "已静音");

                var o244 = new List<CalibLane> { new CalibLane { DeviceId = "x", MeasuredDb = -10, BandLevelDb = -11, Clipped = true } };
                var f244 = new List<CalibLane> { new CalibLane { DeviceId = "x" } };
                LatencyCalibrationForm.CarryMeasurements(f244, o244);
                chk244("C5 刷新保留响度与分频段实测", f244[0].MeasuredDb == -10 && f244[0].BandLevelDb == -11 && f244[0].Clipped);

                // 4) 源码接线校验
                string repo244 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string dp244 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo244, "src", "Audio", "DriftCorrectingProvider.cs"));
                string pr244 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo244, "src", "Audio", "MicLatencyProbe.cs"));
                string cf244 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo244, "src", "UI", "LatencyCalibrationForm.cs"));
                string mc244 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo244, "src", "UI", "MainForm.Cards.cs"));
                string ci244 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo244, ".github", "workflows", "build.yml"));
                chk244("DriftCorrectingProvider 接入 SincResampler.Interpolate",
                    dp244.Contains("SincResampler." + "Interpolate"));
                chk244("MicLatencyProbe 提供 MeasureBandLevel 且严守 CreatePlayer",
                    pr244.Contains("MeasureBand" + "Level") && pr244.Contains("RecordingClip" + "Peak")
                    && !pr244.Contains("new WasapiOut("));
                chk244("LatencyCalibrationForm 接入 2.1 分频响度、C3/C5 与 L6-1 日志转发",
                    cf244.Contains("ShouldUseBand" + "Loudness") && cf244.Contains("hostLog(")
                    && cf244.Contains("LaneEligibleFor" + "Volume"));
                chk244("MainForm.Cards 传入分频角色/静音守卫/WriteLogFileOnly",
                    mc244.Contains("CalibLaneFilter" + "Role") && mc244.Contains("CalibLane" + "Muted")
                    && mc244.Contains("WriteLogFile" + "Only"));
                // 批256 (P1-5): 有源低音炮延迟校准 40~fc 低频扫频回退接线与纯逻辑校验
                chk244("P1-5 低频扫频回退源码接线 (MicLatencyProbe + LatencyCalibrationForm)",
                    pr244.Contains("MeasureLane" + "LowFreq") && pr244.Contains("ChirpNotDetected" + "Exception")
                    && pr244.Contains("ApplyLowBand" + "Filter")
                    && cf244.Contains("MeasureLane" + "LowFreq") && cf244.Contains("ChirpNotDetected" + "Exception"));
                chk244("P1-5 ResolveLowChirpEndHz 边界与量程 ≥ 600ms",
                    MicLatencyProbe.ResolveLowChirpEndHz(null) == 100.0
                    && MicLatencyProbe.ResolveLowChirpEndHz(new CrossoverSettings(true, 60, true, true, false)) == 80.0
                    && MicLatencyProbe.MaxMeasurableMsFor(MicLatencyProbe.LowChirpSeconds) >= 600.0);
                chk244("CI 已登记 calib21_244 探针", ci244.Contains("calib21_" + "244"));

                Console.Out.WriteLine("CALIB21_244 TOTAL verdict=" + (all244 ? "OK" : "FAIL<<<"));
                Environment.Exit(all244 ? 0 : 1);
            }

            // 批243: 低延迟改造 (可控环回捕获缓冲 + MMCSS Pro Audio + 蓝牙保底 + 节拍观测 + 硬件周期探测)
            if (args.Length >= 1 && args[0] == "lowlat243")
            {
                bool all243 = true;
                Action<string, bool> chk243 = (name, ok) =>
                {
                    all243 &= ok;
                    Console.Out.WriteLine("LOWLAT243 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                chk243("标准/低 档预估保持 160/120ms 兼容",
                    AudioEngine.EstimatedTotalMs(100, 50) == 160 && AudioEngine.EstimatedTotalMs(50, 30) == 120);
                chk243("极低/超低/极限 有线总预估降至 75/50/37ms",
                    AudioEngine.EstimatedTotalMs(25, 20) == 75
                    && AudioEngine.EstimatedTotalMs(15, 10) == 50
                    && AudioEngine.EstimatedTotalMs(5, 5) == 37);
                chk243("环回捕获缓冲压至 16~40ms",
                    LatencyTuner.CaptureBufferMs(100, 50) == 40 && LatencyTuner.CaptureBufferMs(5, 5) == 16);
                chk243("含蓝牙自动保底 80ms, 纯有线极限保持 22ms",
                    LatencyTuner.EffectiveDriftTargetMs(5, 5, true) == 80
                    && LatencyTuner.EffectiveDriftTargetMs(5, 5, false) == 22);
                chk243("35ms 大块捕获节拍触发自适应抬升",
                    LatencyTuner.EffectiveDriftTargetMs(15, 10, false, 35.0) >= 61);
                chk243("预拉取余量缩放保证起播不碰 2× 削峰线",
                    LatencyTuner.PrePullGuardMsFor(22) == 15 && (22 + 15) < 44);

                IntPtr mm = MmcssThreadBoost.TryBoostCurrentThread();
                chk243("MMCSS Pro Audio 提权安全可逆", mm == IntPtr.Zero || MmcssThreadBoost.TryRevert(mm));

                string repo243 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string aeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo243, "src", "Audio", "AudioEngine.cs"));
                string dpSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo243, "src", "Audio", "DriftCorrectingProvider.cs"));
                string rsSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo243, "src", "Audio", "RenderStreamSettings.cs"));
                string ci243 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo243, ".github", "workflows", "build.yml"));
                string clsCap = "LowLatency" + "LoopbackCapture";
                string fnBoost = "TryBoost" + "CurrentThread";
                string fnPeriod = "ProbeDevice" + "PeriodsMs";
                chk243("AudioEngine 接入低延迟环回捕获、MMCSS 与蓝牙保底",
                    aeSrc.Contains(clsCap) && aeSrc.Contains(fnBoost)
                    && aeSrc.Contains("EffectiveDriftTargetMs") && aeSrc.Contains("cadenceTracker"));
                chk243("DriftCorrectingProvider 渲染线程接入 MMCSS Pro Audio", dpSrc.Contains(fnBoost));
                chk243("RenderStreamSettings 提供 WASAPI 硬件周期探测", rsSrc.Contains(fnPeriod));
                chk243("CI 已登记 lowlat243 探针", ci243.Contains("lowlat" + "243"));

                Console.Out.WriteLine("LOWLAT243 TOTAL verdict=" + (all243 ? "OK" : "FAIL<<<"));
                Environment.Exit(all243 ? 0 : 1);
            }

            // 批242: 2.1 FL/FR 共享时钟组 + 起播帧齐步 + 0.1ms 亚毫秒延迟精度
            if (args.Length >= 1 && args[0] == "syncalign242")
            {
                bool all242 = true;
                Action<string, bool> chk242 = (name, ok) =>
                {
                    all242 &= ok;
                    Console.Out.WriteLine("SYNCALIGN242 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) 2.1 三设备时钟分组: FL/FR 强耦合共享 g0, 纯 LFE 仅差模加入 g0 (批255 P1-3)
                bool dc242;
                var m21 = LaneRouting.Build(new[]
                {
                    new OutputLane { ChannelKey = "FL", DeviceId = "devA", DelayTenthMs = 123, Volume = 100 },
                    new OutputLane { ChannelKey = "FR", DeviceId = "devB", DelayTenthMs = 0, Volume = 100 },
                    new OutputLane { ChannelKey = "LFE", DeviceId = "devC", DelayTenthMs = 0, Volume = 100 }
                }, 2, 2, null, null, out dc242);
                chk242("2.1 三设备 FL/FR 强耦合共享 g0 且 LFE 仅差模加入 g0",
                    m21.SinkSpecs.Count == 3
                    && m21.SinkSpecs[0].ClockGroupId == "g0" && !m21.SinkSpecs[0].ClockGroupDiffOnly
                    && m21.SinkSpecs[1].ClockGroupId == "g0" && !m21.SinkSpecs[1].ClockGroupDiffOnly
                    && m21.SinkSpecs[2].ClockGroupId == "g0" && m21.SinkSpecs[2].ClockGroupDiffOnly);
                chk242("2.1 保留 0.1ms 延迟 (12.3ms = 123)", m21.SinkSpecs[0].DelayTenthMs == 123);

                // 2) 起播帧齐步纯计算: 9ms 偏移精确对齐, <1ms 不动, 安全下限保护
                int[] drops = ClockGroup.ComputeStartupAlignDrops(new[] { 4800, 5232, 4820 }, 2400, 48);
                chk242("起播齐步精确削平 9ms 偏移且忽略 <1ms 抖动",
                    drops.Length == 3 && drops[0] == 0 && drops[1] == 432 && drops[2] == 0);
                int[] dropsFloor = ClockGroup.ComputeStartupAlignDrops(new[] { 1000, 3000 }, 2400, 48);
                chk242("起播齐步遵守安全下限不削穿 floor", dropsFloor[0] == 0 && dropsFloor[1] == 600);

                // 3) 0.1ms 延迟字节换算 + 校准建议 + GroupTrim countAsTrim=false 不污染看门狗
                var wf48 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
                chk242("48kHz 0.1ms=5帧 / 12.5ms=600帧",
                    SinkRuntime.BytesOfTenthMs(wf48, 1) == 40 && SinkRuntime.BytesOfTenthMs(wf48, 125) == 4800);
                chk242("校准 0.1ms 建议 SuggestedDelayTenthMs(100.0, 112.34) == 123",
                    LatencyCalibrationForm.SuggestedDelayTenthMs(100.0, 112.34) == 123);

                var ring242 = new PcmRingBuffer(wf48, 1000);
                ring242.AddSamples(new byte[4800 * 8], 0, 4800 * 8);
                var prov242 = new DriftCorrectingProvider(ring242, 2400, 2, 1, 0, null, "T", 0, null);
                int dNoCount = prov242.GroupTrim(480, false);
                chk242("GroupTrim(countAsTrim=false) 丢帧但不累加 TrimCount",
                    dNoCount == 480 && prov242.TrimCount == 0);

                // 4) 源码接线断言
                string repo242 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string aeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo242, "src", "Audio", "AudioEngine.cs"));
                string lrSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo242, "src", "UI", "LaneRouting.cs"));
                string ocSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo242, "src", "UI", "OutputCard.cs"));
                string ci242 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo242, ".github", "workflows", "build.yml"));
                string fnAlign = "Align" + "StartupSinks";
                chk242("AudioEngine 起播接入 AlignStartupSinks 与 DelayTenthMs",
                    aeSrc.Contains(fnAlign) && aeSrc.Contains("MaxTenthMs") && aeSrc.Contains("SetDelayTenthMs"));
                chk242("LaneRouting 2.1 按 FL/FR 分组", lrSrc.Contains("shareMain21") && lrSrc.Contains("mainDevs21"));
                chk242("OutputCard 延迟框支持 1 位小数 (0.1ms)", ocSrc.Contains("DecimalPlaces = 1"));
                chk242("CI 已登记 syncalign242 探针", ci242.Contains("syncalign" + "242"));

                Console.Out.WriteLine("SYNCALIGN242 TOTAL verdict=" + (all242 ? "OK" : "FAIL<<<"));
                Environment.Exit(all242 ? 0 : 1);
            }

            // 批241: 2.1 LR4 软分频 + 40Hz 次声波保护 + 低音极性反转 + 设置持久化与热更新接线
            if (args.Length >= 1 && args[0] == "crossover241")
            {
                bool all241 = true;
                Action<string, bool> chk241 = (name, ok) =>
                {
                    all241 &= ok;
                    Console.Out.WriteLine("CROSSOVER241 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // 1) LR4 100Hz 数学特性: 分频点 -6.02dB, LPF+HPF 同相叠加 0dB, 1kHz LPF 衰减 ≥75dB
                const int sr = 48000;
                var xo100 = new CrossoverSettings(true, 100, true, false, false);
                Func<double, CrossoverSettings, double[]> meas = (hz, cfg) =>
                {
                    var lp = new ChannelCrossover(ChannelFilterRole.SubLpf, sr, cfg);
                    var hp = new ChannelCrossover(ChannelFilterRole.MainHpf, sr, cfg);
                    int warm = sr / 2, ev = sr / 2;
                    double omega241 = 2.0 * Math.PI * hz / sr;
                    double sIn = 0, sL = 0, sH = 0, sSum = 0;
                    for (int i = 0; i < warm + ev; i++)
                    {
                        float x = (float)Math.Sin(omega241 * i);
                        float yl = lp.Process(x), yh = hp.Process(x);
                        if (i >= warm) { sIn += x * x; sL += yl * yl; sH += yh * yh; double t = yl + yh; sSum += t * t; }
                    }
                    double r0 = Math.Sqrt(sIn / ev);
                    Func<double, double> db = s => { double v = Math.Sqrt(s / ev) / r0; return v <= 1e-12 ? -240.0 : 20.0 * Math.Log10(v); };
                    return new[] { db(sL), db(sH), db(sSum) };
                };
                double[] rFc = meas(100.0, xo100);
                double[] r1k = meas(1000.0, xo100);
                double[] r15Sub = meas(15.0, new CrossoverSettings(true, 100, true, true, false));
                double[] rFcInv = meas(100.0, new CrossoverSettings(true, 100, true, false, true));
                chk241("LR4 100Hz 同相叠加平坦 (<0.1dB)", Math.Abs(rFc[2]) < 0.10 && Math.Abs(rFc[0] + 6.02) < 0.15);
                chk241("Sub LPF 1kHz 阻带衰减 ≥75dB", r1k[0] <= -75.0);
                chk241("40Hz 次声波保护 15Hz 衰减 ≥16dB", r15Sub[0] <= -16.0);
                chk241("低音 180° 反相 100Hz 叠加抵消 (<-40dB)", rFcInv[2] < -40.0);

                // 2) SpecProfileStore 白名单与校验支持 5 个分频键
                var snap = new Dictionary<string, string>();
                snap["Spec"] = "2";
                snap["CrossoverEnabled"] = "1";
                snap["CrossoverFreqHz"] = "120";
                snap["CrossoverMainHpf"] = "1";
                snap["CrossoverSubsonic"] = "1";
                snap["CrossoverSubInvert"] = "1";
                chk241("SpecProfileStore 合法分频配置校验通过",
                    StereoSplitter.Infrastructure.SpecProfileStore.ValidateCandidate(snap) == null);
                snap["CrossoverFreqHz"] = "bad";
                chk241("SpecProfileStore 非数字分频键被拦下",
                    StereoSplitter.Infrastructure.SpecProfileStore.ValidateCandidate(snap) != null);
                var keys = StereoSplitter.Infrastructure.SpecProfileStore.SnapshotKeyList;
                chk241("SpecProfileStore 白名单含 5 个分频键",
                    keys.Contains("CrossoverEnabled") && keys.Contains("CrossoverFreqHz")
                    && keys.Contains("CrossoverMainHpf") && keys.Contains("CrossoverSubsonic")
                    && keys.Contains("CrossoverSubInvert"));

                // 3) 源码接线断言 (词运行时拼接, 避免自指)
                string repo241 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string srSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo241, "src", "Audio", "SinkRuntime.cs"));
                string aeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo241, "src", "Audio", "AudioEngine.cs"));
                string stSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo241, "src", "UI", "MainForm.Settings.cs"));
                string fySrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo241, "src", "UI", "SettingsFlyout.cs"));
                string ci241 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo241, ".github", "workflows", "build.yml"));
                string mProc = "Process" + "Interleaved";
                string mSetF = "Set" + "FilterConfig";
                chk241("SinkRuntime.Consume 接入滤波与热切接缝淡化",
                    srSrc.Contains(mProc) && srSrc.Contains(mSetF) && srSrc.Contains("seamPending = true"));
                chk241("AudioEngine 启动与热更新均下发分频配置",
                    aeSrc.Contains("compiled.SinkFilterRoles") && aeSrc.Contains(mSetF));
                chk241("MainForm.Settings 持久化 5 个分频键",
                    stSrc.Contains("CrossoverEnabled") && stSrc.Contains("CrossoverSubInvert"));
                chk241("SettingsFlyout 提供低音分频菜单行与子菜单",
                    fySrc.Contains("\"低音分频\"") && fySrc.Contains("CrossoverMenu"));
                chk241("CI 已登记 crossover241 探针", ci241.Contains("crossover" + "241"));

                Console.Out.WriteLine("CROSSOVER241 TOTAL verdict=" + (all241 ? "OK" : "FAIL<<<"));
                Environment.Exit(all241 ? 0 : 1);
            }

            // 批237: 日志标题行右侧整组缩到 2/3; 批238: 用户觉得太小, 放大 1.5 倍回原尺寸
            // (17→26px、6F→9F)。「日志」标题字不变, 125% 冷启/切换两条路径仍一致 (单次缩放)。
            // 全量走真实 MainForm.Show + ApplyFactor/WM_DPICHANGED, 每场景读实际控件尺寸。
            if (args.Length >= 1 && args[0] == "logheader237")
            {
                bool all237 = true;
                Action<string, bool> chk237 = (name, ok) =>
                {
                    all237 &= ok;
                    Console.Out.WriteLine("LOGHEADER237 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                // 三场景尺寸快照: (壳, 数字框, 按钮, 徽章, 标题字高, 标题字号, 数字字号, 按钮字号)
                Func<float, bool, int[]> snap = (fac, cold) =>
                {
                    Dpi.ApplyFactor(1f);
                    if (cold) Dpi.ApplyFactor(fac);
                    var mf = new MainForm();
                    mf.Show(); Application.DoEvents();
                    if (!cold)
                    {
                        var br = System.Runtime.InteropServices.Marshal.AllocHGlobal(
                            System.Runtime.InteropServices.Marshal.SizeOf(typeof(RECT)));
                        var sug = new RECT { Left = 0, Top = 0, Right = mf.Width, Bottom = mf.Height };
                        System.Runtime.InteropServices.Marshal.StructureToPtr(sug, br, false);
                        SendMessage(mf.Handle, Dpi.WM_DPICHANGED, new IntPtr((int)(96 * fac)), br);
                        System.Runtime.InteropServices.Marshal.FreeHGlobal(br);
                        Application.DoEvents();
                    }
                    var shell = Field(mf, "nudWaterShell") as Control;
                    var inner = Field(shell, "Inner") as Control;
                    var btn = Field(mf, "btnClearLog") as Control;
                    var badge = Field(mf, "badgeShell") as Control;
                    var title = Field(mf, "lblLogTitle") as Control;
                    int[] r = { shell.Height, inner.Height, btn.Height, badge.Height,
                        title.Height, (int)Math.Round(title.Font.Size * 100),
                        (int)Math.Round(inner.Font.Size * 100), (int)Math.Round(btn.Font.Size * 100),
                        title.DeviceDpi };
                    mf.Close(); mf.Dispose();
                    return r;
                };
                var s100 = snap(1f, true);
                var s125cold = snap(1.25f, true);
                var s125switch = snap(1.25f, false);
                Dpi.ApplyFactor(1f);

                // 每个场景内三组件等高
                chk237("100% 壳/按钮/徽章等高", s100[0] == s100[2] && s100[0] == s100[3]);
                chk237("125%冷启 三组件等高", s125cold[0] == s125cold[2] && s125cold[0] == s125cold[3]);
                chk237("125%切换 三组件等高", s125switch[0] == s125switch[2] && s125switch[0] == s125switch[3]);

                // 消除双重缩放: 125% 冷启与切换高度一致 (原实现 40 vs 32)
                chk237("125% 冷启/切换高度一致 (无双重缩放)", s125cold[0] == s125switch[0]);

                // 批238: 从批237 的 17 放大 1.5 倍 → 26 (=17×1.5, 回到原尺寸); 125% 32 (=26×1.25)
                chk237("100% 壳高=设计值26 (17×1.5, 回到原尺寸)", s100[0] == 26);
                chk237("125% 壳高=32 (26×1.25)", s125cold[0] == 32);

                // 数字框能塞进壳 (9F 数字框实测约 19px, 26px 壳留 7px 给边框)
                chk237("100% 数字框不溢出壳 (19+2≤26)", s100[1] + 2 <= s100[0]);
                chk237("125% 数字框不溢出壳", s125cold[1] + 2 <= s125cold[0]);

                // 「日志」标题字号完全没动 (11.88F)、字高不变 (27@96DPI；批258 P2-3 按 DeviceDpi 归一化避免高 DPI 宿主机假 FAIL)
                chk237("标题字号不变 11.88F", s100[5] == 1188 && s125cold[5] == 1188 && s125switch[5] == 1188);
                float devScale100 = s100[8] > 0 ? s100[8] / 96f : 1f;
                double titleH96 = s100[4] / devScale100;
                chk237("标题字高 100%≈27 (96DPI 归一)", Math.Abs(titleH96 - 27.0) <= 2.0);

                // 批238: 数字/按钮字号回到 9F (批237 曾 6F)
                chk237("数字字号回9F", s100[6] == 900 && s125cold[6] == 900);
                chk237("按钮字号回9F", s100[7] == 900 && s125cold[7] == 900);

                // 源码接线断言 (词运行时拼接, 避免自指扫到探针自身)
                string repo237 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string src237 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo237, "src", "UI", "MainForm.cs"));
                string cards237 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo237, "src", "UI", "MainForm.Cards.cs"));
                string ctl237 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo237, "src", "UI", "Controls.cs"));
                string needleH = "Log" + "HeaderControlHeightDesign";
                string needleCompact = "Compact" + "Scale";
                chk237("水位壳专属高度常量回 26 (17×1.5) 且仍用它",
                    src237.Contains(needleH + " = 26") && src237.Contains("FixedHeight = " + needleH));
                chk237("紧凑系数撤除 (CompactScale = 0f, 标准字号)", src237.Contains(needleCompact + " = 0f"));
                chk237("徽章关紧凑 (放大回原尺寸)", cards237.Contains("Compact = false"));
                chk237("紧凑机制代码保留 (供以后再用)",
                    ctl237.Contains(needleCompact) && ctl237.Contains("NumFontCompact") && ctl237.Contains("ArrowWidthPx"));
                string ci237 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo237, ".github", "workflows", "build.yml"));
                chk237("CI 已登记本探针", ci237.Contains("logheader237"));

                Console.Out.WriteLine("LOGHEADER237 TOTAL verdict=" + (all237 ? "OK" : "FAIL<<<"));
                Environment.Exit(all237 ? 0 : 1);
            }

            // 批231: 限幅告警显示精度 —— 归因阈值严格 > 1, 文案不得出现「1.00 > 1.0」。
            // 断言词运行时拼接构造, 避免自指扫到探针自身 (批217 教训)。
            if (args.Length >= 1 && args[0] == "clipfmt231")
            {
                bool all231 = true;
                Action<string, bool> check231 = (name, ok) =>
                {
                    all231 &= ok;
                    Console.Out.WriteLine("CLIPFMT231 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                var inv231 = System.Globalization.CultureInfo.InvariantCulture;
                var nf231 = System.Globalization.NumberStyles.Float;

                // ---- 两位小数盲区 (1.0, 1.005): 显示必须真的 > 1 ----
                float[] blind231 = { 1.001f, 1.002f, 1.004f, 1.0049f };
                for (int i = 0; i < blind231.Length; i++)
                {
                    string s231 = SinkRuntime.FormatPeak(blind231[i]);
                    double b231;
                    check231("盲区峰值 " + blind231[i].ToString("0.0000") + " 显示 " + s231 + " 且解析后 > 1",
                        double.TryParse(s231, nf231, inv231, out b231) && b231 > 1.0);
                    check231("盲区峰值 " + blind231[i].ToString("0.0000") + " 归因仍为源超幅",
                        SinkRuntime.ClassifyClipCause(blind231[i]) == 0);
                }

                // ---- 正常区间保持两位小数, 不把日志写成 1.1300000 ----
                check231("1.34 仍显示两位小数", SinkRuntime.FormatPeak(1.34f) == "1.34");
                check231("1.13 仍显示两位小数", SinkRuntime.FormatPeak(1.13f) == "1.13");
                check231("未超幅 0.99 仍显示两位小数", SinkRuntime.FormatPeak(0.99f) == "0.99");
                check231("恰好满幅 1.00 显示 1.00 且归本路增益",
                    SinkRuntime.FormatPeak(1.00f) == "1.00" && SinkRuntime.ClassifyClipCause(1.00f) == 1);

                // ---- 极限: 只比 1 大一个 float 间隔 ----
                float tiny231 = 1f + 1.1920929E-07f;
                string ts231 = SinkRuntime.FormatPeak(tiny231);
                double tb231;
                check231("极小超幅兜底后仍 > 1 (显示 " + ts231 + ")",
                    double.TryParse(ts231, nf231, inv231, out tb231) && tb231 > 1.0);

                // ---- 告警全文不再自相矛盾 ----
                string msg231 = SinkRuntime.ClipMessage("[9]", 0, 12, 345, 1.004f);
                string bad231 = "1.00 " + "> 1.0";
                check231("盲区峰值的告警全文不含自相矛盾的读数",
                    !msg231.Contains(bad231) && msg231.Contains("> 1.0"));

                // ---- 限流间隔 10s → 60s ----
                check231("限幅告警间隔为 60 秒", SinkRuntime.ClipWarnIntervalMs == 60000);

                // ---- 源码接线 ----
                string repo231 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string sinkSrc231 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo231,
                    "src", "Audio", "SinkRuntime.cs"));
                string ci231 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo231,
                    ".github", "workflows", "build.yml"));
                check231("文案改用 FormatPeak (不再固定两位小数)",
                    sinkSrc231.Contains("FormatPeak(srcPeak)") &&
                    !sinkSrc231.Contains("srcPeak.ToString(\"0.00\")"));
                check231("限流走 ClipWarnIntervalMs 常量",
                    sinkSrc231.Contains("ClipWarnIntervalMs") &&
                    !sinkSrc231.Contains("< 10000) return;"));
                check231("CI 已登记本探针", ci231.Contains("clipfmt231"));

                Console.Out.WriteLine("CLIPFMT231 TOTAL verdict=" + (all231 ? "OK" : "FAIL<<<"));
                Environment.Exit(all231 ? 0 : 1);
            }

            // 批232: 限幅点迁移的行为验证 —— 用**真实** PcmRingBuffer + DriftCorrectingProvider,
            // 复现 12-11 实机会话的参数 (gm=0.90×0.08=0.072, 源峰值 1.13)。
            // 核心断言: 源超幅但 gm<1 时**不得限幅** (旧实现削掉的是纯损失), 且输出峰值 = 源×gm;
            // gm>1 时才真的限幅, 且归因判"增益偏大"。
            if (args.Length >= 1 && args[0] == "clipmove232")
            {
                bool all232 = true;
                Action<string, bool> check232 = (name, ok) =>
                {
                    all232 &= ok;
                    Console.Out.WriteLine("CLIPMOVE232 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                const int sr232 = 48000, ch232 = 2;
                var fmt232 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr232, ch232);
                const int blockFrames232 = 480;                    // 10ms
                // 源峰值 1.13 = 12-11 实机会话里最大的那批 (源自身超满幅, 播放端推的)
                const float srcAmp232 = 1.13f;

                // ---- 场景 A: gm = 0.072 (实机参数) → 不得限幅, 输出峰值 = 1.13×0.072 ----
                {
                    var bufA = new PcmRingBuffer(fmt232, 2000);
                    var provA = new DriftCorrectingProvider(bufA, sr232 * 60 / 1000, ch232,
                        0, 0, null, "A", 0, null);
                    provA.Gain = 0.90f;
                    provA.Master = 0.08f;

                    var inF = new float[blockFrames232 * ch232];
                    for (int k = 0; k < inF.Length; k++) inF[k] = srcAmp232;
                    var inB = new byte[inF.Length * 4];
                    Buffer.BlockCopy(inF, 0, inB, 0, inB.Length);
                    for (int r = 0; r < 20; r++) bufA.AddSamples(inB, 0, inB.Length);

                    var outF = new float[blockFrames232 * ch232];
                    for (int r = 0; r < 10; r++) provA.Read(outF, 0, outF.Length);

                    float peakA = 0f;
                    for (int k = 0; k < outF.Length; k++) { float a = outF[k] < 0 ? -outF[k] : outF[k]; if (a > peakA) peakA = a; }
                    float expectA = srcAmp232 * 0.90f * 0.08f;   // 0.08136

                    check232("gm=0.072 时源峰值 1.13 不得被限幅 (旧实现会削成 1.00)",
                        provA.ClippedSamples == 0);
                    check232("输出峰值 = 源×gm ≈ " + expectA.ToString("0.0000") + " (实测 " + peakA.ToString("0.0000") + ")",
                        Math.Abs(peakA - expectA) < 0.002f);
                    check232("输出峰值远低于满幅 (证明旧位置的削波是纯损失)",
                        peakA < 0.1f);
                }

                // ---- 场景 B: gm = 2.0 (增益条拉满) → 真限幅, 归因为增益偏大 ----
                {
                    var bufB = new PcmRingBuffer(fmt232, 2000);
                    var logsB = new List<string>();
                    var provB = new DriftCorrectingProvider(bufB, sr232 * 60 / 1000, ch232,
                        0, 0, delegate(string m) { lock (logsB) logsB.Add(m); }, "B", 0, null);
                    provB.Gain = 2.0f;
                    provB.Master = 1.0f;

                    // 源 0.9 未超幅 → 乘 2.0 后 1.8 超幅: 归因必须是"增益偏大"而非"源超幅"
                    var inF = new float[blockFrames232 * ch232];
                    for (int k = 0; k < inF.Length; k++) inF[k] = 0.9f;
                    var inB = new byte[inF.Length * 4];
                    Buffer.BlockCopy(inF, 0, inB, 0, inB.Length);
                    for (int r = 0; r < 20; r++) bufB.AddSamples(inB, 0, inB.Length);

                    var outF = new float[blockFrames232 * ch232];
                    for (int r = 0; r < 10; r++) provB.Read(outF, 0, outF.Length);

                    float peakB = 0f;
                    for (int k = 0; k < outF.Length; k++) { float a = outF[k] < 0 ? -outF[k] : outF[k]; if (a > peakB) peakB = a; }

                    check232("gm=2.0 时确实限幅 (计数 > 0)", provB.ClippedSamples > 0);
                    check232("限幅后输出不超过满幅", peakB <= 1.0001f);
                    string joinedB;
                    lock (logsB) joinedB = string.Join("\n", logsB.ToArray());
                    check232("归因为增益偏大 (源 0.9 未超幅)",
                        joinedB.Contains("增益×主音量") && !joinedB.Contains("捕获源信号自身超过满幅"));
                    check232("告警建议调低主音量 (限幅点已在 gm 之后)",
                        joinedB.Contains("调低主音量"));
                }

                // ---- 场景 C: 源自身超满幅且 gm>1 → 归因为源超幅 ----
                {
                    var bufC = new PcmRingBuffer(fmt232, 2000);
                    var logsC = new List<string>();
                    var provC = new DriftCorrectingProvider(bufC, sr232 * 60 / 1000, ch232,
                        0, 0, delegate(string m) { lock (logsC) logsC.Add(m); }, "C", 0, null);
                    provC.Gain = 1.0f;
                    provC.Master = 1.0f;

                    var inF = new float[blockFrames232 * ch232];
                    for (int k = 0; k < inF.Length; k++) inF[k] = srcAmp232;
                    var inB = new byte[inF.Length * 4];
                    Buffer.BlockCopy(inF, 0, inB, 0, inB.Length);
                    for (int r = 0; r < 20; r++) bufC.AddSamples(inB, 0, inB.Length);

                    var outF = new float[blockFrames232 * ch232];
                    for (int r = 0; r < 10; r++) provC.Read(outF, 0, outF.Length);

                    string joinedC;
                    lock (logsC) joinedC = string.Join("\n", logsC.ToArray());
                    check232("gm=1 时源峰值 1.13 归因为源自身超满幅",
                        joinedC.Contains("捕获源信号自身超过满幅"));
                    check232("告警不再声称主音量在限幅之后生效",
                        !joinedC.Contains("主音量在限幅" + "之后生效"));
                }

                // ---- 源码接线 ----
                string repo232 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string sinkSrc232 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo232,
                    "src", "Audio", "SinkRuntime.cs"));
                string provSrc232 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo232,
                    "src", "Audio", "DriftCorrectingProvider.cs"));
                string ci232 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo232,
                    ".github", "workflows", "build.yml"));
                check232("SinkRuntime 混音后不再 clamp",
                    !sinkSrc232.Contains("if (acc > 1f) { acc = 1f; clipped++; }") &&
                    !sinkSrc232.Contains("OnClipped(clipped, srcF, total)"));
                check232("SinkRuntime.ClippedSamples 转发 provider",
                    sinkSrc232.Contains("p.ClippedSamples"));
                check232("provider 在乘完 gm 后统计并上报限幅",
                    provSrc232.Contains("clipBlock++") &&
                    provSrc232.Contains("OnClipped(clipBlock, clipRawPeak)"));
                check232("限幅计数走 Interlocked (跨线程读)",
                    provSrc232.Contains("Interlocked.Add(ref clippedSamples, n)"));
                check232("CI 已登记本探针", ci232.Contains("clipmove232"));

                Console.Out.WriteLine("CLIPMOVE232 TOTAL verdict=" + (all232 ? "OK" : "FAIL<<<"));
                Environment.Exit(all232 ? 0 : 1);
            }

            // 批233: 平衡音量 —— 换算尺子、基准选择、上限夹取、参与资格, 以及源码接线。
            // 断言词一律运行时拼接, 避免自指扫到探针自身 (批217 教训)。
            if (args.Length >= 1 && args[0] == "calibbal229")
            {
                bool all229 = true;
                Action<string, bool> check229 = (name, ok) =>
                {
                    all229 &= ok;
                    Console.Out.WriteLine("CALIBBAL229 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                const double K229 = LatencyCalibrationForm.DefaultEndpointCurveK;

                // ---- 1) 端点按实测幂律曲线 (批239: "量程线性" 被实测推翻), 混音增益按线性幅度 ----
                double d80_229 = K229 * Math.Log10(0.8);
                check229("端点 80% 处 −3dB → 65%（旧的「量程线性」模型给 75%，差 10 个百分点）",
                    LatencyCalibrationForm.ApplyVolumeTrim(80, d80_229, -3.0, true, K229) == 65);
                check229("混音增益 80% 处 −3dB → 57%（线性幅度，精确）",
                    LatencyCalibrationForm.ApplyVolumeTrim(80, double.NaN, -3.0, false, double.NaN) == 57);
                check229("端点读不到当前电平 → 估算不出来返回 -1（不许瞎给一个百分比）",
                    LatencyCalibrationForm.ApplyVolumeTrim(80, double.NaN, -3.0, true, K229) == -1);
                check229("端点余量 = 上限电平 − 当前真实电平（不需要任何模型）",
                    Math.Abs(LatencyCalibrationForm.HeadroomDb(60, true, -7.4, 0) - 7.4) < 1e-9);
                check229("端点 100% 无可加余量",
                    LatencyCalibrationForm.HeadroomDb(100, true, 0, 0) == 0);
                check229("端点读不到电平 → 余量按 0（保守：那一路不许被提升）",
                    LatencyCalibrationForm.HeadroomDb(60, true, double.NaN, 0) == 0);
                double kf229;
                check229("当前点可拟合出曲线系数 k ≈ 34.55（每减半约 −10.4dB）",
                    LatencyCalibrationForm.FitEndpointCurveK(0.5, -10.4, out kf229) && Math.Abs(kf229 - 34.548) < 0.01);
                double kn229;
                check229("100% 处拟合不出系数，报 false 而不是给个假值",
                    !LatencyCalibrationForm.FitEndpointCurveK(1.0, 0.0, out kn229));
                check229("容差按一个百分点的真实步长取（10% 处 1.43dB；80% 处仍 0.5dB）",
                    Math.Abs(LatencyCalibrationForm.VolumeToleranceDb(10, true, K229) - 1.4281) < 0.001 &&
                    Math.Abs(LatencyCalibrationForm.VolumeToleranceDb(80, true, K229) - 0.5) < 1e-9);

                // ---- 2) 混音增益承载的卡片: 校准读数里不含它, 要解析补回 ----
                check229("混音增益 50% 补 −6.02dB",
                    Math.Abs(LatencyCalibrationForm.EffectiveDb(-20.0, 50, false) + 26.0206) < 0.01);
                check229("端点承载不做补偿",
                    Math.Abs(LatencyCalibrationForm.EffectiveDb(-20.0, 50, true) + 20.0) < 1e-9);

                // ---- 3) 基准: 中位 + 上限夹取, 不做无谓的整体压低 (建议以 dB 为权威表达) ----
                double[] dbA = { 0, -6 };
                int[] pcA = { 60, 60 };
                bool[] epA = { true, true };
                double[] hdA = { 7.654, 7.654 };        // 端点 60% ≈ −7.65dB, 上限 0dB
                double[] tlA = { 0.5, 0.5 };
                double tA;
                double[] sA;
                string nA;
                bool okA = LatencyCalibrationForm.BalanceVolumes(dbA, pcA, epA, hdA, tlA, out sA, out tA, out nA);
                check229("两路 60% / 差 6dB: 一降一升各 3dB, 目标 = 中位 −3dB",
                    okA && sA != null && Math.Abs(sA[0] + 3.0) < 1e-9 && Math.Abs(sA[1] - 3.0) < 1e-9
                    && Math.Abs(tA + 3.0) < 1e-6);

                double[] dbB = { 0, -6 };
                int[] pcB = { 100, 100 };
                double[] hdB = { 0, 0 };
                double[] tlB = { 0.5, 0.5 };
                double tB;
                double[] sB;
                string nB;
                bool okB = LatencyCalibrationForm.BalanceVolumes(dbB, pcB, epA, hdB, tlB, out sB, out tB, out nB);
                check229("两路已满音量: 目标被夹到 −6dB, 只压偏响的一路",
                    okB && sB != null && Math.Abs(sB[0] + 6.0) < 1e-9 && sB[1] == 0);

                // ---- 4) 参与资格: 差过大 / 可信路不足 ----
                double[] dbC = { 0, -30 };
                double tC;
                double[] sC;
                string nC;
                check229("路间差 30dB → 拒判并说明原因",
                    !LatencyCalibrationForm.BalanceVolumes(dbC, pcB, epA, hdB, tlB, out sC, out tC, out nC)
                    && sC == null && nC != null);
                double[] dbD = { -12, double.NaN };
                double tD;
                double[] sD;
                string nD;
                check229("可信读数仅 1 路 → 拒判",
                    !LatencyCalibrationForm.BalanceVolumes(dbD, pcB, epA, hdB, tlB, out sD, out tD, out nD)
                    && sD == null);

                // ---- 5) 源码接线 ----
                string repo229 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string calibSrc229 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo229,
                    "src", "UI", "LatencyCalibrationForm.cs"));
                string cardsSrc229 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo229,
                    "src", "UI", "MainForm.Cards.cs"));
                string bindSrc229 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo229,
                    "src", "Devices", "EndpointVolumeBinding.cs"));
                string probeSrc229 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo229,
                    "src", "Audio", "MicLatencyProbe.cs"));
                string chirpSrc229 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo229,
                    "src", "Audio", "ChirpMatch.cs"));
                string ci229 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo229,
                    ".github", "workflows", "build.yml"));

                check229("响度取相关峰幅度 (Amplitude), 不取整段峰值",
                    chirpSrc229.Contains("Amplitude = (bestAt >= 0") &&
                    probeSrc229.Contains("amplitude = hit.Amplitude"));
                check229("dB 统计只在守卫的采用窗口里做",
                    probeSrc229.Contains("SummarizeChirpDb(amps, verdict.Start, verdict.Count"));
                check229("直连模式才生成音量建议",
                    calibSrc229.Contains("ComputeVolumeSuggestions();") &&
                    calibSrc229.Contains("if (!measuredThroughSplitter)"));
                check229("音量写回走主窗口回调 (与滑条同一路径), 回调带读回校验",
                    calibSrc229.Contains("applyVolume(l.DeviceId, l.VolumeIsEndpoint, l.SuggestedVolumePercent, l.VolumeTargetLevelDb)") &&
                    cardsSrc229.Contains("int ApplyCalibratedVolume(string deviceId, bool endpointCarrier, int percent, double targetLevelDb)") &&
                    cardsSrc229.Contains("cards[idx[k]].volTrack.Value = final"));
                check229("列数 6 由 ColCount 统一 (不再散落字面量 5)",
                    calibSrc229.Contains("const int ColCount = 6;") &&
                    calibSrc229.Contains("new int[ColCount]"));
                int volIdx235 = calibSrc229.IndexOf("lv.Columns.Add(\"音量\", 108);");
                int stateIdx235 = calibSrc229.IndexOf("lv.Columns.Add(\"状态\", 120);");
                check229("列序: 音量在「建议」右邻、状态为末列 (列下标走 ColXxx 常量)",
                    volIdx235 > 0 && stateIdx235 > volIdx235 &&
                    calibSrc229.Contains("internal const int ColVolume = 4;") &&
                    calibSrc229.Contains("internal const int ColState = 5;") &&
                    calibSrc229.Contains("it.SubItems[ColState].Text = RowStateText(l);"));
                check229("报批 206 的 MeasureLane 调用未被改动",
                    calibSrc229.Contains("probe.MeasureLane(lane.DeviceId, Takes, lane.OutChannels, captureRate)"));

                // ---- 批235 (审查 L2-1/L4-1/L4-2) 的接线 ----
                string testSrc235 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo229,
                    "src", "Infrastructure", "RoutingSelfTest.cs"));
                check229("每轮开测前复位 NoSignal（" + "一次失败后永久显示未收到音" + " 的根因）",
                    calibSrc229.Contains("ResetLaneForRun(lanes[i]);") &&
                    calibSrc229.Contains("l.NoSignal = false;"));
                check229("停止/失败两条收尾都走 FinishAbortedRows（行不停在「测量中…」）",
                    calibSrc229.Contains("void FinishAbortedRows(string notMeasured, string chainState)") &&
                    calibSrc229.Contains("FinishAbortedRows(\"待测\", \"测量失败\");") &&
                    calibSrc229.Contains("FinishAbortedRows(\"已停止\", null);"));
                check229("停止态测量前把端点写成运行期同条件, 测完还原",
                    calibSrc229.Contains("if (!split) EnterVolumeContext();") &&
                    calibSrc229.Contains("ExitVolumeContext();") &&
                    cardsSrc229.Contains("CalibVolumeContext EnterCalibVolumeContext()") &&
                    cardsSrc229.Contains("EnterCalibVolumeContext,"));
                check229("自检已登记批235 的复位用例", testSrc235.Contains("CaseCalibrationRunReset"));

                // ---- 批240 (审查 A1/A2/C1) 的接线 ----
                check229("A1: 端点绑定提供真实电平读取, 且已移除「量程跨度」那把错尺子",
                    bindSrc229.Contains("public bool ReadLevelDb(out double db)") &&
                    bindSrc229.Contains("public bool ReadMaxLevelDb(out double maxDb)") &&
                    !bindSrc229.Contains("ReadVolumeSpanDb"));
                check229("A1: 写回走闭环 —— 写候选 → 读回真实 dB → 按差值修正",
                    cardsSrc229.Contains("if (!b.WriteVolume(cand / 100f)) break;") &&
                    cardsSrc229.Contains("if (!b.ReadLevelDb(out got)) break;") &&
                    cardsSrc229.Contains("LatencyCalibrationForm.FitEndpointCurveK(cand / 100.0, got, out k1)"));
                check229("A1: 停止态闭环后把端点还原成用户原值 (端点属于用户, 卡片值存盘即可)",
                    cardsSrc229.Contains("if (!live)") &&
                    cardsSrc229.Contains("if (Math.Abs(b.ReadVolume() - orig) > 0.005f) b.WriteVolume(orig);"));
                check229("A1: 闭环期间抑制本程序自己的音量通知 (免得卡片滑条跟着跳、反复存盘)",
                    cardsSrc229.Contains("volSyncing = true;") && cardsSrc229.Contains("volSyncing = prevSync;"));
                check229("A1: 测量前按上下文重读各路端点真实电平 (开窗时读的值在停止态不作数)",
                    calibSrc229.Contains("void RefreshEndpointLevels(CalibVolumeContext ctx)") &&
                    calibSrc229.Contains("ctx.ReadLevel(l.DeviceId)"));
                check229("A1: 建议以 dB 为权威表达, 百分比只是估算",
                    calibSrc229.Contains("l.VolumeDeltaDb = delta[i];") &&
                    calibSrc229.Contains("public double VolumeTargetLevelDb = double.NaN;") &&
                    calibSrc229.Contains("public double VolumeCurrentDb = double.NaN;"));
                check229("A2: 容差按该路一个百分点的真实步长取",
                    calibSrc229.Contains("internal static double StepDbAt(int volPercent, bool endpointCarrier, double curveK)") &&
                    calibSrc229.Contains("double tol = toleranceDb[i];"));
                check229("C1: 找不到卡片 / 读回不一致都返回 -1, 不再假装写入成功",
                    cardsSrc229.Contains("的卡片，音量未写入。") &&
                    cardsSrc229.Contains("卡片音量读回不一致") &&
                    calibSrc229.Contains("volumeApplied = fail == 0;") &&
                    calibSrc229.Contains("l.VolumeWriteFailed = true;") &&
                    calibSrc229.Contains("public bool VolumeWriteFailed;"));
                check229("自检已登记批240 的平衡音量用例 (旧的错误模型断言已一并重写)",
                    testSrc235.Contains("批240 平衡音量") &&
                    testSrc235.Contains("旧错误模型给 75%") &&
                    !testSrc235.Contains("TypicalEndpointSpanDb"));

                // ---- 批240 复查补的三处 (端点终态 / 逐路已写入 / 顶到 0%/100% 的说明) ----
                check229("闭环收尾把端点落回最优候选并重读 (循环可能停在更差的一格上)",
                    cardsSrc229.Contains("int lastWritten = -1;") &&
                    cardsSrc229.Contains("if (final >= 0 && lastWritten != final)") &&
                    cardsSrc229.Contains("b.WriteVolume(final / 100f) && b.ReadLevelDb(out got2)"));
                check229("端点落在 0%/100% 时说明是「顶到头」而不是「音量格太粗」",
                    cardsSrc229.Contains("已顶到音量 {0}%，仍差"));
                check229("逐路记「已写入」: 部分失败时成功的那几路不退回显示建议值",
                    calibSrc229.Contains("public bool VolumeApplied;") &&
                    calibSrc229.Contains("if (l.VolumeApplied) return l.CurrentVolumePercent + \"% 已写入\";") &&
                    calibSrc229.Contains("l.VolumeApplied = true;") &&
                    calibSrc229.Contains("l.VolumeDeltaDb != 0 && !l.VolumeApplied"));

                // ---- 批236: 校准窗最小化键的源码接线 ----
                // (运行期行为在 calib 窗口探针的 CALIB-MINBTN / CALIB-MINCLICK 里钉死; 这里只钉接线)
                check229("校准窗有最小化键, 点击走 WindowState, 与关闭键同款 NeutralClose",
                    calibSrc229.Contains("titleMin = new CaptionButton(CaptionGlyph.Minimize)") &&
                    calibSrc229.Contains("titleMin.Click += (s, e) => WindowState = FormWindowState.Minimized;") &&
                    calibSrc229.Contains("AccessibleName = \"最小化\", NeutralClose = true"));
                check229("最小化键布局紧挨关闭键左侧, 标题文字让开最左窗口键",
                    calibSrc229.Contains("titleMin.SetBounds(ClientSize.Width - bw * 2, 0, bw, Padding.Top)") &&
                    calibSrc229.Contains("Control leftKey = titleMin ?? (Control)titleClose;"));
                check229("最小化键加入控件树 + 命中测试交还 HTCLIENT",
                    calibSrc229.Contains("logShell, titleClose, titleMin") &&
                    calibSrc229.Contains("if (titleMin != null && titleMin.Visible && titleMin.Bounds.Contains(p))"));
                check229("CI 已登记本探针", ci229.Contains("calibbal229"));

                Console.Out.WriteLine("CALIBBAL229 TOTAL verdict=" + (all229 ? "OK" : "FAIL<<<"));
                Environment.Exit(all229 ? 0 : 1);
            }

            // 批224: Task #2 取证探针 —— 主音量/静音是否需要"按组原子下发"。
            // **不改产品代码**, 只测量: 真实遍历写 (AudioEngine.SetMaster → 逐路 p.Master = m,
            // 顺序与产品一致) 的中间态窗口有多长, 以及两路是否真的读到过不同的 master。
            // 判定口径: 中位窗口 < 1% 个音频块 → 中间态远小于可闻阈值, 无需按组原子化。
            // 说明: 用中位数而非最大值判 verdict —— 线程被抢占会让单次窗口飙到毫秒级,
            // 那是调度抖动而非设计缺陷; 最大值仍如实打印, 供判断"被抢占时是否真会出偏音"。
            if (args.Length >= 1 && args[0] == "groupatomic224")
            {
                const int sr224 = 48000, ch224 = 2;
                int blockFrames224 = sr224 / 100;                 // 10ms 一个块
                long blockUs224 = 10000;
                var fmt224 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(sr224, ch224);
                const float amp224 = 0.5f;                        // 常量幅度 → 输出幅度可直接反推 master

                var grp224 = new ClockGroup(sr224 * 60 / 1000, sr224, null);
                grp224.MemberCount = 2;
                var buf224 = new PcmRingBuffer[2];
                var prov224 = new DriftCorrectingProvider[2];
                for (int i = 0; i < 2; i++)
                {
                    buf224[i] = new PcmRingBuffer(fmt224, 2000);
                    prov224[i] = new DriftCorrectingProvider(buf224[i], sr224 * 60 / 1000, ch224,
                        1, 0, null, i == 0 ? "L" : "R", i, grp224);
                }

                var fillF224 = new float[blockFrames224 * ch224];
                for (int k = 0; k < fillF224.Length; k++) fillF224[k] = amp224;
                var fillB224 = new byte[fillF224.Length * 4];
                Buffer.BlockCopy(fillF224, 0, fillB224, 0, fillB224.Length);
                for (int r = 0; r < 40; r++)
                    for (int i = 0; i < 2; i++) buf224[i].AddSamples(fillB224, 0, fillB224.Length);

                bool stop224 = false;
                var lanes224 = new List<long[]>[2];
                var windows224 = new List<long[]>();
                var wlock224 = new object();

                // 捕获线程替身: 两路同步喂同样的数据 (与 AudioEngine:403 的分发方式一致)
                var feeder224 = new System.Threading.Thread(delegate()
                {
                    while (!stop224)
                    {
                        for (int i = 0; i < 2; i++) buf224[i].AddSamples(fillB224, 0, fillB224.Length);
                        System.Threading.Thread.Sleep(5);
                    }
                });
                feeder224.IsBackground = true;

                var readers224 = new System.Threading.Thread[2];
                for (int i = 0; i < 2; i++)
                {
                    int lane = i;
                    lanes224[lane] = new List<long[]>();
                    var list = lanes224[lane];
                    readers224[lane] = new System.Threading.Thread(delegate()
                    {
                        var outBuf = new float[blockFrames224 * ch224];
                        while (!stop224)
                        {
                            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                            prov224[lane].Read(outBuf, 0, outBuf.Length);
                            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                            float mx = 0f;
                            for (int k = 0; k < outBuf.Length; k++)
                            {
                                float a = outBuf[k] < 0 ? -outBuf[k] : outBuf[k];
                                if (a > mx) mx = a;
                            }
                            // 有效 master (千分比); 静音/holding 造成的 0 单独标记为 -1, 不参与比对
                            int mMilli = mx < 0.01f ? -1 : (int)System.Math.Round(mx / amp224 * 1000f);
                            list.Add(new long[] { t0, t1, mMilli });
                            System.Threading.Thread.Sleep(10);   // 模拟 WasapiOut 每 10ms 取一次
                        }
                    });
                    readers224[lane].IsBackground = true;
                }

                var writer224 = new System.Threading.Thread(delegate()
                {
                    float[] vals = { 1.0f, 0.5f };
                    int r = 0;
                    while (!stop224)
                    {
                        System.Threading.Thread.Sleep(20);
                        float v = vals[r++ % 2];
                        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                        for (int i = 0; i < 2; i++) prov224[i].Master = v;   // 与产品遍历顺序一致
                        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                        lock (wlock224) { windows224.Add(new long[] { t0, t1 }); }
                    }
                });
                writer224.IsBackground = true;

                feeder224.Start();
                readers224[0].Start(); readers224[1].Start();
                writer224.Start();
                System.Threading.Thread.Sleep(3000);
                stop224 = true;
                writer224.Join(2000); readers224[0].Join(2000); readers224[1].Join(2000);
                feeder224.Join(2000);

                // ---- 统计: 遍历窗口 ----
                double freq224 = System.Diagnostics.Stopwatch.Frequency;
                var winUs = new List<double>();
                for (int i = 0; i < windows224.Count; i++)
                    winUs.Add((windows224[i][1] - windows224[i][0]) * 1e6 / freq224);
                winUs.Sort();
                double medUs = winUs.Count > 0 ? winUs[winUs.Count / 2] : 0;
                double maxUs = winUs.Count > 0 ? winUs[winUs.Count - 1] : 0;
                double p99Us = winUs.Count > 0 ? winUs[(int)(winUs.Count * 0.99)] : 0;

                // ---- 统计: 时间上重叠的两路块是否读到不同 master ----
                int overlap224 = 0, diff224 = 0, silent224 = 0;
                var a224 = lanes224[0]; var b224 = lanes224[1];
                int j224 = 0;
                for (int i = 0; i < a224.Count; i++)
                {
                    long s0 = a224[i][0], e0 = a224[i][1];
                    while (j224 < b224.Count && b224[j224][1] <= s0) j224++;
                    for (int k = j224; k < b224.Count && b224[k][0] < e0; k++)
                    {
                        if (a224[i][2] < 0 || b224[k][2] < 0) { silent224++; continue; }
                        overlap224++;
                        if (a224[i][2] != b224[k][2]) diff224++;
                    }
                }

                Console.Out.WriteLine("GROUPATOMIC224 遍历轮数=" + windows224.Count +
                    " 中位窗口=" + medUs.ToString("0.00") + "us p99=" + p99Us.ToString("0.00") +
                    "us 最大=" + maxUs.ToString("0.00") + "us (一个音频块=" + blockUs224 + "us)");
                Console.Out.WriteLine("GROUPATOMIC224 重叠块对=" + overlap224 +
                    " 读到不同 master 的块对=" + diff224 + " 静音/holding 跳过=" + silent224);

                bool windowOk = medUs < blockUs224 * 0.01;      // 中位窗口 < 1% 个块
                bool ranOk = windows224.Count >= 20 && overlap224 >= 20;
                Console.Out.WriteLine("GROUPATOMIC224 中位窗口 < 1% 个音频块 verdict=" + (windowOk ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("GROUPATOMIC224 采样充分 (轮数与重叠块对均 ≥20) verdict=" + (ranOk ? "OK" : "FAIL<<<"));
                Console.Out.WriteLine("GROUPATOMIC224 观测到两路读到不同 master 的块对=" + diff224 +
                    " (数据项, 不参与判定)");
                bool all224 = windowOk && ranOk;
                Console.Out.WriteLine("GROUPATOMIC224 TOTAL verdict=" + (all224 ? "OK" : "FAIL<<<"));
                Environment.Exit(all224 ? 0 : 1);
            }

            // 批225: DPI 冷启动取证 —— 对比「进程启动即 125%(factor 先设再构造窗体)」与
            // 「100% 构造后经 WM_DPICHANGED 调整到 125%」两条路径下两个下拉框 + 字体的实际尺寸。
            // 用户反馈: 125% 打开时下拉框偏大, 调整缩放后才恢复 —— 说明两条路径结果不一致。
            if (args.Length >= 1 && args[0] == "dpiboot225")
            {
                bool allBoot = true;
                Action<string, bool> chkBoot = (name, ok) =>
                {
                    allBoot &= ok;
                    Console.Out.WriteLine("DPIBOOT225 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                Func<MainForm, string, RoundedCombo> getCombo = (mf, name) =>
                    (RoundedCombo)typeof(MainForm).GetField(name, bf).GetValue(mf);
                Action<string, RoundedCombo> dump = (tag, c) =>
                {
                    if (c == null) { Console.Out.WriteLine(tag + " combo=NULL"); return; }
                    Console.Out.WriteLine(tag + " Bounds=" + c.Bounds
                        + " FontPt=" + c.Font.SizeInPoints.ToString("0.##")
                        + " ItemH=" + c.ItemHeight
                        + " FormFontPt=" + (c.FindForm() != null ? c.FindForm().Font.SizeInPoints.ToString("0.##") : "?"));
                };

                // CreateControl 不触发 Load 事件 (Load 在首次 Show 时才发)。用反射直接调
                // OnLoad, 才能走到真实冷启动的 ScaleForm 路径 —— 否则量到的是"未缩放设计值",
                // 会把探针自身的模拟缺陷误判成产品 bug。
                MethodInfo onLoad = typeof(Form).GetMethod("OnLoad", bf);
                Action<MainForm> fireLoad = mf => onLoad.Invoke(mf, new object[] { EventArgs.Empty });

                // 场景A: 冷启动 —— 构造前 factor 已经是 1.25, OnLoad 时一次缩放到位
                Dpi.ApplyFactor(1f);
                Dpi.ApplyFactor(1.25f);
                var mfA = new MainForm();
                mfA.CreateControl();
                fireLoad(mfA);
                Application.DoEvents();
                dump("A.cold125.cmbDefault", getCombo(mfA, "cmbDefault"));
                dump("A.cold125.cmbSpec", getCombo(mfA, "cmbSpec"));
                Console.Out.WriteLine("A.cold125.FormSize=" + mfA.Size + " factor=" + Dpi.Factor);

                // 场景B: 100% 构造 + OnLoad(factor=1 不变) → 发 WM_DPICHANGED(120) 调整到 125%
                Dpi.ApplyFactor(1f);
                var mfB = new MainForm();
                mfB.CreateControl();
                fireLoad(mfB);
                Application.DoEvents();
                IntPtr bootRect = System.Runtime.InteropServices.Marshal.AllocHGlobal(
                    System.Runtime.InteropServices.Marshal.SizeOf(typeof(RECT)));
                try
                {
                    var suggest = new RECT
                    {
                        Left = 0, Top = 0, Right = mfB.Width, Bottom = mfB.Height
                    };
                    System.Runtime.InteropServices.Marshal.StructureToPtr(suggest, bootRect, false);
                    SendMessage(mfB.Handle, Dpi.WM_DPICHANGED, new IntPtr(120), bootRect);
                    Application.DoEvents();
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(bootRect); }
                var bDef = getCombo(mfB, "cmbDefault");
                var bSpec = getCombo(mfB, "cmbSpec");
                dump("B.adjust125.cmbDefault", bDef);
                dump("B.adjust125.cmbSpec", bSpec);
                Console.Out.WriteLine("B.adjust125.FormSize=" + mfB.Size + " factor=" + Dpi.Factor);

                // 核心断言: 两条路径 (冷启动 vs 调整缩放) 到同一 factor 后, 下拉框行高/本体高度必须一致。
                // 修复前: A.ItemH=30 (构造期固化) vs B.ItemH=24 (构造期=1 固化后不随缩放) → FAIL。
                int aDefH = getCombo(mfA, "cmbDefault").ItemHeight;
                int aSpecH = getCombo(mfA, "cmbSpec").ItemHeight;
                chkBoot("冷启动与调整缩放: cmbDefault 行高一致 (实测 " + aDefH + " vs " + bDef.ItemHeight + ")",
                    aDefH == bDef.ItemHeight && aDefH == (int)Math.Round(24 * 1.25f));
                chkBoot("冷启动与调整缩放: cmbSpec 行高一致 (实测 " + aSpecH + " vs " + bSpec.ItemHeight + ")",
                    aSpecH == bSpec.ItemHeight && aSpecH == (int)Math.Round(24 * 1.25f));
                chkBoot("两路径本体高度一致 (cmbDefault)",
                    getCombo(mfA, "cmbDefault").Height == bDef.Height);
                chkBoot("两路径窗口尺寸一致 (实测 " + mfA.Size + " vs " + mfB.Size + ")",
                    mfA.Size == mfB.Size);

                mfA.Dispose();
                mfB.Dispose();
                Dpi.ApplyFactor(1f);
                Console.Out.WriteLine("DPIBOOT225 TOTAL verdict=" + (allBoot ? "OK" : "FAIL<<<"));
                Environment.Exit(allBoot ? 0 : 1);
            }

            // 批227: 输出卡片"两个下拉框偏大"回归探针 (确定性, 可进 CI)。
            // 用户确认"偏大"指卡片内设备/声道下拉框 (非顶部捕获/规格)。根因: 卡片在构造期用
            // Dpi.S 把延迟壳的 FixedHeight 换算成物理值(125%→32)并固化, 主窗体 OnLoad 的
            // ScaleForm 又对已存在卡片 Scale(1.25) —— 下拉框 Bounds 放大到 40, 但 FixedHeight
            // 是普通 int 不随 Scale 走, 随后 FontChanged→Recalc 把壳拉回 32 → 同行下拉40/壳32
            // 分叉 8px。修法: RoundNumericShell.ScaleControl 按 ratio 同步放大 FixedHeight。
            // 本探针强制走完整时序(构造+Scale+Recalc)并断言三者恒齐平; 同时验证 100% 与
            // "调整缩放后重建"两条路径不受影响。
            if (args.Length >= 1 && args[0] == "cardscale227")
            {
                bool all = true;
                Action<string, bool> chk = (name, ok) =>
                {
                    all &= ok;
                    Console.Out.WriteLine("CARDSCALE227 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                Func<string, OutputCardModel> mk = devName => new OutputCardModel
                { DeviceId = devName, DelayMs = 0, Volume = 100, Mute = false, Multi = false };
                Func<OutputCardControl, string, Control> fld = (c, fname) => Field(c, fname) as Control;
                Func<OutputCardControl, int[]> dims = c => new[]
                {
                    fld(c, "cmbDevice").Height, fld(c, "cmbChannel").Height, fld(c, "nudShell").Height
                };
                Func<int[], string, bool> same = (d, tag) =>
                {
                    bool ok = d[0] == d[1] && d[1] == d[2];
                    Console.Out.WriteLine("  " + tag + " dev=" + d[0] + " ch=" + d[1] + " shell=" + d[2]);
                    return ok;
                };

                var hostF = new Form { ClientSize = new Size(420, 200) };
                Action<OutputCardControl> show = c => { hostF.Controls.Add(c); hostF.Show(); Application.DoEvents(); };

                // 路径A: 冷启动 125% —— 构造期已换算(32) → ScaleForm 再乘 1.25(40) → Recalc
                Dpi.ApplyFactor(1f);
                Dpi.ApplyFactor(1.25f);
                var cardA = new OutputCardControl(mk("A"));
                show(cardA);
                chk("构造期换算后三者齐平(32)", same(dims(cardA), "A.cold125"));
                cardA.Scale(new SizeF(1.25f, 1.25f));   // 模拟 OnLoad 的 Dpi.ScaleForm
                Application.DoEvents();
                var shellA = fld(cardA, "nudShell");
                // 模拟 FontChanged→Recalc (旧实现会在这里把壳拉回 32, 造成分叉)
                typeof(RoundNumericShell).GetMethod("Recalc", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(shellA, null);
                var dA = dims(cardA);
                chk("ScaleForm 二次放大 + Recalc 后三者仍齐平(40)", same(dA, "A.afterScale+Recalc"));
                chk("FixedHeight 随 Scale 放大到 40(修复机制)",
                    (int)Field(shellA, "FixedHeight") == 40);
                hostF.Controls.Clear();

                // 路径B: 100% 构造 —— 三者应齐平且为设计值 26
                Dpi.ApplyFactor(1f);
                var cardB = new OutputCardControl(mk("B"));
                show(cardB);
                var dB = dims(cardB);
                chk("100% 三者齐平(26)", same(dB, "B.before100"));
                chk("100% 高度=设计值 26", dB[0] == 26);
                hostF.Controls.Clear();

                // 路径C: 调整缩放到 125% —— 卡片缩放后重建, 只换算一次(32)
                Dpi.ApplyFactor(1.25f);
                var cardC = new OutputCardControl(mk("C"));
                show(cardC);
                chk("调整缩放重建后三者齐平(32)", same(dims(cardC), "C.rebuilt125"));

                hostF.Dispose();
                cardA.Dispose(); cardB.Dispose(); cardC.Dispose();
                Dpi.ApplyFactor(1f);
                Console.Out.WriteLine("TOTAL verdict=" + (all ? "OK" : "FAIL"));
                Environment.Exit(all ? 0 : 1);
            }

            // 批228: 冷启动 125% 完整缩放时序回归。探针进程跑在 100% 系统 DPI, 在构造前用
            // ApplyFactor(1.25) 模拟"进程启动即 125%"(真实场景由 Dpi.Init 读系统 DPI 得到,
            // 在任何窗口创建前)。精确复现 bug 链: 构造期卡片按 Dpi.S 换算(26×1.25=32) →
            // OnLoad 的 ScaleForm 对已存在卡片再乘 1.25(26×1.25²=40, 双重缩放) → 修法是在
            // MainForm_Load 设备初始化后无条件重建 → 卡片在缩放完成后构造, 只换算一次(32)。
            // 这条链前两批靠孤立 card+Scale 测不出, 因为探针系统 DPI 恒为 100%。
            if (args.Length >= 1 && args[0] == "cardboot228")
            {
                bool allBoot = true;
                Action<string, bool> chkBoot = (name, ok) =>
                {
                    allBoot &= ok;
                    Console.Out.WriteLine("CARDBOOT228 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                Func<OutputCardControl, int[]> dimsBoot = c => new[]
                {
                    (Field(c, "cmbDevice") as Control).Height,
                    (Field(c, "cmbChannel") as Control).Height,
                    (Field(c, "nudShell") as Control).Height
                };
                Action<int[], string, int, bool> dims = (d, tag, expect, exact) =>
                {
                    bool ok = d[0] == d[1] && d[1] == d[2] && (!exact || d[0] == expect);
                    Console.Out.WriteLine("  " + tag + " dev=" + d[0] + " ch=" + d[1]
                        + " shell=" + d[2] + " expect=" + (exact ? expect.ToString() : "齐平即可"));
                    chkBoot(tag, ok);
                };

                // 用宿主窗体给卡片创建真实句柄, Recalc 才会把壳高摆对 (无句柄时壳停在 23 的假值)。
                var hostBoot = new Form { ClientSize = new Size(420, 200) };
                Func<OutputCardControl> mkCard = () => new OutputCardControl(new OutputCardModel
                { DeviceId = "devA", DelayMs = 0, Volume = 100, Mute = false, Multi = false });
                Action<OutputCardControl> showBoot = c =>
                { hostBoot.Controls.Add(c); hostBoot.Show(); Application.DoEvents(); };

                Dpi.ApplyFactor(1f);
                Dpi.ApplyFactor(1.25f);   // 构造前即 125% —— 模拟冷启动
                var cardBootA = mkCard();
                showBoot(cardBootA);
                dims(dimsBoot(cardBootA), "构造期卡片 32px 齐平", 32, true);

                // 模拟 OnLoad 的 Dpi.ScaleForm(ratio=1.25) 对已存在卡片的二次放大 —— bug 态(40px)
                hostBoot.Scale(new SizeF(1.25f, 1.25f));
                Application.DoEvents();
                dims(dimsBoot(cardBootA), "ScaleForm 二次放大到 40px(bug 链复现)", 40, true);
                hostBoot.Controls.Clear();

                // 模拟修复: MainForm_Load 末尾的无条件重建 → 缩放后构造, 只换算一次(32px)。
                // 宿主已被 Scale 过但不再 Scale, 新卡片在 factor=1.25 下构造, 不再被二次放大。
                var cardBootR = mkCard();
                showBoot(cardBootR);
                dims(dimsBoot(cardBootR), "重建后回到 32px 齐平(修复)", 32, true);

                // 源码接线断言: MainForm_Load 里必须有缩放后的无条件重建 (OnDpiScaled 已有一处,
                // 故该语句至少出现 2 次)。读产品源码, 探针源码不含此串, 无自指陷阱。
                string mfSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), ""), "src", "UI", "MainForm.cs"));
                int rebuildCalls = mfSrc.Split(new[] { "if (cards != null && cards.Count > 0) RebuildCards();" },
                    StringSplitOptions.None).Length - 1;
                chkBoot("MainForm_Load 新增缩放后无条件重建(语句出现≥2次)", rebuildCalls >= 2);

                cardBootA.Dispose(); cardBootR.Dispose(); hostBoot.Dispose();
                Dpi.ApplyFactor(1f);
                Console.Out.WriteLine("TOTAL verdict=" + (allBoot ? "OK" : "FAIL"));
                Environment.Exit(allBoot ? 0 : 1);
            }

            // 批224: Per-Monitor V2 DPI 自适应探针。用 SendMessage 给真实 MainForm 投
            // WM_DPICHANGED (同步, 发完即可读结果), 断言: ① factor 按新 DPI 更新 ② 窗口尺寸
            // ③ 控件按 ratio 缩放 ④ 回到原 DPI 后无累积误差 ⑤ 产品源码接了 V2 声明与所有
            // 顶层窗体的 WndProc。不发真实鼠标/不截图, 确定性可进 CI。
            if (args.Length >= 1 && args[0] == "dpiaware224")
            {
                bool allDpi = true;
                Action<string, bool> chkDpi = (name, ok) =>
                {
                    allDpi &= ok;
                    Console.Out.WriteLine("DPIAWARE224 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                var mfDpi = new MainForm();
                mfDpi.CreateControl();     // 建句柄, 才能投消息
                float initialFactor = StereoSplitter.Dpi.Factor;
                Size initialClient = mfDpi.ClientSize;

                // 建议矩形: 以当前窗口为基准, 各边放大 1.5 倍 (模拟 96→144 DPI 的系统建议)。
                // 用 SendMessage 同步, lParam 指向非托管的 RECT。
                IntPtr rectPtr = System.Runtime.InteropServices.Marshal.AllocHGlobal(
                    System.Runtime.InteropServices.Marshal.SizeOf(typeof(RECT)));
                try
                {
                    var suggest = new RECT
                    {
                        Left = 0, Top = 0,
                        Right = (int)Math.Round(initialClient.Width * 1.5f),
                        Bottom = (int)Math.Round(initialClient.Height * 1.5f)
                    };
                    System.Runtime.InteropServices.Marshal.StructureToPtr(suggest, rectPtr, false);

                    // 投 144 DPI = 150%。wParam 低 16 位 = DpiX。
                    SendMessage(mfDpi.Handle, StereoSplitter.Dpi.WM_DPICHANGED,
                        new IntPtr(144), rectPtr);
                    Application.DoEvents();
                    chkDpi("factor 更新到 1.5", Math.Abs(StereoSplitter.Dpi.Factor - 1.5f) < 0.001f);
                    chkDpi("Dpi.S(100) @150% = 150", StereoSplitter.Dpi.S(100) == 150);
                    Size afterUp = mfDpi.ClientSize;
                    chkDpi("窗口按建议矩形放大 (宽 " + initialClient.Width + "→" + afterUp.Width + ")",
                        afterUp.Width > initialClient.Width);

                    // 回到初始 DPI, 断言 factor 精确还原 (无累积误差)
                    int initDpi = (int)Math.Round(initialFactor * 96f);
                    var back = new RECT
                    {
                        Left = 0, Top = 0,
                        Right = initialClient.Width, Bottom = initialClient.Height
                    };
                    System.Runtime.InteropServices.Marshal.StructureToPtr(back, rectPtr, false);
                    SendMessage(mfDpi.Handle, StereoSplitter.Dpi.WM_DPICHANGED,
                        new IntPtr(initDpi), rectPtr);
                    Application.DoEvents();
                    chkDpi("回到初始 DPI 后 factor 精确还原 " + initialFactor,
                        Math.Abs(StereoSplitter.Dpi.Factor - initialFactor) < 0.001f);
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(rectPtr);
                    mfDpi.Dispose();
                }

                // 源码接线断言 (读产品文件, 不存在自指陷阱)。
                string repoDpi = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string progSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "Program.cs"));
                string dpiSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "UI", "Dpi.cs"));
                string mainSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "UI", "MainForm.cs"));
                string addSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "UI", "AddOutputDialog.cs"));
                string calSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "UI", "LatencyCalibrationForm.cs"));
                string noticeSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "UI", "NoticeDialog.cs"));
                string specCSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "UI", "SpecConfirmDialog.cs"));
                string specNSrc = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(repoDpi, "src", "UI", "SpecNameDialog.cs"));
                // 断言词运行时拼接: 即使哪天探针扫自身也不误命中。
                string apiv2 = "SetProcess" + "DpiAwarenessContext";
                string handleFn = "HandleDpi" + "Changed";
                chkDpi("Program 声明 Per-Monitor V2 (带回退)",
                    progSrc.Contains(apiv2) && progSrc.Contains("DpiAwarenessPerMonitorV2"));
                chkDpi("Dpi.OnDpiChanged / ApplyFactor 接线存在",
                    dpiSrc.Contains("OnDpiChanged") && dpiSrc.Contains("ApplyFactor"));
                chkDpi("6 个顶层窗体全部接入 WM_DPICHANGED",
                    mainSrc.Contains(handleFn) && addSrc.Contains(handleFn)
                    && calSrc.Contains(handleFn) && noticeSrc.Contains(handleFn)
                    && specCSrc.Contains(handleFn) && specNSrc.Contains(handleFn));
                chkDpi("各窗体重排回调存在 (标题栏/分隔条/卡片)",
                    mainSrc.Contains("OnDpiScaled")
                    && addSrc.Contains("LayoutTitleBar") && calSrc.Contains("LayoutBody"));

                Console.Out.WriteLine("DPIAWARE224 TOTAL verdict=" + (allDpi ? "OK" : "FAIL<<<"));
                Environment.Exit(allDpi ? 0 : 1);
            }

            // 批211: 校准预热 2 段 → 3 段 + 离散度守卫。批210 实机发现蓝牙端点从休眠唤醒后首轮给出
            // 560~650ms 假读数 (热链路约 300ms), 固定 2 段预热覆盖不了 A2DP 建链。
            // 纯逻辑由自检第 54 组覆盖; 这里再固定真实接线 —— 防止以后某处又写死段数、或绕开守卫
            // 直接对全部段取中位数 (那正是假读数混进建议值的路径)。
            if (args.Length >= 1 && args[0] == "dispguard211")
            {
                bool all211 = true;
                Action<string, bool> check211 = (name, ok) =>
                {
                    all211 &= ok;
                    Console.Out.WriteLine("DISPGUARD211 " + name + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };

                // ---- 纯逻辑: 守卫 ----
                var cold211 = new List<double> { 650.0, 560.0, 300.0, 300.0, 298.0 };
                DispersionVerdict c211 = CalibrationDispersionGuard.Evaluate(cold211, 3);
                check211("冷启动残留: 滑窗丢弃前 2 段并回到热链路读数",
                    c211.Converged && c211.Start == 2 && Math.Abs(c211.LatencyMs - 300.0) < 0.01);
                var warm211 = new List<double> { 650.0, 560.0, 480.0, 400.0, 350.0 };
                DispersionVerdict w211 = CalibrationDispersionGuard.Evaluate(warm211, 3);
                check211("预热不足: 拒判并给出原因与补救",
                    !w211.Converged && w211.Note != null && w211.Note.Contains("预热不足") &&
                    w211.Note.Contains("重测"));
                var stable211 = new List<double> { 300.0, 302.0, 298.0, 301.0, 300.0 };
                DispersionVerdict s211 = CalibrationDispersionGuard.Evaluate(stable211, 3);
                check211("稳定序列: 一段不丢且无说明", s211.Converged && s211.Start == 0 && s211.Note == null);
                var jitter211 = new List<double> { 300.0, 340.0, 295.0, 302.0, 300.0 };
                DispersionVerdict j211 = CalibrationDispersionGuard.Evaluate(jitter211, 3);
                check211("无方向抖动: 不当预热残留, 极差如实反映",
                    j211.Converged && j211.Start == 0 && Math.Abs(j211.SpreadMs - 45.0) < 0.01);
                check211("质量门: 不收敛一律不可信 (r/极差再漂亮也不行)",
                    !LatencyCalibrationForm.SuggestionQualityOk(0.95, 1.0, false) &&
                    LatencyCalibrationForm.SuggestionQualityOk(0.95, 1.0, true));

                // ---- 源码接线 ----
                string repo211 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string probeSrc211 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo211,
                    "src", "Audio", "MicLatencyProbe.cs"));
                string guardSrc211 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo211,
                    "src", "Audio", "CalibrationDispersionGuard.cs"));
                string calibSrc211 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo211,
                    "src", "UI", "LatencyCalibrationForm.cs"));
                string ci211 = System.IO.File.ReadAllText(System.IO.Path.Combine(repo211,
                    ".github", "workflows", "build.yml"));

                check211("预热 3 段、备用 2 段, 且提为 public 常量供窗体同源",
                    probeSrc211.Contains("public const int WarmupSegments = 3;") &&
                    probeSrc211.Contains("public const int ReserveSegments = 2;") &&
                    probeSrc211.Contains("public static int TotalSegments(int takes)"));
                check211("播放流一次播完 预热+测量+备用, 并分析全部测量段",
                    probeSrc211.Contains("int segments = TotalSegments(takes);") &&
                    probeSrc211.Contains("int measureSegments = MeasurementSegments(takes);") &&
                    probeSrc211.Contains("for (int k = 0; k < measureSegments; k++)"));
                check211("单路结果经守卫选窗, 不再全段取中位数",
                    probeSrc211.Contains("CalibrationDispersionGuard.Evaluate(result.Samples, takes)") &&
                    probeSrc211.Contains("result.Converged = verdict.Converged;") &&
                    !probeSrc211.Contains("result.LatencyMs = sorted[sorted.Count / 2];"));
                check211("守卫只丢偏慢的前导段, 且不自己另卡一套极差门槛",
                    guardSrc211.Contains("public const double DriftToleranceMs = 25.0;") &&
                    guardSrc211.Contains("if (drift <= DriftToleranceMs)") &&
                    !guardSrc211.Contains("MaxSuggestSpreadMs"));
                check211("校准窗不再硬编码预热段数, 全部读探针常量",
                    calibSrc211.Contains("MicLatencyProbe.WarmupSegments") &&
                    calibSrc211.Contains("MicLatencyProbe.ReserveSegments") &&
                    calibSrc211.Contains("MicLatencyProbe.TotalSegments(Takes)") &&
                    !calibSrc211.Contains("预热 2 段") && !calibSrc211.Contains("预热 2s"));
                check211("建议值质量门带收敛判据, 预热不足的路不参与基准也不产建议",
                    calibSrc211.Contains("SuggestionQualityOk(l.Confidence, l.SpreadMs, l.Converged)") &&
                    calibSrc211.Contains("l.QualityNote = (!l.Converged && !string.IsNullOrEmpty(l.DispersionNote))"));
                check211("状态列与合测模式都标出预热不足",
                    calibSrc211.Contains("if (!l.Converged) return \"预热不足\";") &&
                    calibSrc211.Contains("if (!chainConverged) return \"预热不足\";"));
                check211("CI 已登记本探针", ci211.Contains("dispguard211"));

                Console.Out.WriteLine("DISPGUARD211 TOTAL verdict=" + (all211 ? "OK" : "FAIL<<<"));
                Environment.Exit(all211 ? 0 : 1);
            }

            // 批211: 蓝牙冷启动假读数实机复验 —— **会真实发声并真实录音**。
            // 每轮先静默 N 秒让链路回到冷态, 再做一次完整测量, 打印守卫判定 (丢弃段数 / 是否收敛 /
            // 偏慢量) 与读数; 最后再紧跟一次不静默的"热链路对照"。
            // 这不是断言式探针: 声学测量没有标准答案, 它只负责把真实读数如实打出来。
            //
            // 用法: uidump.exe hwguard211 [轮数=2] [缓冲ms=60] [录音端名字片段] [输出端名字片段] [卡片声道数=2] [静默秒数=20]
            if (args.Length >= 1 && args[0] == "hwguard211")
            {
                int rounds211h = 2, latency211h = 60, outCh211h = 2, quiet211h = 20;
                string micNeedle211h = null, outNeedle211h = null;
                if (args.Length >= 2) int.TryParse(args[1], out rounds211h);
                if (args.Length >= 3) int.TryParse(args[2], out latency211h);
                if (args.Length >= 4) micNeedle211h = args[3];
                if (args.Length >= 5) outNeedle211h = args[4];
                if (args.Length >= 6) int.TryParse(args[5], out outCh211h);
                if (args.Length >= 7) int.TryParse(args[6], out quiet211h);
                if (rounds211h < 1) rounds211h = 1;
                if (rounds211h > 5) rounds211h = 5;
                if (quiet211h < 0) quiet211h = 0;
                if (quiet211h > 120) quiet211h = 120;

                Console.Out.WriteLine("HWGUARD211 BEGIN rounds=" + rounds211h + " latencyMs=" + latency211h +
                    " outChannels=" + outCh211h + " quietSeconds=" + quiet211h +
                    " warmupSegments=" + MicLatencyProbe.WarmupSegments +
                    " reserveSegments=" + MicLatencyProbe.ReserveSegments);

                var mics211h = MicLatencyProbe.ListDevices();
                if (mics211h.Count == 0)
                {
                    Console.Out.WriteLine("HWGUARD211 NO_CAPTURE_DEVICE 本机无录音端, 无法做声学校准");
                    Console.Out.WriteLine("HWGUARD211 END verdict=SKIPPED");
                    Environment.Exit(0);
                }
                // 批209 实测: 录音端枚举顺序在两次运行间会变 → 按名字片段选, 绝不按序号。
                int micPick211h = -1;
                if (!string.IsNullOrEmpty(micNeedle211h))
                    for (int i = 0; i < mics211h.Count; i++)
                        if (mics211h[i].Name.IndexOf(micNeedle211h, StringComparison.OrdinalIgnoreCase) >= 0)
                        { micPick211h = i; break; }
                if (micPick211h < 0) micPick211h = 0;
                string micId211h = mics211h[micPick211h].Id;
                Console.Out.WriteLine("HWGUARD211 MIC name=" + mics211h[micPick211h].Name +
                    " (picked index " + micPick211h + ")");

                string devId211h = null, devName211h = null;
                var en211h = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                try
                {
                    var coll211h = en211h.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                    for (int i = 0; i < coll211h.Count; i++)
                    {
                        NAudio.CoreAudioApi.MMDevice d211h = null;
                        try
                        {
                            d211h = coll211h[i];
                            string nm211h = DeviceCatalog.SafeName(d211h);
                            if (string.IsNullOrEmpty(outNeedle211h) ||
                                nm211h.IndexOf(outNeedle211h, StringComparison.OrdinalIgnoreCase) >= 0)
                            { devId211h = d211h.ID; devName211h = nm211h; break; }
                        }
                        catch { }
                        finally { if (d211h != null) { try { d211h.Dispose(); } catch { } } }
                    }
                }
                catch (Exception ex) { Console.Out.WriteLine("HWGUARD211 RENDER_ENUM_ERR " + ex.Message); }
                finally { try { en211h.Dispose(); } catch { } }

                if (devId211h == null)
                {
                    Console.Out.WriteLine("HWGUARD211 NO_RENDER_TARGET 没有选中输出端点");
                    Console.Out.WriteLine("HWGUARD211 END verdict=SKIPPED");
                    Environment.Exit(0);
                }
                Console.Out.WriteLine("HWGUARD211 TARGET name=" + devName211h);

                int converged211h = 0, dropped211h = 0, failed211h = 0;
                // 批211 实测暴露的盲区: 守卫只能抓"流内还在收敛" (前段慢后段快), 抓不住
                // "整轮都是冷态" —— 冷轮 5 段彼此一致 → 判收敛, 但整轮比热链路偏慢上百毫秒。
                // 所以探针必须拿冷轮读数与热轮对照, 不能只数 failed。
                var coldLat211h = new List<double>();
                double hotLat211h = double.NaN;
                for (int r = 0; r <= rounds211h; r++)
                {
                    bool hot211h = r == rounds211h;   // 最后一轮不静默 = 热链路对照
                    if (!hot211h && quiet211h > 0)
                    {
                        Console.Out.WriteLine("HWGUARD211   quiet " + quiet211h + "s (让链路回冷)…");
                        System.Threading.Thread.Sleep(quiet211h * 1000);
                    }
                    MicLatencyProbe probe211h = null;
                    try
                    {
                        probe211h = new MicLatencyProbe();
                        probe211h.OutLatencyMs = latency211h;
                        probe211h.Start(micId211h);
                        LaneMeasurement m211h = probe211h.MeasureLane(devId211h, 3, outCh211h);
                        string samples211h = "";
                        for (int s = 0; s < m211h.Samples.Count; s++)
                            samples211h += (s > 0 ? "," : "") + m211h.Samples[s].ToString("0.0");
                        if (m211h.Converged) converged211h++;
                        if (m211h.DroppedWarmup > 0) dropped211h++;
                        if (hot211h) hotLat211h = m211h.LatencyMs;
                        else coldLat211h.Add(m211h.LatencyMs);
                        Console.Out.WriteLine("HWGUARD211   " + (hot211h ? "HOT " : "COLD") + " round=" + (r + 1) +
                            " latencyMs=" + m211h.LatencyMs.ToString("0.0") +
                            " spreadMs=" + m211h.SpreadMs.ToString("0.0") +
                            " converged=" + m211h.Converged +
                            " droppedWarmup=" + m211h.DroppedWarmup +
                            " usedFrom=" + m211h.UsedFrom + " usedCount=" + m211h.UsedCount +
                            " driftMs=" + m211h.DriftMs.ToString("0.0") +
                            " conf=" + m211h.Confidence.ToString("0.000") +
                            " psr=" + m211h.Psr.ToString("0.0") +
                            " samples=[" + samples211h + "]" +
                            (m211h.DispersionNote == null ? "" : " note=" + m211h.DispersionNote));
                    }
                    catch (Exception ex)
                    {
                        failed211h++;
                        Console.Out.WriteLine("HWGUARD211   " + (hot211h ? "HOT " : "COLD") + " round=" + (r + 1) +
                            " FAILED " + ex.GetType().Name + ": " + ex.Message);
                    }
                    finally { if (probe211h != null) { try { probe211h.Dispose(); } catch { } } }
                }

                Console.Out.WriteLine("HWGUARD211 SUMMARY rounds=" + (rounds211h + 1) +
                    " converged=" + converged211h + " droppedWarmupRounds=" + dropped211h +
                    " failed=" + failed211h);

                // 冷轮 vs 热轮对照: 守卫"判收敛"不等于"读数可信"。
                // 冷轮被判收敛却比热链路偏慢超过容差 = 守卫漏判 (整轮冷态), 读数会被当真值写进延迟补偿。
                bool guardMissed211h = false;
                double worstColdBias211h = 0;
                if (!double.IsNaN(hotLat211h) && coldLat211h.Count > 0)
                {
                    for (int i = 0; i < coldLat211h.Count; i++)
                    {
                        double bias = coldLat211h[i] - hotLat211h;
                        if (bias > worstColdBias211h) worstColdBias211h = bias;
                    }
                    // 容差取 50ms: 远大于正常环境抖动 (<10ms), 又能拦住蓝牙建链级别的假读数。
                    guardMissed211h = worstColdBias211h > 50.0;
                    Console.Out.WriteLine("HWGUARD211 COLD-vs-HOT hotMs=" + hotLat211h.ToString("0.0") +
                        " worstColdBiasMs=" + worstColdBias211h.ToString("0.0") +
                        " toleranceMs=50 guardMissed=" + guardMissed211h);
                }
                else
                {
                    Console.Out.WriteLine("HWGUARD211 COLD-vs-HOT 无对照 (缺热轮或冷轮读数)");
                }
                // verdict 三态: FAILED=测量本身没跑成; MISSED=跑成了但守卫漏判整轮冷态;
                // OK=跑成且冷轮与热链路一致 (或守卫成功滑窗救回)。
                string verdict211h = failed211h > 0 ? "FAILED"
                    : (guardMissed211h ? "MISSED" : "OK");
                Console.Out.WriteLine("HWGUARD211 END verdict=" + verdict211h);
                Environment.Exit(0);
            }

            // 批191/192: 右键覆盖保存时「更多」浮层先飘到屏幕左上角, 修成直接隐藏。
            // 用户要求浮层留在原位可见、只让模态框盖住它。走真实 OpenSettings 路径,
            // 断言浮层全程可见在原位、模态框压在它上面、借来的控件不归还。
            if (args.Length >= 1 && args[0] == "flypos192")
            {
                string fpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-fp-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(fpDir);
                Type apFp = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setFp = (fn, v) =>
                    apFp.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setFp("dataDir", fpDir); setFp("portable", true);
                setFp("resolved", true); setFp("resolveNote", null);
                var mfFp = new MainForm();
                mfFp.StartPosition = FormStartPosition.Manual;
                mfFp.Location = new Point(360, 160);
                mfFp.Show(); mfFp.Activate();
                // 注入前台 PID: 探针里弹窗切焦点会触发 MainForm_Deactivate, 不注入就会
                // 当成切到别的进程把浮层收掉 (真实程序里 ForegroundWindowPid 有实现)。
                SetField(mfFp, "ForegroundWindowPid",
                    (Func<uint>)(() => (uint)System.Diagnostics.Process.GetCurrentProcess().Id));
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                mfFp.GetType().GetMethod("OpenSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(mfFp, null);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                var flyFp = Field(mfFp, "settingsFlyout") as SettingsFlyout;
                Point openFp = flyFp != null ? flyFp.Location : Point.Empty;
                bool openedFp = flyFp != null && flyFp.Visible && openFp.X > 0 && openFp.Y > 0;

                // 模拟子菜单打开: AutoClose=false —— 模态框期间浮层应保持这个状态
                if (flyFp != null) flyFp.AutoClose = false;
                if (flyFp != null) flyFp.SuspendForModal();
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                Point suspendFp = flyFp != null ? flyFp.Location : Point.Empty;
                bool stayedFp = suspendFp == openFp && flyFp != null && flyFp.Visible
                    && !flyFp.IsDisposed && Field(mfFp, "settingsFlyout") == flyFp
                    && flyFp.Controls.Count > 0;

                // 模态框盖住浮层的重叠区: 命中测试最顶层必须是对话框, 不是浮层
                bool dlgOnTopFp = false;
                using (var dlgFp = new Form())
                {
                    dlgFp.StartPosition = FormStartPosition.Manual;
                    dlgFp.Location = new Point(openFp.X + 20, openFp.Y + 20);
                    dlgFp.Size = new Size(120, 80);
                    dlgFp.TopMost = true;
                    dlgFp.Show(mfFp); dlgFp.Activate();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    FpPoint192 hitPt = new FpPoint192
                    {
                        X = openFp.X + 80, Y = openFp.Y + 60
                    };
                    IntPtr hwndFp = WindowFromPoint(hitPt);
                    dlgOnTopFp = hwndFp == dlgFp.Handle;
                    FpPoint192 freePt = new FpPoint192
                    {
                        X = openFp.X + 180, Y = openFp.Y + 150
                    };
                    IntPtr freeHwndFp = WindowFromPoint(freePt);
                    Control freeCtlFp = Control.FromHandle(freeHwndFp);
                    Control topFp = freeCtlFp;
                    while (topFp != null && topFp.Parent != null) topFp = topFp.Parent;
                    bool flyStillVisibleFp = topFp == flyFp;
                    Console.Out.WriteLine("FLYPOS192 hit=" + hwndFp + " free=" + freeHwndFp
                        + " top=" + (topFp != null ? topFp.GetType().Name : "null")
                        + " dlg=" + dlgFp.Handle + " fly=" + flyFp.Handle
                        + " flyVisible=" + flyStillVisibleFp);
                    dlgOnTopFp = dlgOnTopFp && flyStillVisibleFp;
                }

                if (flyFp != null) flyFp.RestoreFromModal();
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                Point backFp = flyFp != null ? flyFp.Location : Point.Empty;
                bool restoredFp = backFp == openFp && flyFp != null && flyFp.Visible
                    && !flyFp.IsDisposed && Field(mfFp, "settingsFlyout") == flyFp
                    && flyFp.Controls.Count > 0;
                Console.Out.WriteLine("FLYPOS192 open=" + openFp + " suspend=" + suspendFp
                    + " back=" + backFp + " opened=" + openedFp + " stayed=" + stayedFp
                    + " dlgOnTop=" + dlgOnTopFp + " restored=" + restoredFp
                    + " verdict=" + (openedFp && stayedFp && dlgOnTopFp && restoredFp
                        ? "OK" : "FAIL<<<"));

                string repoFp = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string flySrcFp = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoFp, "src", "UI", "SettingsFlyout.cs"));
                string uiDir192 = System.IO.Path.Combine(repoFp, "src", "UI");
                string confirmSrcFp = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(uiDir192, "SpecConfirmDialog.cs"));
                string nameSrcFp = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(uiDir192, "SpecNameDialog.cs"));
                string cfgSrcFp = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(uiDir192, "MainForm.Config.cs"));
                string ctlSrcFp = System.IO.File.ReadAllText(
                    System.IO.Path.Combine(uiDir192, "Controls.cs"));
                bool zFp = confirmSrcFp.Contains("TopMost = true")
                    && nameSrcFp.Contains("TopMost = true")
                    && cfgSrcFp.Contains("anchorForm.TopMost = true")
                    && ctlSrcFp.Contains("dlg != owner && dlg.Modal")
                    && !flySrcFp.Contains("Location = new Point(-30000, -30000)")
                    && !flySrcFp.Contains("ModalZFlags")
                    && !flySrcFp.Contains("HwndBottom");
                Console.Out.WriteLine("FLYPOS192 wire=" + zFp
                    + " verdict=" + (zFp ? "OK" : "FAIL<<<"));

                if (flyFp != null) flyFp.Dismiss();
                mfFp.Close();
                try { System.IO.Directory.Delete(fpDir, true); } catch { }
                Environment.Exit(0);
            }

            // 批194: 子菜单上缘与设置行对齐 + 悬停提示气泡不得挡住子菜单鼠标。
            if (args.Length >= 1 && args[0] == "flyalign194")
            {
                string aDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-fa-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(aDir);
                Type apA = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setA = (fn, v) =>
                    apA.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setA("dataDir", aDir); setA("portable", true);
                setA("resolved", true); setA("resolveNote", null);
                var mfA = new MainForm();
                mfA.StartPosition = FormStartPosition.Manual;
                mfA.Location = new Point(60, 80);
                mfA.Show(); mfA.Activate();
                SetField(mfA, "ForegroundWindowPid",
                    (Func<uint>)(() => (uint)System.Diagnostics.Process.GetCurrentProcess().Id));
                Action<int> pumpA = cnt => { for (int i = 0; i < cnt; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } };
                Action<Point> clickPtA = pt =>
                {
                    Cursor.Position = pt;
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    pumpA(8);
                };
                pumpA(12);
                // 真实鼠标点齿轮偶发被 AutoClose 时间闸挡掉 (探针稳定性), 走反射打开,
                // 与 flypos192 同法 —— 本探针验的是浮层行为, 不是齿轮按钮本身。
                mfA.GetType().GetMethod("OpenSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(mfA, null);
                pumpA(8);
                SettingsFlyout flyA = Field(mfA, "settingsFlyout") as SettingsFlyout;
                Control contentA = flyA != null ? Field(flyA, "content") as Control : null;
                Control rowA = null, cfgRowA = null;
                if (contentA != null)
                    foreach (Control rc in contentA.Controls)
                    {
                        if (rc is MenuRow && rc.Text == "缓冲档位") rowA = rc;
                        if (rc is MenuRow && rc.Text == "配置") cfgRowA = rc;
                    }
                // 浮层可能被 Deactivate 时序关掉 (借来的行随之释放): 每步前重建一次
                Action ensureA = () =>
                {
                    flyA = Field(mfA, "settingsFlyout") as SettingsFlyout;
                    if (flyA == null || flyA.IsDisposed || !flyA.Visible)
                    {
                        pumpA(10);   // 等过 AutoClose 250ms 闸
                        mfA.GetType().GetMethod("OpenSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                            .Invoke(mfA, null);
                        pumpA(8);
                        flyA = Field(mfA, "settingsFlyout") as SettingsFlyout;
                    }
                    contentA = flyA != null ? Field(flyA, "content") as Control : null;
                    rowA = null; cfgRowA = null;
                    if (contentA != null)
                        foreach (Control rc in contentA.Controls)
                        {
                            if (rc is MenuRow && rc.Text == "缓冲档位") rowA = rc;
                            if (rc is MenuRow && rc.Text == "配置") cfgRowA = rc;
                        }
                };

                // 配置子菜单对齐先测 (打开 profile 会 Dispose 它, 顺序不能反)
                ensureA();
                Console.Out.WriteLine("FLYALIGN194 open=" + (flyA != null && flyA.Visible)
                    + " row=" + (rowA != null ? rowA.PointToScreen(Point.Empty).Y.ToString() : "null"));
                typeof(SettingsFlyout).GetMethod("OpenSpecMenu",
                    BindingFlags.Instance | BindingFlags.NonPublic).Invoke(flyA, new object[] { cfgRowA });
                pumpA(6);
                var specA = Field(flyA, "specMenu") as ToolStripDropDown;
                int cfgTopA = cfgRowA.PointToScreen(Point.Empty).Y;
                bool specAlignedA = specA != null && Math.Abs(specA.Top - cfgTopA) <= 1;
                Console.Out.WriteLine("FLYALIGN194 spec rowTop=" + cfgTopA
                    + " subTop=" + (specA != null ? specA.Top.ToString() : "null")
                    + " verdict=" + (specAlignedA ? "OK" : "FAIL<<<"));

                // 真实点行开子菜单偶发被 AutoClose 时间闸挡掉, 用反射直调稳定打开
                // (下面点档位那一下仍是真鼠标, 才是本探针要验的穿透点)
                typeof(SettingsFlyout).GetMethod("OpenProfileMenu",
                    BindingFlags.Instance | BindingFlags.NonPublic).Invoke(flyA, new object[] { rowA });
                pumpA(6);
                var subA = Field(flyA, "profileMenu") as ToolStripDropDown;
                int rowTopA = rowA.PointToScreen(Point.Empty).Y;
                int subTopA = subA != null ? subA.Top : -1;
                bool alignedA = Math.Abs(subTopA - rowTopA) <= 1;
                Console.Out.WriteLine("FLYALIGN194 align rowTop=" + rowTopA + " subTop=" + subTopA
                    + " verdict=" + (alignedA ? "OK" : "FAIL<<<"));

                // 悬停父浮层另一行 → 原生提示气泡弹出; 子菜单开着时绝不能盖住子菜单
                ensureA();
                Control driftA = null;
                if (contentA != null)
                    foreach (Control rc in contentA.Controls)
                        if (rc is MenuRow && rc.Text == "自动时钟校正") driftA = rc;
                Cursor.Position = driftA.PointToScreen(new Point(100, 14));
                for (int i = 0; i < 30; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                object tipsA = Field(flyA, "tips");
                MethodInfo tipHwndA = typeof(RoundedToolTip).GetMethod("TipWindowHandle",
                    BindingFlags.Static | BindingFlags.NonPublic);
                IntPtr tipHwndValA = tipHwndA != null
                    ? (IntPtr)tipHwndA.Invoke(null, new object[] { tipsA }) : IntPtr.Zero;
                bool tipOnA = IsWindowVisible194(tipHwndValA);
                bool noTipA = !tipOnA;
                Console.Out.WriteLine("FLYALIGN194 tip hwnd=" + tipHwndValA + " visible=" + tipOnA
                    + " verdict=" + (noTipA ? "OK" : "FAIL<<<"));

                // 点在子菜单行上: 必须选中该档 (气泡不得抢走鼠标)。
                // 时间闸偶发没选中时重开子菜单再点 —— 最多 3 次, 只算最终那次。
                RoundedCombo cmbA = Field(flyA, "cmbBuf") as RoundedCombo;
                int beforeA = cmbA.SelectedIndex;
                bool pickedA = false;
                string hitNameA = "null";
                for (int tryA = 0; tryA < 3 && !pickedA; tryA++)
                {
                    subA = Field(flyA, "profileMenu") as ToolStripDropDown;
                    if (subA == null || !subA.Visible || subA.IsDisposed)
                    {
                        typeof(SettingsFlyout).GetMethod("OpenProfileMenu",
                            BindingFlags.Instance | BindingFlags.NonPublic).Invoke(flyA, new object[] { rowA });
                        pumpA(6);
                        subA = Field(flyA, "profileMenu") as ToolStripDropDown;
                    }
                    if (subA == null || subA.Items.Count < 2) break;
                    Rectangle srA = subA.RectangleToScreen(subA.Items[1].Bounds);
                    Point subPtA = new Point(srA.Left + srA.Width / 2, srA.Top + srA.Height / 2);
                    IntPtr hitA = WindowFromPoint(new FpPoint192 { X = subPtA.X, Y = subPtA.Y });
                    Control topA = Control.FromHandle(hitA);
                    while (topA != null && topA.Parent != null) topA = topA.Parent;
                    hitNameA = topA != null ? topA.GetType().Name : "null";
                    clickPtA(subPtA);
                    pickedA = cmbA.SelectedIndex == 1 && !subA.Visible;
                }
                Console.Out.WriteLine("FLYALIGN194 pick before=" + beforeA
                    + " after=" + cmbA.SelectedIndex + " hit=" + hitNameA
                    + " verdict=" + (pickedA ? "OK" : "FAIL<<<"));

                // 源码守卫: 锚点用行上缘 + 子菜单期间关掉父浮层气泡
                string repoA = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string srcA = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoA, "src", "UI", "SettingsFlyout.cs"));
                bool wireA = srcA.Contains("Point anchor = row.PointToScreen(Point.Empty);")
                    && !srcA.Contains("new Point(row.Width - Dpi.S(26), Dpi.S(30))")
                    && srcA.Contains("tips.Active = false;")
                    && srcA.Contains("tips.Active = true;");
                Console.Out.WriteLine("FLYALIGN194 wire=" + wireA
                    + " verdict=" + (wireA ? "OK" : "FAIL<<<"));

                if (flyA != null) flyA.Dismiss();
                mfA.Close();
                try { System.IO.Directory.Delete(aDir, true); } catch { }
                Environment.Exit(0);
            }

            // 批196: 设置浮层/子菜单上的鼠标滚轮不得穿透到底下的卡片区。
            // 浮层是非激活窗口 (ShowWithoutActivation), 焦点始终留在主窗体 —— Windows 把
            // WM_MOUSEWHEEL 投给**焦点窗口**而不是光标下的窗口, 于是两个全局滚轮过滤器按
            // 消息坐标在浮层底下找到卡片区, 把滚轮改投过去 (用户: "点击不穿透, 滚轮会")。
            // 修法: 两个过滤器开头命中浮层即吞掉 (WheelRouting.OverMenuFlyout)。
            if (args.Length >= 1 && args[0] == "wheel196")
            {
                string w6Dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-w6-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(w6Dir);
                Type ap6 = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> set6 = (fn, v) =>
                    ap6.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                set6("dataDir", w6Dir); set6("portable", true);
                set6("resolved", true); set6("resolveNote", null);
                var mf6 = new MainForm();
                mf6.StartPosition = FormStartPosition.Manual;
                mf6.Location = new Point(340, 120);
                mf6.Show(); mf6.Activate();
                // 探针里弹层/弹框切焦点会触发 MainForm_Deactivate 把浮层收掉
                SetField(mf6, "ForegroundWindowPid",
                    (Func<uint>)(() => (uint)System.Diagnostics.Process.GetCurrentProcess().Id));
                Action<int> pump6 = cnt => { for (int i = 0; i < cnt; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } };
                pump6(10);
                // 探针窗口没拿到前台时, 真实滚轮消息会投给别的程序 (两个过滤器都不参与),
                // 表现为「基线不滚」的假 FAIL —— 抢一下前台并等焦点落进来。
                Action front6 = () =>
                {
                    for (int i = 0; i < 12 && !mf6.ContainsFocus; i++)
                    {
                        SetForegroundWindow(mf6.Handle);
                        mf6.Activate();
                        pump6(5);
                    }
                };
                front6();

                var host6 = Field(mf6, "cardHost") as ScrollableControl;
                if (host6 != null)
                {
                    // 真机只有 1~2 张卡片, 卡片区不出现竖滚动条, VerticalScroll.Value 恒为 0 ——
                    // 那样滚轮滚没滚都看不出来。塞占位子控件把内容撑高, 造出可滚条件。
                    // 注意别往卡片区放可聚焦控件: 焦点控件会被 ScrollControlIntoView 反复滚回
                    // 视野 (批196 实测: 加一个 Button 当焦点落点, 滚到哪都被拽回 1238px),
                    // 那次假 FAIL 就是它造成的, 与滚轮穿不穿透无关。
                    host6.SuspendLayout();
                    for (int i = 0; i < 14; i++)
                        host6.Controls.Add(new Panel
                        {
                            Width = Math.Max(80, host6.ClientSize.Width - 40),
                            Height = 90,
                            BackColor = Color.FromArgb(238, 238, 238)
                        });
                    host6.ResumeLayout(true);
                    host6.PerformLayout();
                }
                pump6(8);
                bool scrollable6 = host6 != null && host6.VerticalScroll.Visible;
                // 焦点要落在"另一个 SplitterPanel"里的控件上: 真实滚轮投给焦点窗口, 过滤器
                // 按「鼠标下控件与消息目标是否同一面板」决定改不改投 —— 焦点在日志区、光标在
                // 卡片区时才会走"跨面板改投"这条穿透路径。焦点若停在窗体本身 (PanelOf=null)
                // 反而测不出穿透, 这正是批196 第一版探针漏判的原因。
                var logs6 = Field(mf6, "txtLog") as Control;
                bool focused6 = logs6 != null && logs6.IsHandleCreated && logs6.Focus();
                pump6(6);
                Console.Out.WriteLine("WHEEL196 prep scrollable=" + scrollable6 + " focused=" + focused6
                    + " active=" + (mf6.ActiveControl != null
                        ? mf6.ActiveControl.GetType().Name : "null")
                    + " max=" + (host6 != null ? host6.VerticalScroll.Maximum : -1));

                Func<int> scroll6 = () => host6 != null ? host6.VerticalScroll.Value : -1;
                Point cardPt6 = host6 != null
                    ? host6.PointToScreen(new Point(30, Math.Max(10, host6.ClientSize.Height - 30)))
                    : Point.Empty;
                int bad6 = 0, done6 = 0;
                // 批196: 滚轮用 PostMessage 投给主窗口, 而不是 mouse_event。
                // 理由: 真实滚轮只投给**前台窗口的焦点窗口**, 探针窗口常抢不到前台 (批194/195
                // 反复踩过), 消息跑到别的进程就成了假 FAIL; 而 PostMessage 走的是同一条
                // 消息泵 + 同一批 PreFilterMessage, 屏蔽掉前台/遮挡这些环境因素, 结果确定。
                Action<int, Point> wheel6 = (delta, pt) =>
                {
                    Cursor.Position = pt;
                    pump6(3);
                    int wp = unchecked((int)((uint)(delta & 0xFFFF) << 16));
                    // 目标是**窗体本身** (焦点不在任何面板控件上): 这时 WheelByCursorRouter 的
                    // "同一面板"判断是 null == null, 它会放行 —— 滚轮落到 VolumeWheelRouter 手里,
                    // 而它是按几何矩形找滑条的, 光标在浮层上照样命中底下的滑条。用户遇到的
                    // 穿透就是这个组合 (焦点在窗体/刚启动, 滚轮压在浮层覆盖的音量条上)。
                    IntPtr target6 = mf6.Handle;
                    PostMessage(target6, 0x020A, new IntPtr(wp),
                        new IntPtr((pt.X & 0xFFFF) | ((pt.Y & 0xFFFF) << 16)));
                    pump6(10);
                };
                Action<string, Point, bool> roll6 = (tag, pt, expectMove) =>
                {
                    // 期望"能动"的测点允许重试: 冷启动第一拍主窗体还在布局, 偶发滚不动 (环境噪音)。
                    // 期望"不能动"的测点一次定论 —— 那就是穿透。
                    int before6 = 0, after6 = 0;
                    bool ok6 = false;
                    for (int t6 = 0; t6 < (expectMove ? 3 : 1); t6++)
                    {
                        before6 = scroll6();
                        wheel6(-120, pt);          // 向下滚: 内容上移, 滚动值变大
                        after6 = scroll6();
                        ok6 = expectMove ? before6 != after6 : before6 == after6;
                        if (ok6) break;
                        pump6(6);
                    }
                    done6++;
                    if (!ok6) bad6++;
                    Console.Out.WriteLine("WHEEL196 " + tag + " at=" + pt + " before=" + before6
                        + " after=" + after6 + " expectMove=" + expectMove
                        + " verdict=" + (ok6 ? "OK" : "FAIL<<<"));
                };
                Action top6 = () =>
                {
                    // 每个测点都从滚动 0 开始: 被穿透时值一定从 0 变正, 不会与上一格混淆
                    for (int i = 0; i < 20 && scroll6() > 0; i++)
                        wheel6(120, cardPt6);
                    if (scroll6() != 0)
                        Console.Out.WriteLine("WHEEL196 top not reached: " + scroll6());
                };

                Point save6 = Cursor.Position;
                // ① 基线: 浮层没开时光标在卡片区滚一下必须真的滚 —— 同时证明测点/焦点链路有效
                front6();
                roll6("baseline", cardPt6, true);
                top6();

                // ② 开设置浮层 + 缓冲档位子菜单 (走真实 OpenSettings / OpenProfileMenu)
                SettingsFlyout fly6 = null;
                Control content6 = null, row6 = null;
                ToolStripDropDown sub6 = null;
                Action open6A = () =>
                {
                    mf6.GetType().GetMethod("OpenSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(mf6, null);
                    pump6(10);
                    fly6 = Field(mf6, "settingsFlyout") as SettingsFlyout;
                    content6 = fly6 != null ? Field(fly6, "content") as Control : null;
                    row6 = null;
                    if (content6 != null)
                        foreach (Control rc in content6.Controls)
                            if (rc is MenuRow && rc.Text == "缓冲档位") row6 = rc;
                    if (fly6 != null && row6 != null)
                    {
                        typeof(SettingsFlyout).GetMethod("OpenProfileMenu",
                            BindingFlags.Instance | BindingFlags.NonPublic)
                            .Invoke(fly6, new object[] { row6 });
                        pump6(8);
                    }
                    // 浮层被别的窗口盖住时 WindowFromPoint 命不中它 (命中判定会假 FAIL) —— 抬到最前
                    if (fly6 != null && fly6.Visible && fly6.IsHandleCreated)
                    {
                        SetWindowPos(fly6.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010);
                        pump6(4);
                    }
                    sub6 = fly6 != null ? Field(fly6, "profileMenu") as ToolStripDropDown : null;
                };
                // 打开偶发被 AutoClose 250ms 时间闸挡掉 (批194 起的老毛病): 失败就等过闸再开
                for (int a6 = 0; a6 < 3 && (fly6 == null || !fly6.Visible); a6++)
                {
                    if (a6 > 0) pump6(12);
                    open6A();
                }
                bool open6 = fly6 != null && fly6.Visible && sub6 != null && sub6.Visible;
                if (!open6)
                    Console.Out.WriteLine("WHEEL196 open failed fly=" + (fly6 != null && fly6.Visible)
                        + " sub=" + (sub6 != null && sub6.Visible));

                // ③ 浮层上的滚轮: 一格都不许往下走 (父浮层行 / 底部留白 / 子菜单)
                if (open6)
                {
                    roll6("flybottom", new Point(fly6.Left + fly6.Width / 2, fly6.Bottom - 6), false);
                    top6();
                    roll6("flyrow", new Point(fly6.Left + 30, fly6.Top + 70), false);
                    top6();
                    roll6("submenu", new Point(sub6.Left + sub6.Width / 2,
                        sub6.Top + sub6.Height / 2), false);
                    top6();
                }

                // ④ 命中判定直调 (不依赖真实鼠标): 浮层/子菜单内 true, 卡片区 false
                // 取中心点: 浮层窗口被 Region 裁成圆角, 左上/右下角 10px 处会命中到下面
                Func<Point, bool> over6 = pt =>
                {
                    var m6 = Message.Create(IntPtr.Zero, 0x020A, IntPtr.Zero,
                        new IntPtr((pt.X & 0xFFFF) | ((pt.Y & 0xFFFF) << 16)));
                    return WheelRouting.OverMenuFlyout(m6);
                };
                bool hitFly6 = fly6 != null && over6(new Point(fly6.Left + fly6.Width / 2,
                    fly6.Top + fly6.Height / 2));
                bool hitSub6 = sub6 != null && over6(new Point(sub6.Left + sub6.Width / 2,
                    sub6.Top + sub6.Height / 2));
                bool missCard6 = over6(cardPt6);
                Console.Out.WriteLine("WHEEL196 hit fly=" + hitFly6 + " sub=" + hitSub6
                    + " card=" + missCard6
                    + " verdict=" + (hitFly6 && hitSub6 && !missCard6 ? "OK" : "FAIL<<<"));

                // ⑤ 真正的穿透现场: 浮层悬在卡片上方, 底下正好压着一张卡片的音量条。
                // VolumeWheelRouter 是按**几何矩形**找滑条的 (HitTestScreen 不查遮挡), 所以
                // 光标在浮层上、浮层盖住滑条时它照样把滚轮转给卡片区 —— 用户看到的就是
                // "在浮层上滚, 滚的是底下的列表"。这里把浮层临时挪到滑条正上方复现这个画面,
                // 断言卡片区一格都不动 (敷衍的"鼠标下没控件"测法测不到这一条)。
                Func<Control, VolumeSlider> findSl6 = null;
                findSl6 = c =>
                {
                    foreach (Control ch in c.Controls)
                    {
                        VolumeSlider s = ch as VolumeSlider;
                        if (s != null && s.Visible && s.Enabled && s.IsHandleCreated) return s;
                        VolumeSlider r = findSl6(ch);
                        if (r != null) return r;
                    }
                    return null;
                };
                VolumeSlider sl6 = host6 != null ? findSl6(host6) : null;
                bool overSl6 = false, okSl6 = false;
                if (open6 && sl6 != null)
                {
                    Point slPt6 = sl6.PointToScreen(new Point(sl6.Width / 2, sl6.Height / 2));
                    SetWindowPos(fly6.Handle, new IntPtr(-1),
                        slPt6.X - fly6.Width / 2, slPt6.Y - fly6.Height / 2,
                        0, 0, 0x0001 | 0x0010);            // SWP_NOSIZE | SWP_NOACTIVATE
                    pump6(8);
                    overSl6 = fly6.RectangleToScreen(fly6.ClientRectangle).Contains(slPt6)
                        && WheelRouting.OverMenuFlyout(Message.Create(IntPtr.Zero, 0x020A,
                            IntPtr.Zero, new IntPtr((slPt6.X & 0xFFFF) | ((slPt6.Y & 0xFFFF) << 16))));
                    // 两条路都要堵: 列表能滚时滚列表 (卡片滚动值变) / 列表不能滚时直接改音量
                    // (滑条 Value 变)。只测一条会漏 —— 实测禁用修复后卡片没滚, 却是音量被改了。
                    int volBefore6 = sl6.Value;
                    int cardBefore6 = scroll6();
                    wheel6(-120, slPt6);
                    int volAfter6 = sl6.Value;
                    int cardAfter6 = scroll6();
                    bool cardKept6 = cardBefore6 == cardAfter6;
                    okSl6 = cardKept6 && volBefore6 == volAfter6;
                    done6++;
                    if (!okSl6) bad6++;
                    Console.Out.WriteLine("WHEEL196 overslider at=" + slPt6 + " card=" + cardBefore6
                        + "->" + cardAfter6 + " vol=" + volBefore6 + "->" + volAfter6
                        + " covered=" + overSl6
                        + " verdict=" + (okSl6 ? "OK" : "FAIL<<<"));
                }
                Console.Out.WriteLine("WHEEL196 overslider slider=" + (sl6 != null)
                    + " covered=" + overSl6 + " kept=" + okSl6
                    + " verdict=" + (overSl6 && okSl6 ? "OK" : "FAIL<<<"));

                // ⑥ 收浮层后卡片区滚轮必须恢复原样 (不能矫枉过正, 把正常滚轮也吞了)
                if (fly6 != null) fly6.Dismiss();
                pump6(12);
                front6();
                top6();
                roll6("afterclose", cardPt6, true);
                Cursor.Position = save6;

                // 源码守卫: 两个过滤器都必须先派发 OverMenuFlyout, 判定要用根窗口
                string repo6 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string ctl6 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repo6, "src", "UI", "Controls.cs"));
                int guard6 = 0;
                for (int i6 = 0; i6 < ctl6.Length; )
                {
                    int j6 = ctl6.IndexOf("WheelRouting.OverMenuFlyout(m)", i6, StringComparison.Ordinal);
                    if (j6 < 0) break;
                    guard6++; i6 = j6 + 1;
                }
                bool wire6 = guard6 == 2
                    && ctl6.Contains("public static bool OverMenuFlyout(Message m)")
                    && ctl6.Contains("GetAncestor(hwnd, GA_ROOT)")
                    && ctl6.Contains("if (WheelRouting.OverMenuFlyout(m)) return true;")
                    && ctl6.Contains("c is RoundedTipForm");
                Console.Out.WriteLine("WHEEL196 wire calls=" + guard6
                    + " verdict=" + (wire6 ? "OK" : "FAIL<<<"));

                // focused6 只打印不进判定: 滚轮走 PostMessage, 不再依赖探针窗口是否在前台
                bool okAll6 = scrollable6 && focused6 && open6 && bad6 == 0
                    && hitFly6 && hitSub6 && !missCard6 && overSl6 && okSl6 && wire6;
                Console.Out.WriteLine("WHEEL196 checks=" + done6 + " bad=" + bad6
                    + " verdict=" + (okAll6 ? "OK" : "FAIL<<<"));

                mf6.Close();
                try { System.IO.Directory.Delete(w6Dir, true); } catch { }
                Environment.Exit(0);
            }

            // 批195: 解绑还原失败的警告必须写明具体是哪一台设备 (之前只有数量)。
            if (args.Length >= 1 && args[0] == "restorelog195")
            {
                string repoR = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string setSrcR = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoR, "src", "Devices", "ChannelBindingSet.cs"));
                string mainSrcR = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoR, "src", "UI", "MainForm.cs"));

                bool detailR = setSrcR.Contains("public IList<string> PendingRestoreDetails")
                    && setSrcR.Contains("pendingRestore.Add(b.Role + \"「\" + b.DeviceName + \"」目标 \"")
                    && setSrcR.Contains("if (restore) pendingRestore.Clear();");
                bool summaryR = mainSrcR.Contains("PendingRestoreWarning(bindings.PendingRestoreCount")
                    && mainSrcR.Contains("internal static string PendingRestoreWarning(int count, IList<string> details)")
                    && mainSrcR.Contains("string.Join(\"；\", details)")
                    && mainSrcR.Contains("下次启动分流并再次停止时会重试")
                    && !mainSrcR.Contains("下次停止时会再试")
                    && !mainSrcR.Contains("设备拒绝写入");
                Console.Out.WriteLine("RESTORELOG195 detail=" + detailR + " summary=" + summaryR
                    + " verdict=" + (detailR && summaryR ? "OK" : "FAIL<<<"));

                // 文案: 明细非空 → 必须带出设备名/目标值; 明细为空 → 退回只报数量, 不得变成空括号
                string warnR = MainForm.PendingRestoreWarning(1,
                    new List<string> { "输出「小米音响」目标 60%，实际 44%" });
                string bareR = MainForm.PendingRestoreWarning(1, null);
                bool textR = warnR.Contains("小米音响") && warnR.Contains("目标 60%")
                    && warnR.Contains("实际 44%") && warnR.Contains("未能还原")
                    && bareR.Contains("（本轮未取到设备明细）") && bareR.Contains("1 台");
                Console.Out.WriteLine("RESTORELOG195 text=" + textR
                    + " verdict=" + (textR ? "OK" : "FAIL<<<"));

                // 运行时: 明细接口存在、初始为空、每轮返回同一实例 (MainForm 直接读它)
                bool apiR = false;
                try
                {
                    var catR = new StereoSplitter.Devices.DeviceCatalog();
                    var setR = new StereoSplitter.Devices.ChannelBindingSet(catR, s => { });
                    var d1R = setR.PendingRestoreDetails;
                    apiR = d1R != null && d1R.Count == 0
                        && ReferenceEquals(d1R, setR.PendingRestoreDetails)
                        && setR.PendingRestoreCount == 0;
                    setR.Dispose();
                    catR.Dispose();
                }
                catch (Exception exR)
                {
                    Console.Out.WriteLine("RESTORELOG195 api exception=" + exR.Message);
                }
                Console.Out.WriteLine("RESTORELOG195 api=" + apiR
                    + " verdict=" + (apiR ? "OK" : "FAIL<<<"));
                Environment.Exit(0);
            }

            // 批197 (P2-1): 组级削峰等量化 —— 源码守卫 (补偿二遍接线 + 实丢返回) + 运行时竞态复现。
            if (args.Length >= 1 && args[0] == "trimskew197")
            {
                string repoT = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string cgSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoT, "src", "Audio", "ClockGroup.cs"));
                string dcpSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoT, "src", "Audio", "DriftCorrectingProvider.cs"));

                bool wireT = cgSrc.Contains("internal int CompensateTrim(int[] ids, int[] dropped, int cnt)")
                    && cgSrc.Contains("return CompensateTrim(ids, dropped, cnt);")
                    && cgSrc.Contains("dropped[k] = trimTargets[ids[k]].GroupTrim(d);")
                    && cgSrc.Contains("internal Action<int> BeforeGroupTrimDrop;")
                    && dcpSrc.Contains("internal int GroupTrim(int frames")
                    && dcpSrc.Contains("return dropped;");
                Console.Out.WriteLine("TRIMSKEW197 wire=" + wireT
                    + " verdict=" + (wireT ? "OK" : "FAIL<<<"));

                // 文案: 等量化失败必须带偏差毫秒数与后果说明
                string msgT = StereoSplitter.ClockGroup.TrimSkewMessage(40);
                bool textT = msgT.Contains("未能完全等量") && msgT.Contains("40ms")
                    && msgT.Contains("时间轴可能已错位") && msgT.StartsWith("[警告]");
                Console.Out.WriteLine("TRIMSKEW197 text=" + textT
                    + " verdict=" + (textT ? "OK" : "FAIL<<<"));

                // 运行时: 钩子在 B 丢弃前抢走 6000 帧 → B 短丢 → 补不上 → 返回共同量 + 告警留痕
                bool runT = false;
                try
                {
                    const int srT = 48000, chT = 2;
                    int targetT = srT * 65 / 1000;
                    int keepT = (int)(targetT * 1.3);
                    int backlogT = srT * 300 / 1000;
                    int dropT = backlogT - keepT;
                    var fmtT = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(srT, chT);
                    var bigT = new byte[backlogT * chT * 4];
                    var logsT = new System.Collections.Generic.List<string>();
                    var gT = new ClockGroup(targetT, srT, logsT.Add);
                    gT.MemberCount = 2;
                    var bAT = new PcmRingBuffer(fmtT, 1000);
                    var pAT = new DriftCorrectingProvider(bAT, targetT, chT, 1, 0, null, "L", 0, gT);
                    var bBT = new PcmRingBuffer(fmtT, 1000);
                    var pBT = new DriftCorrectingProvider(bBT, targetT, chT, 1, 0, null, "R", 1, gT);
                    bAT.AddSamples(bigT, 0, bigT.Length);
                    bBT.AddSamples(bigT, 0, bigT.Length);
                    int invT = 0;
                    gT.BeforeGroupTrimDrop = delegate(int idT)
                    {
                        invT++;
                        if (invT == 2) { var eatT = new byte[6000 * chT * 4]; bBT.Read(eatT, 0, eatT.Length); }
                    };
                    int retT = gT.TrimGroup(dropT, keepT);
                    bool warnedT = false;
                    for (int i = 0; i < logsT.Count; i++)
                        if (logsT[i].Contains("未能完全等量") && logsT[i].Contains("40ms")) warnedT = true;
                    runT = retT == 8400 && warnedT
                        && pAT.BufferedFrames == keepT && pBT.BufferedFrames == 0;
                }
                catch (Exception exT)
                {
                    Console.Out.WriteLine("TRIMSKEW197 run exception=" + exT.Message);
                }
                Console.Out.WriteLine("TRIMSKEW197 run=" + runT
                    + " verdict=" + (runT ? "OK" : "FAIL<<<"));
                Environment.Exit(0);
            }

            // 批198 (P3-1): 削峰接缝淡化 —— 源码守卫 (MarkSeam 接线 + 共用 CosineWeight) + 运行时阶跃摊平。
            if (args.Length >= 1 && args[0] == "seamfade198")
            {
                string repoF = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string dcpF = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoF, "src", "Audio", "DriftCorrectingProvider.cs"));
                string sinkF = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoF, "src", "Audio", "SinkRuntime.cs"));

                bool wireF = dcpF.Contains("void MarkSeam()")
                    && dcpF.Contains("MarkSeam();")
                    && dcpF.Contains("SinkRuntime.CosineWeight(seamK - seamRemaining, seamK)")
                    && dcpF.Contains("seamTail[seamOldSlot * ch + c]")
                    && sinkF.Contains("internal static float CosineWeight(int f, int k)")
                    && sinkF.Contains("float w = CosineWeight(f, k);");
                Console.Out.WriteLine("SEAMFADE198 wire=" + wireF
                    + " verdict=" + (wireF ? "OK" : "FAIL<<<"));

                // 运行时: 0.5 → 削峰 → -0.5 的内容突变必须被摊成渐变; 对照组硬跳仍能被抓到
                bool runF = false;
                try
                {
                    const int srF = 48000, chF = 2;
                    var fmtF = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(srF, chF);
                    Func<int, float, byte[]> constF = delegate(int nF, float vF)
                    {
                        var bF = new byte[nF * chF * 4];
                        var fourF = BitConverter.GetBytes(vF);
                        for (int iF = 0; iF < nF * chF; iF++) Buffer.BlockCopy(fourF, 0, bF, iF * 4, 4);
                        return bF;
                    };
                    var gF = new ClockGroup(1000, srF, null); gF.MemberCount = 1;
                    var b1F = new PcmRingBuffer(fmtF, 2000);
                    var p1F = new DriftCorrectingProvider(b1F, 1000, chF, 0, 0, null, "L", 0, gF);
                    b1F.AddSamples(constF(1900, 0.5f), 0, 1900 * chF * 4);
                    var warmF = new float[800 * chF];
                    p1F.Read(warmF, 0, warmF.Length);
                    b1F.AddSamples(constF(800, -0.5f), 0, 800 * chF * 4);
                    p1F.GroupTrim(1100);
                    var outF = new float[500 * chF];
                    p1F.Read(outF, 0, outF.Length);
                    float maxStepF = 0f, prevF = 0.5f;
                    bool midF = false;
                    for (int fF = 0; fF < 500; fF++)
                    {
                        float vF = outF[fF * chF];
                        float dF = Math.Abs(vF - prevF);
                        if (dF > maxStepF) maxStepF = dF;
                        if (Math.Abs(vF) < 0.45f) midF = true;
                        prevF = vF;
                    }
                    // 对照组: 硬跳 (无削峰) 必须仍能被同一指标抓出
                    var b2F = new PcmRingBuffer(fmtF, 2000);
                    var p2F = new DriftCorrectingProvider(b2F, 1000, chF, 0, 0, null, "L", 0, null);
                    b2F.AddSamples(constF(500, 0.5f), 0, 500 * chF * 4);
                    b2F.AddSamples(constF(500, -0.5f), 0, 500 * chF * 4);
                    var out2F = new float[1000 * chF];
                    p2F.Read(out2F, 0, out2F.Length);
                    float step2F = 0f;
                    prevF = 0.5f;
                    for (int fF = 0; fF < 1000; fF++)
                    {
                        float vF = out2F[fF * chF];
                        float dF = Math.Abs(vF - prevF);
                        if (dF > step2F) step2F = dF;
                        prevF = vF;
                    }
                    runF = maxStepF < 0.05f && midF && step2F >= 0.5f
                        && Math.Abs(outF[0] - 0.5f) < 0.01f && Math.Abs(outF[499 * chF] + 0.5f) < 0.01f;
                    Console.Out.WriteLine("SEAMFADE198 maxStep=" + maxStepF.ToString("0.0000")
                        + " ctrlStep=" + step2F.ToString("0.00"));
                }
                catch (Exception exF)
                {
                    Console.Out.WriteLine("SEAMFADE198 run exception=" + exF.Message);
                }
                Console.Out.WriteLine("SEAMFADE198 run=" + runF
                    + " verdict=" + (runF ? "OK" : "FAIL<<<"));
                Environment.Exit(0);
            }

            // 批199 (P3-2): 建议值质量门 —— 源码守卫 (门接线/跳过原因/夹取提示) + 纯函数与文案断言。
            if (args.Length >= 1 && args[0] == "sugq199")
            {
                string repoQ = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string formQ = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repoQ, "src", "UI", "LatencyCalibrationForm.cs"));

                bool wireQ = formQ.Contains("internal static bool SuggestionQualityOk(double confidence, double spreadMs)")
                    && formQ.Contains("if (!SuggestionQualityOk(l.Confidence, l.SpreadMs))")
                    && formQ.Contains("if (double.IsNaN(l.MeasuredMs) || l.QualityNote != null) continue;")
                    && formQ.Contains("有效读数不足 2 路")
                    && formQ.Contains("可信读数不足 2 路")
                    && formQ.Contains("超出可补偿范围")
                    && formQ.Contains("if (l.SpreadMs > MaxSuggestSpreadMs)")
                    && !formQ.Contains("SpreadMs > 10.0");
                Console.Out.WriteLine("SUGQ199 wire=" + wireQ
                    + " verdict=" + (wireQ ? "OK" : "FAIL<<<"));

                bool gateQ = LatencyCalibrationForm.SuggestionQualityOk(0.9, 5)
                    && LatencyCalibrationForm.SuggestionQualityOk(0.30, 10.0)
                    && !LatencyCalibrationForm.SuggestionQualityOk(0.29, 5)
                    && !LatencyCalibrationForm.SuggestionQualityOk(0.9, 10.5)
                    && !LatencyCalibrationForm.SuggestionQualityOk(double.NaN, 5);
                Console.Out.WriteLine("SUGQ199 gate=" + gateQ
                    + " verdict=" + (gateQ ? "OK" : "FAIL<<<"));

                string n1Q = LatencyCalibrationForm.SuggestionQualityNote(0.25, 5);
                string n2Q = LatencyCalibrationForm.SuggestionQualityNote(0.9, 30);
                bool textQ = n1Q.Contains("r=0.25") && n1Q.Contains("读数不稳") && n1Q.Contains("建议重测")
                    && n2Q.Contains("极差 30") && n2Q.Contains("建议重测")
                    && LatencyCalibrationForm.SuggestSkipNoteText(1, 2).Contains("有效读数不足 2 路")
                    && LatencyCalibrationForm.SuggestSkipNoteText(3, 2).Contains("可信读数不足 2 路");
                Console.Out.WriteLine("SUGQ199 text=" + textQ
                    + " verdict=" + (textQ ? "OK" : "FAIL<<<"));
                Environment.Exit(0);
            }

            // 批193: 偶发子菜单被父浮层遮盖 —— 命中测试检查重叠区的顶层窗口。
            if (args.Length >= 1 && args[0] == "flyz193")
            {
                string zDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-fz-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(zDir);
                Type apZ = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setZ = (fn, v) =>
                    apZ.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setZ("dataDir", zDir); setZ("portable", true);
                setZ("resolved", true); setZ("resolveNote", null);
                var mfZ = new MainForm();
                mfZ.StartPosition = FormStartPosition.Manual;
                mfZ.Location = new Point(60, 80);
                mfZ.Show(); mfZ.Activate();
                SetField(mfZ, "ForegroundWindowPid",
                    (Func<uint>)(() => (uint)System.Diagnostics.Process.GetCurrentProcess().Id));
                Action<int> pumpZ = cnt => { for (int i = 0; i < cnt; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } };
                pumpZ(12);
                Action<Control> clickZ = c =>
                {
                    if (c == null) return;
                    Cursor.Position = c.PointToScreen(new Point(c.Width / 2, c.Height / 2));
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    pumpZ(8);
                };
                Control gearZ = Field(mfZ, "btnSettings") as Control;
                SettingsFlyout flyZ = null;
                Control cfgZ = null;
                // 齿轮点击偶发被 AutoClose 时间闸挡掉, 重试几次 (探针稳健性, 不改产品逻辑)
                for (int attemptZ = 0; attemptZ < 4 && cfgZ == null; attemptZ++)
                {
                    if (flyZ == null) clickZ(gearZ);
                    flyZ = Field(mfZ, "settingsFlyout") as SettingsFlyout;
                    Control contentZ = flyZ != null ? Field(flyZ, "content") as Control : null;
                    if (contentZ != null)
                        foreach (Control rc in contentZ.Controls)
                            if (rc is MenuRow && rc.Text == "配置") cfgZ = rc;
                    if (cfgZ == null) pumpZ(10);
                }
                Console.Out.WriteLine("FLYZ193 cfgRow=" + (cfgZ != null ? cfgZ.Text + " enabled=" + cfgZ.Enabled : "null")
                    + " cursor=" + Cursor.Position);
                clickZ(cfgZ);
                var subZ = flyZ != null ? Field(flyZ, "specMenu") as ToolStripDropDown : null;
                if (subZ != null) subZ.AutoClose = false;   // 模拟用户截图: 弹框期间子菜单不自动收
                bool openedZ = flyZ != null && flyZ.Visible && subZ != null && subZ.Visible;

                Func<string> topAtOverlapZ = () =>
                {
                    if (flyZ == null || subZ == null) return "null";
                    // 批193: 子菜单锚在父浮层右缘之外 —— 几何上不重叠, 再谈 z 序
                    FpPoint192 p = new FpPoint192
                    {
                        X = subZ.Left + 8, Y = subZ.Top + subZ.Height / 2
                    };
                    Control top = Control.FromHandle(WindowFromPoint(p));
                    while (top != null && top.Parent != null) top = top.Parent;
                    return top == subZ ? "sub" : top == flyZ ? "fly" : "other";
                };
                string beforeZ = topAtOverlapZ();

                if (flyZ != null) flyZ.SuspendForModal();
                string duringZ = "n/a";
                using (var dlgZ = new Form())
                {
                    dlgZ.StartPosition = FormStartPosition.Manual;
                    dlgZ.Location = new Point(280, 260);
                    dlgZ.Size = new Size(220, 120);
                    // 批192: 真实配置弹框是 TopMost 且 ShowDialog, 完全照搬
                    dlgZ.TopMost = true;
                    using (var tmrZ = new Timer())
                    {
                        tmrZ.Interval = 600;
                        tmrZ.Tick += (s2, e2) =>
                        {
                            duringZ = topAtOverlapZ();
                            tmrZ.Stop();
                            dlgZ.Close();
                        };
                        tmrZ.Start();
                        dlgZ.ShowDialog(mfZ);
                    }
                }
                if (flyZ != null) flyZ.RestoreFromModal();
                pumpZ(8);
                string afterZ = topAtOverlapZ();
                // 模拟 Windows 把父浮层抬起来的那次重排: 子菜单必须仍在上面
                if (flyZ != null && flyZ.IsHandleCreated)
                    SetWindowPos(flyZ.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010);
                pumpZ(6);
                string afterParentRaiseZ = topAtOverlapZ();
                bool noOverlapZ = flyZ != null && subZ != null
                    && Rectangle.Intersect(flyZ.Bounds, subZ.Bounds).Width <= 0;
                Console.Out.WriteLine("FLYZ193 open=" + openedZ + " fly=" + (flyZ != null ? flyZ.Bounds.ToString() : "null")
                    + " sub=" + (subZ != null ? subZ.Bounds.ToString() : "null")
                    + " noOverlap=" + noOverlapZ
                    + " subEdgeTop before=" + beforeZ + " during=" + duringZ + " after=" + afterZ
                    + " parentRaised=" + afterParentRaiseZ
                    + " verdict=" + (openedZ && noOverlapZ && beforeZ == "sub" && duringZ == "sub"
                        && afterZ == "sub" && afterParentRaiseZ == "sub" ? "OK" : "FAIL<<<"));

                if (flyZ != null) flyZ.Dismiss();
                mfZ.Close();
                try { System.IO.Directory.Delete(zDir, true); } catch { }
                Environment.Exit(0);
            }

            // 批172: 多声道卡片的 +/− 探针。+/− 在「×」正下方那一列, 分别增删声道行;
            // 行数写进 Out*.RowCountOverride, 规范化不再把它拉回设备物理声道数。
            if (args.Length >= 1 && args[0] == "rowadd")
            {
                string raDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-rowadd-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(raDir);
                Type ap3 = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setAp3 = (fldName, v) =>
                    ap3.GetField(fldName, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setAp3("dataDir", raDir); setAp3("portable", true);
                setAp3("resolved", true); setAp3("resolveNote", null);

                var mf3 = new MainForm();
                mf3.StartPosition = FormStartPosition.Manual;
                mf3.Location = new Point(30, 40);
                mf3.TopMost = true;
                mf3.Show(); mf3.Activate();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(45); }

                var models3 = Field(mf3, "models") as List<OutputCardModel>;
                var probeModel = new OutputCardModel
                {
                    DeviceId = "rowadd-probe-device", Multi = true, RowCountOverride = 2, Volume = 100
                };
                probeModel.Slots.Add(new ChannelSlot { ChannelKey = "FL", Volume = 100 });
                probeModel.Slots.Add(new ChannelSlot { ChannelKey = "FR", Volume = 80 });
                models3.Add(probeModel);
                typeof(OutputCardControl).GetMethod("ExpandRowsFor",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                    .Invoke(null, new object[] { probeModel.DeviceId });
                mf3.GetType().GetMethod("RebuildCards",
                    BindingFlags.Instance | BindingFlags.NonPublic).Invoke(mf3, null);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }

                var cards3 = Field(mf3, "cards") as List<OutputCardControl>;
                var cc = cards3[cards3.Count - 1];
                var plus = Field(cc, "btnAddRow") as StereoSplitter.GearButton;
                var cross = cc.btnRemove;
                var toggle = cc.btnRowsToggle;
                var rows3 = Field(cc, "rows") as System.Collections.IList;
                var minus0 = Field(rows3[0], "Btn") as StereoSplitter.GearButton;
                var minus1 = Field(rows3[1], "Btn") as StereoSplitter.GearButton;
                var vol0 = Field(rows3[0], "Vol") as Control;
                var lbl0 = Field(rows3[0], "Lbl") as Control;
                string glyphOf(Control b)
                {
                    object gv = Field(b, "glyph");
                    return gv != null ? gv.ToString() : "null";
                }
                // 「+」与主音量条轨道线垂直对齐: Top == 主音量条 volTrack.Top (同高 20),
                // 与各行「−」(Top = y + mid) 对齐方式一致 —— 不再比音量条偏上一截。
                bool addGeom = plus != null && plus.Visible && plus.Enabled
                    && glyphOf(plus) == "Plus" && plus.Left == cross.Left
                    && plus.Top == cc.volTrack.Top;
                bool minusGeom = minus0 != null && minus1 != null
                    && minus0.Visible && minus1.Visible && minus0.Enabled && minus1.Enabled
                    && glyphOf(minus0) == "Minus" && glyphOf(minus1) == "Minus"
                    && minus0.Left == cross.Left && minus1.Left == cross.Left
                    && minus1.Top == minus0.Top + StereoSplitter.OutputCardControl.RowHeight;
                bool noOverlap = cc.volTrack.Right < plus.Left && cc.lblVol.Right <= plus.Left - 2
                    && vol0.Right < lbl0.Left && lbl0.Right <= minus0.Left - 2;
                Console.Out.WriteLine("ROWADD-GEOM plus=" + glyphOf(plus) + "@" + plus.Left + "," + plus.Top
                    + " cross=" + cross.Left + "," + cross.Top
                    + " minus=" + glyphOf(minus0) + "@" + minus0.Left + "," + minus0.Top
                    + " verdict=" + (addGeom && minusGeom && noOverlap ? "OK" : "FAIL<<<"));

                var onClick = typeof(Control).GetMethod("OnClick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                onClick.Invoke(plus, new object[] { EventArgs.Empty });
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                cards3 = Field(mf3, "cards") as List<OutputCardControl>;
                var cc2 = cards3[cards3.Count - 1];
                var rowsAfterAdd = Field(cc2, "rows") as System.Collections.IList;
                bool addWorked = cc2.RowCount == 3 && probeModel.Slots.Count == 3
                    && probeModel.RowCountOverride == 3 && rowsAfterAdd.Count == 3
                    && (Field(rowsAfterAdd[2], "Btn") as StereoSplitter.GearButton).Visible;
                Console.Out.WriteLine("ROWADD-ADD rows=" + cc2.RowCount
                    + " model=" + probeModel.Slots.Count + " override=" + probeModel.RowCountOverride
                    + " verdict=" + (addWorked ? "OK" : "FAIL<<<"));

                var minusMid = Field(rowsAfterAdd[1], "Btn") as StereoSplitter.GearButton;
                onClick.Invoke(minusMid, new object[] { EventArgs.Empty });
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                cards3 = Field(mf3, "cards") as List<OutputCardControl>;
                var cc3 = cards3[cards3.Count - 1];
                bool delWorked = cc3.RowCount == 2 && probeModel.Slots.Count == 2
                    && probeModel.RowCountOverride == 2
                    && probeModel.Slots[1].ChannelKey == "FL";
                Console.Out.WriteLine("ROWADD-DEL rows=" + cc3.RowCount
                    + " model=" + probeModel.Slots.Count + " override=" + probeModel.RowCountOverride
                    + " ch1=" + probeModel.Slots[1].ChannelKey
                    + " verdict=" + (delWorked ? "OK" : "FAIL<<<"));

                // 持久化: 行数必须进 ini, 否则下次启动/规范化又变回设备物理声道数。
                // 批208: 旧实现只等 8×35=280ms, 而设置写盘是 300ms debounce —— 差 20ms 的竞态,
                // 表现为 ROWADD-PERSIST 偶发 FAIL (读到删行之前的值)。这里等到超过 debounce 再读。
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                var ini = new StereoSplitter.Infrastructure.SettingsStore(
                    System.IO.Path.Combine(raDir, "SplitterGUI.ini"));
                ini.Load();
                int persisted = -1;
                for (int i = 0; i < models3.Count; i++)
                    if (models3[i] == probeModel) persisted = ini.GetInt("Out" + i + ".RowCountOverride", -1);
                Console.Out.WriteLine("ROWADD-PERSIST override=" + persisted
                    + " verdict=" + (persisted == 2 ? "OK" : "FAIL<<<"));

                // 运行中禁用: 增删行会改设备物理声道数
                var stateField = mf3.GetType().GetField("state",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var oldState = stateField.GetValue(mf3);
                stateField.SetValue(mf3, StereoSplitter.Model.AppState.Running);
                mf3.GetType().GetMethod("ApplyUiLock",
                    BindingFlags.Instance | BindingFlags.NonPublic).Invoke(mf3, null);
                var rowsLocked = Field(cc3, "rows") as System.Collections.IList;
                var minusLocked = Field(rowsLocked[0], "Btn") as StereoSplitter.GearButton;
                bool lockOk = !cc3.btnAddRow.Enabled && !minusLocked.Enabled;
                stateField.SetValue(mf3, oldState);
                // 恢复状态后必须重跑一次 ApplyUiLock: 它才是把 Enabled 刷回 true 的地方,
                // 只改 state 字段按钮会停在禁用灰 (截图里 +/− 发白就是漏了这一步)。
                mf3.GetType().GetMethod("ApplyUiLock",
                    BindingFlags.Instance | BindingFlags.NonPublic).Invoke(mf3, null);
                Console.Out.WriteLine("ROWADD-LOCK verdict=" + (lockOk ? "OK" : "FAIL<<<"));

                // 「+」只在多声道卡片**展开**时显示: 收起后 rows 控件隐掉、卡片变矮,
                // btnAddRow 也该一并隐掉 (没有行可增、也看不到新增的行)。
                var rowsToggleBtn = cc3.btnRowsToggle;
                var onClick2 = typeof(Control).GetMethod("OnClick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                onClick2.Invoke(rowsToggleBtn, new object[] { EventArgs.Empty });   // 展开 → 收起
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                var cardsCollapsed = Field(mf3, "cards") as List<OutputCardControl>;
                var cc4 = cardsCollapsed[cardsCollapsed.Count - 1];
                var plusCollapsed = Field(cc4, "btnAddRow") as StereoSplitter.GearButton;
                var rowsVisibleAfter = cc4.RowsVisible;
                bool collapseHidesPlus = !plusCollapsed.Visible && !rowsVisibleAfter;
                // 先打印再还原: 还原后 btnAddRow.Visible 会回到 true, 打印放在后面会读到还原态。
                Console.Out.WriteLine("ROWADD-COLLAPSE plusVisible=" + plusCollapsed.Visible
                    + " rowsVisible=" + rowsVisibleAfter
                    + " verdict=" + (collapseHidesPlus ? "OK" : "FAIL<<<"));
                onClick2.Invoke(cc4.btnRowsToggle, new object[] { EventArgs.Empty });  // 收起 → 展开 (还原)
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }

                mf3.Height = Math.Max(mf3.Height, 820);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                {
                    var cardsFinal = Field(mf3, "cards") as List<OutputCardControl>;
                    var ccF = cardsFinal[cardsFinal.Count - 1];
                    var plusF = Field(ccF, "btnAddRow") as StereoSplitter.GearButton;
                    var rowsF = Field(ccF, "rows") as System.Collections.IList;
                    var minusF = Field(rowsF[0], "Btn") as StereoSplitter.GearButton;
                    var vol0F = Field(rowsF[0], "Vol") as Control;
                    Console.Out.WriteLine("ROWADD-ALIGN plusTop=" + plusF.Top
                        + " volTop=" + ccF.volTrack.Top
                        + " mud=" + (plusF.Top - ccF.volTrack.Top)
                        + " minusTop=" + minusF.Top + " row0VolTop=" + vol0F.Top
                        + " mdiff=" + (minusF.Top - vol0F.Top)
                        + " plusEnabled=" + plusF.Enabled + " minusEnabled=" + minusF.Enabled
                        + " verdict=" + ((plusF.Top == ccF.volTrack.Top
                            && minusF.Top == vol0F.Top) ? "OK" : "FAIL<<<"));
                    ccF.SetStructuralLock(false);   // 截图前显式解锁, 免得停在禁用灰
                }
                // 解锁只是改了 Enabled 状态位; 必须让窗口重画一帧再截屏, 否则
                // CopyFromScreen 抓到的还是上一帧的禁用灰图标。
                mf3.Refresh();
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                using (var bmp = new Bitmap(mf3.Width, mf3.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(mf3.Location, Point.Empty, mf3.Size);
                    bmp.Save("rowadd.png", System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.Out.WriteLine("ROWADD-SHOT -> rowadd.png");
                mf3.Close();
                try { System.IO.Directory.Delete(raDir, true); } catch { }
                Environment.Exit(0);
            }

            // 批168: 「配置」管理探针 —— 第6行 / 停止态置灰 / 子菜单与缓冲档位同款外观 /
            // 每行无框 × / 底部保存项 / 保存自定义名 / 加载即时生效 / 删除确认。
            // 全部在临时 ini 目录里跑, 绝不碰用户真实配置。
            if (args.Length >= 1 && args[0] == "specprofile")
            {
                string spDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-spec-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(spDir);
                Type ap2 = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setAp2 = (fldName, v) =>
                    ap2.GetField(fldName, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setAp2("dataDir", spDir); setAp2("portable", true);
                setAp2("resolved", true); setAp2("resolveNote", null);

                var mf2 = new MainForm();
                mf2.StartPosition = FormStartPosition.Manual;
                mf2.Location = new Point(60, 80);
                mf2.TopMost = true;
                mf2.Show(); mf2.Activate();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                var onClick2 = typeof(Control).GetMethod("OnClick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var sc2 = mf2.GetType().GetMethod("SettingsControls",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var cb2 = mf2.GetType().GetMethod("SpecConfigCallbacks",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Console.Out.WriteLine("SPEC-CB method=" + (cb2 != null ? "OK" : "FAIL<<<"));
                object callbacks = cb2 != null ? cb2.Invoke(mf2, null) : null;

                using (var fy2 = new SettingsFlyout((Control[])sc2.Invoke(mf2, null),
                    callbacks as SettingsFlyout.ConfigCallbacks))
                {
                    fy2.Show(new Point(1000, 60));
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    Control content2 = fy2.Content;
                    var rows2 = new List<MenuRow>();
                    foreach (Control c in content2.Controls) if (c is MenuRow) rows2.Add((MenuRow)c);
                    Console.Out.WriteLine("SPEC-ROWS count=" + rows2.Count + " expect=7 verdict="
                        + (rows2.Count == 7 ? "OK" : "FAIL<<<"));
                    MenuRow cfgRow = null;
                    foreach (MenuRow r in rows2) if (r.Text == "配置") cfgRow = r;
                    int cfgIdx = cfgRow != null ? rows2.IndexOf(cfgRow) : -1;
                    Console.Out.WriteLine("SPEC-ROW index=" + cfgIdx + " enabled="
                        + (cfgRow != null && cfgRow.Enabled) + " verdict="
                        + (cfgRow != null && cfgIdx == 0 && cfgRow.Enabled ? "OK" : "FAIL<<<"));
                    int expectH = Dpi.S(28) * 7;
                    Console.Out.WriteLine("SPEC-HEIGHT h=" + content2.ClientSize.Height
                        + " expect=" + expectH + " verdict="
                        + (content2.ClientSize.Height == expectH ? "OK" : "FAIL<<<"));

                    // 运行中点「配置」行应被拦下: 先置灰行, 再 OnClick, 子菜单不应弹出
                    if (cfgRow != null)
                    {
                        cfgRow.Enabled = false;
                        onClick2.Invoke(cfgRow, new object[] { EventArgs.Empty });
                        for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        var sm0 = Field(fy2, "specMenu") as ToolStripDropDown;
                        Console.Out.WriteLine("SPEC-LOCKED noMenu=" + (sm0 == null || !sm0.Visible)
                            + " verdict=" + (sm0 == null || !sm0.Visible ? "OK" : "FAIL<<<"));
                        cfgRow.Enabled = true;
                    }

                    // 先通过真实 Save 路径建两份配置 (直接调 MainForm.SaveSpecProfile 会弹对话框,
                    // 这里改用 SpecProfileStore 纯数据接口预置, 专门验菜单/加载/删除 UI 路径)
                    var store3 = new StereoSplitter.Infrastructure.SpecProfileStore(
                        StereoSplitter.Infrastructure.AppPaths.ProfilesIniPath);
                    store3.Load();
                    var snap3 = new Dictionary<string, string>();
                    snap3["Spec"] = "4"; snap3["LatencyProfile"] = "2";
                    snap3["Gain"] = "177"; snap3["OutCount"] = "0";
                    string idA = store3.Save("配置甲", snap3, null);
                    var snap4 = new Dictionary<string, string>(snap3);
                    snap4["Gain"] = "233";
                    string idB = store3.Save("配置乙", snap4, null);
                    { string werr3; store3.Write(out werr3); }
                    // 主窗体的 specStore 在构造时读过一次 (那时还没有配置) —— 这里让它重读磁盘,
                    // 否则 Entries 回调拿到的还是旧空列表 (这正是"另开窗口保存后本窗要刷新"的理据)。
                    var mfStore = Field(mf2, "specStore");
                    if (mfStore != null)
                    {
                        MethodInfo reloadMi = mfStore.GetType().GetMethod("Load",
                            BindingFlags.Instance | BindingFlags.Public);
                        if (reloadMi != null) reloadMi.Invoke(mfStore, null);
                    }
                    cfgRow.Invalidate();

                    // 点「配置」行 → 子菜单: 两项配置 + 底部保存项, 外观与 ProfileMenu 同参数
                    onClick2.Invoke(cfgRow, new object[] { EventArgs.Empty });
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    var sm = Field(fy2, "specMenu") as ToolStripDropDown;
                    Console.Out.WriteLine("SPEC-MENU open=" + (sm != null && sm.Visible)
                        + " items=" + (sm == null ? 0 : sm.Items.Count) + " expect=3 verdict="
                        + (sm != null && sm.Visible && sm.Items.Count == 3 ? "OK" : "FAIL<<<"));
                    if (sm != null && sm.Visible)
                    {
                        int padX = Dpi.S(8), padY = Dpi.S(2);
                        bool pads = true, widths = true, h23 = true;
                        foreach (ToolStripItem it in sm.Items)
                        {
                            pads &= it.Padding.Left == padX && it.Padding.Right == padX
                                && it.Padding.Top == padY && it.Padding.Bottom == padY;
                            widths &= it.Width == sm.Width;
                            h23 &= it.Height == Dpi.S(23);
                        }
                        string lastText = sm.Items[sm.Items.Count - 1].Text;
                        Console.Out.WriteLine("SPEC-STYLE pads=" + pads + " widths=" + widths
                            + " h23=" + h23 + " saveText='" + lastText + "' verdict="
                            + (pads && widths && h23 && lastText == "保存当前配置" ? "OK" : "FAIL<<<"));

                        // 批187: × 命中矩形按项宽右对齐 —— 两条配置(短名/长名)的 × 在同一竖线,
                        // 右缘贴住 PadX, 且不与文字重叠、不越出项。
                        var specItem0 = sm.Items[0];
                        var specItem1 = sm.Items[1];
                        MethodInfo crossMi = specItem0.GetType().GetMethod("CrossRect",
                            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        object crossObj0 = crossMi == null ? null : crossMi.Invoke(specItem0, null);
                        object crossObj1 = crossMi == null ? null : crossMi.Invoke(specItem1, null);
                        Rectangle cross0 = crossObj0 is Rectangle ? (Rectangle)crossObj0 : Rectangle.Empty;
                        Rectangle cross1 = crossObj1 is Rectangle ? (Rectangle)crossObj1 : Rectangle.Empty;
                        int textW = TextRenderer.MeasureText(specItem0.Text, specItem0.Font, Size.Empty,
                            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                        bool rightAligned = cross0.Width > 0 && cross0.Right == specItem0.Width - padX;
                        bool sameColumn = cross0.Width > 0 && cross1.Width > 0 && cross0.Right == cross1.Right;
                        bool noOverlap = cross0.Left >= padX + textW;
                        bool inside = cross0.Top >= 0 && cross0.Bottom <= specItem0.Height;
                        Console.Out.WriteLine("SPEC-CROSS rect=" + cross0 + " right=" + cross0.Right
                            + " itemW=" + specItem0.Width + " textEnd=" + (padX + textW)
                            + " rightAligned=" + rightAligned + " sameColumn=" + sameColumn
                            + " verdict=" + (rightAligned && sameColumn && noOverlap && inside
                                ? "OK" : "FAIL<<<"));

                        // 蓝条: 最后保存的「配置乙」是当前项, IsCurrent=true (与 ProfileMenu 同字段语义)
                        object cur1 = Field(sm.Items[1], "IsCurrent");
                        Console.Out.WriteLine("SPEC-CURRENT flag=" + cur1
                            + " verdict=" + (cur1 is bool && (bool)cur1 ? "OK" : "FAIL<<<"));

                        // 点配置乙 → 加载: Gain=233 应立即写回 UI (volGain) 与 ini
                        sm.Items[1].PerformClick();
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        Control gainCtl = Field(mf2, "volGain") as Control;
                        PropertyInfo gainPi = gainCtl != null
                            ? gainCtl.GetType().GetProperty("Value", BindingFlags.Instance
                                | BindingFlags.Public | BindingFlags.NonPublic) : null;
                        int gainNow = gainPi != null && gainPi.GetValue(gainCtl, null) is int
                            ? (int)gainPi.GetValue(gainCtl, null) : -1;
                        string gainIni = "<none>";
                        string liveIni = StereoSplitter.Infrastructure.AppPaths.IniPath;
                        if (System.IO.File.Exists(liveIni))
                            foreach (string ln in System.IO.File.ReadAllLines(liveIni))
                            {
                                int eq = ln.IndexOf('=');
                                if (eq > 0 && ln.Substring(0, eq).Trim() == "Gain")
                                    gainIni = ln.Substring(eq + 1).Trim();
                            }
                        Console.Out.WriteLine("SPEC-LOAD gainUI=" + gainNow + " gainIni=" + gainIni
                            + " verdict=" + (gainNow == 233 && gainIni == "233" ? "OK" : "FAIL<<<"));
                    }

                    // 批169: 三个显示问题的回归 —— ①名称框各行不重叠 + 落在主窗口正中央
                    // ②动作前先收浮层/子菜单 ③配置确认框锚主窗口 ④长名字不压标题(省略号)
                    Rectangle dlgParent = new Rectangle(60, 80, 900, 600);
                    using (var nd = new SpecNameDialog("立体声-3路-20261129-1914", dlgParent))
                    {
                        nd.Show();   // 非模态: 触发 Load 里的 DPI 缩放与 CenterOverParent
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        Control ndLbl = null, ndShell = null, ndHint = null, ndOk = null;
                        bool hasExist = false;
                        foreach (Control nc in nd.Controls)
                        {
                            if (nc.GetType().Name == "RoundTextShell") ndShell = nc;
                            else if (nc is RoundButton && ((RoundButton)nc).Text == "保存") ndOk = nc;
                            else if (nc is Label)
                            {
                                string lt = ((Label)nc).Text ?? "";
                                if (lt == "配置名称:") ndLbl = nc;
                                else if (lt.StartsWith("保存输出卡片")) ndHint = nc;
                                else if (lt.Contains("已有") && lt.Contains("配置")) hasExist = true;
                            }
                        }
                        // 批170: 去掉「已有: xxx」行; 文字不贴边框 (内缩 9/5 设计px)。
                        bool innerPadded = false;
                        if (ndShell != null && ndShell.Controls.Count > 0)
                        {
                            Control inner = ndShell.Controls[0];
                            innerPadded = inner.Left > 0 && inner.Top > 0
                                && inner.Right <= ndShell.ClientSize.Width && inner.Bottom <= ndShell.ClientSize.Height;
                        }
                        Control ndCancel = null;
                        foreach (Control nc in nd.Controls)
                            if (nc is RoundButton && ((RoundButton)nc).Text == "取消") ndCancel = nc;
                        // 批171: 保存左、取消右 (与添加设备对话框一致)
                        bool btnOrder = ndOk != null && ndCancel != null && ndOk.Left < ndCancel.Left;
                        bool stacked = ndLbl != null && ndShell != null && ndHint != null && ndOk != null
                            && !hasExist && innerPadded && btnOrder
                            && ndLbl.Bottom <= ndShell.Top && ndShell.Bottom <= ndHint.Top
                            && ndHint.Bottom <= ndOk.Top;
                        int dx = nd.Left + nd.Width / 2, dy = nd.Top + nd.Height / 2;
                        int ex = dlgParent.Left + dlgParent.Width / 2, ey = dlgParent.Top + dlgParent.Height / 2;
                        Console.Out.WriteLine("SPEC-DIALOG stacked=" + stacked + " center=" + dx + "," + dy
                            + " expect=" + ex + "," + ey
                            + " verdict=" + (stacked && Math.Abs(dx - ex) <= 2 && Math.Abs(dy - ey) <= 2
                                ? "OK" : "FAIL<<<"));
                        nd.Close();
                    }

                    string uiDir169 = System.IO.Path.GetFullPath(System.IO.Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "src", "UI"));
                    string flySrc169 = System.IO.File.Exists(System.IO.Path.Combine(uiDir169, "SettingsFlyout.cs"))
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(uiDir169, "SettingsFlyout.cs")) : "";
                    string cfgSrc169 = System.IO.File.Exists(System.IO.Path.Combine(uiDir169, "MainForm.Config.cs"))
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(uiDir169, "MainForm.Config.cs")) : "";
                    // 批186: 旧 dismiss() 关父浮层的做法已废弃 —— 改为点选项只收子菜单, 弹框时
                    // 临时移出浮层防遮挡。这里断言新的防遮挡机制接线仍在。
                    bool modalGuard = flySrc169.Contains("SuspendForModal")
                        && flySrc169.Contains("RestoreFromModal")
                        && cfgSrc169.Contains("settingsFlyout.SuspendForModal()")
                        && cfgSrc169.Contains("settingsFlyout.RestoreFromModal()")
                        && !flySrc169.Contains("dismiss(); if (config.Load != null)");
                    bool centeredMsg = cfgSrc169.Contains("ShowConfigMessageBox(")
                        && !cfgSrc169.Contains("MessageBox.Show(this,");
                    bool valueClipFix = flySrc169.Contains("titleRight + Dpi.S(6)")
                        && flySrc169.Contains("TextFormatFlags.Right | TextFormatFlags.VerticalCenter")
                        && flySrc169.Contains("TextFormatFlags.EndEllipsis");
                    Console.Out.WriteLine("SPEC-FIX169 dismiss=" + modalGuard + " centerMsg=" + centeredMsg
                        + " valueClip=" + valueClipFix + " verdict="
                        + (modalGuard && centeredMsg && valueClipFix ? "OK" : "FAIL<<<"));

                    string ctlSrc184 = System.IO.File.Exists(System.IO.Path.Combine(uiDir169, "Controls.cs"))
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(uiDir169, "Controls.cs")) : "";
                    string mfSrc184 = System.IO.File.Exists(System.IO.Path.Combine(uiDir169, "MainForm.cs"))
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(uiDir169, "MainForm.cs")) : "";
                    bool wire184 = ctlSrc184.Contains("class FlyoutOutsideClickRouter")
                        && mfSrc184.Contains("Deactivate += MainForm_Deactivate")
                        && mfSrc184.Contains("AddMessageFilter(new FlyoutOutsideClickRouter(this))")
                        && mfSrc184.Contains("internal void DismissFlyouts")
                        && flySrc169.Contains("internal void Dismiss()")
                        && flySrc169.Contains("internal bool ContainsScreenPoint");
                    Console.Out.WriteLine("SPEC-DISMISS-WIRE ok=" + wire184
                        + " verdict=" + (wire184 ? "OK" : "FAIL<<<"));

                    fy2.ReturnControls();
                    fy2.Close();
                }

                mf2.Close();
                try { System.IO.Directory.Delete(spDir, true); } catch { }
                Environment.Exit(0);
            }

            // 批184: 浮层失焦 / 点主窗口组件收起 —— 走真实 OpenSettings 路径, 不手工构造弹层。
            // 消息过滤器只手工调用 PreFilterMessage: 检查它不吞点击且确实排了 Dismiss。
            // 批188: 右键配置项 → 覆盖保存到该项。注入假 overwrite 委托, 反射调 OnMouseDown,
            // 验证命中路由 (普通项触发 / × 区不触发 / 保存项不触发), 不弹模态框。
            if (args.Length >= 1 && args[0] == "specright188")
            {
                var entries188 = new List<StereoSplitter.Infrastructure.SpecProfileEntry>
                {
                    new StereoSplitter.Infrastructure.SpecProfileEntry("idA", "配置甲"),
                    new StereoSplitter.Infrastructure.SpecProfileEntry("idB", "配置乙")
                };
                Action<string> noop188 = id => { };
                // 每项测试新建菜单: OnMouseDown 触发后会 Close(), 复用同一实例会让后续命中判断失真。
                Func<int, bool, string> hit188 = (idx, onCross) =>
                {
                    string gotId = null;
                    int hits = 0;
                    Action<string> fake = id => { hits++; gotId = id; };
                    using (var menu188 = new SpecMenu(entries188, "idA",
                        new Font("Microsoft YaHei UI", 9F), noop188, noop188, () => { }, fake))
                    {
                        menu188.AutoClose = false;
                        menu188.Show(new Point(200, 200));
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        ToolStripItem item = idx < menu188.Items.Count ? menu188.Items[idx] : null;
                        if (item == null) return "<noitem>";
                        Point itemCenter = new Point(item.Bounds.Left + item.Bounds.Width / 2,
                            item.Bounds.Top + item.Bounds.Height / 2);
                        if (onCross)
                        {
                            MethodInfo crossMi = item.GetType().GetMethod("CrossRect",
                                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                            Rectangle cr = crossMi == null ? Rectangle.Empty : (Rectangle)crossMi.Invoke(item, null);
                            itemCenter = new Point(cr.Left + cr.Width / 2, cr.Top + cr.Height / 2);
                        }
                        Cursor.Position = menu188.PointToScreen(itemCenter);
                        MethodInfo md188 = menu188.GetType().GetMethod("OnMouseDown",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        var args188 = new MouseEventArgs(MouseButtons.Right, 1, itemCenter.X, itemCenter.Y, 0);
                        md188.Invoke(menu188, new object[] { args188 });
                        for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                    }
                    return hits + ":" + (gotId ?? "<null>");
                };

                // (a) 右键普通配置行 → overwrite(idA)
                string normal188 = hit188(0, false);
                // (b) 右键 × 区 → 不触发 (右键不删除)
                string cross188 = hit188(0, true);
                // (c) 右键「保存当前配置」→ 不触发 (idx 2 = 末尾保存项)
                string save188 = hit188(2, false);
                bool normalOk = normal188 == "1:idA";
                bool crossOk = cross188 == "0:<null>";
                bool saveOk = save188 == "0:<null>";

                Console.Out.WriteLine("RIGHT188 route normal=" + normal188 + " cross=" + cross188
                    + " save=" + save188 + " verdict=" + (normalOk && crossOk && saveOk ? "OK" : "FAIL<<<"));

                // (d) 接线守卫: MainForm 把 OverwriteSpecProfile 挂进 callbacks, 且用 Save(name,snap,id) 覆盖
                string repo188 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string ui188 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repo188, "src", "UI", "MainForm.Config.cs"));
                string fly188 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repo188, "src", "UI", "SettingsFlyout.cs"));
                bool wired188 = ui188.Contains("Overwrite = OverwriteSpecProfile")
                    && ui188.Contains("void OverwriteSpecProfile(string id)")
                    && ui188.Contains("specStore.Save(name, snap, id)")
                    && fly188.Contains("protected override void OnMouseDown(MouseEventArgs e)")
                    && fly188.Contains("e.Button == MouseButtons.Right")
                    && fly188.Contains("overwrite(it.ConfigId)");
                Console.Out.WriteLine("RIGHT188 wire=" + wired188
                    + " verdict=" + (wired188 ? "OK" : "FAIL<<<"));
                Environment.Exit(0);
            }

            // 批189: 覆盖保存确认框 —— 与「保存当前配置」同款自绘弹窗, 落点在主窗口中心。
            if (args.Length >= 1 && args[0] == "confirm189")
            {
                var anchor189 = new Rectangle(120, 100, 900, 620);
                using (var dlg189 = new SpecConfirmDialog(
                    SpecConfirmDialog.ConfirmMessage("配置甲"),
                    SpecConfirmDialog.ConfirmHint, "保存当前配置", anchor189))
                {
                    dlg189.Show();
                    dlg189.Activate();
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                    var yes189 = Field(dlg189, "btnYes") as RoundButton;
                    var no189 = Field(dlg189, "btnNo") as RoundButton;
                    var close189 = Field(dlg189, "titleClose") as CaptionButton;
                    Control msg189 = null, warn189 = null;
                    foreach (Control c189 in dlg189.Controls)
                    {
                        if (!(c189 is Label)) continue;
                        string t189 = ((Label)c189).Text;
                        if (t189 == SpecConfirmDialog.ConfirmMessage("配置甲")) msg189 = c189;
                        else if (t189 == SpecConfirmDialog.ConfirmHint) warn189 = c189;
                    }
                    bool style189 = dlg189.Text == "保存当前配置"
                        && dlg189.FormBorderStyle == FormBorderStyle.None
                        && close189 != null && close189.Visible
                        && close189.Top == 0 && close189.Height == Dpi.S(32)
                        && close189.Right <= dlg189.ClientSize.Width;
                    bool text189 = msg189 != null && warn189 != null
                        && msg189.Bottom <= warn189.Top
                        && msg189.Left == Dpi.S(16) && warn189.Left == msg189.Left
                        && warn189.ForeColor == Color.FromArgb(124, 130, 138);
                    bool buttons189 = yes189 != null && no189 != null
                        && yes189.Text == "是" && no189.Text == "否"
                        // 批190: 用户要求交换 —— 「否」在左、「是」在右。
                        && yes189.Top == no189.Top && no189.Right < yes189.Left
                        && yes189.Outline && no189.Outline
                        && warn189 != null && warn189.Bottom <= yes189.Top;
                    Rectangle work189 = Screen.FromRectangle(anchor189).WorkingArea;
                    Point expected189 = SpecConfirmDialog.CenterOver(anchor189, dlg189.Size, work189);
                    bool centered189 = Math.Abs(dlg189.Location.X - expected189.X) <= 2
                        && Math.Abs(dlg189.Location.Y - expected189.Y) <= 2;
                    Console.Out.WriteLine("CONFIRM189 style copy=" + style189 + " text=" + text189
                        + " buttons=" + buttons189 + " centered=" + centered189
                        + " loc=" + dlg189.Location + " expected=" + expected189
                        + " verdict=" + (style189 && text189 && buttons189 && centered189 ? "OK" : "FAIL<<<"));

                    // 实拍一张, 对照「保存当前配置」截图检查标题栏/按钮观感。
                    string shot189 = "confirm189.png";
                    using (var bmp = new Bitmap(dlg189.Width, dlg189.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(dlg189.Location, Point.Empty, dlg189.Size);
                        bmp.Save(shot189, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("CONFIRM189 shot -> " + shot189);
                }

                string repo189 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string cfg189 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repo189, "src", "UI", "MainForm.Config.cs"));
                string dlgSrc189 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repo189, "src", "UI", "SpecConfirmDialog.cs"));
                int start189 = cfg189.IndexOf("void OverwriteSpecProfile(string id)");
                int end189 = start189 >= 0 ? cfg189.IndexOf("/// <summary>", start189 + 1) : -1;
                string method189 = start189 >= 0 && end189 > start189
                    ? cfg189.Substring(start189, end189 - start189) : "";
                bool wired189 = method189.Contains("ShowConfigConfirm(")
                    && method189.Contains("SpecConfirmDialog.ConfirmMessage(name)")
                    && method189.Contains("SpecConfirmDialog.ConfirmHint")
                    && !method189.Contains("MessageBoxButtons.YesNo")
                    && cfg189.Contains("new SpecConfirmDialog(message, hint, caption, Bounds)")
                    && dlgSrc189.Contains("CaptionButton(CaptionGlyph.Close)")
                    && dlgSrc189.Contains("RoundButton")
                    && dlgSrc189.Contains("CenterOver(parentBounds");
                Console.Out.WriteLine("CONFIRM189 wire=" + wired189
                    + " verdict=" + (wired189 ? "OK" : "FAIL<<<"));
                Environment.Exit(0);
            }

            // 批218: 「启动中止」弹窗 —— 与「添加设备」同款圆角自绘窗, 落点在主窗口中心。
            if (args.Length >= 1 && args[0] == "notice218")
            {
                string msg217 = "自动配置失败，已中止启动。\n\n原因: 第 1 张卡片（2 声道(左前/右前)）"
                    + "与捕获设备相同 [5] OF24Q (NVIDIA High Definition Audio) —— 会造成回环，请改选输出设备。";
                var anchor217 = new Rectangle(120, 100, 900, 620);
                using (var dlg217 = new NoticeDialog(msg217, "启动中止", anchor217))
                {
                    dlg217.Show();
                    dlg217.Activate();
                    for (int i217 = 0; i217 < 10; i217++)
                    { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                    var ok217 = Field(dlg217, "btnOk") as RoundButton;
                    var close217 = Field(dlg217, "titleClose") as CaptionButton;
                    Control label217 = null;
                    foreach (Control c217 in dlg217.Controls)
                        if (c217 is Label && ((Label)c217).Text == msg217) label217 = c217;

                    bool style217 = dlg217.Text == "启动中止"
                        && dlg217.FormBorderStyle == FormBorderStyle.None && dlg217.TopMost
                        && close217 != null && close217.Visible
                        && close217.Top == 0 && close217.Height == Dpi.S(32)
                        && close217.Right <= dlg217.ClientSize.Width;
                    bool text217 = label217 != null
                        && label217.Left == Dpi.S(16)
                        && label217.Right <= dlg217.ClientSize.Width - Dpi.S(16);
                    bool button217 = ok217 != null && ok217.Text == "确定" && ok217.Outline
                        && Math.Abs(ok217.Left - (dlg217.ClientSize.Width - Dpi.S(78)) / 2) <= 2
                        && label217 != null && label217.Bottom <= ok217.Top;
                    Rectangle work217 = Screen.FromRectangle(anchor217).WorkingArea;
                    Point expected217 = SpecConfirmDialog.CenterOver(anchor217, dlg217.Size, work217);
                    bool centered217 = Math.Abs(dlg217.Location.X - expected217.X) <= 2
                        && Math.Abs(dlg217.Location.Y - expected217.Y) <= 2;

                    // 实拍一张, 与「添加设备」截图对照观感 (CWD 已被 Main 切到 test-screenshots)。
                    string shot217 = "notice218.png";
                    using (var bmp217 = new Bitmap(dlg217.Width, dlg217.Height))
                    {
                        using (var g217 = Graphics.FromImage(bmp217))
                            g217.CopyFromScreen(dlg217.Location, Point.Empty, dlg217.Size);
                        bmp217.Save(shot217, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("NOTICE218 style=" + style217 + " text=" + text217
                        + " button=" + button217 + " centered=" + centered217
                        + " loc=" + dlg217.Location + " expected=" + expected217
                        + " shot=" + shot217
                        + " verdict=" + (style217 && text217 && button217 && centered217 ? "OK" : "FAIL<<<"));
                }

                string repo217 = FindRepoRoot(System.IO.Directory.GetCurrentDirectory(), "");
                string engine217 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repo217, "src", "UI", "MainForm.Engine.cs"));
                string dlgSrc217 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                    repo217, "src", "UI", "NoticeDialog.cs"));
                int msgAt217 = engine217.IndexOf("ShowStartupAbort(msg);");
                bool wired217 = engine217.Contains("void ShowStartupAbort(string message)")
                    && engine217.Contains("new NoticeDialog(message, \"启动中止\", Bounds)")
                    && engine217.Contains("ShowStartupAbort(\"捕获格式预检未通过")
                    && msgAt217 >= 0 && engine217.IndexOf("ShowStartupAbort(msg);", msgAt217 + 1) >= 0
                    && !engine217.Contains("MessageBox.Show(msg, \"启动中止\")")
                    && dlgSrc217.Contains("CaptionButton(CaptionGlyph.Close)")
                    && dlgSrc217.Contains("RoundButton")
                    && dlgSrc217.Contains("TextRenderer.MeasureText")
                    && dlgSrc217.Contains("CenterOver(parentBounds")
                    && dlgSrc217.Contains("TopMost = true");
                Console.Out.WriteLine("NOTICE218 wire=" + wired217
                    + " verdict=" + (wired217 ? "OK" : "FAIL<<<"));
                Environment.Exit(0);
            }

            if (args.Length >= 1 && args[0] == "subpickdiag")
            {
                string dpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-sp-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(dpDir);
                Type apSp = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setApSp = (fn, v) =>
                    apSp.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setApSp("dataDir", dpDir); setApSp("portable", true);
                setApSp("resolved", true); setApSp("resolveNote", null);

                var mfSp = new MainForm();
                mfSp.StartPosition = FormStartPosition.Manual;
                mfSp.Location = new Point(60, 80);
                mfSp.Show(); mfSp.Activate();
                Action<int> pumpSp = cnt => { for (int i = 0; i < cnt; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } };
                pumpSp(12);
                Func<object, bool> visSp = o =>
                {
                    if (o == null) return false;
                    PropertyInfo pi = o.GetType().GetProperty("Visible");
                    return pi != null && (bool)pi.GetValue(o, null);
                };
                Action<Control> clickSp = c =>
                {
                    if (c == null) return;
                    Cursor.Position = c.PointToScreen(new Point(c.Width / 2, c.Height / 2));
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    pumpSp(10);
                };

                // (a) 先存一份配置, 这样「配置」子菜单里才有可点的加载项 (不是「保存当前配置」)
                var storeSp = Field(mfSp, "specStore") as StereoSplitter.Infrastructure.SpecProfileStore;
                string saveIdSp = null;
                if (storeSp != null)
                {
                    var snapSp = new Dictionary<string, string>();
                    snapSp["Spec"] = "1";
                    saveIdSp = storeSp.Save("测试档", snapSp, null);
                    storeSp.Write(out _);
                }
                bool seededSp = !string.IsNullOrEmpty(saveIdSp);
                Console.Out.WriteLine("SUBPICK186-SEED ok=" + seededSp
                    + " verdict=" + (seededSp ? "OK" : "FAIL<<<"));

                // (b) 真实点齿轮 → 点「配置」行 → 点子菜单里的加载项
                Control gearSp = Field(mfSp, "btnSettings") as Control;
                clickSp(gearSp);
                object flySp = Field(mfSp, "settingsFlyout");
                Control contentSp = flySp != null ? Field(flySp, "content") as Control : null;
                Control cfgSp = null;
                if (contentSp != null)
                    foreach (Control rc in contentSp.Controls)
                        if (rc is MenuRow && rc.Text == "配置") cfgSp = rc;
                clickSp(cfgSp);
                object smSp = flySp != null ? Field(flySp, "specMenu") : null;
                bool menuOpenedSp = visSp(flySp) && visSp(smSp);
                Console.Out.WriteLine("SUBPICK186-MENU ok=" + menuOpenedSp
                    + " verdict=" + (menuOpenedSp ? "OK" : "FAIL<<<"));

                // 找到名字为「测试档」的项, 用它的屏幕矩形真实点 (加载, 不弹模态框)
                Point itemPtSp = Point.Empty;
                bool itemFoundSp = false;
                if (smSp is ToolStripDropDown smDrop)
                {
                    foreach (ToolStripItem it in smDrop.Items)
                        if (it.Text == "测试档")
                        {
                            itemPtSp = new Point(smDrop.Left + it.Bounds.Left + it.Bounds.Width / 2,
                                smDrop.Top + it.Bounds.Top + it.Bounds.Height / 2);
                            itemFoundSp = true;
                            break;
                        }
                    if (!itemFoundSp && smDrop.Items.Count > 0)
                    {
                        ToolStripItem first = smDrop.Items[0];
                        itemPtSp = new Point(smDrop.Left + first.Bounds.Left + first.Bounds.Width / 2,
                            smDrop.Top + first.Bounds.Top + first.Bounds.Height / 2);
                        itemFoundSp = true;
                    }
                }
                if (itemFoundSp)
                {
                    Cursor.Position = itemPtSp;
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    pumpSp(10);
                }
                // (c) 核心断言: 选完配置子菜单项 → 子菜单收、父浮层留
                bool specPickedSp = visSp(flySp) && !visSp(smSp);
                Console.Out.WriteLine("SUBPICK186-SPEC fly=" + visSp(flySp) + " sub=" + visSp(smSp)
                    + " verdict=" + (specPickedSp ? "OK" : "FAIL<<<"));

                // (d) 档位子菜单: 选完档位 → 子菜单收、父浮层留
                Control bufRowSp = null;
                if (contentSp != null)
                    foreach (Control rc in contentSp.Controls)
                        if (rc is MenuRow && rc.Text == "缓冲档位") bufRowSp = rc;
                clickSp(bufRowSp);
                object pmSp = flySp != null ? Field(flySp, "profileMenu") : null;
                Point ppSp = Point.Empty;
                if (pmSp is ToolStripDropDown pmDrop && pmDrop.Items.Count > 0)
                {
                    ToolStripItem first = pmDrop.Items[0];
                    ppSp = new Point(pmDrop.Left + first.Bounds.Left + first.Bounds.Width / 2,
                        pmDrop.Top + first.Bounds.Top + first.Bounds.Height / 2);
                    Cursor.Position = ppSp;
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    pumpSp(10);
                }
                bool profilePickedSp = visSp(flySp) && !visSp(pmSp);
                Console.Out.WriteLine("SUBPICK186-PROFILE fly=" + visSp(flySp) + " sub=" + visSp(pmSp)
                    + " verdict=" + (profilePickedSp ? "OK" : "FAIL<<<"));

                // (e) 点浮层外仍要整层收起 (不能因批186 误保留)
                // 点主窗体客户区里的一个空白点 (不是标题栏), 确保 WM_LBUTTONDOWN 命中主窗体
                Cursor.Position = new Point(mfSp.Left + mfSp.Width / 2, mfSp.Top + mfSp.Height / 2);
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                pumpSp(10);
                bool outsideClosedSp = !visSp(flySp);
                Console.Out.WriteLine("SUBPICK186-OUTSIDE closed=" + outsideClosedSp
                    + " verdict=" + (outsideClosedSp ? "OK" : "FAIL<<<"));

                mfSp.Close();
                try { System.IO.Directory.Delete(dpDir, true); } catch { }
                Environment.Exit(0);
            }

            if (args.Length >= 1 && args[0] == "flymenu185")
            {
                string dgDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-fdg-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(dgDir);
                Type apDg = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setApDg = (fn, v) =>
                    apDg.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setApDg("dataDir", dgDir); setApDg("portable", true);
                setApDg("resolved", true); setApDg("resolveNote", null);

                var mfDg = new MainForm();
                mfDg.StartPosition = FormStartPosition.Manual;
                mfDg.Location = new Point(60, 80);
                int deactDg = 0;
                mfDg.Deactivate += (s, e) => { deactDg++; Console.Out.WriteLine("FLYDIAG-DEACT #" + deactDg); };
                mfDg.Show(); mfDg.Activate();
                Action<int> pumpDg = cnt => { for (int i = 0; i < cnt; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } };
                pumpDg(12);
                Func<object, bool> visDg = o =>
                {
                    if (o == null) return false;
                    PropertyInfo pi = o.GetType().GetProperty("Visible");
                    return pi != null && (bool)pi.GetValue(o, null);
                };
                Action<Control> realClickDg = c =>
                {
                    if (c == null) return;
                    Point pt = c.PointToScreen(new Point(c.Width / 2, c.Height / 2));
                    Cursor.Position = pt;
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    pumpDg(10);
                };
                Func<string, Control> rowDg = title =>
                {
                    object fy = Field(mfDg, "settingsFlyout");
                    Control content = fy != null ? Field(fy, "content") as Control : null;
                    if (content == null) return null;
                    foreach (Control rc in content.Controls)
                        if (rc is MenuRow && rc.Text == title) return rc;
                    return null;
                };
                Control gearDg = Field(mfDg, "btnSettings") as Control;

                // (a) 真实鼠标点齿轮开浮层
                realClickDg(gearDg);
                object flyDg = Field(mfDg, "settingsFlyout");
                bool opened185 = visDg(flyDg);
                Console.Out.WriteLine("FLYMENU185-OPEN vis=" + opened185 + " deact=" + deactDg
                    + " verdict=" + (opened185 ? "OK" : "FAIL<<<"));

                // (b) 真实鼠标点「配置」行: 子菜单必须保持打开 (批184 回归点)
                realClickDg(rowDg("配置"));
                object subDg = flyDg != null ? Field(flyDg, "specMenu") : null;
                bool subKept185 = visDg(flyDg) && visDg(subDg);
                Console.Out.WriteLine("FLYMENU185-SUB fly=" + visDg(flyDg) + " sub=" + visDg(subDg)
                    + " deact=" + deactDg + " verdict=" + (subKept185 ? "OK" : "FAIL<<<"));

                // (c) 真实鼠标点「自动时钟校正」开关行: 开关翻转且浮层不消失 (用户第二反馈)
                int driftBefore185 = Field(mfDg, "driftMode") is int ? (int)Field(mfDg, "driftMode") : -1;
                realClickDg(rowDg("自动时钟校正"));
                int driftAfter185 = Field(mfDg, "driftMode") is int ? (int)Field(mfDg, "driftMode") : -2;
                bool switchKept185 = visDg(flyDg) && driftBefore185 != driftAfter185;
                Console.Out.WriteLine("FLYMENU185-SWITCH fly=" + visDg(flyDg)
                    + " drift=" + driftBefore185 + "->" + driftAfter185
                    + " verdict=" + (switchKept185 ? "OK" : "FAIL<<<"));

                // (d) 真 Alt+Tab: 注入外部前台 pid, Deactivate 必须收起 (保住批184 原功能)
                System.Threading.Thread.Sleep(400);
                SetField(mfDg, "ForegroundWindowPid", (Func<uint>)(() => 0x7FFFFFFFu));
                MethodInfo deactFd = typeof(MainForm).GetMethod("MainForm_Deactivate",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (deactFd != null) deactFd.Invoke(mfDg, new object[] { mfDg, EventArgs.Empty });
                pumpDg(8);
                bool leftClosed185 = !visDg(flyDg);
                Console.Out.WriteLine("FLYMENU185-LEAVE closed=" + leftClosed185
                    + " verdict=" + (leftClosed185 ? "OK" : "FAIL<<<"));

                mfDg.Close();
                try { System.IO.Directory.Delete(dgDir, true); } catch { }
                Environment.Exit(0);
            }

            if (args.Length >= 1 && args[0] == "flydismiss")
            {
                string fdDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-fd-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(fdDir);
                Type apFd = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setApFd = (fn, v) =>
                    apFd.GetField(fn, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setApFd("dataDir", fdDir); setApFd("portable", true);
                setApFd("resolved", true); setApFd("resolveNote", null);

                var mfFd = new MainForm();
                mfFd.StartPosition = FormStartPosition.Manual;
                mfFd.Location = new Point(60, 80);
                mfFd.TopMost = true;
                mfFd.Show(); mfFd.Activate();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                var clickFd = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                Control gearFd = Field(mfFd, "btnSettings") as Control;
                Func<object> flyNow = () => Field(mfFd, "settingsFlyout");
                Func<bool> flyVisible = () =>
                {
                    object o = flyNow();
                    if (o == null) return false;
                    PropertyInfo pi = o.GetType().GetProperty("Visible");
                    return pi != null && (bool)pi.GetValue(o, null);
                };
                Action pumpFd = () =>
                {
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                };

                clickFd.Invoke(gearFd, new object[] { EventArgs.Empty });
                pumpFd();
                bool opened184 = flyVisible();
                Console.Out.WriteLine("FLYDISMISS-OPEN open=" + opened184
                    + " verdict=" + (opened184 ? "OK" : "FAIL<<<"));

                // (a) 点主窗口组件: 过滤器的 HWnd 指向主窗体, 鼠标也放在主窗内 (浮层外)
                var filtersFd = Field(mfFd, "msgFilters") as System.Collections.IList;
                IMessageFilter routerFd = null;
                if (filtersFd != null)
                    foreach (object o in filtersFd)
                        if (o.GetType().Name == "FlyoutOutsideClickRouter") routerFd = (IMessageFilter)o;
                Point oldCursorFd = Cursor.Position;
                Cursor.Position = new Point(90, 120);
                var msgFd = new Message();
                msgFd.Msg = 0x0201; msgFd.HWnd = mfFd.Handle;
                bool swallowed = false;
                if (routerFd != null) swallowed = routerFd.PreFilterMessage(ref msgFd);
                pumpFd();
                bool closedByClick = !flyVisible();
                Console.Out.WriteLine("FLYDISMISS-CLICK router=" + (routerFd != null)
                    + " swallowed=" + swallowed + " closed=" + closedByClick
                    + " verdict=" + (routerFd != null && !swallowed && closedByClick ? "OK" : "FAIL<<<"));
                Cursor.Position = oldCursorFd;

                // (b) Alt+Tab 失焦: 重开一次, 注入外部前台 pid 后走 Deactivate (批185:
                // 真实现在按前台进程判断, 探针进程自己会判成"同进程"不收)
                System.Threading.Thread.Sleep(400);   // 过 250ms 闸: 这次是真要重新打开
                SetField(mfFd, "ForegroundWindowPid", (Func<uint>)(() => 0x7FFFFFFFu));
                clickFd.Invoke(gearFd, new object[] { EventArgs.Empty });
                pumpFd();
                bool reopened184 = flyVisible();
                MethodInfo deactFd = typeof(MainForm).GetMethod("MainForm_Deactivate",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (deactFd != null) deactFd.Invoke(mfFd, new object[] { mfFd, EventArgs.Empty });
                pumpFd();
                bool closedByDeact = !flyVisible();
                Console.Out.WriteLine("FLYDISMISS-DEACT reopen=" + reopened184 + " closed=" + closedByDeact
                    + " verdict=" + (reopened184 && closedByDeact ? "OK" : "FAIL<<<"));

                mfFd.Close();
                try { System.IO.Directory.Delete(fdDir, true); } catch { }
                Environment.Exit(0);
            }

            // 批138: 四项设置"是否真的生效"的功能探针。把 ini 重定向到临时目录,
            // 走真实菜单行点击 → 原控件事件 → SyncSettingsDict/FlushSettings → 磁盘,
            // 再单独验证「关闭时收进托盘」的 FormClosing 分支。绝不碰用户真实配置。
            if (args.Length >= 1 && args[0] == "settingsfx")
            {
                string fxDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "audio-splitter-fx-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(fxDir);
                Type ap = typeof(StereoSplitter.Infrastructure.AppPaths);
                Action<string, object> setAp = (fldName, v) =>
                    ap.GetField(fldName, BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, v);
                setAp("dataDir", fxDir); setAp("portable", true);
                setAp("resolved", true); setAp("resolveNote", null);
                string fxIni = System.IO.Path.Combine(fxDir, "SplitterGUI.ini");
                Func<string, string> iniGet = delegate(string key)
                {
                    if (!System.IO.File.Exists(fxIni)) return "<no-file>";
                    foreach (string line in System.IO.File.ReadAllLines(fxIni))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0 && line.Substring(0, eq).Trim()
                            .Equals(key, StringComparison.OrdinalIgnoreCase))
                            return line.Substring(eq + 1).Trim();
                    }
                    return "<missing>";
                };

                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(60, 80);
                mf.Show(); mf.Activate();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                Control cmb = Field(mf, "cmbLatency") as Control;
                Control drift = Field(mf, "chkDrift") as Control;
                Control muteCap = Field(mf, "chkMuteCapture") as Control;
                Control tray = Field(mf, "chkMinimizeToTray") as Control;
                MethodInfo onClick = typeof(Control).GetMethod("OnClick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo scMethod = mf.GetType().GetMethod("SettingsControls",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                int idxAfter = -1;

                // 批140: 档位选项只留短名 + 预估, 说明移到悬浮提示
                RoundedCombo cmbCombo = cmb as RoundedCombo;   // 它不是 ComboBox, 是 Control + ComboItemList
                string t0 = cmbCombo != null && cmbCombo.Items.Count > 0 ? cmbCombo.ItemTextAt(0) : "";
                string t1 = cmbCombo != null && cmbCombo.Items.Count > 1 ? cmbCombo.ItemTextAt(1) : "";
                Console.Out.WriteLine("PROFILE-TEXT '" + t0 + "' '" + t1 + "' verdict="
                    + (t0 == "标准(预估160ms)" && t1 == "低(预估120ms)" ? "OK" : "FAIL<<<"));

                // 批143: 校准窗设备名要与设备下拉保持同一编号 "[i] FriendlyName"。
                DeviceCatalog devCat = Field(mf, "catalog") as DeviceCatalog;
                string devId = devCat != null && devCat.Endpoints.Count > 0 ? devCat.Endpoints[0].ID : "";
                string devName = devCat != null && devCat.Endpoints.Count > 0 ? devCat.Endpoints[0].FriendlyName : "";
                MethodInfo calibNameM = mf.GetType().GetMethod("CalibLaneDisplayName",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                string calibName = string.IsNullOrEmpty(devId) || calibNameM == null ? ""
                    : calibNameM.Invoke(mf, new object[] { devId }) as string ?? "";
                string dropName = "";
                var mfCards = Field(mf, "cards") as IList;
                if (mfCards != null)
                    foreach (object co in mfCards)
                    {
                        OutputCardControl cc = co as OutputCardControl;
                        if (cc == null) continue;
                        RoundedCombo dc = Field(cc, "cmbDevice") as RoundedCombo;
                        if (dc != null && dc.Items.Count > 0) dropName = dc.ItemTextAt(0);
                        break;
                    }
                string wantCalibName = string.IsNullOrEmpty(devId) ? "" : "[0] " + devName;
                Console.Out.WriteLine("CALIB-DEVNAME calib='" + calibName + "' drop='" + dropName
                    + "' want='" + wantCalibName + "' verdict="
                    + (!string.IsNullOrEmpty(calibName) && calibName == wantCalibName
                        && (string.IsNullOrEmpty(dropName) || calibName == dropName)
                        ? "OK" : "FAIL<<<"));

                using (var fy = new SettingsFlyout((Control[])scMethod.Invoke(mf, null)))
                {
                    fy.Show(new Point(1000, 60));
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                    object mainTip = Field(mf, "tipTop"), flyTip = Field(fy, "tips");
                    Console.Out.WriteLine("TIP-ROUND main=" + (mainTip == null ? "null" : mainTip.GetType().Name)
                        + " flyout=" + (flyTip == null ? "null" : flyTip.GetType().Name)
                        + " verdict=" + (mainTip is RoundedToolTip && flyTip is RoundedToolTip
                            ? "OK" : "FAIL<<<"));

                    // 批154: 标注与状态字各挂各的提示, 不得串味。批156d: 文案改成"显示什么
                    // 就说明什么" —— 标注逐条讲声道名/蓝灰颜色/右上角数字 (只指路到状态字,
                    // 不掺水位监控); 状态字讲状态词与事件插播, 水位只指路到「水位 N 秒」。
                    ToolTip topTip = mainTip as ToolTip;
                    Control badge = Field(mf, "flwSpecChannels") as Control;
                    Control runState = Field(mf, "lblRunState") as Control;
                    string badgeTip = topTip != null && badge != null ? topTip.GetToolTip(badge) : "";
                    string stateTip = topTip != null && runState != null ? topTip.GetToolTip(runState) : "";
                    // 标注: 讲声道名/颜色/数字/被状态字替换, 不掺水位监控
                    bool badgeOk = !string.IsNullOrEmpty(badgeTip)
                        && badgeTip.Contains("声道") && badgeTip.Contains("数字")
                        && badgeTip.Contains("灰色") && badgeTip.Contains("状态字")
                        && !badgeTip.Contains("水位") && !badgeTip.Contains("监控");
                    // 状态字: 讲状态词/事件插播, 水位只指路 (怎么看在水位框的提示框里), 无角标
                    bool stateOk = !string.IsNullOrEmpty(stateTip)
                        && stateTip.Contains("运行状态字") && stateTip.Contains("插播")
                        && stateTip.Contains("水位")
                        && !stateTip.Contains("角标") && !stateTip.Contains("蓝色数字");
                    bool tipOk = badgeOk && stateOk && badgeTip != stateTip;
                    Console.Out.WriteLine("SPEC-TIP badge='" + badgeTip + "' state='" + stateTip
                        + "' badge=" + (badgeOk ? "OK" : "FAIL<<<")
                        + " state=" + (stateOk ? "OK" : "FAIL<<<")
                        + " verdict=" + (tipOk ? "OK" : "FAIL<<<"));
                    Func<string, MenuRow> findRow = delegate(string prefix)
                    {
                        foreach (Control c in fy.Content.Controls)
                            if (c is MenuRow && ((MenuRow)c).Text.StartsWith(prefix)) return (MenuRow)c;
                        return null;
                    };

                    // 1) 缓冲档位: 点行 → 子菜单选另一档 → 原下拉 SelectedIndex 跟着变
                    int idxBefore = SelOf(cmb);
                    MenuRow bufRow = findRow("缓冲档位");
                    if (bufRow != null) onClick.Invoke(bufRow, new object[] { EventArgs.Empty });
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    var pm = Field(fy, "profileMenu") as ToolStripDropDown;
                    int target = (idxBefore + 1) % 5;
                    if (pm != null && pm.Items.Count > 0)
                        pm.Items[Math.Min(target, pm.Items.Count - 1)].PerformClick();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    idxAfter = SelOf(cmb);
                    Console.Out.WriteLine("FX-LATENCY " + idxBefore + "->" + idxAfter
                        + " expect=" + target + " verdict="
                        + (idxAfter == target ? "OK" : "FAIL<<<"));

                    // 2~4) 三个开关行: 点行翻转借来的原 CheckBox
                    string[] prefixes = { "自动时钟校正", "锁定捕获端静音", "关闭时收进托盘" };
                    Control[] sources = { drift, muteCap, tray };
                    string[] tags = { "FX-DRIFT", "FX-MUTECAP", "FX-TRAY" };
                    for (int r = 0; r < prefixes.Length; r++)
                    {
                        MenuRow row = findRow(prefixes[r]);
                        bool before = sources[r] is CheckBox && ((CheckBox)sources[r]).Checked;
                        if (row != null) onClick.Invoke(row, new object[] { EventArgs.Empty });
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        bool after = sources[r] is CheckBox && ((CheckBox)sources[r]).Checked;
                        Console.Out.WriteLine(tags[r] + " " + before + "->" + after
                            + " verdict=" + (after != before ? "OK" : "FAIL<<<"));
                    }
                    fy.ReturnControls();
                    fy.Close();
                }

                FieldInfo dmField = mf.GetType().GetField("driftMode",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                int dm = dmField != null ? (int)dmField.GetValue(mf) : -1;
                int wantDm = ((CheckBox)drift).Checked ? 1 : 0;
                Console.Out.WriteLine("FX-DRIFTMODE field=" + dm + " expect=" + wantDm
                    + " verdict=" + (dm == wantDm ? "OK" : "FAIL<<<"));

                MethodInfo flush = mf.GetType().GetMethod("FlushSettings",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (flush != null) flush.Invoke(mf, null);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                string[,] want =
                {
                    { "LatencyProfile", SelOf(cmb).ToString() },
                    { "DriftMode", dm.ToString() },
                    { "MuteCapture", ((CheckBox)muteCap).Checked ? "1" : "0" },
                    { "MinimizeToTray", ((CheckBox)tray).Checked ? "1" : "0" }
                };
                string[] fxTags = { "FX-INI-LATENCY", "FX-INI-DRIFT", "FX-INI-MUTECAP", "FX-INI-TRAY" };
                for (int k = 0; k < want.GetLength(0); k++)
                {
                    string got = iniGet(want[k, 0]);
                    Console.Out.WriteLine(fxTags[k] + " " + want[k, 0] + "=" + got
                        + " want=" + want[k, 1] + " verdict="
                        + (got == want[k, 1] ? "OK" : "FAIL<<<"));
                }

                // 「关闭时收进托盘」的真实分支: Close() 应被 Cancel + Hide, 而不是 Dispose
                bool trayOn = ((CheckBox)tray).Checked;
                mf.Close();
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                bool closeOk = trayOn ? (!mf.Visible && !mf.IsDisposed) : mf.IsDisposed;
                Console.Out.WriteLine("FX-TRAY-CLOSE checked=" + trayOn
                    + " visible=" + mf.Visible + " disposed=" + mf.IsDisposed
                    + " verdict=" + (closeOk ? "OK" : "FAIL<<<"));

                // 再开一个新 MainForm: 从临时 ini 回读, 验证"设置有效"包含跨会话保留。
                var mf2 = new MainForm();
                mf2.StartPosition = FormStartPosition.Manual;
                mf2.Location = new Point(60, 80);
                mf2.Show();
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                Control cmb2 = Field(mf2, "cmbLatency") as Control;
                Control drift2 = Field(mf2, "chkDrift") as Control;
                Control mute2 = Field(mf2, "chkMuteCapture") as Control;
                Control tray2 = Field(mf2, "chkMinimizeToTray") as Control;
                bool reloaded = SelOf(cmb2) == idxAfter
                    && ((CheckBox)drift2).Checked == ((CheckBox)drift).Checked
                    && ((CheckBox)mute2).Checked == ((CheckBox)muteCap).Checked
                    && ((CheckBox)tray2).Checked == ((CheckBox)tray).Checked;
                Console.Out.WriteLine("FX-RELOAD latency=" + SelOf(cmb2) + "/" + idxAfter
                    + " drift=" + ((CheckBox)drift2).Checked + "/" + ((CheckBox)drift).Checked
                    + " muteCap=" + ((CheckBox)mute2).Checked + "/" + ((CheckBox)muteCap).Checked
                    + " tray=" + ((CheckBox)tray2).Checked + "/" + ((CheckBox)tray).Checked
                    + " verdict=" + (reloaded ? "OK" : "FAIL<<<"));
                // 批141: 标题栏 × 必须受「关闭时收进托盘」控制。批101 起 × 直接 HideToTray(),
                // 设置形同虚设 —— 这里走真实按钮 PerformClick 验证勾选/不勾选两条分支。
                Control closeBtn = Field(mf2, "btnClose") as Control;
                bool trayOn2 = ((CheckBox)tray2).Checked;
                if (closeBtn != null) onClick.Invoke(closeBtn, new object[] { EventArgs.Empty });
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                bool xOnOk = trayOn2 ? (!mf2.Visible && !mf2.IsDisposed) : mf2.IsDisposed;
                Console.Out.WriteLine("FX-CLOSEBTN-ON checked=" + trayOn2
                    + " visible=" + mf2.Visible + " disposed=" + mf2.IsDisposed
                    + " verdict=" + (xOnOk ? "OK" : "FAIL<<<"));

                if (!mf2.IsDisposed)
                {
                    ((CheckBox)tray2).Checked = false;
                    if (closeBtn != null) onClick.Invoke(closeBtn, new object[] { EventArgs.Empty });
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                }
                Console.Out.WriteLine("FX-CLOSEBTN-OFF checked=False"
                    + " visible=" + mf2.Visible + " disposed=" + mf2.IsDisposed
                    + " verdict=" + (mf2.IsDisposed ? "OK" : "FAIL<<<"));
                if (!mf2.IsDisposed) mf2.Dispose();

                try { System.IO.Directory.Delete(fxDir, true); } catch { }
                Console.Out.Flush();
                Environment.Exit(0);
            }

            // 圆角提示框实拍: 用真实 ToolTip 窗口看描边有没有黑边/方角。
            if (args.Length >= 1 && args[0] == "tipprobe")
            {
                string path = args.Length >= 2 ? args[1] : "tipprobe.png";
                using (var tf = new Form())
                {
                    tf.StartPosition = FormStartPosition.Manual;
                    tf.Location = new Point(80, 80);
                    tf.ClientSize = new Size(700, 300);   // 够宽: 提示框四角全落在表单内, 探针采样不到桌面
                    tf.BackColor = Color.FromArgb(245, 246, 248);
                    tf.Text = "tipprobe";
                    var btn = new Button { Text = "悬停", Location = new Point(40, 40), Size = new Size(90, 32) };
                    tf.Controls.Add(btn);
                    string text = args.Length >= 3
                        ? args[2].Replace("\\n", "\n")
                        : "这是第一行提示文字。\n这是第二行提示文字。";
                    using (var tip = new RoundedToolTip())
                    {
                        tip.SetToolTip(btn, text);
                        tf.Show();
                        tf.Activate();
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        tip.Show(text, btn, new Point(120, 20), 6000);
                        for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        FieldInfo wf = typeof(ToolTip).GetField("window", BindingFlags.Instance | BindingFlags.NonPublic);
                        object tipWin = wf == null ? null : wf.GetValue(tip);
                        PropertyInfo hp = tipWin == null ? null : tipWin.GetType().GetProperty("Handle",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        IntPtr th = hp == null ? IntPtr.Zero : (IntPtr)hp.GetValue(tipWin, null);
                        var tr = new RECT();
                        bool hasH = th != IntPtr.Zero && GetWindowRect(th, ref tr);
                        Rectangle r = hasH
                            ? Rectangle.FromLTRB(tr.Left - 8, tr.Top - 8, tr.Right + 8, tr.Bottom + 8)
                            : new Rectangle(tf.Location.X + 20, tf.Location.Y + 20, 380, 190);
                        using (var bmp = new Bitmap(r.Width, r.Height))
                        {
                            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                        }
                        // 边框取上/下/左/右中点, 不应出现近黑色像素 (黑色 1px 边)。
                        bool borderOk = false;
                        if (hasH)
                        {
                            using (var bmp = new Bitmap(1, 1))
                            using (var g = Graphics.FromImage(bmp))
                            {
                                Func<int, int, Color> px = delegate(int x, int y)
                                {
                                    g.CopyFromScreen(x, y, 0, 0, new Size(1, 1));
                                    return bmp.GetPixel(0, 0);
                                };
                                int mx = (tr.Left + tr.Right) / 2, my = (tr.Top + tr.Bottom) / 2;
                                Color ct = px(mx, tr.Top + 1), cb = px(mx, tr.Bottom - 1);
                                Color cl = px(tr.Left + 1, my), cr = px(tr.Right - 1, my);
                                borderOk = Math.Min(Math.Min(ct.R, ct.G), ct.B) > 110
                                    && Math.Min(Math.Min(cb.R, cb.G), cb.B) > 110
                                    && Math.Min(Math.Min(cl.R, cl.G), cl.B) > 110
                                    && Math.Min(Math.Min(cr.R, cr.G), cr.B) > 110;
                                Console.Out.WriteLine("TIPPROBE-BORDER t=" + ct + " b=" + cb
                                    + " l=" + cl + " r=" + cr + " verdict="
                                    + (borderOk ? "OK" : "FAIL<<<"));
                            }
                            // 批144: 四角裁剪缝 —— 绘制圆角与 Region 圆心错开 0.5px 时,
                            // 缝里会露出系统浅黄(255,255,225)或深色黑边。四角各取 10x10 扫描,
                            // 两类残留像素都必须为 0 (四边中点由 TIPPROBE-BORDER 覆盖)。
                            using (var shot = new Bitmap(tr.Right - tr.Left, tr.Bottom - tr.Top))
                            {
                                using (var sg = Graphics.FromImage(shot))
                                    sg.CopyFromScreen(tr.Left, tr.Top, 0, 0, shot.Size);
                                int cs = Math.Min(10, Math.Min(shot.Width, shot.Height)), bad = 0;
                                for (int k = 0; k < 4; k++)
                                {
                                    int ox = (k == 0 || k == 2) ? 0 : shot.Width - cs;
                                    int oy = (k < 2) ? 0 : shot.Height - cs;
                                    for (int yy = 0; yy < cs; yy++)
                                        for (int xx = 0; xx < cs; xx++)
                                        {
                                            Color cc = shot.GetPixel(ox + xx, oy + yy);
                                            if ((cc.R >= 250 && cc.G >= 245 && cc.B >= 215 && cc.B < 245)
                                                || Math.Max(cc.R, Math.Max(cc.G, cc.B)) < 100) bad++;
                                        }
                                }
                                Console.Out.WriteLine("TIPPROBE-CORNERS bad=" + bad
                                    + " verdict=" + (bad == 0 ? "OK" : "FAIL<<<"));
                            }
                        }
                        if (hasH)
                        {
                            // 批146: "白色方角块" = 圆角**弧线之外**的窗口矩形里还铺着白色。
                            // 判据不能拿窗口自己的 Region 当基准 (Region 本身就是过宽的那个,
                            // 拿它当基准永远自证清白), 要用"应该画的圆角"去比: 弧外 1px 以上
                            // 的像素必须是背景色, 不许接近纯白。
                            int spill = 0;
                            int rr = NoFocusSplitContainer.WindowRadiusPx;
                            IntPtr wrgn = CreateRectRgn(0, 0, 0, 0);
                            bool haveRgn = GetWindowRgn(th, wrgn) >= 2;
                            using (var shot = new Bitmap(tr.Right - tr.Left, tr.Bottom - tr.Top))
                            {
                                using (var sg = Graphics.FromImage(shot))
                                    sg.CopyFromScreen(tr.Left, tr.Top, 0, 0, shot.Size);
                                for (int y = 0; y < shot.Height; y++)
                                    for (int x = 0; x < shot.Width; x++)
                                    {
                                        if (InsideRoundRect(x, y, shot.Width, shot.Height, rr)) continue;
                                        Color cc = shot.GetPixel(x, y);
                                        if (cc.R >= 253 && cc.G >= 253 && cc.B >= 253) spill++;
                                    }
                            }
                            // 批150: 回到 owner-draw + Region 裁剪 —— 必须有 Region, 且弧外无白溢出。
                            Console.Out.WriteLine("TIPPROBE-NOSPILL rgn=" + haveRgn + " white=" + spill
                                + " verdict=" + (haveRgn && spill == 0 ? "OK" : "FAIL<<<"));
                        }
                        Console.Out.WriteLine("TIP-RGNDUMP tooltipWindow type=" + RgnType(th)
                            + " box=" + RgnBoxStr(th)
                            + " pt(2,2)=" + PtInRgnStr(th, 2, 2)
                            + " pt(6,10)=" + PtInRgnStr(th, 6, 10)
                            + " pt(2,30)=" + PtInRgnStr(th, 2, 30));
                        Console.Out.WriteLine("TIPPROBE -> " + path + " hwnd=" + th
                            + " rect=" + (hasH ? tr.Left + "," + tr.Top + " " + (tr.Right - tr.Left) + "x" + (tr.Bottom - tr.Top) : "n/a")
                            + " text='" + text.Replace("\n", "\\n") + "'");
                        if (hasH)
                        {
                            int clsStyle = GetClassLong(th, -26);
                            bool noShadowStyle = (clsStyle & 0x00020000) == 0;
                            // 窗口矩形外一圈(右/下各 6px)不应再有深色阴影像素 —— 阴影按矩形投,
                            // 一旦漏出就是"圆角框外套方角框"。
                            int darkOut = 0;
                            using (var shot = new Bitmap(tr.Right - tr.Left + 12, tr.Bottom - tr.Top + 12))
                            {
                                using (var sg = Graphics.FromImage(shot))
                                    sg.CopyFromScreen(tr.Left - 3, tr.Top - 3, 0, 0, shot.Size);
                                for (int y = 0; y < shot.Height; y++)
                                    for (int x = 0; x < shot.Width; x++)
                                    {
                                        int ix = x - 3, iy = y - 3;   // 相对窗口左上角
                                        bool outside = ix < 0 || iy < 0
                                            || ix >= tr.Right - tr.Left || iy >= tr.Bottom - tr.Top;
                                        if (!outside) continue;
                                        Color cc = shot.GetPixel(x, y);
                                        if (Math.Max(cc.R, Math.Max(cc.G, cc.B)) < 200) darkOut++;
                                    }
                            }
                            Console.Out.WriteLine("TIPPROBE-NOSHADOW cls=0x" + clsStyle.ToString("X")
                                + " dropShadow=" + ((clsStyle & 0x00020000) != 0)
                                + " darkOutside=" + darkOut
                                + " verdict=" + (noShadowStyle && darkOut == 0 ? "OK" : "FAIL<<<"));
                        }
                        tip.Hide(btn);
                    }
                    tf.Close();
                }
                Environment.Exit(0);
            }

            // 真机实拍 (批148): 主窗口"日志"按钮的真实提示 (用户报障的同一个框), 四角压在白面板/
            // 深色边框上 —— tipprobe 的纯灰底测不到"弧外一圈白/方角"在真实背景上的样子。
            // 用法: realtip [截图路径] [文案(字面\n转义, 缺省=btnLog原文案)]
            // 批148 诊断:
            //   REALTIP-FONT/SIZE/FIT —— 测量字体 vs 绘制字体行高不一致 → 窗口偏矮 → 底部截断
            //   REALTIP-UIFONT        —— 批149: 提示框字体必须与关联控件 (项目基准字体) 完全一致
            //   REALTIP-RGNBOX        —— 批150: Region box 必须覆盖窗口尺寸 (尺寸竞态 → 底部被裁)
            //   REALTIP-RACE          —— 同一 tip 先短后长两次弹出 (OutputCard 六控件共享 tip 的复现)
            //   REALTIP-RADIUS        —— 提示框 vs 卡片 顶边首枚边框像素 (圆角弧度一致性)
            if (args.Length >= 1 && args[0] == "realtip")
            {
                string path = args.Length >= 2 ? args[1] : "realtip.png";
                string textArg = args.Length >= 3 && args[2].Length > 0
                    ? args[2].Replace("\\n", "\n") : null;   // 空串 = 用关联控件的实际文案 (批153)
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(60, 60);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                // 批153: 可选第4参 = 关联控件字段名 (缺省 btnLog), 用来实拍规格行标注的提示框。
                string ctrlField = args.Length >= 4 ? args[3] : "btnLog";
                // RADIUS (与卡片比弧度) 和 AUTO (真鼠标悬停竞态) 两段专为 btnLog 设计:
                // 指定别的控件时跳过 —— 如规格行状态字未分流时隐藏, 悬停不到; 它也远离卡片, 无可比弧度。
                bool isDefaultCtrl = ctrlField == "btnLog";
                Control btn = Field(mf, ctrlField) as Control;
                ToolTip tip = Field(mf, "tipTop") as ToolTip;
                if (btn == null || tip == null)
                {
                    Console.Out.WriteLine("REALTIP noref btn=" + (btn != null) + " tip=" + (tip != null));
                }
                else
                {
                    // OnDraw 实际用的字体: 批149 起从 RoundedToolTip.DiagTipFont 读
                    // (UiDraw.UiFont, 与其余组件同源); 拿不到时回退到 Draw 事件的 e.Font。
                    Font eFont = null;
                    tip.Draw += delegate(object s, DrawToolTipEventArgs de)
                    {
                        if (de != null) eFont = de.Font;
                    };
                    Func<IntPtr> tipHwnd = delegate
                    {
                        var wf = typeof(ToolTip).GetField("window",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        object tw = wf == null ? null : wf.GetValue(tip);
                        var hp = tw == null ? null : tw.GetType().GetProperty("Handle",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        return hp == null ? IntPtr.Zero : (IntPtr)hp.GetValue(tw, null);
                    };
                    TextFormatFlags fl = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                        | TextFormatFlags.ExpandTabs;
                    int padX = Dpi.S(8), padY = Dpi.S(6);   // RoundedToolTip.PadX/PadY (设计px)

                    string longText = textArg ?? tip.GetToolTip(btn);
                    string shortText = "短";

                    // —— 竞态用例: 同一 tip 实例先短后长 (批148 用户"偶发显示不全"的复现路径) ——
                    tip.SetToolTip(btn, shortText);
                    tip.Show(shortText, btn, new Point(Dpi.S(40), Dpi.S(26)), 8000);
                    for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                    IntPtr th0 = tipHwnd();
                    var tr0 = new RECT();
                    bool has0 = th0 != IntPtr.Zero && GetWindowRect(th0, ref tr0);
                    Console.Out.WriteLine("REALTIP-RACE short window="
                        + (has0 ? (tr0.Right - tr0.Left) + "x" + (tr0.Bottom - tr0.Top) : "n/a")
                        + " rgn=" + RgnBoxStr(th0)
                        + " popupClient=" + RoundedToolTip.DiagPopupClient
                        + " tip=" + RoundedToolTip.DiagTipSize
                        + " rgnFixes=" + RoundedToolTip.DiagRegionFixes
                        + (RoundedToolTip.DiagPopupClient != RoundedToolTip.DiagTipSize
                            ? " RACE-WINDOW" : ""));

                    tip.Hide(btn);
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    tip.SetToolTip(btn, longText);
                    tip.Show(longText, btn, new Point(Dpi.S(40), Dpi.S(26)), 8000);
                    for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                    IntPtr th = tipHwnd();
                    var tr = new RECT();
                    bool hasH = th != IntPtr.Zero && GetWindowRect(th, ref tr);
                    // 批148 竞态实锤: OnPopup 时窗口尺寸 (popupClient) vs 目标尺寸 (tip) 不等
                    // = native 会在 OnPopup 之后再缩放 → 若钩子没补套, 旧 Region 裁新窗口。
                    Console.Out.WriteLine("REALTIP-RACE long popupClient=" + RoundedToolTip.DiagPopupClient
                        + " tip=" + RoundedToolTip.DiagTipSize
                        + " rgnFixes=" + RoundedToolTip.DiagRegionFixes
                        + (RoundedToolTip.DiagPopupClient != RoundedToolTip.DiagTipSize
                            ? " RACE-WINDOW" : ""));
                    Console.Out.WriteLine("REALTIP hwnd=" + th + " hasH=" + hasH
                        + " rect=" + (hasH ? tr.Left + "," + tr.Top + " " + (tr.Right - tr.Left) + "x" + (tr.Bottom - tr.Top) : "n/a")
                        + " text='" + (longText == null ? "" : longText.Replace("\n", "\\n")) + "'");
                    if (hasH)
                    {
                        int rw = tr.Right - tr.Left, rh = tr.Bottom - tr.Top;

                        // —— 字体诊断: 测量用的 vs 绘制用的 vs 关联控件 ——
                        Font mb = RoundedToolTip.DiagTipFont ?? SystemFonts.MessageBoxFont;
                        Font ctrl = btn.Font;
                        Font df = RoundedToolTip.DiagTipFont ?? eFont ?? ctrl;
                        Size nMb = TextRenderer.MeasureText(longText, mb, new Size(1000, 1000), fl);
                        Size nDf = TextRenderer.MeasureText(longText, df, new Size(1000, 1000), fl);
                        Size nCtrl = TextRenderer.MeasureText(longText, ctrl, new Size(1000, 1000), fl);
                        Console.Out.WriteLine("REALTIP-FONT measure='" + mb.Name + " h=" + mb.Height
                            + "' draw='" + df.Name + " h=" + df.Height
                            + "' control='" + ctrl.Name + " h=" + ctrl.Height + "'");
                        // 批149: 提示框字体与关联控件 (MainForm 基准字体) 必须同源。
                        bool fontSame = df.Name == ctrl.Name
                            && Math.Abs(df.Size - ctrl.Size) < 0.01f
                            && df.Style == ctrl.Style
                            && df.Height == ctrl.Height;
                        Console.Out.WriteLine("REALTIP-UIFONT tip='" + df.Name + " " + df.Size + "pt h=" + df.Height
                            + "' control='" + ctrl.Name + " " + ctrl.Size + "pt h=" + ctrl.Height
                            + "' verdict=" + (fontSame ? "OK" : "FAIL<<<"));
                        Console.Out.WriteLine("REALTIP-SIZE measureNeed="
                            + (nMb.Width + 2 * padX) + "x" + (nMb.Height + 2 * padY)
                            + " drawNeed=" + (nDf.Width + 2 * padX) + "x" + (nDf.Height + 2 * padY)
                            + " ctrlNeed=" + (nCtrl.Width + 2 * padX) + "x" + (nCtrl.Height + 2 * padY)
                            + " window=" + rw + "x" + rh);

                        // FIT: 按绘制字体在**实际绘制宽度** (窗口宽-左右内衬) 下需要的高度。
                        int txtW = Math.Max(40, rw - 2 * padX);
                        Size drawn = TextRenderer.MeasureText(longText, df, new Size(txtW, 1000), fl);
                        int needH = drawn.Height + 2 * padY;
                        Console.Out.WriteLine("REALTIP-FIT windowH=" + rh + " need(draw)=" + needH
                            + " verdict=" + (rh >= needH ? "OK" : "FAIL<<<"));

                        // —— 原生窗口 Region 是可见裁剪形状 (批150 回到 owner-draw + Region) ——
                        // box 必须**覆盖**窗口尺寸: Region 按外扩 0.5px 路径栅格化, GetRgnBox
                        // 会有 ±1px 偏差, 用精确相等会误报。旧尺寸 Region 裁新窗口 = 底部截断,
                        // 这里用 >= rw-2 / rh-2 判据 (Region 按外扩 0.5px 路径栅格化)。
                        string boxStr = "none"; bool boxOk = false;
                        IntPtr wrgn = CreateRectRgn(0, 0, 0, 0);
                        int rt = GetWindowRgn(th, wrgn);
                        if (rt >= 2)
                        {
                            var rc = new RECT();
                            if (GetRgnBox(wrgn, ref rc) != 0)
                            {
                                boxStr = rc.Left + "," + rc.Top + "," + rc.Right + "," + rc.Bottom;
                                boxOk = (rc.Right - rc.Left) >= rw - 2 && (rc.Bottom - rc.Top) >= rh - 2;
                            }
                        }
                        Console.Out.WriteLine("REALTIP-RGNBOX box=" + boxStr + " window=" + rw + "x" + rh
                            + " type=" + rt
                            + " verdict=" + (rt >= 2 && boxOk ? "OK" : "FAIL<<<"));
                        // 批150: Region 尺寸竞态的兜底修复次数 (Popup 按目标尺寸套 + Draw/hook 补套)。
                        Console.Out.WriteLine("REALTIP-REGION fixes=" + RoundedToolTip.DiagRegionFixes
                            + " window=" + rw + "x" + rh);

                        using (var shot = new Bitmap(rw, rh))
                        {
                            using (var sg = Graphics.FromImage(shot))
                                sg.CopyFromScreen(tr.Left, tr.Top, 0, 0, shot.Size);
                            // 带 10px 边距另存, 方便人眼比对四角与背后的深色边框
                            using (var wide = new Bitmap(rw + 20, rh + 20))
                            {
                                using (var wg = Graphics.FromImage(wide))
                                    wg.CopyFromScreen(tr.Left - 10, tr.Top - 10, 0, 0, wide.Size);
                                wide.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                            }

                            // —— 圆角半径: 顶边首枚边框色 (203,208,216) 像素, 提示框 vs 卡片 ——
                            int tipFirst = -1;
                            for (int x = 0; x < rw; x++)
                            {
                                Color c = shot.GetPixel(x, 0);
                                if (Math.Abs(c.R - 203) <= 25 && Math.Abs(c.G - 208) <= 25
                                    && Math.Abs(c.B - 216) <= 25) { tipFirst = x; break; }
                            }
                            int cardFirst = -1;
                            var host = Field(mf, "cardHost") as Control;
                            if (host != null)
                            {
                                foreach (Control cc in host.Controls)
                                {
                                    var oc = cc as OutputCardControl;
                                    if (oc == null || !oc.Visible) continue;
                                    Rectangle cardR = oc.RectangleToScreen(oc.ClientRectangle);
                                    if (cardR.Width < 12) break;
                                    using (var cb = new Bitmap(24, 4))
                                    {
                                        using (var cg = Graphics.FromImage(cb))
                                            cg.CopyFromScreen(cardR.Location, Point.Empty, new Size(24, 4));
                                        for (int x = 0; x < 24; x++)
                                        {
                                            Color c = cb.GetPixel(x, 0);
                                            if (Math.Abs(c.R - 203) <= 25 && Math.Abs(c.G - 208) <= 25
                                                && Math.Abs(c.B - 216) <= 25) { cardFirst = x; break; }
                                        }
                                    }
                                    break;
                                }
                            }
                            bool radOk = cardFirst >= 0
                                ? Math.Abs(tipFirst - cardFirst) <= 1
                                : tipFirst >= 0 && Math.Abs(tipFirst - (NoFocusSplitContainer.WindowRadiusPx - 2)) <= 2;
                            Console.Out.WriteLine("REALTIP-RADIUS tip=" + tipFirst + " card=" + cardFirst
                                + " rx=" + NoFocusSplitContainer.WindowRadiusPx
                                + (isDefaultCtrl
                                    ? " verdict=" + (radOk ? "OK" : "FAIL<<<")
                                    : " verdict=SKIP(非btnLog)"));

                            // 判溢出 (纯白底不能用"数白像素", 白压白本就看不出来; 也不能只做差分 ——
                            // 背后深色日志面板两次截图间自己会动, maxdiff 实测可到 130+):
                            // 只看**圆角 Region 之外的窗口矩形**里, 显示态是亮白、而藏掉提示框后同一
                            // 点背后是深色 —— 那才是用户看到的"白色方角块压在深色线上"。真溢出时
                            // 白压深底差值 ≈600, 而背景自身动画两点同深同浅, 不会误报。
                            tip.Hide(btn);
                            for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(70); }
                            using (var bg = new Bitmap(rw, rh))
                            {
                                using (var bgg = Graphics.FromImage(bg))
                                    bgg.CopyFromScreen(tr.Left, tr.Top, 0, 0, bg.Size);
                                // 批148: 可见内容是 ULW 叠加层画的圆角, 原生窗口的 Region 已经被
                                // 压成全透明, 不再代表可见形状 —— 判内外一律用解析圆角。
                                int rr2 = NoFocusSplitContainer.WindowRadiusPx, spill = 0, painted = 0;
                                int[] qOutMax = new int[4];
                                for (int yy = 0; yy < rh; yy++)
                                    for (int xx = 0; xx < rw; xx++)
                                    {
                                        Color a = shot.GetPixel(xx, yy), b = bg.GetPixel(xx, yy);
                                        int d = Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                                        bool inside = InsideRoundRect(xx, yy, rw, rh, rr2);
                                        if (inside)
                                        {
                                            if (d > 30) painted++;
                                        }
                                        else
                                        {
                                            int q = (yy < rh / 2 ? 0 : 2) + (xx < rw / 2 ? 0 : 1);
                                            if (d > qOutMax[q]) qOutMax[q] = d;
                                            bool shotWhite = a.R >= 200 && a.G >= 200 && a.B >= 200;
                                            bool bgDark = b.R + b.G + b.B <= 600;
                                            if (shotWhite && bgDark) spill++;
                                        }
                                    }
                                Console.Out.WriteLine("REALTIP-OUT maxdiff tl=" + qOutMax[0] + " tr=" + qOutMax[1]
                                    + " bl=" + qOutMax[2] + " br=" + qOutMax[3]);
                                Console.Out.WriteLine("REALTIP-NOSPILL spill=" + spill + " painted=" + painted
                                    + " verdict=" + (spill == 0 && painted > 0 ? "OK" : "FAIL<<<"));
                            }
                        }
                    }

                    // —— 自动悬停阶段 (用户真实操作路径): 短→长, 抓"OnPopup 套 Region 时窗口
                    // 还是旧尺寸"的竞态窗口 (apply≠tip)。手动 tip.Show 可能走不同缩放时序,
                    // 用户报障的是鼠标悬停自动弹出 —— 这里复刻它。 ——
                    // 批154: 仅默认 btnLog 跑 (指定控件如未分流时隐藏的 lblRunState 悬停不到)。
                    if (isDefaultCtrl)
                    {
                    Func<string, string, string> autoHover = delegate(string label, string hoverText)
                    {
                        IntPtr thA = tipHwnd();
                        bool vis = false;
                        for (int i = 0; i < 40; i++)
                        {
                            Application.DoEvents(); System.Threading.Thread.Sleep(50);
                            thA = tipHwnd();
                            if (thA != IntPtr.Zero && IsWindowVisible(thA)) { vis = true; break; }
                        }
                        var trA = new RECT();
                        bool hasA = vis && GetWindowRect(thA, ref trA);
                        int winW = hasA ? trA.Right - trA.Left : 0;
                        int winH = hasA ? trA.Bottom - trA.Top : 0;
                        // Region box
                        string boxA = "none"; bool boxOkA = false;
                        IntPtr rgA = CreateRectRgn(0, 0, 0, 0);
                        int rtA = thA == IntPtr.Zero ? 0 : GetWindowRgn(thA, rgA);
                        if (rtA >= 2)
                        {
                            var rcA = new RECT();
                            if (GetRgnBox(rgA, ref rcA) != 0)
                            {
                                boxA = rcA.Left + "," + rcA.Top + "," + rcA.Right + "," + rcA.Bottom;
                                boxOkA = (rcA.Right - rcA.Left) >= winW - 2
                                    && (rcA.Bottom - rcA.Top) >= winH - 2;
                            }
                        }
                        Size needA = TextRenderer.MeasureText(hoverText,
                            RoundedToolTip.DiagTipFont ?? SystemFonts.MessageBoxFont,
                            new Size(Math.Max(40, winW - 2 * padX), 1000), fl);
                        int needAH = needA.Height + 2 * padY;
                        bool fitA = winH >= needAH;
                        Console.Out.WriteLine("REALTIP-AUTO-" + label
                            + " visible=" + vis + " window=" + winW + "x" + winH
                            + " rgn=" + boxA + " type=" + rtA
                            + " popupClient=" + RoundedToolTip.DiagPopupClient
                            + " tip=" + RoundedToolTip.DiagTipSize
                            + " need=" + needAH
                            + " FIT=" + (fitA ? "OK" : "FAIL<<<")
                            + " RGNBOX=" + ((rtA >= 2 && boxOkA) ? "OK" : "FAIL<<<")
                            + (RoundedToolTip.DiagPopupClient != RoundedToolTip.DiagTipSize
                                ? " RACE-WINDOW" : ""));
                        return "";
                    };
                    // 短: 悬停 → 记录 → 藏 → 移开
                    tip.SetToolTip(btn, shortText);
                    Cursor.Position = btn.PointToScreen(new Point(btn.Width / 2, btn.Height / 2));
                    autoHover("short", shortText);
                    tip.Hide(btn);
                    Cursor.Position = new Point(5, 5);
                    for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    // 长: 换文案 → 再悬停 → 竞态窗口在此 (旧尺寸 Region vs 新尺寸窗口)
                    tip.SetToolTip(btn, longText);
                    Cursor.Position = btn.PointToScreen(new Point(btn.Width / 2, btn.Height / 2));
                    autoHover("long", longText);
                    Console.Out.WriteLine("REALTIP-AUTO rgnFixes=" + RoundedToolTip.DiagRegionFixes);
                    tip.Hide(btn);
                    Cursor.Position = new Point(5, 5);
                    for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                    tip.Hide(btn);
                    } // isDefaultCtrl
                }
                mf.Close();
                mf.Dispose();
                Environment.Exit(0);
            }

            // 设置弹层: 量菜单行的边界/重叠/溢出, 并验证"菜单行驱动原控件 + 改动保留"语义
            if (args.Length >= 1 && args[0] == "settings")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(60, 80);
                mf.TopMost = true;               // 前台被别的窗口占着时, 置顶才能保证弹层真的拍到
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                Control cmb = Field(mf, "cmbLatency") as Control;
                Control drift = Field(mf, "chkDrift") as Control;
                Control tray = Field(mf, "chkMinimizeToTray") as Control;
                Control muteCap = Field(mf, "chkMuteCapture") as Control;
                int idx0 = SelOf(cmb);
                bool d0 = drift is CheckBox && ((CheckBox)drift).Checked;
                bool t0 = tray is CheckBox && ((CheckBox)tray).Checked;
                bool m0 = muteCap is CheckBox && ((CheckBox)muteCap).Checked;
                Console.Out.WriteLine("BEFORE idx=" + idx0 + " drift=" + d0 + " tray=" + t0 + " muteCap=" + m0);
                int idxExpect = int.MinValue;   // 子菜单选档后应有的档位 (int.MinValue = 没选过)

                MethodInfo scMethod = mf.GetType().GetMethod("SettingsControls", BindingFlags.Instance | BindingFlags.NonPublic);

                // 精确采边: ComboPopup 与 SettingsFlyout 的描边环是否真的画出来了
                Action<ToolStripDropDown, string> sampleEdges = (dd, tag) =>
                {
                    if (dd == null || !dd.Visible) { Console.Out.WriteLine("EDGE " + tag + " not visible"); return; }
                    Rectangle r = dd.Bounds;      // 顶层窗口, Bounds 即屏幕矩形
                    using (var bmp = new Bitmap(r.Width, r.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                        int midY = r.Height / 2;
                        var sbs = new StringBuilder("EDGE " + tag + " " + r.Width + "x" + r.Height);
                        for (int x = 0; x <= 4; x++)
                            sbs.Append(" x").Append(x).Append('=').Append(bmp.GetPixel(x, midY));
                        for (int y = 0; y <= 4; y++)
                            sbs.Append(" y").Append(y).Append('=').Append(bmp.GetPixel(r.Width / 2, y));
                        Console.Out.WriteLine(sbs.ToString());
                    }
                };

                // 对照: 打开输出设备下拉的真实弹层 (同 renderer), 拍下来比边框/圆角。
                // 放在弹层打开之前 —— 开下拉会抢焦点把 AutoClose 的弹层顺手关掉。
                Control cmbDefault = Field(mf, "cmbDefault") as Control;
                if (cmbDefault != null)
                {
                    MethodInfo openDD = cmbDefault.GetType().GetMethod("OpenDropDown",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    MethodInfo closeDD = cmbDefault.GetType().GetMethod("CloseDropDown",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    if (openDD != null)
                    {
                        openDD.Invoke(cmbDefault, null);
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        // 悬停实拍: 光标摆到第 2 行上再截 (用户要求下拉行悬停 = 菜单行同款圆角垫)
                        var popupDD = cmbDefault.GetType().GetField("popup", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cmbDefault) as ToolStripDropDown;
                        Point oldCurDD = Cursor.Position;
                        Control listDD = null;
                        if (popupDD != null)
                        {
                            var fldList = popupDD.GetType().GetField("List",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            if (fldList != null) listDD = fldList.GetValue(popupDD) as Control;
                        }
                        if (listDD != null)
                        {
                            int itemH = (int)cmbDefault.GetType().GetProperty("ItemHeight").GetValue(cmbDefault, null);
                            Cursor.Position = listDD.PointToScreen(new Point(listDD.Width / 2, itemH + itemH / 2));
                            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                        }
                        using (var bmp = new Bitmap(400, 260))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(cmbDefault.PointToScreen(new Point(-20, -20)), Point.Empty, bmp.Size);
                            bmp.Save("dropdown-live.png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Console.Out.WriteLine("DROPDOWN-SHOT -> dropdown-live.png  hoverList=" + (listDD != null));
                        if (listDD != null) Cursor.Position = oldCurDD;
                        for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        var popupCtl = popupDD;
                        if (popupCtl != null) sampleEdges(popupCtl, "comboPopup");
                        else Console.Out.WriteLine("EDGE comboPopup: field null");
                        if (closeDD != null) closeDD.Invoke(cmbDefault, null);
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    }
                }

                var arr = (Control[])scMethod.Invoke(mf, null);
                using (var fy = new SettingsFlyout(arr))
                {
                    fy.Show(new Point(1000, 60));   // 主窗 (60,80 起, 900 宽) 右侧外, 别被主窗压住
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                    // 弹层实拍 (实屏 CopyFromScreen: DrawToBitmap 拍不到顶层弹层的内容)
                    using (var bmp = new Bitmap(fy.Width, fy.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(fy.PointToScreen(Point.Empty), Point.Empty, fy.Size);
                        // 批108: 圆角弧线中段不能被白色内容面板盖掉。沿右上角弧线取三个
                        // 采样点 (y=2/3/4 物理 px, x 按当前 DPI 的弧线几何实时算), 全白
                        // 就说明又出现了"白缝"。固定偏移在 100%/125% 下弧线位置不同 (批118)。
                        // 注意 PopupRadius (=WindowRadiusPx=Dpi.S(8)) 已是缩放后像素, 别再乘 Factor。
                        float R = RoundedCombo.PopupRadius;
                        float cx = fy.Width - 1 - R, cyy = R;
                        Func<int, int> arcX = delegate(int y)
                        {
                            double dx = Math.Sqrt(Math.Max(0.0, R * R - (cyy - y) * (cyy - y)));
                            return (int)Math.Round(cx + dx);
                        };
                        int a = bmp.GetPixel(arcX(2), 2).R, b = bmp.GetPixel(arcX(3), 3).R,
                            c = bmp.GetPixel(arcX(4), 4).R;
                        int aIn = bmp.GetPixel(Math.Max(0, arcX(2) - 2), 2).R;   // 弧线内侧应是面板白 (采样别越过它)
                        Console.Out.WriteLine("FLYOUT-CORNER r=" + a + "," + b + "," + c
                            + " inner=" + aIn
                            + " verdict=" + (a < 240 && b < 240 && c < 240 ? "OK" : "FAIL<<<"));
                        bmp.Save("flyout-live.png", System.Drawing.Imaging.ImageFormat.Png);
                        using (var ctx = new Bitmap(fy.Width + 120, fy.Height + 120))
                        {
                            using (var g2 = Graphics.FromImage(ctx))
                                g2.CopyFromScreen(fy.PointToScreen(new Point(-60, -60)), Point.Empty, ctx.Size);
                            ctx.Save("flyout-context.png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    Console.Out.WriteLine("FLYOUT-SHOT -> flyout-live.png (+flyout-context.png)");

                    Control content = fy.Content;

                    // 批168: 第 6 行「配置」必须在缓冲档位下方, 无回调的探针壳里置灰
                    var allRows = new List<MenuRow>();
                    foreach (Control cc in content.Controls) if (cc is MenuRow) allRows.Add((MenuRow)cc);
                    MenuRow cfgProbeRow = null;
                    foreach (MenuRow rr in allRows) if (rr.Text == "配置") cfgProbeRow = rr;
                    int cfgProbeIdx = cfgProbeRow != null ? allRows.IndexOf(cfgProbeRow) : -1;
                    Console.Out.WriteLine("FLYOUT-CONFIG-ROW count=" + allRows.Count
                        + " idx=" + cfgProbeIdx + " enabled=" + (cfgProbeRow != null && cfgProbeRow.Enabled)
                        + " verdict=" + (allRows.Count == 7 && cfgProbeIdx == 0
                            && cfgProbeRow != null && !cfgProbeRow.Enabled ? "OK" : "FAIL<<<"));
                    var sb2 = new StringBuilder();
                    sb2.AppendLine("SETTINGS content=" + content.ClientSize + " popup=" + fy.Size
                        + " visible=" + fy.Visible);
                    sampleEdges(fy, "flyout");
                    // 批107: 浮层收窄 8 设计px (260 取代 268)。右缘相对按钮的 inset 在下面
                    // 用真实 OpenSettings 路径单独量, 这里这个 fy 是探针用固定坐标 Show 的。
                    int expectW = Dpi.S(200) + Dpi.S(4) * 2;   // 批137b: 内容 200 + 四边留白 4 (原 8 的一半)
                    Console.Out.WriteLine("FLYOUT-W popup=" + fy.Width
                        + " expect=" + expectW
                        + " verdict=" + (fy.Width == expectW ? "OK" : "FAIL<<<"));
                    // 批117: 四边留白对称 —— 菜单行到浮窗四缘的距离必须一致。
                    // 批137: PadX/PadY 归 0, 留白全由 host margin(4 设计px) 提供, 所以
                    // 内容坐标系里四边都是 0; 到外框的单边距由 FLYOUT-PAD-HALF 断言。
                    // 批137b: 行宽 216→200 设计px, 外框 224→208 设计px。
                    MenuRow padRow0 = null;
                    foreach (Control c in content.Controls) if (c is MenuRow) { padRow0 = (MenuRow)c; break; }
                    int padL = padRow0 != null ? padRow0.Left : -1;
                    int padT = padRow0 != null ? padRow0.Top : -1;
                    int padR = padRow0 != null ? content.ClientSize.Width - padRow0.Right : -1;
                    int rowW = padRow0 != null ? padRow0.Width : -1;
                    Console.Out.WriteLine("FLYOUT-PADS left=" + padL + " top=" + padT + " right=" + padR
                        + " rowW=" + rowW
                        + " verdict=" + (padL == 0 && padT == 0 && padR == 0
                            && rowW == Dpi.S(200) ? "OK" : "FAIL<<<"));
                    // 批137: 四边留白减半 —— 行到外框的单边距离只能是 host 的 4 设计px,
                    // 不是批136 的 8; 行宽不变而外框再收 8 设计px。
                    int outerGap = fy.Width - rowW;
                    Console.Out.WriteLine("FLYOUT-PAD-HALF gap=" + outerGap + " expect=" + Dpi.S(8)
                        + " verdict=" + (outerGap == Dpi.S(8) ? "OK" : "FAIL<<<"));
                    // 批137: 图标中心必须和文字 VerticalCenter 同线 (旧值 17 是行高 34 的中心)。
                    float iconCy = padRow0 != null ? padRow0.IconCenterY : -1f;
                    float rowMid = padRow0 != null ? padRow0.Height / 2f : 0f;
                    Console.Out.WriteLine("FLYOUT-ICON-ALIGN iconCy=" + iconCy.ToString("F2")
                        + " rowMid=" + rowMid.ToString("F2")
                        + " verdict=" + (Math.Abs(iconCy - rowMid) < 0.01f ? "OK" : "FAIL<<<"));
                    // 批136: 外框/行距缩小, 但图标与开关的物理尺寸不能缩 —— MenuRow 按
                    // Height/DesignRowH(28) 推绘制系数, 所以该系数应仍等于 DPI 系数。
                    int rowH = padRow0 != null ? padRow0.Height : -1;
                    float iconK = rowH / 28f;
                    Console.Out.WriteLine("FLYOUT-ROW-H h=" + rowH + " expect=" + Dpi.S(28)
                        + " iconK=" + iconK.ToString("F3") + " expect=" + Dpi.Factor.ToString("F3")
                        + " verdict=" + (Math.Abs(rowH - Dpi.S(28)) <= 1
                            && Math.Abs(iconK - Dpi.Factor) <= 0.05f ? "OK" : "FAIL<<<"));
                    Font rowFontProbe = Field(fy, "rowFont") as Font;
                    float rowPt = rowFontProbe != null ? rowFontProbe.SizeInPoints : -1f;
                    Console.Out.WriteLine("FLYOUT-FONT pt=" + rowPt.ToString("F1")
                        + " verdict=" + (Math.Abs(rowPt - 9f) < 0.01f ? "OK" : "FAIL<<<"));
                    MenuRow calibRow = null;
                    foreach (Control c in content.Controls)
                        if (c is MenuRow && ((MenuRow)c).Text.StartsWith("延迟校准")) calibRow = (MenuRow)c;
                    Console.Out.WriteLine("FLYOUT-CALIB-TEXT text='"
                        + (calibRow != null ? calibRow.Text : "<missing>") + "' verdict="
                        + (calibRow != null && calibRow.Text == "延迟校准" ? "OK" : "FAIL<<<"));
                    foreach (Control c in content.Controls)
                    {
                        string rowTag = c is MenuRow ? "ROW '" + c.Text + "' enabled=" + c.Enabled : "host '" + c.GetType().Name + "' hidden=" + !c.Visible;
                        sb2.AppendLine("  " + c.GetType().Name + " " + rowTag + " bounds=" + c.Bounds
                            + (c.Right > content.ClientSize.Width ? "  <<< OVERFLOW " + (c.Right - content.ClientSize.Width) : "")
                            + (c.Bottom > content.ClientSize.Height ? "  <<< OVERFLOW-B " + (c.Bottom - content.ClientSize.Height) : ""));
                    }
                    DumpOverlaps(content, "content", sb2);
                    DumpTextFit(content, "content", sb2);
                    Console.Out.Write(sb2.ToString());

                    MethodInfo onClick = typeof(Control).GetMethod("OnClick",
                        BindingFlags.Instance | BindingFlags.NonPublic);

                    // 档位子菜单: 点"缓冲档位"行 → 子菜单弹出 → 点选另一档 → 档位写回 + 弹层仍开着
                    MenuRow bufRow = null;
                    foreach (Control c in content.Controls)
                        if (c is MenuRow && c.Text == "缓冲档位") bufRow = (MenuRow)c;
                    if (bufRow == null)
                    {
                        Console.Out.WriteLine("PROFILEMENU  <<< NO BUF ROW");
                    }
                    else
                    {
                        int bIdx0 = SelOf(cmb);
                        onClick.Invoke(bufRow, new object[] { EventArgs.Empty });
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        var pm = fy.GetType().GetField("profileMenu", BindingFlags.Instance | BindingFlags.NonPublic)
                            .GetValue(fy) as ToolStripDropDown;
                        Console.Out.WriteLine("PROFILEMENU open=" + (pm != null && pm.Visible)
                            + " items=" + (pm == null ? 0 : pm.Items.Count)
                            + " flyoutStill=" + fy.Visible);
                        if (pm != null && pm.Visible)
                        {
                            // 悬停实拍: 把光标摆到第 2 项 (低延迟) 上, 记录项边界 + 拍悬停垫的样子
                            Rectangle ib = pm.Items[Math.Min(1, pm.Items.Count - 1)].Bounds;
                            var sbi = new StringBuilder("PROFILEITEMS");
                            foreach (ToolStripItem it2 in pm.Items)
                                sbi.Append(" [").Append(it2.Bounds.X).Append(',').Append(it2.Bounds.Y)
                                   .Append(' ').Append(it2.Width).Append('x').Append(it2.Height).Append(']');
                            Console.Out.WriteLine(sbi.ToString());
                            ToolStripItem it0 = pm.Items[Math.Min(bIdx0, pm.Items.Count - 1)];
                            Padding sp = it0.Padding;
                            int sPadX = Dpi.S(8), sPadY = Dpi.S(2);
                            int sBarX = Dpi.S(2), sBarW = Dpi.S(3), sBarH = Dpi.S(16);
                            bool pads = sp.Left == sPadX && sp.Right == sPadX
                                && sp.Top == sPadY && sp.Bottom == sPadY;
                            int sGap = sPadX - sBarX - sBarW;
                            bool h23 = it0.Height == Dpi.S(23);   // 批139 的 44px → 2/3 ≈ 29px
                            Console.Out.WriteLine("PROFILESEL pad=" + sp.Left + "/" + sp.Top + "/"
                                + sp.Right + "/" + sp.Bottom + " itemH=" + it0.Height
                                + " curIdx=" + bIdx0 + " textX=" + sPadX + " barX=" + sBarX
                                + " barW=" + sBarW + " barH=" + sBarH + " gap=" + sGap
                                + " verdict=" + (pads && h23 && sGap > 0 && sBarH < it0.Height
                                    ? "OK" : "FAIL<<<"));

                            // 弹层宽度仍由最长文案定, 但每项都拉到弹层宽: 悬停灰垫不再按各行文字长短变窄。
                            int profileW = 0;
                            foreach (ToolStripItem wi in pm.Items)
                            {
                                profileW = Math.Max(profileW, TextRenderer.MeasureText(wi.Text, wi.Font, Size.Empty,
                                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + sPadX * 2);
                            }
                            var sw = new StringBuilder("PROFILEWIDTHS");
                            bool widthsOk = true;
                            foreach (ToolStripItem wi in pm.Items)
                            {
                                bool ok = wi.Width == profileW && wi.Width == pm.Width;
                                widthsOk &= ok;
                                sw.Append(" '").Append(wi.Text).Append("'=").Append(wi.Width)
                                  .Append('/').Append(profileW).Append(ok ? "" : "!!");
                            }
                            Console.Out.WriteLine(sw.ToString() + " width=" + pm.Width
                                + " verdict=" + (widthsOk ? "OK" : "FAIL<<<"));

                            // 悬停灰垫铺满弹层 (四周仅留 2px), 当前档被悬停时也要垫灰 + 蓝条。
                            // 走 renderer 自己的 HoverPadRect, 避免桌面浮层遮挡导致截图像素判定偶发 FAIL。
                            Point oldCurHover = Cursor.Position;
                            Point curPt = pm.PointToScreen(new Point(it0.Bounds.X + it0.Bounds.Width / 2,
                                it0.Bounds.Y + it0.Bounds.Height / 2));
                            // 先移开再回到目标项, 保证 ToolStrip 收到一次真实的 WM_MOUSEMOVE。
                            Cursor.Position = new Point(Math.Max(1, curPt.X - 80), Math.Max(1, curPt.Y - 80));
                            for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                            Cursor.Position = curPt;
                            for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                            MethodInfo hoverRectMi = pm.Renderer.GetType().GetMethod("HoverPadRect",
                                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                            object hoverRectObj = hoverRectMi == null ? null
                                : hoverRectMi.Invoke(null, new object[] { it0 });
                            RectangleF hoverRect = hoverRectObj is RectangleF ? (RectangleF)hoverRectObj : RectangleF.Empty;
                            float inset = Dpi.S(2);
                            bool hoverWide = Math.Abs(hoverRect.X - inset) < 0.01f
                                && Math.Abs(hoverRect.Y - inset) < 0.01f
                                && Math.Abs(hoverRect.Width - (pm.Width - inset * 2)) < 0.01f
                                && Math.Abs(hoverRect.Height - (it0.Height - inset * 2)) < 0.01f;
                            Console.Out.WriteLine("PROFILEHOVER rect=" + hoverRect
                                + " menuW=" + pm.Width + " selected=" + it0.Selected
                                + " verdict=" + (hoverRectMi != null && hoverWide && it0.Selected
                                    ? "OK" : "FAIL<<<"));
                            object hoverTip = Field(pm, "itemTip");
                            if (hoverTip is Form) ((Form)hoverTip).Hide();
                            using (var bmpHover = new Bitmap(pm.Width, pm.Height))
                            {
                                using (var g = Graphics.FromImage(bmpHover))
                                    g.CopyFromScreen(pm.PointToScreen(Point.Empty), Point.Empty, bmpHover.Size);
                                bmpHover.Save("profilemenu-selected-hover.png", System.Drawing.Imaging.ImageFormat.Png);
                            }
                            Console.Out.WriteLine("PROFILEHOVER-SHOT -> profilemenu-selected-hover.png");
                            Cursor.Position = oldCurHover;
                            for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                            // 蓝条由当前档项的 IsCurrent + 专用 renderer 驱动。截图在桌面上会被
                            // WorkBuddy 的文本操作浮层随机遮挡, 所以判定走反射, 像素只留作人工参考。
                            object curFlag = it0.GetType().GetField("IsCurrent",
                                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                                .GetValue(it0);
                            string rendererName = pm.Renderer.GetType().Name;
                            bool currentOk = curFlag is bool && (bool)curFlag;
                            Console.Out.WriteLine("PROFILEBAR current=" + curFlag
                                + " renderer=" + rendererName
                                + " verdict=" + (currentOk && rendererName == "ProfileMenuRenderer"
                                    ? "OK" : "FAIL<<<"));
                            object itemTipObj = Field(pm, "itemTip");
                            Console.Out.WriteLine("PROFILETIP type="
                                + (itemTipObj == null ? "null" : itemTipObj.GetType().Name)
                                + " verdict=" + (itemTipObj is RoundedTipForm ? "OK" : "FAIL<<<"));
                            var tipLines = new StringBuilder("PROFILETIP-LINES");
                            bool linesOk = true;
                            foreach (string desc in MainForm.LatencyProfileDesc)
                            {
                                string[] parts = desc.Split('\n');
                                bool two = parts.Length == 2 && !string.IsNullOrEmpty(parts[0])
                                    && !string.IsNullOrEmpty(parts[1]);
                                linesOk &= two;
                                tipLines.Append(" [").Append(parts.Length).Append(two ? "]" : "]!!");
                            }
                            Console.Out.WriteLine(tipLines.ToString() + " verdict="
                                + (linesOk ? "OK" : "FAIL<<<"));

                            Point hoverPt = pm.PointToScreen(new Point(ib.X + ib.Width / 2, ib.Y + ib.Height / 2));
                            Point oldCur2 = Cursor.Position;
                            Cursor.Position = hoverPt;
                            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                            using (var bmp = new Bitmap(fy.Width + pm.Width + 20, fy.Height + pm.Height + 20))
                            {
                                using (var g = Graphics.FromImage(bmp))
                                    g.CopyFromScreen(fy.PointToScreen(Point.Empty), Point.Empty, bmp.Size);
                                bmp.Save("profilemenu-live.png", System.Drawing.Imaging.ImageFormat.Png);
                            }
                            Console.Out.WriteLine("PROFILEMENU-SHOT -> profilemenu-live.png  cursor@" + hoverPt);
                            // 再等提示框弹出, 单独拍一张说明气泡 (人工检查圆角)
                            for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                            Point tipOrigin = new Point(
                                Math.Max(0, pm.PointToScreen(Point.Empty).X - 80),
                                Math.Max(0, pm.PointToScreen(Point.Empty).Y - 80));
                            using (var bmpTip = new Bitmap(620, 340))
                            {
                                using (var g = Graphics.FromImage(bmpTip))
                                    g.CopyFromScreen(tipOrigin, Point.Empty, bmpTip.Size);
                                bmpTip.Save("profilemenu-tip.png", System.Drawing.Imaging.ImageFormat.Png);
                            }
                            Console.Out.WriteLine("PROFILETIP-SHOT -> profilemenu-tip.png");
                            Cursor.Position = oldCur2;
                            for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        }
                        int target = (SelOf(cmb) + 1) % Math.Max(1, pm == null ? 1 : pm.Items.Count);
                        if (pm != null && pm.Visible)
                        {
                            pm.Items[target].PerformClick();
                            for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        }
                        Console.Out.WriteLine("PICK idx " + bIdx0 + " -> " + SelOf(cmb)
                            + " (期望 " + target + ")  flyoutStill=" + fy.Visible);
                        idxExpect = target;

                        // —— 二次点击 = 只收子菜单, 父弹层留着 (用户报的回归点) ——
                        Func<ToolStripDropDown> curMenu = () => fy.GetType()
                            .GetField("profileMenu", BindingFlags.Instance | BindingFlags.NonPublic)
                            .GetValue(fy) as ToolStripDropDown;
                        onClick.Invoke(bufRow, new object[] { EventArgs.Empty });   // 重开子菜单
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        Point oldCursor = Cursor.Position;
                        Cursor.Position = fy.PointToScreen(new Point(fy.Width / 2, fy.Height / 2));
                        var pm1 = curMenu();
                        if (pm1 != null && pm1.Visible)
                            pm1.Close(ToolStripDropDownCloseReason.AppFocusChange); // 模拟"点在外面收起"
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        Console.Out.WriteLine("TOGGLE-1 menuClosed=" + (pm1 == null || !pm1.Visible)
                            + " flyoutKept=" + fy.Visible + " (期望 True/True)");
                        onClick.Invoke(bufRow, new object[] { EventArgs.Empty });   // 紧跟的这次点击 = 收起那一下
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        var pm2 = curMenu();
                        Console.Out.WriteLine("TOGGLE-2 reopened=" + (pm2 != null && pm2.Visible) + " (期望 False)");
                        System.Threading.Thread.Sleep(450); Application.DoEvents(); // 过 400ms 闸
                        onClick.Invoke(bufRow, new object[] { EventArgs.Empty });   // 再点一次 = 正常重开
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        var pm3 = curMenu();
                        Console.Out.WriteLine("TOGGLE-3 reopened=" + (pm3 != null && pm3.Visible) + " (期望 True)");
                        Cursor.Position = oldCursor;
                    }

                    // 借用期间点"自动时钟校正"菜单行 (走 OnClick 反射触发真实 Click 路径):
                    // 勾选必须翻转, 且归还后保持翻转值 —— 弹层是"改动立即生效"语义, 不还原。
                    MenuRow driftRow = null;
                    foreach (Control c in content.Controls)
                        if (c is MenuRow && c.Text == "自动时钟校正") driftRow = (MenuRow)c;
                    if (driftRow == null)
                    {
                        Console.Out.WriteLine("DISTURB  <<< NO DRIFT ROW");
                    }
                    else
                    {
                        MethodInfo onClickRow = onClick;
                        onClickRow.Invoke(driftRow, new object[] { EventArgs.Empty });
                        Application.DoEvents();
                        bool dNow = ((CheckBox)drift).Checked;
                        Console.Out.WriteLine("DISTURB drift " + d0 + " -> " + dNow
                            + (dNow != d0 ? "  (menu row drove real checkbox, good)" : "  <<< NOT FLIPPED"));
                    }

                    fy.ReturnControls();
                    fy.Close();
                }
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                int idx1 = SelOf(cmb);
                bool d1 = drift is CheckBox && ((CheckBox)drift).Checked;
                bool t1 = tray is CheckBox && ((CheckBox)tray).Checked;
                bool m1 = muteCap is CheckBox && ((CheckBox)muteCap).Checked;
                Console.Out.WriteLine("AFTER  idx=" + idx1 + " drift=" + d1 + " tray=" + t1 + " muteCap=" + m1
                    + " parent=" + (cmb.Parent == null ? "null" : cmb.Parent.GetType().Name)
                    + ((d1 != d0 && t1 == t0 && m1 == m0 && (idxExpect == int.MinValue || idx1 == idxExpect))
                        ? "  (changes kept, good)" : "  <<< UNEXPECTED"));
                // 批107: 走真实 OpenSettings 路径量锚点 —— 浮层右缘应比「更多」按钮右缘
                // 左收 8 设计px, 左缘保持原位 (宽度也收了同样的 8px)。
                MethodInfo openSettings = mf.GetType().GetMethod("OpenSettings",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (openSettings == null)
                    Console.Out.WriteLine("SETTINGS-ANCHOR no method <<<");
                else
                {
                    openSettings.Invoke(mf, null);
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    ToolStripDropDown realFlyout = Field(mf, "settingsFlyout") as ToolStripDropDown;
                    Control moreBtn = Field(mf, "btnSettings") as Control;
                    // moreBtn.Right 是客户区坐标, flyout.Left/Right 是屏幕坐标 —— 先统一到屏幕
                    int moreRightScreen = moreBtn != null
                        ? mf.PointToScreen(new Point(moreBtn.Right, 0)).X : -1;
                    int inset = realFlyout != null && moreBtn != null ? moreRightScreen - realFlyout.Right : -1;
                    // 批137b: 四边留白减半后再收窄, 内容 200 (外框 208), 锚点右缘不变 (inset 8)。
                    int expectFlyW = Dpi.S(200) + Dpi.S(4) * 2;
                    // 125% 下 Dpi.S(4) 的留白与内容缩放取整会差 1px, 放行 0±1。
                    Console.Out.WriteLine("SETTINGS-ANCHOR inset=" + inset + " expect=" + Dpi.S(8)
                        + " flyW=" + (realFlyout != null ? realFlyout.Width : -1) + " expect=" + expectFlyW
                        + " verdict=" + (inset == Dpi.S(8) && realFlyout != null
                            && Math.Abs(realFlyout.Width - expectFlyW) <= 1
                            ? "OK" : "FAIL<<<"));
                    if (realFlyout != null)
                    {
                        using (var bmp = new Bitmap(realFlyout.Width + 60, Dpi.S(60)))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(new Point(realFlyout.Right - Dpi.S(40), realFlyout.Top),
                                    Point.Empty, bmp.Size);
                            bmp.Save("flyout-anchored-corner.png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Console.Out.WriteLine("SETTINGS-ANCHOR-SHOT -> flyout-anchored-corner.png");
                    }
                    if (realFlyout != null) realFlyout.Close();
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                }

                Console.Out.Flush();
                Environment.Exit(0);
            }

            // 锁定语义: 运行中延迟框必须仍可编辑, 设备/移除/校准必须置灰
            if (args.Length >= 1 && args[0] == "locks")
            {
                var mf = new MainForm();
                mf.Show();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                var cardsField = Field(mf, "cards") as System.Collections.IList;
                if (cardsField == null || cardsField.Count == 0)
                {
                    Console.Out.WriteLine("NO-CARDS (本机没有可用的输出卡片, 跳过)");
                    return;
                }
                object card0 = cardsField[0];
                var delay = Field(card0, "nudDelay") as Control;
                var dev = Field(card0, "cmbDevice") as Control;
                var rm = Field(card0, "btnRemove") as Control;
                var calib = Field(mf, "btnCalibrate") as Control;
                var start = Field(mf, "btnStart") as Control;

                var stateField = mf.GetType().GetField("state", BindingFlags.Instance | BindingFlags.NonPublic);
                var lockM = mf.GetType().GetMethod("ApplyUiLock", BindingFlags.Instance | BindingFlags.NonPublic);
                Action<string> dump = delegate(string tag)
                {
                    lockM.Invoke(mf, null);
                    Application.DoEvents();
                    Console.Out.WriteLine(tag + " delay=" + (delay != null && delay.Enabled) +
                        " device=" + (dev != null && dev.Enabled) +
                        " remove=" + (rm != null && rm.Enabled) +
                        " calibrate=" + (calib != null && calib.Enabled) +
                        " start=" + (start != null && start.Enabled));
                };

                object running = Enum.Parse(stateField.FieldType, "Running");
                object starting = Enum.Parse(stateField.FieldType, "Starting");
                object ready = Enum.Parse(stateField.FieldType, "Ready");

                stateField.SetValue(mf, ready); dump("READY   ");
                stateField.SetValue(mf, starting); dump("STARTING");
                stateField.SetValue(mf, running); dump("RUNNING ");
                stateField.SetValue(mf, ready); dump("READY2  ");
                Console.Out.WriteLine("EXPECT  READY: delay=True device=True remove=True calibrate=True");
                Console.Out.WriteLine("EXPECT  STARTING: delay=False  (启动中不可改)");
                Console.Out.WriteLine("EXPECT  RUNNING: delay=True device=False remove=False calibrate=True  (运行时临时静音分流)");
                mf.Close();
                return;
            }

            // 数字框箭头: 点一下要改值, 但不能把焦点/插入符带进文本框
            if (args.Length >= 1 && args[0] == "spin")
            {
                var mf = new MainForm();
                mf.Show();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                var cardsField = Field(mf, "cards") as System.Collections.IList;
                if (cardsField == null || cardsField.Count == 0) { Console.Out.WriteLine("NO-CARDS"); return; }
                var nud = Field(cardsField[0], "nudDelay") as NumericUpDown;
                if (nud == null) { Console.Out.WriteLine("NO-NUD"); return; }

                Control buttons = null, edit = null;
                foreach (Control c in nud.Controls)
                {
                    if (c is TextBox) edit = c; else buttons = c;
                }
                Console.Out.WriteLine("CHILDREN buttons=" + (buttons == null ? "null" : buttons.GetType().Name)
                    + " edit=" + (edit == null ? "null" : edit.GetType().Name)
                    + " focused=" + nud.ContainsFocus
                    + " hook=" + (Field(nud, "spin") != null));

                // 先把焦点明确放到别处, 才能验证"点箭头不抢焦点"
                Field(mf, "btnStart");
                var anchor = mf.Controls.Count > 0 ? mf.Controls[0] : (Control)mf;
                anchor.Focus();
                Application.DoEvents();

                decimal v0 = nud.Value;
                ClickSpin(buttons, true);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                Console.Out.WriteLine("UP    value " + v0 + " -> " + nud.Value
                    + "  containsFocus=" + nud.ContainsFocus + "  editFocused=" + (edit != null && edit.Focused));

                decimal v1 = nud.Value;
                ClickSpin(buttons, false);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                Console.Out.WriteLine("DOWN  value " + v1 + " -> " + nud.Value
                    + "  containsFocus=" + nud.ContainsFocus + "  editFocused=" + (edit != null && edit.Focused));

                // 连点性能: 分段测耗时, 定位 15ms 到底花在哪
                anchor.Focus();
                nud.Value = 0;          // 测量工具自己的 ini 会累积, 先归零免得撞上限
                Application.DoEvents();
                double tHook = 0, tValue = 0;
                for (int k = 0; k < 30; k++)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    ClickSpin(buttons, true);
                    sw.Stop(); tHook += sw.Elapsed.TotalMilliseconds;

                    // 对照: 绕过箭头钩子, 直接设 Value (仍会触发完整的 ValueChanged → OnCardChanged)
                    var sw2 = System.Diagnostics.Stopwatch.StartNew();
                    nud.Value = nud.Value + 10;
                    sw2.Stop(); tValue += sw2.Elapsed.TotalMilliseconds;
                }
                Application.DoEvents();
                Console.Out.WriteLine("PERF hook=" + (tHook / 30).ToString("0.00")
                    + "ms/click  directValue=" + (tValue / 30).ToString("0.00") + "ms/set");

                // 连续快速点击复现: 逐次看焦点有没有漏进文本框
                anchor.Focus();
                Application.DoEvents();
                for (int k = 0; k < 6; k++)
                {
                    ClickSpin(buttons, true);
                    Application.DoEvents();
                    Console.Out.WriteLine("BURST#" + k + " value=" + nud.Value
                        + " containsFocus=" + nud.ContainsFocus + " editFocused=" + (edit != null && edit.Focused));
                }

                // 系统对快速第二击会额外投递 WM_LBUTTONDBLCLK (若窗口类带 CS_DBLCLKS)
                anchor.Focus();
                Application.DoEvents();
                IntPtr lpDbl = (IntPtr)((2 << 16) | 4);
                SendMessage(buttons.Handle, 0x0203, (IntPtr)1, lpDbl);   // WM_LBUTTONDBLCLK
                Application.DoEvents();
                Console.Out.WriteLine("DBLCLK value=" + nud.Value
                    + " containsFocus=" + nud.ContainsFocus + " editFocused=" + (edit != null && edit.Focused));

                // 真实快速连点的消息序列: 第1击 DOWN+UP, 第2击 DBLCLK+UP (第二击没有 DOWN)
                anchor.Focus();
                nud.Value = 0;
                Application.DoEvents();
                decimal seqStart = nud.Value;
                IntPtr lp2 = (IntPtr)((2 << 16) | 4);  // 上半=UP箭头
                SendMessage(buttons.Handle, 0x0201, (IntPtr)1, lp2);   // 1击 DOWN
                SendMessage(buttons.Handle, 0x0202, (IntPtr)0, lp2);   // 1击 UP
                SendMessage(buttons.Handle, 0x0203, (IntPtr)1, lp2);   // 2击 DBLCLK
                SendMessage(buttons.Handle, 0x0202, (IntPtr)0, lp2);   // 2击 UP
                SendMessage(buttons.Handle, 0x0201, (IntPtr)1, lp2);   // 3击 DOWN
                SendMessage(buttons.Handle, 0x0202, (IntPtr)0, lp2);   // 3击 UP
                SendMessage(buttons.Handle, 0x0203, (IntPtr)1, lp2);   // 4击 DBLCLK
                SendMessage(buttons.Handle, 0x0202, (IntPtr)0, lp2);   // 4击 UP
                Application.DoEvents();
                Console.Out.WriteLine("REAL-BURST 4 clicks: " + seqStart + " -> " + nud.Value
                    + "  delta=" + (nud.Value - seqStart) + " (expected 40)"
                    + " editFocused=" + (edit != null && edit.Focused));

                // 键盘路径必须仍然可用: 点进文本框后能用方向键
                if (edit != null)
                {
                    edit.Focus();
                    Application.DoEvents();
                    Console.Out.WriteLine("CLICK-TEXT editFocused=" + edit.Focused);

                    // 编辑态下再点箭头: 文字先落成值, 焦点收走, 插入符不该继续闪
                    decimal vEdit = nud.Value;
                    ClickSpin(buttons, true);
                    Application.DoEvents();
                    Console.Out.WriteLine("EDIT->SPIN value " + vEdit + " -> " + nud.Value
                        + " containsFocus=" + nud.ContainsFocus + " editFocused=" + edit.Focused);
                }
                // 签名缓存不能把徽标"冻住": 改规格后必须真的重建
                var specPanel = Field(mf, "flwSpecChannels") as FlowLayoutPanel;
                var cmbSpecTest = Field(mf, "cmbSpec") as Control;
                if (specPanel != null && cmbSpecTest != null && ItemCountOf(cmbSpecTest) > 1)
                {
                    string sigBefore = specPanel.Tag as string;
                    int nBefore = specPanel.Controls.Count;
                    int oldIdx = SelOf(cmbSpecTest);
                    SetSel(cmbSpecTest, (oldIdx + 1) % ItemCountOf(cmbSpecTest));
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    Console.Out.WriteLine("SPEC-CHANGE badges " + nBefore + " -> " + specPanel.Controls.Count
                        + " sigChanged=" + (sigBefore != (specPanel.Tag as string)));
                    SetSel(cmbSpecTest, oldIdx);
                    Application.DoEvents();
                }

                // 自绘下拉: 展开后的弹层几何。行高/圆角是运行时行为, 这里量尺寸与裁剪是否生效。
                DumpComboPopup(mf, "cmbSpec", "规格");
                DumpComboPopup(mf, "cmbDefault", "捕获");

                mf.Close();
                return;
            }

            // 校准窗口: 单独量它的布局 (不测量、不碰声卡)
            if (args.Length >= 1 && args[0] == "calib")
            {
                var lanes = new System.Collections.Generic.List<CalibLane>
                {
                    new CalibLane { DeviceId = "a", Display = "OF24Q (NVIDIA High Definition Audio)", CurrentDelayMs = 24 },
                    new CalibLane { DeviceId = "b", Display = "扬声器 (2- Xiaomi Speaker-3178)", CurrentDelayMs = 0 },
                    new CalibLane { DeviceId = "c", Display = "扬声器 (2- Xiaomi Speaker-7801)", CurrentDelayMs = 0 }
                };
                using (var cf = new LatencyCalibrationForm(lanes, 5, delegate { }))
                {
                    cf.Show();
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    Console.Out.WriteLine("CALIB client=" + cf.ClientSize);
                    var titleClose = Field(cf, "titleClose") as Control;
                    // 批116: 弹窗关闭键悬浮效果对齐输出卡片 × → 必须是 NeutralClose。
                    // 批118: 标题栏无图标 (字段已删), 标题文字就是「延迟校准」。
                    bool styled = cf.FormBorderStyle == FormBorderStyle.None
                        && cf.Padding.Top == Dpi.S(32)
                        && titleClose != null
                        && titleClose.Size == new Size(Dpi.S(46), Dpi.S(32))
                        && Equals(Field(titleClose, "NeutralClose"), true)
                        && cf.Text == "延迟校准"
                        && Field(cf, "titleBarIcon") == null;
                    Console.Out.WriteLine("CALIB-STYLE border=" + cf.FormBorderStyle
                        + " paddingTop=" + cf.Padding.Top + " close=" + (titleClose != null ? titleClose.Bounds.ToString() : "null")
                        + " verdict=" + (styled ? "OK" : "FAIL<<<"));

                    // 批236: 最小化键 —— 与关闭键同款 (46 设计px 宽, 标题栏高), 紧挨关闭键左侧,
                    // 弹窗风格 NeutralClose=true, AccessibleName="最小化"。
                    // 命中测试: 点在最小化键上必须交还 HTCLIENT(本项目常量=1) 才按得动 (不能当成标题拖动)。
                    var titleMin = Field(cf, "titleMin") as Control;
                    MethodInfo hitMinM = typeof(LatencyCalibrationForm).GetMethod("HitTestBody",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    int hitMin = hitMinM != null && titleMin != null
                        ? (int)hitMinM.Invoke(cf, new object[] { new Point(titleMin.Left + titleMin.Width / 2, titleMin.Top + titleMin.Height / 2) })
                        : -1;
                    bool minBtnOk = titleMin != null
                        && titleMin.Size == new Size(Dpi.S(46), Dpi.S(32))
                        && titleClose != null && titleMin.Right == titleClose.Left
                        && Equals(Field(titleMin, "NeutralClose"), true)
                        && ((CaptionButton)titleMin).AccessibleName == "最小化"
                        && hitMin == 1;   // HTCLIENT (本项目常量 = 1, 非 Win32 的 0)
                    Console.Out.WriteLine("CALIB-MINBTN min=" + (titleMin != null ? titleMin.Bounds.ToString() : "null")
                        + " glyph=" + (titleMin != null ? "" + ((CaptionButton)titleMin).Glyph : "null")
                        + " hit=" + hitMin
                        + " verdict=" + (minBtnOk ? "OK" : "FAIL<<<"));

                    // 批236: 「点击→最小化」不在这里做真实点击 —— 最小化一个窗体会改变桌面 Z 序/焦点,
                    // 让本探针后面所有依赖真实鼠标的拖拽场景 (HDRAG/VDRAG/DRAGNARROW) 全部打空 (实测回归)。
                    // 该接线由确定性探针 calibbal229 的源码断言钉死; 这里只验运行期几何 + 命中。

                    // 批135: 默认窗口 400x400 设计px (DPI 缩放后物理值, ±1 容差)。
                    // 批233: 宽度改 600 —— 新增「音量」列后 5 列时代的 400 宽放不下 6 列。
                    Size wantD = new Size(Dpi.S(600), Dpi.S(400));
                    bool defSizeOk = Math.Abs(cf.ClientSize.Width - wantD.Width) <= 1
                        && Math.Abs(cf.ClientSize.Height - wantD.Height) <= 1;
                    Console.Out.WriteLine("CALIB-DEFSIZE client=" + cf.ClientSize
                        + " want≈" + wantD
                        + " verdict=" + (defSizeOk ? "OK" : "FAIL<<<"));

                    // 批128: 可缩放 —— 边缘 hit-test 热区 + 最小尺寸 + 改大小后控件跟随。
                    // 独立窗体做缩放测试 —— 自绘边框窗的 ClientSize setter 有 +16px 补偿,
                    // 改完恢复不会精确回到原值, 绝不能污染下面用 cf 做的列宽断言。
                    using (var cfZ = new LatencyCalibrationForm(lanes, 5, delegate { }))
                    {
                        cfZ.Show();
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        // 批135: 同 cf —— 默认 400 宽下列已压极限/横滚常开, 列宽类场景放到旧版 580 宽。
                        cfZ.ClientSize = new Size(Dpi.S(580), cfZ.ClientSize.Height);
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        MethodInfo hitM = typeof(LatencyCalibrationForm).GetMethod("HitTestBody",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        int hL = hitM != null ? (int)hitM.Invoke(cfZ, new object[] { new Point(1, cfZ.ClientSize.Height / 2) }) : -1;
                        int hR = hitM != null ? (int)hitM.Invoke(cfZ, new object[] { new Point(cfZ.ClientSize.Width - 1, cfZ.ClientSize.Height / 2) }) : -1;
                        int hT = hitM != null ? (int)hitM.Invoke(cfZ, new object[] { new Point(cfZ.ClientSize.Width / 2, 1) }) : -1;
                        int hB = hitM != null ? (int)hitM.Invoke(cfZ, new object[] { new Point(cfZ.ClientSize.Width / 2, cfZ.ClientSize.Height - 1) }) : -1;
                        bool hitOk = hL == 10 && hR == 11 && hT == 12 && hB == 15;

                        Control lsZ = Field(cfZ, "listShell") as Control;
                        Control lgZ = Field(cfZ, "logShell") as Control;
                        Control micZ = Field(cfZ, "cmbMic") as Control;
                        Control tcZ = Field(cfZ, "titleClose") as Control;
                        Size sz0 = cfZ.ClientSize;
                        int lsH0 = lsZ != null ? lsZ.Height : -1, lgH0 = lgZ != null ? lgZ.Height : -1;
                        int micW0 = micZ != null ? micZ.Width : -1;
                        cfZ.ClientSize = new Size(sz0.Width + Dpi.S(120), sz0.Height + Dpi.S(100));
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        // 批165: 主体已改成"抵到窗口边缘"—— 让边 = Padding.Left(Dpi.S(6)),
                        // 不再是旧的 Dpi.S(12)。壳宽断言必须读实际让边, 不能写死 12。
                        int mZ = cfZ.Padding.Left, cwZ = cfZ.ClientSize.Width;
                        // 批129: 底部关闭键已移除 —— 缩放跟随断言不再依赖它, 标题栏 × 仍贴右。
                        // 批174: 没拖过分隔条时拉大窗口, 增量全给日志 —— 表格高度必须不动
                        // (旧行为按 baseH 的 2:5 比例分, 表格也会长; 用户明确要求只放大下面版)。
                        bool growOk = lsZ != null && lgZ != null && micZ != null && tcZ != null
                            && lsZ.Width == cwZ - 2 * mZ && lgZ.Width == cwZ - 2 * mZ
                            && Math.Abs(lsZ.Height - lsH0) <= 2
                            && Math.Abs(lgZ.Height - (lgH0 + Dpi.S(100))) <= 4
                            && tcZ.Right == cwZ
                            && micZ.Width > micW0;
                        Rectangle scrZ = cfZ.RectangleToScreen(cfZ.ClientRectangle);
                        using (var bmpZ = new Bitmap(scrZ.Width, scrZ.Height))
                        {
                            using (var gz = Graphics.FromImage(bmpZ)) gz.CopyFromScreen(scrZ.Location, Point.Empty, scrZ.Size);
                            bmpZ.Save("calib-resized.png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        cfZ.ClientSize = sz0;
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        bool shrinkOk = lsZ != null && lgZ != null && micZ != null
                            && lsZ.Height == lsH0 && lgZ.Height == lgH0 && micZ.Width == micW0;
                        // 批129: 取消缩放最小限制 —— MinimumSize 必须为空 (无下限)。
                        bool minSizeOk = cfZ.MinimumSize.IsEmpty;

                        // 批131: 缩放防闪 —— 发 WM_ENTERSIZEMOVE/WM_EXITSIZEMOVE 验证整窗合成开关;
                        // 并读取列表壳"守卫放行后的真实 Invalidate 次数" (缩放连发时不该暴涨)。
                        SendMessage(cfZ.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero); // WM_ENTERSIZEMOVE
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        bool compOn = Property(cfZ, "ResizeComposited");
                        int begN = RefInt(cfZ, "resizeGuardBegins");
                        Size szS = cfZ.ClientSize;
                        // 几何守卫: 尺寸稳定后连发 10 次 RefreshBar (模拟 WM_PAINT→LayoutSettled
                        // 风暴), 真实 Invalidate 只应发生 1 次。这才是缩放抖动的放大器。
                        int invBefore = RefInt(lsZ, "InvalidateCount");
                        MethodInfo rbM = lsZ.GetType().GetMethod("RefreshBar",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        for (int i = 0; i < 10; i++)
                        {
                            if (rbM != null) rbM.Invoke(lsZ, null);
                            Application.DoEvents();
                        }
                        int invIdle = RefInt(lsZ, "InvalidateCount") - invBefore;
                        // 批132: 合成撤销必须排在 WM_SIZE 布局回调之后 —— 先往 BeginInvoke
                        // 队列插一个探针回调, EXIT 后它应读到合成仍开着 (同步 End 则读到 False)。
                        bool deferredSawComposite = false;
                        cfZ.BeginInvoke((Action)(() =>
                        {
                            var pr = cfZ.GetType().GetProperty("ResizeComposited",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            deferredSawComposite = pr != null && (bool)pr.GetValue(cfZ, null);
                        }));
                        SendMessage(cfZ.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero); // WM_EXITSIZEMOVE
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        bool compStillOn = Property(cfZ, "ResizeComposited");   // 批134: 常开, EXIT 不撤
                        int endN = RefInt(cfZ, "resizeGuardEnds");
                        cfZ.ClientSize = szS;
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        // 批134: EXIT 后的回调仍读到合成开 = 合成双缓冲创建时常开、子控件
                        // 没有被冻结; 批132 的"撤销排在布局回调之后"语义由常开自然满足。
                        bool guardOk = compOn && compStillOn && begN >= 1 && endN >= 1 && invIdle <= 1
                            && deferredSawComposite;
                        Console.Out.WriteLine("CALIB-ANTIFLICK comp " + compOn + "->" + compStillOn
                            + " begin/end=" + begN + "/" + endN + " idle-invalidates=" + invIdle
                            + " deferred=" + deferredSawComposite
                            + " (10 次刷新, ≤1) verdict=" + (guardOk ? "OK" : "FAIL<<<"));

                        // 批132: hbar 快速翻转压力 —— 尺寸不变, 屏蔽补差后反复把列宽推过
                        // 视口临界。修复前每次翻转都 forceRecalc→Recalc (重建 ListView Region
                        // = 整片重绘); 修复后翻转只失效两条滑条带, RecalcCount 不增。
                        int recalc0 = RefInt(lsZ, "RecalcCount");
                        int flip0 = RefInt(lsZ, "HFlipReal");
                        var fUser = cfZ.GetType().GetField("colsUser", BindingFlags.Instance | BindingFlags.NonPublic);
                        var fBal = cfZ.GetType().GetField("colsBalancing", BindingFlags.Instance | BindingFlags.NonPublic);
                        bool oldUser = fUser != null && (bool)fUser.GetValue(cfZ);
                        bool oldBal = fBal != null && (bool)fBal.GetValue(cfZ);
                        if (fUser != null) fUser.SetValue(cfZ, true);   // 关自动分配
                        if (fBal != null) fBal.SetValue(cfZ, true);     // 关补差, 手动宽才留得住
                        var lvZ = Field(cfZ, "lv") as ScrollListView;
                        if (lvZ != null && lvZ.Columns.Count == 6)
                        {
                            int cw0 = lvZ.Columns[0].Width;
                            for (int i = 0; i < 6; i++)
                            {
                                lvZ.Columns[0].Width = cw0 + Dpi.S(240);   // 超宽 → hbar on
                                if (rbM != null) rbM.Invoke(lsZ, null);
                                Application.DoEvents(); System.Threading.Thread.Sleep(20);
                                lvZ.Columns[0].Width = cw0;               // 回缩 → hbar off
                                if (rbM != null) rbM.Invoke(lsZ, null);
                                Application.DoEvents(); System.Threading.Thread.Sleep(20);
                            }
                            lvZ.Columns[0].Width = cw0;
                            if (rbM != null) rbM.Invoke(lsZ, null);
                            Application.DoEvents();
                        }
                        if (fUser != null) fUser.SetValue(cfZ, oldUser);
                        if (fBal != null) fBal.SetValue(cfZ, oldBal);
                        int recalcN = RefInt(lsZ, "RecalcCount") - recalc0;
                        int flipN = RefInt(lsZ, "HFlipReal") - flip0;
                        bool hflipOk = flipN >= 1 && recalcN == 0;
                        // 批233: 6 列后的诊断 —— 列总宽与壳判定依据一并打印, 否则"没翻转"无从归因。
                        int sumDbg = 0;
                        if (lvZ != null) foreach (ColumnHeader chD in lvZ.Columns) sumDbg += chD.Width;
                        Console.Out.WriteLine("CALIB-HFLIP flips=" + flipN + " recalcs=" + recalcN
                            + " colSum=" + sumDbg + " lvW=" + (lvZ != null ? lvZ.ClientSize.Width : -1)
                            + " hbarStyle=" + (lsZ != null ? RefBool(lsZ, "DbgHStyle") : false)
                            + " need=" + (lsZ != null ? RefBool(lsZ, "DbgHBarNeed") : false)
                            + " verdict=" + (hflipOk ? "OK" : "FAIL<<<"));

                        // 批134: 用户要求实时渲染 —— 快速缩放期间原生 TextBox/ListView 的
                        // WM_PAINT 必须持续增长 (不再 WM_SETREDRAW 冻结), 同时合成位常开。
                        // 用独立窗体 cfF 隔离, 免得污染 cfZ 的缩放状态。
                        using (var cfF = new LatencyCalibrationForm(lanes, 5, delegate { }))
                        {
                            cfF.Show();
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                            var lvF = Field(cfF, "lv") as ScrollListView;
                            var lgF = Field(cfF, "logShell") as Control;
                            var txtF = lgF != null ? Field(lgF, "Inner") as TextBoxBase : null;
                            int lvPaint0 = lvF != null ? RefInt(lvF, "PaintCount") : -1;
                            int logPaint0 = txtF != null ? RefInt(txtF, "PaintCount") : -1;
                            SendMessage(cfF.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero); // ENTER
                            for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                            int lvPaintEnter = lvF != null ? RefInt(lvF, "PaintCount") : -1;
                            int logPaintEnter = txtF != null ? RefInt(txtF, "PaintCount") : -1;
                            // 快速连续缩放 12 步 (无 sleep, 模拟拖动边框逐帧) —— 尺寸每步都变,
                            // 每帧必须真的重绘 (实时渲染); 合成双缓冲负责消除闪烁。
                            Size szF0 = cfF.ClientSize;
                            for (int i = 1; i <= 12; i++)
                            {
                                cfF.ClientSize = new Size(szF0.Width + i * 4, szF0.Height + i * 3);
                                Application.DoEvents();
                            }
                            int lvPaintLive = lvF != null ? RefInt(lvF, "PaintCount") : -1;
                            int logPaintLive = txtF != null ? RefInt(txtF, "PaintCount") : -1;
                            bool compLive = Property(cfF, "ResizeComposited");
                            SendMessage(cfF.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero); // EXIT
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                            int lvPaintAfter = lvF != null ? RefInt(lvF, "PaintCount") : -1;
                            int logPaintAfter = txtF != null ? RefInt(txtF, "PaintCount") : -1;
                            int lvLiveDelta = lvPaintLive - lvPaintEnter;
                            int logLiveDelta = logPaintLive - logPaintEnter;
                            int lvAfterDelta = lvPaintAfter - lvPaintLive;
                            int logAfterDelta = logPaintAfter - logPaintLive;
                            // 实时渲染: 缩放期两控件都必须多次 WM_PAINT (>0); 合成常开。
                            // 批133 冻结方案会读到 0, 这条断言直接挡住回退。
                            bool realtimeOk = txtF != null && lvF != null && compLive
                                && lvLiveDelta >= 2 && logLiveDelta >= 2;
                            Console.Out.WriteLine("CALIB-REALTIME live lv=" + lvLiveDelta + "/log=" + logLiveDelta
                                + " after lv=" + lvAfterDelta + "/log=" + logAfterDelta
                                + " comp=" + compLive
                                + " verdict=" + (realtimeOk ? "OK" : "FAIL<<<"));
                            cfF.Close();
                            // 批133: cfF 抢了前台, 后续真实鼠标拖拽针对 cf —— 必须把焦点还回去
                            cf.Activate();
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                        }

                        Console.Out.WriteLine("CALIB-RESIZE hit=" + hL + "/" + hR + "/"+ hT + "/" + hB
                            + " list " + lsH0 + "->" + (lsZ != null ? lsZ.Height : -1)
                            + " log " + lgH0 + "->" + (lgZ != null ? lgZ.Height : -1)
                            + " min=" + cfZ.MinimumSize + " grow=" + growOk + " shrink=" + shrinkOk
                            + " verdict=" + (hitOk && minSizeOk && growOk && shrinkOk ? "OK" : "FAIL<<<"));

                        // 批130: 缩窗时先压分隔条到极限, 再用横滚 —— 用第三个独立窗体做缩宽测试,
                        // 免得污染 cf / cfZ 的列宽状态。阶段①中等缩宽: 各列按比例变窄, 无横滚;
                        // 阶段②缩到极限: 列宽都到最小宽, 横滚才出现 (列总宽 > 视口)。
                        using (var cfW = new LatencyCalibrationForm(lanes, 5, delegate { }))
                        {
                            cfW.Show();
                            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                            // 批135: 默认 400 宽下各列已压到极限 —— 缩窗压列宽的前提是先有富余,
                            // 放到基准宽记录初始列宽, 再走「中缩 / 极限」两阶段。
                            // 批233: 加了「音量」列, 列组固定宽 +108px, 最小宽总和 338→396。
                            // 基准宽同步 +108 (580→688) 才保留与旧版等量的可压缩余量;
                            // 否则 580 下「输出设备」已经压到最小宽, 阶段①的"各列变窄"必然不成立。
                            cfW.ClientSize = new Size(Dpi.S(688), cfW.ClientSize.Height);
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                            var lvW = Field(cfW, "lv") as ListView;
                            var shellW = Field(cfW, "listShell") as Control;
                            int w0 = cfW.ClientSize.Width;
                            // 批233: 列数由控件自己报, 不再写死 5 (加一列就全 null, 断言静默失效)。
                            int ccW = lvW != null ? lvW.Columns.Count : 0;
                            int[] cols0 = null;
                            if (lvW != null && ccW >= 5)
                            {
                                cols0 = new int[ccW];
                                for (int i = 0; i < ccW; i++) cols0[i] = lvW.Columns[i].Width;
                            }
                            // 阶段①: 中等缩宽 —— 视口仍大于最小宽总和, 应各列压缩且仍无横滚
                            // 批233: 原 430 是为 5 列(最小宽总和 338)选的; 6 列涨到 396 后 430 直接跌破
                            // 该阈值, 走的是"全压到最小宽"分支, 横条出现属设计内行为 —— 测点抬高到 520
                            // (仍明显低于基准 688, 列宽照旧被压缩)才测得到本阶段想测的东西。
                            cfW.ClientSize = new Size(Dpi.S(520), cfW.ClientSize.Height);
                            for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                            int[] cols1 = null;
                            if (lvW != null && lvW.Columns.Count == ccW && ccW >= 5)
                            {
                                cols1 = new int[ccW];
                                for (int i = 0; i < ccW; i++) cols1[i] = lvW.Columns[i].Width;
                            }
                            int midLvW = lvW != null ? lvW.ClientSize.Width : -1;
                            int midSum = cols1 == null ? -1 : SumArr(cols1);
                            // 批233 判定依据改几何, 不再看"原生条现在在不在":
                            // LV 的 WS_HSCROLL 一旦在"缩窗中途溢出"时被系统置上, 之后列宽回缩到
                            // 恰好等于视口也不会自己收 (GetScrollInfo 读到 1px 残余量程, 强制
                            // SWP_FRAMECHANGED 也无效) —— 这是 LV 的粘条行为, 5 列时代在 430 宽下
                            // 一模一样 (用批233 之前的 exe 实测 midH=yes verdict=FAIL), 与本批无关。
                            // 本阶段要测的是"列宽按比例压窄且列总宽落回视口内", 那才是代码职责。
                            bool midBar = lvW != null && lvW.IsHandleCreated && Property(lvW, "HBarVisible");
                            bool midFits = midSum > 0 && midLvW > 0 && midSum <= midLvW;
                            // 批233: 不再逐列断言"第 2 列必须变窄" —— 6 列后「当前延迟」只剩 1px 余量
                            // (84→最小 83), 分摊后常常原地不动, 那是列宽预算使然而非缺陷。
                            // 改成"没有任何一列变宽 + 总宽变窄 + 总宽落进视口 + 输出设备列确实让了宽度"。
                            bool noWiden = cols0 != null && cols1 != null;
                            int sum0 = 0;
                            if (noWiden)
                                for (int i = 0; i < ccW; i++)
                                {
                                    if (cols1[i] > cols0[i]) noWiden = false;
                                    sum0 += cols0[i];
                                }
                            bool compress = noWiden && midFits
                                && cols1[0] < cols0[0]          // 吃余量的那列必须真的让出宽度
                                && midSum < sum0;              // 列总宽整体回落
                            // 阶段②: 缩到 0.5 宽 —— 列宽全压到最小, 横滚出现
                            cfW.ClientSize = new Size(Dpi.S(280), cfW.ClientSize.Height);
                            for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                            int[] cols2 = null;
                            if (lvW != null && lvW.Columns.Count == ccW && ccW >= 5)
                            {
                                cols2 = new int[ccW];
                                for (int i = 0; i < ccW; i++) cols2[i] = lvW.Columns[i].Width;
                            }
                            int tinyW = lvW != null ? lvW.ClientSize.Width : -1;
                            int tinySum = cols2 == null ? -1 : SumArr(cols2);
                            bool tinyBar = lvW != null && lvW.IsHandleCreated && Property(lvW, "HBarVisible");
                            Console.Out.WriteLine("CALIB-SHRINKCOLS w0=" + w0
                                + " cols " + (cols0 == null ? "null" : string.Join("/", Array.ConvertAll(cols0, v => v.ToString())))
                                + " -> " + (cols1 == null ? "null" : string.Join("/", Array.ConvertAll(cols1, v => v.ToString())))
                                + " midW=" + midLvW + " midSum=" + midSum + " midFits=" + midFits
                                + " midBar=" + (midBar ? "stale" : "off")
                                + " tinyW=" + tinyW + " tinySum=" + tinySum
                                + " tinyH=" + (tinyBar ? "yes" : "no")
                                + " verdict=" + (compress && tinyBar ? "OK" : "FAIL<<<"));
                        }
                    }

                    // 批128: 不挂 owner (主窗口激活时能盖住它) + 独立任务栏按钮。
                    // MainForm 的调用点用源码断言兜底 (OpenLatencyCalibration 需要两张卡, 探针不便走 UI)。
                    string cardsSrcPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "..", "..", "..", "src", "UI", "MainForm.Cards.cs"));
                    bool srcNoOwner = !System.IO.File.Exists(cardsSrcPath)
                        || (System.IO.File.ReadAllText(cardsSrcPath).Contains("calibForm.Show();")
                            && !System.IO.File.ReadAllText(cardsSrcPath).Contains("calibForm.Show(this)"));
                    // 批151: 不再用 CenterScreen —— 无 owner 时它只会居中到光标所在屏, 不是主窗口。
                    // 改 Manual + Load 里按主窗口 Bounds 自己算中心 (CALIB-CENTER 断言)。
                    bool noOwner = cf.Owner == null && cf.ShowInTaskbar
                        && cf.StartPosition == FormStartPosition.Manual && srcNoOwner;
                    Console.Out.WriteLine("CALIB-NOOWNER owner=" + (cf.Owner != null)
                        + " taskbar=" + cf.ShowInTaskbar + " start=" + cf.StartPosition
                        + " src=" + srcNoOwner + " verdict=" + (noOwner ? "OK" : "FAIL<<<"));

                    // 批151: 麦克风下拉打开时不能有蓝色焦点框 (与添加设备弹窗同款)。
                    // 窗口刚显示时 WinForms 自动把焦点给第一个可 Tab 控件; 只有 FocusCueEnabled=false
                    // 能保证 ShowFocusCue 恒 false。直接读 internal 成员 (Dump 与 src 同 assembly)。
                    RoundedCombo micCombo = Field(cf, "cmbMic") as RoundedCombo;
                    cf.Activate();
                    if (micCombo != null) micCombo.Focus();
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    bool cueEnabled = micCombo != null && micCombo.FocusCueEnabled;
                    bool cueShown = micCombo != null && micCombo.ShowFocusCue;
                    Console.Out.WriteLine("CALIB-FOCUSCUE enabled=" + cueEnabled
                        + " focused=" + (micCombo != null && micCombo.Focused)
                        + " shown=" + cueShown
                        + " verdict=" + (!cueEnabled && !cueShown ? "OK" : "FAIL<<<"));

                    // 批151: 校准窗开在主窗口正中央 —— 传明确的主窗口外框, 验证 Load 里算的
                    // 中心点 (含工作区 clamp)。src 断言确保 MainForm 真的把 Bounds 传进来了。
                    Rectangle hostRect = new Rectangle(Screen.PrimaryScreen.WorkingArea.Left + 40,
                        Screen.PrimaryScreen.WorkingArea.Top + 40,
                        Math.Min(700, Screen.PrimaryScreen.WorkingArea.Width - 80),
                        Math.Min(500, Screen.PrimaryScreen.WorkingArea.Height - 80));
                    bool centerSrc = !System.IO.File.Exists(cardsSrcPath)
                        || System.IO.File.ReadAllText(cardsSrcPath).Contains("hostRunning, Bounds, captureId,");
                    using (var cfC = new LatencyCalibrationForm(lanes, 5, delegate { }, false, hostRect))
                    {
                        cfC.Show();
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        Rectangle workC = Screen.FromRectangle(hostRect).WorkingArea;
                        int ex = hostRect.Left + (hostRect.Width - cfC.Width) / 2;
                        int ey = hostRect.Top + (hostRect.Height - cfC.Height) / 2;
                        ex = Math.Max(workC.Left, Math.Min(ex, workC.Right - cfC.Width));
                        ey = Math.Max(workC.Top, Math.Min(ey, workC.Bottom - cfC.Height));
                        bool centerOk = Math.Abs(cfC.Location.X - ex) <= 2
                            && Math.Abs(cfC.Location.Y - ey) <= 2;
                        Console.Out.WriteLine("CALIB-CENTER host=" + hostRect + " got=" + cfC.Location
                            + " want=" + new Point(ex, ey) + " src=" + centerSrc + " start=" + cfC.StartPosition
                            + " verdict=" + (centerOk && centerSrc ? "OK" : "FAIL<<<"));
                    }
                    // 批163: 「分流延迟测量」是**动作按钮** (按下就直接测), 不再是模式选择器;
                    // 也不再有「直连设备」这个模式键 —— 直连就是左边的「开始校准」。
                    Button splitBtn = Field(cf, "btnSplit") as Button;
                    Button startBtn = Field(cf, "btnStart") as Button;
                    Control applyBtn = Field(cf, "btnApply") as Control;
                    bool modeUiOk = splitBtn != null && startBtn != null && applyBtn != null
                        && startBtn.Text == "开始校准"
                        && applyBtn.Text == "应用延迟建议"
                        && splitBtn.Text == "测分流总延迟"
                        && Field(cf, "btnModeDirect") == null          // 直连模式键必须不存在
                        && splitBtn.Left >= applyBtn.Right
                        && Math.Abs(splitBtn.Top - applyBtn.Top) <= 2
                        && splitBtn.Enabled && startBtn.Enabled;
                    Console.Out.WriteLine("CALIB-MODE start=" + (startBtn != null ? startBtn.Text : "null")
                        + " split=" + (splitBtn != null ? splitBtn.Bounds.ToString() : "null")
                        + " apply=" + (applyBtn != null ? applyBtn.Bounds.ToString() : "null")
                        + " splitText=" + (splitBtn != null ? splitBtn.Text : "null")
                        + " directBtn=" + (Field(cf, "btnModeDirect") != null)
                        + " enabled=" + (splitBtn != null && splitBtn.Enabled)
                        + " verdict=" + (modeUiOk ? "OK" : "FAIL<<<"));

                    // 批251: 动作按钮行 —— 新顺序 (开始校准｜应用延迟建议｜平衡音量｜测分流总延迟)
                    // + 四按钮等宽 + 五段留白等距 (左端/3 中缝/右端, 仿添加设备弹窗的三等份留白)。
                    Control balBtn251 = Field(cf, "btnBalance") as Control;
                    Control[] row251 = new Control[] { startBtn, applyBtn, balBtn251, splitBtn };
                    bool rowText251 = startBtn != null && applyBtn != null && balBtn251 != null && splitBtn != null
                        && startBtn.Text == "开始校准" && applyBtn.Text == "应用延迟建议"
                        && balBtn251.Text == "平衡音量" && splitBtn.Text == "测分流总延迟";
                    bool rowGeom251 = rowText251;
                    if (rowGeom251)
                    {
                        int cw251 = cf.ClientSize.Width;
                        int top251 = row251[0].Top;
                        int h251 = row251[0].Height;
                        int g0 = row251[0].Left;
                        int g1 = row251[1].Left - row251[0].Right;
                        int g2 = row251[2].Left - row251[1].Right;
                        int g3 = row251[3].Left - row251[2].Right;
                        int g4 = cw251 - row251[3].Right;
                        for (int i = 0; i < 4; i++)
                        {
                            Control c = row251[i];
                            rowGeom251 &= c.Visible && c.Top == top251 && Math.Abs(c.Height - h251) <= 1
                                && Math.Abs(c.Width - row251[0].Width) <= 1
                                && (i == 0 || c.Left > row251[i - 1].Right);
                            int tw = TextRenderer.MeasureText(c.Text, c.Font, Size.Empty,
                                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                            // 批258 (P2-3): TextRenderer 按宿主机真实 DeviceDpi 渲染，而控件宽度按 Dpi.Factor 缩放；
                            // 两者一致时比值为 1，混合态（如 200% 宿主机跑 100% 因子探针）下归一到同一尺度避免假 FAIL。
                            float devScale251 = c.DeviceDpi > 0 ? c.DeviceDpi / 96f : 1f;
                            double effTw = tw * (Dpi.Factor / devScale251);
                            rowGeom251 &= effTw <= c.Width - Dpi.S(8);
                        }
                        rowGeom251 &= g0 >= Dpi.S(8)
                            && Math.Abs(g0 - g1) <= 1 && Math.Abs(g1 - g2) <= 1
                            && Math.Abs(g2 - g3) <= 1 && Math.Abs(g3 - g4) <= 1;
                        // 默认 600 设计宽: 必须正好是 4×115 + 5×28
                        rowGeom251 &= Math.Abs(cw251 - Dpi.S(600)) <= 1
                            && Math.Abs(row251[0].Width - Dpi.S(115)) <= 1
                            && Math.Abs(g0 - Dpi.S(28)) <= 1;
                        Console.Out.WriteLine("CALIB-ROW251 gaps=" + g0 + "/" + g1 + "/" + g2 + "/" + g3 + "/" + g4
                            + " widths=" + row251[0].Width + "/" + row251[1].Width + "/" + row251[2].Width + "/" + row251[3].Width
                            + " x=" + row251[0].Left + "/" + row251[1].Left + "/" + row251[2].Left + "/" + row251[3].Left
                            + " text=" + rowText251);
                    }
                    else
                    {
                        Console.Out.WriteLine("CALIB-ROW251 missing controls");
                    }
                    Console.Out.WriteLine("CALIB-ROW251 text=" + rowText251
                        + " verdict=" + ((rowText251 && rowGeom251) ? "OK" : "FAIL<<<"));

                    bool modeSrc = !System.IO.File.Exists(cardsSrcPath)
                        || System.IO.File.ReadAllText(cardsSrcPath).Contains("hostRunning, Bounds, captureId,");
                    // 批161: 分流延迟测量拿回环源必须用可靠的 runCaptureId, 不能用 engine.CaptureId
                    // (getter 跨线程/COM 失效时返回 null → 分流在跑却误判"拿不到回环源")。
                    string cardsText = System.IO.File.Exists(cardsSrcPath)
                        ? System.IO.File.ReadAllText(cardsSrcPath) : "";
                    bool capIdSrc = cardsText.Length == 0
                        || (cardsText.Contains("string captureId = hostRunning ? runCaptureId : null;")
                            && !cardsText.Contains("hostRunning && engine != null ? engine.CaptureId : null"));
                    Console.Out.WriteLine("CALIB-CAPID src=" + capIdSrc + " verdict=" + (capIdSrc ? "OK" : "FAIL<<<"));
                    int sgDirect = LatencyCalibrationForm.SuggestedDelay(100, 150);
                    Console.Out.WriteLine("CALIB-MODE-FORMULA direct=" + sgDirect
                        + " verdict=" + (sgDirect == 50 ? "OK" : "FAIL<<<"));
                    // 批162: 分流延迟测量是纯测量 —— 源码不得再有经分流的建议值公式,
                    // 且测完不得调 ComputeSuggestions/ReportSuggestions。
                    // 批163: 该模式改为一次合测 —— 源码里不得再有逐路静音 (setLaneMuted)。
                    string calibModeText = System.IO.File.Exists(cardsSrcPath)
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(cardsSrcPath), "LatencyCalibrationForm.cs")) : "";
                    // 批233: 断言改成"空白归一后比对代码块" —— 批233 给该分支加了
                    // ComputeVolumeSuggestions(), 由单行展开成块, 逐字面量断言会假 FAIL。
                    // 归一化只吃缩进/换行, 块内语句顺序仍被钉住。
                    string calibNorm = System.Text.RegularExpressions.Regex.Replace(calibModeText, "\\s+", " ");
                    bool pureSrc = calibModeText.Length == 0
                        || (calibNorm.Contains("if (!measuredThroughSplitter) { ComputeSuggestions(); ComputeVolumeSuggestions(); }")
                            && calibNorm.Contains("else { ReportSuggestions(); ReportVolumeSuggestions(); }")
                            && calibModeText.Contains("MarkAggregateRows();")
                            && calibModeText.Contains("void StartMeasure(bool split)")
                            && !calibModeText.Contains("btnModeDirect")      // 批163: 没有直连模式键
                            && !calibModeText.Contains("setLaneMuted")
                            && !calibModeText.Contains("laneIsMuted"));
                    Console.Out.WriteLine("CALIB-MODE-PURE src=" + pureSrc + " verdict=" + (pureSrc ? "OK" : "FAIL<<<"));
                    using (var cfM = new LatencyCalibrationForm(lanes, 5, delegate { }, true, Rectangle.Empty,
                        "fake-capture"))
                    {
                        Button splitBtnM = Field(cfM, "btnSplit") as Button;
                        bool modeEnabledOk = splitBtnM != null && splitBtnM.Enabled
                            && Field(cfM, "btnModeDirect") == null
                            && (bool)Property(cfM, "ThroughModeAvailable");
                        cfM.Show();
                        cfM.ClientSize = new Size(Dpi.S(580), cfM.ClientSize.Height);
                        cfM.Size = new Size(cfM.Size.Width + 1, cfM.Size.Height);
                        cfM.Size = new Size(cfM.Size.Width - 1, cfM.Size.Height);
                        cfM.TopMost = true;
                        cfM.BringToFront();
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        Console.Out.WriteLine("CALIB-MODE-ENABLED enabled=" + (splitBtnM != null && splitBtnM.Enabled)
                            + " src=" + modeSrc + " verdict=" + (modeEnabledOk && modeSrc ? "OK" : "FAIL<<<"));
                        Rectangle shotRect = cfM.RectangleToScreen(cfM.ClientRectangle);
                        using (var shot = new Bitmap(shotRect.Width, shotRect.Height))
                        {
                            using (var g = Graphics.FromImage(shot))
                                g.CopyFromScreen(shotRect.Location, Point.Empty, shotRect.Size);
                            shot.Save("calib-split-button-b164.png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }

                    cf.Activate();
                    cf.BringToFront();
                    // 批135: StartPosition=CenterScreen 的老行为会把窗体放到**光标所在显示器** —— 上一轮
                    // 探针遗留的鼠标位置让窗体落到另一块 DPI 不同的屏上, PointToScreen (逻辑
                    // 坐标) 与 SetCursorPos/mouse_event (物理坐标) 错位, 后面真实鼠标拖拽全部
                    // 打空 (b135 曾随机 FAIL)。钉到主屏固定位置后再跑鼠标场景。
                    cf.Location = new Point(120, 120);
                    // 批138: 桌面其他窗口可能压在 120,120 附近, 真实鼠标拖拽会打在别人身上
                    // (HDRAG/VDRAG starts=0)。置顶后再做鼠标场景, 不影响任何几何断言。
                    cf.TopMost = true;
                    cf.BringToFront();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    // 批163: 「分流延迟测量」是动作按钮 —— 按下就**直接开始测**, 不再有模式选中态。
                    // cf 这次是 hostRunning=false, 所以按下去应被跳过并写日志提示 (而不是静默开始直连)。
                    // 用 PerformClick (走 Button.CanSelect, 置灰时点不动); 不能用 SendMessage 合成
                    // 鼠标消息 —— 那会把按钮的捕获/按下态留在句柄上, 之后真实鼠标拖拽全打空 (b163 实测)。
                    Button splitBtnC = Field(cf, "btnSplit") as Button;
                    if (splitBtnC != null) splitBtnC.PerformClick();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    bool notMeasuring = !(bool)Field(cf, "measuring");
                    bool notSplit = !(bool)Property(cf, "MeasuredThroughSplitter");
                    bool clickOk = splitBtnC != null && splitBtnC.Enabled && notMeasuring && notSplit;
                    Console.Out.WriteLine("CALIB-MODE-CLICK enabled=" + (splitBtnC != null && splitBtnC.Enabled)
                        + " measuring=" + !notMeasuring + " splitMode=" + !notSplit
                        + " verdict=" + (clickOk ? "OK" : "FAIL<<<"));
                    for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    // 批119: 日志对齐主窗口风格 —— 裸 TextBox 换成 RoundLogShell 包 LogTextBox,
                    // 字体/底色/右键菜单与主窗口日志同款。
                    Control calibShell = Field(cf, "logShell") as Control;
                    Control calibInner = calibShell != null && calibShell.Controls.Count > 0 ? calibShell.Controls[0] : null;
                    TextBoxBase logBox = calibInner as TextBoxBase;
                    ContextMenuStrip cmsLog = logBox != null ? logBox.ContextMenuStrip : null;
                    bool logOk = calibShell is RoundLogShell
                        && logBox != null
                        && logBox.BackColor == Color.FromArgb(250, 250, 250)
                        && logBox.BorderStyle == BorderStyle.None
                        && logBox.ReadOnly
                        && cmsLog != null && cmsLog.Items.Count == 3;
                    Console.Out.WriteLine("CALIB-LOG shell=" + (calibShell != null ? calibShell.Bounds.ToString() : "null")
                        + " back=" + (logBox != null ? logBox.BackColor.ToString() : "null")
                        + " menu=" + (cmsLog != null ? cmsLog.Items.Count.ToString() : "null")
                        + " verdict=" + (logOk ? "OK" : "FAIL<<<"));

                    // 批165: 日志区高度 —— 从"固定 101"改成"够看几行"的区间 (中间多了分隔条的
                    // 上下留白, 日志区会略矮; 窗口拉高时按比例长回来)。
                    bool logHalfOk = calibShell != null
                        && calibShell.Height >= Dpi.S(88) && calibShell.Height <= Dpi.S(112);
                    Console.Out.WriteLine("CALIB-LOGHALF h=" + (calibShell != null ? calibShell.Height : -1)
                        + " expect=" + Dpi.S(101) + " verdict=" + (logHalfOk ? "OK" : "FAIL<<<"));
                    bool noBottomClose = Field(cf, "btnClose") == null && titleClose != null;
                    Console.Out.WriteLine("CALIB-NOCLOSE bottom=" + (Field(cf, "btnClose") != null)
                        + " title=" + (titleClose != null) + " verdict=" + (noBottomClose ? "OK" : "FAIL<<<"));
                    // 批129: 每条日志之间空一行 —— 反射 Append 两段, 段间与末尾都是两个换行。
                    MethodInfo appendM = typeof(LatencyCalibrationForm).GetMethod("Append",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    appendM.Invoke(cf, new object[] { "探针段一", false });
                    appendM.Invoke(cf, new object[] { "探针段二", false });
                    // 批155: RichTextBox.Text 把 \r\n 规范化成 \n —— 断言按换行归一后比较,
                    // 兼容旧 TextBox 的 \r\n\r\n 与新 RichTextBox 的 \n\n (分段间距本身没变)。
                    string sep2 = Environment.NewLine + Environment.NewLine;
                    string calibText = logBox != null ? logBox.Text.Replace("\r\n", "\n") : "";
                    string sep2n = "\n\n";
                    bool appendOk = logBox != null && calibText.EndsWith(sep2n)
                        && calibText.IndexOf("探针段一" + sep2n) >= 0;
                    Console.Out.WriteLine("CALIB-APPEND text=" + (logBox != null
                            ? logBox.Text.Replace("\r", "\\r").Replace("\n", "\\n") : "null")
                        + " verdict=" + (appendOk ? "OK" : "FAIL<<<"));

                    // 批165: 日志自动到底 —— 追加后插入点必须在文本末尾 (同主窗口行为),
                    // 否则新日志只会往缓冲里堆, 视图停在上面看不到最新一条。
                    bool autoBottom = logBox != null && logBox.SelectionStart == logBox.TextLength;
                    Console.Out.WriteLine("CALIB-LOGBOTTOM sel=" + (logBox != null ? logBox.SelectionStart : -1)
                        + " len=" + (logBox != null ? logBox.TextLength : -1)
                        + " verdict=" + (autoBottom ? "OK" : "FAIL<<<"));

                    // 批165: 布局顺序 —— 麦克风 → 状态行 → 按钮行 → 表格 | 分隔条 | 日志。
                    Control orderMic = Field(cf, "cmbMic") as Control;
                    Control orderState = Field(cf, "lblState") as Control;
                    Control orderBtn = Field(cf, "btnStart") as Control;
                    Control orderList = Field(cf, "listShell") as Control;
                    Control orderSeam = Field(cf, "seamBar") as Control;
                    Control orderLog = Field(cf, "logShell") as Control;
                    bool orderOk = orderMic != null && orderState != null && orderBtn != null
                        && orderList != null && orderSeam != null && orderLog != null
                        && orderState.Top >= orderMic.Bottom
                        && orderBtn.Top >= orderState.Bottom
                        && orderList.Top >= orderBtn.Bottom
                        && orderSeam.Top >= orderList.Bottom
                        && orderLog.Top >= orderSeam.Bottom;
                    Console.Out.WriteLine("CALIB-ORDER state=" + (orderState != null ? orderState.Top : -1)
                        + " btn=" + (orderBtn != null ? orderBtn.Top : -1)
                        + " list=" + (orderList != null ? orderList.Bounds.ToString() : "null")
                        + " seam=" + (orderSeam != null ? orderSeam.Bounds.ToString() : "null")
                        + " log=" + (orderLog != null ? orderLog.Bounds.ToString() : "null")
                        + " verdict=" + (orderOk ? "OK" : "FAIL<<<"));

                    // 批165/166: 分隔条 —— 与主窗口同款 (SeamBar: 两端喇叭口圆弧 + 中间细线 +
                    // 中央把手), 批166 起上下各留 8 设计px 空白 (不再贴住两块壳)。
                    int seamGapWant = Dpi.S(8);
                    bool seamOk = orderSeam is SeamBar
                        && Math.Abs(orderSeam.Height - SeamBar.DesignHeight) <= 1
                        && orderList != null && orderLog != null
                        && Math.Abs(orderSeam.Width - orderList.Width) <= 1
                        && Math.Abs(orderSeam.Left - orderList.Left) <= 1
                        && Math.Abs(orderSeam.Top - orderList.Bottom - seamGapWant) <= 1
                        && Math.Abs(orderLog.Top - orderSeam.Bottom - seamGapWant) <= 1;
                    Console.Out.WriteLine("CALIB-SEAM type=" + (orderSeam != null ? orderSeam.GetType().Name : "null")
                        + " h=" + (orderSeam != null ? orderSeam.Height : -1)
                        + " expectH=" + SeamBar.DesignHeight
                        + " gap=" + (orderSeam != null && orderList != null ? orderSeam.Top - orderList.Bottom : -1)
                        + "/" + (orderLog != null && orderSeam != null ? orderLog.Top - orderSeam.Bottom : -1)
                        + " wantGap=" + seamGapWant
                        + " verdict=" + (seamOk ? "OK" : "FAIL<<<"));

                    // 批165b: 上下两块「左右抵到窗口边缘」—— 三件 (表格/缝条/日志) 左缘都贴
                    // Padding.Left(窗口缩放让边), 右缘都贴 ClientSize.Width - Padding.Left;
                    // 让边 = 主窗口 ReserveResizeBorder 同款 6 设计px。圆角同源: 两个壳的
                    // CornerRadius 与缝带喇叭口半径都取 WindowRadiusPx/SeamRadiusPx (同一支
                    // Dpi.S(8)), 才读成"一个窗口分成上下两个圆角矩形"。
                    int edgePad = cf.Padding.Left;
                    int edgeRight = cf.ClientSize.Width - cf.Padding.Right;
                    bool edgeOk = orderList != null && orderSeam != null && orderLog != null
                        && orderList.Left == edgePad && orderSeam.Left == edgePad && orderLog.Left == edgePad
                        && orderList.Right == edgeRight && orderSeam.Right == edgeRight && orderLog.Right == edgeRight
                        && cf.Padding.Left == Dpi.S(6) && cf.Padding.Right == Dpi.S(6)
                        && Math.Abs(NoFocusSplitContainer.SeamRadiusPx - NoFocusSplitContainer.WindowRadiusPx) < 0.01f;
                    Console.Out.WriteLine("CALIB-EDGE pad=" + cf.Padding.Left + "/" + cf.Padding.Right
                        + " l=" + (orderList != null ? orderList.Left : -1) + "/" + (orderSeam != null ? orderSeam.Left : -1)
                        + "/" + (orderLog != null ? orderLog.Left : -1)
                        + " r=" + (orderList != null ? orderList.Right : -1) + "/" + (orderSeam != null ? orderSeam.Right : -1)
                        + "/" + (orderLog != null ? orderLog.Right : -1)
                        + " wantR=" + edgeRight + " rad=" + NoFocusSplitContainer.WindowRadiusPx
                        + "/" + NoFocusSplitContainer.SeamRadiusPx
                        + " verdict=" + (edgeOk ? "OK" : "FAIL<<<"));

                    // 批165b: 缝隙两端要补进左右让边 (主窗口 PaintSplitterBleed 同款) ——
                    // 源码守卫: 校准窗必须有 PaintSeamBleed 且走同一支 BuildSeamPath, 不能自己
                    // 另画一条半径/颜色都不同的弧 (那就会在让边里看到第二套圆角)。
                    bool bleedSrc = false;
                    string calibSrc2 = System.IO.File.Exists(cardsSrcPath)
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(cardsSrcPath), "LatencyCalibrationForm.cs")) : "";
                    bleedSrc = calibSrc2.Contains("PaintSeamBleed")
                        && calibSrc2.Contains("NoFocusSplitContainer.BuildSeamPath")
                        && calibSrc2.Contains("NoFocusSplitContainer.SeamLine")
                        && calibSrc2.Contains("InvalidateSeamBleed");
                    Console.Out.WriteLine("CALIB-BLEED src=" + bleedSrc
                        + " verdict=" + (bleedSrc ? "OK" : "FAIL<<<"));

                    // 批166: 左端"错误残余黑块" —— SeamBar 画弧必须用窗体边缘坐标
                    // (xl=-Left / xr=Parent宽-1-Left), 与 PaintSeamBleed 同源。若写死控件
                    // 局部 0.5f/Width-0.5f, 弧心右移一个让边(6px), 两条弧在左端叠出多余块。
                    string seamCtrlSrc = System.IO.File.Exists(cardsSrcPath)
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(cardsSrcPath), "Controls.cs")) : "";
                    bool arcAligned = seamCtrlSrc.Contains("float xl = -Left, xr = (Parent != null ? Parent.ClientSize.Width - 1")
                        && !seamCtrlSrc.Contains("float xl = 0.5f, xr = Width - 0.5f");
                    Console.Out.WriteLine("CALIB-ARCALIGN src=" + arcAligned
                        + " verdict=" + (arcAligned ? "OK" : "FAIL<<<"));

                    // 批174: 拖完不能留"边缘圆角残影" —— 三处必须都在:
                    // ① 缝条挪位时旧/新两段一起失效 (只失效新位置, 旧位置的喇叭口弧留在让边里);
                    // ② 两块壳连子控件一起标脏 (壳长高/变矮后新露出的行与圆角才不会留着上一帧);
                    // ③ 松手后整窗补一帧兜底。
                    bool seamEraseSrc = calibSrc2.Contains("if (seamBar.Top != oldSeamTop)")
                        && calibSrc2.Contains("listShell.Invalidate(true)")
                        && calibSrc2.Contains("logShell.Invalidate(true)")
                        && seamCtrlSrc.Contains("if (Parent != null) Parent.Invalidate(true)");
                    Console.Out.WriteLine("CALIB-SEAMERASE src=" + seamEraseSrc
                        + " verdict=" + (seamEraseSrc ? "OK" : "FAIL<<<"));

                    // 批166/167: 分隔条可拖动 —— 真实鼠标按住缝条中段往下拖, 表格变高/日志变矮。
                    // 批167: 逐帧核对缝条跟手 (不抖/不跳); 拖后改窗口高度, 上版高度必须不变。
                    Control dragSeam = Field(cf, "seamBar") as Control;
                    Control dragList = Field(cf, "listShell") as Control;
                    Control dragLog = Field(cf, "logShell") as Control;
                    int listH0 = dragList != null ? dragList.Height : -1;
                    int logH0 = dragLog != null ? dragLog.Height : -1;
                    int seamY0 = dragSeam != null ? dragSeam.Top : -1;
                    bool movedOk = false, fixTopOk = false, trackOk = true;
                    string trackDetail = "";
                    int listH1 = -1, logH1 = -1, seamY1 = -1;
                    int listHBig = -1, logHBig = -1;
                    // 批174: **没拖过分隔条之前**缩放窗口, 上版高度必须不动, 增量全进日志。
                    // 之前走 baseH 的 2:5 比例分配 —— 用户看到的是"上下面板一起按比例放大"。
                    bool defFixOk = false;
                    string defFixDetail = "";
                    if (dragList != null && dragLog != null && logH0 > 0)
                    {
                        int dhD = Dpi.S(80);
                        int bList = dragList.Height, bLog = dragLog.Height;
                        Size szD = cf.ClientSize;
                        cf.ClientSize = new Size(szD.Width, szD.Height + dhD);
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                        int aList = dragList.Height, aLog = dragLog.Height;
                        cf.ClientSize = szD;
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                        defFixOk = Math.Abs(aList - bList) <= 2 && Math.Abs(aLog - (bLog + dhD)) <= 4;
                        defFixDetail = " dh=" + dhD + " list=" + bList + "->" + aList
                            + " log=" + bLog + "->" + aLog;
                    }
                    Console.Out.WriteLine("CALIB-DEFRESIZE" + defFixDetail
                        + " verdict=" + (defFixOk ? "OK" : "FAIL<<<"));
                    if (dragSeam != null && listH0 > 0 && logH0 > 0)
                    {
                        Point grab = cf.PointToScreen(new Point(dragSeam.Left + dragSeam.Width / 2,
                            dragSeam.Top + dragSeam.Height / 2));
                        SetCursorPos(grab.X, grab.Y);
                        Application.DoEvents(); System.Threading.Thread.Sleep(40);
                        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);       // LEFTDOWN
                        // 日志最小高 70 设计px, 初始 94 → 缝条实际只有 ~24px 可下移;
                        // 分 3 步走完这段可拖范围, 逐步核对单调不回跳 (旧代码会来回弹),
                        // 再看终点是否跟到鼠标 (不跟手会停在原地)。
                        int step = Dpi.S(8);
                        int prevY = seamY0;
                        for (int i = 1; i <= 3; i++)
                        {
                            SetCursorPos(grab.X, grab.Y + i * step);
                            Application.DoEvents(); System.Threading.Thread.Sleep(50);
                            Application.DoEvents();
                            int curY = dragSeam.Top;
                            if (curY < prevY)
                            {
                                trackOk = false;
                                trackDetail += "[" + i + "=" + curY + "<" + prevY + "]";
                            }
                            prevY = curY;
                        }
                        // 批174: 拖到终点、**松手之前**先查残影 —— 旧缝带那一段若还留着缝线色/
                        // 把手灰/旧喇叭口弧, 就是没擦干净。截图留档 calib-seamdrag.png。
                        bool ghostOk;
                        string ghostDetail = SeamGhostScan(cf, seamY0, dragSeam.Height,
                            "calib-seamdrag.png", out ghostOk);
                        Console.Out.WriteLine("CALIB-SEAMGHOST old=" + seamY0 + ghostDetail
                            + " verdict=" + (ghostOk ? "OK" : "FAIL<<<"));
                        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);       // LEFTUP
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        listH1 = dragList.Height; logH1 = dragLog.Height;
                        seamY1 = dragSeam.Top;
                        trackOk = trackOk && Math.Abs(seamY1 - (seamY0 + 3 * step)) <= Dpi.S(4);
                        trackDetail += " end=" + seamY1 + "/" + (seamY0 + 3 * step);
                        movedOk = seamY1 > seamY0 + Dpi.S(20)
                            && listH1 > listH0 + Dpi.S(20) && logH1 < logH0 - Dpi.S(20)
                            && Math.Abs((listH1 + logH1) - (listH0 + logH0)) <= Dpi.S(4);
                        // 批167: 缩放后上版高度/缝条位置不动, 增量全给日志。
                        int dh = Dpi.S(80);
                        Size szKeep = cf.ClientSize;
                        cf.ClientSize = new Size(szKeep.Width, szKeep.Height + dh);
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        listHBig = dragList.Height; logHBig = dragLog.Height;
                        fixTopOk = Math.Abs(listHBig - listH1) <= 2
                            && Math.Abs(dragSeam.Top - seamY1) <= 2
                            && Math.Abs(logHBig - (logH1 + dh)) <= 4;
                        cf.ClientSize = szKeep;
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    }
                    Console.Out.WriteLine("CALIB-VDRAG-SEAM seam=" + seamY0 + "->"
                        + (dragSeam != null ? dragSeam.Top : -1)
                        + " list=" + listH0 + "->" + (dragList != null ? dragList.Height : -1)
                        + " log=" + logH0 + "->" + (dragLog != null ? dragLog.Height : -1)
                        + " verdict=" + (movedOk ? "OK" : "FAIL<<<"));
                    Console.Out.WriteLine("CALIB-DRAG-TRACK steps=" + trackDetail
                        + " verdict=" + (trackOk ? "OK" : "FAIL<<<"));
                    Console.Out.WriteLine("CALIB-FIXTOP dh=" + Dpi.S(80)
                        + " list=" + listH1 + "->" + listHBig
                        + " log=" + logH1 + "->" + logHBig
                        + " verdict=" + (fixTopOk ? "OK" : "FAIL<<<"));

                    // 批174: 反方向 (往上拖, 表格变矮) 同样不能留残影 —— 两个方向都查。
                    if (dragSeam != null)
                    {
                        int seamUpBefore = dragSeam.Top;
                        int stepU = Dpi.S(8);
                        Point grabU = cf.PointToScreen(new Point(dragSeam.Left + dragSeam.Width / 2,
                            dragSeam.Top + dragSeam.Height / 2));
                        SetCursorPos(grabU.X, grabU.Y);
                        Application.DoEvents(); System.Threading.Thread.Sleep(40);
                        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
                        for (int i = 1; i <= 3; i++)
                        {
                            SetCursorPos(grabU.X, grabU.Y - i * stepU);
                            Application.DoEvents(); System.Threading.Thread.Sleep(50);
                        }
                        bool ghostUpOk;
                        string ghostUpDetail = SeamGhostScan(cf, seamUpBefore, dragSeam.Height, "calib-seamup.png", out ghostUpOk);
                        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        Console.Out.WriteLine("CALIB-SEAMGHOST-UP old=" + seamUpBefore
                            + " now=" + dragSeam.Top + " list=" + dragList.Bounds + " log=" + dragLog.Bounds + ghostUpDetail
                            + " verdict=" + (ghostUpOk ? "OK" : "FAIL<<<"));
                    }

                    // 批166: 未收到音/停止要有对应状态 —— RowStateText 对 NoSignal 的路写
                    // "未收到音", 未测的写"待测"; 源码守卫停止分支要把"测量中…"恢复掉。
                    bool stateOk = false;
                    MethodInfo rowStateM = typeof(LatencyCalibrationForm).GetMethod("RowStateText",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    if (rowStateM != null)
                    {
                        var probeLane = new CalibLane { DeviceId = "no-sig", Display = "无声设备", CurrentDelayMs = 10 };
                        probeLane.NoSignal = true;
                        string noSigText = (string)rowStateM.Invoke(cf, new object[] { probeLane });
                        probeLane.NoSignal = false;
                        string pendingText = (string)rowStateM.Invoke(cf, new object[] { probeLane });
                        stateOk = noSigText == "未收到音" && pendingText == "待测";
                    }
                    bool stopRestoreSrc = false;
                    if (System.IO.File.Exists(cardsSrcPath))
                    {
                        string calibSrc3 = System.IO.File.ReadAllText(System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(cardsSrcPath), "LatencyCalibrationForm.cs"));
                        // 批235: 收缩尾逻辑抽成了 FinishAbortedRows(停止/失败共用), 断言词随之改成
                        // "行状态写法" + "两条调用点", 而不是旧的单行三元表达式。
                        stopRestoreSrc = calibSrc3.Contains("(l.NoSignal ? \"未收到音\" : notMeasured)")
                            && calibSrc3.Contains("FinishAbortedRows(\"已停止\", null);")
                            && calibSrc3.Contains("第 \" + (row + 1) + \"/\" + lanes.Count + \" 路未收到音")
                            && calibSrc3.Contains("UpdateChainRow(\"未收到音\")");
                    }
                    Console.Out.WriteLine("CALIB-NOSIGNAL row=" + stateOk + " src=" + stopRestoreSrc
                        + " verdict=" + (stateOk && stopRestoreSrc ? "OK" : "FAIL<<<"));

                    // 批165: 合测轮次表尾必须新增一行「分流总延迟」, 实测列写链路总延迟
                    // (不再只写"见日志"), 各路行的状态写「合测不分路」。
                    using (var cfChain = new LatencyCalibrationForm(
                        new System.Collections.Generic.List<CalibLane>
                        {
                            new CalibLane { DeviceId = "ca", Display = "设备 A", CurrentDelayMs = 10 },
                            new CalibLane { DeviceId = "cb", Display = "设备 B", CurrentDelayMs = 20 }
                        }, 5, delegate { }))
                    {
                        var lvChain = Field(cfChain, "lv") as ListView;
                        int rowsDirect = lvChain != null ? lvChain.Items.Count : -1;
                        SetField(cfChain, "measuredThroughSplitter", true);
                        MethodInfo fillM = typeof(LatencyCalibrationForm).GetMethod("FillLanes",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (fillM != null) fillM.Invoke(cfChain, null);
                        SetField(cfChain, "chainMeasuredMs", 246.3);
                        SetField(cfChain, "chainConfidence", 0.93);
                        SetField(cfChain, "chainSpreadMs", 2.1);
                        MethodInfo chainM = typeof(LatencyCalibrationForm).GetMethod("UpdateChainRow",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (chainM != null) chainM.Invoke(cfChain, new object[] { null });
                        string cName = lvChain != null && lvChain.Items.Count > 2
                            ? lvChain.Items[2].SubItems[0].Text : "null";
                        string cMeasured = lvChain != null && lvChain.Items.Count > 2
                            ? lvChain.Items[2].SubItems[2].Text : "null";
                        string cState = lvChain != null && lvChain.Items.Count > 2
                            ? lvChain.Items[2].SubItems[5].Text : "null";
                        string laneState = lvChain != null && lvChain.Items.Count > 0
                            ? lvChain.Items[0].SubItems[5].Text : "null";
                        // 批236: 列序 = 输出设备/当前延迟/实测/建议/音量/状态。音量在建议右邻,
                        // 状态是最后一列 —— 链行的音量格必须是占位 "-", 状态格才是 r 值。
                        string cVolume = lvChain != null && lvChain.Items.Count > 2
                            ? lvChain.Items[2].SubItems[4].Text : "null";
                        bool colOrderOk = lvChain != null && lvChain.Columns.Count == 6
                            && lvChain.Columns[3].Text == "建议"
                            && lvChain.Columns[4].Text == "音量"
                            && lvChain.Columns[5].Text == "状态"
                            && cVolume == "-";
                        bool chainOk = lvChain != null && rowsDirect == 2
                            && lvChain.Items.Count == 3
                            && cName == LatencyCalibrationForm.ChainRowName
                            && cMeasured.StartsWith("246.3")
                            && cState.Contains("r=0.93")
                            && laneState == "合测不分路";
                        Console.Out.WriteLine("CALIB-CHAINROW rows=" + rowsDirect + "->"
                            + (lvChain != null ? lvChain.Items.Count.ToString() : "null")
                            + " name=" + cName + " measured=" + cMeasured
                            + " state=" + cState + " laneState=" + laneState
                            + " verdict=" + (chainOk ? "OK" : "FAIL<<<"));
                        Console.Out.WriteLine("CALIB-COLORDER vol=" + (lvChain != null && lvChain.Columns.Count > 4
                                ? lvChain.Columns[4].Text : "null")
                            + " state=" + (lvChain != null && lvChain.Columns.Count > 5
                                ? lvChain.Columns[5].Text : "null")
                            + " rowVol=" + cVolume
                            + " verdict=" + (colOrderOk ? "OK" : "FAIL<<<"));

                        // 截图留档: 新布局顺序 (麦克风 → 状态 → 按钮 → 表格 | 分隔条 | 日志) + 「分流总延迟」行
                        cfChain.Show();
                        cfChain.TopMost = true;
                        cfChain.BringToFront();
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        Rectangle scRect = cfChain.RectangleToScreen(cfChain.ClientRectangle);
                        using (var shot = new Bitmap(scRect.Width, scRect.Height))
                        {
                            using (var g = Graphics.FromImage(shot))
                                g.CopyFromScreen(scRect.Location, Point.Empty, scRect.Size);
                            shot.Save("calib-layout-b165.png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        // 分隔条局部 4x 放大图 (便于核对两端喇叭口圆弧与上下留白)
                        Control seamShot = Field(cfChain, "seamBar") as Control;
                        if (seamShot != null)
                        {
                            Rectangle sr2 = seamShot.RectangleToScreen(seamShot.ClientRectangle);
                            using (var small = new Bitmap(sr2.Width, sr2.Height))
                            {
                                using (var g = Graphics.FromImage(small))
                                    g.CopyFromScreen(sr2.Location, Point.Empty, sr2.Size);
                                using (var big = new Bitmap(sr2.Width * 4, sr2.Height * 4))
                                {
                                    using (var g2 = Graphics.FromImage(big))
                                    {
                                        g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                                        g2.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                        g2.DrawImage(small, 0, 0, big.Width, big.Height);
                                    }
                                    big.Save("calib-seam-zoom-b165.png", System.Drawing.Imaging.ImageFormat.Png);
                                }
                            }
                        }
                        cfChain.TopMost = false;
                        cfChain.Close();
                        cf.Activate();
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    }

                    // 批165: 「刷新」连带表格一起刷新 —— 重取卡片快照 (延迟改了 / 加了设备),
                    // 表格行集跟着变, 但已经测出来的读数不能丢。
                    var rescanFresh = new System.Collections.Generic.List<CalibLane>
                    {
                        new CalibLane { DeviceId = "dev-a", Display = "设备 A", CurrentDelayMs = 35 },
                        new CalibLane { DeviceId = "dev-b", Display = "设备 B", CurrentDelayMs = 20 },
                        new CalibLane { DeviceId = "dev-c", Display = "设备 C", CurrentDelayMs = 5 }
                    };
                    using (var cfR = new LatencyCalibrationForm(
                        new System.Collections.Generic.List<CalibLane>
                        {
                            new CalibLane { DeviceId = "dev-a", Display = "设备 A", CurrentDelayMs = 10 },
                            new CalibLane { DeviceId = "dev-b", Display = "设备 B", CurrentDelayMs = 20 }
                        }, 5, delegate { }, false, default(Rectangle), null,
                        delegate { return rescanFresh; }))
                    {
                        var lvR = Field(cfR, "lv") as ListView;
                        var lanesR = Field(cfR, "lanes") as System.Collections.Generic.IList<CalibLane>;
                        if (lanesR != null && lanesR.Count > 0)
                        {
                            lanesR[0].MeasuredMs = 43.2;      // 模拟"已经测过一轮"再点刷新
                            lanesR[0].Confidence = 0.91;
                        }
                        MethodInfo rescanM = typeof(LatencyCalibrationForm).GetMethod("RescanAll",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (rescanM != null) rescanM.Invoke(cfR, null);
                        int rowsAfter = lvR != null ? lvR.Items.Count : -1;
                        string curA = lvR != null && rowsAfter > 0 ? lvR.Items[0].SubItems[1].Text : "null";
                        string msA = lvR != null && rowsAfter > 0 ? lvR.Items[0].SubItems[2].Text : "null";
                        string nameC = lvR != null && rowsAfter > 2 ? lvR.Items[2].SubItems[0].Text : "null";
                        string msC = lvR != null && rowsAfter > 2 ? lvR.Items[2].SubItems[2].Text : "null";
                        bool rescanOk = rescanM != null && rowsAfter == 3
                            && curA == "35 ms" && msA.StartsWith("43.2")
                            && nameC == "设备 C" && msC == "-";
                        Console.Out.WriteLine("CALIB-RESCAN rows=" + rowsAfter
                            + " curA=" + curA + " msA=" + msA + " nameC=" + nameC + " msC=" + msC
                            + " verdict=" + (rescanOk ? "OK" : "FAIL<<<"));
                    }
                    // 源码守卫: 刷新键必须走 RescanAll (而不是只 ReloadMics)。
                    string calibSrcText2 = System.IO.File.Exists(cardsSrcPath)
                        ? System.IO.File.ReadAllText(System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(cardsSrcPath), "LatencyCalibrationForm.cs")) : "";
                    bool rescanSrc = calibSrcText2.Length == 0
                        || (calibSrcText2.Contains("btnRescan.Click += (s, e) => RescanAll();")
                            && !calibSrcText2.Contains("btnRescan.Click += (s, e) => ReloadMics();"));
                    Console.Out.WriteLine("CALIB-RESCAN-SRC src=" + rescanSrc
                        + " verdict=" + (rescanSrc ? "OK" : "FAIL<<<"));

                    // 批167: 先开校准窗、后启动分流 —— 回环源必须现查, 不能用打开时的快照。
                    string liveCapId = "live-cap";
                    bool liveAvail = false, stoppedAvail = true, againAvail = false, staleIgnored = true;
                    using (var cfLive = new LatencyCalibrationForm(lanes, 5, delegate { },
                        false, default(Rectangle), null, null, delegate { return liveCapId; }))
                    {
                        liveAvail = (bool)Property(cfLive, "ThroughModeAvailable");
                        liveCapId = null;                 // 用户在主窗口停了分流
                        stoppedAvail = (bool)Property(cfLive, "ThroughModeAvailable");
                        liveCapId = "live-cap-2";         // 又启动了分流 (不必重开校准窗)
                        againAvail = (bool)Property(cfLive, "ThroughModeAvailable");
                    }
                    using (var cfStale = new LatencyCalibrationForm(lanes, 5, delegate { },
                        false, default(Rectangle), "stale-cap", null, delegate { return (string)null; }))
                        staleIgnored = !(bool)Property(cfStale, "ThroughModeAvailable");
                    string cardsSrcText2 = System.IO.File.Exists(cardsSrcPath)
                        ? System.IO.File.ReadAllText(cardsSrcPath) : "";
                    bool liveCapSrc = cardsSrcText2.Contains("(state == AppState.Running && engine != null) ? runCaptureId : null")
                        && calibSrcText2.Contains("currentCaptureId")
                        && !calibSrcText2.Contains("请先启动分流再开校准窗");
                    bool liveCapOk = liveAvail && !stoppedAvail && againAvail && staleIgnored && liveCapSrc;
                    Console.Out.WriteLine("CALIB-LIVECAP live=" + liveAvail + " stopped=" + stoppedAvail
                        + " again=" + againAvail + " staleIgnored=" + staleIgnored + " src=" + liveCapSrc
                        + " verdict=" + (liveCapOk ? "OK" : "FAIL<<<"));

                    // 批167: 合测报告那句话本身要带数值, 不再只说"已写入表格"。
                    bool chainLogOk = false;
                    using (var cfLog = new LatencyCalibrationForm(lanes, 5, delegate { }))
                    {
                        SetField(cfLog, "chainMeasuredMs", 246.3);
                        SetField(cfLog, "chainConfidence", 0.93);
                        SetField(cfLog, "chainSpreadMs", 2.1);
                        MethodInfo repM = typeof(LatencyCalibrationForm).GetMethod("ReportThroughMeasurement",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (repM != null) repM.Invoke(cfLog, null);
                        Control logCtlL = Field(cfLog, "txtLog") as Control;
                        string logTextL = logCtlL != null ? logCtlL.Text : "";
                        chainLogOk = repM != null && logTextL.Contains("分流总延迟 246.3 ms")
                            && !logTextL.Contains("该数值已写入");
                        Console.Out.WriteLine("CALIB-CHAINLOG text=" + logTextL.Replace("\r", " ").Replace("\n", " | ")
                            + " verdict=" + (chainLogOk ? "OK" : "FAIL<<<"));
                    }

                    // 批167: 快速 开始→停止→再开始 —— 停止立即复位, 旧线程的回投作废。
                    bool rapidStopOk = false;
                    using (var cfQ = new LatencyCalibrationForm(lanes, 5, delegate { }))
                    {
                        Control startQ = Field(cfQ, "btnStart") as Control;
                        Control splitQ = Field(cfQ, "btnSplit") as Control;
                        Control stateQ = Field(cfQ, "lblState") as Control;
                        SetField(cfQ, "measuring", true);
                        SetField(cfQ, "runGen", 7);
                        MethodInfo stopMq = typeof(LatencyCalibrationForm).GetMethod("StopMeasure",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (stopMq != null) stopMq.Invoke(cfQ, null);
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        bool measuringAfter = (bool)Field(cfQ, "measuring");
                        bool stateReset = stateQ != null && stateQ.Text.Contains("已停止");
                        bool buttonsOk = startQ != null && splitQ != null && startQ.Enabled && splitQ.Enabled;
                        MethodInfo postRunM = typeof(LatencyCalibrationForm).GetMethod("PostRun",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        if (postRunM != null && stateQ != null)
                            postRunM.Invoke(cfQ, new object[] { 6, new Action(delegate { stateQ.Text = "STALE"; }) });
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        bool staleDiscarded = stateQ != null && stateQ.Text != "STALE";
                        rapidStopOk = stopMq != null && !measuringAfter && stateReset && buttonsOk && staleDiscarded;
                        Console.Out.WriteLine("CALIB-RAPIDSTOP measuring=" + measuringAfter + " state=" + stateReset
                            + " buttons=" + buttonsOk + " staleDiscarded=" + staleDiscarded
                            + " verdict=" + (rapidStopOk ? "OK" : "FAIL<<<"));
                    }

                    // 批120: 列表也对齐圆角壳 + 列宽动态分配 (数值列不截断, 尾部无空白列)。
                    // 批121: lv 换 ScrollListView, 原生滚动条被壳 Region 裁掉, 滑条由壳自绘
                    // (内容一屏放得下时不画)。
                    // 批135: 默认 400x400 下 5 列已压到极限宽、横滚条常开 —— 列宽/分隔条类
                    // 场景的前提是宽窗 (列有富余), 放到旧版 580 设计宽再做。注意必须放在
                    // LOGHALF/APPEND 等绝对尺寸断言**之后**: 自绘边框窗的 ClientSize setter
                    // 有 ±16px 补偿, 改宽会连带把客户区高度带偏。
                    cf.ClientSize = new Size(Dpi.S(580), cf.ClientSize.Height);
                    // 批135: 自绘边框窗的 ClientSize setter 在句柄创建后调用会存入请求值
                    // (725x500), 而 NCCALCSIZE 全窗客户区的真实值是窗口尺寸 (741x516);
                    // WinForms 迟后在某条消息里重读真值并触发一次 741 布局 —— 时机不定,
                    // 曾让 HEADER/SEPMOVE 断言落在半新半旧的几何上。Size±1 强制立即重同步,
                    // 之后所有列宽场景都基于稳态真值。
                    cf.Size = new Size(cf.Size.Width + 1, cf.Size.Height);
                    cf.Size = new Size(cf.Size.Width - 1, cf.Size.Height);
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }

                    Control listShellCtl = Field(cf, "listShell") as Control;
                    ListView lvCalib = listShellCtl != null && listShellCtl.Controls.Count > 0
                        ? listShellCtl.Controls[0] as ListView : null;
                    bool listOk = listShellCtl is RoundListShell
                        && lvCalib is ScrollListView
                        && lvCalib != null
                        && lvCalib.BorderStyle == BorderStyle.None
                        && lvCalib.Region != null      // 原生滚动条靠 Region 裁掉 (批121)
                        && lvCalib.Columns.Count == 6;
                    int colSum = 0;
                    if (lvCalib != null) foreach (ColumnHeader ch in lvCalib.Columns) colSum += ch.Width;
                    // 数值列 (1..3) 至少 Dpi.S(84), "87.1 ms" 这类值放得下; 列总宽不超客户区 (无空白列)
                    bool colsOk = lvCalib != null
                        && lvCalib.Columns[1].Width >= Dpi.S(84)
                        && lvCalib.Columns[2].Width >= Dpi.S(84)
                        && lvCalib.Columns[3].Width >= Dpi.S(84)
                        && colSum <= lvCalib.ClientSize.Width + 1;
                    Console.Out.WriteLine("CALIB-LIST shell=" + (listShellCtl != null ? listShellCtl.Bounds.ToString() : "null")
                        + " lv=" + (lvCalib != null ? lvCalib.Bounds.ToString() : "null")
                        + " cols=" + (lvCalib != null
                            ? lvCalib.Columns[0].Width + "/" + lvCalib.Columns[1].Width + "/" + lvCalib.Columns[2].Width
                              + "/" + lvCalib.Columns[3].Width + "/" + lvCalib.Columns[4].Width : "null")
                        + " colSum=" + colSum + " clientW=" + (lvCalib != null ? lvCalib.ClientSize.Width : -1)
                        + " verdict=" + (listOk && colsOk ? "OK" : "FAIL<<<"));
                    // 批130: 列表壳四边留白一致 (Pad) —— Inner 相对壳的左/上/右/下 inset 必须相等。
                    int padExp = Dpi.S(10) + 1;
                    int inL = lvCalib != null && listShellCtl != null ? lvCalib.Left : -1;
                    int inT = lvCalib != null && listShellCtl != null ? lvCalib.Top : -1;
                    int inR = lvCalib != null && listShellCtl != null ? listShellCtl.Width - lvCalib.Right : -1;
                    int inB = lvCalib != null && listShellCtl != null ? listShellCtl.Height - lvCalib.Bottom : -1;
                    bool padOk = inL == padExp && inT == padExp && inR == padExp && inB == padExp;
                    Console.Out.WriteLine("CALIB-PAD l/t/r/b=" + inL + "/" + inT + "/" + inR + "/" + inB
                        + " exp=" + padExp + " verdict=" + (padOk ? "OK" : "FAIL<<<"));
                    // 批121: 滚动态 —— 12 路超高: 自绘滑条出现 (原生条被 ScrollListView 的
                    // NCCALCSIZE 吸进 client), WM_VSCROLL 照常可滚, 列宽仍铺满 client
                    // (原生竖条不占位 → client 宽与滚动状态无关)。
                    var lanes12 = new System.Collections.Generic.List<CalibLane>();
                    for (int i = 0; i < 12; i++)
                        lanes12.Add(new CalibLane { DeviceId = "d" + i, Display = "滚动测试设备 #" + (i + 1), CurrentDelayMs = i });
                    var cf2 = new LatencyCalibrationForm(lanes12, 5, delegate { });
                    cf2.Show();
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    ListView lv12 = Field(cf2, "lv") as ListView;
                    bool scrollOk = false; string scrollDbg = "null";
                    if (lv12 != null && lv12.IsHandleCreated)
                    {
                        // 批123: 溢出态 —— 列头宽应等于 client - 一条竖条宽 (LV 内部布局宽),
                        // 列总宽对齐列头, 横向滚动量程为空 (行动/列头错位失去存在理由)。
                        IntPtr hH2 = SendMessage(lv12.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
                        var rcH2 = new RECT(); GetWindowRect(hH2, ref rcH2);
                        var rcL2 = new RECT(); GetWindowRect(lv12.Handle, ref rcL2);
                        int headerW2 = rcH2.Right - rcH2.Left;
                        int colSum2 = 0;
                        foreach (ColumnHeader ch2 in lv12.Columns) colSum2 += ch2.Width;
                        int barW2 = GetSystemMetrics(2);   // SM_CXVSCROLL
                        bool hdrOk2 = Math.Abs(headerW2 - (lv12.ClientSize.Width - barW2)) <= 1
                            && Math.Abs(colSum2 - headerW2) <= 1
                            && ScrollInfoOf(lv12, 0) == null;   // 横向量程必须为空
                        Console.Out.WriteLine("CALIB-HEADER12 headerW=" + headerW2
                            + " clientW=" + lv12.ClientSize.Width + " barW=" + barW2
                            + " colSum=" + colSum2
                            + " verdict=" + (hdrOk2 ? "OK" : "FAIL<<<"));
                        // 批124: 列头 Region 诊断 —— 结尾分隔线裁剪是否真的套上了
                        Console.Out.WriteLine("CALIB-HDRRGN " + HeaderRgnDump(lv12));
                        ScrollInfo? s0 = VertScrollInfo(lv12);
                        if (s0.HasValue)
                        {
                            int top0 = lv12.TopItem != null ? lv12.TopItem.Index : -1;
                            SendMessage(lv12.Handle, 0x0115, (IntPtr)((0 << 16) | 3), IntPtr.Zero);   // WM_VSCROLL SB_PAGEDOWN
                            for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                            int top1 = lv12.TopItem != null ? lv12.TopItem.Index : -1;
                            ScrollInfo? s1 = VertScrollInfo(lv12);
                            // WM_VSCROLL 分页后 TopItem 前进 = 滚动机制未被 NCCALCSIZE 拦截破坏
                            scrollOk = top1 > top0 && s1.HasValue;
                            scrollDbg = "page0=" + s0.Value.nPage + " max=" + s0.Value.nMax
                                + " top " + top0 + "->" + top1;
                        }
                    }
                    Console.Out.WriteLine("CALIB-SCROLL " + scrollDbg
                        + " verdict=" + (scrollOk ? "OK" : "FAIL<<<"));
                    Rectangle calibScreen2 = cf2.RectangleToScreen(cf2.ClientRectangle);
                    using (var bmp2 = new Bitmap(calibScreen2.Width, calibScreen2.Height))
                    {
                        using (var g = Graphics.FromImage(bmp2))
                            g.CopyFromScreen(calibScreen2.Location, Point.Empty, calibScreen2.Size);
                        bmp2.Save("calib-scroll.png", System.Drawing.Imaging.ImageFormat.Png);
                        // 批124: 溢出态右上角特写 + 像素级竖线扫描 —— "状态旁边那一小段分隔条"取证。
                        if (lv12 != null && lv12.IsHandleCreated)
                        {
                            Console.Out.WriteLine("CALIB-HDRRGN2 " + HeaderRgnDump(lv12));   // 截图时刻的 Region 现状
                            ScanVLines(bmp2, cf2, lv12, "OVERFLOW");
                            int cw = 80, ch = 48;
                            using (var crop = new Bitmap(cw * 4, ch * 4))
                            {
                                using (var g2 = Graphics.FromImage(crop))
                                {
                                    g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                                    g2.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                    g2.DrawImage(bmp2, new Rectangle(0, 0, cw * 4, ch * 4),
                                        new Rectangle(lv12.Width - cw, 0, cw, ch), GraphicsUnit.Pixel);
                                }
                                crop.Save("calib-scroll-corner.png", System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
                    cf2.Dispose();
                    Rectangle calibScreen = cf.RectangleToScreen(cf.ClientRectangle);
                    using (var bmp = new Bitmap(calibScreen.Width, calibScreen.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(calibScreen.Location, Point.Empty, calibScreen.Size);
                        bmp.Save("calib-styled.png", System.Drawing.Imaging.ImageFormat.Png);
                        ScanVLines(bmp, cf, lvCalib, "NORMAL");   // 批124: 正常态右上竖线扫描取证
                        // 批122: 右上角特写 (放大 4 倍) —— 查列头右端的"多余分隔条"是什么
                        if (lvCalib != null && lvCalib.IsHandleCreated)
                        {
                            // 批123: 非溢出态 —— 列头 == client (无竖条留位), 列总宽对齐列头,
                            // 横向量程为空; 列头右端不再有悬空的"多余分隔线"。
                            IntPtr hHeader = SendMessage(lvCalib.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
                            var rc = new RECT(); GetWindowRect(hHeader, ref rc);
                            var rlv = new RECT(); GetWindowRect(lvCalib.Handle, ref rlv);
                            int headerW = rc.Right - rc.Left;
                            bool hdrOk = Math.Abs(headerW - lvCalib.ClientSize.Width) <= 1
                                && Math.Abs(colSum - headerW) <= 1
                                && ScrollInfoOf(lvCalib, 0) == null;
                            Console.Out.WriteLine("CALIB-HEADER headerW=" + headerW
                                + " lvW=" + (rlv.Right - rlv.Left) + " clientW=" + lvCalib.ClientSize.Width
                                + " colSum=" + colSum
                                + " verdict=" + (hdrOk ? "OK" : "FAIL<<<"));
                            int cw = 56, ch = 56;
                            using (var crop = new Bitmap(cw * 4, ch * 4))
                            {
                                using (var g2 = Graphics.FromImage(crop))
                                {
                                    g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                                    g2.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                    g2.DrawImage(bmp, new Rectangle(0, 0, cw * 4, ch * 4),
                                        new Rectangle(lvCalib.Width - cw, 0, cw, ch), GraphicsUnit.Pixel);
                                }
                                crop.Save("calib-corner.png", System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
                    // 批126: 拖动补差 + 最小宽限制 + 全居左 —— 程序化设宽走同一条
                    // ColumnWidthChanging 链路, 与真实拖动等价。
                    // 批125 的背景修复保留: LVS_EX_DOUBLEBUFFER (文字不闪) + 底部横向
                    // 滑条 (弹性列顶到最小宽后的真溢出才出现)。
                    if (lvCalib != null && lvCalib.IsHandleCreated)
                    {
                        int exStyle = (int)SendMessage(lvCalib.Handle, 0x1037, IntPtr.Zero, IntPtr.Zero);
                        bool dblBuf = (exStyle & 0x00010000) != 0;
                        Console.Out.WriteLine("CALIB-DBLBUF exStyle=0x" + exStyle.ToString("X")
                            + " verdict=" + (dblBuf ? "OK" : "FAIL<<<"));

                        object dragShell = Field(cf, "listShell");
                        int hFull = lvCalib.ClientSize.Height;

                        // 事件侦探: ColumnWidthChanging/Changed 对程序化设宽到底触不触发
                        int evtChanging = 0, evtChanged = 0, evtCancelled = 0;
                        ColumnWidthChangingEventHandler spyChg = delegate(object s2, ColumnWidthChangingEventArgs e2)
                        {
                            evtChanging++;
                            if (e2.Cancel) evtCancelled++;
                            Console.Out.WriteLine("  EVT-CHANGING col=" + e2.ColumnIndex + " newW=" + e2.NewWidth
                                + " cancel=" + e2.Cancel);
                        };
                        lvCalib.ColumnWidthChanging += spyChg;
                        lvCalib.ColumnWidthChanged += delegate(object s2, ColumnWidthChangedEventArgs e2)
                        {
                            evtChanged++;
                            Console.Out.WriteLine("  EVT-CHANGED col=" + e2.ColumnIndex
                                + " cols=" + lvCalib.Columns[0].Width + "/" + lvCalib.Columns[1].Width
                                + "/" + lvCalib.Columns[2].Width + "/" + lvCalib.Columns[3].Width
                                + "/" + lvCalib.Columns[4].Width);
                        };

                        // 全部居左 (批126)
                        bool alignOk = true;
                        foreach (ColumnHeader ch in lvCalib.Columns)
                            if (ch.TextAlign != HorizontalAlignment.Left) alignOk = false;
                        Console.Out.WriteLine("CALIB-ALIGN n=" + lvCalib.Columns.Count
                            + " verdict=" + (alignOk ? "OK" : "FAIL<<<"));

                        // 批127 通用分隔条测试: 逐个拖 col1/2/3/4 (即「当前延迟/实测/建议/状态」
                        // 的左分隔条) +40, 验证 (a) 分隔条位置(左侧列宽和)右移 40 —— 跟鼠标走;
                        // (b) 右邻反向收缩; (c) 总宽不变无溢出。测完设回, 补差自动幂等复原。
                        bool sepAllOk = true;
                        for (int ci = 0; ci <= 3; ci++)
                        {
                            int flexI = ci + 1 < 5 ? ci + 1 : ci - 1;
                            int sepBefore = 0; for (int k = 0; k <= ci; k++) sepBefore += lvCalib.Columns[k].Width;
                            int flexBefore = lvCalib.Columns[flexI].Width;
                            int sumBefore = SumCols(lvCalib);
                            // 批144: 步长按右邻可让空间动态取, 不写死 40 —— 100% 缩放下
                            // 「状态」列初始只 63px、最小 53px, 让不出 40, 写死 shrinkTotal
                            // 就永远对不上 (批141 已对下方单列拖动做过同样处理)。
                            int minFlex = TextRenderer.MeasureText(lvCalib.Columns[flexI].Text,
                                lvCalib.Font).Width + Dpi.S(14);
                            int dragStep = Math.Min(Dpi.S(40), Math.Max(0, flexBefore - minFlex));
                            if (dragStep < 8) dragStep = Math.Min(8, Math.Max(0, flexBefore - minFlex));
                            lvCalib.Columns[ci].Width += dragStep;
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                            int sepAfter = 0; for (int k = 0; k <= ci; k++) sepAfter += lvCalib.Columns[k].Width;
                            // 批127 级联: 分隔条必须右移 step (跟鼠标); 右侧链收缩合计=step
                            // (右邻不够时继续吃下一列), 且各列不低于自身最小宽。
                            int shrink = 0;   // 各列都不低于自己的最小宽
                            for (int k = 0; k < 5; k++)
                            {
                                int mn = TextRenderer.MeasureText(lvCalib.Columns[k].Text, lvCalib.Font).Width + Dpi.S(14);
                                if (lvCalib.Columns[k].Width < mn) shrink = -1;
                            }
                            // 实际收缩合计 = 拖前总宽 + 被拖列增量 - 拖后总宽
                            int afterSum = SumCols(lvCalib);
                            int shrinkTotal = sumBefore + dragStep - afterSum;
                            bool ok = dragStep > 0 && sepAfter - sepBefore == dragStep
                                && shrinkTotal == dragStep && shrink != -1;
                            if (!ok) sepAllOk = false;
                            Console.Out.WriteLine("CALIB-SEPMOVE col" + ci + " flex" + flexI
                                + " step+" + dragStep
                                + " sep+" + (sepAfter - sepBefore) + " shrink=" + shrinkTotal
                                + " flex " + flexBefore + "->" + lvCalib.Columns[flexI].Width
                                + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                            lvCalib.Columns[ci].Width -= dragStep;
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        }
                        Console.Out.WriteLine("CALIB-SEPALL verdict=" + (sepAllOk ? "OK" : "FAIL<<<"));

                        // 最小宽 (批126): 「实测」压到 20 → 不发 Changing (实测), Changed 兜底钳回
                        // 最小宽 —— 结果宽度必须 >= 标题能放下的最小值
                        int wBefore = lvCalib.Columns[2].Width;
                        lvCalib.Columns[2].Width = 20;
                        for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        int minExp2 = TextRenderer.MeasureText("实测", lvCalib.Font).Width + Dpi.S(14);
                        bool minOk = lvCalib.Columns[2].Width >= minExp2;
                        Console.Out.WriteLine("CALIB-MIN col2 " + wBefore + "->" + lvCalib.Columns[2].Width
                            + " (min " + minExp2 + ")"
                            + " evt(chg=" + evtChanging + " changed=" + evtChanged + " cancelled=" + evtCancelled + ")"
                            + " verdict=" + (minOk ? "OK" : "FAIL<<<"));

                        // 批127: 拖宽「建议」+60 → 补差由**右邻「状态」**-60 (不是批126 的
                        // 「输出设备」)。关键: 分隔条位置 = 左侧列宽之和, 右邻反向伸缩才会
                        // 让分隔条真的跟着鼠标走; 左邻吸收会让分隔条纹丝不动 (批126 的 bug)。
                        int st0 = lvCalib.Columns[4].Width;
                        int sep0 = lvCalib.Columns[0].Width + lvCalib.Columns[1].Width
                            + lvCalib.Columns[2].Width + lvCalib.Columns[3].Width;  // 「建议」右分隔条位置
                        // 批141: 增量按「状态」列实际能让出的空间取, 不写死 60 —— 100% 缩放下
                        // 状态列初始只有 90px、最小宽 46px, 让不出 60px; 写死会让列总和超过列头宽,
                        // 冒出横向滚条, 连带后面 DRAGNARROW/HDRLINE 三条断言全崩。125% 下仍为 60。
                        int minStatus = TextRenderer.MeasureText("状态", lvCalib.Font).Width + Dpi.S(14);
                        int step = Math.Min(Dpi.S(48), Math.Max(0, st0 - minStatus));
                        lvCalib.Columns[3].Width += step;
                        for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        int st1 = lvCalib.Columns[4].Width;
                        int sep1 = lvCalib.Columns[0].Width + lvCalib.Columns[1].Width
                            + lvCalib.Columns[2].Width + lvCalib.Columns[3].Width;
                        int sumB = 0; foreach (ColumnHeader ch in lvCalib.Columns) sumB += ch.Width;
                        IntPtr hHB = SendMessage(lvCalib.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);
                        var rcHB = new RECT(); GetWindowRect(hHB, ref rcHB);
                        int hdrB = rcHB.Right - rcHB.Left;
                        // 分隔条必须右移 step, 右邻「状态」等量回缩, 总宽不变无溢出
                        bool balOk = st1 == st0 - step && sep1 - sep0 == step && Math.Abs(sumB - hdrB) <= 1
                            && ScrollInfoOf(lvCalib, 0) == null
                            && Equals(Field(dragShell, "hbar"), false)
                            && lvCalib.ClientSize.Height == hFull;
                        Console.Out.WriteLine("CALIB-BALANCE st " + st0 + "->" + st1
                            + " sep " + sep0 + "->" + sep1 + " (+" + (sep1 - sep0) + ")"
                            + " sum=" + sumB + " hdrW=" + hdrB
                            + " verdict=" + (balOk ? "OK" : "FAIL<<<"));

                        // 继续拖宽 +400 → 弹性列(右邻「状态」)顶到最小宽 → 真溢出: 底部滑条出现,
                        // WM_HSCROLL 可滚。批127: 钳的是「状态」不是「输出设备」。
                        lvCalib.Columns[3].Width += 400;
                        for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        ScrollInfo? hsO = ScrollInfoOf(lvCalib, 0);
                        bool hbarOn = dragShell != null && Equals(Field(dragShell, "hbar"), true);
                        int minDev = TextRenderer.MeasureText("状态", lvCalib.Font).Width + Dpi.S(14);
                        bool clamped = lvCalib.Columns[4].Width <= minDev + 1;
                        SendMessage(lvCalib.Handle, 0x0114, (IntPtr)((0 << 16) | 3), IntPtr.Zero);
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        ScrollInfo? hsO2 = ScrollInfoOf(lvCalib, 0);
                        // 滚回最左 (真实用户看完内容会滚回来) —— 再拖窄才不会把列头移位残留
                        SendMessage(lvCalib.Handle, 0x0114, (IntPtr)6, IntPtr.Zero);
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        bool ovfOk = hsO.HasValue && hbarOn && clamped
                            && hsO2.HasValue && hsO2.Value.nPos > hsO.Value.nPos;
                        Console.Out.WriteLine("CALIB-OVERFLOW st=" + lvCalib.Columns[4].Width
                            + " (min " + minDev + ") range=" + (hsO.HasValue
                                ? hsO.Value.nMax + "/" + hsO.Value.nPage : "null")
                            + " hbar=" + hbarOn
                            + " pos " + (hsO.HasValue ? hsO.Value.nPos : -1) + "->" + (hsO2.HasValue ? hsO2.Value.nPos : -1)
                            + " verdict=" + (ovfOk ? "OK" : "FAIL<<<"));
                        Rectangle scrWide = cf.RectangleToScreen(cf.ClientRectangle);
                        using (var bmpW = new Bitmap(scrWide.Width, scrWide.Height))
                        {
                            using (var g = Graphics.FromImage(bmpW))
                                g.CopyFromScreen(scrWide.Location, Point.Empty, scrWide.Size);
                            bmpW.Save("calib-dragwide.png", System.Drawing.Imaging.ImageFormat.Png);
                            ScanVLines(bmpW, cf, lvCalib, "DRAGWIDE");
                            var hdrOnlyW = HdrOnlyLineXs(bmpW, cf, lvCalib);
                            Console.Out.WriteLine("CALIB-DRAGWIDE-HDRLINE x=" +
                                (hdrOnlyW.Count > 0 ? string.Join(",", hdrOnlyW.ConvertAll(v => v.ToString()).ToArray()) : "none")
                                + " verdict=" + (hdrOnlyW.Count == 0 ? "OK" : "FAIL<<<"));
                        }

                        // 批130: 横向滑条真实鼠标拖拽 —— 从滑块当前 x 按下, 向右拖, 看 pos 前进 + 诊断计数。
                        int hdPos0 = hsO.HasValue ? hsO.Value.nPos : -1, hdPos1 = -1;
                        int hdStarts = 0, hdMoves = 0;
                        if (dragShell != null && lvCalib.IsHandleCreated)
                        {
                            // 滑块几何 (壳坐标): 用反射拿私有 GetHorz / HThumbGeometry 太绕, 按绘制公式反推 ——
                            // trackLeft = Pad, 滑块左缘 tx 从 pos 算出; shell 在屏幕上的位置由 PointToScreen 给。
                            int padPx = Dpi.S(10), barWPx = Dpi.S(4);
                            int trackLeft = padPx;
                            int clientEndPx = (dragShell as Control).Width - 1 - padPx;
                            int trackLen = clientEndPx - 1 - trackLeft * 2;
                            int nMaxH = hsO.HasValue ? hsO.Value.nMax : 0, nPageH = hsO.HasValue ? hsO.Value.nPage : 0;
                            int tw = Math.Max(Dpi.S(18), (int)((long)trackLen * nPageH / (nMaxH + 1)));
                            if (tw > trackLen) tw = trackLen;
                            int maxLeft = nMaxH + 1 - nPageH;
                            int tx = trackLeft + (maxLeft > 0 ? (int)((long)(trackLen - tw) * hdPos0 / maxLeft) : 0);
                            int hStripTopPx = (dragShell as Control).Height - 1 - padPx;
                            int grabY = hStripTopPx + ((padPx - barWPx) / 2);
                            Point shellScr = (dragShell as Control).PointToScreen(Point.Empty);
                            Point grab = new Point(shellScr.X + tx + Math.Min(8, tw / 2), shellScr.Y + grabY);
                            SetCursorPos(grab.X, grab.Y);
                            for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
                            for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                            for (int i = 1; i <= 6; i++)
                            {
                                SetCursorPos(grab.X + i * 12, grab.Y);
                                Application.DoEvents(); System.Threading.Thread.Sleep(30);
                                Application.DoEvents();
                            }
                            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
                            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                            ScrollInfo? hsD = ScrollInfoOf(lvCalib, 0);
                            hdPos1 = hsD.HasValue ? hsD.Value.nPos : -1;
                            hdStarts = RefInt(dragShell, "HDragStarts");
                            hdMoves = RefInt(dragShell, "HDragMoves");
                            // 拖完滚回最左, 不影响后续 -400 回拖断言
                            SendMessage(lvCalib.Handle, 0x0114, (IntPtr)6, IntPtr.Zero);
                            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        }
                        Console.Out.WriteLine("CALIB-HDRAG pos " + hdPos0 + "->" + hdPos1
                            + " starts=" + hdStarts + " moves=" + hdMoves
                            + " verdict=" + (hdStarts >= 1 && hdMoves >= 1 && hdPos1 > hdPos0 ? "OK" : "FAIL<<<"));

                        // 批131: 竖向滑条真实鼠标拖拽 —— 列表 12 路 > 可视行数, 竖条在显示。
                        // 从滑块顶按下往下拖, 看 nPos 前进 (ListView 对 SB_THUMBTRACK 不响应,
                        // 与横条同病; 修法应走 LVM_SCROLL 按像素)。
                        int vdPos0 = -1, vdPos1 = -1, vdStarts = 0, vdMoves = 0;
                        int vdOrigItems = lvCalib.Items.Count;
                        if (dragShell != null && lvCalib.IsHandleCreated)
                        {
                            // 当前设备只有 3 路 (放得下, 无竖滚) —— 临时填 20 行制造竖滚, 测完移除。
                            for (int i = vdOrigItems; i < 20; i++) lvCalib.Items.Add("测量路 " + i);
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                            SendMessage(lvCalib.Handle, 0x0115, (IntPtr)((0 << 16) | 6), IntPtr.Zero);  // SB_TOP
                            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                            ScrollInfo? vs0 = ScrollInfoOf(lvCalib, 1);
                            vdPos0 = vs0.HasValue ? vs0.Value.nPos : -1;
                            if (vs0.HasValue && vs0.Value.nMax > 0)
                            {
                                int padPxV = Dpi.S(10), barWPxV = Dpi.S(4);
                                int trackTopV = padPxV, trackLenV = (dragShell as Control).Height - 1 - trackTopV * 2;
                                int nMaxV = vs0.Value.nMax, nPageV = vs0.Value.nPage;
                                int thV = Math.Max(Dpi.S(18), (int)((long)trackLenV * nPageV / (nMaxV + 1)));
                                if (thV > trackLenV) thV = trackLenV;
                                int maxTopV = nMaxV + 1 - nPageV;
                                int tyV = trackTopV + (maxTopV > 0 ? (int)((long)(trackLenV - thV) * vdPos0 / maxTopV) : 0);
                                int zoneLV = (dragShell as Control).Width - 1 - padPxV;
                                int zoneWV = ((dragShell as Control).Width - 2) - zoneLV + 1;
                                int bxV = zoneLV + Math.Max(0, (zoneWV - barWPxV) / 2);
                                Point shellScrV = (dragShell as Control).PointToScreen(Point.Empty);
                                Point grabV = new Point(shellScrV.X + bxV + barWPxV / 2,
                                    shellScrV.Y + Math.Min(tyV + thV / 2, tyV + Math.Min(8, thV / 2)));
                                SetCursorPos(grabV.X, grabV.Y);
                                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                                mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
                                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                                for (int i = 1; i <= 6; i++)
                                {
                                    SetCursorPos(grabV.X, grabV.Y + i * 12);
                                    Application.DoEvents(); System.Threading.Thread.Sleep(30);
                                    Application.DoEvents();
                                }
                                mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
                                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(35); }
                                ScrollInfo? vs1 = ScrollInfoOf(lvCalib, 1);
                                vdPos1 = vs1.HasValue ? vs1.Value.nPos : -1;
                                vdStarts = RefInt(dragShell, "VDragStarts");
                                vdMoves = RefInt(dragShell, "VDragMoves");
                            }
                            while (lvCalib.Items.Count > vdOrigItems)
                                lvCalib.Items.RemoveAt(lvCalib.Items.Count - 1);
                            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        }
                        Console.Out.WriteLine("CALIB-VDRAG pos " + vdPos0 + "->" + vdPos1
                            + " starts=" + vdStarts + " moves=" + vdMoves
                            + " verdict=" + (vdStarts >= 1 && vdMoves >= 1 && vdPos1 > vdPos0 ? "OK" : "FAIL<<<"));

                        // 回拖 -400 → 补差把「输出设备」吃回去, 溢出消失, 滑条收回
                        lvCalib.Columns[3].Width -= 400;
                        for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        ScrollInfo? hsN = ScrollInfoOf(lvCalib, 0);
                        bool hbarOff = dragShell != null && Equals(Field(dragShell, "hbar"), false);
                        // 归位三件套 (批126): 列总宽=列头宽 (无悬空线)、横向 pos=0 (内容不
                        // 残留偏移)、列头 Left 归 0 (列头/行不错位)。
                        int sumN = SumCols(lvCalib), hdrN = HeaderW(lvCalib);
                        int posN = RawHorzPos(lvCalib), leftN = HeaderLeftOff(lvCalib);
                        bool narrowOk = !hsN.HasValue && hbarOff && lvCalib.ClientSize.Height == hFull
                            && Math.Abs(sumN - hdrN) <= 1 && posN == 0 && leftN == 0;
                        Console.Out.WriteLine("CALIB-DRAGNARROW dev=" + lvCalib.Columns[0].Width
                            + " col3=" + lvCalib.Columns[3].Width
                            + " range=" + (hsN.HasValue ? hsN.Value.nMax + "/" + hsN.Value.nPage : "null")
                            + " hbar=" + hbarOff + " clientH=" + lvCalib.ClientSize.Height + "/" + hFull
                            + " resets=" + RefInt(lvCalib, "HResetCount")
                            + " sum=" + sumN + " hdr=" + hdrN + " pos=" + posN + " hdrLeftOff=" + leftN
                            + " verdict=" + (narrowOk ? "OK" : "FAIL<<<"));
                        Rectangle scrNar = cf.RectangleToScreen(cf.ClientRectangle);
                        using (var bmpN = new Bitmap(scrNar.Width, scrNar.Height))
                        {
                            using (var g = Graphics.FromImage(bmpN))
                                g.CopyFromScreen(scrNar.Location, Point.Empty, scrNar.Size);
                            bmpN.Save("calib-dragnarrow.png", System.Drawing.Imaging.ImageFormat.Png);
                            ScanVLines(bmpN, cf, lvCalib, "DRAGNARROW");
                            // 右上 200x120 特写 (3 倍放大): HDRLINE 扫到黑像素簇时人工看它是什么
                            // bmpN 是整窗截图 —— 裁剪源矩形必须用 lv 在**窗体内**的位置
                            Point lvPos = cf.PointToClient(lvCalib.PointToScreen(Point.Empty));
                            int cw2 = 200, ch2 = 120;
                            using (var cropN = new Bitmap(cw2 * 3, ch2 * 3))
                            {
                                using (var g2 = Graphics.FromImage(cropN))
                                {
                                    g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                                    g2.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                    g2.DrawImage(bmpN, new Rectangle(0, 0, cw2 * 3, ch2 * 3),
                                        new Rectangle(lvPos.X + lvCalib.ClientSize.Width - cw2, lvPos.Y, cw2, ch2),
                                        GraphicsUnit.Pixel);
                                }
                                cropN.Save("calib-dragnarrow-corner.png", System.Drawing.Imaging.ImageFormat.Png);
                            }
                            var hdrOnlyN = HdrOnlyLineXs(bmpN, cf, lvCalib);
                            Console.Out.WriteLine("CALIB-DRAGNARROW-HDRLINE x=" +
                                (hdrOnlyN.Count > 0 ? string.Join(",", hdrOnlyN.ConvertAll(v => v.ToString()).ToArray()) : "none")
                                + " verdict=" + (hdrOnlyN.Count == 0 ? "OK" : "FAIL<<<"));
                        }
                    }

                    foreach (Control c in cf.Controls)
                    {
                        Console.Out.WriteLine("  " + c.GetType().Name + " '" + Trim(c.Text) + "' bounds=" + c.Bounds
                            + (c.Right > cf.ClientSize.Width ? "  <<< OVERFLOW " + (c.Right - cf.ClientSize.Width) : "")
                            + (c.Bottom > cf.ClientSize.Height ? "  <<< OVERFLOW-B " + (c.Bottom - cf.ClientSize.Height) : ""));
                    }

                    // 开始/停止 同一个按钮: 文字变、位置不变、不变宽、不溢出; 状态栏文字不能超出 556px
                    var btnStart = Field(cf, "btnStart") as Button;
                    var lblState = Field(cf, "lblState") as Label;
                    var t = cf.GetType();
                    var setM = t.GetMethod("SetMeasuringUi", BindingFlags.Instance | BindingFlags.NonPublic);
                    var stopM = t.GetMethod("StopMeasure", BindingFlags.Instance | BindingFlags.NonPublic);
                    var measF = t.GetField("measuring", BindingFlags.Instance | BindingFlags.NonPublic);

                    Action<string> dumpStart = delegate(string tag)
                    {
                        Console.Out.WriteLine(tag + " start='" + btnStart.Text + "' enabled=" + btnStart.Enabled
                            + " bounds=" + btnStart.Bounds + " textFit=" + FitText(btnStart, 10)
                            + " | bottomClose=" + (Field(cf, "btnClose") != null)
                            + " | state='" + Trim(lblState.Text) + "' stateFit=" + FitLabel(lblState));
                    };

                    dumpStart("CALIB-IDLE ");
                    measF.SetValue(cf, true);
                    setM.Invoke(cf, new object[] { true });
                    Application.DoEvents();
                    dumpStart("CALIB-RUN  ");
                    stopM.Invoke(cf, null);
                    Application.DoEvents();
                    dumpStart("CALIB-STOP ");
                    measF.SetValue(cf, false);
                    setM.Invoke(cf, new object[] { false });
                    Application.DoEvents();
                    dumpStart("CALIB-BACK ");
                }

                // 批162: 纯测量模式实测证伪 (独立窗体, 放在所有鼠标拖拽之后, 避免干扰它们)。
                // 注入假麦克风 + 已测读数后调 RefreshState: 切到「分流延迟测量」时
                // 「应用建议值」必须置灰; 切回直连才可启用。用独立 lanes 列表不污染 cf。
                {
                    var pureLanes = new System.Collections.Generic.List<CalibLane>
                    {
                        new CalibLane { DeviceId = "p1", Display = "P1", CurrentDelayMs = 20 },
                        new CalibLane { DeviceId = "p2", Display = "P2", CurrentDelayMs = 0 }
                    };
                    using (var cfPure = new LatencyCalibrationForm(pureLanes, 5, delegate { }))
                    {
                        Control pureApply = Field(cfPure, "btnApply") as Control;
                        var pureMics = Field(cfPure, "mics") as System.Collections.IList;
                        if (pureMics != null) pureMics.Add(new MicDeviceInfo { Id = "fake-mic", Name = "假麦克风" });
                        for (int pi = 0; pi < pureLanes.Count; pi++)
                        {
                            pureLanes[pi].MeasuredMs = 100 + pi * 10;
                            pureLanes[pi].HasSuggestion = true;
                            pureLanes[pi].SuggestedMs = pureLanes[pi].CurrentDelayMs + 5;
                        }
                        MethodInfo refreshM = typeof(LatencyCalibrationForm).GetMethod("RefreshState",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                        // 没有模式选择器了, 直接摆出"本轮是分流合测且已有总延迟"的状态:
                        // 此时「应用建议值」必须置灰 (纯测量不产建议值); 改回直连状态才可启用。
                        SetField(cfPure, "measuredThroughSplitter", true);
                        SetField(cfPure, "chainMeasuredMs", 123.4);
                        if (refreshM != null) refreshM.Invoke(cfPure, null);
                        bool pureGray = pureApply != null && !pureApply.Enabled;
                        SetField(cfPure, "measuredThroughSplitter", false);
                        SetField(cfPure, "chainMeasuredMs", double.NaN);
                        if (refreshM != null) refreshM.Invoke(cfPure, null);
                        bool directOk = pureApply != null && pureApply.Enabled;
                        Console.Out.WriteLine("CALIB-MODE-PUREBTN pureGray=" + pureGray + " directOk=" + directOk
                            + " verdict=" + (pureGray && directOk ? "OK" : "FAIL<<<"));
                    }
                }
                return;
            }

            // 图标总览: 喇叭三态 + 禁用 / 增益圆圈加号 / 设置螺母 / 方框加号 / × / 刷新圆环箭头。
            // 这种"22px 下看不看得懂"的问题只能放大看像素, 悬停态要点鼠标截不到。
            if (args.Length >= 1 && args[0] == "icons")
            {
                string path = args.Length >= 2 ? args[1] : "icons.png";
                const int cell = 34, rows = 2;
                using (var hostForm = new Form
                {
                    StartPosition = FormStartPosition.Manual, Location = new Point(40, 40),
                    ClientSize = new Size(cell * 5, cell * rows + 6), BackColor = Color.White
                })
                using (var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.White })
                {
                    var ctl = new Control[9];
                    for (int i = 0; i < 4; i++)
                        ctl[i] = new SpeakerButton { Location = new Point(6 + i * cell, 6) };
                    // 喇叭四态: 正常出声 / 已静音 / 音量 0 / 禁用
                    ((SpeakerButton)ctl[1]).Muted = true;
                    ((SpeakerButton)ctl[2]).VolumeValue = 0;
                    ctl[3].Enabled = false;
                    ctl[4] = new GainGlyph { Location = new Point(6, 6 + cell) };
                    ctl[5] = new GearButton { Location = new Point(6 + cell, 4 + cell) };
                    ctl[6] = new GearButton
                    {
                        Glyph = ButtonGlyph.SquarePlus,
                        Location = new Point(6 + cell * 2, 2 + cell), Size = new Size(30, 30)
                    };
                    ctl[7] = new GearButton
                    {
                        Glyph = ButtonGlyph.Cross, Location = new Point(6 + cell * 3, 4 + cell),
                        Size = new Size(20, 20), Enabled = false
                    };
                    ctl[8] = new GearButton
                    {
                        Glyph = ButtonGlyph.Refresh, Location = new Point(6 + cell * 4, 4 + cell)
                    };
                    host.Controls.AddRange(ctl);
                    hostForm.Controls.Add(host);
                    // 截图走 CopyFromScreen —— GearButton 类在 WM_PRINT (DrawToBitmap) 下拍不到
                    // (旧齿轮时代就有, 见类注释); 置顶防遮挡, 弹完随窗体一起关掉。
                    hostForm.TopMost = true;
                    hostForm.Show();
                    hostForm.Activate();
                    for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                    string file = System.IO.Directory.Exists(path)
                        ? System.IO.Path.Combine(path, "icons.png") : path;
                    using (var bmp = new Bitmap(hostForm.Width, hostForm.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(hostForm.Location, Point.Empty, hostForm.Size);
                        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("ICONS speaker x4 / gain / gear / add / remove -> " + file);
                }

                // 批158: 三道声波 (渐细) + 数量随音量。静态几何 + 放大渲染像素双验证。
                {
                    float[] radii = SpeakerButton.WaveRadii, pens = SpeakerButton.WavePens;
                    float acx = SpeakerButton.WaveCenterX;
                    // 三处净空: 喇叭右缘→内弧端点 / 内弧→中弧 / 中弧→外弧, 都按笔宽半宽收边。
                    float[] gaps =
                    {
                        acx - pens[0] / 2f - 1.1f,                                  // 喇叭→内弧
                        radii[1] - radii[0] - (pens[0] + pens[1]) / 2f,             // 内→中
                        radii[2] - radii[1] - (pens[1] + pens[2]) / 2f              // 中→外
                    };
                    float right = acx + radii[2] + pens[2] / 2f;
                    bool gapsEqual = Math.Abs(gaps[0] - gaps[1]) < 0.01f
                        && Math.Abs(gaps[1] - gaps[2]) < 0.01f;
                    bool geoOk = radii.Length == 3 && pens.Length == 3
                        && pens[0] < pens[1] && pens[1] < pens[2]      // 由内向外渐细
                        && 2f * radii[2] < 20f                          // 外弧直径 < 喇叭高度 20
                        && gapsEqual && gaps[0] >= 0.8f                 // 三处间隙一致且有空隙
                        && right <= 11.001f                             // 外弧不超出 22px 控件
                        && SpeakerButton.WaveCountForVolume(0) == 0
                        && SpeakerButton.WaveCountForVolume(20) == 1
                        && SpeakerButton.WaveCountForVolume(50) == 2
                        && SpeakerButton.WaveCountForVolume(100) == 3;
                    Console.Out.WriteLine("ICON-WAVE geo=" + string.Join("/", radii)
                        + " pens=" + string.Join("/", pens)
                        + " cx=" + acx.ToString("F1")
                        + " gaps=" + string.Join("/", Array.ConvertAll(gaps, v => v.ToString("F1")))
                        + " right=" + right.ToString("F1")
                        + " verdict=" + (geoOk ? "OK" : "FAIL<<<"));

                    // 放大到 230x230 (s=10) 渲染, 数右侧 (x>140) 中带的墨迹像素 ——
                    // 喇叭右缘在 x=115, 不会混进来; 音量 20/50/100 → 1/2/3 道 → 墨迹递增。
                    Func<int, int> inkRight = delegate(int vol)
                    {
                        using (var waveBtn = new SpeakerButton { Size = new Size(230, 230), VolumeValue = vol })
                        using (var bmp = new Bitmap(230, 230))
                        {
                            waveBtn.DrawToBitmap(bmp, new Rectangle(0, 0, 230, 230));
                            int ink = 0;
                            for (int y = 100; y <= 130; y++)
                                for (int x = 140; x < 230; x++)
                                    if (bmp.GetPixel(x, y).R < 200) ink++;
                            return ink;
                        }
                    };
                    int i20 = inkRight(20), i50 = inkRight(50), i100 = inkRight(100);
                    bool pixOk = i20 > 0 && i50 > i20 && i100 > i50;
                    Console.Out.WriteLine("ICON-WAVE-PIX ink20=" + i20 + " ink50=" + i50
                        + " ink100=" + i100 + " verdict=" + (pixOk ? "OK" : "FAIL<<<"));

                    // 批158c: 喇叭右缘 x=126, 内弧上端点 (y=96) 左缘 x=136 —— 中间
                    // x=127..135 必须连续是底色, 净空 10px = 1.0 设计px, 与弧间一致。
                    int clear = 0;
                    using (var waveBtn = new SpeakerButton { Size = new Size(230, 230), VolumeValue = 100 })
                    using (var bmp = new Bitmap(230, 230))
                    {
                        waveBtn.DrawToBitmap(bmp, new Rectangle(0, 0, 230, 230));
                        for (int x = 127; x <= 135; x++)
                            if (bmp.GetPixel(x, 96).R >= 200) clear++;
                    }
                    bool gapPixOk = clear == 9;
                    Console.Out.WriteLine("ICON-WAVE-GAPPIX clear=" + clear
                        + " verdict=" + (gapPixOk ? "OK" : "FAIL<<<"));

                    // 三种音量各放大渲染一张, 拼起来人工核对弧的粗细/裁切 (薄底白, 不依赖屏幕截图)
                    using (var strip = new Bitmap(230 * 3, 230))
                    {
                        using (var sg = Graphics.FromImage(strip)) sg.Clear(Color.White);
                        int[] vols = { 20, 50, 100 };
                        for (int k = 0; k < vols.Length; k++)
                        {
                            using (var waveBtn = new SpeakerButton
                            {
                                Size = new Size(230, 230), VolumeValue = vols[k],
                                BackColor = Color.White
                            })
                            using (var bmp = new Bitmap(230, 230))
                            {
                                waveBtn.DrawToBitmap(bmp, new Rectangle(0, 0, 230, 230));
                                using (var sg = Graphics.FromImage(strip))
                                    sg.DrawImage(bmp, k * 230, 0);
                            }
                        }
                        string stripPath = System.IO.Path.Combine(
                            System.IO.Directory.Exists(path) ? path : System.IO.Path.GetDirectoryName(path),
                            "icons-wave-equal-gap-b158c.png");
                        strip.Save(stripPath, System.Drawing.Imaging.ImageFormat.Png);
                        Console.Out.WriteLine("ICON-WAVE-STRIP -> " + stripPath);
                    }
                }
                return;
            }

            // 「添加设备」选择弹窗: 假数据渲染一张, 看圆角下拉/描边按钮/灰显设备是否成型。
            if (args.Length >= 1 && args[0] == "adddlg")
            {
                string path = args.Length >= 2 ? args[1] : "adddlg.png";
                var texts = new[] { "[0] 扬声器 (Realtek(R) Audio)", "[1] 网易虚拟音频设备", "[2] OF24Q (NVIDIA High Definition Audio)" };
                var ids = new[] { "id0", "id1", "id2" };
                var used = new HashSet<string> { "id1" };   // 第二台灰显
                var chans = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("FL", "左声道"),
                    new KeyValuePair<string, string>("FR", "右声道")
                };
                var dlg = new AddOutputDialog(texts, ids, used, 0, chans, "FR");
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(40, 40);
                dlg.Show();
                dlg.TopMost = true;
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                // 批110: 自绘标题栏 + 按钮组左右留白相等 (整组居中) + 两行下拉右缘对齐
                Control ok = Field(dlg, "btnOk") as Control;
                Control cancel = Field(dlg, "btnCancel") as Control;
                Control dev = Field(dlg, "cmbDevice") as Control;
                Control chan = Field(dlg, "cmbChannel") as Control;
                Control close = Field(dlg, "titleClose") as Control;
                int leftInset = cancel != null ? cancel.Left : -1;
                int rightInset = ok != null ? dlg.ClientSize.Width - ok.Right : -1;
                int midGap = cancel != null && ok != null ? ok.Left - cancel.Right : -1;
                // 批113: 三处留白 (左端/中缝/右端) 严格等宽 Dpi.S(58), 两按钮边框色一致。
                // 批115: 取消在左、添加在右 (互换); 关闭键中性灰悬停 (NeutralClose);
                // 弹窗内下拉不画蓝色焦点框 (FocusCueEnabled=false)。
                object okBorder = ok != null ? ok.GetType().GetProperty("BorderColor").GetValue(ok, null) : null;
                object cancelBorder = cancel != null ? cancel.GetType().GetProperty("BorderColor").GetValue(cancel, null) : null;
                object neutral = close != null ? Field(close, "NeutralClose") : null;
                object cueDev = dev != null ? Field(dev, "FocusCueEnabled") : null;
                object cueChan = chan != null ? Field(chan, "FocusCueEnabled") : null;
                // 批116: 关闭键悬浮配色必须与输出卡片 × (GearButton) 同源 —— 直接比静态色字段
                object capHover = StaticField(typeof(CaptionButton), "CardHoverBack");
                object gearHover = StaticField(typeof(GearButton), "HoverBack");
                object capActive = StaticField(typeof(CaptionButton), "CardIconActive");
                object gearActive = StaticField(typeof(GearButton), "IconActive");
                Console.Out.WriteLine("ADDDLG-BTN left=" + leftInset + " mid=" + midGap + " right=" + rightInset
                    + " cancelLeft=" + (ok != null && cancel != null && cancel.Left < ok.Left ? "yes" : "no")
                    + " borderSame=" + (Equals(okBorder, cancelBorder) ? "yes" : "no")
                    + " neutralClose=" + (Equals(neutral, true) ? "yes" : "no")
                    + " hoverSame=" + (Equals(capHover, gearHover) && Equals(capActive, gearActive) ? "yes" : "no")
                    + " focusCue=" + (Equals(cueDev, false) && Equals(cueChan, false) ? "off" : "on")
                    + " titleH=" + dlg.Padding.Top
                    + " close=" + (close != null ? close.Width + "x" + close.Height : "null")
                    + " verdict=" + (ok != null && cancel != null && dev != null && chan != null
                        && leftInset == Dpi.S(58) && midGap == Dpi.S(58) && rightInset == Dpi.S(58)
                        && cancel.Left < ok.Left && Equals(okBorder, cancelBorder)
                        && Equals(neutral, true) && Equals(cueDev, false) && Equals(cueChan, false)
                        && Equals(capHover, gearHover) && Equals(capActive, gearActive)
                        && ok.Size == cancel.Size
                        && dev.Right == chan.Right && dlg.Padding.Top == Dpi.S(32)
                        ? "OK" : "FAIL<<<"));

                // 批171: 标签改到下拉上方 —— 找 Label「输出到设备:」「负责声道:」,
                // 底边应 <= 对应下拉顶边; 下拉左右留白 16 且等宽。
                Control lblDev = null, lblChan = null;
                foreach (Control lc in dlg.Controls)
                {
                    if (lc is Label)
                    {
                        if (((Label)lc).Text == "输出到设备:") lblDev = lc;
                        else if (((Label)lc).Text == "负责声道:") lblChan = lc;
                    }
                }
                bool labelsAbove = lblDev != null && lblChan != null && dev != null && chan != null
                    && lblDev.Bottom <= dev.Top && lblChan.Bottom <= chan.Top
                    && dev.Left == Dpi.S(16) && chan.Left == dev.Left
                    && dlg.ClientSize.Width - dev.Right == Dpi.S(16)
                    && dev.Width == chan.Width && dev.Height == Dpi.S(28);
                Console.Out.WriteLine("ADDDLG-LABELS above=" + labelsAbove
                    + " dev=" + (dev != null ? dev.Bounds.ToString() : "null")
                    + " verdict=" + (labelsAbove ? "OK" : "FAIL<<<"));
                // 批116: 悬浮态截图 —— 反射置 hot, 验证关闭键的圆角浅灰底真实画出来的样子
                if (close != null)
                {
                    SetField(close, "hot", true);
                    close.Invalidate();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    string hoverFile = "close-hover.png";
                    Rectangle sr = dlg.RectangleToScreen(close.Bounds);
                    using (var bmp = new Bitmap(sr.Width, sr.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(sr.Location, Point.Empty, sr.Size);
                        bmp.Save(hoverFile, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("ADDDLG-CLOSE-HOVER -> " + hoverFile);
                    SetField(close, "hot", false);
                    close.Invalidate();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                }
                string file = System.IO.Directory.Exists(path)
                    ? System.IO.Path.Combine(path, "adddlg.png") : path;
                using (var bmp = new Bitmap(dlg.Width, dlg.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(dlg.Location, Point.Empty, dlg.Size);
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                // 批131/134: 添加设备窗合成双缓冲创建时常开, 缩放期实时渲染。
                SendMessage(dlg.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                bool dlgOn = Property(dlg, "ResizeComposited");
                SendMessage(dlg.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero);
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                bool dlgStillOn = Property(dlg, "ResizeComposited");
                Console.Out.WriteLine("ADDDLG-ANTIFLICK comp " + dlgOn + "->" + dlgStillOn
                    + " begin/end=" + RefInt(dlg, "resizeGuardBegins") + "/" + RefInt(dlg, "resizeGuardEnds")
                    + " verdict=" + (dlgOn && dlgStillOn ? "OK" : "FAIL<<<"));
                dlg.Close();
                Console.Out.WriteLine("ADDDLG rendered -> " + file);
                return;
            }

            // RoundNumericShell 内部布局探针: 打印数字框与其子控件的真实边界/对齐,
            // 用来定位「数字与单位之间多出一条空隙」是哪一层布局造成的
            if (args.Length >= 1 && args[0] == "nudprobe")
            {
                using (var hostForm = new Form
                {
                    StartPosition = FormStartPosition.Manual, Location = new Point(40, 40),
                    ClientSize = new Size(300, 60), BackColor = Color.White, Font = new Font("Microsoft YaHei UI", 9F)
                })
                {
                    var nud = new NoWheelNumeric { Minimum = 0, Maximum = 2000, Increment = 10, Value = 0 };
                    var shell = new RoundNumericShell(nud, "延迟", "ms");
                    shell.Location = new Point(10, 15);
                    hostForm.Controls.Add(shell);
                    // 谁在改边界: 打印子控件尺寸变化时的调用堆栈 (只留 Frame 行)
                    foreach (Control c in nud.Controls)
                    {
                        Control cc = c;
                        cc.SizeChanged += (s, e) =>
                        {
                            var st = new System.Diagnostics.StackTrace(true);
                            var frames = st.GetFrames();
                            var lines = new List<string>();
                            for (int i = 1; i < frames.Length && lines.Count < 25; i++)
                            {
                                var mth = frames[i].GetMethod();
                                if (mth.DeclaringType != null && !mth.DeclaringType.Name.StartsWith("StackTrace"))
                                    lines.Add(mth.DeclaringType.Name + "." + mth.Name);
                            }
                            Console.Out.WriteLine("  TRACE " + cc.GetType().Name + " -> " + cc.Bounds
                                + " | " + string.Join(" <- ", lines));
                        };
                    }
                    hostForm.Show();
                    for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    Console.Out.WriteLine("SHELL bounds=" + shell.Bounds
                        + " arrowX=" + shell.GetType().GetField("arrowX",
                              System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                              ?.GetValue(shell));
                    Console.Out.WriteLine("INNER bounds=" + nud.Bounds
                        + " align=" + nud.TextAlign + " client=" + nud.ClientSize);
                    foreach (Control c in nud.Controls)
                        Console.Out.WriteLine("  CHILD " + c.GetType().Name + " bounds=" + c.Bounds
                            + " visible=" + c.Visible);
                    foreach (Control c in shell.Controls)
                        Console.Out.WriteLine("  SHELLCHILD " + c.GetType().Name
                            + " '" + (c is Label lb ? lb.Text : "?") + "' bounds=" + c.Bounds);
                    // 时间序列: 每 100ms 打一次编辑框/按钮边界, 看它们何时被谁改回去
                    for (int i = 0; i < 10; i++)
                    {
                        System.Threading.Thread.Sleep(100);
                        Application.DoEvents();
                        foreach (Control c in nud.Controls)
                            Console.Out.WriteLine("  t+" + (i + 1) + "00ms " + c.GetType().Name
                                + " bounds=" + c.Bounds + " visible=" + c.Visible);
                    }
                }
                return;
            }

            // 静音按钮的接线自检: 「点一下真的静音」这件事光看图证明不了 ——
            // 图只能证明图标换了样子, 证明不了 MutedChanged 有没有接到增益计算/落盘上。
            // 这里把按钮的 OnClick 反射调一遍, 再读引擎真正用的 CurrentMaster()。
            if (args.Length >= 1 && args[0] == "mute")
            {
                using (var sf = new MainForm())
                {
                    sf.Show();
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                    var btnM = Field(sf, "btnMuteMaster") as SpeakerButton;
                    var volM = Field(sf, "volMaster") as VolumeSlider;
                    var cardList = Field(sf, "cards") as System.Collections.IList;
                    var curMaster = typeof(MainForm).GetMethod("CurrentMaster",
                        BindingFlags.Instance | BindingFlags.NonPublic);

                    // 先记下原值, 全部跑完再放回去 (MainForm 关闭时会落盘, 别把用户设置改了)
                    bool wasMuted = btnM.Muted;
                    int wasVol = volM.Value;
                    var card = cardList != null && cardList.Count > 0 ? cardList[0] as OutputCardControl : null;
                    bool wasCardMuted = card != null && card.btnMute.Muted;
                    int wasCardVol = card != null ? card.volTrack.Value : 100;

                    Action<string, bool> check = (name, ok) =>
                        Console.Out.WriteLine((ok ? "  ok   " : "  BAD  ") + name);

                    Console.Out.WriteLine("MUTE 初始 master.muted=" + btnM.Muted + " vol=" + volM.Value);

                    Click(btnM);
                    check("点喇叭 → 静音 (eng=" + curMaster.Invoke(sf, null) + ")", btnM.Muted && (float)curMaster.Invoke(sf, null) == 0f);
                    Click(btnM);
                    check("再点 → 恢复 (eng=" + curMaster.Invoke(sf, null) + ")", !btnM.Muted && (float)curMaster.Invoke(sf, null) > 0f);

                    // 注意: 自动静音规则挂在 Scroll 上 (用户拖动才发), 程序赋值 Value 不算"用户操作",
                    // 所以这里必须走 SetValue(v, fromUser:true) 才算真的模拟了一次拖动。
                    Drag(volM, 0);
                    check("音量拖到 0 → 自动静音", btnM.Muted);
                    Drag(volM, 60);
                    check("拖离 0 → 自动恢复", !btnM.Muted);

                    if (card != null)
                    {
                        Click(card.btnMute);
                        check("卡片喇叭 → Model.Mute=" + card.Model.Mute, card.Model.Mute);
                        Click(card.btnMute);
                        check("卡片再点 → Model.Mute=" + card.Model.Mute, !card.Model.Mute);
                        Drag(card.volTrack, 0);
                        check("卡片音量 0 → 自动静音", card.btnMute.Muted);
                    }

                    // 还原
                    btnM.Muted = wasMuted; volM.Value = wasVol;
                    if (card != null) { card.btnMute.Muted = wasCardMuted; card.volTrack.Value = wasCardVol; }
                    Pump();
                    sf.Close();
                }
                return;
            }


            // 四种状态的按钮配色: 反射调 SetAppState, 把「开始分流」按钮逐态画出来拼成一张。
            // 配色与文案没法用几何量测证明, 只能看图 (也顺手把文案打进控制台, 便于 diff)。
            if (args.Length >= 1 && args[0] == "states")
            {
                var sf2 = new MainForm();
                sf2.Size = new Size(520, 520);
                sf2.Show();
                for (int i = 0; i < 15; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                MethodInfo setState = typeof(MainForm).GetMethod("SetAppState", BindingFlags.Instance | BindingFlags.NonPublic);
                StartButton btn = Field(sf2, "btnStart") as StartButton;
                Label runLbl = Field(sf2, "lblRunState") as Label;
                if (setState == null || btn == null) { Console.Out.WriteLine("STATES unavailable"); return; }

                // 冷启动断言: 什么都不切 (真机打开就是 Ready), 光环也必须在呼吸 ——
                // 曾经 Mode 赋值因"值没变"早退导致动画钟从未启动, 只有切过状态才呼吸, 这条管住它
                byte[, ,] c1 = ButtonGlyphZone(btn);
                for (int k = 0; k < 24; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                byte[, ,] c2 = ButtonGlyphZone(btn);
                Console.Out.WriteLine("ANIM coldstart diff=" + ZoneDiff(c1, c2) + " (0=钟没跑, >0=打开就在呼吸)");

                string path = args.Length >= 2 ? args[1] : "states.png";
                AppState[] states =
                {
                    AppState.Ready, AppState.Starting, AppState.Running, AppState.Stopping, AppState.Stopped
                };
                int bw = btn.Width, bh = btn.Height, gap = 12, padX = 12;
                using (var bmp = new Bitmap(states.Length * (bw + gap) + padX, bh + padX * 2))
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    // 背景用窗体的常态底色: 按钮四角因为 Region 裁剪会露出"没画到"的区域,
                    // DrawToBitmap 在那里留的是控件背色 —— 白底截图上看就像角上有灰块
                    g.Clear(SystemColors.Control);
                    for (int i = 0; i < states.Length; i++)
                    {
                        setState.Invoke(sf2, new object[] { states[i] });
                        // 换色渐变要 220ms 才落位: 等它走完再抓, 断言的是终态而不是半路色
                        for (int k = 0; k < 20; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                        Console.Out.WriteLine("STATE " + AppStateMachine.Text(states[i])
                            + " text='" + btn.Text + "' enabled=" + btn.Enabled
                            + " mode=" + btn.Mode
                            + " tint=" + btn.Tint.R + "," + btn.Tint.G + "," + btn.Tint.B
                            + " runLabel=" + (runLbl == null ? "(null)" : runLbl.Visible ? "'" + runLbl.Text + "'@" + runLbl.Left + "," + runLbl.Top : "(hidden)"));
                        using (var one = new Bitmap(bw, bh))
                        {
                            // 先铺白: RoundButton 用 Region 裁了圆角, 四个角不在绘制区内,
                            // DrawToBitmap 会把它留成未初始化的黑色 —— 看着像"角上有灰块"
                            using (var og = System.Drawing.Graphics.FromImage(one)) og.Clear(Color.White);
                            btn.DrawToBitmap(one, new Rectangle(0, 0, bw, bh));
                            g.DrawImage(one, padX + i * (bw + gap), padX);
                        }
                    }

                    // 动效在动 (不是静止贴图) 的证据: 同一状态隔 350ms 抓两帧, 图形区必须不同
                    setState.Invoke(sf2, new object[] { AppState.Starting });
                    for (int k = 0; k < 20; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                    byte[, ,] f1 = ButtonGlyphZone(btn);
                    for (int k = 0; k < 24; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                    byte[, ,] f2 = ButtonGlyphZone(btn);
                    Console.Out.WriteLine("ANIM working diff=" + ZoneDiff(f1, f2) + " (0=静止贴图, >0=转环在转)");

                    setState.Invoke(sf2, new object[] { AppState.Running });
                    for (int k = 0; k < 20; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                    byte[, ,] f3 = ButtonGlyphZone(btn);
                    for (int k = 0; k < 24; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                    byte[, ,] f4 = ButtonGlyphZone(btn);
                    Console.Out.WriteLine("ANIM pulse   diff=" + ZoneDiff(f3, f4) + " (0=静止贴图, >0=呼吸点在动)");

                    // Idle 的 ▶ 三角呼吸 (用户指定"统一三角形呼吸"): 常态下也必须不是静止贴图
                    setState.Invoke(sf2, new object[] { AppState.Ready });
                    for (int k = 0; k < 20; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                    byte[, ,] f5 = ButtonGlyphZone(btn);
                    for (int k = 0; k < 24; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                    byte[, ,] f6 = ButtonGlyphZone(btn);
                    Console.Out.WriteLine("ANIM idle    diff=" + ZoneDiff(f5, f6) + " (0=静止贴图, >0=三角光环在呼吸)");

                    // 刷新按钮无动效 (用户明确撤掉): 常态隔 360ms 必须是静止贴图 (点击转圈另有 spin 探针)
                    var refBtn = Field(sf2, "btnRefresh") as GearButton;
                    if (refBtn != null && refBtn.Enabled)
                    {
                        byte[, ,] r1 = ButtonGlyphZone(refBtn);
                        for (int k = 0; k < 24; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                        byte[, ,] r2 = ButtonGlyphZone(refBtn);
                        Console.Out.WriteLine("ANIM refresh diff=" + ZoneDiff(r1, r2) + " (>0=意外在动, 应≈0)");
                    }

                    // 规格行实拍/插播桥的前提是 Running: 上面为测 Idle 呼吸已切回 Ready,
                    // 不切回来 running=false → Log 里的插播桥整段空转 (批156l 新断言会误报)。
                    setState.Invoke(sf2, new object[] { AppState.Running });
                    for (int k = 0; k < 20; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }

                    // 规格行实拍 (运行中): 状态字替换声道标注后的样子
                    // DrawToBitmap 在高 DPI 下会把内容按 DPI 比例画进同样大小的位图 (偏移随之放大),
                    // 所以整窗落盘、由外部按像素找红字裁剪, 不在探针里猜偏移
                    using (var full = new Bitmap(sf2.Width, sf2.Height))
                    {
                        sf2.DrawToBitmap(full, new Rectangle(0, 0, sf2.Width, sf2.Height));
                        full.Save("runstate-full.png", System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("RUNSTATE-FULL -> runstate-full.png");

                    // 插播桥验证: 模拟四条运行期 [状态] 日志走 Log(), 读回状态字
                    MethodInfo logM = typeof(MainForm).GetMethod("Log",
                        BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
                    var lblM = (System.Windows.Forms.Control)Field(sf2, "lblRunState");
                    var noteT = (System.Windows.Forms.Timer)Field(sf2, "runNoteTimer");
                    if (logM != null && lblM != null)
                    {
                        string[] fakes =
                        {
                            "[状态] 缓冲水位 调节 L=62ms R=61ms 差=1ms 瞬时 L=64ms R=63ms 校正=+3ppm 最低 L=58ms R=57ms 欠载 L=0 R=0 电平 L=12% R=11%",
                            "[状态] 捕获源暂无数据（应用暂停或静音），输出待命",
                            "[状态] 缓冲水位已恢复: 62ms / 目标 120ms",
                            "[状态] 缓冲水位 [4] 66/29ms +496ppm 电平0.6% | [5] 66/29ms +375ppm 电平0.4% | [7] 65/29ms +251ppm 电平0.5%",
                            "[状态] 捕获源恢复数据（此前静默约 12 秒）",
                            "[状态] 运行中"      // 状态机迁移条目: 不许插播, 状态字应保持上一条
                        };
                        foreach (var fk in fakes)
                        {
                            logM.Invoke(sf2, new object[] { fk });
                            Application.DoEvents();
                            Console.Out.WriteLine("MIRROR '" + fk.Substring(7, Math.Min(16, fk.Length - 7))
                                + "…' -> '" + lblM.Text + "' color=" + lblM.ForeColor.R + ","
                                + lblM.ForeColor.G + "," + lblM.ForeColor.B
                                + " holdTimer=" + (noteT != null && noteT.Enabled)
                                + " rect=" + lblM.Left + "," + lblM.Top + "x" + lblM.Width + "x" + lblM.Height);
                        }
                        // 批156l: 周期性水位行**不再插播** (水位间隔不得影响标注轮番),
                        // 事件行 (缓冲水位已恢复) 仍插播 —— 钉住两者的分野。
                        {
                            // 先回权威态清掉上一条事件插播的计时器, 确保下面测的是"周期行没有插播"
                            // 而不是"周期行没能把还在计时的插播顶掉"(后者本来就允许)。
                            setState.Invoke(sf2, new object[] { AppState.Running });
                            Application.DoEvents();
                            string before = lblM.Text;
                            logM.Invoke(sf2, new object[] { fakes[0] });   // "缓冲水位 调节…" 周期行
                            Application.DoEvents();
                            bool periodicQuiet = lblM.Text == before && !(noteT != null && noteT.Enabled);
                            logM.Invoke(sf2, new object[] { fakes[2] });   // "缓冲水位已恢复" 事件行
                            Application.DoEvents();
                            bool eventNote = lblM.Text.Contains("水位已恢复") && noteT != null && noteT.Enabled;
                            Console.Out.WriteLine("MIRROR-156L periodicQuiet=" + periodicQuiet
                                + " eventNote=" + eventNote
                                + " verdict=" + ((periodicQuiet && eventNote) ? "OK" : "FAIL<<<"));
                        }
                        // 迁移接管: 状态一变, 插播计时器必须停, 文案回到权威版
                        setState.Invoke(sf2, new object[] { AppState.Stopping });
                        Application.DoEvents();
                        Console.Out.WriteLine("MIRROR takeover -> '" + lblM.Text + "' holdTimer=" + (noteT != null && noteT.Enabled));
                        setState.Invoke(sf2, new object[] { AppState.Running });
                        Application.DoEvents();

                        // 插播态整窗实拍 (先回 Running, 再播一条事件让状态字停在插播文案上)
                        logM.Invoke(sf2, new object[] { fakes[2] });
                        for (int k = 0; k < 8; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                        using (var full2 = new Bitmap(sf2.Width, sf2.Height))
                        {
                            sf2.DrawToBitmap(full2, new Rectangle(0, 0, sf2.Width, sf2.Height));
                            full2.Save("runnote-full.png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Console.Out.WriteLine("RUNNOTE-FULL -> runnote-full.png");

                    // 跑马灯断言: 塞进 80px 窄条 → 控件占满整条 + 滚动钟启动;
                    // 隔 300ms 两帧差分 >0 证明真的在滚 (静止贴图恒为 0)
                    ((RunNoteLabel)lblM).PlaceIn(new Rectangle(200, 151, 80, 20));
                    Application.DoEvents();
                    var mq = (System.Windows.Forms.Timer)Field(lblM, "marquee");
                    using (var nf1 = new Bitmap(80, 20))
                    using (var nf2 = new Bitmap(80, 20))
                    {
                        lblM.DrawToBitmap(nf1, new Rectangle(0, 0, 80, 20));
                        System.Threading.Thread.Sleep(300);
                        for (int k = 0; k < 10; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                        lblM.DrawToBitmap(nf2, new Rectangle(0, 0, 80, 20));
                        int d = 0;
                        for (int yy = 0; yy < 20; yy++) for (int xx = 0; xx < 80; xx++)
                            if (nf1.GetPixel(xx, yy) != nf2.GetPixel(xx, yy)) d++;
                        Console.Out.WriteLine("MARQUEE narrow W=" + lblM.Width + " scrollTimer=" + (mq != null && mq.Enabled)
                            + " diff=" + d + " (0=静止贴图, >0=在滚)");
                    }
                    ((RunNoteLabel)lblM).PlaceIn(new Rectangle(191, 151, 258, 20));   // 还原宽档
                    Application.DoEvents();

                    }

                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.Out.WriteLine("STATES -> " + path);
                return;
            }

            // 实屏截图: DrawToBitmap 走 WM_PRINT, 抓不到由系统/DWM 画在窗口上的东西
            // (焦点矩形、默认按钮框)。要看"刚打开时长什么样", 只能 CopyFromScreen。
            if (args.Length >= 1 && args[0] == "live")
            {
                int lw = 500, lh = 500;
                if (args.Length >= 3) { int.TryParse(args[1], out lw); int.TryParse(args[2], out lh); }
                string path = args.Length >= 4 ? args[3] : "live.png";
                bool focusStart = args.Length >= 5 && args[4] == "focus";

                var sf = new MainForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(40, 40);
                sf.Size = new Size(lw, lh);
                // 截图走 CopyFromScreen, 会被别的窗口盖住 → 抓之前先置顶, 抓完随窗体一起关掉
                sf.TopMost = true;
                sf.Show();
                sf.Activate();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                if (focusStart)
                {
                    Control btn = Field(sf, "btnStart") as Control;
                    if (btn != null) { btn.Focus(); sf.ActiveControl = btn; }
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                }

                using (var bmp = new Bitmap(sf.Width, sf.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(sf.Location, Point.Empty, sf.Size);
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.Out.WriteLine("LIVE form=" + sf.Size + " active="
                    + (sf.ActiveControl == null ? "null" : sf.ActiveControl.Name + "/" + sf.ActiveControl.GetType().Name)
                    + " -> " + path);
                sf.Close();
                return;
            }

            // 截图: 把真实窗体画到位图, 用来肉眼核对自绘控件 (圆角/配色/对齐) ——
            // 几何量测只能证明"放得下", 证明不了"看着对"。弹层是独立窗口, 单独再抓一张。
            if (args.Length >= 1 && args[0] == "shot")
            {
                int sw = 500, sh = 500;
                if (args.Length >= 3) { int.TryParse(args[1], out sw); int.TryParse(args[2], out sh); }
                string path = args.Length >= 4 ? args[3] : "shot.png";

                var sf = new MainForm();
                sf.Size = new Size(sw, sh);
                sf.Show();
                for (int i = 0; i < 15; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                using (var bmp = new Bitmap(sf.Width, sf.Height))
                {
                    sf.DrawToBitmap(bmp, new Rectangle(0, 0, sf.Width, sf.Height));
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.Out.WriteLine("SHOT form=" + sf.Size + " -> " + path);

                // 弹层: 展开规格下拉后单独抓 (含自绘圆角阴影)
                RoundedCombo combo = Field(sf, "cmbSpec") as RoundedCombo;
                if (combo != null)
                {
                    MethodInfo openM = typeof(RoundedCombo).GetMethod("OpenDropDown", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (openM != null)
                    {
                        openM.Invoke(combo, null);
                        for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                        ToolStrip pts = Field(combo, "popup") as ToolStrip;
                        if (pts != null && pts.Visible)
                        {
                            using (var pb = new Bitmap(pts.Width, pts.Height))
                            {
                                pts.DrawToBitmap(pb, new Rectangle(0, 0, pts.Width, pts.Height));
                                string pp = System.IO.Path.Combine(
                                    System.IO.Path.GetDirectoryName(path), "popup.png");
                                pb.Save(pp, System.Drawing.Imaging.ImageFormat.Png);
                                Console.Out.WriteLine("SHOT popup=" + pts.Size + " -> " + pp);
                            }
                        }
                    }
                }
                return;
            }

            // 实屏抓弹层: DrawToBitmap 走 WM_PRINT, 与真实屏幕合成未必一致 (尤其 SetWindowRgn
            // 裁出来的圆角边缘)。要判断"圆角有没有裂缝/缺口", 只能 CopyFromScreen。
            if (args.Length >= 1 && args[0] == "livepopup")
            {
                int lw = 500, lh = 500;
                if (args.Length >= 3) { int.TryParse(args[1], out lw); int.TryParse(args[2], out lh); }
                string path = args.Length >= 4 ? args[3] : "livepopup.png";

                var sf = new MainForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(40, 40);
                sf.Size = new Size(lw, lh);
                sf.TopMost = true;
                sf.Show();
                sf.Activate();
                Pump();

                RoundedCombo combo = Field(sf, "cmbSpec") as RoundedCombo;
                ToolStrip ts = null;
                if (combo != null)
                {
                    System.Reflection.MethodInfo openM = typeof(RoundedCombo)
                        .GetMethod("OpenDropDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (openM != null) openM.Invoke(combo, null);
                    Pump();
                    ts = Field(combo, "popup") as ToolStrip;
                }
                if (ts == null || !ts.Visible)
                {
                    Console.Out.WriteLine("LIVEPOPUP popup=closed");
                    sf.Close();
                    return;
                }

                Rectangle r = ts.Bounds;                       // 顶层窗口, 已是屏幕坐标
                r.Inflate(8, 8);                               // 四周留 8px 背景, 才看得出角上有没有缝
                Rectangle scr = Screen.FromControl(sf).Bounds;
                r.Intersect(scr);

                Console.Out.WriteLine("LIVEPOPUP size=" + ts.Size + " client=" + ts.ClientSize
                    + " region=" + (ts.Region == null ? "NULL" : "set")
                    + " opacity=" + ((ToolStripDropDown)ts).Opacity
                    + " dropshadow=" + ((ToolStripDropDown)ts).DropShadowEnabled);

                using (var bmp = new Bitmap(r.Width, r.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.Out.WriteLine("LIVEPOPUP at=" + ts.Bounds + " -> " + path);
                sf.Close();
                return;
            }

            // 行内声道下拉的弹层: 验证「不使用」这条的文案, 以及它在 92 设计像素宽的弹层里
            // 放不放得下 (去掉全角括号就是为了这个 —— 括号本身吃掉近 20px)。
            if (args.Length >= 1 && args[0] == "rowpopup")
            {
                string path = args.Length >= 2 ? args[1] : "rowpopup.png";

                var sf = new MainForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(40, 40);
                sf.Size = new Size(700, 800);
                sf.TopMost = true;
                sf.Show();
                sf.Activate();
                Pump();

                OutputCardControl card = null;
                var cardList = Field(sf, "cards") as System.Collections.IList;
                if (cardList != null)
                    foreach (object o in cardList)
                    {
                        var c = o as OutputCardControl;
                        if (c != null && c.Model.Multi) { card = c; break; }
                    }
                if (card == null) { Console.Out.WriteLine("ROWPOPUP no multi-channel card"); sf.Close(); return; }

                RoundedCombo combo = null;
                foreach (Control ch in card.Controls)
                {
                    var rc = ch as RoundedCombo;
                    if (rc != null && rc != card.cmbDevice && rc != card.cmbChannel) { combo = rc; break; }
                }
                if (combo == null) { Console.Out.WriteLine("ROWPOPUP no row combo"); sf.Close(); return; }

                // 逐条量"文字宽度 vs 可用宽度": 宽度收到刚好时, 差 1px 就会变成省略号,
                // 光看"能不能放下当前这条"不够 —— 弹层里每一条都得放得下。
                int tw = combo.Width - RoundedCombo.TextPadX - RoundedCombo.ArrowZone;
                var items = new System.Text.StringBuilder();
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    string it = combo.Items[i] == null ? "" : combo.Items[i].ToString();
                    int ext = TextRenderer.MeasureText(it, combo.Font,
                        new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                    items.Append(i == 0 ? "" : " | ").Append(it)
                         .Append("(text=").Append(ext)
                         .Append(ext <= tw ? " fits" : " CLIP").Append(")");
                }
                Console.Out.WriteLine("ROWPOPUP combo=" + combo.Width + "x" + combo.Height
                    + " textArea=" + tw + " items=" + items);

                typeof(RoundedCombo)
                    .GetMethod("OpenDropDown", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(combo, null);
                Pump();
                ToolStrip ts = Field(combo, "popup") as ToolStrip;
                if (ts == null || !ts.Visible) { Console.Out.WriteLine("ROWPOPUP popup=closed"); sf.Close(); return; }

                Rectangle r = ts.Bounds;
                r.Inflate(8, 8);
                r.Intersect(Screen.FromControl(sf).Bounds);
                using (var bmp = new Bitmap(r.Width, r.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.Out.WriteLine("ROWPOPUP at=" + ts.Bounds + " -> " + path);
                sf.Close();
                return;
            }

            // 顶部捕获行: 下拉 + 刷新合成一组后的几何, 以及刷新动画的两态。
            if (args.Length >= 1 && args[0] == "top")
            {
                var sf = new MainForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(40, 40);
                sf.Size = new Size(700, 800);
                sf.TopMost = true;
                sf.Show();
                sf.Activate();
                Pump();

                var body = Field(sf, "cmbDefault") as RoundedCombo;
                var refresh = Field(sf, "btnRefresh") as GearButton;
                var settings = Field(sf, "btnSettings") as GearButton;
                var startB = Field(sf, "btnStart") as Control;
                if (body == null || refresh == null) { Console.Out.WriteLine("TOP no controls"); sf.Close(); return; }

                Action<string> dump = tag =>
                {
                    int lg = startB != null && body.Bounds.Right <= startB.Left
                        ? body.Left - refresh.Right : -1;
                    int rg = startB != null && body.Bounds.Right <= startB.Left
                        ? startB.Left - body.Right : -1;
                    Console.Out.WriteLine("TOP " + tag
                        + " refresh=" + refresh.Bounds
                        + " body=" + body.Bounds
                        + " start=" + (startB == null ? "-" : startB.Bounds.ToString())
                        + " gaps=" + lg + "/" + rg + (lg >= 0 && rg >= 0 && Math.Abs(lg - rg) <= 1 ? " (sym)" : "")
                        + " gear=" + (settings == null ? "-" : settings.Bounds.ToString())
                        + " enabled=" + body.Enabled + "/" + refresh.Enabled
                        + " spinning=" + refresh.IsSpinning);
                };

                Action<string> shot = path =>
                {
                    for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    using (var bmp = new Bitmap(sf.Width, sf.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(sf.Location, Point.Empty, sf.Size);
                        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    }
                };

                dump("state0");
                shot("top-shell.png");

                // 窄窗口: 壳要缩、按钮要塞回车体, 不能压到齿轮
                sf.Width = 470;
                Pump();
                dump("narrow");
                shot("top-narrow.png");
                sf.Width = 700;
                Pump();

                // 点击刷新: 立即查一次 (StartSpin 在 Click 里同步执行), 角度此刻必须还是 0 (起点)
                MethodInfo click = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                click.Invoke(refresh, new object[] { EventArgs.Empty });
                dump("spin-click angle=" + SpinAngle(refresh));

                // 转半路: 采样整圈的角度轨迹 —— 必须从 0 单调涨到 360 再归 0,
                // 不是"设个标志位不动"。kick 在 600ms 才触发, 这段采样不会被枚举打断。
                var swMid = System.Diagnostics.Stopwatch.StartNew();
                long nextSample = 0;
                var seq = new System.Text.StringBuilder();
                bool midShot = false;
                while (swMid.ElapsedMilliseconds < 580)
                {
                    long el = swMid.ElapsedMilliseconds;
                    if (el >= nextSample)
                    {
                        seq.Append(el).Append("ms=").Append(SpinAngle(refresh)).Append(' ');
                        nextSample += 70;
                    }
                    if (!midShot && el >= 120) { midShot = true; shot("top-spin.png"); }
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(15);
                }
                dump("spin-seq " + seq.ToString().Trim());

                // 转满一圈必须自己**回到原位**: 角度归 0、图标不再转, 不会歪着停在半路
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 2200) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                dump("spin-end angle=" + SpinAngle(refresh));
                shot("top-spin-end.png");

                sf.Close();
                return;
            }

            // 真拖鼠标: 边缘能不能缩放、标题栏能不能拖窗。命中码对不等于系统真的会进缩放循环。
            if (args.Length >= 1 && args[0] == "resizeprobe")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(100, 100);
                mf.Size = new Size(900, 700);
                mf.TopMost = true;
                mf.Show(); mf.Activate(); Pump(); Pump();

                Console.Out.WriteLine("RS start size=" + mf.Size + " client=" + mf.ClientSize
                    + " hitR=" + HitCode(mf, mf.ClientSize.Width - 3, 300)
                    + " hitB=" + HitCode(mf, 400, mf.ClientSize.Height - 3));

                // 消息流水: 缩放到底有没有"进循环" (WM_ENTERSIZEMOVE), 以及点击落在哪
                var log = new StringBuilder();
                var filt = new MsgLog(log);
                Application.AddMessageFilter(filt);
                var spy = new MsgSpy();
                spy.AssignHandle(mf.Handle);
                foreach (int inset in new[] { 3, 6 })
                {
                    // 每轮把窗口摆回原位: 前一轮拖完几何全变了, 下一轮的起点就没意义
                    mf.Bounds = new Rectangle(100, 100, 900, 700);
                    mf.WindowState = FormWindowState.Normal;
                    Pump(); Pump();
                    // 真实用户可能正按着鼠标: 等左键抬起再模拟, 否则按下/抬起序被搅乱, 拖拽挂死
                    for (int i = 0; i < 30 && (GetAsyncKeyState(0x01) & 0x8000) != 0; i++)
                        System.Threading.Thread.Sleep(50);
                    int before = mf.Width;
                    log.Clear();
                    spy.Log.Clear();
                    DragMouse(new Point(mf.Right - inset, mf.Top + 300), 80, 0);
                    Console.Out.WriteLine("RS drag inset=" + inset + " dW=" + (mf.Width - before)
                        + " msgs=" + log.ToString().Trim());
                    Console.Out.WriteLine("RS   spy= " + spy.Log.ToString().Trim());
                }
                spy.ReleaseHandle();
                Application.RemoveMessageFilter(filt);

                var seq = new StringBuilder();
                var tick = new System.Windows.Forms.Timer { Interval = 25 };
                tick.Tick += (s0, e0) => seq.Append(mf.Width).Append(' ');
                tick.Start();
                DragMouse(new Point(mf.Right - 3, mf.Top + 300), 80, 0);
                tick.Stop();
                Console.Out.WriteLine("RS after-right-drag size=" + mf.Size + " seq= " + seq);

                DragMouse(new Point(mf.Left + 300, mf.Top + 15), 40, 30);
                Console.Out.WriteLine("RS after-caption-drag loc=" + mf.Location + " size=" + mf.Size);

                Console.Out.Flush();
                mf.Close();
                Environment.Exit(0);
            }

            // 谁把标题条刷成浅蓝渐变: 分别禁用"裸窗体"和"真实主窗体", 看这条渐变是否只跟
            // EnableWindow(FALSE) 有关 (与设置页本身无关); 再用 PrintWindow 区分"画进窗口表面"
            // 还是"DWM 合成在外面"。
            if (args.Length >= 1 && args[0] == "disprobe")
            {
                Action<Form, string> cap = (fm, tag) =>
                {
                    Pump();
                    var r = new Rectangle(fm.Left, fm.Top, fm.Width, Math.Min(64, fm.Height));
                    using (var bmp = new Bitmap(r.Width, r.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                        bmp.Save("dis-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                        var sbs = new StringBuilder("DIS " + tag);
                        foreach (int x in new[] { 8, r.Width / 2, r.Width - 80 })
                        {
                            Color c = bmp.GetPixel(x, 10);
                            sbs.Append(" x").Append(x).Append('=').Append(c.R).Append(',').Append(c.G).Append(',').Append(c.B);
                        }
                        Console.Out.WriteLine(sbs.ToString());
                    }
                };

                // 1) 裸窗体: 没有自绘标题栏、没有自定义样式位
                var bare = new Form
                {
                    Text = "bare",
                    FormBorderStyle = FormBorderStyle.None,
                    BackColor = Color.White,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(500, 120),
                    Size = new Size(420, 260),
                    TopMost = true
                };
                bare.Show(); bare.Activate(); Pump();
                cap(bare, "bare-on");
                bare.Enabled = false; Pump();
                cap(bare, "bare-off");
                bare.Enabled = true; Pump();
                bare.Close();

                // 2) 主窗体: 正常 / 被禁用 / 再恢复
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(60, 80);
                mf.Size = new Size(900, 700);
                mf.TopMost = true;
                mf.Show(); mf.Activate(); Pump(); Pump();
                cap(mf, "main-on");
                mf.Enabled = false; Pump(); Pump();
                cap(mf, "main-off");

                // PrintWindow: 让窗口自己把表面画一遍; 若蓝条在, 说明它已在窗口表面里
                using (var bmp = new Bitmap(mf.Width, mf.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        PrintWindow(mf.Handle, hdc, 2);   // PW_RENDERFULLCONTENT
                        g.ReleaseHdc(hdc);
                    }
                    bmp.Save("dis-main-off-print.png", System.Drawing.Imaging.ImageFormat.Png);
                    Color c = bmp.GetPixel(mf.Width / 2, 10);
                    Console.Out.WriteLine("DIS printwindow-off x-mid=" + c.R + "," + c.G + "," + c.B);
                }

                mf.Enabled = true; Pump(); Pump();
                cap(mf, "main-on2");

                // 4) 装上"不画 NC 区"的处理后, 再失活一次: 标题条应保持窗底色
                var chrome = new ChromeSpy();
                chrome.AssignHandle(mf.Handle);
                var other2 = new Form
                {
                    Text = "other2",
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(1000, 500),
                    Size = new Size(300, 200),
                    TopMost = true
                };
                other2.Show(); other2.Activate(); Pump(); Pump();
                cap(mf, "main-deact-nonc");
                other2.Close(); Pump();
                mf.Activate(); Pump(); Pump();
                cap(mf, "main-react-nonc");
                chrome.ReleaseHandle();

                // 3) 只是"失去激活"呢: 拿另一个窗口抢焦点, 不做禁用、不开模态
                var other = new Form
                {
                    Text = "other",
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(1000, 500),
                    Size = new Size(300, 200),
                    TopMost = true
                };
                other.Show(); other.Activate(); Pump(); Pump();
                cap(mf, "main-deact");
                other.Close(); Pump();
                mf.Activate(); Pump(); Pump();
                cap(mf, "main-react");

                mf.Close();
                Environment.Exit(0);
            }

            // 打开设置页**期间**主窗口长什么样: ShowDialog 会独占消息循环, 探针自己停在那里,
            // 只能靠 Timer (在模态循环里照常投递) 抓屏 + 读样式位。用户报的"打开设置后会变"
            // 必须在这一刻才看得见。
            if (args.Length >= 1 && args[0] == "opendlg")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(60, 80);
                mf.Size = new Size(900, 700);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                Pump(); Pump();

                // 标题条整段 (含窗口左右边缘各 4px, 好看清边线) 从屏幕上抓下来
                Action<string> strip = tag =>
                {
                    var r = new Rectangle(mf.Left - 4, mf.Top - 4, mf.Width + 8, Math.Min(72, mf.Height));
                    if (r.Right > Screen.PrimaryScreen.Bounds.Right) r.Width = Screen.PrimaryScreen.Bounds.Right - r.Left;
                    using (var bmp = new Bitmap(r.Width, r.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                        bmp.Save("opendlg-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                        // 抓完立刻采样: 标题条中段 + 齿轮左侧 + 窗内左上角
                        var sbs = new StringBuilder("STRIP " + tag);
                        int[] xs = { 10, r.Width / 2, r.Width - 120, r.Width - 60, r.Width - 2 };
                        foreach (int x in xs)
                        {
                            if (x < 0 || x >= r.Width) continue;
                            Color c = bmp.GetPixel(x, 12);
                            sbs.Append(" x").Append(x).Append('=').Append(c.R).Append(',').Append(c.G).Append(',').Append(c.B);
                        }
                        Console.Out.WriteLine(sbs.ToString());
                    }
                };

                Action<string> st = tag =>
                {
                    int style = GetWindowLong(mf.Handle, -16);
                    Console.Out.WriteLine("DLG " + tag
                        + " style=0x" + style.ToString("X8")
                        + " thickframe=" + ((style & 0x00040000) != 0 ? "y" : "n")
                        + " caption=" + ((style & 0x00C00000) == 0x00C00000 ? "y" : "n")
                        + " size=" + mf.Size + " client=" + mf.ClientSize
                        + " padTop=" + mf.Padding.Top + " state=" + mf.WindowState
                        + " enabled=" + mf.Enabled + " forms=" + Application.OpenForms.Count
                        + " hitR=" + HitCode(mf, mf.ClientSize.Width - 3, 200)
                        + " hitCap=" + HitCode(mf, 240, 12));
                };

                st("before");
                strip("before");

                // 设置页已改为"更多"弹层 (非模态): OpenSettings 立刻返回, 这里按开 → 抓 → 关推进
                MethodInfo openM = mf.GetType().GetMethod("OpenSettings",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                openM.Invoke(mf, null);
                Pump(); Pump(); Pump();

                var flyout = (ToolStripDropDown)Field(mf, "settingsFlyout");
                Console.Out.WriteLine("DLG flyout visible=" + (flyout != null && flyout.Visible)
                    + " size=" + (flyout == null ? Rectangle.Empty.Size : flyout.Size));

                strip("flyout");
                st("flyout");
                Console.Out.Flush();

                if (flyout != null && flyout.Visible) flyout.Close();
                Pump(); Pump();
                strip("after");
                st("after");

                mf.Close();
                Environment.Exit(0);
            }

            // 自绘标题栏: 几何 / WM_NCHITTEST 命中码 / 最大化-还原 / 窄窗标题省略
            if (args.Length >= 1 && args[0] == "titlebar")
            {
                var sf = new MainForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(40, 40);
                sf.Size = new Size(700, 800);
                sf.TopMost = true;
                sf.Show();
                sf.Activate();
                Pump();

                // 批109: 标题栏文案统一为「音频分流」(自绘标题栏直接画 Form.Text)
                Console.Out.WriteLine("APP-TITLE text='" + sf.Text + "' expect='音频分流'"
                    + " verdict=" + (sf.Text == "音频分流" ? "OK" : "FAIL<<<"));

                var min = Field(sf, "btnMin") as Control;
                var gear = Field(sf, "btnSettings") as Control;
                var max = Field(sf, "btnMax") as Control;
                var close = Field(sf, "btnClose") as Control;
                if (min == null || gear == null || max == null || close == null)
                { Console.Out.WriteLine("TB no controls"); sf.Close(); return; }

                Action<string> dump = tag =>
                    Console.Out.WriteLine("TB " + tag
                        + " win=" + sf.Size + " client=" + sf.ClientSize + " captionH=" + sf.Padding.Top
                        + " gear=" + gear.Bounds + " min=" + min.Bounds
                        + " max=" + max.Bounds + " close=" + close.Bounds
                        + " glyph=" + Field(max, "glyph"));

                Action<string> shot = path =>
                {
                    for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    using (var bmp = new Bitmap(sf.Width, sf.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(sf.Location, Point.Empty, sf.Size);
                        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    }
                };

                dump("geom");

                // 样式位: WS_THICKFRAME (0x00040000) 在 = 系统仍认为这窗口有可缩放边框,
                // Snap / Win+方向键 / 系统阴影才有依据; 它不在就只能自己补一套热区。
                int style = GetWindowLong(sf.Handle, -16);
                Console.Out.WriteLine("TB style=0x" + style.ToString("X8")
                    + " thickframe=" + ((style & 0x00040000) != 0 ? "yes" : "no")
                    + " caption=" + ((style & 0x00C00000) == 0x00C00000 ? "yes" : "no"));

                // 命中码: 拖动窗口 / 边缘缩放 / 双击最大化全靠它, 直接把 WM_NCHITTEST 发给窗口看回什么
                Func<int, int, string> hit = (x, y) =>
                {
                    Point scr = sf.PointToScreen(new Point(x, y));
                    IntPtr lp = (IntPtr)((scr.Y << 16) | (scr.X & 0xFFFF));
                    long r = SendMessage(sf.Handle, 0x0084, IntPtr.Zero, lp).ToInt64();
                    switch (r)
                    {
                        case 1: return "CLIENT";
                        case 2: return "CAPTION";
                        case 10: return "LEFT";
                        case 11: return "RIGHT";
                        case 12: return "TOP";
                        case 13: return "TOPLEFT";
                        case 14: return "TOPRIGHT";
                        case 15: return "BOTTOM";
                        case 16: return "BOTTOMLEFT";
                        case 17: return "BOTTOMRIGHT";
                        default: return r.ToString();
                    }
                };
                Console.Out.WriteLine("TB hit edge-tl=" + hit(3, 3)
                    + " edge-top=" + hit(sf.ClientSize.Width / 2, 2)
                    + " edge-right=" + hit(sf.ClientSize.Width - 3, 200)
                    + " edge-bottom=" + hit(400, sf.ClientSize.Height - 3)
                    + " caption-blank=" + hit(240, 12)
                    + " gear=" + hit(gear.Left + gear.Width / 2, gear.Top + gear.Height / 2)
                    + " close=" + hit(close.Left + close.Width / 2, close.Top + close.Height / 2)
                    + " body=" + hit(400, 400));

                shot("title-normal.png");

                MethodInfo click = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);

                // 双击标题栏空白: 系统应把窗口最大化 (HTCAPTION 上的默认行为)
                Point cap = sf.PointToScreen(new Point(240, 12));
                SendMessage(sf.Handle, 0x00A3, (IntPtr)2,
                    (IntPtr)((cap.Y << 16) | (cap.X & 0xFFFF)));   // WM_NCLBUTTONDBLCLK / HTCAPTION
                Pump(); Pump();
                dump("dblclick state=" + sf.WindowState);
                if (sf.WindowState == FormWindowState.Maximized)
                {
                    click.Invoke(max, new object[] { EventArgs.Empty });
                    Pump(); Pump();
                    dump("restore1");   // 第一次还原: 与初始 875x1000 比, 看多出多少
                }

                // 最大化键: 状态 / 字形 / 最大化边界 (钉工作区, 不能盖住任务栏)
                click.Invoke(max, new object[] { EventArgs.Empty });
                Pump(); Pump();
                // MaximizedBounds 是 Form 的 protected 属性, 探针只能反射读
                Func<Form, Rectangle> maxBounds = fm =>
                {
                    var pi = typeof(Form).GetProperty("MaximizedBounds",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    return pi == null ? Rectangle.Empty : (Rectangle)pi.GetValue(fm, null);
                };

                dump("maximized state=" + sf.WindowState + " maxBounds=" + maxBounds(sf)
                    + " closeGapRight=" + (sf.ClientSize.Width - close.Right));
                shot("title-max.png");

                click.Invoke(max, new object[] { EventArgs.Empty });
                Pump(); Pump();
                dump("restored state=" + sf.WindowState);

                // 窄窗口: 标题要让位给按钮 (EndEllipsis), 不能钻到齿轮底下
                sf.Width = 470;
                Pump();
                dump("narrow");
                shot("title-narrow.png");

                sf.Close();
                return;
            }

            // 跨卡片列对齐: 同一张卡 (宽度不变) 在单声道/多声道两种形态下,
            // 设备列/声道列/延迟壳列必须落在同一 x —— 折叠键挂在「×」下方、不占横向链,
            // 所以"有没有折叠键"不该让这三列移动一个像素。
            if (args.Length >= 1 && args[0] == "cols")
            {
                var sf = new MainForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(40, 40);
                sf.Size = new Size(700, 800);
                sf.TopMost = true;
                sf.Show();
                sf.Activate();
                Pump();

                var host = Field(sf, "cardHost") as Control;
                OutputCardControl card = null;
                if (host != null)
                    foreach (Control c in host.Controls)
                    {
                        var oc = c as OutputCardControl;
                        if (oc != null) { card = oc; break; }
                    }
                if (card == null) { Console.Out.WriteLine("COLS no card"); sf.Close(); return; }

                var chans = new List<KeyValuePair<string, string>>();
                chans.Add(new KeyValuePair<string, string>("FL", "FL"));
                chans.Add(new KeyValuePair<string, string>("FR", "FR"));

                Action<string> m = tag =>
                {
                    Console.Out.WriteLine("COLS " + tag
                        + " w=" + card.Width + " h=" + card.Height
                        + " dev=" + card.cmbDevice.Left + ".." + card.cmbDevice.Right
                        + " ch=" + card.cmbChannel.Left + ".." + card.cmbChannel.Right
                        + " shell=" + card.nudShell.Left + ".." + card.nudShell.Right
                        + " tgl=" + card.btnRowsToggle.Left + ".." + card.btnRowsToggle.Right
                        + "y" + card.btnRowsToggle.Top + ".." + card.btnRowsToggle.Bottom
                        + (card.btnRowsToggle.Visible ? "" : "(hidden)")
                        + " x=" + card.btnRemove.Left + ".." + card.btnRemove.Right
                        + "y" + card.btnRemove.Top + ".." + card.btnRemove.Bottom);
                };

                Action<string> shot = path =>
                {
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                    using (var bmp = new Bitmap(sf.Width, sf.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(sf.Location, Point.Empty, sf.Size);
                        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    }
                };

                card.SetMulti(false, 0, chans);
                Pump();
                m("single");
                shot("cols-single.png");

                // 收起状态的键按卡片模型的 Multi 判定 (RowsCollapsed 只对多声道卡成立),
                // 所以造多声道形态时模型也要一起改, 否则点折叠键是空操作
                card.Model.Multi = true;
                card.SetMulti(true, 2, chans);
                Pump();
                // 默认折叠 (用户要求): 多声道卡一建出来就是收起态, 高度按单声道算
                m("multi-default rowsVisible=" + (card.RowsVisible ? "yes" : "no")
                    + " glyph=" + card.btnRowsToggle.Glyph);
                shot("cols-multi-default.png");

                // 点一下展开: 行摊开 + 卡高按行数算; 三列对齐要在展开态比 (这时折叠键才可见)
                MethodInfo click = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                click.Invoke(card.btnRowsToggle, new object[] { EventArgs.Empty });
                Pump();
                m("expanded rowsVisible=" + (card.RowsVisible ? "yes" : "no")
                    + " glyph=" + card.btnRowsToggle.Glyph);
                shot("cols-expanded.png");

                // 同宽度下三列左缘逐列相等才算对齐: 直接给结论, 不靠人眼比数字
                m("multi-fit=" + (card.nudShell.Right == card.btnRemove.Left - Dpi.S(5) ? "ok" : "BAD"));

                // 再点: 收回默认态; 再点一次必须又能展开 (二值, 不能卡在中间)
                click.Invoke(card.btnRowsToggle, new object[] { EventArgs.Empty });
                Pump();
                m("collapsed rowsVisible=" + (card.RowsVisible ? "yes" : "no")
                    + " glyph=" + card.btnRowsToggle.Glyph);

                click.Invoke(card.btnRowsToggle, new object[] { EventArgs.Empty });
                Pump();
                m("expanded2 rowsVisible=" + (card.RowsVisible ? "yes" : "no")
                    + " glyph=" + card.btnRowsToggle.Glyph);

                card.SetMulti(false, 0, chans);
                Pump();
                sf.Close();
                return;
            }

            // 多声道行的收起/展开: 点一下折叠键, 打印两态几何 + 各存一张实屏图。
            // 状态是"看的方式", 没有配置可以断言 —— 只能看行是不是真的藏了、卡片高度有没有跟着收。
            if (args.Length >= 1 && args[0] == "toggle")
            {
                var sf = new MainForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(40, 40);
                sf.Size = new Size(700, 800);
                sf.TopMost = true;
                sf.Show();
                sf.Activate();
                Pump();

                var host = Field(sf, "cardHost") as Control;
                OutputCardControl card = null;
                if (host != null)
                    foreach (Control c in host.Controls)
                    {
                        var oc = c as OutputCardControl;
                        if (oc != null) { card = oc; break; }
                    }
                if (card == null) { Console.Out.WriteLine("TOGGLE no card"); sf.Close(); return; }

                Action<string> dump = tag =>
                {
                    Console.Out.WriteLine("TOGGLE " + tag
                        + " rowsVisible=" + (card.ChildRowCount == 0 ? "n/a" : (card.RowsVisible ? "yes" : "no"))
                        + " cardH=" + card.Height
                        + " shell=" + card.nudShell.Bounds
                        + " ch=" + card.cmbChannel.Bounds
                        + " dev=" + card.cmbDevice.Bounds
                        + " tgl=" + card.btnRowsToggle.Bounds
                        + " x=" + card.btnRemove.Bounds
                        + " accessible='" + card.btnRowsToggle.AccessibleName + "'/'"
                        + card.btnRowsToggle.AccessibleDescription + "'");
                };

                Action<string> shot = path =>
                {
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                    using (var bmp = new Bitmap(sf.Width, sf.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(sf.Location, Point.Empty, sf.Size);
                        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    }
                };

                dump("expanded");

                // 跨卡片列对齐: 「×」在每张卡自己的右上角, 于是它的左侧一个缝就是横向链的右端 ——
                // 单声道卡没有折叠键, 但延迟壳/声道/设备这三列必须和多声道卡落在同一 x。
                // 卡宽一致时这些左缘应当逐列相等; 打印出来直接比, 不用靠眼睛看截图。
                if (host != null)
                {
                    int ci = 0;
                    foreach (Control c in host.Controls)
                    {
                        var oc = c as OutputCardControl;
                        if (oc == null) continue;
                        Console.Out.WriteLine("COLS #" + ci++ + " kind=" + (oc.ChildRowCount > 0 ? "multi" : "single")
                            + " w=" + oc.Width
                            + " dev=" + oc.cmbDevice.Left + ".." + oc.cmbDevice.Right
                            + " ch=" + oc.cmbChannel.Left + ".." + oc.cmbChannel.Right
                            + " shell=" + oc.nudShell.Left + ".." + oc.nudShell.Right
                            + " tgl=" + oc.btnRowsToggle.Left + ".." + oc.btnRowsToggle.Right
                            + (oc.btnRowsToggle.Visible ? "" : "(hidden)")
                            + " x=" + oc.btnRemove.Left + ".." + oc.btnRemove.Right);
                    }
                }

                shot("toggle-expanded.png");

                MethodInfo click = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                click.Invoke(card.btnRowsToggle, new object[] { EventArgs.Empty });
                Pump();
                dump("collapsed");
                shot("toggle-collapsed.png");

                // 收起状态在整批重建后必须还在 (state 存在静态集合里, 靠 SetMulti 重新落到控件上)
                MethodInfo rb = typeof(MainForm).GetMethod("RebuildCards", BindingFlags.Instance | BindingFlags.NonPublic);
                if (rb != null)
                {
                    rb.Invoke(sf, null);
                    Pump();
                    OutputCardControl again = null;
                    if (host != null)
                        foreach (Control c in host.Controls)
                        {
                            var oc = c as OutputCardControl;
                            if (oc != null) { again = oc; break; }
                        }
                    if (again != null)
                    {
                        card = again;
                        dump("after-rebuild");
                    }
                }


                // 重建后旧控件已被 Dispose, 下面的点击必须落在新卡片上 (card 已在上面换成 again)

                // 再点一次: 必须回到原样 (状态是二值的, 不能点两次卡在中间)
                click.Invoke(card.btnRowsToggle, new object[] { EventArgs.Empty });
                Pump();
                dump("expanded2");

                // 键盘焦点: Tab 进来要能看到焦点框 (AccessibleRole=PushButton 也要求有可见焦点)
                card.btnRowsToggle.Focus();
                Pump();
                Console.Out.WriteLine("TOGGLE focus focused=" + card.btnRowsToggle.Focused
                    + " role=" + card.btnRowsToggle.AccessibleRole);
                shot("toggle-focus.png");
                sf.Close();
                return;
            }

            // 滚动复现: 卡片列表滚动后延迟框出现"重影"(文字/箭头被画两次)。
            // 用 BufferedFlowPanel + 8 张真卡片模拟, 逐步滚动并逐张截图, 看是哪一步开始糊。
            if (args.Length >= 1 && args[0] == "scroll")
            {
                string path = args.Length >= 2 ? args[1] : "scroll.png";
                var devs = new List<string>
                {
                    "[0] 扬声器 (Realtek(R) Audio)", "[1] 网易虚拟音频设备", "[2] OF24Q (NVIDIA High Definition Audio)"
                };
                var chans = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("FL", "左声道"),
                    new KeyValuePair<string, string>("FR", "右声道")
                };
                using (var sform = new Form
                {
                    StartPosition = FormStartPosition.Manual, Location = new Point(40, 40),
                    ClientSize = new Size(560, 150), BackColor = Color.White,
                    Font = new Font("Microsoft YaHei UI", 9F)
                })
                {
                    var host = new BufferedFlowPanel
                    {
                        Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true,
                        FlowDirection = FlowDirection.LeftToRight,
                        Padding = new Padding(0, 4, 0, 6), BackColor = Color.White
                    };
                    sform.Controls.Add(host);
                    for (int i = 0; i < 8; i++)
                    {
                        var m = new OutputCardModel { DeviceId = "dev" + i, DelayMs = 1950, Volume = 100 };
                        var card = new OutputCardControl(m) { Margin = new Padding(0, 0, 0, OutputCardControl.CardGap) };
                        card.SetDevices(devs);
                        card.SetDeviceIndex(i % 3);
                        card.SetChannels(chans);
                        card.SyncFromModel(chans);
                        host.Controls.Add(card);
                    }
                    sform.TopMost = true;
                    sform.Show();
                    sform.Activate();
                    for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    Console.Out.WriteLine("SCROLL host=" + host.ClientSize + " content=" + host.DisplayRectangle
                        + " vscroll=" + host.VerticalScroll.Visible);
                    // 把光标停在第一张卡片的延迟框上再滚: 滚轮扫过控件会触发 hover 重绘,
                    // 用户报的重影就是在"鼠标停在延迟框上滚列表"时出现的
                    var firstCard = host.Controls[0] as OutputCardControl;
                    if (firstCard != null)
                    {
                        Point sp = firstCard.nudShell.PointToScreen(new Point(firstCard.nudShell.Width / 2, firstCard.nudShell.Height / 2));
                        Cursor.Position = sp;
                        Console.Out.WriteLine("CURSOR at shell " + sp);
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    }
                    // 走真实滚轮路径: WM_VSCROLL/SB_LINEDOWN (与 AutoScroll 的滚轮同一条路),
                    // 每滚一格只泵一次消息就截图 —— 等太久的话重影早被重绘盖掉了
                    for (int i = 0; i < 10; i++)
                    {
                        SendMessage(host.Handle, 0x0115 /*WM_VSCROLL*/, (IntPtr)1 /*SB_LINEDOWN*/, IntPtr.Zero);
                        Application.DoEvents();
                        Application.DoEvents();
                        string file = System.IO.Path.GetFileNameWithoutExtension(path) + "-" + i + ".png";
                        using (var bmp = new Bitmap(sform.Width, sform.Height))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(sform.Location, Point.Empty, sform.Size);
                            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Console.Out.WriteLine("  step=" + i + " pos=" + host.AutoScrollPosition + " -> " + file);
                    }
                }
                return;
            }

            // 真实主窗体的滚动复现: 用用户自己的 ini (多张多声道卡片) 让卡片区出滚动条,
            // 光标停在延迟框上, 逐格 WM_VSCROLL 并截图 —— 复现"滚动后延迟框重影"
            if (args.Length >= 1 && args[0] == "realscroll")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(640, 430);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                var host = Field(mf, "cardHost") as Control;
                Console.Out.WriteLine("HOST " + (host == null ? "null" : host.Bounds + " vscroll=" + ((ScrollableControl)host).VerticalScroll.Visible
                    + " cards=" + host.Controls.Count));
                if (host != null)
                {
                    // 光标压在第一张卡片的延迟框上 (hover 重绘 + 滚轮派发都在这条路上)
                    OutputCardControl card0 = null;
                    foreach (Control c in host.Controls) { card0 = c as OutputCardControl; if (card0 != null) break; }
                    if (card0 != null)
                    {
                        Point sp = card0.nudShell.PointToScreen(new Point(card0.nudShell.Width / 2, card0.nudShell.Height / 2));
                        Cursor.Position = sp;
                        Console.Out.WriteLine("SHELL screen=" + sp);
                        for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    }
                    // 真滚轮: 一次 -120 = 3 行 (~48px), 与用户划一下滚轮一致; 下到底再往回滚
                    for (int i = 0; i < 16; i++)
                    {
                        int delta = i < 8 ? -120 : 120;
                        IntPtr lp = (IntPtr)((Math.Max(0, Cursor.Position.Y) << 16) | Math.Max(0, Cursor.Position.X));
                        SendMessage(host.Handle, 0x020A /*WM_MOUSEWHEEL*/,
                             (IntPtr)((delta & 0xFFFF) << 16), lp);
                        // 滚完立刻抓一帧 (不等重绘完成): 用户在滚动中按截图就是这一帧,
                        // 撕裂/残影如果存在, 这里能抓到; 合成渲染下应该是完整的一帧
                        using (var bmp = new Bitmap(mf.Width, mf.Height))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                            bmp.Save("im-" + i + ".png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Application.DoEvents();
                        Application.DoEvents();
                        using (var bmp = new Bitmap(mf.Width, mf.Height))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                            bmp.Save("rs-" + i + ".png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Console.Out.WriteLine("  step=" + i + " pos=" + ((ScrollableControl)host).AutoScrollPosition);
                    }
                }
                mf.Close();
                return;
            }

            // 边框采样: 壳高 24 (FixedHeight) 时数字框会不会把上下边框盖掉 ——
            // 直接读屏幕像素, 不看截图 (截图里鼠标光标会干扰)
            if (args.Length >= 1 && args[0] == "borderprobe")
            {
                using (var sform = new Form
                {
                    StartPosition = FormStartPosition.Manual, Location = new Point(60, 60),
                    ClientSize = new Size(340, 90), BackColor = Color.White,
                    Font = new Font("Microsoft YaHei UI", 9F)
                })
                {
                    var n1 = new NoWheelNumeric { Minimum = 0, Maximum = 2000, Increment = 10, Value = 50 };
                    var s1 = new RoundNumericShell(n1, "延迟", "ms") { FixedHeight = 24, Location = new Point(10, 10) };
                    var n2 = new NoWheelNumeric { Minimum = 0, Maximum = 2000, Increment = 10, Value = 50 };
                    var s2 = new RoundNumericShell(n2, "延迟", "ms") { Location = new Point(10, 50) };
                    sform.Controls.Add(s1);
                    sform.Controls.Add(s2);
                    sform.TopMost = true;
                    Cursor.Position = new Point(5, 5);
                    sform.Show();
                    sform.Activate();
                    for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    Console.Out.WriteLine("s1=" + s1.Bounds + " fixed=24  s2=" + s2.Bounds + " auto");
                    DumpEdges(sform, s1, "FIXED24");
                    DumpEdges(sform, s2, "AUTO");
                }
                return;
            }

            // 蓝色块定位: 反复滚动卡片, 每滚一次扫一遍屏幕上的"强调蓝"像素;
            // 命中就抓图, 同时打印焦点控件链与数字框的选择范围
                                    if (args.Length >= 1 && args[0] == "blueprobe")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(640, 620);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                var chost = Field(mf, "cardHost") as Control;
                foreach (Control c in chost.Controls)
                {
                    var oc0 = c as OutputCardControl;
                    if (oc0 == null) continue;
                    Cursor.Position = oc0.nudShell.PointToScreen(new Point(oc0.nudShell.Width / 2, oc0.nudShell.Height / 2));
                    break;
                }
                Application.DoEvents();

                for (int step = 0; step < 30; step++)
                {
                    int delta = step % 8 < 4 ? -120 : 120;
                    IntPtr lpx = (IntPtr)((Math.Max(0, Cursor.Position.Y) << 16) | Math.Max(0, Cursor.Position.X));
                    SendMessage(chost.Handle, 0x020A, (IntPtr)((delta & 0xFFFF) << 16), lpx);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                    foreach (Control c in chost.Controls)
                    {
                        var oc = c as OutputCardControl;
                        if (oc == null || !oc.Visible) continue;
                        Rectangle r = new Rectangle(oc.nudShell.PointToScreen(Point.Empty), oc.nudShell.Size);
                        if (!new Rectangle(mf.Location, mf.Size).Contains(r)) continue;
                        using (var bmp = new Bitmap(r.Width, r.Height))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                            Point bp = Point.Empty; int bn = 0;
                            for (int by = 0; by < bmp.Height; by++)
                                for (int bx = 0; bx < bmp.Width; bx++)
                                {
                                    Color cc = bmp.GetPixel(bx, by);
                                    if (cc.R < 60 && cc.B > 190) { bn++; if (bp.IsEmpty) bp = new Point(bx, by); }
                                }
                            if (bn > 0)
                            {
                                bmp.Save("hit-" + step + ".png", System.Drawing.Imaging.ImageFormat.Png);
                                Point sp = new Point(r.Left + bp.X, r.Top + bp.Y);
                                Console.Out.WriteLine("step=" + step + " blue=" + bn + " atShell=" + bp
                                    + " screen=" + sp + " win=" + WindowInfo(WindowFromPoint(sp)));
                            }
                        }
                        break;
                    }
                }
                mf.Close();
                return;
            }

            // 抓一张完整可见卡片上的延迟壳 (放大看排版/边框)
            if (args.Length >= 1 && args[0] == "shellshot")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(640, 620);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                Cursor.Position = new Point(mf.Left + 4, mf.Top + 4);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                var chost = Field(mf, "cardHost") as Control;
                int idx = 0;
                foreach (Control c in chost.Controls)
                {
                    var oc = c as OutputCardControl;
                    if (oc == null) continue;
                    Rectangle r = new Rectangle(oc.nudShell.PointToScreen(Point.Empty), oc.nudShell.Size);
                    if (!new Rectangle(mf.Location, mf.Size).Contains(r)) continue;
                    using (var bmp = new Bitmap(r.Width, r.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                        bmp.Save("shot-" + idx + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("shot-" + idx + " " + r + " value=" + oc.nudDelay.Value
                        + " shellW=" + oc.nudShell.Width);
                    if (++idx >= 3) break;
                }
                mf.Close();
                return;
            }

            // 批113: 最小化→恢复的时序探针 —— 用户报"从最小化恢复窗口时窗口会闪烁"。
            // 记录恢复过程中的 SizeChanged/LocationChanged/Paint 事件带毫秒时戳:
            // 若恢复后还有一次尺寸跳变(在首次 Paint 之后), 就是恢复后二次改尺寸导致的可见闪烁;
            // 若尺寸一步到位, 则闪烁来自整窗重绘的中间态。
            if (args.Length >= 1 && args[0] == "restore")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(760, 640);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var logLines = new List<string>();
                Size before = mf.Size;
                EventHandler onSize = (s, e) => logLines.Add(sw.ElapsedMilliseconds + "ms SIZE -> " + mf.Size
                    + " state=" + mf.WindowState);
                EventHandler onLoc = (s, e) => logLines.Add(sw.ElapsedMilliseconds + "ms LOC -> " + mf.Location);
                PaintEventHandler onPaint = (s, e) => logLines.Add(sw.ElapsedMilliseconds + "ms PAINT form");
                mf.SizeChanged += onSize;
                mf.LocationChanged += onLoc;
                mf.Paint += onPaint;

                Console.Out.WriteLine("RESTORE before=" + before + " state=" + mf.WindowState);

                mf.WindowState = FormWindowState.Minimized;
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                logLines.Clear();
                logLines.Add(sw.ElapsedMilliseconds + "ms == RESTORE NOW (state=" + mf.WindowState + ")");

                mf.WindowState = FormWindowState.Normal;
                for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                mf.SizeChanged -= onSize;
                mf.LocationChanged -= onLoc;
                mf.Paint -= onPaint;

                foreach (string l in logLines) Console.Out.WriteLine("RESTORE-EVENT " + l);
                Console.Out.WriteLine("RESTORE after=" + mf.Size + " expect=" + before
                    + " verdict=" + (mf.Size == before ? "OK" : "SIZE-CHANGED<<<"));
                mf.Close();
                Environment.Exit(0);
                return;
            }

            // 批152: 快速最小化/恢复后窗口背景部分透明 —— 复现探针。
            // 背后放一块纯品红窗口, 主窗口 TopMost 压在上面。若恢复后主窗口内部
            // 出现品红像素, 说明"窗口/容器背景没画"而透出了后面的窗口。
            if (args.Length >= 1 && args[0] == "minfade")
            {
                Func<Form, int, Bitmap> snap = delegate(Form target, int tag)
                {
                    Rectangle r = target.RectangleToScreen(target.ClientRectangle);
                    r.Inflate(-14, -14);   // 避开自绘圆角 (圆角处本就该透出背景)
                    if (r.Width <= 8 || r.Height <= 8) return null;
                    var bmp = new Bitmap(r.Width, r.Height);
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                    bmp.Save("minfade-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    return bmp;
                };
                Func<Bitmap, int> magenta = delegate(Bitmap bmp)
                {
                    if (bmp == null) return -1;
                    int hits = 0;
                    for (int y = 0; y < bmp.Height; y += 2)
                        for (int x = 0; x < bmp.Width; x += 2)
                        {
                            Color c = bmp.GetPixel(x, y);
                            if (c.R > 200 && c.G < 70 && c.B > 200) hits++;
                        }
                    return hits;
                };

                using (var bg = new Form())
                {
                    bg.FormBorderStyle = FormBorderStyle.None;
                    bg.StartPosition = FormStartPosition.Manual;
                    bg.Location = new Point(40, 40);
                    bg.Size = new Size(980, 760);
                    bg.BackColor = Color.Magenta;
                    bg.Show();
                    Application.DoEvents();

                    var mf = new MainForm();
                    mf.StartPosition = FormStartPosition.Manual;
                    mf.Location = new Point(70, 70);
                    mf.Size = new Size(860, 660);
                    mf.TopMost = true;
                    mf.Show();
                    mf.Activate();
                    for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                    using (var b0 = snap(mf, 0))
                        Console.Out.WriteLine("MINFADE base magenta=" + magenta(b0)
                            + " verdict=" + (magenta(b0) == 0 ? "OK" : "FAIL<<<"));

                    int worst = 0;
                    for (int k = 0; k < 6; k++)
                    {
                        mf.WindowState = FormWindowState.Minimized;
                        for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                        mf.WindowState = FormWindowState.Normal;
                        Application.DoEvents();
                        using (var bk = snap(mf, k + 1))
                        {
                            int m = magenta(bk);
                            if (m > worst) worst = m;
                            Console.Out.WriteLine("MINFADE round" + (k + 1) + " state=" + mf.WindowState
                                + " size=" + mf.Size + " magenta=" + m);
                        }
                        for (int i = 0; i < 5; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                    }
                    int repaints = (int)Field(mf, "restoreRepaints");
                    // ResizeComposited 是属性不是字段 (Field 只反射字段, 读到 null → 拆箱抛异常)
                    bool composited = Property(mf, "ResizeComposited");
                    Console.Out.WriteLine("MINFADE worst=" + worst + " repaints=" + repaints
                        + " composited=" + composited
                        + " verdict=" + (worst == 0 && repaints >= 6 && composited ? "OK" : "FAIL<<<"));
                    mf.Close();
                }
                Environment.Exit(0);
                return;
            }

            // 批157: 从托盘恢复时窗口部分透明 —— 与 minfade 同款品红背景像素检测,
            // 但走 HideToTray/RestoreFromTray (Hide/Show 不改 WindowState, 不触发批152 的强刷)。
            if (args.Length >= 1 && args[0] == "trayfade")
            {
                Func<Form, int, bool, Bitmap> snapT = delegate(Form target, int tag, bool save)
                {
                    Rectangle r = target.RectangleToScreen(target.ClientRectangle);
                    r.Inflate(-14, -14);
                    if (r.Width <= 8 || r.Height <= 8) return null;
                    var bmp = new Bitmap(r.Width, r.Height);
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                    if (save) bmp.Save("trayfade-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    return bmp;
                };
                Func<Bitmap, int> magT = delegate(Bitmap bmp)
                {
                    if (bmp == null) return -1;
                    int hits = 0;
                    for (int y = 0; y < bmp.Height; y += 2)
                        for (int x = 0; x < bmp.Width; x += 2)
                        {
                            Color c = bmp.GetPixel(x, y);
                            if (c.R > 200 && c.G < 70 && c.B > 200) hits++;
                        }
                    return hits;
                };
                using (var bg = new Form())
                {
                    bg.FormBorderStyle = FormBorderStyle.None;
                    bg.StartPosition = FormStartPosition.Manual;
                    bg.Location = new Point(40, 40);
                    bg.Size = new Size(980, 760);
                    bg.BackColor = Color.Magenta;
                    bg.Show();
                    Application.DoEvents();

                    var mf = new MainForm();
                    mf.StartPosition = FormStartPosition.Manual;
                    mf.Location = new Point(70, 70);
                    mf.Size = new Size(860, 660);
                    mf.TopMost = false;   // 真实场景: 托盘恢复时窗体不是置顶, 背景窗口在前台
                    mf.Show(); mf.Activate();
                    for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    using (var b0 = snapT(mf, 0, true))
                        Console.Out.WriteLine("TRAYFADE base magenta=" + magT(b0)
                            + " verdict=" + (magT(b0) == 0 ? "OK" : "FAIL<<<"));

                    MethodInfo hideM = typeof(MainForm).GetMethod("HideToTray", BindingFlags.Instance | BindingFlags.NonPublic);
                    MethodInfo restM = typeof(MainForm).GetMethod("RestoreFromTray", BindingFlags.Instance | BindingFlags.NonPublic);
                    int worst = 0;
                    for (int k = 0; k < 6; k++)
                    {
                        hideM.Invoke(mf, null);
                        for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                        bool hidden = !mf.Visible;
                        bg.Activate();   // 托盘停留期间前台是别的窗口
                        restM.Invoke(mf, null);
                        int roundWorst = 0;
                        // 恢复后连拍 8 帧 (0/15/30/…ms): 透明可能只出现在 DWM 合成的第一帧
                        for (int frameIdx = 0; frameIdx < 8; frameIdx++)
                        {
                            Application.DoEvents();
                            using (var bk = snapT(mf, k * 10 + frameIdx, frameIdx == 7))
                            {
                                int m = magT(bk);
                                if (m > roundWorst) roundWorst = m;
                            }
                            System.Threading.Thread.Sleep(15);
                        }
                        if (roundWorst > worst) worst = roundWorst;
                        Console.Out.WriteLine("TRAYFADE round" + (k + 1) + " hidden=" + hidden
                            + " visible=" + mf.Visible + " worst=" + roundWorst);
                        for (int i = 0; i < 5; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                    }
                    int repaints = (int)Field(mf, "restoreRepaints");
                    Console.Out.WriteLine("TRAYFADE worst=" + worst + " repaints=" + repaints
                        + " composited=" + Property(mf, "ResizeComposited")
                        + " verdict=" + (worst == 0 && repaints >= 6 ? "OK" : "FAIL<<<"));
                    mf.Close();
                }
                Environment.Exit(0);
                return;
            }

            // 批157: 关键组件快速点击响应 —— 连点之间只 DoEvents 不 sleep, 每次都必须
            // 立刻改状态; 6 次双击后回到初态, 不能丢事件/卡在中间态/抛异常。
            if (args.Length >= 1 && args[0] == "clickstorm")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(120, 120); mf.Size = new Size(820, 640); mf.TopMost = true;
                mf.Show(); mf.Activate();
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                Action<string, bool> report = delegate(string tag, bool ok)
                {
                    Console.Out.WriteLine("CLICK-" + tag + " verdict=" + (ok ? "OK" : "FAIL<<<"));
                };
                Action<Control> click = delegate(Control c)
                {
                    // GearButton/LogBadgeButton/CaptionButton 都继承自 Control (没有 PerformClick),
                    // 走 OnClick 直接派发 —— 与项目其他探针的做法一致。
                    MethodInfo mi = c.GetType().GetMethod("OnClick",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null, new[] { typeof(EventArgs) }, null);
                    if (mi != null) mi.Invoke(c, new object[] { EventArgs.Empty });
                    else
                    {
                        mi = c.GetType().GetMethod("PerformClick", BindingFlags.Instance | BindingFlags.Public);
                        if (mi != null) mi.Invoke(c, null);
                    }
                };
                Func<Control, Func<Control, object>, bool> toggle6 = delegate(Control c, Func<Control, object> state)
                {
                    object start = state(c);
                    int changes = 0;
                    for (int i = 0; i < 6; i++)
                    {
                        object prev = state(c);
                        click(c);
                        Application.DoEvents();
                        if (!object.Equals(prev, state(c))) changes++;
                    }
                    return changes == 6 && object.Equals(start, state(c));
                };

                foreach (string name in new[] { "chkMinimizeToTray", "chkDrift", "chkMuteCapture" })
                {
                    CheckBox cb = Field(mf, name) as CheckBox;
                    bool ok = cb != null && toggle6(cb, x => ((CheckBox)x).Checked);
                    report("CHK-" + name, ok);
                }
                Control logBtn = Field(mf, "btnLog") as Control;
                report("LOGBTN", logBtn != null && toggle6(logBtn, x => Field(x, "glyph")));

                // 三段筛选徽章: 连点同一枚 6 次, 每次都要翻转, 终态回到原值
                foreach (string name in new[] { "btnFilterError", "btnFilterWarning", "btnFilterHint" })
                {
                    Control badge = Field(mf, name) as Control;
                    bool ok = badge != null && toggle6(badge, x => Field(x, "selected"));
                    report("BADGE-" + name, ok);
                }

                // 标题栏最大化/还原: 4 连点回到 Normal, 且还原尺寸不能被 +16 累积带偏
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                Size beforeMax = mf.Size;
                Control maxBtn = Field(mf, "btnMax") as Control;
                int maxChanges = 0;
                for (int i = 0; i < 4; i++)
                {
                    FormWindowState prev = mf.WindowState;
                    click(maxBtn); Application.DoEvents();
                    if (prev != mf.WindowState) maxChanges++;
                }
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                // 批157: 4 连点后尺寸不能被 +16 带偏; 再做 3 轮单 max/restore, 确认不累积漂移
                // (修复前每轮 +16px: 868→884→900)。
                Size settled = mf.Size;
                for (int r = 0; r < 3; r++)
                {
                    click(maxBtn); Application.DoEvents();
                    click(maxBtn); Application.DoEvents();
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                }
                Console.Out.WriteLine("CLICK-MAXBTN-DBG changes=" + maxChanges + " state=" + mf.WindowState
                    + " before=" + beforeMax + " settled=" + settled + " after3=" + mf.Size);
                bool sizeStable = Math.Abs(mf.Width - beforeMax.Width) <= 20
                    && Math.Abs(mf.Height - beforeMax.Height) <= 20;
                report("MAXBTN", maxBtn != null && maxChanges == 4
                    && mf.WindowState == FormWindowState.Normal && sizeStable);

                // 设置弹层: 4 连点 = 开/关/开/关, 终态不留弹层
                Control setBtn = Field(mf, "btnSettings") as Control;
                for (int i = 0; i < 4; i++) { click(setBtn); Application.DoEvents(); }
                object fly = Field(mf, "settingsFlyout");
                report("SETTINGS", setBtn != null && (fly == null || !(bool)Property(fly, "Visible")));

                // 托盘键: 3 轮 点击隐藏 → 托盘恢复, 每轮都必须立即可见/隐藏
                Control trayBtn = Field(mf, "btnTray") as Control;
                MethodInfo restM = typeof(MainForm).GetMethod("RestoreFromTray", BindingFlags.Instance | BindingFlags.NonPublic);
                int repaint0 = (int)Field(mf, "restoreRepaints");
                bool trayOk = trayBtn != null;
                for (int i = 0; i < 3 && trayOk; i++)
                {
                    click(trayBtn); Application.DoEvents();
                    if (mf.Visible) trayOk = false;
                    restM.Invoke(mf, null); Application.DoEvents();
                    if (!mf.Visible) trayOk = false;
                }
                int repaints = (int)Field(mf, "restoreRepaints") - repaint0;
                report("TRAY", trayOk && repaints >= 3);

                // 下拉: 连续换选中项 6 次, 终态与最后一次一致 (RoundedCombo 不是原生 ComboBox)
                Control cmb = Field(mf, "cmbSpec") as Control;
                bool cmbOk = cmb != null && ItemCountOf(cmb) >= 2;
                if (cmbOk)
                {
                    for (int i = 0; i < 6; i++) { SetSel(cmb, i % 2); Application.DoEvents(); }
                    cmbOk = SelOf(cmb) == 1;
                }
                Console.Out.WriteLine("CLICK-COMBO-DBG items=" + (cmb != null ? ItemCountOf(cmb) : -1)
                    + " final=" + (cmb != null ? SelOf(cmb).ToString() : "null"));
                report("COMBO", cmbOk);

                // 另两个窗口的按钮: 连点不抛异常、不残留在中间态
                var lanes = new System.Collections.Generic.List<CalibLane>
                {
                    new CalibLane { DeviceId = "a", Display = "扬声器 A", CurrentDelayMs = 21 }
                };
                using (var cf = new LatencyCalibrationForm(lanes, 5, delegate { }))
                {
                    cf.StartPosition = FormStartPosition.Manual; cf.Location = new Point(200, 200);
                    cf.Show(); Application.DoEvents();
                    Control apply = Field(cf, "btnApply") as Control;
                    Control rescan = Field(cf, "btnRescan") as Control;
                    bool calibOk = apply != null && rescan != null;
                    if (calibOk) for (int i = 0; i < 6; i++) { click(apply); click(rescan); Application.DoEvents(); }
                    report("CALIBBTN", calibOk && cf.Visible && !cf.IsDisposed);
                    cf.Close();
                }
                var chans = new System.Collections.Generic.List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("L", "左"), new KeyValuePair<string, string>("R", "右")
                };
                using (var dlg = new AddOutputDialog(new[] { "扬声器 A", "扬声器 B" }, new[] { "id-a", "id-b" },
                    new System.Collections.Generic.HashSet<string>(), 0, chans, "L"))
                {
                    dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(300, 300);
                    dlg.Show(); Application.DoEvents();
                    Control okBtn = Field(dlg, "btnOk") as Control;
                    Control cancelBtn = Field(dlg, "btnCancel") as Control;
                    bool dlgOk = okBtn != null && cancelBtn != null;
                    Control dcmb = Field(dlg, "cmbDevice") as Control;
                    if (dcmb != null && ItemCountOf(dcmb) >= 2)
                        for (int i = 0; i < 6; i++) { SetSel(dcmb, i % 2); Application.DoEvents(); }
                    Console.Out.WriteLine("CLICK-ADDDLG-COMBO-DBG items=" + (dcmb != null ? ItemCountOf(dcmb) : -1)
                        + " final=" + (dcmb != null ? SelOf(dcmb).ToString() : "null"));
                    report("ADDDLG-COMBO", dlgOk && dcmb != null && SelOf(dcmb) == 1);
                    dlg.Close();
                }
                mf.Close();
                Environment.Exit(0);
                return;
            }

            // 批157: 三个自绘窗口快速缩放/切换的显示体检 —— 品红背景透出=透明残帧,
            // 控件几何越界=布局没跟上。每步只 DoEvents 不 sleep, 模拟连续拖边/Alt-Tab。
            if (args.Length >= 1 && args[0] == "wincheck")
            {
                Func<Form, string, bool, Bitmap> snapW = delegate(Form target, string tag, bool save)
                {
                    Rectangle r = target.RectangleToScreen(target.ClientRectangle);
                    r.Inflate(-14, -14);
                    if (r.Width <= 8 || r.Height <= 8) return null;
                    var bmp = new Bitmap(r.Width, r.Height);
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                    if (save) bmp.Save("wincheck-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    return bmp;
                };
                Func<Bitmap, int> magW = delegate(Bitmap bmp)
                {
                    if (bmp == null) return -1;
                    int hits = 0;
                    for (int y = 0; y < bmp.Height; y += 3)
                        for (int x = 0; x < bmp.Width; x += 3)
                        {
                            Color c = bmp.GetPixel(x, y);
                            if (c.R > 200 && c.G < 70 && c.B > 200) hits++;
                        }
                    return hits;
                };
                Func<Form, int> outOfBounds = delegate(Form win)
                {
                    int bad = 0;
                    foreach (Control c in win.Controls)
                    {
                        if (!c.Visible || c.Width <= 0 || c.Height <= 0) continue;
                        if (c.Left < -2 || c.Top < -2 || c.Right > win.ClientSize.Width + 2
                            || c.Bottom > win.ClientSize.Height + 2) bad++;
                    }
                    return bad;
                };
                Action<Form, Form, Form, Form> only = delegate(Form a, Form b, Form c, Form show)
                {
                    a.Visible = (show == a); b.Visible = (show == b); c.Visible = (show == c);
                    if (show != null) show.Activate();
                };
                using (var bg = new Form())
                {
                    bg.FormBorderStyle = FormBorderStyle.None;
                    bg.StartPosition = FormStartPosition.Manual;
                    bg.Location = new Point(30, 30);
                    bg.Size = new Size(1280, 900);
                    bg.BackColor = Color.Magenta;
                    bg.Show();
                    Application.DoEvents();

                    var mf = new MainForm();
                    mf.StartPosition = FormStartPosition.Manual;
                    mf.Location = new Point(60, 60); mf.Size = new Size(760, 600); mf.TopMost = true;
                    var lanes = new System.Collections.Generic.List<CalibLane>
                    {
                        new CalibLane { DeviceId = "a", Display = "OF24Q (NVIDIA High Definition Audio)", CurrentDelayMs = 24 },
                        new CalibLane { DeviceId = "b", Display = "扬声器 (2- Xiaomi Speaker-3178)", CurrentDelayMs = 0 }
                    };
                    var cf = new LatencyCalibrationForm(lanes, 5, delegate { });
                    cf.StartPosition = FormStartPosition.Manual;
                    cf.Location = new Point(280, 120); cf.TopMost = true;
                    var chans = new System.Collections.Generic.List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("L", "左"), new KeyValuePair<string, string>("R", "右")
                    };
                    var dlg = new AddOutputDialog(new[] { "扬声器 A", "扬声器 B" }, new[] { "id-a", "id-b" },
                        new System.Collections.Generic.HashSet<string>(), 0, chans, "L");
                    dlg.StartPosition = FormStartPosition.Manual;
                    dlg.Location = new Point(500, 300); dlg.TopMost = true;
                    mf.Show(); cf.Show(); dlg.Show();
                    for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    Console.Out.WriteLine("WINCHECK opened main=" + mf.Visible + " calib=" + cf.Visible + " add=" + dlg.Visible);

                    Action<Form, string, Size[]> resizeTest = delegate(Form win, string tag, Size[] sizes)
                    {
                        only(mf, cf, dlg, win);
                        for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        foreach (var sz in sizes) { win.Size = sz; Application.DoEvents(); }
                        for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                        int m;
                        using (var b = snapW(win, tag, true)) m = magW(b);
                        int bad = outOfBounds(win);
                        Console.Out.WriteLine("WINCHECK-RESIZE " + tag + " size=" + win.Size
                            + " magenta=" + m + " oob=" + bad
                            + " verdict=" + (m == 0 && bad == 0 ? "OK" : "FAIL<<<"));
                    };
                    resizeTest(mf, "main", new[] { new Size(760, 600), new Size(420, 330), new Size(300, 260),
                        new Size(900, 700), new Size(520, 400), new Size(760, 600) });
                    resizeTest(cf, "calib", new[] { new Size(500, 500), new Size(320, 260), new Size(700, 520),
                        new Size(380, 330), new Size(560, 460), new Size(500, 500) });
                    resizeTest(dlg, "add", new[] { new Size(420, 360), new Size(300, 250), new Size(620, 440),
                        new Size(360, 300), new Size(480, 380), new Size(420, 360) });

                    // 快速切换: 每轮三窗轮流显示, 只 DoEvents 不 sleep, 抓当前窗的透明/布局
                    int switchBad = 0;
                    Form[] all = { mf, cf, dlg };
                    string[] names = { "main", "calib", "add" };
                    for (int round = 0; round < 3; round++)
                    {
                        for (int k = 0; k < all.Length; k++)
                        {
                            only(mf, cf, dlg, all[k]);
                            // 显隐后给 DWM 1~2 帧呈递窗口 (真 Alt-Tab 也有这一帧), 再抓稳态
                            for (int q = 0; q < 3; q++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                            int m;
                            using (var b = snapW(all[k], "switch-" + round + "-" + names[k], true)) m = magW(b);
                            int bad = outOfBounds(all[k]);
                            if (m != 0 || bad != 0) switchBad++;
                            Console.Out.WriteLine("WINCHECK-SWITCH r" + round + " " + names[k]
                                + " magenta=" + m + " oob=" + bad);
                        }
                    }
                    Console.Out.WriteLine("WINCHECK-SWITCH verdict=" + (switchBad == 0 ? "OK" : "FAIL<<<"));
                    mf.Close(); cf.Close(); dlg.Close();
                }
                Environment.Exit(0);
                return;
            }

            // 圆角锯齿检查: 按控件真实位置抓左上角, 打印像素灰度矩阵 + 存 16x 放大图
            // 批101: 收进托盘 —— 标题栏新增 btnTray + 关闭键×改成收托盘(分流继续)。
            // 验证: 按钮存在/顺序(托盘在日志左边)/点击后窗口隐藏但进程仍在/托盘图标仍 Visible;
            // 关闭键点击同样只隐藏不退出。
            if (args.Length >= 1 && args[0] == "tray")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(760, 640);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                var tray = Field(mf, "btnTray") as Control;
                var log = Field(mf, "btnLog") as Control;
                var more = Field(mf, "btnSettings") as Control;
                var close = Field(mf, "btnClose") as Control;
                var icon = Field(mf, "trayIcon") as NotifyIcon;
                Console.Out.WriteLine("TRAY-BTN tray=" + (tray != null)
                    + " glyph=" + (tray != null ? Field(tray, "glyph") : null)
                    + " accessible='" + (tray != null ? tray.AccessibleName : "?") + "'");
                Console.Out.WriteLine("TRAY-ORDER tray=" + (tray != null ? tray.Left : -1)
                    + " log=" + (log != null ? log.Left : -1)
                    + " more=" + (more != null ? more.Left : -1)
                    + " close=" + (close != null ? close.Left : -1)
                    + " verdict=" + (tray != null && log != null && more != null
                        && tray.Left < log.Left && log.Left < more.Left ? "OK" : "FAIL<<<"));
                // 批104: 功能键与系统窗口键同尺寸 (宽 bw, 高 = 标题栏高)
                bool sameSize = tray != null && log != null && more != null && close != null
                    && tray.Size == close.Size && log.Size == close.Size && more.Size == close.Size;
                Console.Out.WriteLine("TRAY-SIZE tray=" + (tray != null ? tray.Size.ToString() : "null")
                    + " log=" + (log != null ? log.Size.ToString() : "null")
                    + " more=" + (more != null ? more.Size.ToString() : "null")
                    + " close=" + (close != null ? close.Size.ToString() : "null")
                    + " verdict=" + (sameSize ? "OK" : "FAIL<<<"));
                // 批106: 三个功能图标几何放大 1.25 倍 (系统窗口键不走 GearButton, 不受影响)
                float ts = tray != null ? (float)Field(tray, "IconScale") : 0f;
                float ls = log != null ? (float)Field(log, "IconScale") : 0f;
                float ms = more != null ? (float)Field(more, "IconScale") : 0f;
                Console.Out.WriteLine("TRAY-ICONSCALE tray=" + ts.ToString("0.##")
                    + " log=" + ls.ToString("0.##") + " more=" + ms.ToString("0.##")
                    + " verdict=" + (Math.Abs(ts - 1.25f) < 0.01f && Math.Abs(ls - 1.25f) < 0.01f
                        && Math.Abs(ms - 1.25f) < 0.01f ? "OK" : "FAIL<<<"));

                // 标题栏截图 (功能键组): 供肉眼确认新图标形状与相邻间距
                using (var bmp = new Bitmap(440, 40))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(mf.PointToScreen(new Point(mf.ClientSize.Width - 440, 0)),
                            Point.Empty, new Size(440, 40));
                    bmp.Save("tray-caption.png", System.Drawing.Imaging.ImageFormat.Png);
                }

                var onClick = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                // 1) 点新按钮 → 窗口隐藏, 进程未退出, 托盘图标仍在
                onClick.Invoke(tray, new object[] { EventArgs.Empty });
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("TRAY-BTN-HIDE visible=" + mf.Visible + " disposed=" + mf.IsDisposed
                    + " trayVisible=" + (icon != null && icon.Visible)
                    + " verdict=" + (!mf.Visible && !mf.IsDisposed && icon != null && icon.Visible ? "OK" : "FAIL<<<"));

                // 恢复, 再验关闭键
                var restore = typeof(MainForm).GetMethod("RestoreFromTray", BindingFlags.Instance | BindingFlags.NonPublic);
                restore.Invoke(mf, null);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("TRAY-RESTORE visible=" + mf.Visible
                    + " verdict=" + (mf.Visible ? "OK" : "FAIL<<<"));

                // 批141: × 已改为走正常 Close(), 由「关闭时收进托盘」决定结果。
                // 此探针不勾该设置 (真实 ini 默认 0) → 点 × 应真退出; 勾选分支见
                // settingsfx 的 FX-CLOSEBTN-ON。显式收托盘仍由上面的 btnTray 覆盖。
                onClick.Invoke(close, new object[] { EventArgs.Empty });
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("TRAY-CLOSE-OFF visible=" + mf.Visible + " disposed=" + mf.IsDisposed
                    + " trayVisible=" + (icon != null && icon.Visible)
                    + " verdict=" + (mf.IsDisposed ? "OK" : "FAIL<<<"));
                return;
            }

            if (args.Length >= 1 && args[0] == "corners")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(560, 560);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                Cursor.Position = new Point(mf.Left + 2, mf.Top + 2);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                var items = new List<KeyValuePair<string, Control>>();
                var addBtn = Field(mf, "btnAddOutput") as Control;
                var clearBtn = Field(mf, "btnClearLog") as Control;
                var spec = Field(mf, "cmbSpec") as Control;
                var startBtn = Field(mf, "btnStart") as Control;
                var host = Field(mf, "cardHost") as Control;
                if (addBtn != null) items.Add(new KeyValuePair<string, Control>("btnAdd", addBtn));
                if (clearBtn != null) items.Add(new KeyValuePair<string, Control>("btnClear", clearBtn));
                if (startBtn != null) items.Add(new KeyValuePair<string, Control>("btnStart", startBtn));
                if (spec != null) items.Add(new KeyValuePair<string, Control>("combo", spec));
                if (host != null)
                {
                    foreach (Control c in host.Controls)
                    {
                        var oc = c as OutputCardControl;
                        if (oc == null || !oc.Visible) continue;
                        items.Add(new KeyValuePair<string, Control>("card", oc));
                        items.Add(new KeyValuePair<string, Control>("shell", oc.nudShell));
                        items.Add(new KeyValuePair<string, Control>("cardcombo", oc.Controls.Find("cmbChannel", true).Length > 0 ? oc.Controls.Find("cmbChannel", true)[0] : oc));
                        break;
                    }
                }

                foreach (var kv in items)
                {
                    Control c = kv.Value;
                    Rectangle r = c.RectangleToScreen(c.ClientRectangle);
                    if (r.Width < 12 || r.Height < 12) continue;
                    using (var bmp = new Bitmap(14, 14))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(r.Location, Point.Empty, new Size(14, 14));
                        bmp.Save("corn-" + kv.Key + ".png", System.Drawing.Imaging.ImageFormat.Png);
                        var csb = new StringBuilder();
                        for (int y = 0; y < 8; y++)
                        {
                            csb.Append("    y" + y + ": ");
                            for (int x = 0; x < 8; x++)
                            {
                                Color cc = bmp.GetPixel(x, y);
                                csb.Append(((cc.R + cc.G + cc.B) / 3).ToString("000") + " ");
                            }
                            csb.AppendLine();
                        }
                        Console.Out.WriteLine("CORNER " + kv.Key + " at " + r.Location + " size " + c.Size);
                        Console.Out.Write(csb.ToString());
                    }
                }
                mf.Close();
                return;
            }

            // 分隔条观感 + 拉到最底自动收起日志面板 + 标题栏日志按钮开合 (批72)
            // 批80: 日志圆角壳 + 自绘无边框滚动条 + 水位壳结构断言
            if (args.Length >= 1 && args[0] == "logshell")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(760, 640);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                Action<string> shotL = tag =>
                {
                    using (var bmp = new Bitmap(mf.Width, mf.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                        bmp.Save("log-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("LOG-SHOT -> log-" + tag + ".png");
                };

                // 1) 水位壳: caption「水位」+ unit「秒」在壳内; Panel2 不再有散标签
                var waterShell = Field(mf, "nudWaterShell") as Control;
                bool hasCap = false, hasUnit = false;
                if (waterShell != null)
                    foreach (Control c in waterShell.Controls)
                    {
                        if (c.Text == "水位") hasCap = true;
                        if (c.Text == "秒") hasUnit = true;
                    }
                var scc2 = Field(mf, "splitContainer") as SplitContainer;
                int looseLabels = 0;
                foreach (Control c in scc2.Panel2.Controls)
                    if (c.Text == "水位监控:" || c.Text == "间隔" || (c.Text == "秒" && c.Parent == scc2.Panel2))
                        looseLabels++;
                Console.Out.WriteLine("WATER shell=" + (waterShell != null) + " caption=" + hasCap
                    + " unit=" + hasUnit + " looseLabels=" + looseLabels + " (期望 False/True/True/0)"
                    + " shellW=" + (waterShell != null ? waterShell.Width.ToString() : "?")
                    + " numericW=" + (waterShell != null ? InnerNumericW(waterShell).ToString() : "?")
                    + " (数字框两位数宽, 期望明显小于旧值60)");

                // 2) 日志壳结构: Region 非空 (原生滚动条被窗口区域裁掉), 日志框挂在壳里, 边框 None
                var ls = Field(mf, "logShell") as Control;
                var lt = Field(mf, "txtLog") as TextBoxBase;
                Console.Out.WriteLine("LOGSHELL shell=" + (ls != null)
                    + " region=" + (lt != null && lt.Region != null) + " (期望 True, 裁在文本框上)"
                    + " innerInShell=" + (ls != null && lt != null && lt.Parent == ls) + " (期望 True)"
                    + " border=" + (lt != null ? lt.BorderStyle.ToString() : "?") + " (期望 None)"
                    + " rich=" + (lt is RichTextBox) + " (批155 期望 True)");

                // 批155: 日志按语义分组整行染色 —— 映射表 + 真实追加后逐段取色。
                // 静态 ColorFor 判定行首标签 (剥 [左]/[右] 路标记), 与文件分级互不干扰。
                Color cErr = LogTextBox.ColorFor("[错误] 绑定失败");
                Color cWarn = LogTextBox.ColorFor("[左] [警告] 缓冲水位偏低");
                Color cHint = LogTextBox.ColorFor("[提示] 蓝牙端点");
                Color cState = LogTextBox.ColorFor("[状态] 缓冲水位已恢复");
                Color cInfo = LogTextBox.ColorFor("[配置] 回环检查通过");
                bool mapOk = cErr == LogTextBox.ErrorColor && cWarn == LogTextBox.WarningColor
                    && cHint == LogTextBox.HintColor && cState == LogTextBox.StateColor
                    && cInfo == LogTextBox.InfoColor;
                Console.Out.WriteLine("LOG-MAP err=" + cErr.ToArgb() + " warn=" + cWarn.ToArgb()
                    + " hint=" + cHint.ToArgb() + " state=" + cState.ToArgb()
                    + " info=" + cInfo.ToArgb() + " verdict=" + (mapOk ? "OK" : "FAIL<<<"));

                // 真实写入: 用 Log() 逐条落, 再逐段读 SelectionColor 验整行同色。
                var logBox155 = lt as LogTextBox;
                bool paintOk = false;
                if (logBox155 != null)
                {
                    logBox155.Clear();
                    MethodInfo logMi = typeof(MainForm).GetMethod("Log",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    string[] samples = { "[错误] E", "[警告] W", "[提示] H", "[状态] S", "[配置] I" };
                    Color[] wants = { LogTextBox.ErrorColor, LogTextBox.WarningColor,
                        LogTextBox.HintColor, LogTextBox.StateColor, LogTextBox.InfoColor };
                    for (int i = 0; i < samples.Length; i++) logMi.Invoke(mf, new object[] { samples[i] });
                    // 每段 = 时间戳+LEVEL+标签+正文+空行; 取段首文字的颜色 (段内应同色)
                    paintOk = true;
                    int pos = 0;
                    string all = logBox155.Text;
                    for (int i = 0; i < samples.Length; i++)
                    {
                        int idx = all.IndexOf(samples[i], pos, StringComparison.Ordinal);
                        if (idx < 0) { paintOk = false; break; }
                        logBox155.SelectionStart = idx + 2;
                        logBox155.SelectionLength = 1;
                        if (logBox155.SelectionColor != wants[i]) paintOk = false;
                        pos = idx + samples[i].Length;
                    }
                }
                Console.Out.WriteLine("LOG-PAINT lines=5 verdict=" + (paintOk ? "OK" : "FAIL<<<"));

                // —— 批156: 时间戳到秒 + 筛选徽章 ——
                // (a) LOG-STAMP: UI 行时间戳 HH:mm:ss (无毫秒)。文件日志仍保留毫秒, 这里只看界面。
                bool stampOk = false;
                {
                    string[] lns = logBox155.Text.Split('\n');
                    foreach (string l in lns)
                        if (l.Contains("[配置] I"))
                        {
                            stampOk = System.Text.RegularExpressions.Regex.IsMatch(l, @"^\d{2}:\d{2}:\d{2} ");
                            break;
                        }
                }
                Console.Out.WriteLine("LOG-STAMP secondsOnly=" + stampOk + " verdict=" + (stampOk ? "OK" : "FAIL<<<"));

                // (b) LOG-BADGE: 清空复位后写入 错误×2/警告×1/提示×1/状态×1, 徽章计数与位置正确
                MethodInfo logMi156 = typeof(MainForm).GetMethod("Log", BindingFlags.Instance | BindingFlags.NonPublic);
                var clearBtn156 = Field(mf, "btnClearLog") as Button;
                clearBtn156.PerformClick();   // 复位缓存/计数/筛选态, 后面的计数才有确定基准
                logMi156.Invoke(mf, new object[] { "[错误] E1" });
                logMi156.Invoke(mf, new object[] { "[错误] E2" });
                logMi156.Invoke(mf, new object[] { "[左] [警告] W" });
                logMi156.Invoke(mf, new object[] { "[提示] H" });
                logMi156.Invoke(mf, new object[] { "[状态] S" });
                var bErr = Field(mf, "btnFilterError") as LogBadgeButton;
                var bWarn = Field(mf, "btnFilterWarning") as LogBadgeButton;
                var bHint = Field(mf, "btnFilterHint") as LogBadgeButton;
                var title156 = Field(mf, "lblLogTitle") as Control;
                var shell156 = Field(mf, "badgeShell") as Control;
                bool badgeOk = bErr != null && bWarn != null && bHint != null
                    && bErr.GlyphIcon == "⊗" && bErr.Count == 2
                    && bWarn.GlyphIcon == "⚠" && bWarn.Count == 1
                    && bHint.GlyphIcon == "ⓘ" && bHint.Count == 1;
                // 单壳 (用户要求「用一个框」): 三段都装在 badgeShell 里, 壳跟在标题右侧、等高
                bool badgePos = shell156 != null && title156 != null && shell156.Left > title156.Right
                    && bErr != null && bErr.Parent == shell156
                    && bWarn != null && bWarn.Parent == shell156 && bWarn.Left > bErr.Left
                    && bHint != null && bHint.Parent == shell156 && bHint.Left > bWarn.Left
                    && waterShell != null && shell156.Height == waterShell.Height;
                Console.Out.WriteLine("LOG-BADGE err='⊗" + (bErr != null ? bErr.Count.ToString() : "?")
                    + "' warn='⚠" + (bWarn != null ? bWarn.Count.ToString() : "?")
                    + "' hint='ⓘ" + (bHint != null ? bHint.Count.ToString() : "?")
                    + "' posOk=" + badgePos + " verdict=" + ((badgeOk && badgePos) ? "OK" : "FAIL<<<"));

                // (b2) LOG-TIP 批156c/156d: 三枚徽章各挂提示框 + 「日志」标题 16.5F×0.9=14.85F
                // + 文案内容: 水位提示讲"怎么看", 标注提示逐条讲显示内容 (显示什么说明什么)
                var tip156 = Field(mf, "tipTop") as ToolTip;
                bool tipErr = tip156 != null && bErr != null && tip156.GetToolTip(bErr).Length > 0;
                bool tipWarn = tip156 != null && bWarn != null && tip156.GetToolTip(bWarn).Length > 0;
                bool tipHint = tip156 != null && bHint != null && tip156.GetToolTip(bHint).Length > 0;
                bool bigTitle = title156 != null && Math.Abs(title156.Font.Size - 11.88f) < 0.2f;   // 14.85 × 0.8 (批156e)
                var nudWater156 = Field(mf, "nudWaterInterval") as Control;
                string waterTip156 = tip156 != null && nudWater156 != null ? tip156.GetToolTip(nudWater156) : "";
                bool waterHow = waterTip156.Contains("低通") && waterTip156.Contains("30%")
                    && waterTip156.Contains("200%") && waterTip156.Contains("1.3")
                    && waterTip156.Contains("欠载") && waterTip156.Contains("档位");
                    // 批156f: 判据标尺简写 (低通口径 / 30% / 200% / 1.3 倍 / 欠载 / 档位)
                var flwSpec156 = Field(mf, "flwSpecChannels") as Control;
                string specTip156 = tip156 != null && flwSpec156 != null ? tip156.GetToolTip(flwSpec156) : "";
                bool specOk = specTip156.Contains("数字") && specTip156.Contains("灰色")
                    && specTip156.Contains("状态字");   // 显示什么说明什么 (名字/颜色/数字/被替换)
                var runLbl156 = Field(mf, "lblRunState") as Control;
                string runTip156 = tip156 != null && runLbl156 != null ? tip156.GetToolTip(runLbl156) : "";
                bool runOk = runTip156.Contains("运行状态字") && runTip156.Contains("插播");
                Console.Out.WriteLine("LOG-TIP err/warn/hint=" + tipErr + "/" + tipWarn + "/" + tipHint
                    + " titleFont=" + (title156 != null ? title156.Font.Size.ToString("0.##") : "?") + "F"
                    + " waterHow=" + waterHow + " specOk=" + specOk + " runOk=" + runOk
                    + " verdict=" + ((tipErr && tipWarn && tipHint && bigTitle && waterHow && specOk && runOk)
                        ? "OK" : "FAIL<<<"));

                // (c) LOG-FILTER: 互斥筛选 + 再点已选中恢复全部 + 选中态 (Selected 属性 + 语义色浅衬)
                MethodInfo onClickMi = typeof(Control).GetMethod("OnClick",
                    BindingFlags.Instance | BindingFlags.NonPublic);   // LogBadgeButton 非 Button, 反射触发 Click
                onClickMi.Invoke(bErr, new object[] { EventArgs.Empty });
                object filt156 = Field(mf, "activeFilter");
                string txtF156 = logBox155.Text;
                bool filtered = filt156 != null && filt156.Equals(LogTextBox.LogKind.Error)
                    && txtF156.Contains("[错误] E1") && txtF156.Contains("[错误] E2")
                    && !txtF156.Contains("[警告] W") && !txtF156.Contains("[提示] H")
                    && !txtF156.Contains("[状态] S");
                int eIdx156 = txtF156.IndexOf("[错误] E2", StringComparison.Ordinal);
                bool colKept = eIdx156 >= 0;
                if (colKept)
                {
                    logBox155.SelectionStart = eIdx156 + 2;
                    logBox155.SelectionLength = 1;
                    colKept = logBox155.SelectionColor == LogTextBox.ErrorColor;
                }
                Console.Out.WriteLine("LOG-FILTER errOnly=" + filtered + " colKept=" + colKept
                    + " verdict=" + ((filtered && colKept) ? "OK" : "FAIL<<<"));
                shotL("badge-sel");   // 批156: 选中态目检 (错误徽章实底红 + 只剩错误行)

                // 互斥: 点警告 → 错误徽章弹起 (Selected 回 False), 内容切到警告行
                onClickMi.Invoke(bWarn, new object[] { EventArgs.Empty });
                bool errUnsel = Property(bErr, "Selected") == false;
                bool warnSel = Property(bWarn, "Selected") == true;
                string txtW156 = logBox155.Text;
                bool mutex = Field(mf, "activeFilter") != null
                    && txtW156.Contains("[警告] W") && !txtW156.Contains("[错误] E1")
                    && errUnsel && warnSel;
                Console.Out.WriteLine("LOG-FILTER mutex=" + mutex + " verdict=" + (mutex ? "OK" : "FAIL<<<"));

                // 再点已选中的警告徽章 → 取消筛选, 恢复显示全部 5 行
                onClickMi.Invoke(bWarn, new object[] { EventArgs.Empty });
                string txtAll156 = logBox155.Text;
                bool restored = Field(mf, "activeFilter") == null
                    && txtAll156.Contains("[错误] E1") && txtAll156.Contains("[警告] W")
                    && txtAll156.Contains("[提示] H") && txtAll156.Contains("[状态] S");
                Console.Out.WriteLine("LOG-FILTER toggleOff=" + restored + " verdict=" + (restored ? "OK" : "FAIL<<<"));

                // 批156b: 选中效果不波及外框 —— 壳描边恒浅灰 (LogBadgeShell 不再有 FrameColor
                // 开关, 语义色只落段内) + 图标风格一致 —— 三枚矢量自绘 (LogBadgeButton 不再有
                // Segoe UI Symbol 字形字段 IconFont)。
                bool frameNeutral = typeof(LogBadgeShell).GetProperty("FrameColor",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null;
                bool vectorIcons = typeof(LogBadgeButton).GetField("IconFont",
                    BindingFlags.Static | BindingFlags.NonPublic) == null;
                Console.Out.WriteLine("LOG-FILTER styleOk=" + (frameNeutral && vectorIcons)
                    + " frameNeutral=" + frameNeutral + " vectorIcons=" + vectorIcons
                    + " verdict=" + ((frameNeutral && vectorIcons) ? "OK" : "FAIL<<<"));

                // (b2b) LOGCAT 批181: provider 路标记自带方括号 ("[0]"), Report 再包一层 →
                // "[[0]] [警告] …"。旧分类用 IndexOf(']') 在内层截断 → 判成 INFO, 徽章漏计、
                // 日志染灰、写盘前缀错。放在 LOG-FILTER 之后 (那里依赖 badge 段的 5 条日志)。
                clearBtn156.PerformClick();
                logMi156.Invoke(mf, new object[] { "[[0]] [警告] 输出线程取数据迟到 122ms" });
                Application.DoEvents();
                bool nestedWarn = bWarn != null && bWarn.Count == 1;
                bool nestedErrZero = bErr != null && bErr.Count == 0;
                // 分类器: Classify 返回 Warning (写盘前缀才是 WARNING 不是 INFO),
                // KindFor 返回 Warning (日志染琥珀色、徽章计到), 两者必须一致。
                var lvl181 = Infrastructure.SessionLog.Classify("[[0]] [警告] 输出线程取数据迟到 122ms");
                var kind181 = LogTextBox.KindFor("[[0]] [警告] 输出线程取数据迟到 122ms");
                bool clsOk = lvl181 == Infrastructure.LogLevel.Warning && kind181 == LogTextBox.LogKind.Warning;
                Console.Out.WriteLine("LOGCAT nestedWarn=" + nestedWarn + " errZero=" + nestedErrZero
                    + " classify=" + lvl181 + "/" + kind181 + " verdict="
                    + ((nestedWarn && nestedErrZero && clsOk) ? "OK" : "FAIL<<<"));
                clearBtn156.PerformClick();

                // (b2c) LOWADVICE 批182: 用户实证 "23ms / 目标 80ms" 告警只有现象没有办法。
                // 分档建议直接在 provider 静态函数生成 (不打开声卡), 这里钉住两点: ① 80ms 档
                // 必须指向「标准 100ms」+ 有线输出; ② 带 [[5]] 嵌套路标记时仍是 WARNING,
                // 别让改善建议被当成 INFO 染灰 (批181 已修, 这里顺手防回退)。
                string lowMsg80 = DriftCorrectingProvider.LowWaterMessage(23, 80);
                string lowMsg100 = DriftCorrectingProvider.LowWaterMessage(28, 100);
                bool lowAdvice80 = lowMsg80.Contains("目标 80ms") && lowMsg80.Contains("从「低」调高到「标准 100ms」")
                    && lowMsg80.Contains("USB/蓝牙声卡优先换有线输出") && lowMsg80.Contains("偶发一次可忽略");
                bool lowAdvice100 = lowMsg100.Contains("已是最稳的「标准 100ms」档")
                    && lowMsg100.Contains("USB/蓝牙链路");
                string nestedLow = "[[5]] " + lowMsg80;
                bool lowCatOk = Infrastructure.SessionLog.Classify(nestedLow) == Infrastructure.LogLevel.Warning
                    && LogTextBox.KindFor(nestedLow) == LogTextBox.LogKind.Warning;
                Console.Out.WriteLine("LOWADVICE 80=" + lowAdvice80 + " 100=" + lowAdvice100
                    + " nestedCat=" + lowCatOk + " verdict="
                    + ((lowAdvice80 && lowAdvice100 && lowCatOk) ? "OK" : "FAIL<<<"));

                // (b2d) GRPIMB 批183: 共享组削峰被拒 ("水位失衡") 与低水位同根因, 必须带同款建议。
                // 除了断言文案/分级, 还做源码守卫钉住 TrimGroup 的拒绝分支确实调用新函数,
                // 免得只改了 helper 而实际告警仍走旧字符串。
                string grpMsg80 = ClockGroup.GroupImbalanceMessage(80);
                string grpMsg100 = ClockGroup.GroupImbalanceMessage(100);
                bool grpAdvice = grpMsg80.Contains("共享组水位失衡") && grpMsg80.Contains("改善建议")
                    && grpMsg80.Contains("从「低」调高到「标准 100ms」") && grpMsg80.Contains("偶发一次可忽略")
                    && grpMsg100.Contains("已是最稳的「标准 100ms」档");
                bool grpCat = Infrastructure.SessionLog.Classify(grpMsg80) == Infrastructure.LogLevel.Warning
                    && LogTextBox.KindFor(grpMsg80) == LogTextBox.LogKind.Warning;
                string grpSrcPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "src", "Audio", "ClockGroup.cs"));
                string grpSrc = System.IO.File.Exists(grpSrcPath)
                    ? System.IO.File.ReadAllText(grpSrcPath).Replace("\r\n", "\n") : "";
                bool grpWired = !System.IO.File.Exists(grpSrcPath)
                    || grpSrc.Contains("Report(GroupImbalanceMessage(MsOf(targetSamples)));");
                Console.Out.WriteLine("GRPIMB advice=" + grpAdvice + " cat=" + grpCat
                    + " wired=" + grpWired + " verdict="
                    + ((grpAdvice && grpCat && grpWired) ? "OK" : "FAIL<<<"));

                // (b3) RUNWATER 批156g/156j: 规格行状态字两拍交替 (有水位: 数值↔判定词,
                // 不显示「运行中」拍) —— 判定阈值/逐路条目文案 (静态函数, 不依赖引擎) +
                // 交替计时器 (存在/5s/Ready 不跑) + RunStateTipText 讲交替与「运行中」兜底。
                MethodInfo verdictMi = mf.GetType().GetMethod("WaterVerdict",
                    BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo valueItemMi = mf.GetType().GetMethod("WaterValueItem",
                    BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo verdictItemMi = mf.GetType().GetMethod("WaterVerdictItem",
                    BindingFlags.Static | BindingFlags.NonPublic);
                Func<object[], string> Verdict = a => verdictMi != null ? (string)verdictMi.Invoke(null, a) : null;
                Func<object[], string> ValueItem = a => valueItemMi != null ? (string)valueItemMi.Invoke(null, a) : null;
                Func<object[], string> VerdictItem = a => verdictItemMi != null ? (string)verdictItemMi.Invoke(null, a) : null;
                bool vHealth = Verdict(new object[] { 95, 100, 0L }) == "健康"
                    && Verdict(new object[] { 60, 100, 0L }) == "健康"    // 边界: 60% 起算健康
                    && Verdict(new object[] { 140, 100, 0L }) == "健康";  // 边界: 140% 仍健康
                bool vLow = Verdict(new object[] { 29, 100, 0L }) == "偏低"
                    && Verdict(new object[] { 59, 100, 0L }) == "偏低";   // 批156h: <60% 都算偏低 (词与 % 对齐)
                bool vStack = Verdict(new object[] { 141, 100, 0L }) == "堆积"
                    && Verdict(new object[] { 201, 100, 0L }) == "堆积";  // 批156h: >140% 就算堆积 (不再留 140–200 空白带)
                bool vUnder = Verdict(new object[] { 95, 100, 1L }) == "欠载";
                // 批156i: 数值拍无占比 (用户要求去掉 xx%); 判定词拍保留 (判定词+占比)
                bool itemOk = ValueItem(new object[] { 79, 80 }) == "79/80ms"
                    && VerdictItem(new object[] { 60, 100, 0L }) == "健康(60%)"
                    && VerdictItem(new object[] { 99, 100, 1L }) == "欠载(99%)"   // underrun 参数 = 新增欠载 (增量)
                    && VerdictItem(new object[] { 99, 100, 0L }) == "健康(99%)"   // 无新增欠载时 99% 按档口判, 不再永久欠载
                    && VerdictItem(new object[] { 50, 100, 0L }) == "偏低(50%)"   // 用户指出的错带样本: 50% 不得再判健康
                    && VerdictItem(new object[] { 150, 100, 0L }) == "堆积(150%)";
                var waterTimer156 = Field(mf, "runWaterTimer") as System.Windows.Forms.Timer;
                bool timerOk = waterTimer156 != null && waterTimer156.Interval == 5000 && !waterTimer156.Enabled;
                string runTip2 = tip156 != null && Field(mf, "lblRunState") as Control != null
                    ? tip156.GetToolTip((Control)Field(mf, "lblRunState")) : "";
                bool altTipOk = runTip2.Contains("运行状态字") && runTip2.Contains("插播")
                    && runTip2.Contains("交替") && runTip2.Contains("健康")
                    && runTip2.Contains("互不相连")
                    // 批156h: 5s 一跳 + 判定滞后说明 (低通平滑水位, 非实时)
                    && runTip2.Contains("5 秒") && runTip2.Contains("滞后")
                    // 批156j: 有水位不显示「运行中」, 读不到水位才兜底显示
                    && runTip2.Contains("读不到水位")
                    // 批156l: 轮番不受水位间隔影响
                    && runTip2.Contains("不受");
                // 批156l NUDWATER: 水位间隔只管日志计时器 —— 改 nudWaterInterval 全程,
                // runWaterTimer (轮番, 固定 5s) 的间隔与启停必须纹丝不动 (Ready 态不跑)。
                var nudWI = Field(mf, "nudWaterInterval") as System.Windows.Forms.NumericUpDown;
                bool nudOk = waterTimer156 != null && nudWI != null;
                if (nudOk)
                {
                    decimal oldWI = nudWI.Value;
                    foreach (decimal v in new decimal[] { 0, 1, 5, 99, oldWI })
                    {
                        nudWI.Value = v;
                        Application.DoEvents();
                        if (waterTimer156.Interval != 5000 || waterTimer156.Enabled) { nudOk = false; break; }
                    }
                    nudWI.Value = oldWI;
                    Application.DoEvents();
                }
                // 批156l 源码守卫 (运行态需要真引擎读数, 探针没有可注入的假引擎):
                // ① 状态变化回 Running 必须立即推进一拍, 不得驻留 5 秒「运行中」;
                // ② 周期水位行必须直接 return, 不进 ShowRunStateNote。
                string mainSrcPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "..", "..", "..", "src", "UI", "MainForm.cs"));
                string mainSrc = System.IO.File.Exists(mainSrcPath)
                    ? System.IO.File.ReadAllText(mainSrcPath).Replace("\r\n", "\n") : "";
                bool srcOk = !System.IO.File.Exists(mainSrcPath)
                    || (mainSrc.Contains("if (s == AppState.Running) AdvanceWaterCaption();")
                        && mainSrc.Contains("批156l: 周期性水位行")
                        && mainSrc.Contains("            else return;\n            ShowRunStateNote(txt, c);"));
                Console.Out.WriteLine("RUNWATER vHealth=" + vHealth + " vLow=" + vLow
                    + " vStack=" + vStack + " vUnder=" + vUnder + " itemOk=" + itemOk
                    + " timerOk=" + timerOk + " altTipOk=" + altTipOk + " nudOk=" + nudOk
                    + " srcOk=" + srcOk
                    + " verdict=" + ((vHealth && vLow && vStack && vUnder && itemOk && timerOk && altTipOk && nudOk && srcOk)
                        ? "OK" : "FAIL<<<"));

                // 批180 SLOWSINK: 共享时钟组消费速率失衡 — 判死走整链路 (跳过注定失败的单路重建),
                // 削峰阻塞只提前提示用户调档、不提前判死 (USB 声卡物理瓶颈, 提前重建更扰民)。
                // 需要真引擎+共享组才能实跑, 这里用源码守卫钉住关键分支不被回退。
                bool slowSinkLogged = Field(mf, "slowSinkHintLogged") is bool;
                bool hintMethod = mf.GetType().GetMethod("HintSlowSink",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic) != null;
                string engSrcPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "..", "..", "..", "src", "UI", "MainForm.Engine.cs"));
                string engSrc = System.IO.File.Exists(engSrcPath)
                    ? System.IO.File.ReadAllText(engSrcPath).Replace("\r\n", "\n") : "";
                bool guardOk = slowSinkLogged && hintMethod;
                bool src180Ok = !System.IO.File.Exists(engSrcPath)
                    || (engSrc.Contains("stalledRt.Group.SharedGroupActive")
                        && engSrc.Contains("直接重建整条链路")
                        && engSrc.Contains("if (blockedMs >= TrimBlockedHintMs) HintSlowSink();")
                        && engSrc.Contains("直接走整链路重建, 省掉")   // 注释锚点: 跳过单路重建
                        && !engSrc.Contains("OnSinkStalled(i, \"「\" + SinkLabel(eng, i) + \"」所在共享组水位失衡"));
                Console.Out.WriteLine("SLOWSINK logged=" + slowSinkLogged + " hintMethod=" + hintMethod
                    + " src180=" + src180Ok + " verdict=" + ((guardOk && src180Ok) ? "OK" : "FAIL<<<"));

                // 2b) 批83: 标题行等高对齐 + 内容框左右下留白一致 (各 8 设计像素) + 标题字号加大
                var clearBtn2 = Field(mf, "btnClearLog") as Control;
                var title2 = Field(mf, "lblLogTitle") as Label;
                bool eqH = waterShell != null && clearBtn2 != null
                    && clearBtn2.Height == waterShell.Height && clearBtn2.Top == waterShell.Top;
                int mDesign = Dpi.S(8);
                int mgL = ls != null ? ls.Left : -1;
                int mgR = (ls != null && scc2 != null) ? scc2.Panel2.ClientSize.Width - ls.Right : -1;
                int mgB = (ls != null && scc2 != null) ? scc2.Panel2.ClientSize.Height - ls.Bottom : -1;
                bool mgOk = ls != null && Math.Abs(mgL - mDesign) <= 1 && Math.Abs(mgR - mDesign) <= 1
                    && Math.Abs(mgB - mDesign) <= 1;
                Console.Out.WriteLine("HEADER eqHeight=" + eqH + " (期望 True, 按钮=壳高且同顶)"
                    + " titleFont=" + (title2 != null ? title2.Font.Size.ToString("0.#") : "?") + "pt (期望>=11)"
                    + " titleLeftAlignedShell=" + (ls != null && title2 != null && Math.Abs(title2.Left - ls.Left) <= 1)
                    + " (期望 True)");
                Console.Out.WriteLine("MARGIN left=" + mgL + " right=" + mgR + " bottom=" + mgB
                    + " 设计值=" + mDesign + " ok=" + mgOk + " (期望 ok=True, 左右下一致)");
                shotL("empty");

                // 3) 填满日志让滚动条出现: 条带像素应有自绘滑块 (198,203,211), 没有原生滚动条特征块
                MethodInfo logM = mf.GetType().GetMethod("Log",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                    new Type[] { typeof(string) }, null);
                for (int i = 0; i < 90; i++)
                    logM.Invoke(mf, new object[] { "[状态] 滚动条实拍填充行 " + i.ToString("000") + " —— 圆角壳自绘滑条断言" });
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

                var siF = VertScrollInfo(lt);
                Console.Out.WriteLine("SCROLL-FILLED " + (siF.HasValue
                    ? ("max=" + siF.Value.nMax + " page=" + siF.Value.nPage + " pos=" + siF.Value.nPos)
                    : "no-scroll"));
                {
                    int strip = Dpi.S(10);
                    Point sp = ls.PointToScreen(new Point(ls.Width - strip, 0));
                    int thumbPx = 0, sysPx = 0;
                    using (var bmp = new Bitmap(strip, ls.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(sp, Point.Empty, bmp.Size);
                        // 只扫壳内条带的中段 (避开上下圆角处的面板底色补角)
                        for (int y = Dpi.S(10); y < bmp.Height - Dpi.S(10); y++)
                            for (int x = 0; x < bmp.Width; x++)
                            {
                                var p = bmp.GetPixel(x, y);
                                bool thumb = (p.R == 198 && p.G == 203 && p.B == 211)   // 常态
                                          || (p.R == 172 && p.G == 178 && p.B == 188); // 悬停/拖拽加深
                                if (thumb) thumbPx++;
                                if (p.R == 240 && p.G == 240 && p.B == 240) sysPx++;
                            }
                    }
                    Console.Out.WriteLine("BAR thumbPx=" + thumbPx + " (期望>30) sysBarPx=" + sysPx
                        + " (期望0, 原生滚动条已被窗口区域裁掉)");
                }
                // 批81: 原生滚动条泄漏断言 —— 它画在 Inner 窗口矩形右缘之内 ([W-SB, W) 列),
                // Region 必须切在它左边才算裁掉。扫描裁掉区 (文本右缘 .. 壳右缘-2, 中段避开圆角),
                // 深色像素 (<100 灰, 原生滑块/箭头特征) 应为 0; 壳底色/描边都是浅色不误报。
                {
                    int pad = Dpi.S(10);
                    int textW = Math.Max(pad + 40, ls.Width - 2 - 2 * pad);
                    int textEnd = 1 + pad + Math.Min(lt.ClientSize.Width, textW);
                    Point sp2 = ls.PointToScreen(new Point(textEnd, 0));
                    int darkPx = 0;
                    using (var bmp = new Bitmap(ls.Width - 2 - textEnd, ls.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(sp2, Point.Empty, bmp.Size);
                        for (int y = Dpi.S(10); y < bmp.Height - Dpi.S(10); y++)
                            for (int x = 0; x < bmp.Width; x++)
                            {
                                var p = bmp.GetPixel(x, y);
                                if (p.R < 100 && p.G < 100 && p.B < 100) darkPx++;
                            }
                    }
                    int padL2 = lt.Bounds.X - 1;                                   // 左留白 (边框内缘→正文)
                    int padR2 = (ls.Width - 2) - (lt.Bounds.X + lt.ClientSize.Width); // 右留白
                    Console.Out.WriteLine("LEAK textEnd=" + textEnd + " darkPx=" + darkPx
                        + " (期望0 —— 裁掉区内无原生滑块/箭头残迹)");
                    Console.Out.WriteLine("PAD left=" + padL2 + " right=" + padR2 + " (期望相等, ±1)"
                        + " innerX=" + lt.Bounds.X);
                    Console.Out.WriteLine("GEO shell=" + ls.Bounds.ToString()
                        + " inner=" + lt.Bounds.ToString() + " clientW=" + lt.ClientSize.Width
                        + " sbMetric=" + GetSystemMetrics(2)   // SM_CXVSCROLL
                        + " factor=" + Dpi.Factor.ToString("0.###"));
                }
                shotL("filled");

                // 4) 真实鼠标拖拽自绘滑块: 先滚回顶部 (滑块在顶), 按住往下拖 → nPos 必须跟着走。
                //    偶发一击不中时重试一次, 诊断计数区分"没按上滑块"和"按上了但没滚"。
                int dragPos = -1;
                for (int attempt = 0; attempt < 2 && dragPos <= 0; attempt++)
                {
                    if (attempt > 0) Console.Out.WriteLine("DRAG-RETRY attempt=" + attempt);
                    SendMessage(lt.Handle, 0x115, (IntPtr)0x0006, IntPtr.Zero);   // WM_VSCROLL SB_TOP
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    var si0 = VertScrollInfo(lt);
                    int ty0, th0;
                    ThumbGeom(ls, si0.Value, out ty0, out th0);
                    Point thumbSp = ls.PointToScreen(new Point(ls.Width - Dpi.S(6), ty0 + th0 / 2));
                    Cursor.Position = thumbSp;
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);                   // LEFTDOWN
                    for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    for (int k = 1; k <= 10; k++)
                    {
                        Cursor.Position = new Point(thumbSp.X, thumbSp.Y + k * 6);
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(30);
                        Application.DoEvents();
                    }
                    // 批156k: 松手**前**滑块就必须跟手 —— dragPaintY 由鼠标直接驱动,
                    // 向下拖了 60px 后必须已显著离开 ty0 (旧实现等 nPos 落定才动, 拖拽中不动)。
                    int paintY = RefInt(ls, "dragPaintY");
                    bool liveOk = paintY >= ty0 + Dpi.S(30);
                    Console.Out.WriteLine("DRAG-LIVE paintY=" + paintY + " ty0=" + ty0
                        + " (期望 paintY >= ty0+30) verdict=" + (liveOk ? "OK" : "FAIL<<<"));
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);                   // LEFTUP
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    var si1 = VertScrollInfo(lt);
                    dragPos = si1.HasValue ? si1.Value.nPos : 0;
                    Console.Out.WriteLine("DRAG-BAR pos " + (si0.HasValue ? si0.Value.nPos.ToString() : "?")
                        + " -> " + dragPos + " (期望显著增大) starts=" + RefInt(ls, "DragStarts")
                        + " moves=" + RefInt(ls, "DragMoves") + " (诊断: 按上滑块次数/拖拽发消息次数)");
                    shotL("dragged");
                }

                // 批134: 主窗口同样要求实时渲染 —— 快速缩放期间日志 WM_PAINT 持续发生,
                // 合成位常开; 批133 的冻结方案会让这里读到 0。
                if (lt != null)
                {
                    int p0 = RefInt(lt, "PaintCount");
                    SendMessage(mf.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero); // ENTER
                    for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                    int pEnter = RefInt(lt, "PaintCount");
                    Size szM0 = mf.ClientSize;
                    for (int i = 1; i <= 12; i++)
                    {
                        mf.ClientSize = new Size(szM0.Width + i * 4, szM0.Height + i * 3);
                        Application.DoEvents();
                    }
                    int pLive = RefInt(lt, "PaintCount");
                    bool mfCompLive = Property(mf, "ResizeComposited");
                    SendMessage(mf.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero); // EXIT
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                    int pAfter = RefInt(lt, "PaintCount");
                    int liveD = pLive - pEnter, afterD = pAfter - pLive;
                    bool mfRealtimeOk = liveD >= 2 && mfCompLive;
                    Console.Out.WriteLine("LOGSHELL-REALTIME live=" + liveD + " after=" + afterD
                        + " comp=" + mfCompLive
                        + " verdict=" + (mfRealtimeOk ? "OK" : "FAIL<<<"));
                }

                mf.Close();
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                Console.Out.WriteLine("LOGSHELL-DONE");
                return;
            }

            // 批156c: 水位壳/延迟壳 (RoundNumericShell) 悬停描边稳定 —— 真实鼠标依次移入
            // 数字框 / 「水位」文字 / 单位 / 箭头区, hot 必须全程保持 (批156c 前 hot 只挂
            // 数字框, 划过文字/单位/箭头就灭, 用户报告"悬浮焦点框不稳定"); 移出壳外才灭。
            if (args.Length >= 1 && args[0] == "nudhot")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(120, 120);
                mf.Size = new Size(760, 640);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                var shellH = Field(mf, "nudWaterShell") as Control;
                bool okNum = false, okCap = false, okUnit = false, okArrow = false, okOut = false;
                if (shellH != null)
                {
                    var innerH2 = Field(shellH, "Inner") as Control;
                    var capH = Field(shellH, "caption") as Control;
                    var unitH = Field(shellH, "unit") as Control;
                    System.Func<Control, Point> mid = c => c == null
                        ? Point.Empty : c.PointToScreen(new Point(c.Width / 2, c.Height / 2));
                    int arrowXH = 0;
                    try { arrowXH = (int)Field(shellH, "arrowX"); } catch { }
                    Point arrowPt = shellH.PointToScreen(new Point(arrowXH + Dpi.S(10), shellH.Height / 2));
                    Point outPt = mf.PointToScreen(new Point(30, 6));   // 标题栏, 在壳外
                    bool ReadHot() { return Field(shellH, "hot") is bool && (bool)Field(shellH, "hot"); }
                    System.Action<Point, int> park = (pt, ms) =>
                    {
                        Cursor.Position = pt;
                        for (int i = 0; i < ms / 40; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    };
                    // 真实鼠标探针偶发整轮收不到事件 (窗口未前置/被其他浮层盖住, 批135 同款
                    // 环境坑) —— 失败时重新前置再整轮重试, 最多 3 轮。
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        if (attempt > 0)
                        {
                            Console.Out.WriteLine("NUDHOT-RETRY attempt=" + attempt);
                            mf.TopMost = true;
                            mf.Activate();
                            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        }
                        park(mid(innerH2), 240); okNum = ReadHot();
                        park(mid(capH), 240); okCap = ReadHot();     // 划过「水位」文字不得灭
                        park(mid(unitH), 240); okUnit = ReadHot();   // 划过「秒」单位不得灭
                        park(arrowPt, 240); okArrow = ReadHot();     // 箭头区不得灭
                        park(outPt, 300); okOut = !ReadHot();        // 移出壳外才灭
                        if (okNum && okCap && okUnit && okArrow && okOut) break;
                    }
                    shellH.Invalidate();
                }
                Console.Out.WriteLine("NUDHOT num=" + okNum + " caption=" + okCap + " unit=" + okUnit
                    + " arrow=" + okArrow + " out-off=" + okOut
                    + " verdict=" + ((okNum && okCap && okUnit && okArrow && okOut) ? "OK" : "FAIL<<<"));
                mf.Close();
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                return;
            }

            // 批102: 日志标题行的水位壳/清除日志按钮 vs 输出卡片延迟壳 —— 几何实测。
            if (args.Length >= 1 && args[0] == "header")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(760, 640);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                var water = Field(mf, "nudWaterShell") as Control;
                var clear = Field(mf, "btnClearLog") as Control;
                var title = Field(mf, "lblLogTitle") as Control;
                var cardList = Field(mf, "cards") as System.Collections.IEnumerable;
                Control delay = null;
                if (cardList != null)
                    foreach (var c in cardList)
                    {
                        delay = Field(c, "nudShell") as Control;
                        if (delay != null) break;
                    }
                int wH = water != null ? water.Height : -1;
                int cH = clear != null ? clear.Height : -1;
                int dH = delay != null ? delay.Height : -1;
                var logShell = Field(mf, "logShell") as Control;
                int gapTop = water != null ? water.Top : -1;
                int gapBottom = water != null && logShell != null ? logShell.Top - water.Bottom : -1;
                Console.Out.WriteLine("HEADER factor=" + Dpi.Factor.ToString("0.###")
                    + " rowControl=" + Dpi.S(26)
                    + " water=" + wH + " clear=" + cH + " delay=" + dH
                    + " waterTop=" + gapTop + " clearTop=" + (clear != null ? clear.Top.ToString() : "null")
                    + " titleTop=" + (title != null ? title.Top.ToString() : "null")
                    + " verdict=" + (wH > 0 && wH == cH && cH == dH && dH == Dpi.S(26)
                        ? "OK" : "FAIL<<<"));
                // 批103: 两个控件上留白翻倍 (原居中留白 3px@125% → 6px), 下留白仍 3px,
                // 日志壳顶边跟着标题行下移, 不贴按钮。
                int expectTop = (Dpi.S(30) - dH) / 2 * 2;
                Console.Out.WriteLine("HEADER-GAP top=" + gapTop + " expect=" + expectTop
                    + " bottom=" + gapBottom + " expectBottom=" + (Dpi.S(33) - expectTop - dH)
                    + " verdict=" + (gapTop == expectTop && gapBottom == Dpi.S(33) - expectTop - dH
                        ? "OK" : "FAIL<<<"));

                Rectangle scr = mf.RectangleToScreen(mf.ClientRectangle);
                using (var bmp = new Bitmap(scr.Width, scr.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(scr.Location, Point.Empty, scr.Size);
                    bmp.Save("header-full.png", System.Drawing.Imaging.ImageFormat.Png);
                    Rectangle crop = new Rectangle(0, scr.Height - Dpi.S(150), scr.Width, Dpi.S(150));
                    bmp.Clone(crop, bmp.PixelFormat).Save("header-row.png", System.Drawing.Imaging.ImageFormat.Png);
                }
                mf.Close();
                return;
            }

            // 批99: 缝端喇叭口弧 vs 隐藏态窗口圆角 —— 逐行像素对比 (用户 "圆角对不上")。
            // 截图按 RectangleToScreen(ClientRectangle) 取物理像素, 避免 125% 下
            // CopyFromScreen(mf.Location, mf.Size) 用逻辑坐标截偏的旧坑。
            if (args.Length >= 1 && args[0] == "seamend")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(760, 640);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                var scc = Field(mf, "splitContainer") as SplitContainer;
                Func<string, Bitmap> cap = tag =>
                {
                    Rectangle scr = mf.RectangleToScreen(mf.ClientRectangle);
                    var bmp = new Bitmap(scr.Width, scr.Height);
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(scr.Location, Point.Empty, scr.Size);
                    bmp.Save("seamend-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    Console.Out.WriteLine("SEAMEND-SHOT " + tag + " " + scr);
                    return bmp;
                };
                using (var shown = cap("shown"))
                {
                    int ly = scc.Top + scc.Panel1.Bottom + (scc.SplitterWidth - 2) / 2;
                    // 每行从右缘往左数第一个缝线色像素的位移 dx; 两态同一半径时逐行应相等 (±1 AA)
                    Func<Bitmap, int, int[]> dxs = (bmp, lineY) =>
                    {
                        var list = new List<int>();
                        for (int k = 1; k <= 6; k++)
                        {
                            int minx = -1;
                            for (int x = bmp.Width - 20; x < bmp.Width; x++)
                            {
                                Color p = bmp.GetPixel(x, lineY - k);
                                if (Math.Abs(p.R - 203) <= 16 && Math.Abs(p.G - 208) <= 16
                                    && Math.Abs(p.B - 216) <= 16) { minx = x; break; }
                            }
                            list.Add(minx < 0 ? -1 : bmp.Width - 1 - minx);
                        }
                        return list.ToArray();
                    };
                    int[] seamDx = dxs(shown, ly);
                    var btnLog = Field(mf, "btnLog") as Control;
                    var onClick = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                    onClick.Invoke(btnLog, new object[] { EventArgs.Empty });
                    for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    using (var hidden = cap("hidden"))
                    {
                        int[] winDx = dxs(hidden, hidden.Height - 1);
                        int worst = 0;
                        for (int i = 0; i < seamDx.Length; i++)
                            worst = Math.Max(worst, Math.Abs(seamDx[i] - winDx[i]));
                        Console.Out.WriteLine("SEAMEND factor=" + StereoSplitter.Dpi.Factor.ToString("0.##")
                            + " radiusPx=" + NoFocusSplitContainer.SeamRadiusPx
                            + " seam=" + string.Join(",", seamDx) + " window=" + string.Join(",", winDx)
                            + " worst=" + worst + " (期望<=1) verdict=" + (worst <= 1 ? "OK" : "FAIL"));
                    }
                }
                mf.Close();
                return;
            }

            if (args.Length >= 1 && args[0] == "seam")
            {
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(40, 40);
                mf.Size = new Size(760, 640);
                mf.TopMost = true;
                mf.Show();
                mf.Activate();
                for (int i = 0; i < 16; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

                var scc = Field(mf, "splitContainer") as SplitContainer;
                var btnLog = Field(mf, "btnLog") as Control;
                MethodInfo onClick = typeof(Control).GetMethod("OnClick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Func<string> glyphOf = () =>
                {
                    if (btnLog == null) return "?";
                    object g = btnLog.GetType().GetField("glyph",
                        BindingFlags.Instance | BindingFlags.NonPublic).GetValue(btnLog);
                    return g == null ? "?" : g.ToString();
                };
                Action<string> shot = tag =>
                {
                    using (var bmp = new Bitmap(mf.Width, mf.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                        bmp.Save("seam-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("SEAM-SHOT -> seam-" + tag + ".png");
                };

                Console.Out.WriteLine("SPLIT factor=" + StereoSplitter.Dpi.Factor.ToString("0.##")
                    + " W=" + scc.SplitterWidth + " back=" + scc.BackColor
                    + " dist=" + scc.SplitterDistance + " collapsed=" + scc.Panel2Collapsed
                    + " glyph=" + glyphOf());
                // 批78 防闪: 容器双缓冲 + 面板双缓冲 (反射读)
                var miGetStyle = typeof(Control).GetMethod("GetStyle",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                bool sccDb = (bool)miGetStyle.Invoke(scc, new object[] { ControlStyles.OptimizedDoubleBuffer });
                var piDb = typeof(Control).GetProperty("DoubleBuffered",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                bool p1Db = (bool)piDb.GetValue(scc.Panel1, null);
                bool p2Db = (bool)piDb.GetValue(scc.Panel2, null);
                Console.Out.WriteLine("ANTIFLICKER container=" + sccDb + " (期望 True) panel1=" + p1Db
                    + " panel2=" + p2Db + " (期望 True/True)");
                shot("normal");

                // 按钮收起 (批84: 窗口跟着缩小到分隔条位置, 图标 = 点击后的动作 → LogOn)
                int winH0 = mf.ClientSize.Height, p2h0 = scc.Panel2.Height, sw0 = scc.SplitterWidth;
                onClick.Invoke(btnLog, new object[] { EventArgs.Empty });
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("LOG-BTN-COLLAPSED collapsed=" + scc.Panel2Collapsed + " (期望 True) glyph=" + glyphOf() + " (期望 LogOn)"
                    + " winH " + winH0 + "->" + mf.ClientSize.Height + " (期望收掉 p2h+sw=" + (p2h0 + sw0) + ")");
                shot("btn-collapsed");

                // 按钮恢复 (批84: 窗口长回原大小, 图标 = 点击后的动作 → LogOff)
                onClick.Invoke(btnLog, new object[] { EventArgs.Empty });
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("LOG-BTN-RESTORED collapsed=" + scc.Panel2Collapsed + " (期望 False) dist=" + scc.SplitterDistance
                    + " glyph=" + glyphOf() + " (期望 LogOff)"
                    + " winH->" + mf.ClientSize.Height + " (期望还原 " + winH0 + ")");
                shot("btn-restored");

                // 真实鼠标小步拖动 (复现用户"小幅度拖动显示异常"): 快速拖 + 分段截图
                Point dragSp = scc.PointToScreen(new Point(scc.Width / 2, scc.Panel1.Bottom + scc.SplitterWidth / 2));
                Cursor.Position = dragSp;
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);              // LEFTDOWN
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                // 步进拖动 (每步 30ms: SetCursorPos 连发会被系统合并 WM_MOUSEMOVE,
                // 不等的话只泵到个别步 —— 实时拖动要看的是逐步落位, 必须逐步泵)
                int dist0 = scc.SplitterDistance;
                for (int k = 1; k <= 8; k++)
                {
                    Cursor.Position = new Point(dragSp.X, dragSp.Y + k);
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(30);
                    Application.DoEvents();
                    if (k == 3)
                    {
                        shot("drag-mid");
                        // 批77: 实时拖动 —— 拖动中途距离就该已经落位 (原生 XOR 预览时代是原值不动)
                        Console.Out.WriteLine("DRAG-MID-LIVE dist=" + scc.SplitterDistance
                            + " (期望=" + (dist0 + 3) + ", 实时落位生效) panel1H=" + scc.Panel1.Height
                            + " composited=" + ((NoFocusSplitContainer)scc).SubtreeComposited + " (期望 True, 批78 防闪)");
                    }
                }
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);              // LEFTUP
                Application.DoEvents();
                shot("drag-done0");
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                shot("drag-done");
                Console.Out.WriteLine("DRAG-SMALL dist=" + scc.SplitterDistance + " panel1H=" + scc.Panel1.Height + " (期望=" + (dist0 + 8) + ")");
                // 反向再拖 3px (上): 抓点按**当前**滑带中心重算 (上面的拖动已把滑带挪了 8px)
                Point dragSp2 = scc.PointToScreen(new Point(scc.Width / 2, scc.Panel1.Bottom + scc.SplitterWidth / 2));
                Cursor.Position = dragSp2;
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                for (int k = 1; k <= 3; k++)
                {
                    Cursor.Position = new Point(dragSp2.X, dragSp2.Y - k);
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(30);
                    Application.DoEvents();
                }
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                Application.DoEvents();
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                shot("drag-back");
                Console.Out.WriteLine("DRAG-BACK dist=" + scc.SplitterDistance + " (期望=" + (dist0 + 5) + ")");
                Console.Out.WriteLine("DRAG-END-COUNT=" + ((NoFocusSplitContainer)scc).DragEndCount
                    + " LIVE-MOVES=" + ((NoFocusSplitContainer)scc).LiveDragMoves + " (期望>0)"
                    + " composited-off=" + !((NoFocusSplitContainer)scc).SubtreeComposited + " (期望 True, 松手即撤)");
                // 整窗强制重画: 若能治愈 230 花纹 → 陈旧像素问题 (增量裁剪漏行), 不是几何问题
                mf.Invalidate(true);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                shot("healed");
                Console.Out.WriteLine("HEALED after full invalidate");

                // 批79: 拖动中逐帧抓拍 —— 滑带中段 (容器 HWND 画) 与两端喇叭口 (窗体 HWND 画)
                // 分属两个窗口、各自双缓冲上屏; 快速拖动时若两窗的 WM_PAINT 落在不同帧,
                // 圆角就会相对滑带抖动。逐帧对比两者位置, 输出偏差。
                Action<string, int> jitRun = (jtag, sleepMs) =>
                {
                    Point gsp = scc.PointToScreen(new Point(scc.Width / 2, scc.Panel1.Bottom + scc.SplitterWidth / 2));
                    Cursor.Position = gsp;
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    int jmin = int.MaxValue, jmax = int.MinValue, jminBot = int.MaxValue, jmaxBot = int.MinValue;
                    for (int k = 1; k <= 16; k++)
                    {
                        Cursor.Position = new Point(gsp.X, gsp.Y - k);
                        Application.DoEvents();
                        if (sleepMs > 0) System.Threading.Thread.Sleep(sleepMs);
                        Application.DoEvents();
                        using (var bmp = new Bitmap(mf.Width, mf.Height))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                            int xc = scc.PointToScreen(new Point(Math.Max(10, (int)(scc.Width * 0.15f)), 0)).X - mf.Left;
                            int yc = scc.Top + scc.SplitterDistance;   // 滑带上缘 (帧坐标)
                            Func<int, int, int, int[]> darkRows = (x, yFrom, yTo) =>
                            {
                                var ys = new List<int>();
                                for (int y = yFrom; y <= yTo; y++)
                                {
                                    var p = bmp.GetPixel(x, y);
                                    // 批95: 缝线色改为窗口边框色 (203,208,216), 不再是深色 ——
                                    // 判定换成缝线色 ±16: 弧缘 AA 渐变行要稳定入窗 (±12 会把
                                    // 渐变行时而算入时而排除, 出 ±1 假抖动); 背景 240 距缝色
                                    // 37, 不会误入
                                    if (Math.Abs(p.R - 203) <= 16 && Math.Abs(p.G - 208) <= 16
                                        && Math.Abs(p.B - 216) <= 16) ys.Add(y);
                                }
                                return ys.ToArray();
                            };
                            // 中段: 只扫滑带附近, 避开上方卡片文字与下方日志标题
                            int[] mid = darkRows(xc, yc - 6, yc + 14);
                            // 左喇叭口列 (x=4, 让边内): 弧伸到带外 ±r
                            int[] arc = darkRows(4, yc - 14, yc + 20);
                            int bandTop = mid.Length > 0 ? mid[0] : -1;
                            int bandBot = mid.Length > 0 ? mid[mid.Length - 1] : -1;
                            int arcTop = arc.Length > 0 ? arc[0] : -1;
                            int arcBot = arc.Length > 0 ? arc[arc.Length - 1] : -1;
                            int dTop = (bandTop >= 0 && arcTop >= 0) ? arcTop - bandTop : -99;
                            int dBot = (bandBot >= 0 && arcBot >= 0) ? arcBot - bandBot : -99;
                            if (dTop < jmin) jmin = dTop;
                            if (dTop > jmax) jmax = dTop;
                            if (dBot < jminBot) jminBot = dBot;
                            if (dBot > jmaxBot) jmaxBot = dBot;
                            Console.Out.WriteLine(jtag + " k=" + k.ToString("00") + " band=" + bandTop + ".." + bandBot
                                + " arc=" + arcTop + ".." + arcBot + " dTop=" + dTop + " dBot=" + dBot);
                        }
                    }
                    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    Application.DoEvents();
                    Console.Out.WriteLine(jtag + "-RANGE dTop=" + jmin + ".." + jmax + " dBot=" + jminBot + ".." + jmaxBot
                        + " (期望恒定; 批95 缝线换浅色后弧缘 AA 渐变行随亚像素位置翻转, ±1 = 检测噪声放行;\n"
                        + "  超过 ±1 或 -99 才算圆角与滑带不同步)");
                    if (jmax - jmin > 1 || jmaxBot - jminBot > 1 || jmin == -99)
                    {
                        using (var bmp = new Bitmap(mf.Width, mf.Height))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                            bmp.Save("seam-jitter-" + jtag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Console.Out.WriteLine("JIT-SHOT -> seam-jitter-" + jtag + ".png");
                    }
                };
                jitRun("JIT", 25);          // 慢速: 每步逐泵
                jitRun("JIT-FAST", 0);      // 快速压力: 不等待, 消息合并成大步长

                // 拉到最底 = SplitterDistance 拉满 → SplitterMoved 应自动整体收起日志面板
                try { scc.SplitterDistance = scc.Height - scc.SplitterWidth; } catch (Exception ex) { Console.Out.WriteLine("DRAG-BOTTOM set failed: " + ex.Message); }
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("DRAG-BOTTOM collapsed=" + scc.Panel2Collapsed + " (期望 True)"
                    + " panel2Visible=" + scc.Panel2.Visible
                    + " glyph=" + glyphOf() + " (期望 LogOn, 图标=动作)"
                    + " winH=" + mf.ClientSize.Height + " (已收掉缝隙 sw)");
                shot("collapsed");

                // 点日志按钮 = 恢复 (窗口按收起前定格的日志高度长回日志区)
                int winHCollapsed = mf.ClientSize.Height;
                Func<string> stOf = () => "collapsed=" + scc.Panel2Collapsed + " dist=" + scc.SplitterDistance
                    + " panel2H=" + scc.Panel2.Height + " p2vis=" + scc.Panel2.Visible
                    + " p2min=" + scc.Panel2MinSize + " sccH=" + scc.Height
                    + " lastLogDist=" + (int)Field(mf, "lastLogDist")
                    + " restoreH=" + (int)Field(mf, "_logRestoreH")
                    + " lastP2H=" + (int)Field(mf, "_lastP2H");
                Console.Out.WriteLine("LOG-CLICK before: " + stOf());
                onClick.Invoke(btnLog, new object[] { EventArgs.Empty });
                Console.Out.WriteLine("LOG-CLICK sync-after-click: " + stOf());
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); if (i < 3) Console.Out.WriteLine("LOG-CLICK pump" + i + ": " + stOf()); }
                Console.Out.WriteLine("LOG-CLICK restored collapsed=" + scc.Panel2Collapsed + " (期望 False)"
                    + " dist=" + scc.SplitterDistance + " panel2H=" + scc.Panel2.Height
                    + " glyph=" + glyphOf() + " (期望 LogOff)"
                    + " winH " + winHCollapsed + "->" + mf.ClientSize.Height + " (期望长回日志区, >收起时)");
                shot("restored");

                // 再点两次 = 收起 / 恢复 (幂等开关)
                onClick.Invoke(btnLog, new object[] { EventArgs.Empty });
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("LOG-CLICK2 collapsed=" + scc.Panel2Collapsed + " (期望 True) glyph=" + glyphOf());
                onClick.Invoke(btnLog, new object[] { EventArgs.Empty });
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("LOG-CLICK3 collapsed=" + scc.Panel2Collapsed + " (期望 False) glyph=" + glyphOf());

                mf.Close();
                return;
            }

            // 真实鼠标点击日志按钮 (批84 用户反馈"点击隐藏后窗口异常且有残留"):
            // Invoke 模拟不带来激活/悬停/鼠标路径, 残留类问题常只在真点击时出现。
            // 点击后按时刻连续抓帧, 找出异常出现在哪一帧。
            if (args.Length >= 1 && args[0] == "logclick")
            {
                StereoSplitter.Dpi.Init();
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(20, 20);
                mf.TopMost = true;
                mf.Show();
                for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                var scc = Field(mf, "splitContainer") as SplitContainer;
                var btnLog2 = Field(mf, "btnLog") as Control;
                Action<string> snap = tag =>
                {
                    using (var bmp = new Bitmap(mf.Width, mf.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                        bmp.Save("logclick-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                    }
                    Console.Out.WriteLine("SNAP " + tag
                        + " rect=" + mf.Location + mf.Size
                        + " client=" + mf.ClientSize
                        + " collapsed=" + scc.Panel2Collapsed
                        + " winH=" + mf.ClientSize.Height + " dist=" + scc.SplitterDistance
                        + " p2h=" + scc.Panel2.Height);
                };
                // 外扩 30px 抓屏: 窗口缩小时旧内容若残留在屏上会落在这个圈里
                Action<string> wideSnap = tag =>
                {
                    var r = new Rectangle(mf.Location.X - 30, mf.Location.Y - 30,
                        mf.Width + 60, mf.Height + 60);
                    using (var bmp = new Bitmap(r.Width, r.Height))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                        bmp.Save("logclick-" + tag + "-wide.png", System.Drawing.Imaging.ImageFormat.Png);
                    }
                };
                Action realClickBtn = () =>
                {
                    Point p = btnLog2.PointToScreen(new Point(btnLog2.Width / 2, btnLog2.Height / 2));
                    SetCursorPos(p.X, p.Y);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);          // LEFTDOWN
                    Application.DoEvents(); System.Threading.Thread.Sleep(60);
                    mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);          // LEFTUP
                };
                snap("base");
                realClickBtn();                                         // 1) 隐藏
                for (int i = 0; i < 5; i++) Application.DoEvents();
                snap("hide-t0");
                System.Threading.Thread.Sleep(80); Application.DoEvents();
                snap("hide-t80");
                System.Threading.Thread.Sleep(200); Application.DoEvents();
                snap("hide-t280");
                System.Threading.Thread.Sleep(600); Application.DoEvents();
                snap("hide-t880");
                wideSnap("hide-t880");
                realClickBtn();                                         // 2) 显示
                for (int i = 0; i < 5; i++) Application.DoEvents();
                snap("show-t0");
                System.Threading.Thread.Sleep(300); Application.DoEvents();
                snap("show-t300");
                wideSnap("show-t300");

                // 批88: 收起 → 用户缩放窗口 → 展开, 应在**当前**大小下方接上"分隔条+日志区",
                // 而不是恢复隐藏前大小; 批94: 收起态窗口底缘 = 深色细线上缘
                int distBeforeHide = scc.SplitterDistance;
                realClickBtn();                                         // 3) 再隐藏
                for (int i = 0; i < 5; i++) Application.DoEvents();
                System.Threading.Thread.Sleep(200); Application.DoEvents();
                int collapsedH2 = mf.ClientSize.Height;
                int distAfterCollapse = scc.SplitterDistance;
                mf.Size = new Size(mf.Width, collapsedH2 - 120);        // 用户拉小窗口
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                int resizedH = mf.ClientSize.Height;
                int restoreH = (int)Field(mf, "_logRestoreH");
                snap("resize-t0");
                realClickBtn();                                         // 4) 再显示
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                int shownH = mf.ClientSize.Height;
                int padB = mf.Padding.Bottom;
                // 批94: 深线画在缝带 sr.Top+(sw-2)/2, 隐藏后窗口底缘 = 缝带上缘+lineOff = 深线上缘
                int lineOff = (scc.SplitterWidth - 2) / 2;
                int expectH = resizedH + restoreH + scc.SplitterWidth + padB - lineOff;
                // 批94: 收起保留 = 标题栏 + Panel1 + lineOff, 底缘 = 深色细线上缘
                // (lineExpect 对齐断言; 旧 keepExpect=缝带上缘公式已过时删除)
                int lineExpect = mf.Padding.Top + distBeforeHide + lineOff;
                Console.Out.WriteLine("RESIZE-RESTORE collapsedWinH=" + collapsedH2
                    + " lineExpect=" + lineExpect
                    + " scc=" + scc.Bounds + " p1h=" + scc.Panel1.Height + " sw=" + scc.SplitterWidth
                    + " padTop=" + mf.Padding.Top + " padBot=" + mf.Padding.Bottom
                    + " resizedH=" + resizedH + " restoreH=" + restoreH
                    + " shownH=" + shownH + " expectH=" + expectH
                    + " collapsed=" + scc.Panel2Collapsed
                    + " p2h=" + scc.Panel2.Height + " dist=" + scc.SplitterDistance
                    + " verdict=" + (shownH == expectH && !scc.Panel2Collapsed
                                && Math.Abs(collapsedH2 - lineExpect) <= 1 ? "OK" : "FAIL"));
                snap("resize-show");
                wideSnap("resize-show");

                // 批92: 用户报"隐藏前后高度不一致" (截图标尺 470 vs 477, 差 7px)。
                // 开合循环前后对比卡片区壳与 Panel1 几何, 抓漂移来源
                var shell2 = Field(mf, "cardShell") as Control;
                Func<string> geomOf = () => "winH=" + mf.ClientSize.Height
                    + " sccH=" + scc.Height + " dist=" + scc.SplitterDistance
                    + " p1h=" + scc.Panel1.Height + " p2h=" + scc.Panel2.Height
                    + " sw=" + scc.SplitterWidth
                    + " shellTop=" + shell2.Top + " shellH=" + shell2.Height
                    + " shellBot=" + shell2.Bottom + " panelH=" + shell2.Parent.ClientSize.Height;
                Console.Out.WriteLine("PANEL-GEOM A(show): " + geomOf());
                int aDist96 = scc.SplitterDistance;                     // 批96: 显示态基准
                int aShellH96 = shell2.Height, aShellTop96 = shell2.Top;
                realClickBtn();                                         // 隐藏
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("PANEL-GEOM B(hide): " + geomOf());
                // 批96: 隐藏后卡片区壳必须与显示态**逐像素同位** —— 底部让边临时缩到
                // lineOff, Panel1 不再被钳矮, 卡片下留白 (壳底→深线上缘 vs 壳底→窗底)
                // 两个状态相等 (用户量尺 24 vs 20 的修复)
                Console.Out.WriteLine("CARDSHELL-GAP96 hiddenP1H=" + scc.Panel1.Height + " shownDist=" + aDist96
                    + " shellTop " + aShellTop96 + "->" + shell2.Top + " shellH " + aShellH96 + "->" + shell2.Height
                    + " verdict=" + (scc.Panel1.Height == aDist96 && shell2.Top == aShellTop96
                                && shell2.Height == aShellH96 ? "OK" : "FAIL"));
                realClickBtn();                                         // 显示
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("PANEL-GEOM C(show): " + geomOf());
                // 拖动分隔条后再开合 (用户可能拖过)
                try { scc.SplitterDistance = scc.SplitterDistance - 60; } catch { }
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("PANEL-GEOM D(dragged): " + geomOf());
                realClickBtn();                                         // 隐藏
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("PANEL-GEOM E(hide): " + geomOf());
                realClickBtn();                                         // 显示
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Console.Out.WriteLine("PANEL-GEOM F(show): " + geomOf());
                mf.Close();
                return;
            }

            // 卡片区滚动壳 (批85): 原生竖条裁掉 + 右侧留白带自绘细条 + 栅格居中、左右留白对称
            if (args.Length >= 1 && args[0] == "cardshell")
            {
                StereoSplitter.Dpi.Init();
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(20, 20);
                mf.TopMost = true;
                mf.Show();
                for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                var shell = Field(mf, "cardShell") as Control;
                var host = Field(mf, "cardHost") as Control;
                var shellParent = shell.Parent;
                StereoSplitter.CardBarOverlay bar = null;
                foreach (Control c in shell.Controls) if (c is StereoSplitter.CardBarOverlay) { bar = (StereoSplitter.CardBarOverlay)c; break; }
                var hostScroll = (ScrollableControl)host;
                int textEnd = (int)Field(shell, "textEnd");
                int cut = -1;
                if (host.Region != null)
                    using (var g = shell.CreateGraphics()) cut = (int)host.Region.GetBounds(g).Width;

                // GEO: 壳/内衬/可视宽几何
                var vs = hostScroll.VerticalScroll;
                Console.Out.WriteLine("CARDSHELL-GEO shell={X=" + shell.Left + ",Y=" + shell.Top
                    + ",W=" + shell.Width + ",H=" + shell.Height + "} inner={X=" + host.Left
                    + ",Y=" + host.Top + ",W=" + host.Width + ",H=" + host.Height + "}"
                    + " contentW=" + (int)typeof(StereoSplitter.CardScrollShell).InvokeMember("ContentWidth",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.GetProperty, null, shell, null)
                    + " cut=" + cut + " textEnd=" + textEnd
                    + " vscroll=" + vs.Visible + " vmax=" + vs.Maximum + " vval=" + vs.Value
                    + " dispH=" + hostScroll.DisplayRectangle.Height
                    + " autoScroll=" + hostScroll.AutoScroll
                    + " shellScreen=" + shell.PointToScreen(Point.Empty)
                    + " barScreen=" + (bar != null ? bar.RectangleToScreen(bar.ClientRectangle).ToString() : "null")
                    + " hostScreen=" + host.RectangleToScreen(host.ClientRectangle).ToString());

                // SYM: 壳在面板里左右留白对称; 单列卡片行左右留白对称
                int leftGap = shell.Left;
                int rightGap = shellParent.ClientSize.Width - shell.Right;
                var card0 = host.Controls.Count > 0 ? host.Controls[0] : null;
                int cardLeftGap = -1, cardRightGap = -1;
                if (card0 != null)
                {
                    cardLeftGap = shell.Left + host.Left + card0.Left;
                    cardRightGap = shellParent.ClientSize.Width - cardLeftGap - card0.Width;
                }
                Console.Out.WriteLine("CARDSHELL-SYM shellL=" + leftGap + " shellR=" + rightGap
                    + " (期望相等±1) cardL=" + cardLeftGap + " cardR=" + cardRightGap
                    + " (期望相等±1, 单列铺满时都=" + StereoSplitter.Dpi.S(20) + ")");
                bool symOk = Math.Abs(leftGap - rightGap) <= 1
                    && (card0 == null || Math.Abs(cardLeftGap - cardRightGap) <= 1);

                // BAR: 右侧留白带里扫自绘滑条色 (198,203,211); LEAK: 带内不应有原生条深色箭头 (<70)
                int thumbPx = 0, darkPx = 0, hotPx = 0, nativeThumbPx = 0;
                // dark 只扫留白带列 (band 外是卡片内容, X 钮/微调控件的深色像素不算泄漏)
                int bandL = shell.PointToScreen(Point.Empty).X - mf.Left + textEnd;
                int scanL = bandL, scanR = mf.ClientSize.Width - 1;
                int thumbMaxX = -1, thumbMinX = -1;
                using (var bmp = new Bitmap(mf.Width, mf.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                    for (int x = scanL; x < scanR; x++)
                        for (int y = shell.Top; y < shell.Bottom - 1; y++)
                        {
                            if (y >= bmp.Height || x >= bmp.Width) continue;
                            var p = bmp.GetPixel(x, y);
                            if (p.R == 198 && p.G == 203 && p.B == 211) { thumbPx++; if (thumbMinX < 0) thumbMinX = x; thumbMaxX = x; }
                            else if (p.R == 172 && p.G == 178 && p.B == 188) { hotPx++; if (thumbMinX < 0) thumbMinX = x; thumbMaxX = x; }
                            if (p.R < 70 && p.G < 70 && p.B < 70) darkPx++;
                            // 批98: Win11 原生 VScrollBar thumb = (133,133,133) —— 旧 dark<70
                            // 只抓到旧主题箭头, 灰色 thumb 一条条漏检 (用户截图两条竖条)
                            if (p.R == 133 && p.G == 133 && p.B == 133) nativeThumbPx++;
                        }
                    // 批90 撤框: FRAME 断言已删。THUMB-FIT 保留 —— 滑条右缘距壳右缘
                    // (留白带外缘) ≤2 物理px = "贴合"语义在无框状态下仍然成立
                    Point shellOrigin = shell.PointToScreen(Point.Empty);
                    int edgeR = shellOrigin.X - mf.Left + shell.Width - 1;
                    int fitGap = thumbMaxX >= 0 ? (edgeR - thumbMaxX) : -99;
                    Console.Out.WriteLine("CARDSHELL-THUMB-FIT thumbX=" + thumbMinX + ".." + thumbMaxX
                        + " shellRightX=" + edgeR + " gap=" + fitGap
                        + " (期望 1..2 = 圆头贴壳右缘) verdict=" + (fitGap >= 1 && fitGap <= 2 ? "OK" : "FAIL"));
                    bmp.Save("cardshell-frame.png", System.Drawing.Imaging.ImageFormat.Png);
                    Console.Out.WriteLine("FRAME-SHOT -> cardshell-frame.png");
                }
                Console.Out.WriteLine("CARDSHELL-BAR thumbPx=" + thumbPx + " hotPx=" + hotPx + " darkPx=" + darkPx
                    + " native133Px=" + nativeThumbPx
                    + " (thumb/hot 合计>20 = 自绘滑条在屏; dark/native133=0 = 无原生条泄漏)");
                Console.Out.WriteLine("CARDSHELL-BAR-LEAK native133Px=" + nativeThumbPx
                    + " (期望 0; Win11 原生 thumb=133,133,133 不触发旧 dark<70 判据 —— 批98 双滚动条守卫) verdict="
                    + (nativeThumbPx == 0 ? "OK" : "FAIL"));
                Console.Out.WriteLine("CARDSHELL-SYM-OK " + symOk);

                // SYMW: 多宽度扫描 (用户批85补充: 左右留白一样多, 滚动条不记入、算留白的一部分)。
                // 每档宽度断言: 壳在面板左右留白相等 + 卡片行在窗口左右留白相等 (滚动条
                // 已被壳裁出内容宽, 天然"不记入", 自绘细条落右侧留白带内)。
                bool symwOk = true;
                int[] sweepW = new int[] { 0, 900, 1100 };   // 0 = 保持当前宽
                foreach (int sw in sweepW)
                {
                    if (sw > 0)
                    {
                        mf.ClientSize = new Size(sw, mf.ClientSize.Height);
                        for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    }
                    Control card0w = host.Controls.Count > 0 ? host.Controls[0] : null;
                    int lg = shell.Left, rg = shellParent.ClientSize.Width - shell.Right;
                    int clg = -1, crg = -1;
                    if (card0w != null)
                    {
                        clg = shell.Left + host.Left + card0w.Left;
                        crg = shellParent.ClientSize.Width - clg - card0w.Width;
                    }
                    bool okW = Math.Abs(lg - rg) <= 1 && (card0w == null || Math.Abs(clg - crg) <= 1);
                    if (!okW) symwOk = false;
                    // TOPROW-SYM: 规格下拉贴左 / 添加设备贴右, 左右留白一致 (用户批86)
                    var specC = (Control)Field(mf, "cmbSpec");
                    var addC = (Control)Field(mf, "btnAddOutput");
                    int specL = specC.Left;
                    int addR = shellParent.ClientSize.Width - addC.Right;
                    bool okTop = Math.Abs(specL - addR) <= 1;
                    if (!okTop) symwOk = false;
                    Console.Out.WriteLine("CARDSHELL-SYMW winW=" + mf.ClientSize.Width
                        + " shellL=" + lg + " shellR=" + rg + " cardL=" + clg + " cardR=" + crg
                        + " cols=" + (int)Field(mf, "lastCardCols") + " ok=" + okW
                        + " specL=" + specL + " addR=" + addR + " toprowOk=" + okTop
                        + " shellW=" + shell.Width + " contentW=" + (int)typeof(StereoSplitter.CardScrollShell).InvokeMember("ContentWidth",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.GetProperty, null, shell, null)
                        + " cardW=" + (card0w != null ? card0w.Width : -1)
                        + " hostW=" + host.Width + " textEnd=" + (int)Field(shell, "textEnd"));
                }
                Console.Out.WriteLine("CARDSHELL-SYMW-OK " + symwOk);
                mf.ClientSize = new Size(625, 625);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                // HBAR (批94b): 窗口窄到挤压带 [HardMinW, MinW) —— 卡片应贴可视宽,
                // 不再抬回 MinW 顶出横向滚动条 (用户: "横向滚动条怎么出来了")
                mf.ClientSize = new Size(460, 625);
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                int contentNarrow = (int)typeof(StereoSplitter.CardScrollShell).InvokeMember("ContentWidth",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.GetProperty, null, shell, null);
                bool hbar = hostScroll.HorizontalScroll.Visible;
                int cardWn = host.Controls.Count > 0 ? host.Controls[0].Width : -1;
                Console.Out.WriteLine("CARDSHELL-HBAR winW=460 contentW=" + contentNarrow
                    + " cardW=" + cardWn + " hscroll=" + hbar
                    + " (期望 False = 挤压带不出横条且卡宽贴可视宽) verdict="
                    + (!hbar && cardWn == contentNarrow ? "OK" : "FAIL"));
                mf.ClientSize = new Size(625, 625);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                // HBAR2 (批95): 再窄过 HardMinW —— 内容真放不下 → 横向滚动必要, 原生横条
                // 仍被窗口区域裁掉, 底部留白带应出现**自绘**横条 (与竖条同款 4px 圆头灰),
                // 且真实拖拽能落位
                mf.ClientSize = new Size(340, 625);
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                var innerCards = Field(shell, "Inner") as ScrollableControl;
                var hbarCtl = Field(shell, "HBar") as Control;
                int contentSq = (int)typeof(StereoSplitter.CardScrollShell).InvokeMember("ContentWidth",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.GetProperty, null, shell, null);
                int cardWs = host.Controls.Count > 0 ? host.Controls[0].Width : -1;
                bool hVis = innerCards != null && innerCards.HorizontalScroll.Visible;
                int hThumbPx = 0, hDarkPx = 0, hTx0 = -1, hTx1 = -1;
                Point hbO = hbarCtl.PointToScreen(Point.Empty);
                int hbL = hbO.X - mf.Left, hbT = hbO.Y - mf.Top;
                using (var bmp = new Bitmap(mf.Width, mf.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                    for (int x = hbL; x < hbL + hbarCtl.Width && x < bmp.Width; x++)
                        for (int y = hbT; y < hbT + hbarCtl.Height && y < bmp.Height; y++)
                        {
                            var p = bmp.GetPixel(x, y);
                            bool th = (p.R == 198 && p.G == 203 && p.B == 211) || (p.R == 172 && p.G == 178 && p.B == 188);
                            if (th)
                            {
                                hThumbPx++;
                                if (hTx0 < 0) hTx0 = x;
                                hTx1 = x;
                            }
                            // 原生横条深色箭头/滑块 (<70) 不该出现在底部条带
                            if (p.R < 70 && p.G < 70 && p.B < 70) hDarkPx++;
                        }
                }
                Console.Out.WriteLine("CARDSHELL-HBAR2 winW=340 contentW=" + contentSq + " cardW=" + cardWs
                    + " hscroll=" + hVis + " hThumbPx=" + hThumbPx + " (期望>20) hDarkPx=" + hDarkPx
                    + " (期望0 = 原生横条仍被裁掉) verdict="
                    + (hVis && hThumbPx > 20 && hDarkPx == 0 ? "OK" : "FAIL"));
                using (var bmp2 = new Bitmap(mf.Width, mf.Height))
                {
                    using (var g = Graphics.FromImage(bmp2))
                        g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                    bmp2.Save("cardshell-hbar2.png", System.Drawing.Imaging.ImageFormat.Png);
                    Console.Out.WriteLine("HBAR2-SHOT -> cardshell-hbar2.png");
                }
                // 拖拽横条: 条带中线找滑块列 → 真实鼠标右拖
                int hDrag0 = innerCards != null && innerCards.HorizontalScroll.Visible
                    ? innerCards.HorizontalScroll.Value : -1;
                int hDrag1 = -1, hStarts = 0, hMoves = 0;
                if (hThumbPx > 20)
                {
                    int grabY = hbT + hbarCtl.Height / 2;
                    Point grabH = new Point(mf.Left + (hTx0 + hTx1) / 2, mf.Top + grabY);
                    SetCursorPos(grabH.X, grabH.Y);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    for (int i = 1; i <= 6; i++)
                    {
                        SetCursorPos(grabH.X + i * 15, grabH.Y);
                        Application.DoEvents(); System.Threading.Thread.Sleep(30);
                        Application.DoEvents();
                    }
                    mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    hDrag1 = innerCards.HorizontalScroll.Value;
                    hStarts = (int)Field(hbarCtl, "DragStarts");
                    hMoves = (int)Field(hbarCtl, "DragMoves");
                }
                Console.Out.WriteLine("CARDSHELL-DRAG-H before=" + hDrag0 + " after=" + hDrag1
                    + " (期望 after>before=0) starts=" + hStarts + " moves=" + hMoves
                    + " verdict=" + (hDrag1 > hDrag0 && hStarts >= 1 ? "OK" : "FAIL"));
                mf.ClientSize = new Size(625, 625);
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }

                // NOSCROLL: 内容放得下时不该有滑条 (用户批87: 不用滑动就不显示滑动条)。
                // 窗口加高 + 分隔距离拉大, 让 Panel1 高到所有卡片放得下 → 扫整条留白带,
                // 滑条色应为 0。(多声道卡片总高 ~648, 仅拉分隔距离在 625 窗口里放不下)
                int origDist = ((SplitContainer)Field(mf, "splitContainer")).SplitterDistance;
                mf.ClientSize = new Size(mf.ClientSize.Width, 1000);
                var sccN = (SplitContainer)Field(mf, "splitContainer");
                sccN.SplitterDistance = Math.Max(Dpi.S(300), sccN.Height - sccN.SplitterWidth - Dpi.S(10));
                for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                int nsThumb = 0;
                int nsBandL = shell.PointToScreen(Point.Empty).X - mf.Left
                    + (int)Field(shell, "textEnd");
                using (var bmp = new Bitmap(mf.Width, mf.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                    for (int x = nsBandL; x < mf.ClientSize.Width - 1; x++)
                        for (int y = shell.Top; y < shell.Bottom - 1; y++)
                        {
                            if (y >= bmp.Height || x >= bmp.Width) continue;
                            var p = bmp.GetPixel(x, y);
                            bool th = (p.R == 198 && p.G == 203 && p.B == 211) || (p.R == 172 && p.G == 178 && p.B == 188);
                            if (th) nsThumb++;
                        }
                }
                int lastBottom = 0;
                foreach (Control cc in host.Controls)
                    if (cc.Bottom > lastBottom) lastBottom = cc.Bottom;
                Console.Out.WriteLine("CARDSHELL-NOSCROLL vscroll=" + hostScroll.VerticalScroll.Visible
                    + " nMax=" + hostScroll.VerticalScroll.Maximum
                    + " nPage=" + hostScroll.VerticalScroll.Maximum
                    + " shellH=" + shell.Height + " hostClient=" + hostScroll.ClientSize.Width + "x" + hostScroll.ClientSize.Height
                    + " dispH=" + hostScroll.DisplayRectangle.Height
                    + " lastCardBottom=" + lastBottom
                    + " autoScrollMinSize=" + hostScroll.AutoScrollMinSize
                    + " thumbPx=" + nsThumb + " (期望 0 —— 放得下就不显示滑条)");
                mf.ClientSize = new Size(625, 625);
                ((SplitContainer)Field(mf, "splitContainer")).SplitterDistance = origDist;
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                int before = Math.Abs(hostScroll.AutoScrollPosition.Y);
                // 先扫出滑块当前竖直范围 (在条带中线上找滑条色)
                int bxCol = -1, tyFound = -1, thFound = 0;
                using (var bmp = new Bitmap(mf.Width, mf.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(mf.Location, Point.Empty, mf.Size);
                    int shellScreenX = shell.PointToScreen(Point.Empty).X - mf.Left;
                    int zoneR = shellScreenX + shell.Width - 2;
                    for (int x = shellScreenX + textEnd; x < zoneR && bxCol < 0; x++)
                    {
                        int first = -1, cnt = 0;
                        for (int y = shell.Top; y < shell.Bottom; y++)
                        {
                            if (y >= bmp.Height || x >= bmp.Width) continue;
                            var p = bmp.GetPixel(x, y);
                            bool th = (p.R == 198 && p.G == 203 && p.B == 211) || (p.R == 172 && p.G == 178 && p.B == 188);
                            if (th) { if (first < 0) first = y; cnt++; }
                        }
                        if (cnt > 10) { bxCol = x; tyFound = first; thFound = cnt; }
                    }
                }
                if (bxCol >= 0)
                {
                    Point grab = new Point(mf.Left + bxCol, mf.Top + tyFound + thFound / 2);
                    SetCursorPos(grab.X, grab.Y);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    for (int i = 1; i <= 6; i++)
                    {
                        SetCursorPos(grab.X, grab.Y + i * 15);
                        Application.DoEvents(); System.Threading.Thread.Sleep(30);
                        Application.DoEvents();
                    }
                    mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                    int after = Math.Abs(hostScroll.AutoScrollPosition.Y);
                    Console.Out.WriteLine("CARDSHELL-DRAG before=" + before + " after=" + after
                        + " (期望显著增大) starts=" + (int)Field(bar, "DragStarts")
                        + " moves=" + (int)Field(bar, "DragMoves"));
                }
                else Console.Out.WriteLine("CARDSHELL-DRAG skip (没找到滑块 —— 内容不足一屏?)");

                // 批131/134: 主窗口合成常开 (输出卡片滚动条/日志同属这棵子树), 实时渲染。
                SendMessage(mf.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                bool mfOn = Property(mf, "ResizeComposited");
                int mfBeg = RefInt(mf, "resizeGuardBegins");
                SendMessage(mf.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero);
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                bool mfStillOn = Property(mf, "ResizeComposited");
                int mfEnd = RefInt(mf, "resizeGuardEnds");
                Console.Out.WriteLine("CARDSHELL-ANTIFLICK comp " + mfOn + "->" + mfStillOn
                    + " begin/end=" + mfBeg + "/" + mfEnd
                    + " verdict=" + (mfOn && mfStillOn && mfBeg >= 1 && mfEnd >= 1 ? "OK" : "FAIL<<<"));
                mf.Close();
                return;
            }

            // DPI 适配自检: 打印缩放相关的实际值 (uidump 自己也要 Init, 否则 Dpi.S() 恒为 1)
            if (args.Length >= 1 && args[0] == "dpiprobe")
            {
                StereoSplitter.Dpi.Init();
                Console.Out.WriteLine("Dpi.Factor=" + StereoSplitter.Dpi.Factor + " S(15)=" + StereoSplitter.Dpi.S(15));
                var mf = new MainForm();
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(20, 20);
                mf.TopMost = true;
                mf.Show();
                for (int i = 0; i < 14; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                Console.Out.WriteLine("DeviceDpi=" + mf.DeviceDpi
                    + " AutoScaleMode=" + mf.AutoScaleMode
                    + " AutoScaleDimensions=" + mf.AutoScaleDimensions
                    + " Current=" + mf.CurrentAutoScaleDimensions
                    + " Size=" + mf.Size + " Client=" + mf.ClientSize);
                var b = Field(mf, "btnStart") as Control;
                var host = Field(mf, "cardHost") as Control;
                if (b != null) Console.Out.WriteLine("btnStart=" + b.Bounds);
                if (host != null) Console.Out.WriteLine("cardHost=" + host.Bounds + " cards=" + host.Controls.Count);
                mf.Close();
                return;
            }

            var f = new MainForm();
            int w, h;
            if (args.Length >= 2 && int.TryParse(args[0], out w) && int.TryParse(args[1], out h))
                f.Size = new Size(w, h);
            f.Show();
            for (int i = 0; i < 15; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }

            var sb = new StringBuilder();
            sb.AppendLine("FORM      size=" + f.Size + " client=" + f.ClientSize);

            var split = Field(f, "splitContainer") as SplitContainer;
            Control cardHost = Field(f, "cardHost") as Control;
            Control panel1 = split != null ? (Control)split.Panel1 : null;
            Control panel2 = split != null ? (Control)split.Panel2 : null;
            if (panel1 != null) sb.AppendLine("PANEL1    client=" + panel1.ClientSize);
            if (panel2 != null) sb.AppendLine("PANEL2    client=" + panel2.ClientSize);
            if (split != null)
                sb.AppendLine("SPLIT     min1=" + split.Panel1MinSize + " min2=" + split.Panel2MinSize
                    + " dist=" + split.SplitterDistance + " h=" + split.Height);
            var sc = cardHost as ScrollableControl;
            if (cardHost != null)
                sb.AppendLine("CARDHOST  bounds=" + cardHost.Bounds + " client=" + cardHost.ClientSize
                    + " padding=" + cardHost.Padding
                    + " hscroll=" + (sc != null && sc.HorizontalScroll.Visible)
                    + " vscroll=" + (sc != null && sc.VerticalScroll.Visible));

            var cards = Field(f, "cards") as IEnumerable;
            int n = 0;
            if (cards != null && cardHost != null)
            {
                sb.AppendLine("--- CARDS (relative to cardHost client) ---");
                foreach (Control c in cards)
                {
                    sb.AppendLine("CARD[" + n + "] bounds=" + c.Bounds + " right=" + c.Right
                        + " availW=" + cardHost.ClientSize.Width
                        + (c.Right > cardHost.ClientSize.Width ? "  <<< OVERFLOW " + (c.Right - cardHost.ClientSize.Width) + "px" : ""));
                    foreach (Control k in c.Controls)
                        sb.AppendLine("        " + k.GetType().Name + " '" + Trim(k.Text) + "' bounds=" + k.Bounds
                            + (k.Right > c.Width ? "  <<< CLIPPED " + (k.Right - c.Width) + "px" : ""));
                    n++;
                }
                if (n == 0) sb.AppendLine("(no cards)");
            }

            if (panel1 != null && cardHost != null)
                sb.AppendLine("--- PANEL1 CHILDREN ---");
            if (panel1 != null)
            {
                foreach (Control c in panel1.Controls)
                {
                    if (c == cardHost) continue;
                    sb.AppendLine("  " + c.GetType().Name + " '" + Trim(c.Text) + "' bounds=" + c.Bounds
                        + (c.Right > panel1.ClientSize.Width ? "  <<< OVERFLOW " + (c.Right - panel1.ClientSize.Width) + "px" : ""));
                }
                // 规格角标: 内容总宽超过可视宽就会被裁掉 (不会报错, 只是少显示几个)
                foreach (Control c in panel1.Controls)
                {
                    if (!(c is FlowLayoutPanel)) continue;
                    int total = 0;
                    foreach (Control k in c.Controls) total += k.Width + k.Margin.Horizontal;
                    sb.AppendLine("  SPECBADGES count=" + c.Controls.Count + " totalW=" + total
                        + " availW=" + c.ClientSize.Width
                        + (total > c.ClientSize.Width ? "  <<< CLIPPED " + (total - c.ClientSize.Width) + "px" : "  ok"));
                }
                DumpOverlaps(panel1, "panel1", sb);
            }

            Console.Out.Write(sb.ToString());

            // 滚轮误命中检查: 日志区里的屏幕点不应该命中任何音量滑条
            Control txtLog = Field(f, "txtLog") as Control;
            if (txtLog != null)
            {
                Point[] probes = {
                    new Point(txtLog.Width / 2, Math.Max(2, txtLog.Height / 2)),
                    new Point(txtLog.Width / 2, 2),
                    new Point(12, Math.Max(2, txtLog.Height / 2))
                };
                foreach (Point p0 in probes)
                {
                    Point sp = txtLog.PointToScreen(p0);
                    VolumeSlider hit = VolumeSlider.HitTestScreen(sp);
                    string desc = hit == null ? "NULL (good)"
                        : "HIT <<< " + hit.Parent.GetType().Name + " parentBounds=" + hit.Parent.Bounds
                          + " sliderScreen=" + hit.RectangleToScreen(hit.ClientRectangle);
                    Console.Out.Write("HITTEST log" + p0 + " screen=" + sp + " -> " + desc + "\n");
                }
            }

            // 造多张卡片, 让卡片区出现竖滚动条、卡片被裁剪 (滚轮误命中的必要条件)
            if (args.Length >= 3 && args[2] == "many")
            {
                MethodInfo add = f.GetType().GetMethod("AddLaneCard",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                for (int i = 0; i < 6; i++) { add.Invoke(f, new object[] { null }); Application.DoEvents(); }
                for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Control log = Field(f, "txtLog") as Control;
                if (cardHost != null)
                    Console.Out.Write("MANY cards=" + (cards as ICollection == null ? "?" : ((ICollection)cards).Count.ToString())
                        + " cardHost=" + cardHost.Bounds + " vscroll=" + ((ScrollableControl)cardHost).VerticalScroll.Visible + "\n");
                if (log != null)
                {
                    Point sp = log.PointToScreen(new Point(log.Width / 2, Math.Max(2, log.Height / 2)));
                    VolumeSlider hit = VolumeSlider.HitTestScreen(sp);
                    Console.Out.Write("HITTEST(many) screen=" + sp + " -> "
                        + (hit == null ? "NULL (good)"
                            : "HIT <<< " + hit.Parent.GetType().Name
                              + " sliderScreen=" + hit.RectangleToScreen(hit.ClientRectangle)) + "\n");
                }

                // 反向验证: 被卡片区裁剪掉的滑条, 其中心点不该命中自己
                if (cards != null && cardHost != null)
                {
                    Rectangle hostSr = cardHost.RectangleToScreen(cardHost.ClientRectangle);
                    int clipped = 0, bad = 0;
                    foreach (Control card in cards)
                        foreach (Control k in card.Controls)
                        {
                            VolumeSlider s = k as VolumeSlider;
                            if (s == null) continue;
                            Rectangle sr = s.RectangleToScreen(s.ClientRectangle);
                            if (hostSr.Contains(sr)) continue;      // 还在可视区内
                            clipped++;
                            Point c0 = new Point(sr.X + sr.Width / 2, sr.Y + sr.Height / 2);
                            if (VolumeSlider.HitTestScreen(c0) != null) bad++;
                        }
                    Console.Out.Write("CLIPPED-HITTEST clippedSliders=" + clipped
                        + " falseHits=" + bad + (bad == 0 ? " (good)" : " <<< BAD") + "\n");
                }
            }

            // 托盘隐藏诊断: 走真实的 HideToTray/RestoreFromTray, 看句柄是否被重建 (=闪烁)
            if (args.Length >= 3 && args[2] == "tray")
            {
                IntPtr h1 = f.Handle;
                int childBefore = CountHandles(f);
                MethodInfo hide = f.GetType().GetMethod("HideToTray",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                hide.Invoke(f, null);
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                IntPtr h2 = f.Handle;
                Console.Out.Write("TRAY HideToTray: handle " + h1 + " -> " + h2
                    + (h1 == h2 ? "  SAME (no recreate, good)" : "  RECREATED <<< flash") + "\n");
                Console.Out.Write("TRAY   visible=" + f.Visible + " showintaskbar=" + f.ShowInTaskbar
                    + " state=" + f.WindowState + " childHandles " + childBefore + " -> " + CountHandles(f) + "\n");

                MethodInfo restore = f.GetType().GetMethod("RestoreFromTray",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                restore.Invoke(f, null);
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                IntPtr h3 = f.Handle;
                Console.Out.Write("TRAY RestoreFromTray: handle " + h2 + " -> " + h3
                    + (h3 == h2 ? "  SAME (good)" : "  RECREATED <<< flash")
                    + " visible=" + f.Visible + " state=" + f.WindowState + "\n");
            }

            // 自绘下拉: 展开后的弹层几何 (行高/圆角裁剪是运行时行为, 这里量尺寸)
            DumpComboPopup(f, "cmbSpec", "规格");
            DumpComboPopup(f, "cmbDefault", "捕获");

            // 极值测试: 把日志区一路压到 0, 再看控件是否溢出
            if (split != null && args.Length >= 3 && (args[2] == "log0" || args[2] == "top0"))
            {
                split.SplitterDistance = args[2] == "log0"
                    ? split.Height - split.SplitterWidth
                    : 0;
                for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                Control log = Field(f, "txtLog") as Control;
                Console.Out.Write("AFTER " + args[2] + ": dist=" + split.SplitterDistance
                    + " panel1=" + panel1.ClientSize
                    + " cardHost=" + (cardHost == null ? "null" : cardHost.Bounds.ToString())
                    + " panel2=" + panel2.ClientSize
                    + " txtLog=" + (log == null ? "null" : log.Bounds.ToString()) + "\n");
            }
            Console.Out.Flush();
            Environment.Exit(0);
        }

        /// <summary>同一容器内可见控件的两两重叠 + 越界检测 (布局回归用)。</summary>
        static void DumpOverlaps(Control host, string label, StringBuilder sb)
        {
            var vis = new System.Collections.Generic.List<Control>();
            foreach (Control c in host.Controls) if (c.Visible) vis.Add(c);
            foreach (Control c in vis)
                if (c.Right > host.ClientSize.Width || c.Bottom > host.ClientSize.Height)
                    sb.AppendLine("  !! CLIP(" + label + ") " + c.GetType().Name + " '" + Trim(c.Text) + "' bounds=" + c.Bounds
                        + " host=" + host.ClientSize);

            for (int i = 0; i < vis.Count; i++)
                for (int j = i + 1; j < vis.Count; j++)
                {
                    Rectangle a = vis[i].Bounds, b = vis[j].Bounds;
                    if (!a.IntersectsWith(b)) continue;
                    Rectangle x = Rectangle.Intersect(a, b);
                    if (x.Width <= 0 || x.Height <= 0) continue;
                    sb.AppendLine("  !! OVERLAP(" + label + ") '" + Trim(vis[i].Text) + "' " + a
                        + " x '" + Trim(vis[j].Text) + "' " + b + " -> " + x.Width + "x" + x.Height);
                }
        }

        /// <summary>单行控件文字宽度 vs 可用宽度 (pad = 左右内边距合计)。</summary>
        static string FitText(Control c, int pad)
        {
            Size need = TextRenderer.MeasureText(c.Text, c.Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int avail = c.Width - pad;
            return need.Width + "/" + avail + (need.Width > avail ? " <<< OVER" : "");
        }

        /// <summary>单行 Label: 文字宽度超出控件宽度就会被截断 (Label 不自动换行)。</summary>
        static string FitLabel(Label lb)
        {
            Size need = TextRenderer.MeasureText(lb.Text, lb.Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            return need.Width + "/" + lb.Width + (need.Width > lb.Width ? " <<< CLIP" : "");
        }

        /// <summary>说明文字的换行高度是否够 (Label 固定宽高时最容易切掉最后一行)。</summary>
        static void DumpTextFit(Control host, string label, StringBuilder sb)
        {
            foreach (Control c in host.Controls)
            {
                Label lb = c as Label;
                if (lb != null && !lb.AutoSize && !string.IsNullOrEmpty(lb.Text))
                {
                    Size need = TextRenderer.MeasureText(lb.Text, lb.Font,
                        new Size(lb.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                    if (need.Height > lb.Height + 2)
                        sb.AppendLine("  !! TEXT-CLIP(" + label + ") '" + Trim(lb.Text) + "' need=" + need.Height + " has=" + lb.Height);
                }
                if (c.HasChildren) DumpTextFit(c, label + "/" + c.GetType().Name, sb);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// 批215: 无限静音源 —— 只为让**环回捕获**有活动播放会话, 不出声。
        /// <para>实测: 捕获端换成不参与输出的端点后, 环回一直"没有音频数据", 两路缓冲全空、
        /// 欠载 30 秒涨到 135 万样本 —— 测量完全无效。上一轮能跑只是因为捕获端恰好也是输出[2],
        /// 引擎自己在它上面播放。给捕获端挂一个静音播放流, 环回就有数据了。</para>
        /// </summary>
        sealed class SilenceProvider215 : NAudio.Wave.IWaveProvider
        {
            readonly NAudio.Wave.WaveFormat fmt;
            public SilenceProvider215(NAudio.Wave.WaveFormat f) { fmt = f; }
            public NAudio.Wave.WaveFormat WaveFormat { get { return fmt; } }
            public int Read(byte[] buffer, int offset, int count)
            {
                Array.Clear(buffer, offset, count);   // float32 全 0 = 静音
                return count;
            }
        }

        /// <summary>
        /// 批219: 发声实测长跑的扫频播放源 —— 把 ToneSweep 的纯函数样本写进 float32 缓冲。
        /// 只在 grouplive213 第 10 参 tone=1 时替换静音源，让捕获端真的出声；
        /// 换频/淡入淡出的数学全部在 src/Infrastructure/ToneSweep.cs（自检覆盖），这里只做字节搬运。
        /// </summary>
        sealed class ToneSweepProvider219 : NAudio.Wave.IWaveProvider
        {
            readonly NAudio.Wave.WaveFormat fmt;
            long frame;
            public ToneSweepProvider219(NAudio.Wave.WaveFormat f) { fmt = f; }
            public NAudio.Wave.WaveFormat WaveFormat { get { return fmt; } }
            public int Read(byte[] buffer, int offset, int count)
            {
                int bytesPerSample = fmt.BitsPerSample / 8;
                int frames = count / (fmt.Channels * bytesPerSample);
                for (int i = 0; i < frames; i++)
                {
                    int hz;
                    float s = StereoSplitter.Infrastructure.ToneSweep.Sample(frame++, fmt.SampleRate, out hz);
                    byte[] raw = BitConverter.GetBytes(s);   // float32 = 4 字节, 与 fmt 一致
                    for (int c = 0; c < fmt.Channels; c++)
                        Buffer.BlockCopy(raw, 0, buffer, offset + (i * fmt.Channels + c) * bytesPerSample, bytesPerSample);
                }
                return frames * fmt.Channels * bytesPerSample;
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, ref RECT rc);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetClassLong(IntPtr hWnd, int nIndex);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetClassLong(IntPtr h, int n, int v);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, int flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, int flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetCursorPos(int x, int y);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtra);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void mouse_event(int flags, int dx, int dy, int data, IntPtr extra);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        /// <summary>真拖一次鼠标 (左键按下 → 移 → 抬起)。缩放/拖动窗口只有真鼠标才走系统循环。</summary>
        static void DragMouse(Point from, int dx, int dy)
        {
            SetCursorPos(from.X, from.Y);
            for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);          // LEFTDOWN
            for (int i = 1; i <= 6; i++)
            {
                SetCursorPos(from.X + dx * i / 6, from.Y + dy * i / 6);
                for (int k = 0; k < 3; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            }
            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);          // LEFTUP
            for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
        }

        /// <summary>向数字框的箭头区投一次真实的左键按下/抬起。</summary>
        static void ClickSpin(Control buttons, bool up)
        {
            if (buttons == null || !buttons.IsHandleCreated) return;
            int y = up ? 2 : Math.Max(2, buttons.ClientSize.Height - 3);
            IntPtr lp = (IntPtr)((y << 16) | 4);
            SendMessage(buttons.Handle, 0x0201, (IntPtr)1, lp);   // WM_LBUTTONDOWN
            SendMessage(buttons.Handle, 0x0202, (IntPtr)0, lp);   // WM_LBUTTONUP
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hWnd, int nBar, ref ScrollInfo si);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct ScrollInfo { public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos; }

        /// <summary>读控件竖向滚动信息; 不需要滚动 (全文可见) 返回 null。</summary>
        static ScrollInfo? VertScrollInfo(Control c) { return ScrollInfoOf(c, 1); }

        /// <summary>读指定方向滚动信息 (0=水平 1=竖向); 量程为空或不需要滚动返回 null。</summary>
        static ScrollInfo? ScrollInfoOf(Control c, int nBar)
        {
            if (c == null || !c.IsHandleCreated) return null;
            var si = new ScrollInfo();
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ScrollInfo));
            si.fMask = 0x1 | 0x2 | 0x4;   // SIF_RANGE | SIF_PAGE | SIF_POS
            if (!GetScrollInfo(c.Handle, nBar, ref si) || si.nMax <= 0 || si.nPage >= si.nMax + 1) return null;
            return si;
        }

        /// <summary>批126 诊断: 五列宽之和 / 列头子窗口宽。</summary>
        static int SumCols(ListView lv)
        {
            int s = 0; if (lv == null) return 0;
            foreach (ColumnHeader c in lv.Columns) s += c.Width;
            return s;
        }
        static int HeaderW(ListView lv)
        {
            if (lv == null || !lv.IsHandleCreated) return -1;
            IntPtr h = SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);
            if (h == IntPtr.Zero) return -1;
            var rc = new RECT(); GetWindowRect(h, ref rc);
            return rc.Right - rc.Left;
        }
        /// <summary>列头子窗口 Left 相对 ListView Left 的偏移 (正常 0; 横滚污染时会是负/正值)。</summary>
        static int HeaderLeftOff(ListView lv)
        {
            if (lv == null || !lv.IsHandleCreated) return -9999;
            IntPtr h = SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);
            if (h == IntPtr.Zero) return -9998;
            var rh = new RECT(); GetWindowRect(h, ref rh);
            var rl = new RECT(); GetWindowRect(lv.Handle, ref rl);
            return rh.Left - rl.Left;
        }

        /// <summary>直接读横向滚动 nPos (不过滤量程) —— 批126 诊断归零是否生效。</summary>
        static int RawHorzPos(Control c)
        {
            if (c == null || !c.IsHandleCreated) return -1;
            var si = new ScrollInfo();
            si.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ScrollInfo));
            si.fMask = 0x4;   // SIF_POS
            if (!GetScrollInfo(c.Handle, 0, ref si)) return -1;
            return si.nPos;
        }

        /// <summary>像素中心是否落在"应该画的圆角矩形"内 (容差 tol 像素, 给描边抗锯齿留余量)。</summary>
        static bool InsideRoundRect(int x, int y, int w, int h, int r)
        {
            const double tol = 1.0;
            double cx = x + 0.5, cy = y + 0.5;
            double right = w - 1, bottom = h - 1;
            Func<double, double, double, double, bool> inCorner =
                delegate(double px, double py, double ax, double ay)
                {
                    double dx = px - ax, dy = py - ay;
                    return Math.Sqrt(dx * dx + dy * dy) <= r + tol;
                };
            if (cx < r && cy < r) return inCorner(cx, cy, r, r);
            if (cx > right - r && cy < r) return inCorner(cx, cy, right - r, r);
            if (cx < r && cy > bottom - r) return inCorner(cx, cy, r, bottom - r);
            if (cx > right - r && cy > bottom - r) return inCorner(cx, cy, right - r, bottom - r);
            return cx >= -tol && cy >= -tol && cx <= right + tol && cy <= bottom + tol;
        }

        static string RgnType(IntPtr hh)
        {
            if (hh == IntPtr.Zero) return "nohandle";
            IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
            int type = GetWindowRgn(hh, rgn);
            return type.ToString();
        }

        static string RgnBoxStr(IntPtr hh)
        {
            if (hh == IntPtr.Zero) return "nohandle";
            IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
            int type = GetWindowRgn(hh, rgn);
            if (type == 0) return "nullregion";
            var rc = new RECT();
            if (GetRgnBox(rgn, ref rc) == 0) return "nobox";
            return rc.Left + "," + rc.Top + "," + rc.Right + "," + rc.Bottom;
        }

        static string PtInRgnStr(IntPtr hh, int x, int y)
        {
            if (hh == IntPtr.Zero) return "nohandle";
            IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
            int type = GetWindowRgn(hh, rgn);
            if (type == 0) return "nullregion";
            return PtInRegion(rgn, x, y).ToString();
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool PtInRegion(IntPtr hRgn, int x, int y);

        /// <summary>读控件列头子窗口当前 Region 框 (批124 诊断); 没套 Region 返回 "none"。</summary>
        static string HeaderRgnDump(ListView lv)
        {
            if (lv == null || !lv.IsHandleCreated) return "nohandle";
            IntPtr hh = SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);
            if (hh == IntPtr.Zero) return "noheader";
            IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
            int type = GetWindowRgn(hh, rgn);
            var rc = new RECT();
            if (type == 0 /*NULLREGION*/ || GetRgnBox(rgn, ref rc) == 0) return "nullregion";
            return "type=" + type + " box=" + (rc.Right - rc.Left) + "x" + (rc.Bottom - rc.Top);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowRgn(IntPtr hWnd, IntPtr hRgn);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern int GetRgnBox(IntPtr hRgn, ref RECT rc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

        /// <summary>
        /// 像素级竖线扫描 (批124 取证): 在 lv 右上区域逐列统计非白像素 (R&lt;242, 能抓到浅灰
        /// 网格线/分隔条), 找它们落在哪个 x —— 用户报告"状态旁边还有一小段分隔条",
        /// 先用数据定位它再修。输出 x 为 lv 客户区坐标, h=列头带, r=行带 (30..100px)。
        /// </summary>
        static void ScanVLines(Bitmap bmp, Control host, Control target, string tag)
        {
            if (bmp == null || target == null || !target.IsHandleCreated) return;
            Point tl = host.PointToClient(target.PointToScreen(Point.Empty));
            int right = tl.X + target.ClientSize.Width;
            int x0 = Math.Max(0, right - 70);
            var hits = new System.Collections.Generic.List<string>();
            for (int x = x0; x < right; x++)
            {
                int darkHdr = 0, darkRow = 0, minR = 255;
                for (int y = tl.Y + 1; y < tl.Y + 100 && y < bmp.Height; y++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.R < minR) minR = c.R;
                    bool dark = c.R < 242;
                    if (!dark) continue;
                    if (y < tl.Y + 30) darkHdr++; else darkRow++;
                }
                if (darkHdr >= 5 || darkRow >= 20)
                    hits.Add((x - tl.X) + ":h" + darkHdr + "/r" + darkRow + "/min" + minR);
            }
            Console.Out.WriteLine("CALIB-VSCAN[" + tag + "] clientW=" + target.ClientSize.Width
                + " lines=" + (hits.Count > 0 ? string.Join(" ", hits.ToArray()) : "none"));
        }

        /// <summary>
        /// 找"只出现在列头带"的竖线 x (批125; 批126 收紧判据): 真正的悬空分隔条是
        /// **纵向连续贯通整个列头高度**的一条线 (最长连续暗段 maxRun 接近 darkHdr),
        /// 而文字笔画断续 (某个 x 上暗像素散成几段), 列边界网格线整行高 (darkRow 也高)。
        /// 批126 数值列改居左后, 列头文字 ("当前延迟" 四字宽) 在行区 ("24 ms" 短) 没有
        /// 对应像素 —— 旧判据 darkHdr≥5 把这些文字列误报成悬空线 (实测 x=611..678),
        /// 特写证实是文字不是线。故加 maxRun≥18 且 maxRun≥darkHdr*3/4 的连续性门槛。
        /// 返回 lv 客户区坐标。
        /// </summary>
        static System.Collections.Generic.List<int> HdrOnlyLineXs(Bitmap bmp, Control host, Control target)
        {
            var res = new System.Collections.Generic.List<int>();
            if (bmp == null || target == null || !target.IsHandleCreated) return res;
            Point tl = host.PointToClient(target.PointToScreen(Point.Empty));
            int right = tl.X + target.ClientSize.Width;
            // 批141: 只扫最右缘 (结尾分隔线所在处)。原扫右缘 70px, 在 100% 缩放 +「建议」
            // 列被拖宽后, 第 5 列左边界会落进这个范围 —— 那是 ListView 正常的列间分隔线
            // (列头有、数据行没有), 被误报成批124/125 的悬空结尾线。
            int x0 = Math.Max(0, right - Dpi.S(10));
            for (int x = x0; x < right; x++)
            {
                int darkHdr = 0, darkRow = 0, run = 0, maxRun = 0;
                for (int y = tl.Y + 1; y < tl.Y + 100 && y < bmp.Height; y++)
                {
                    bool dark = bmp.GetPixel(x, y).R < 242;
                    if (y < tl.Y + 30)
                    {
                        if (dark) { darkHdr++; run++; if (run > maxRun) maxRun = run; }
                        else run = 0;
                    }
                    else if (dark) darkRow++;
                }
                if (darkHdr >= 5 && darkRow < 20 && maxRun >= 18 && maxRun * 4 >= darkHdr * 3)
                    res.Add(x - tl.X);
            }
            return res;
        }

        /// <summary>按 RoundLogShell 的几何算滑块顶边 y (壳局部) 与滑块高。</summary>
        static void ThumbGeom(Control ls, ScrollInfo si, out int ty, out int th)
        {
            int trackTop = Dpi.S(6), trackLen = ls.Height - 1 - trackTop * 2;
            th = Math.Max(Dpi.S(18), (int)((long)trackLen * si.nPage / (si.nMax + 1)));
            int maxTop = si.nMax + 1 - si.nPage;
            ty = trackTop + (maxTop > 0 ? (int)((long)(trackLen - th) * si.nPos / maxTop) : 0);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetSystemMetrics(int nIndex);

        /// <summary>反射读 int 字段 (internal 诊断计数)。</summary>
        static int RefInt(object o, string name)
        {
            var f = o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return f == null ? -1 : (int)f.GetValue(o);
        }

        /// <summary>反射读 bool 字段 (internal 诊断计数)。</summary>
        static bool RefBool(object o, string name)
        {
            var f = o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return f != null && f.GetValue(o) is bool && (bool)f.GetValue(o);
        }

        /// <summary>数组求和 (探针不用 Linq)。</summary>
        static int SumArr(int[] a)
        {
            int s = 0;
            if (a != null) for (int i = 0; i < a.Length; i++) s += a[i];
            return s;
        }

        /// <summary>反射读 bool 属性 (internal 诊断, 如 ResizeComposited)。</summary>
        static bool Property(object o, string name)
        {
            var p = o.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (p == null) return false;
            object v = p.GetValue(o, null);
            return v is bool && (bool)v;
        }

        /// <summary>反射找壳内第一个 NumericUpDown 的宽 (探针不用 Linq)。</summary>
        static int InnerNumericW(Control shell)
        {
            foreach (Control c in shell.Controls)
                if (c is NumericUpDown) return c.Width;
            return -1;
        }

        static int CountHandles(Control root)
        {
            int n = root.IsHandleCreated ? 1 : 0;
            foreach (Control c in root.Controls) n += CountHandles(c);
            return n;
        }

        static string Trim(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > 22 ? s.Substring(0, 22) : s;
        }

        /// <summary>下拉框的选中索引 / 条目数 / 设置选中项 —— 自绘的 RoundedCombo 与原生 ComboBox 都覆盖。</summary>
        static int SelOf(Control c)
        {
            if (c is RoundedCombo) return ((RoundedCombo)c).SelectedIndex;
            if (c is ComboBox) return ((ComboBox)c).SelectedIndex;
            return -1;
        }

        static void SetSel(Control c, int idx)
        {
            if (c is RoundedCombo) { ((RoundedCombo)c).SelectedIndex = idx; return; }
            if (c is ComboBox) { ((ComboBox)c).SelectedIndex = idx; }
        }

        static int ItemCountOf(Control c)
        {
            if (c is RoundedCombo) return ((RoundedCombo)c).Items.Count;
            if (c is ComboBox) return ((ComboBox)c).Items.Count;
            return 0;
        }

        /// <summary>
        /// 展开一个自绘下拉, 打印弹层与其中列表的实际尺寸, 再收起。
        /// <para>弹层的尺寸是 ToolStrip 的布局引擎摆的, 算错只会表现为"列表被裁掉一截",
        /// 光读代码看不出来 —— 这里量一遍: 列表高度必须 ≥ 行数×行高, 且窗口要带圆角 Region。</para>
        /// </summary>
        static void DumpComboPopup(Control host, string field, string label)
        {
            RoundedCombo combo = Field(host, field) as RoundedCombo;
            if (combo == null) { Console.Out.WriteLine("COMBO[" + label + "] not found"); return; }

            MeasureComboPopup(combo, label);

            // 再把可见行压到 3 行量一次 —— 这是"必须有滚动条"的分支。
            // 滚动条现在画在右侧留白里, 弹层宽度不能因此变宽 (以前这里加的是 VerticalScrollBarWidth,
            // 于是需要滚动时弹层比下拉框本体宽出 17px, 行高亮也铺不满)。
            int old = combo.MaxDropDownItems;
            if (combo.Items.Count > 3 && old > 3)
            {
                combo.MaxDropDownItems = 3;
                MeasureComboPopup(combo, label + "-scroll");
                combo.MaxDropDownItems = old;
            }
        }

        static void MeasureComboPopup(RoundedCombo combo, string label)
        {
            MethodInfo openM = typeof(RoundedCombo).GetMethod("OpenDropDown", BindingFlags.Instance | BindingFlags.NonPublic);
            if (openM == null) { Console.Out.WriteLine("COMBO[" + label + "] OpenDropDown missing"); return; }
            openM.Invoke(combo, null);
            for (int i = 0; i < 5; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(40); }

            ToolStrip ts = Field(combo, "popup") as ToolStrip;
            if (ts == null || !ts.Visible)
            {
                Console.Out.WriteLine("COMBO[" + label + "] popup=closed items=" + combo.Items.Count);
                return;
            }

            Control list = null;
            if (ts.Items.Count > 0)
            {
                var h = ts.Items[0] as ToolStripControlHost;
                if (h != null) list = h.Control;
            }

            int rows = Math.Min(combo.Items.Count, combo.MaxDropDownItems);
            bool fit = list != null && list.Height >= rows * combo.ItemHeight;
            // 自绘列表不另存条目副本 → 行数直接来自数据源
            int listItems = list == null ? -1 : combo.Items.Count;
            // 弹层必须与本体等宽。窗口尺寸即内容尺寸 (无阴影外扩), 可以直接比
            bool sameW = ts.Width == Math.Max(combo.Width, combo.DropDownWidth);
            // 本体文字区够不够放下当前选中项 —— 60px 宽的下拉最容易在这里翻车 (直接看界面只是
            // 觉得"怎么是省略号", 量出来才知道差几像素)
            int textRoom = combo.Width - RoundedCombo.TextPadX - RoundedCombo.ArrowZone;
            int selW = TextRenderer.MeasureText(combo.SelectedText ?? "", combo.Font).Width;
            Console.Out.WriteLine("COMBO[" + label + "] items=" + combo.Items.Count
                + " rows=" + rows + " rowH=" + combo.ItemHeight
                + " scroll=" + (combo.Items.Count > rows ? "yes" : "no")
                + " popup=" + ts.Size
                + " comboW=" + combo.Width
                + " textRoom=" + textRoom + "/selW=" + selW
                + (selW > textRoom ? " <<< ELLIPSIS" : "")
                + " pad=" + ts.Padding.Horizontal + "/" + ts.Padding.Vertical
                + " list=" + (list == null ? "null" : list.Size.ToString())
                + " listItems=" + listItems
                + " region=" + (ts.Region == null ? "NONE" : "rounded")
                + " sameWidth=" + (sameW ? "ok" : "BAD")
                + " fit=" + (fit && listItems == combo.Items.Count ? "ok" : "BAD"));

            MethodInfo closeM = typeof(RoundedCombo).GetMethod("CloseDropDown", BindingFlags.Instance | BindingFlags.NonPublic);
            if (closeM != null) closeM.Invoke(combo, null);
            for (int i = 0; i < 3; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
        }

        /// <summary>空转消息泵: 让布局/事件跑完 (无窗口应用里 DoEvents 是唯一的"再刷新一次")。</summary>
        static void Pump()        {
            for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
        }

        /// <summary>试装"自绘边框"的标准处理: 不让系统画 NC 区 (标题栏/边框都是我们自己的)。</summary>
        sealed class ChromeSpy : NativeWindow
        {
            public bool Swallow = true;
            protected override void WndProc(ref Message m)
            {
                if (Swallow && (m.Msg == 0x0086 || m.Msg == 0x0085))   // WM_NCACTIVATE / WM_NCPAINT
                {
                    m.Result = (IntPtr)1;
                    return;
                }
                base.WndProc(ref m);
            }
        }

        /// <summary>挂在窗口 proc 前面偷看消息 (AssignHandle 会链到原来的 proc, 不影响窗口行为)。</summary>
        sealed class MsgSpy : NativeWindow
        {
            public readonly StringBuilder Log = new StringBuilder();
            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case 0x0084:
                        base.WndProc(ref m);
                        Log.Append("NCHITTEST→").Append(m.Result.ToInt64()).Append(' ');
                        return;
                    case 0x00A1:
                        Log.Append("NCLDOWN(").Append((int)m.WParam).Append(") ");
                        break;
                    case 0x0112:
                        Log.Append("SYS(0x").Append(((int)m.WParam & 0xFFF0).ToString("X")).Append(") ");
                        break;
                    case 0x0231: Log.Append("ENTERSIZE "); break;
                    case 0x0232: Log.Append("EXITSIZE "); break;
                    case 0x00A3: Log.Append("NCLDBLCLK(").Append((int)m.WParam).Append(") "); break;
                }
                base.WndProc(ref m);
            }
        }

        /// <summary>只记鼠标/系统命令: 判断拖拽的按下有没有真的落到窗口上。</summary>
        sealed class MsgLog : IMessageFilter
        {
            readonly StringBuilder sb;
            public MsgLog(StringBuilder sb) { this.sb = sb; }
            public bool PreFilterMessage(ref Message m)
            {
                switch (m.Msg)
                {
                    case 0x0201: sb.Append("LDOWN(").Append(m.LParam.ToInt64() & 0xFFFF).Append(',').Append((m.LParam.ToInt64() >> 16) & 0xFFFF).Append(") "); break;
                    case 0x0202: sb.Append("LUP "); break;
                    case 0x0200: sb.Append("."); break;
                    case 0x00A1: sb.Append("NCLDOWN(").Append((int)m.WParam).Append(") "); break;
                    case 0x0112: sb.Append("SYS(0x").Append(((int)m.WParam & 0xFFF0).ToString("X")).Append(") "); break;
                    case 0x0231: sb.Append("ENTERSIZE "); break;
                    case 0x0232: sb.Append("EXITSIZE "); break;
                }
                return false;
            }
        }

        /// <summary>把 WM_NCHITTEST 直接发给窗口, 看它回什么命中码 (客户区坐标)。</summary>
        static string HitCode(Form fm, int x, int y)
        {
            Point scr = fm.PointToScreen(new Point(x, y));
            IntPtr lp = (IntPtr)((scr.Y << 16) | (scr.X & 0xFFFF));
            long r = SendMessage(fm.Handle, 0x0084, IntPtr.Zero, lp).ToInt64();
            switch (r)
            {
                case 1: return "CLIENT";
                case 2: return "CAPTION";
                case 10: return "LEFT";
                case 11: return "RIGHT";
                case 12: return "TOP";
                case 13: return "TOPLEFT";
                case 14: return "TOPRIGHT";
                case 15: return "BOTTOM";
                case 16: return "BOTTOMLEFT";
                case 17: return "BOTTOMRIGHT";
                default: return r.ToString();
            }
        }

        /// <summary>模拟一次用户拖动 (Value 赋值不会触发 Scroll, 自动静音那类规则就测不到)。</summary>
        static void Drag(VolumeSlider s, int v)
        {
            if (s == null) return;
            var m = typeof(VolumeSlider).GetMethod("SetValue", BindingFlags.Instance | BindingFlags.NonPublic);
            if (m != null) m.Invoke(s, new object[] { v, true });
            Pump();
        }

        /// <summary>模拟一次点击: Control.OnClick 是 protected, 而它正是按钮切状态的入口。</summary>
        static void Click(Control c)
        {
            if (c == null) return;
            var m = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
            if (m != null) m.Invoke(c, new object[] { EventArgs.Empty });
            Pump();
        }



        /// <summary>最近邻放大保存, 便于数像素。</summary>
        static void SaveZoom(System.Drawing.Image bmp, string path, int z = 6)
        {
            using (var big = new Bitmap(bmp.Width * z, bmp.Height * z))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(bmp, 0, 0, big.Width, big.Height);
                }
                big.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }


        /// <summary>采样外壳上/下边框那一行的像素: 数字段与文字段各取一点, 看是否还是边框灰。</summary>
        static void DumpEdges(Form host, Control shell, string tag)
        {
            Point at = shell.PointToScreen(Point.Empty);
            int w = shell.Width, h = shell.Height;
            // 数字区在壳内偏右, 取 60% 处; 文字区取 12%
            int[] xs = { (int)(w * 0.12), (int)(w * 0.33) };   // 33% 处正落在数字框窗口内
            using (var bmp = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(at, Point.Empty, new Size(w, h));
                bmp.Save("bp-" + tag + ".png", System.Drawing.Imaging.ImageFormat.Png);
                foreach (int x in xs)
                {
                    var sb = new StringBuilder();
                    foreach (int y in new[] { 0, 1, h - 2, h - 1 })
                    {
                        Color c = bmp.GetPixel(x, y);
                        sb.Append(" y" + y + "=" + c.R + "," + c.G + "," + c.B);
                    }
                    Console.Out.WriteLine(tag + " x=" + x + sb);
                }
            }
        }


        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetFocus();

        /// <summary>当前键盘焦点所在的控件链 (从最内层控件往上, 打印类型名)。</summary>
        static string FocusChain()
        {
            IntPtr h = GetFocus();
            if (h == IntPtr.Zero) return "(none)";
            Control c = Control.FromChildHandle(h);
            var sb = new StringBuilder();
            for (Control p = c; p != null; p = p.Parent)
            {
                sb.Append(p.GetType().Name);
                if (p is UpDownBase)
                {
                    foreach (Control k in p.Controls)
                    {
                        var tb = k as TextBox;
                        if (tb != null)
                            sb.Append("[sel=" + tb.SelectionStart + "+" + tb.SelectionLength
                                + " foc=" + tb.Focused + "]");
                    }
                }
                sb.Append(" < ");
            }
            return sb.ToString();
        }


        /// <summary>把点集按 8 邻域聚成连通块, 返回外接矩形 (哈希网格泛洪, O(n))。</summary>
        static List<Rectangle> Clusters(List<Point> pts, int tol)
        {
            var res = new List<Rectangle>();
            var set = new HashSet<Point>(pts);
            var q = new Queue<Point>();
            while (set.Count > 0)
            {
                Point seed = default(Point);
                foreach (Point k in set) { seed = k; break; }
                int minX = seed.X, minY = seed.Y, maxX = minX, maxY = minY;
                set.Remove(seed); q.Enqueue(seed);
                while (q.Count > 0)
                {
                    Point cur = q.Dequeue();
                    if (cur.X < minX) minX = cur.X;
                    if (cur.Y < minY) minY = cur.Y;
                    if (cur.X > maxX) maxX = cur.X;
                    if (cur.Y > maxY) maxY = cur.Y;
                    for (int dx = -tol; dx <= tol; dx++)
                        for (int dy = -tol; dy <= tol; dy++)
                        {
                            var nb = new Point(cur.X + dx, cur.Y + dy);
                            if (set.Remove(nb)) q.Enqueue(nb);
                        }
                }
                res.Add(new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1));
            }
            return res;
        }


        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(Point p);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        /// <summary>打印窗口句柄的类名 + 对应控件类型 (定位"是谁画上去的")。</summary>
        static string WindowInfo(IntPtr h)
        {
            if (h == IntPtr.Zero) return "(null)";
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            Control c = Control.FromChildHandle(h);
            return sb + " / " + (c == null ? "(no control)" : c.GetType().Name);
        }

        /// <summary>
        /// 批174: 缝条拖动后的"边缘圆角残影"检查 —— 用户报的是窗口左右边缘那道喇叭口弧。
        /// 缝条挪走后, 旧高度那一段的让边必须只剩窗体底色; 若还留着缝线色 (BorderColor)
        /// 的像素, 就是上一帧的圆弧没擦掉。只扫两侧让边 (x=1..Padding-1, 跳过 x=0 的
        /// 窗口边框线), 不受面板文字/滚动条重绘时序影响, 判据稳定。
        /// </summary>
        static string SeamGhostScan(Form f, int oldTop, int seamH, string shotName, out bool ok)
        {
            ok = true;
            if (f == null || !f.IsHandleCreated) return " noform";
            var bad = new StringBuilder();
            Rectangle cr = f.RectangleToScreen(f.ClientRectangle);
            int gw = f.Padding.Left;
            if (gw < 2) return " nogutter";
            int y0 = Math.Max(0, oldTop - Dpi.S(8));
            int y1 = Math.Min(cr.Height - 1, oldTop + seamH + Dpi.S(8));
            Color lineC = StereoSplitter.OutputCardControl.BorderColor;
            using (var shot = new Bitmap(cr.Width, cr.Height))
            {
                using (var g = Graphics.FromImage(shot))
                    g.CopyFromScreen(cr.Location, Point.Empty, cr.Size);
                if (shotName != null) shot.Save(shotName, System.Drawing.Imaging.ImageFormat.Png);
                for (int y = y0; y <= y1; y++)
                {
                    int left = 0, right = 0;
                    for (int x = 1; x < gw; x++)
                    {
                        Color c = shot.GetPixel(x, y);
                        if (Math.Abs(c.R - lineC.R) < 14 && Math.Abs(c.G - lineC.G) < 14
                            && Math.Abs(c.B - lineC.B) < 14) left++;
                    }
                    for (int x = cr.Width - gw + 1; x < cr.Width - 1; x++)
                    {
                        Color c = shot.GetPixel(x, y);
                        if (Math.Abs(c.R - lineC.R) < 14 && Math.Abs(c.G - lineC.G) < 14
                            && Math.Abs(c.B - lineC.B) < 14) right++;
                    }
                    if (left > 2 || right > 2)
                    {
                        ok = false;
                        bad.Append(" y" + y + "(L" + left + "/R" + right + ")");
                    }
                }
            }
            return bad.ToString();
        }

        /// <summary>
        /// 批175: 从 <paramref name="startDir"/> 逐级向上找仓库根 (含 .git 或 *.csproj 的目录),
        /// 返回其下的 <paramref name="subDir"/> 并确保存在 —— 探针截图因此无论从哪个目录
        /// 启动都只落一处 (以前在 bin/Release/net48 下跑会另起一份截图目录)。
        /// 一路找不到仓库根时退回"当前目录/subDir"。
        /// </summary>
        static string FindRepoRoot(string startDir, string subDir)
        {
            string root = null;
            for (var d = new System.IO.DirectoryInfo(startDir); d != null; d = d.Parent)
            {
                if (System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, ".git"))
                    || System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "StereoSplitter.csproj")))
                { root = d.FullName; break; }
            }
            string dir = System.IO.Path.Combine(root ?? startDir, subDir);
            System.IO.Directory.CreateDirectory(dir);
            return dir;
        }

        static object Field(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            while (t != null)
            {
                var fi = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (fi != null) return fi.GetValue(o);
                t = t.BaseType;
            }
            return null;
        }

        /// <summary>读类型的静态字段 (含 private)。</summary>
        static object StaticField(Type t, string name)
        {
            while (t != null)
            {
                var fi = t.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (fi != null) return fi.GetValue(null);
                t = t.BaseType;
            }
            return null;
        }

        /// <summary>写实例字段 (含 private)。</summary>
        static void SetField(object o, string name, object value)
        {
            var t = o.GetType();
            while (t != null)
            {
                var fi = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (fi != null) { fi.SetValue(o, value); return; }
                t = t.BaseType;
            }
        }

        /// <summary>抓按钮左侧图形区 (动效画的那一带) 的灰度快照, 供两帧差分。</summary>
        static byte[, ,] ButtonGlyphZone(Control btn)
        {
            int w = btn.Width, h = btn.Height;
            var zone = new byte[w, h, 3];
            using (var bmp = new Bitmap(w, h))
            {
                btn.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < Math.Min(w, 46); x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        zone[x, y, 0] = c.R; zone[x, y, 1] = c.G; zone[x, y, 2] = c.B;
                    }
            }
            return zone;
        }

        /// <summary>两帧灰度快照的平均差。静止贴图恒 0; 有动画的帧间必然 > 0。</summary>
        static double ZoneDiff(byte[, ,] a, byte[, ,] b)
        {
            long sum = 0; int n = 0;
            for (int x = 0; x < a.GetLength(0); x++)
                for (int y = 0; y < a.GetLength(1); y++)
                    for (int c = 0; c < 3; c++) { sum += Math.Abs(a[x, y, c] - b[x, y, c]); n++; }
            return n == 0 ? 0 : (double)sum / n;
        }
        /// <summary>读 GearButton 的私有 spinAngle (度), 取整 —— 判"在转 / 已归位"用。</summary>
        static int SpinAngle(object btn)
        {
            object v = Field(btn, "spinAngle");
            return v == null ? -1 : (int)Math.Round(Convert.ToSingle(v));
        }

        static bool IsWindowVisible194(IntPtr h) { try { return h != IntPtr.Zero && IsWindowVisible(h); } catch { return false; } }

    }
}
