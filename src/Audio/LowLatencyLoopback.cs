using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace StereoSplitter
{
    /// <summary>
    /// Windows MMCSS（多媒体类调度器服务）音频线程优先级提升封装（批243）。
    /// <para>将捕获回调线程与各路渲染回调线程注册到 <c>"Pro Audio"</c> 任务类别，
    /// 显著降低桌面高负载/窗口切换时的线程唤醒抖动，为压低内部缓冲目标提供调度余量。</para>
    /// </summary>
    static class MmcssThreadBoost
    {
        public const string DefaultTaskName = "Pro Audio";

        [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

        [DllImport("avrt.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

        /// <summary>
        /// 为当前线程申请 MMCSS 优先级提升。失败/不支持环境静默返回 <see cref="IntPtr.Zero"/>，绝不抛异常。
        /// 退出线程时 Windows 会自动回收句柄；也可在同一线程调用 <see cref="TryRevert"/> 主动归还。
        /// </summary>
        public static IntPtr TryBoostCurrentThread(string taskName = DefaultTaskName)
        {
            if (string.IsNullOrEmpty(taskName)) taskName = DefaultTaskName;
            try
            {
                uint taskIndex = 0;
                return AvSetMmThreadCharacteristicsW(taskName, ref taskIndex);
            }
            catch (DllNotFoundException) { return IntPtr.Zero; }
            catch (EntryPointNotFoundException) { return IntPtr.Zero; }
            catch { return IntPtr.Zero; }
        }

        public static bool TryRevert(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return false;
            try { return AvRevertMmThreadCharacteristics(handle); }
            catch { return false; }
        }
    }

    /// <summary>
    /// 可控缓冲深度的 WASAPI 环回捕获（批243）。
    /// <para>NAudio 内置的 <c>WasapiLoopbackCapture</c> 硬编码 100ms 缓冲（轮询休眠 ≈50ms），
    /// 造成捕获端每次整块交货间隔高达 35~50ms，迫使下游时钟环硬托底 60ms。
    /// 本类直接继承 <see cref="WasapiCapture"/> 并按延迟档位把捕获缓冲压至 16~40ms（轮询 ≈8~20ms），
    /// 同时保留共享环回标志 <see cref="AudioClientStreamFlags.Loopback"/>，兼容全部虚拟/板载/USB/HDMI 端点。</para>
    /// </summary>
    sealed class LowLatencyLoopbackCapture : WasapiCapture
    {
        public const int MinCaptureBufferMs = 16;
        public const int MaxCaptureBufferMs = 100;

        public readonly int RequestedBufferMs;

        public LowLatencyLoopbackCapture(MMDevice captureDevice, int bufferMs)
            : base(captureDevice, false, ClampBufferMs(bufferMs))
        {
            RequestedBufferMs = ClampBufferMs(bufferMs);
        }

        public static int ClampBufferMs(int ms)
        {
            if (ms < MinCaptureBufferMs) return MinCaptureBufferMs;
            if (ms > MaxCaptureBufferMs) return MaxCaptureBufferMs;
            return ms;
        }

        protected override AudioClientStreamFlags GetAudioClientStreamFlags()
        {
            return AudioClientStreamFlags.Loopback;
        }
    }

    /// <summary>
    /// 低延迟档位定标与传输分层缓冲纯计算（批243）。
    /// <para>分离三层约束：
    /// 1) 档位基准（标准/低 保持 100/80ms 兼容，极低/超低/极限 在低延迟捕获支撑下压至 45/30/22ms）；
    /// 2) 传输层保底（存在蓝牙输出时整会话内部目标抬升至 ≥80ms，防止蓝牙 2 小时锯齿欠载且保证各路校准基准严格一致）；
    /// 3) 捕获节拍自适应（实测捕获端大块交货时给出安全下限，防止隐性欠载）。</para>
    /// </summary>
    static class LatencyTuner
    {
        /// <summary>含蓝牙输出时的内部时钟目标保底 (ms)：覆盖 2 小时发声长跑实测的蓝牙抖动锯齿，且全路一致不引入校准偏移。</summary>
        public const int BluetoothMinDriftTargetMs = 80;
        public const int MaxDriftTargetMs = 100;

        /// <summary>按档位选择环回捕获缓冲时长 (ms)：标准 40 / 低 30 / 极低·超低 20 / 极限 16。</summary>
        public static int CaptureBufferMs(int preMs, int outMs)
        {
            if (preMs >= 100 || outMs >= 50) return 40;
            if (preMs >= 50 || outMs >= 30) return 30;
            if (preMs >= 15 || outMs >= 10) return 20;
            return 16;
        }

        /// <summary>
        /// 各档位在有线/USB 下的时钟环稳态目标 (ms)：
        /// 标准 100 / 低 80（兼容旧档位） / 极低 45 / 超低 30 / 极限 22。
        /// </summary>
        public static int DriftTargetMs(int preMs, int outMs)
        {
            if (preMs >= 100 || outMs >= 50) return 100;
            if (preMs >= 50 || outMs >= 30) return 80;
            if (preMs >= 25 || outMs >= 20) return 45;
            if (preMs >= 15 || outMs >= 10) return 30;
            return 22;
        }

        /// <summary>
        /// 起播预拉取余量 (ms)：随目标档位等比缩放（15~40ms），保证填充目标恒低于 2× 削峰线。
        /// 100/80ms 档仍保持 40ms；45/30/22ms 档分别收敛到 22/15/15ms。
        /// </summary>
        public static int PrePullGuardMsFor(int driftTargetMs)
        {
            int g = driftTargetMs / 2;
            if (g > 40) g = 40;
            if (g < 15) g = 15;
            return g;
        }

        /// <summary>
        /// 运行期生效的时钟目标 (ms)：综合档位基准、蓝牙保底与捕获端实测回调间隔。
        /// </summary>
        public static int EffectiveDriftTargetMs(int preMs, int outMs, bool hasBluetooth,
            double observedCaptureGapMs = 0.0)
        {
            int target = DriftTargetMs(preMs, outMs);
            if (hasBluetooth && target < BluetoothMinDriftTargetMs)
                target = BluetoothMinDriftTargetMs;
            if (observedCaptureGapMs > 0.0 && !double.IsNaN(observedCaptureGapMs) && !double.IsInfinity(observedCaptureGapMs))
            {
                int cadenceFloor = (int)Math.Ceiling(observedCaptureGapMs * 1.6 + outMs * 0.5);
                if (cadenceFloor > MaxDriftTargetMs) cadenceFloor = MaxDriftTargetMs;
                if (cadenceFloor > target) target = cadenceFloor;
            }
            if (target > MaxDriftTargetMs) target = MaxDriftTargetMs;
            return target;
        }
    }

    /// <summary>
    /// 捕获端回调节拍观测器（仅在捕获线程单线程写入，零分配）：
    /// 记录起播后前 <see cref="WindowSize"/> 次有效数据到达间隔，输出中位数与 P95 供日志与自适应诊断。
    /// </summary>
    sealed class CaptureCadenceTracker
    {
        public const int WindowSize = 20;
        readonly double[] gapsMs = new double[WindowSize];
        long lastTs;
        int count;
        bool reported;

        /// <summary>喂入一次有效捕获到达时间戳；集满 <see cref="WindowSize"/> 个间隔的那一次返回 true。</summary>
        public bool NoteTick(long timestamp)
        {
            if (reported) return false;
            if (lastTs == 0) { lastTs = timestamp; return false; }
            double ms = (timestamp - lastTs) * 1000.0 / Stopwatch.Frequency;
            lastTs = timestamp;
            if (ms <= 0.0 || ms > 500.0) return false;
            gapsMs[count++] = ms;
            if (count >= WindowSize)
            {
                reported = true;
                return true;
            }
            return false;
        }

        public void Summarize(out double medianMs, out double p95Ms)
        {
            medianMs = 0.0;
            p95Ms = 0.0;
            if (count <= 0) return;
            var copy = new double[count];
            Array.Copy(gapsMs, copy, count);
            Array.Sort(copy);
            medianMs = copy[count / 2];
            int p95Idx = (int)Math.Ceiling(count * 0.95) - 1;
            if (p95Idx < 0) p95Idx = 0;
            if (p95Idx >= count) p95Idx = count - 1;
            p95Ms = copy[p95Idx];
        }
    }
}
