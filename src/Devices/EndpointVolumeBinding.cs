using System;
using NAudio.CoreAudioApi;

namespace StereoSplitter.Devices
{
    /// <summary>
    /// 单个端点的音量/静音绑定。
    ///
    /// 与旧实现的关键差别: 持有一个**自己新建**的 MMDevice (catalog.Open(id)),
    /// 因此可以安全地在自己 Dispose 时释放, 不会波及设备列表里的其它实例,
    /// 也不会出现 "COM 对象与其基础 RCW 分开后就不能再使用"。
    ///
    /// 所有 COM 调用都走 Fail 兜底: 设备被拔/端点失效时标记 Failed 并抛一次 Invalidated,
    /// 由上层解绑并提示, 不再把异常泄漏到调用栈深处。
    /// </summary>
    sealed class EndpointVolumeBinding : IDisposable
    {
        readonly Action<string> log;
        readonly string role;
        MMDevice device;
        AudioEndpointVolume vol;
        AudioEndpointVolumeNotificationDelegate handler;

        /// <summary>绑定时的原静音状态 (解绑/停止时按需还原)。</summary>
        public bool MuteEntered { get; private set; }
        /// <summary>静音是否被我们改动过 (未改动则解绑时无需还原)。</summary>
        public bool MuteApplied { get; private set; }
        /// <summary>应用已知的端点静音基线; 通知里与之不等 = 外部改动。</summary>
        public bool LastMuteWeWrote { get; set; }
        /// <summary>绑定时的原音量 (停止时无条件还原)。</summary>
        public float VolumeEntered { get; private set; }

        public string DeviceId { get; private set; }
        public string DeviceName { get; private set; }
        public string Role { get { return role; } }
        public bool Failed { get; private set; }

        public bool IsValid
        {
            get { return vol != null && device != null && !Failed; }
        }

        public event Action<EndpointVolumeBinding> Invalidated;

        /// <param name="device">由 DeviceCatalog.Open 新建的独立实例, 所有权转移给本对象</param>
        public EndpointVolumeBinding(MMDevice device, string role, Action<string> log)
        {
            this.log = log;
            this.role = role;
            this.device = device;

            try
            {
                DeviceId = device.ID;
                DeviceName = DeviceCatalog.SafeName(device);
                vol = device.AudioEndpointVolume;
                MuteEntered = vol.Mute;
                LastMuteWeWrote = MuteEntered;
                MuteApplied = false;
                VolumeEntered = vol.MasterVolumeLevelScalar;
            }
            catch (Exception ex)
            {
                DeviceId = device != null ? TryId(device) : null;
                DeviceName = DeviceCatalog.SafeName(device);
                Fail(ex);
            }
        }

        static string TryId(MMDevice d)
        {
            try { return d.ID; } catch { return null; }
        }

        /// <summary>F-23: 订阅通知的结果。false = 订阅失败(对象已 Failed), 调用方不得把它当可用绑定。</summary>
        public bool Subscribe(Action<AudioVolumeNotificationData> onNotify)
        {
            if (!IsValid || onNotify == null) return IsValid && onNotify == null;  // 无回调: 视为"无需订阅"的成功
            try
            {
                handler = delegate (AudioVolumeNotificationData data)
                {
                    try { onNotify(data); }
                    catch (Exception ex)
                    {
                        // 业务侧异常在通知线程上吞掉, 但要留痕 (与 Fail() 走同一 log 通道, 那里也允许在通知线程调)
                        try { if (log != null) log("[警告] 端点音量通知处理失败(" + (DeviceName ?? "?") + "): " + ex.Message); } catch { }
                    }
                };
                vol.OnVolumeNotification += handler;
                return IsValid;
            }
            catch (Exception ex) { Fail(ex); return false; }
        }

        // ---------------- 读写 ----------------

        public float ReadVolume()
        {
            if (!IsValid) return 0f;
            try { return vol.MasterVolumeLevelScalar; }
            catch (Exception ex) { Fail(ex); return 0f; }
        }

        public bool ReadMuted()
        {
            if (!IsValid) return false;
            try { return vol.Mute; }
            catch (Exception ex) { Fail(ex); return false; }
        }

        /// <summary>写端点音量 (0..1)。失败返回 false 并置 Failed。</summary>
        public bool WriteVolume(float scalar)
        {
            if (!IsValid) return false;
            try
            {
                vol.MasterVolumeLevelScalar = scalar;
                return true;
            }
            catch (Exception ex) { Fail(ex); return false; }
        }

        /// <summary>
        /// 批240 (审查 A1): 读端点**当前的真实电平** (dB, <c>MasterVolumeLevel</c>)。
        /// <para><b>为什么不能靠 VolumeRange 推</b>: 批239 在本机 10 个渲染端点实测,
        /// <c>MasterVolumeLevelScalar</c> **不是**在 <c>VolumeRange</c> 内按 dB 线性 ——
        /// 预测值与实测偏差 14~52 dB。真实关系近似 <c>dB ≈ k·log10(标量)</c> (每减半约 −10.4dB),
        /// 且与设备自己的量程跨度基本无关。所以凡是要把 dB 与百分比互相换算的地方, 一律读真实
        /// dB, 不再用"量程 ÷ 100"当尺子。</para>
        /// <para>返回 false = 读不到 (绑定失效/接口不支持), 调用方必须按"未知"处理, 不能瞎猜。</para>
        /// </summary>
        public bool ReadLevelDb(out double db)
        {
            db = 0;
            if (!IsValid) return false;
            try
            {
                float v = vol.MasterVolumeLevel;
                if (float.IsNaN(v) || float.IsInfinity(v)) return false;
                db = v;
                return true;
            }
            catch (Exception ex) { Fail(ex); return false; }
        }

        /// <summary>
        /// 批240: 端点音量拉满时对应的电平 (dB, <c>VolumeRange.MaxDecibels</c>)。
        /// <para>用来算"这一路还能往上加多少 dB" —— 余量 = 上限 − 当前电平, 不需要任何模型。
        /// 实测所有设备的上限都是 0dB, 但仍按设备实际读, 不写死。</para>
        /// </summary>
        public bool ReadMaxLevelDb(out double maxDb)
        {
            maxDb = 0;
            if (!IsValid) return false;
            try
            {
                AudioEndpointVolumeVolumeRange r = vol.VolumeRange;
                double m = r.MaxDecibels;
                if (double.IsNaN(m) || double.IsInfinity(m)) return false;
                maxDb = m;
                return true;
            }
            catch (Exception ex) { Fail(ex); return false; }
        }

        /// <summary>
        /// 批246 (偏音排查 P1-4): 端点内部各通道电平差超过此值 (dB) 即判定 Windows 声音属性存在平衡偏移。
        /// </summary>
        public const double ChannelSkewThresholdDb = 0.5;

        /// <summary>
        /// 批246: 纯逻辑判定端点各物理声道电平（dB）是否存在左右/多声道平衡偏移。
        /// 仅用于只读诊断，绝不擅自改动用户系统平衡设置。
        /// </summary>
        internal static bool EvaluateChannelBalance(float[] channelDb, out double maxDiffDb, out string detail)
        {
            maxDiffDb = 0.0;
            detail = null;
            if (channelDb == null || channelDb.Length < 2) return false;
            double lo = double.MaxValue, hi = double.MinValue;
            int valid = 0;
            for (int i = 0; i < channelDb.Length; i++)
            {
                float v = channelDb[i];
                if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                valid++;
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            if (valid < 2) return false;
            maxDiffDb = hi - lo;
            if (maxDiffDb <= ChannelSkewThresholdDb) return false;

            if (channelDb.Length == 2)
                detail = string.Format("L={0:0.0}dB / R={1:0.0}dB (差 {2:0.0} dB)",
                    channelDb[0], channelDb[1], maxDiffDb);
            else
                detail = string.Format("{0} 声道范围 {1:0.0}~{2:0.0}dB (最大差 {3:0.0} dB)",
                    channelDb.Length, lo, hi, maxDiffDb);
            return true;
        }

        /// <summary>
        /// 批246 (偏音排查 P1-4): 只读巡检端点内部声道平衡。
        /// <para><c>MasterVolumeLevelScalar</c> 会保留 Windows 声音属性里隐藏的左右平衡比例；
        /// 若用户曾在系统声音面板把某台音箱拉偏，本程序软件全链路即使完全对称也会持续偏音。
        /// 本方法只读不改、异常静默（绝不触发 <see cref="Fail"/>），发现偏移超过 0.5dB 时打告警提示。</para>
        /// </summary>
        public bool CheckChannelBalance(out double diffDb, out string summary)
        {
            diffDb = 0.0;
            summary = null;
            if (!IsValid) return false;
            try
            {
                var chs = vol.Channels;
                if (chs == null || chs.Count < 2) return false;
                var dbs = new float[chs.Count];
                for (int i = 0; i < chs.Count; i++) dbs[i] = chs[i].VolumeLevel;
                if (!EvaluateChannelBalance(dbs, out diffDb, out summary)) return false;
                if (log != null)
                    log("[警告] " + role + "端点(" + (DeviceName ?? "?") + ")在 Windows 声音属性中存在声道平衡偏移: "
                        + summary + "；这会导致持续偏音，请在系统声音设置中将该设备左右平衡归平");
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>写端点静音, 同步维护 LastMuteWeWrote / MuteApplied 基线。</summary>
        public bool WriteMute(bool mute)
        {
            if (!IsValid) return false;
            try
            {
                vol.Mute = mute;
                LastMuteWeWrote = vol.Mute;
                MuteApplied = (vol.Mute != MuteEntered);
                return true;
            }
            catch (Exception ex) { Fail(ex); return false; }
        }

        // ---------------- 还原 ----------------

        /// <summary>还原绑定前的端点音量 (无条件写回, 与原实现一致)。</summary>
        public void RestoreVolume()
        {
            if (!IsValid) return;
            try { vol.MasterVolumeLevelScalar = VolumeEntered; }
            catch (Exception ex) { Fail(ex); }
        }

        /// <summary>
        /// 还原静音: 当前值与基线不同才写 (相同则不碰, 避免无意义的设备改动)。
        /// 判据用"当前 != 基线"而不是 MuteApplied 旗标 —— 用户/系统在运行期间改过静音时,
        /// 旗标是 false, 但那恰恰是需要还原的情形。
        /// </summary>
        public void RestoreMuteIfApplied()
        {
            if (!IsValid) return;
            try
            {
                if (vol.Mute != MuteEntered) vol.Mute = MuteEntered;
                LastMuteWeWrote = vol.Mute;
                MuteApplied = false;
            }
            catch (Exception ex) { Fail(ex); }
        }

        /// <summary>
        /// 沿用外部记录下来的"进入时原值"作为还原基线 (不自取当前值)。
        /// 用于: 运行中重绑 / 上一次还原没被设备接受时重试 —— 否则基线会被
        /// 我们自己写过的值污染, 变成"把 20% 还原成 20%"。
        /// </summary>
        public void AdoptBaseline(float volume, bool mute)
        {
            VolumeEntered = volume;
            MuteEntered = mute;
            LastMuteWeWrote = mute;
            MuteApplied = false;
        }

        /// <summary>
        /// 复位基线: 重新以当前设备值为"进入时的原值"。
        /// 用于换绑/重绑场景, 避免把上一次绑定前的旧值当成本次还原目标。
        /// </summary>
        public void RebaseEnteredState()
        {
            if (!IsValid) return;
            try
            {
                MuteEntered = vol.Mute;
                LastMuteWeWrote = MuteEntered;
                MuteApplied = false;
                VolumeEntered = vol.MasterVolumeLevelScalar;
            }
            catch (Exception ex) { Fail(ex); }
        }

        // ---------------- 失效 ----------------

        void Fail(Exception ex)
        {
            if (Failed) return;
            Failed = true;
            if (log != null)
                log("[警告] " + role + "端点操作失败(" + (DeviceName ?? "?") + "): " + ex.Message + "；该端点绑定已失效");
            var h = Invalidated;
            if (h != null) { try { h(this); } catch { } }
        }

        public void Dispose()
        {
            if (vol != null && handler != null)
            {
                try { vol.OnVolumeNotification -= handler; } catch { }
            }
            handler = null;
            vol = null;

            // 自建实例 → 可以安全释放 (旧实现不敢 Dispose, 正是因为它与设备列表共享)
            if (device != null)
            {
                try { device.Dispose(); } catch { }
                device = null;
            }
        }
    }
}
