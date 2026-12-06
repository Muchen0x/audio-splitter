using System;
using System.Collections.Generic;

namespace StereoSplitter.Devices
{
    /// <summary>
    /// 基线登记的来源。订阅失败时只有 <see cref="NewlyRecorded"/> 才允许撤销 ——
    /// 沿用下来的历史基线一旦删掉, 原始音量/静音就再也还原不回去了。
    /// </summary>
    internal enum BaselineOrigin
    {
        /// <summary>没有登记 (绑定无效或设备 ID 为空)。</summary>
        None,
        /// <summary>本次新建的基线。</summary>
        NewlyRecorded,
        /// <summary>沿用此前"还原失败"而保留下来的旧基线。</summary>
        ExistingRetained
    }

    /// <summary>
    /// 端点还原基线台账 (批204, 纯内存, 不碰 COM)。
    ///
    /// <para>记录的是"本次分流开始时该设备的音量/静音", 只有**还原被设备接受**之后才删除;
    /// 还原失败必须保留, 下一次停止/重绑时按**最初**的基线重试 (否则会把我们自己写进去的值
    /// 当成原值, 变成"把 20% 还原成 20%")。</para>
    ///
    /// <para>抽出来单独成类的原因: 旧实现把这份账本埋在 <c>ChannelBindingSet</c> 里, 而那个类
    /// 构造绑定就必须打开真实端点, 于是"订阅失败会不会误删历史基线"这条语义既没法自检也没法
    /// 探针覆盖。这里只管"记 / 取 / 撤销 / 删除"四件事, 语义可以脱离声卡钉死。</para>
    /// </summary>
    internal sealed class EndpointBaselineLedger
    {
        sealed class Entry
        {
            public float Volume;
            public bool Mute;
        }

        readonly Dictionary<string, Entry> map =
            new Dictionary<string, Entry>(StringComparer.Ordinal);
        // 保持登记顺序, 让"还剩哪几台没还原"的日志顺序稳定
        readonly List<string> order = new List<string>();

        /// <summary>还剩多少台设备的基线没被还原成功。</summary>
        public int Count { get { return map.Count; } }

        /// <summary>仍有基线的设备 ID (按登记顺序)。</summary>
        public IList<string> DeviceIds { get { return order; } }

        /// <summary>
        /// 登记或沿用基线。已登记过 → 沿用旧值 (不取当前值, 否则会被我们写过的值污染),
        /// 并通过 out 参数把**应当用作还原目标**的值带回去。
        /// </summary>
        public BaselineOrigin AdoptOrRecord(string deviceId, float volumeEntered, bool muteEntered,
            out float volume, out bool mute)
        {
            volume = volumeEntered;
            mute = muteEntered;
            if (string.IsNullOrEmpty(deviceId)) return BaselineOrigin.None;

            Entry e;
            if (map.TryGetValue(deviceId, out e))
            {
                volume = e.Volume;
                mute = e.Mute;
                return BaselineOrigin.ExistingRetained;
            }
            map[deviceId] = new Entry { Volume = volumeEntered, Mute = muteEntered };
            order.Add(deviceId);
            return BaselineOrigin.NewlyRecorded;
        }

        /// <summary>取某设备保留的基线 (没有则返回 false)。</summary>
        public bool TryGet(string deviceId, out float volume, out bool mute)
        {
            volume = 0f;
            mute = false;
            if (string.IsNullOrEmpty(deviceId)) return false;
            Entry e;
            if (!map.TryGetValue(deviceId, out e)) return false;
            volume = e.Volume;
            mute = e.Mute;
            return true;
        }

        /// <summary>
        /// 通知订阅失败时调用: 只撤销**本次新建**的基线。
        /// 沿用下来的历史基线必须保留 —— 它是上一次还原失败后留的重试目标, 删掉就再也还原不回去。
        /// </summary>
        public bool DiscardIfNew(string deviceId, BaselineOrigin origin)
        {
            if (origin != BaselineOrigin.NewlyRecorded) return false;
            return Remove(deviceId);
        }

        /// <summary>还原成功 (或确认不再需要) 时删除基线。</summary>
        public bool Remove(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;
            order.Remove(deviceId);
            return map.Remove(deviceId);
        }

        public void Clear()
        {
            map.Clear();
            order.Clear();
        }
    }
}
