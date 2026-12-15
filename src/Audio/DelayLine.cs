using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using NAudio.Wave;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using StereoSplitter.Devices;

namespace StereoSplitter
{
    // 捕获时钟域内的固定延迟线: 数据攒到目标水位后按到达顺序放出
    // 稳态 FIFO 恒等于 target 字节 → 延迟精确恒定, 不引入新时钟漂移
    class DelayLine
    {
        class Block
        {
            public byte[] Data;
            public int Len;
            public int Offset;
        }

        readonly Queue<Block> blocks = new Queue<Block>();
        // 块缓冲复用: 延迟开启时每块原本都要 new byte[len], 稳态后可从池中取回。
        // 用 List 而非 Stack: 需要挑"最小够用块", Stack 弹到过小的块只能丢弃 → 池统计漂移且频繁重分配
        readonly List<byte[]> pool = new List<byte[]>();
        int pooledBytes;
        const int PoolMaxBytes = 1 << 20; // 池上限 1MB, 防止大块数据长期驻留
        // R-19: 只按字节封顶, 小块 (<8B, 例如 1 声道 8bit 的极短回调) 能塞进 13 万条目 ——
        // List 自身开销反超收益。条目数也封一个, 64 条已覆盖常见块大小。
        const int PoolMaxEntries = 64;
        int targetBytes;
        readonly Action<byte[], int, int> emit;
        readonly Action<DelayLine, Exception> onFault;
        readonly Action<string> log;
        readonly object sync = new object(); // Write(采集线程) 与 Clear/SetTarget(UI线程) 并发保护
        long buffered;

        // ---- 批203: 下游异常可观测 ----
        // 原来两条投递路径都不上报: 非零延迟走 EmitSafe 直接吞掉异常 (静默丢块),
        // 零延迟快路径甚至绕过 EmitSafe, 异常会顺着捕获回调冒到 NAudio 捕获线程。
        // 现在统一收口到 EmitSafe, 并在本线内维护"连续失败计数 + 限流日志 + 单次故障通知"。
        /// <summary>连续失败达到该次数才判定"下游已失效"并通知上层 (单次故障不误报)。</summary>
        public const int FaultThreshold = 3;
        const int ErrorLogIntervalMs = 10000;
        int consecutiveErrors;
        long totalErrors;
        bool faultRaised;          // 本代延迟线只通知一次, 由 Clear() 复位 (重建会换新实例)
        int lastErrorLogTick;
        Exception lastError;

        public DelayLine(int targetBytes, Action<byte[], int, int> emit,
            Action<DelayLine, Exception> onFault = null, Action<string> log = null)
        {
            this.targetBytes = Math.Max(0, targetBytes);
            this.emit = emit;
            this.onFault = onFault;
            this.log = log;
        }

        /// <summary>当前连续投递失败次数 (成功一次即归零)。</summary>
        public int ConsecutiveErrors { get { lock (sync) return consecutiveErrors; } }
        /// <summary>本代延迟线累计投递失败次数。</summary>
        public long TotalErrors { get { lock (sync) return totalErrors; } }
        /// <summary>最近一次投递失败的原因 (从未失败则为 null)。</summary>
        public Exception LastError { get { lock (sync) return lastError; } }

        /// <summary>当前目标字节数 (= 稳态时恒定的 FIFO 深度)。</summary>
        public int TargetBytes { get { lock (sync) return targetBytes; } }
        /// <summary>批247 (P0-2): 当前滞留在延迟线内的真实字节数，供源帧序号端到端对齐计算。</summary>
        public long BufferedBytes { get { lock (sync) return buffered; } }

        /// <summary>
        /// 运行中更换延迟目标 (字节, 必须按整帧对齐)。
        /// <para>增大: 什么也不用做 —— 下一次 Write 时 buffered 还没到新目标, 数据先攒在
        /// 队列里不往下游放, 下游因此"停一拍", 净效果就是这段延迟被补上。</para>
        /// <para>减小: 立刻丢掉**最旧**的超出部分, 而不是等下一次 Write 一次性倒给下游。
        /// 倒出去会让下游缓冲水位瞬间超出目标 2 倍, 触发它的"堆积削峰"并打一条告警 ——
        /// 明明是用户主动改延迟。就地丢最旧的语义与"减少延迟 = 跳过一小段"完全一致,
        /// 下游看到的只是一次正常的数据间隙。</para>
        /// <para>调用方可持有 feedSync 以保证不与在途 Write 交错; 内部仍加自己的锁。</para>
        /// </summary>
        public void SetTarget(int bytes)
        {
            int t = Math.Max(0, bytes);
            lock (sync)
            {
                if (t == targetBytes) return;
                bool shrinking = t < targetBytes;
                targetBytes = t;
                if (shrinking) TrimOldestLocked();
            }
        }

        /// <summary>丢弃最旧的 buffered − targetBytes, 让存量立刻等于新目标 (持 sync 调用)。</summary>
        void TrimOldestLocked()
        {
            while (buffered > targetBytes && blocks.Count > 0)
            {
                Block b = blocks.Peek();
                int avail = b.Len - b.Offset;
                int over = (int)(buffered - targetBytes);
                int take = avail < over ? avail : over;
                b.Offset += take;
                buffered -= take;
                if (b.Offset >= b.Len)
                {
                    blocks.Dequeue();
                    RecycleLocked(b.Data);
                }
            }
        }

        void RecycleLocked(byte[] data)
        {
            if (data == null) return;
            if (pool.Count < PoolMaxEntries && pooledBytes + data.Length <= PoolMaxBytes)
            {
                pool.Add(data);
                pooledBytes += data.Length;
            }
        }

        public void Write(byte[] data, int len)
        {
            if (len <= 0) return;
            Exception fault = null;
            lock (sync)
            {
                // 快路径 (默认延迟0的常态): 不复制不入队直接投递
                // emit 同步消费 (AddSamples 立即拷入缓冲), e.Buffer 在回调返回前用完 → 生命周期安全
                // 批203: 快路径也必须走 EmitSafe —— 直接 emit 会让下游异常顺着捕获回调冒到
                // NAudio 捕获线程, 轻则丢一整段捕获数据, 重则让捕获线程直接退出。
                if (targetBytes == 0 && buffered == 0)
                {
                    Exception f;
                    EmitSafe(data, 0, len, out f);
                    if (f != null) fault = f;
                }
                else
                {
                    byte[] copy = null;
                    // 挑最小的"够用"块: 过小的块留在池里等下次更长需求, 不再丢弃
                    int best = -1;
                    for (int pi = 0; pi < pool.Count; pi++)
                        if (pool[pi].Length >= len && (best < 0 || pool[pi].Length < pool[best].Length)) best = pi;
                    if (best >= 0)
                    {
                        copy = pool[best];
                        pool.RemoveAt(best);
                        pooledBytes -= copy.Length;
                    }
                    if (copy == null) copy = new byte[len];
                    Buffer.BlockCopy(data, 0, copy, 0, len);
                    blocks.Enqueue(new Block { Data = copy, Len = len });
                    buffered += len;

                    while (buffered > targetBytes && blocks.Count > 0)
                    {
                        var b = blocks.Peek();
                        int avail = b.Len - b.Offset;
                        int take = (int)Math.Min(avail, buffered - targetBytes);
                        // emit 抛异常时整块丢弃: 否则该块永远卡在队头, 之后每次 Write 都在同一处失败,
                        // 队列只进不出 → 长时间运行内存无界增长
                        Exception f;
                        if (EmitSafe(b.Data, b.Offset, take, out f))
                        {
                            b.Offset += take;
                            buffered -= take;
                        }
                        else
                        {
                            if (fault == null) fault = f;
                            // 失败时丢的是**整块剩余**(不只是本次 take): 记账必须同步扣掉整段,
                            // 否则 buffered 永久大于真实存量 → 延迟线实际长度悄悄变短, 而水位读数还正常
                            buffered -= (b.Len - b.Offset);
                            b.Offset = b.Len;
                        }
                        if (b.Offset >= b.Len)
                        {
                            blocks.Dequeue();
                            RecycleLocked(b.Data);
                        }
                    }
                }
            }
            // 通知必须在锁外发: 上层处理链 (引擎 → UI) 一旦同步等别的线程, 而对方正要拿本线的
            // sync, 就会与这里的采集线程死锁。
            if (fault != null) RaiseFault(fault);
        }

        /// <summary>
        /// 投递一块给下游。成功即清零连续失败计数; 失败返回 false 并通过 <paramref name="fault"/>
        /// 带回需要通知上层的那次异常 (未达阈值时为 null)。持 sync 调用。
        /// </summary>
        bool EmitSafe(byte[] data, int offset, int len, out Exception fault)
        {
            fault = null;
            try { emit(data, offset, len); }
            catch (Exception ex)
            {
                fault = NoteEmitErrorLocked(ex);
                return false;
            }
            // 成功一次就复位: 偶发的单次失败不该在长时间运行里慢慢累积成"下游已失效"的误判
            consecutiveErrors = 0;
            return true;
        }

        /// <summary>记账一次投递失败。达到阈值且本代尚未通知过时返回该异常, 否则返回 null。</summary>
        Exception NoteEmitErrorLocked(Exception ex)
        {
            lastError = ex;
            totalErrors++;
            consecutiveErrors++;

            // 音频线程上不能刷日志: 10 秒一条足够说明"下游在持续失败"
            int now = Environment.TickCount;
            if (lastErrorLogTick == 0 || unchecked(now - lastErrorLogTick) >= ErrorLogIntervalMs)
            {
                lastErrorLogTick = now;
                var l = log;
                if (l != null)
                {
                    try
                    {
                        l("延迟线下游写入失败 (连续 " + consecutiveErrors + " 次, 累计 " + totalErrors +
                            "): " + (ex != null ? ex.Message : "未知错误"));
                    }
                    catch { }
                }
            }

            if (faultRaised || consecutiveErrors < FaultThreshold) return null;
            faultRaised = true;
            return ex ?? new InvalidOperationException("延迟线下游写入失败");
        }

        void RaiseFault(Exception ex)
        {
            var h = onFault;
            if (h == null) return;
            try { h(this, ex); } catch { }
        }

        public void Clear()
        {
            lock (sync)
            {
                while (blocks.Count > 0)
                {
                    var b = blocks.Dequeue();
                    RecycleLocked(b.Data);
                }
                buffered = 0;
                // 批203: 复位故障状态 —— 停止/重启后本线重新开始工作, 之后的真实故障要能再报一次
                consecutiveErrors = 0;
                faultRaised = false;
                lastErrorLogTick = 0;
                lastError = null;
            }
        }
    }
}
