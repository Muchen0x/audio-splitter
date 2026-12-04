using System;

namespace StereoSplitter.Devices
{
    internal enum DefaultRestoreAction
    {
        None,
        Restore
    }

    /// <summary>
    /// 一轮 GUI 分流对系统默认输出的修改所有权。
    /// 只有本程序成功切换过默认输出，且恢复前当前输出仍是本程序设置的目标，才允许还原。
    /// 本类型不接触 COM / WinForms，便于无硬件自检。
    /// </summary>
    internal sealed class DefaultOutputCoordinator
    {
        string originalId;
        string appliedId;

        internal bool HasOwnership
        {
            get { return !string.IsNullOrEmpty(originalId) && !string.IsNullOrEmpty(appliedId); }
        }

        internal string AppliedId
        {
            get { return appliedId; }
        }

        internal void BeginSession()
        {
            EndSession();
        }

        /// <summary>在一次已成功并回读确认的默认输出切换后调用。</summary>
        internal void RecordApplied(string beforeId, string targetId)
        {
            // 目标本来就是默认输出时没有发生修改，不能凭空取得恢复责任。
            if (string.IsNullOrEmpty(beforeId) || string.IsNullOrEmpty(targetId) || Same(beforeId, targetId))
                return;

            if (!HasOwnership) originalId = beforeId;
            appliedId = targetId;
        }

        internal DefaultRestoreAction EvaluateRestore(string currentId, out string targetId)
        {
            targetId = null;
            // 同轮切回最初设备后，原始目标已经就是当前目标，不应再做一次无意义切换。
            if (!HasOwnership || Same(originalId, appliedId) || !Same(currentId, appliedId))
                return DefaultRestoreAction.None;
            targetId = originalId;
            return DefaultRestoreAction.Restore;
        }

        internal void AbandonExternalChange()
        {
            EndSession();
        }

        internal void EndSession()
        {
            originalId = null;
            appliedId = null;
        }

        static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
