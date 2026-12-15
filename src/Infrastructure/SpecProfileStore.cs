using System;
using System.Collections.Generic;

namespace StereoSplitter.Infrastructure
{
    /// <summary>
    /// 「配置」快照列表项 (只含 id + 显示名; 值留在 ini 里按 id 取)。
    /// </summary>
    sealed class SpecProfileEntry
    {
        public string Id;
        public string Name;
        public SpecProfileEntry(string id, string name) { Id = id; Name = name; }
    }

    /// <summary>
    /// 规格配置存储: 独立 ini (SplitterGUI.Profiles.ini) 保存当前设置的一份快照,
    /// 用户可自定义名称、保存多份、加载/切换、删除。
    /// <para>纯数据层 —— 只认 SettingsStore 的键, 不碰任何控件; UI 在保存前调用
    /// <see cref="Capture"/> 取字典, 加载时把快照写回主 settings 字典再走原有 LoadSettings 路径,
    /// 因此"加载即生效"复用的是启动读盘那套, 不需要新写一遍控件赋值。</para>
    /// <para>键布局: Profiles.Order = 逗号分隔的 id; Profile.&lt;id&gt;.Name = 名称;
    /// Profile.&lt;id&gt;.&lt;key&gt; = 白名单里的设置键; Profiles.Active = 当前生效 id。</para>
    /// </summary>
    sealed class SpecProfileStore
    {
        readonly SettingsStore store;
        readonly string path;

        const string OrderKey = "Profiles.Order";
        const string ActiveKey = "Profiles.Active";
        const string Prefix = "Profile.";
        const string NameSuffix = ".Name";

        /// <summary>最大配置数 (菜单行 + 保存项不能把子菜单撑出屏幕)。</summary>
        public const int MaxProfiles = 40;
        /// <summary>名称长度上限 (菜单宽有限, 过长会被 EndEllipsis 截掉)。</summary>
        public const int MaxNameLength = 40;

        /// <summary>可进入快照的键。白名单而非整表 copy: 日志过滤、窗口位置、校准读数等
        /// 运行期状态不该随配置切换被带回去。</summary>
        static readonly string[] SnapshotKeys =
        {
            "Spec", "LatencyProfile", "DeviceDefault",
            "Gain", "VolumeMaster", "VolumeLeft", "VolumeRight",
            "MuteMaster", "MuteLeft", "MuteRight", "MuteCapture",
            "DriftMode", "FixedRatioPpm", "WaterIntervalSec", "MinimizeToTray",
            "CrossoverEnabled", "CrossoverFreqHz", "CrossoverMainHpf",
            "CrossoverSubsonic", "CrossoverSubInvert", "CrossoverSubGainDb"
        };

        /// <summary>变长组前缀 (Out0.*/Out1.* …); 加载配置时要整组清掉再写, 否则少路数配置会留孤儿键。</summary>
        public const string OutPrefix = "Out";

        /// <summary>白名单键的只读副本 (候选快照的清理与校验用)。</summary>
        public static IList<string> SnapshotKeyList
        {
            get { return (string[])SnapshotKeys.Clone(); }
        }

        /// <summary>
        /// 批207 (审查 P2-12): 只读计算"加载该配置后主 settings 应有的白名单键值"。
        /// <para>不修改任何东西 —— 主 settings 与本存储的内存镜像都不动, 因此调用方可以先在
        /// 候选上校验、写盘失败时继续用旧状态, 不必回滚。</para>
        /// </summary>
        public bool TryBuildCandidate(string id, out Dictionary<string, string> values, out string error)
        {
            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            error = null;
            if (string.IsNullOrEmpty(id)) { error = "配置 id 为空"; return false; }
            bool found = false;
            foreach (var e in List()) if (e.Id == id) { found = true; break; }
            if (!found) { error = "配置不存在或已损坏"; return false; }

            string pk = Prefix + id + ".";
            foreach (string key in store.SnapshotKeys())
            {
                if (!key.StartsWith(pk, StringComparison.OrdinalIgnoreCase)) continue;
                string suffix = key.Substring(pk.Length);
                if (string.IsNullOrEmpty(suffix) || suffix == "Name") continue;
                values[suffix] = store.GetStr(key);
            }
            return true;
        }

        /// <summary>
        /// 批207 (审查 P2-12): 候选快照的完整性校验。返回 null = 可安全加载。
        /// <para>只拦"加载必然读不懂 / 必然静默丢东西"的情况; 取值越界仍交给 LoadSettings 夹取
        /// (与启动读盘同一套行为), 免得把历史上能正常加载的配置突然判成损坏。</para>
        /// </summary>
        public static string ValidateCandidate(Dictionary<string, string> values)
        {
            if (values == null) return "候选快照为空";

            int spec;
            if (!TryInt(values, "Spec", out spec)) return "缺少或无法解析规格 (Spec)";
            if (spec < 0 || spec > 4) return "规格 " + spec + " 超出支持范围 (0~4)";

            string s;
            int count = 0;
            if (values.TryGetValue("OutCount", out s))
            {
                if (!int.TryParse(s, out count)) return "输出卡数量 (OutCount) 无法解析: " + s;
                if (count < 0) return "输出卡数量为负数: " + count;
                if (count > LaneSettingsCodec.MaxOutputCards)
                    return "输出卡数量 " + count + " 超过上限 " + LaneSettingsCodec.MaxOutputCards +
                           "，加载会静默丢失多余的卡片";
                for (int i = 0; i < count; i++)
                {
                    string ck = "Out" + i + ".ChCount";
                    int ch;
                    if (!values.TryGetValue(ck, out s)) continue;
                    if (!int.TryParse(s, out ch)) return "第 " + (i + 1) + " 张卡的声道行数无法解析: " + s;
                    if (ch < 0 || ch > LaneSettingsCodec.MaxSlotsPerCard)
                        return "第 " + (i + 1) + " 张卡的声道行数 " + ch + " 超出上限 " +
                               LaneSettingsCodec.MaxSlotsPerCard + "，加载会静默丢失多余的行";
                }
            }

            // 数值键必须可解析 (越界由 LoadSettings 夹取, 这里只拦非数字)
            string[] numeric = { "LatencyProfile", "WaterIntervalSec", "Gain", "FixedRatioPpm",
                                 "DriftMode", "MinimizeToTray", "VolumeMaster", "VolumeLeft", "VolumeRight",
                                 "MuteMaster", "MuteLeft", "MuteRight", "MuteCapture",
                                 "CrossoverEnabled", "CrossoverFreqHz", "CrossoverMainHpf",
                                 "CrossoverSubsonic", "CrossoverSubInvert", "CrossoverSubGainDb" };
            for (int i = 0; i < numeric.Length; i++)
            {
                int dummy;
                if (values.TryGetValue(numeric[i], out s) && !int.TryParse(s, out dummy))
                    return "配置项 " + numeric[i] + " 无法解析为数字: " + s;
            }
            return null;
        }

        static bool TryInt(Dictionary<string, string> values, string key, out int result)
        {
            result = 0;
            string s;
            if (values == null || !values.TryGetValue(key, out s)) return false;
            return int.TryParse(s, out result);
        }

        public SpecProfileStore(string path)
        {
            this.path = path;
            store = new SettingsStore(path);
        }

        public string FilePath { get { return path; } }

        public void Load()
        {
            store.Load();
        }

        /// <summary>当前全部配置 (按 Order 顺序)。损坏/缺失的项直接跳过, 不让一条坏记录毁掉整张菜单。</summary>
        public List<SpecProfileEntry> List()
        {
            var result = new List<SpecProfileEntry>();
            string order = store.GetStr(OrderKey) ?? "";
            string[] ids = order.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ids.Length && result.Count < MaxProfiles; i++)
            {
                string id = ids[i].Trim();
                if (id.Length == 0 || !seen.Add(id)) continue;
                string name = store.GetStr(Prefix + id + NameSuffix);
                if (string.IsNullOrEmpty(name)) continue;
                result.Add(new SpecProfileEntry(id, name));
            }
            return result;
        }

        /// <summary>当前生效配置 id (没有则 null)。</summary>
        public string ActiveId
        {
            get
            {
                string id = store.GetStr(ActiveKey);
                if (string.IsNullOrEmpty(id)) return null;
                foreach (var e in List()) if (e.Id == id) return id;
                return null;
            }
        }

        /// <summary>当前生效配置名 (没有则 null)。</summary>
        public string ActiveName
        {
            get
            {
                string id = ActiveId;
                if (id == null) return null;
                foreach (var e in List()) if (e.Id == id) return e.Name;
                return null;
            }
        }

        public void SetActive(string id)
        {
            if (string.IsNullOrEmpty(id)) store.Remove(ActiveKey);
            else store.Put(ActiveKey, id);
        }

        /// <summary>按 id 取配置文件名 (删除确认提示用)。</summary>
        public string NameOf(string id)
        {
            foreach (var e in List()) if (e.Id == id) return e.Name;
            return null;
        }

        /// <summary>同名检测 (大小写不敏感)。返回已有项的 id, 没有则 null。</summary>
        public string FindByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var e in List())
                if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return e.Id;
            return null;
        }

        /// <summary>把主 settings 里的白名单键抓成快照。Out* 是变长组, 单独带上。</summary>
        public static Dictionary<string, string> Capture(SettingsStore settings)
        {
            var snap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (settings == null) return snap;
            for (int i = 0; i < SnapshotKeys.Length; i++)
                if (settings.Has(SnapshotKeys[i])) snap[SnapshotKeys[i]] = settings.GetStr(SnapshotKeys[i]);
            foreach (string key in settings.SnapshotKeys())
                if (key.StartsWith("Out", StringComparison.OrdinalIgnoreCase)) snap[key] = settings.GetStr(key);
            return snap;
        }

        /// <summary>建议名: 规格 + 路数 + 时间戳, 同名自动加序号。用户可在输入框里改。</summary>
        public string SuggestName(Dictionary<string, string> snap)
        {
            string[] specs = { "单声道", "立体声", "2.1", "四声道", "5.1" };
            int spec = 1;
            if (snap != null && snap.ContainsKey("Spec")) int.TryParse(snap["Spec"], out spec);
            if (spec < 0 || spec >= specs.Length) spec = 1;
            int count = 0;
            if (snap != null && snap.ContainsKey("OutCount")) int.TryParse(snap["OutCount"], out count);

            string stem = specs[spec] + "-" + count + "路-" + DateTime.Now.ToString("yyyyMMdd-HHmm");
            string name = stem;
            for (int i = 2; FindByName(name) != null && i < 100; i++) name = stem + "-" + i;
            return name;
        }

        /// <summary>
        /// 保存一份配置。name 已由 UI 校验 (非空/无非法字符/重名处理); overwriteId 非空表示覆盖旧项。
        /// 返回新配置 id; null = 失败 (达到上限或 id 无效)。
        /// </summary>
        public string Save(string name, Dictionary<string, string> snap, string overwriteId)
        {
            var entries = List();
            bool overwrite = !string.IsNullOrEmpty(overwriteId);
            if (!overwrite && entries.Count >= MaxProfiles) return null;
            if (overwrite)
            {
                bool found = false;
                foreach (var e in entries) if (e.Id == overwriteId) { found = true; break; }
                if (!found) return null;
            }

            string id = overwrite ? overwriteId : NewId(entries);
            string pk = Prefix + id + ".";
            // 先清旧键, 免得从"多卡片"改成"少卡片"时留下 Out7.* 孤儿键
            store.RemovePrefix(pk);
            store.Put(pk + "Name", name ?? "");
            if (snap != null)
                foreach (var kv in snap)
                    if (!string.IsNullOrEmpty(kv.Key)) store.Put(pk + kv.Key, kv.Value ?? "");

            if (!overwrite)
            {
                string order = store.GetStr(OrderKey) ?? "";
                store.Put(OrderKey, order.Length == 0 ? id : order + "," + id);
            }
            store.Put(ActiveKey, id);
            return id;
        }

        /// <summary>删除一份配置 (整组前缀键), 顺带从 Order 移除; 若删的是当前项则清空 Active。</summary>
        public bool Delete(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            var entries = List();
            bool found = false;
            foreach (var e in entries) if (e.Id == id) { found = true; break; }
            if (!found) return false;

            store.RemovePrefix(Prefix + id + ".");
            var keep = new List<string>();
            foreach (var e in entries) if (e.Id != id) keep.Add(e.Id);
            store.Put(OrderKey, string.Join(",", keep.ToArray()));
            if (store.GetStr(ActiveKey) == id) store.Remove(ActiveKey);
            return true;
        }

        /// <summary>把某份配置写回主 settings 字典。调用方随后 WriteAll + LoadSettings 即完成即时生效。</summary>
        public bool ApplyTo(string id, SettingsStore settings)
        {
            if (settings == null || string.IsNullOrEmpty(id)) return false;
            string pk = Prefix + id + ".";
            bool found = false;
            foreach (var e in List()) if (e.Id == id) { found = true; break; }
            if (!found) return false;

            // 先清主字典里的旧白名单键 (尤其 Out* 整组), 再写快照 —— 否则少路数配置会留下旧卡片。
            for (int i = 0; i < SnapshotKeys.Length; i++) settings.Remove(SnapshotKeys[i]);
            settings.RemovePrefix("Out");
            foreach (string key in store.SnapshotKeys())
            {
                if (!key.StartsWith(pk, StringComparison.OrdinalIgnoreCase)) continue;
                string suffix = key.Substring(pk.Length);
                if (string.IsNullOrEmpty(suffix) || suffix == "Name") continue;
                settings.Put(suffix, store.GetStr(key));
            }
            store.Put(ActiveKey, id);
            return true;
        }

        public string LastError { get { return store.LastLoadError; } }

        public bool Write(out string error)
        {
            return store.WriteAll(out error);
        }

        static string NewId(List<SpecProfileEntry> existing)
        {
            // 时间戳 + 序号: 单调递增且跨进程可读, 不用 Guid 是为了 ini 里一眼能看出保存顺序
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            for (int i = 0; i < 1000; i++)
            {
                string id = stamp + "-" + i.ToString("D2");
                bool used = false;
                foreach (var e in existing) if (e.Id == id) { used = true; break; }
                if (!used) return id;
            }
            return stamp + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        }
    }
}
