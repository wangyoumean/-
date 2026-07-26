using System;
using System.IO;

namespace MouseDebounceV2
{
    /// <summary>
    /// 持久化设置，保存到 %AppData%\MouseDebounceV2\settings.ini
    /// （简单的 key=value 格式，零依赖）。与 v1 使用不同目录，互不影响。
    /// </summary>
    internal sealed class AppSettings
    {
        public const int CurrentVersion = 2;

        public int Version = CurrentVersion;
        public int Interval = MouseDebounceEngine.DefaultIntervalMilliseconds;
        public bool AutoStartFilter;
        public bool MinimizeOnClose = true;
        public long BlockedCount;

        public static string FilePath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "MouseDebounceV2", "settings.ini");
            }
        }

        public static AppSettings Load()
        {
            AppSettings settings = new AppSettings();
            try
            {
                string path = FilePath;
                // 首次运行时继承 v1 的设置，方便迁移。
                if (!File.Exists(path))
                {
                    string legacy = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "MouseDebounce", "settings.ini");
                    if (!File.Exists(legacy)) return settings;
                    path = legacy;
                }

                int version = 0;
                bool hasVersion = false;
                foreach (string line in File.ReadAllLines(path))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string key = line.Substring(0, idx).Trim();
                    string value = line.Substring(idx + 1).Trim();

                    switch (key)
                    {
                        case "Version":
                            int parsedVersion;
                            if (int.TryParse(value, out parsedVersion) && parsedVersion > 0)
                            {
                                version = parsedVersion;
                                hasVersion = true;
                            }
                            break;
                        case "Interval":
                            int interval;
                            if (int.TryParse(value, out interval))
                                settings.Interval = Math.Max(
                                    MouseDebounceEngine.MinimumIntervalMilliseconds,
                                    Math.Min(MouseDebounceEngine.MaximumIntervalMilliseconds, interval));
                            break;
                        case "AutoStartFilter":
                            settings.AutoStartFilter = value == "1";
                            break;
                        case "MinimizeOnClose":
                            settings.MinimizeOnClose = value != "0";
                            break;
                        case "BlockedCount":
                            long count;
                            if (long.TryParse(value, out count) && count >= 0)
                                settings.BlockedCount = count;
                            break;
                    }
                }

                // Version 1 measured DOWN-to-DOWN time; carrying such a value
                // (e.g. 240 ms) into the release-gap model would suppress
                // normal double-clicks.
                if (!hasVersion || version < CurrentVersion)
                {
                    settings.Interval = MouseDebounceEngine.DefaultIntervalMilliseconds;
                }
                settings.Version = CurrentVersion;
            }
            catch
            {
                // 设置损坏时使用默认值，不影响主功能
            }
            return settings;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[]
                {
                    "Version=" + CurrentVersion,
                    "Interval=" + Interval,
                    "AutoStartFilter=" + (AutoStartFilter ? "1" : "0"),
                    "MinimizeOnClose=" + (MinimizeOnClose ? "1" : "0"),
                    "BlockedCount=" + BlockedCount
                });
            }
            catch
            {
                // 保存失败（如磁盘只读）不打扰用户
            }
        }
    }
}
