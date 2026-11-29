using System;
using System.Collections.Generic;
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
                Delete = DeleteSpecProfile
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
                MessageBox.Show(this, "读取当前设置失败，本次未保存配置。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Dictionary<string, string> snap = SpecProfileStore.Capture(settings);
            var entries = specStore.List();
            if (entries.Count >= SpecProfileStore.MaxProfiles)
            {
                MessageBox.Show(this, "最多保存 " + SpecProfileStore.MaxProfiles +
                    " 份配置，请先删除不用的配置。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var names = new List<string>();
            foreach (var e in entries) names.Add(e.Name);
            using (var dlg = new SpecNameDialog(specStore.SuggestName(snap), string.Join("、", names.ToArray())))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string name = dlg.ProfileName;
                string overwriteId = specStore.FindByName(name);
                if (overwriteId != null)
                {
                    string oldName = specStore.NameOf(overwriteId);
                    if (MessageBox.Show(this,
                            "已存在同名配置「" + oldName + "」，是否覆盖？", Text,
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                }

                string id = specStore.Save(name, snap, overwriteId);
                if (id == null)
                {
                    MessageBox.Show(this, "保存配置失败（数量已达上限或配置已损坏）。", Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string err;
                if (!specStore.Write(out err))
                {
                    Log("[警告] 配置列表写入失败: " + err);
                    MessageBox.Show(this, "配置列表写入失败: " + err, Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                RefreshSpecFlyout();
                Log("[配置] 已保存「" + name + "」");
            }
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
                MessageBox.Show(this, "加载配置失败（配置已损坏）。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string err;
            if (!settings.WriteAll(out err))
            {
                WarnSettingsWrite(err);
                MessageBox.Show(this, "配置写入失败: " + err, Text,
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
            if (MessageBox.Show(this, "确定删除配置「" + name + "」？此操作不可撤销。", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            if (!specStore.Delete(id)) return;
            string err;
            if (!specStore.Write(out err))
            {
                WarnSettingsWrite(err);
                MessageBox.Show(this, "配置删除写入失败: " + err, Text,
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
