using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace HSCentric
{
    // One instance per launch. Never select the newest folder across accounts.
    [Serializable]
    internal sealed class BattleNetLogSession
    {
        internal const string Suspended = "ERROR_GAME_ACCOUNT_SUSPENDED";
        private static readonly Regex SuspensionCode = new Regex(@"\b" + Suspended + @"\b", RegexOptions.CultureInvariant);
        private readonly string logsRoot;
        private readonly string previous;
        private readonly DateTime startedUtc;
        private string directory;
        private bool ambiguous;
        private long checkedLength = -1;
        private DateTime checkedWriteUtc;

        internal static BattleNetLogSession BeforeLaunch(HSUnit unit)
        {
            try { return new BattleNetLogSession(unit.HSPath, unit.GetHSLogPath(), DateTime.UtcNow); }
            catch (Exception ex) when (IsLogError(ex))
            {
                Out.Error($"[{unit.ID}] 无法确认启动前的日志目录，本次不判定封禁。");
                return null;
            }
        }

        private static bool IsLogError(Exception ex) => ex is IOException || ex is UnauthorizedAccessException ||
            ex is ArgumentException || ex is NotSupportedException;

        internal BattleNetLogSession(string gamePath, string previousDirectory, DateTime launchUtc)
        {
            logsRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(gamePath), "Logs"));
            previous = Normalize(previousDirectory);
            startedUtc = launchUtc;
        }

        private static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return null;
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool Same(string left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private bool IsCurrentDirectory(string path)
        {
            if (path == null || Same(path, previous) || !Same(Path.GetDirectoryName(path), logsRoot)) return false;
            if (directory != null && !Same(directory, path)) return false;
            // The game timestamps the directory with local time, rounded down to seconds.
            if (!DateTime.TryParseExact(Path.GetFileName(path), "'Hearthstone_'yyyy_MM_dd_HH_mm_ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime stamp)) return false;
            double seconds = (stamp - startedUtc.ToLocalTime()).TotalSeconds;
            return seconds >= -1 && seconds <= 60;
        }

        internal bool HasSuspension(HSUnit owner, IEnumerable<HSUnit> accounts)
        {
            if (ambiguous) return false;
            try
            {
                string path = Normalize(owner.GetHSLogPath());
                if (!IsCurrentDirectory(path)) return false;
                var file = new FileInfo(Path.Combine(path, "BattleNet.log"));
                if (!file.Exists || file.CreationTimeUtc < startedUtc || file.LastWriteTimeUtc < startedUtc) return false;
                directory = path;
                long length = file.Length;
                DateTime written = file.LastWriteTimeUtc;
                if (length == checkedLength && written == checkedWriteUtc) return false;

                using (var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (!SuspensionCode.IsMatch(line)) continue;
                        // A copied config or two clients claiming the same session is not proof of ownership.
                        foreach (var other in accounts)
                        {
                            if (ReferenceEquals(owner, other)) continue;
                            if (Same(path, other.LogSession?.directory) || Same(path, Normalize(other.GetHSLogPath())))
                            {
                                // A later config rewrite cannot disambiguate a shared log retroactively.
                                ambiguous = true;
                                return false;
                            }
                        }
                        return true;
                    }
                }
                checkedLength = length;
                checkedWriteUtc = written;
            }
            catch (Exception ex) when (IsLogError(ex))
            {
                // The plugin may still be writing its config, or the game may have rotated the log.
            }
            return false;
        }
    }
}
