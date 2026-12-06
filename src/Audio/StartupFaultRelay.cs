using System;

namespace StereoSplitter
{
    /// <summary>
    /// AudioEngine.Start 期间收到的停流事件不能在音频回调里直接重建:
    /// 启动线程仍在装配同一批端点。提交前暂存第一条故障, UI 将引擎设为当前代并进入
    /// Running 后取走; 提交后的事件继续走原有实时处理。任一事件都只会走其中一条路径。
    /// </summary>
    internal sealed class StartupFaultRelay
    {
        readonly object sync = new object();
        readonly Action<AudioEngine, string> onStalled;
        readonly Action<AudioEngine, int, string> onSinkStalled;
        bool committed;
        bool hasPending;
        string pendingWhy;

        internal StartupFaultRelay(
            Action<AudioEngine, string> onStalled,
            Action<AudioEngine, int, string> onSinkStalled)
        {
            this.onStalled = onStalled;
            this.onSinkStalled = onSinkStalled;
        }

        internal void Attach(AudioEngine engine)
        {
            engine.Stalled += PublishCapture;
            engine.SinkStalled += PublishSink;
        }

        /// <summary>UI 已把来源引擎提交为当前代。返回启动期暂存的首条故障, 仅返回一次。</summary>
        internal string Commit()
        {
            lock (sync)
            {
                committed = true;
                if (!hasPending) return null;
                string why = pendingWhy;
                hasPending = false;
                pendingWhy = null;
                return why;
            }
        }

        internal void PublishCapture(AudioEngine source, string why)
        {
            lock (sync)
            {
                if (!committed)
                {
                    if (!hasPending) { hasPending = true; pendingWhy = why; }
                    return;
                }
            }
            onStalled(source, why);
        }

        internal void PublishSink(AudioEngine source, int index, string why)
        {
            lock (sync)
            {
                if (!committed)
                {
                    // 启动期不做单路重建; 任一路失败都提升为整链路故障, 与原 Starting 分支一致。
                    if (!hasPending) { hasPending = true; pendingWhy = why; }
                    return;
                }
            }
            onSinkStalled(source, index, why);
        }
    }
}
