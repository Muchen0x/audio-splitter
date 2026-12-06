using System;
using StereoSplitter.Infrastructure;

namespace StereoSplitter
{
    partial class MainForm
    {
        /// <summary>批207 (审查 P2-11): 受控关停协调器; 只认领一次, 重复调用直接返回摘要。</summary>
        Infrastructure.ControlledShutdown shutdownPlan;

        /// <summary>
        /// 批207 (审查 P2-11): UI 未处理异常之后的受控关停。
        ///
        /// <para>旧实现只写一份崩溃日志就继续跑, 进程带着"捕获还在录、输出还在播、端点音量停在
        /// 分流值、默认输出还挂在虚拟声卡上"的状态继续存在。这里把该还的系统状态还回去:</para>
        /// <list type="number">
        /// <item>阻止新的启动与热更新 (在途启动中止、延迟热改与保存 debounce 停表)。</item>
        /// <item>停止捕获与输出, 并解绑还原本程序拥有所有权的端点音量。</item>
        /// <item>还原本程序拥有所有权的默认输出。</item>
        /// <item>刷新会话日志 (Error 级立即落盘, 崩溃现场不丢)。</item>
        /// </list>
        ///
        /// <para>幂等 + 超时预算: 异常连着来时只有第一次会真正执行; 单步抛异常只记失败, 不拦后续
        /// 步骤; 超过预算后不再执行新步骤。调用方 (Program) 另外起看门狗线程兜底退出。</para>
        /// <para>刻意不做的事: 不重建 UI、不写配置 —— 崩溃现场的半套状态不该落盘, 也不该在
        /// 崩溃处理器里碰复杂控件树。</para>
        /// </summary>
        /// <param name="reason">关停原因 (写进日志与摘要)。</param>
        /// <param name="timeoutMs">关停预算 (毫秒); 超时后剩余步骤记为跳过。</param>
        /// <returns>关停摘要 (已完成/未完成 + 每一步的结果)。</returns>
        internal string RunControlledShutdown(string reason, int timeoutMs)
        {
            Infrastructure.ControlledShutdown plan = shutdownPlan;
            if (plan == null)
            {
                plan = new Infrastructure.ControlledShutdown(timeoutMs);
                shutdownPlan = plan;
            }
            if (!plan.TryBegin()) return plan.Summary();

            plan.Run("阻止新启动与热更新", delegate
            {
                exiting = true;                     // 后台启动回调与运行期事件不再碰 UI
                startAbort = true;                  // 在途启动立刻中止
                DisposeTimer(ref delayHotTimer);    // 延迟热改的合并窗口: 关停后不许再改链路
                DisposeTimer(ref saveDebounce);     // 崩溃现场的半套设置不该落盘
                DisposeTimer(ref deviceReturnTimer);
                DisposeTimer(ref sinkRetryTimer);
            });

            // StopEngine 内部会 UnbindAllVolumeSync → 按台账还原本程序写过的端点音量。
            plan.Run("停止捕获与输出并还原端点音量", delegate { StopEngine(); });

            plan.Run("还原本程序拥有所有权的默认输出", delegate { RestoreDefaultOutput("异常关停"); });

            plan.Run("刷新会话日志", delegate
            {
                Infrastructure.SessionLog log = sessionLog;
                if (log == null) return;
                log.Write(Infrastructure.LogLevel.Error, "[关停] " + reason + "：开始受控关停");
            });

            plan.Complete();

            // 摘要放最后: Error 级立即落盘, 崩溃现场的最后一行就是"关停做到了哪一步"。
            try
            {
                Infrastructure.SessionLog log = sessionLog;
                if (log != null) log.Write(Infrastructure.LogLevel.Error, "[关停] " + plan.Summary());
            }
            catch { }
            return plan.Summary();
        }
    }
}
