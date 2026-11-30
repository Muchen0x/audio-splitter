using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using StereoSplitter.Infrastructure;
using StereoSplitter.Model;

namespace StereoSplitter
{
    partial class MainForm
    {
        /// <summary>「配置」快照存储 (独立 ini, 与 SplitterGUI.ini 同目录)。</summary>
        SpecProfileStore specStore;

        void InitSpecProfiles()
        {
            specStore = new SpecProfileStore(AppPaths.ProfilesIniPath);
            specStore.Load();
            if (specStore.LastError != null)
                Log("[警告] 配置列表读取失败(" + specStore.LastError + "): " + specStore.FilePath);
        }

        /// <summary>
        /// 批169: 配置相关的确认/提示框统一落在主窗口正中央。原生 MessageBox 只认 owner 的
        /// 窗口矩形, 而弹层/子菜单尚未收起时 owner 会被抢焦点, 屏幕上看着像落在左上 ——
        /// 用一个 1px 锚点窗放在主窗口中心当 owner, 保留原生外观但位置确定。
        /// </summary>
        DialogResult ShowConfigMessageBox(string text, string caption,
            MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            Rectangle anchor = Bounds.IsEmpty ? Screen.PrimaryScreen.WorkingArea : Bounds;
            Rectangle work = Screen.FromRectangle(anchor).WorkingArea;
            // 批186/192: 配置浮层选完子菜单项后要留着 (用户要求), 弹框期间原位可见,
            // 由弹框自己置顶 (见 anchorForm.TopMost / SpecConfirmDialog.TopMost)
            bool suspended = settingsFlyout != null && !settingsFlyout.IsDisposed;
            if (suspended) settingsFlyout.SuspendForModal();
            using (var anchorForm = new Form())
            {
                anchorForm.StartPosition = FormStartPosition.Manual;
                // 批192: 浮层原位可见, 1px 锚点窗置顶把 MessageBox 顶到浮层上面。
                anchorForm.TopMost = true;
                anchorForm.FormBorderStyle = FormBorderStyle.None;
                anchorForm.ShowInTaskbar = false;
                anchorForm.Size = new Size(1, 1);
                anchorForm.Location = new Point(
                    Math.Max(work.Left, Math.Min(anchor.Left + anchor.Width / 2, work.Right - 1)),
                    Math.Max(work.Top, Math.Min(anchor.Top + anchor.Height / 2, work.Bottom - 1)));
                anchorForm.Show();
                try { return MessageBox.Show(anchorForm, text, caption, buttons, icon); }
                finally
                {
                    if (suspended && settingsFlyout != null && !settingsFlyout.IsDisposed)
                        settingsFlyout.RestoreFromModal();
                    try { Activate(); } catch { }
                }
            }
        }

        /// <summary>
        /// 批189: 右键覆盖保存的二次确认改用与「保存当前配置」同一套自绘弹窗 (见 SpecConfirmDialog),
        /// 位置按主窗口 Bounds 居中 —— 原生 MessageBox 加 1px 锚点窗在浮层未收时看着偏在左上。
        /// 浮层按批186/192约定原位可见 (弹框自己置顶), 不因弹框收起父浮层。
        /// </summary>
        DialogResult ShowConfigConfirm(string message, string hint, string caption)
        {
            bool suspended = settingsFlyout != null && !settingsFlyout.IsDisposed;
            if (suspended) settingsFlyout.SuspendForModal();
            using (var dlg = new SpecConfirmDialog(message, hint, caption, Bounds))
            {
                try { return dlg.ShowDialog(this); }
                finally
                {
                    if (suspended && settingsFlyout != null && !settingsFlyout.IsDisposed)
                        settingsFlyout.RestoreFromModal();
                    try { Activate(); } catch { }
                }
            }
        }

        /// <summary>只在停止态可加载/删除: 运行中切设备/规格会撞上正在跑的引擎。</summary>
        bool CanEditSpecProfiles()
        {
            return state == AppState.Ready || state == AppState.Stopped || state == AppState.Failed;
        }

        SettingsFlyout.ConfigCallbacks SpecConfigCallbacks()
        {
            return new SettingsFlyout.ConfigCallbacks
            {
                CurrentName = () => specStore != null ? specStore.ActiveName : null,
                CurrentId = () => specStore != null ? specStore.ActiveId : null,
                CanEdit = CanEditSpecProfiles,
                Entries = () => specStore != null ? specStore.List() : new List<SpecProfileEntry>(),
                Load = LoadSpecProfile,
                Save = SaveSpecProfile,
                Delete = DeleteSpecProfile,
                Overwrite = OverwriteSpecProfile
            };
        }

        /// <summary>
        /// 保存当前设置为一份具名配置: 取 SyncSettingsDict 后的字典快照 (与真正落盘同源),
        /// 弹输入框让用户自定义名称, 重名时询问覆盖。
        /// </summary>
        void SaveSpecProfile()
        {
            if (specStore == null) return;
            if (!SyncSettingsDict())
            {
                ShowConfigMessageBox("读取当前设置失败，本次未保存配置。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Dictionary<string, string> snap = SpecProfileStore.Capture(settings);
            var entries = specStore.List();
            if (entries.Count >= SpecProfileStore.MaxProfiles)
            {
                ShowConfigMessageBox("最多保存 " + SpecProfileStore.MaxProfiles +
                    " 份配置，请先删除不用的配置。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool suspended = settingsFlyout != null && !settingsFlyout.IsDisposed;
            if (suspended) settingsFlyout.SuspendForModal();
            string name;
            try
            {
                using (var dlg = new SpecNameDialog(specStore.SuggestName(snap), Bounds))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    name = dlg.ProfileName;
                }
            }
            finally
            {
                if (suspended && settingsFlyout != null && !settingsFlyout.IsDisposed)
                    settingsFlyout.RestoreFromModal();
            }
            string overwriteId = specStore.FindByName(name);
            if (overwriteId != null)
            {
                string oldName = specStore.NameOf(overwriteId);
                if (ShowConfigMessageBox(
                        "已存在同名配置「" + oldName + "」，是否覆盖？", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
            }

            string id = specStore.Save(name, snap, overwriteId);
            if (id == null)
            {
                ShowConfigMessageBox("保存配置失败（数量已达上限或配置已损坏）。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string err;
            if (!specStore.Write(out err))
            {
                Log("[警告] 配置列表写入失败: " + err);
                ShowConfigMessageBox("配置列表写入失败: " + err, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RefreshSpecFlyout();
            Log("[配置] 已保存「" + name + "」");
        }

        /// <summary>
        /// 批188: 右键配置项 → 把当前设置覆盖保存到该项 (不弹名称框, 沿用该项名字与 id)。
        /// 覆盖不可撤销, 先二次确认; 批189 确认框换成与「保存当前配置」同款的自绘弹窗,
        /// 文案拆成主提示 + 灰字警告两行, 在主窗口正中弹出, 选「是」才覆盖。
        /// 底层走 specStore.Save(name, snap, id) 的覆盖分支, 与原 SaveSpecProfile 同源抓快照,
        /// 因此 Active 也会切到被覆盖项 (与保存新配置一致)。
        /// </summary>
        void OverwriteSpecProfile(string id)
        {
            if (specStore == null || string.IsNullOrEmpty(id)) return;
            string name = specStore.NameOf(id);
            if (name == null) return;
            if (ShowConfigConfirm(SpecConfirmDialog.ConfirmMessage(name),
                    SpecConfirmDialog.ConfirmHint, Text) != DialogResult.Yes)
                return;

            if (!SyncSettingsDict())
            {
                ShowConfigMessageBox("读取当前设置失败，本次未保存配置。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Dictionary<string, string> snap = SpecProfileStore.Capture(settings);
            if (specStore.Save(name, snap, id) == null)
            {
                ShowConfigMessageBox("覆盖保存失败（配置可能已损坏）。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string err;
            if (!specStore.Write(out err))
            {
                Log("[警告] 配置列表写入失败: " + err);
                ShowConfigMessageBox("配置列表写入失败: " + err, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RefreshSpecFlyout();
            Log("[配置] 已把当前设置覆盖保存到「" + name + "」");
        }

        /// <summary>
        /// 加载一份配置: 把快照写回主 settings 字典并立即落盘, 再走 LoadSettings 原路径
        /// 重建卡片 / 档位 / 增益, 补回捕获设备与音量/静音 UI —— 不重启程序即时生效。
        /// </summary>
        void LoadSpecProfile(string id)
        {
            if (specStore == null) return;
            if (!CanEditSpecProfiles()) return;
            string name = specStore.NameOf(id);
            if (name == null) return;
            // 内存镜像先改, 再写盘; 写盘失败时回滚不了, 但至少不让下一轮 SyncSettingsDict 把旧值写回去。
            if (!specStore.ApplyTo(id, settings))
            {
                ShowConfigMessageBox("加载配置失败（配置已损坏）。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string err;
            if (!settings.WriteAll(out err))
            {
                WarnSettingsWrite(err);
                ShowConfigMessageBox("配置写入失败: " + err, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string storeErr;
            if (!specStore.Write(out storeErr)) WarnSettingsWrite(storeErr);

            bool prev = loadingSettings;
            loadingSettings = true;   // 换控件状态期间不回写, 免得把半套值又存进 ini
            try
            {
                LoadSettings();
                RestoreDeviceSelection("DeviceDefault", cmbDefault, "捕获输出");
                ApplyIniVolumeOverrides();
                ApplyUiLock();
                RefreshSettingsTip();
            }
            finally { loadingSettings = prev; }

            RefreshSpecFlyout();
            Log("[配置] 已加载「" + name + "」(输出卡片 / 捕获设备 / 音量 / 增益 / 延迟 已即时生效)");
        }

        /// <summary>删除一份配置: 二次确认后清整组键 (含 Order/Active), 刷子菜单。</summary>
        void DeleteSpecProfile(string id)
        {
            if (specStore == null) return;
            if (!CanEditSpecProfiles()) return;
            string name = specStore.NameOf(id);
            if (name == null) return;
            if (ShowConfigMessageBox("确定删除配置「" + name + "」？此操作不可撤销。", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            if (!specStore.Delete(id)) return;
            string err;
            if (!specStore.Write(out err))
            {
                WarnSettingsWrite(err);
                ShowConfigMessageBox("配置删除写入失败: " + err, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RefreshSpecFlyout();
            Log("[配置] 已删除「" + name + "」");
        }

        void RefreshSpecFlyout()
        {
            if (settingsFlyout != null && !settingsFlyout.IsDisposed)
            {
                settingsFlyout.RefreshConfigEnabled();
                settingsFlyout.RefreshConfigValue();
            }
        }
    }
}
