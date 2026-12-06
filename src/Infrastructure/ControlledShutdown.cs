using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace StereoSplitter.Infrastructure
{
    /// <summary>
    /// 批207 (审查 P2-11): UI 未处理异常后的受控关停协调器。
    ///
    /// <para><b>要解决的问题</b>: 旧实现里 <c>Application.ThreadException</c> 只写一份崩溃日志
    /// 就继续跑 —— 进程带着"捕获还在录、输出还在播、端点音量停在分流值、默认输出还挂在虚拟
    /// 声卡上"的状态继续存在。用户看到的是程序还在, 但系统声音是错的, 而且没人会替他把状态
    /// 还回去。</para>
    ///
    /// <para><b>三条硬规矩</b>:</para>
    /// <list type="number">
    /// <item>幂等 —— 异常可能连着来, 只有第一次认领的调用会执行关停步骤, 之后的调用直接拿摘要。</item>
    /// <item>步骤隔离 —— 任何一步抛异常都只记为"失败"并继续下一步: 还原端点音量失败不该拦住
    /// 还原默认输出。</item>
    /// <item>超时预算 —— 设备调用可能阻塞 (端点被独占 / 音频服务无响应)。超过预算后不再执行
    /// 新步骤, 记为"跳过"; 调用方另起看门狗线程兜底退出, 进程不会永远挂着。</item>
    /// </list>
    ///
    /// <para>本类不碰任何控件与设备, 全部通过 <see cref="Run"/> 注入的委托做事, 因此可以在
    /// 自检里用假步骤钉死语义。</para>
    /// </summary>
    sealed class ControlledShutdown
    {
        public enum StepState
        {
            /// <summary>已执行且未抛异常。</summary>
            Ran,
            /// <summary>执行时抛了异常 (错误原因记在 Error)。</summary>
            Failed,
            /// <summary>未执行: 已超预算, 或没有可执行的操作。</summary>
            Skipped
        }

        public sealed class Step
        {
            public string Name;
            public StepState State;
            public string Error;
        }

        readonly List<Step> steps = new List<Step>();
        readonly Stopwatch clock = new Stopwatch();
        readonly int budgetMs;
        int claimed;

        public ControlledShutdown(int timeoutMs)
        {
            budgetMs = Math.Max(0, timeoutMs);
        }

        /// <summary>超时预算 (毫秒)。</summary>
        public int BudgetMs { get { return budgetMs; } }

        /// <summary>是否已有调用认领了关停 (幂等判据)。</summary>
        public bool Begun { get { return Volatile.Read(ref claimed) != 0; } }

        /// <summary>是否已超过预算 (未开始时恒为 false: 没认领就没有关停可超时)。</summary>
        public bool Expired
        {
            get { return clock.IsRunning && clock.ElapsedMilliseconds >= budgetMs; }
        }

        /// <summary>全部步骤跑完 (无论成败) 后由 <see cref="Complete"/> 置位。</summary>
        public bool Completed { get; private set; }

        public IList<Step> Steps { get { return steps; } }

        /// <summary>
        /// 认领关停。返回 true = 本次调用负责执行步骤; false = 已有别的调用在关停 (或已关完),
        /// 调用方应直接取 <see cref="Summary"/> 退出, 不得重复执行。
        /// </summary>
        public bool TryBegin()
        {
            if (Interlocked.Exchange(ref claimed, 1) != 0) return false;
            clock.Start();
            return true;
        }

        /// <summary>执行一步。超时后不再执行新步骤; 抛异常只记失败, 不影响后续步骤。</summary>
        public StepState Run(string name, Action body)
        {
            var s = new Step { Name = name };
            steps.Add(s);
            if (body == null)
            {
                s.State = StepState.Skipped;
                s.Error = "无可执行操作";
                return s.State;
            }
            if (Expired)
            {
                s.State = StepState.Skipped;
                s.Error = "已超过关停预算 " + budgetMs + "ms";
                return s.State;
            }
            try
            {
                body();
                s.State = StepState.Ran;
            }
            catch (Exception ex)
            {
                s.State = StepState.Failed;
                s.Error = ex.GetType().Name + ": " + ex.Message;
            }
            return s.State;
        }

        public void Complete()
        {
            Completed = true;
            try { clock.Stop(); } catch { }
        }

        /// <summary>关停摘要 (写会话日志 / 控制台 / 崩溃报告用)。</summary>
        public string Summary()
        {
            var sb = new StringBuilder();
            sb.Append("受控关停").Append(Completed ? "已完成" : "未完成")
              .Append("（耗时 ").Append(clock.ElapsedMilliseconds).Append("ms");
            if (Expired) sb.Append("，已超预算 ").Append(budgetMs).Append("ms");
            sb.Append("）");
            for (int i = 0; i < steps.Count; i++)
            {
                Step s = steps[i];
                sb.Append("；").Append(s.Name).Append('=');
                if (s.State == StepState.Ran) sb.Append("ok");
                else if (s.State == StepState.Failed) sb.Append("失败(").Append(s.Error).Append(')');
                else sb.Append("跳过(").Append(s.Error).Append(')');
            }
            return sb.ToString();
        }
    }
}
