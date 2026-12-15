using System;
using System.Collections.Generic;

namespace StereoSplitter
{
    /// <summary>
    /// 批205 (审查 P1-7): 延迟热更新的两阶段编排 —— 先对**所有路**预校验, 全部通过才逐路提交;
    /// 提交阶段任一路失败, 就把已改的路回滚到旧值。
    ///
    /// <para>旧实现是"边校验边提交":</para>
    /// <code>
    /// for (int i = 0; i &lt; specs.Count; i++) {
    ///     var fresh = FindSinkByKey(...);
    ///     if (fresh == null) return false;
    ///     if (!sinks[i].SetDelayMs(fresh.DelayMs)) return false;   // ← 前几路已经是新值
    /// }
    /// </code>
    /// <para>第 2 路失败时第 1 路已经生效, 返回 false 却留下半套新延迟: 界面上"没生效",
    /// 实际有一路变了; 运行规格 <c>specs[i].DelayMs</c> 也只同步了前半段, 之后
    /// <c>SetRouting</c> 的"延迟不可热换"校验与看门狗读到的都是互相矛盾的值。</para>
    ///
    /// <para>本类把这条路径拆成两步:</para>
    /// <list type="number">
    /// <item><b>预校验</b>: 每一路都要能在新模型里按稳定键找到、目标值合法、
    /// 且该路当前可改 (管线在位 / 设备未失联 / 路由快照一致)。任一路不过 → 整体拒绝,
    /// <b>一路都不改</b>。</item>
    /// <item><b>提交</b>: 逐路改延迟线目标。中途失败 → 按旧值回滚已改的路;
    /// 回滚也失败则如实上报 <see cref="DelayBatchOutcome.RollbackFailed"/>,
    /// 调用方必须触发整链路重建, 不许在界面上假装全部成功。</item>
    /// </list>
    ///
    /// <para>抽成纯逻辑是为了能在没有声卡的机器上钉死语义 —— 真实链路的
    /// <c>SetDelayMs</c> 依赖端点与延迟线实例, 没法在自检里造出"第二路失败"。</para>
    /// </summary>
    static class DelayBatch
    {
        /// <summary>延迟合法范围 (与 UI 数字框、配置编解码、延迟线目标上限保持一致)。</summary>
        public const int MinMs = 0;
        public const int MaxMs = 2000;
        /// <summary>批242: 0.1 ms 刻度上限 (2000.0 ms = 20000)。</summary>
        public const int MaxTenthMs = MaxMs * 10;

        /// <summary>
        /// 一路延迟的可编排视图: 当前值 + 预校验 + 提交 + 回滚。
        /// <para>真实链路里这三个委托分别对应 <c>SinkRuntime</c> 的状态检查与
        /// <c>SetDelayTenthMs</c>; 自检里可以直接注入失败。</para>
        /// </summary>
        public sealed class Route
        {
            /// <summary>稳定键 (设备 + 声道规格), 与 RoutingModel.SinkSpecs 的 Key 同一套。</summary>
            public string Key;
            /// <summary>当前运行中的延迟 (默认单位 ms; 若设置 <see cref="MaxTarget"/> = <see cref="MaxTenthMs"/> 则为 0.1 ms)。</summary>
            public int CurrentMs;
            /// <summary>本路目标上限 (默认 <see cref="MaxMs"/> = 2000; 引擎按 0.1ms 刻度传 <see cref="MaxTenthMs"/>)。</summary>
            public int MaxTarget = MaxMs;
            /// <summary>预校验: 该路现在能不能改延迟 (不改任何状态)。</summary>
            public Func<int, bool> Validate;
            /// <summary>提交新值; 返回 false = 提交失败。</summary>
            public Func<int, bool> Commit;
            /// <summary>回滚到旧值; 返回 false = 回滚失败。缺省时复用 <see cref="Commit"/>。</summary>
            public Func<int, bool> Rollback;
        }

        /// <summary>
        /// 对一组路执行"预校验 → 提交 → 失败回滚"。
        /// <para><paramref name="wanted"/> 是新模型里按稳定键给出的目标延迟;
        /// 缺失某一路的键 = 新模型里没有这一路, 整体拒绝。</para>
        /// </summary>
        public static DelayBatchResult Apply(IList<Route> routes, IDictionary<string, int> wanted,
            Action<string> log)
        {
            if (routes == null || wanted == null) return DelayBatchResult.Reject(DelayBatchOutcome.RejectedInvalid, "参数为空");

            // ---- 阶段 1: 全量预校验 (一路都不改) ----
            var targets = new int[routes.Count];
            var olds = new int[routes.Count];      // 回滚用的旧值必须在提交前定格
            for (int i = 0; i < routes.Count; i++)
            {
                var r = routes[i];
                if (r == null) return DelayBatchResult.Reject(DelayBatchOutcome.RejectedInvalid, "第 " + i + " 路线为空");
                int raw;
                if (r.Key == null || !wanted.TryGetValue(r.Key, out raw))
                    return DelayBatchResult.Reject(DelayBatchOutcome.RejectedMissingRoute,
                        "新模型里找不到第 " + i + " 路 (" + (r.Key ?? "无键") + ")");
                int maxLim = r.MaxTarget > 0 ? r.MaxTarget : MaxMs;
                int target = Clamp(raw, maxLim);
                if (r.Validate != null && !r.Validate(target))
                    return DelayBatchResult.Reject(DelayBatchOutcome.RejectedUnavailable,
                        "第 " + i + " 路 (" + r.Key + ") 当前不可改延迟 (管线正在重建或已拆)");
                targets[i] = target;
                olds[i] = r.CurrentMs;
            }

            // ---- 阶段 2: 逐路提交, 记录已改的路以便回滚 ----
            var applied = new List<int>();
            for (int i = 0; i < routes.Count; i++)
            {
                var r = routes[i];
                int target = targets[i];
                if (target == olds[i]) continue;             // 没变就不碰, 也不进回滚表
                bool ok;
                try { ok = r.Commit != null && r.Commit(target); }
                catch (Exception ex)
                {
                    ok = false;
                    Note(log, "第 " + i + " 路 (" + r.Key + ") 改延迟时抛异常: " + ex.Message);
                }
                if (ok) { applied.Add(i); continue; }

                // 提交失败: 把已改的路按**提交前定格的旧值**回滚, 尽量回到"一套旧值"。
                var failed = new List<int>();
                for (int k = applied.Count - 1; k >= 0; k--)
                {
                    int idx = applied[k];
                    var back = routes[idx];
                    var rollback = back.Rollback ?? back.Commit;
                    bool rolled;
                    try { rolled = rollback != null && rollback(olds[idx]); }
                    catch { rolled = false; }
                    if (!rolled) failed.Add(idx);
                }
                if (failed.Count > 0)
                {
                    Note(log, "延迟热更新中途失败且回滚未完全成功 (" + failed.Count + " 路仍是新值)，需整链路重建");
                    return DelayBatchResult.Reject(DelayBatchOutcome.RollbackFailed,
                        "第 " + i + " 路提交失败, 且 " + failed.Count + " 路回滚失败");
                }
                Note(log, "延迟热更新中途失败, 已回滚 " + applied.Count + " 路到旧值 (整套延迟保持不变)");
                return DelayBatchResult.Reject(DelayBatchOutcome.RolledBack,
                    "第 " + i + " 路 (" + r.Key + ") 提交失败, 已回滚");
            }

            return DelayBatchResult.Applied(targets);
        }

        /// <summary>把目标值夹到合法范围 (与延迟线/配置编解码同一套上下限)。</summary>
        public static int Clamp(int ms)
        {
            return Clamp(ms, MaxMs);
        }

        public static int Clamp(int v, int max)
        {
            if (v < MinMs) return MinMs;
            if (v > max) return max;
            return v;
        }

        static void Note(Action<string> log, string msg)
        {
            if (log == null) return;
            try { log("[警告] " + msg); } catch { }
        }
    }

    /// <summary>延迟批处理的落点。</summary>
    enum DelayBatchOutcome
    {
        /// <summary>全部路已提交 (或本来就无需改)。</summary>
        Applied,
        /// <summary>预校验就没过: 一路都没改。</summary>
        RejectedMissingRoute,
        /// <summary>预校验就没过: 某路当前不可改。</summary>
        RejectedUnavailable,
        /// <summary>参数本身不合法。</summary>
        RejectedInvalid,
        /// <summary>提交中途失败, 已改的路全部回滚成功 —— 整套延迟与调用前一致。</summary>
        RolledBack,
        /// <summary>提交中途失败且回滚未完全成功 —— 链路处于混合状态, 必须整链路重建。</summary>
        RollbackFailed
    }

    /// <summary>延迟批处理结果: 落点 + 说明 + 各路最终目标值 (仅 Applied 时有意义)。</summary>
    sealed class DelayBatchResult
    {
        public DelayBatchOutcome Outcome;
        public string Detail;
        /// <summary>Applied 时各路的最终目标值 (已夹到合法范围)。</summary>
        public int[] Targets;

        /// <summary>整套延迟是否已按新模型生效 (只有 Applied 才算)。</summary>
        public bool Ok { get { return Outcome == DelayBatchOutcome.Applied; } }

        public static DelayBatchResult Applied(int[] targets)
        {
            return new DelayBatchResult { Outcome = DelayBatchOutcome.Applied, Targets = targets, Detail = "已全部提交" };
        }

        public static DelayBatchResult Reject(DelayBatchOutcome outcome, string detail)
        {
            return new DelayBatchResult { Outcome = outcome, Detail = detail };
        }
    }
}
