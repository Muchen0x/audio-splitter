using System;

namespace StereoSplitter
{
    /// <summary>
    /// 批205 (审查 P1-7): 一路管线的"当前代对象"槽位 —— 替换、清空与热更新全部收口到同一把锁。
    ///
    /// <para>旧实现里 <c>if (Provider != null) Provider.Gain = g;</c> 有两个真实缺陷:</para>
    /// <list type="bullet">
    /// <item><b>检查后被清空的空引用窗口</b>: 判空与赋值之间, 重建线程可能已经
    /// <c>TeardownPipeline()</c> 把 <c>Provider</c> 置 null —— 条件为真、下一行就 NRE,
    /// 异常会顺着 UI 线程的音量滑块事件冒出去。</item>
    /// <item><b>更新落到旧代次</b>: 就算没崩, 写进去的也可能是已经被拆掉的那一代 provider,
    /// 用户改了音量却"没反应", 而新一代管线用的是启动时的旧值。</item>
    /// </list>
    ///
    /// <para>本类把三件事放进同一临界区: <see cref="Publish"/> (换新代)、<see cref="Clear"/>
    /// (拆掉)、<see cref="Apply"/> (热更新)。热更新在锁内先取当前代对象再改, 因此
    /// 不存在"取到 null 之后才判空"的窗口; <see cref="Generation"/> 每次换代自增,
    /// 调用方可用它识别"我这次更新是不是落在最新一代上"。</para>
    ///
    /// <para>重建线程在锁外装配新管线 (BuildPipeline 可能耗时几十毫秒), 只在提交瞬间持锁,
    /// 所以 UI 线程的热更新不会被装配过程卡住。</para>
    /// </summary>
    /// <typeparam name="T">被托管的当前代对象 (本项目里是 DriftCorrectingProvider)。</typeparam>
    sealed class HotUpdateSlot<T> where T : class
    {
        readonly object sync = new object();
        T current;
        int generation;

        /// <summary>当前代对象 (可能为 null: 管线已拆 / 正在重建)。读取同样持锁。</summary>
        public T Current { get { lock (sync) return current; } }

        /// <summary>代次: 每次 Publish / Clear 自增。用于判断一次热更新是否落在最新一代。</summary>
        public int Generation { get { lock (sync) return generation; } }

        /// <summary>提交新一代对象 (重建成功 / 首次装配)。null 等价于 <see cref="Clear"/>。</summary>
        public void Publish(T next)
        {
            Publish(next, null);
        }

        /// <summary>
        /// 提交新一代对象, 并在同一临界区内把**最新记录值**重灌到新对象上。
        /// <para>这是堵住"重建读旧值"窗口的关键: 重建线程在锁外读记录值 (gainNow / masterNow /
        /// drift) 装配新管线, 若期间插进来一次热更新, 新对象就会带着旧值上线; 而那次热更新
        /// 看到的还是旧代对象 (更新等于丢了)。把 <paramref name="prime"/> 放进锁内、且排在
        /// 换引用之后, 任何"先于本次提交"的热更新记录值都会被重灌, 之后的则直接落到新对象上。</para>
        /// </summary>
        public void Publish(T next, Action<T> prime)
        {
            if (next == null) { Clear(); return; }
            lock (sync)
            {
                current = next;
                generation++;
                if (prime != null) prime(next);
            }
        }

        /// <summary>拆掉当前代 (管线拆除 / 挂起 / Dispose)。幂等。</summary>
        public void Clear()
        {
            lock (sync)
            {
                if (current == null) return;
                current = null;
                generation++;
            }
        }

        /// <summary>
        /// 对当前代对象做一次热更新: 锁内取对象 → 判空 → 应用。
        /// <para>返回 <see cref="HotUpdateResult"/>: Applied = 确实写到了当前代;
        /// NoTarget = 当前没有对象 (管线在重建/已拆, 调用方应提示需停→开始);
        /// Stale = 取到的对象在应用前已被换掉 (极罕见, 调用方可重试一次)。</para>
        /// <para><paramref name="apply"/> 在锁内执行 —— 它只做字段赋值这类极短操作,
        /// 绝不能在回调里等别的锁或做 IO。</para>
        /// </summary>
        public HotUpdateResult Apply(Action<T> apply)
        {
            if (apply == null) return HotUpdateResult.NoTarget;
            lock (sync)
            {
                var target = current;
                if (target == null) return HotUpdateResult.NoTarget;
                int gen = generation;
                apply(target);
                // apply 内部若触发了换代 (理论上不会: 换代只走 Publish/Clear, 都持同一把锁),
                // 这里能立刻发现并如实报告, 不把"写到了旧代"当成成功。
                return generation == gen ? HotUpdateResult.Applied : HotUpdateResult.Stale;
            }
        }

        /// <summary>
        /// 先记录新值再应用: <paramref name="record"/> 与 <paramref name="apply"/> 在同一临界区内执行。
        /// <para>这是"热更新值"与"重建时重灌的值"之间的关键顺序 —— 重建线程读记录值
        /// (<c>gainNow</c> / <c>masterNow</c> / <c>drift</c>) 与换 provider 之间若被插进来一次
        /// 热更新, 就会出现"记录值是新的、但新一代 provider 拿的是旧值"。把记录也放进锁内,
        /// 记录与生效之间就没有缝隙。</para>
        /// </summary>
        public HotUpdateResult RecordAndApply(Action record, Action<T> apply)
        {
            lock (sync)
            {
                if (record != null) record();
                if (apply == null) return HotUpdateResult.NoTarget;
                var target = current;
                if (target == null) return HotUpdateResult.NoTarget;
                int gen = generation;
                apply(target);
                return generation == gen ? HotUpdateResult.Applied : HotUpdateResult.Stale;
            }
        }
    }

    /// <summary>一次热更新的落点。</summary>
    enum HotUpdateResult
    {
        /// <summary>已写到当前代对象。</summary>
        Applied,
        /// <summary>当前没有对象 (管线已拆 / 正在重建)。</summary>
        NoTarget,
        /// <summary>应用过程中代次变了, 值可能落在旧代上 (调用方可重试)。</summary>
        Stale
    }
}
