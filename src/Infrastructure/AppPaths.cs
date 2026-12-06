using System;
using System.IO;

namespace StereoSplitter.Infrastructure
{
    /// <summary>
    /// 运行期数据位置 (配置 / 日志) 的唯一来源 (R-04)。
    ///
    /// <para><b>要解决的问题</b>: 配置与会话日志原先都写在 exe 同目录。
    /// 装到 <c>C:\Program Files\...</c> 时该目录不可写 —— <c>Load()</c> 读不到 ini
    /// (缺文件不算错误, 不置 LastLoadError) → 以默认值启动 → 之后每次 <c>WriteAll</c> 都失败,
    /// 于是每 60 秒一条"设置写入失败", 用户的全部配置**每次重启归零**, 而且日志也写不下来,
    /// 连"为什么丢设置"都查不到。</para>
    ///
    /// <para><b>策略</b>: 能写就还用 exe 目录 (便携模式)。本项目就是这么分发的 ——
    /// 配置跟着程序走、换台机器拷一个文件夹就行, 这个直觉不该被改掉。只有 exe 目录不可写时,
    /// 才退到 <c>%LOCALAPPDATA%\AudioSplitter</c>, 并把 exe 目录里已有的 ini 复制一份过去
    /// (只复制一次, 已存在则不覆盖), 于是"装到 Program Files"从"每次丢设置"变成
    /// "第一次迁移, 之后一切正常"。</para>
    ///
    /// <para><b>为什么统一裁掉尾部分隔符</b>: <c>AppDomain.BaseDirectory</c> 带尾部分隔符, 而
    /// <c>Path.GetDirectoryName(...)</c> 不带; 两处混用会让"同一个目录"在字符串比较里不相等
    /// (SettingsStore 的跨进程锁就是按路径算 FNV 的, 不同写法会算出两把锁)。</para>
    /// </summary>
    static class AppPaths
    {
        // 程序显示名/exe 名已改成「音频分流」, 但这两个旧名是升级迁移的锚点:
        // 改掉会让老用户的 ini 与 %LOCALAPPDATA% 备份同时失联, 所以原样保留。
        /// <summary>%LOCALAPPDATA% 下的子目录名。</summary>
        public const string ProductFolder = "AudioSplitter";

        const string IniName = "SplitterGUI.ini";

        static readonly object gate = new object();
        static bool resolved;
        static string dataDir;
        static bool portable;
        static bool readOnly;      // 批207: 三个候选目录全部不可写 → 只读降级
        static string resolveNote;   // 迁移/回退的说明, 供 UI 启动日志取用 (null = 一切照旧)

        /// <summary>exe 所在目录 (无尾部分隔符)。用 BaseDirectory 而不是
        /// <c>Application.ExecutablePath</c>: 二者在桌面应用里等价, 但前者不让
        /// Infrastructure 层反过来依赖 WinForms。</summary>
        public static string ExeDir
        {
            get
            {
                string dir = null;
                try { dir = AppDomain.CurrentDomain.BaseDirectory; } catch { }
                if (string.IsNullOrEmpty(dir)) return ".";
                return TrimSeparator(dir);
            }
        }

        /// <summary>配置与日志的根目录 (懒解析, 进程内只算一次)。</summary>
        public static string DataDir
        {
            get { EnsureResolved(); return dataDir; }
        }

        /// <summary>true = 配置与日志就在 exe 目录 (便携模式)。</summary>
        public static bool IsPortable
        {
            get { EnsureResolved(); return portable; }
        }

        /// <summary>
        /// 批207 (审查 P2-13): exe 目录、%LOCALAPPDATA% 与临时目录全部不可写。
        /// 此时不能再反复往已知不可写的目录里写 —— 调用方应跳过写盘并给出可见的降级提示。
        /// </summary>
        public static bool ReadOnly
        {
            get { EnsureResolved(); return readOnly; }
        }

        /// <summary>一次性的落位说明 (回退到 LOCALAPPDATA / 迁移了旧 ini); null = 无需提示。</summary>
        public static string ResolveNote
        {
            get { EnsureResolved(); return resolveNote; }
        }

        public static string IniPath { get { return Path.Combine(DataDir, IniName); } }

        /// <summary>「配置」快照的独立 ini: 与主设置同目录, 分离是为了让删除配置不会
        /// 碰主 ini 的白名单键, 也让用户能直接拷走这一份配置文件。</summary>
        public static string ProfilesIniPath { get { return Path.Combine(DataDir, "SplitterGUI.Profiles.ini"); } }

        public static string LogDir { get { return Path.Combine(DataDir, "log"); } }

        static void EnsureResolved()
        {
            if (resolved) return;
            lock (gate)
            {
                if (resolved) return;
                try { Resolve(); }
                catch
                {
                    // 解析本身不该让程序起不来: 实在不行就退回"和以前一样"(exe 目录)。
                    // 批207: 但既然解析都炸了, 就按只读降级处理, 不去反复写一个多半不可写的目录。
                    dataDir = ExeDir;
                    portable = true;
                    readOnly = true;
                    resolveNote = "运行期目录解析失败，已进入只读降级模式：本次运行不写配置与日志";
                }
                resolved = true;
            }
        }

        static void Resolve()
        {
            string exe = ExeDir;
            if (IsWritable(exe))
            {
                dataDir = exe;
                portable = true;
                return;
            }

            string fallback = LocalDataDir();
            if (TryPrepare(fallback))
            {
                dataDir = fallback;
                portable = false;
                MigrateIniOnce(exe, fallback);
                return;
            }

            // 批207 (审查 P2-13): LOCALAPPDATA 也建不出来/写不进去时, 再试一个明确的临时
            // 会话目录 —— 旧实现直接退回 exe 目录, 于是每 60 秒一条"设置写入失败"。
            string temp = TempSessionDir();
            if (TryPrepare(temp))
            {
                dataDir = temp;
                portable = false;
                resolveNote = "exe 目录与 %LOCALAPPDATA% 均不可写，配置与日志改存到临时目录 " + temp +
                              "（临时目录可能被系统清理，请尽快修复目录权限）";
                return;
            }

            // 三个位置全部不可写 → 可见的只读降级, 而不是继续往已知不可写的目录里写。
            readOnly = true;
            dataDir = exe;
            portable = true;
            resolveNote = "exe 目录、%LOCALAPPDATA% 与临时目录均不可写，已进入只读降级模式：" +
                          "本次运行不写配置与日志（改动不会保留）";
        }

        /// <summary>把 exe 目录里随安装包发下来的 ini 复制一份到回退目录 (只复制一次, 已存在则不覆盖)。</summary>
        static void MigrateIniOnce(string exe, string fallback)
        {
            string src = Path.Combine(exe, IniName);
            string dst = Path.Combine(fallback, IniName);
            if (File.Exists(src) && !File.Exists(dst))
            {
                try
                {
                    File.Copy(src, dst);
                    resolveNote = "exe 目录不可写（" + exe + "），已把原有配置迁移到 " + dst;
                }
                catch (Exception ex)
                {
                    resolveNote = "exe 目录不可写（" + exe + "），迁移原有配置失败（" + ex.Message + "），" +
                                  "将以默认值启动并把新配置保存到 " + dst;
                }
            }
            else
            {
                resolveNote = "exe 目录不可写（" + exe + "），配置与日志改存到 " + fallback;
            }
        }

        /// <summary>建目录并真写一次探针文件; 任何一步失败都算这个位置不可用。</summary>
        static bool TryPrepare(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            try { Directory.CreateDirectory(dir); }
            catch { return false; }
            return IsWritable(dir);
        }

        /// <summary>批207: 最后兜底的临时会话目录 (与 LocalDataDir 的 TEMP 退化不同:
        /// 这里是 LOCALAPPDATA 存在但不可写时才会走到)。</summary>
        static string TempSessionDir()
        {
            string root = null;
            try { root = Path.GetTempPath(); } catch { }
            if (string.IsNullOrEmpty(root)) return null;
            return Path.Combine(TrimSeparator(root), ProductFolder + "-fallback");
        }

        /// <summary>%LOCALAPPDATA%\AudioSplitter; 取不到就退 %TEMP%\AudioSplitter。</summary>
        static string LocalDataDir()
        {
            string root = null;
            try { root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch { }
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                try { root = Path.GetTempPath(); } catch { }
            }
            if (string.IsNullOrEmpty(root)) root = ".";
            return Path.Combine(TrimSeparator(root), ProductFolder);
        }

        /// <summary>
        /// 真去建一个临时文件再删 —— 只查 ACL 不可靠 (继承的拒绝项、只读属性、
        /// 受控文件夹访问 都会让"看起来可写"的目录实际写不进去)。CreateNew + DeleteOnClose
        /// 保证连异常路径都不留垃圾文件。
        /// </summary>
        static bool IsWritable(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            try
            {
                if (!Directory.Exists(dir)) return false;
                string probe = Path.Combine(dir, ".write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                           FileOptions.DeleteOnClose))
                { }
                return true;
            }
            catch { return false; }
        }

        static string TrimSeparator(string dir)
        {
            if (string.IsNullOrEmpty(dir) || dir.Length <= 1) return dir;
            char last = dir[dir.Length - 1];
            if (last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar)
                return dir.Substring(0, dir.Length - 1);
            return dir;
        }
    }
}
