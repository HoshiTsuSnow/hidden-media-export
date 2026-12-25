using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace HiddenMedia
{
    /// <summary>
    /// Checks that a directory can really be written to, and finds a usable
    /// alternative when it cannot. A low-integrity or protected process often
    /// fails on Desktop even though the folder exists and looks writable.
    /// </summary>
    public static class WriteProbe
    {
        /// <summary>Returns null when writable, otherwise the failure message.</summary>
        public static string Check(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, ".hmx-write-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (FileStream stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                    stream.WriteByte(0);
                }
                return null;
            }
            catch (Exception error)
            {
                return error.Message;
            }
        }

        /// <summary>
        /// Like <see cref="Check"/> but leaves no trace: a directory created only
        /// for the test is removed again, so scanning candidate locations does
        /// not scatter empty folders across the disk.
        /// </summary>
        static string Probe(string directory)
        {
            bool created = !Directory.Exists(directory);
            try
            {
                string error = Check(directory);
                if (error == null && created)
                {
                    try { Directory.Delete(directory, false); } catch { }
                }
                return error;
            }
            catch (Exception error)
            {
                return error.Message;
            }
        }

        /// <summary>First writable candidate: default Videos folder, other fixed drives, the app folder, then temp.</summary>
        public static string FindWritable(string preferred)
        {
            List<string> candidates = new List<string>();
            candidates.Add(Exporter.DefaultOutputDir());
            try
            {
                string preferredRoot = Path.GetPathRoot(preferred);
                DriveInfo[] drives = DriveInfo.GetDrives();
                for (int i = 0; i < drives.Length; i++)
                {
                    DriveInfo drive = drives[i];
                    if (drive.DriveType != DriveType.Fixed) continue;
                    if (!string.IsNullOrEmpty(preferredRoot) &&
                        string.Equals(drive.Name, preferredRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    candidates.Add(Path.Combine(drive.Name, "隐藏视频导出"));
                }
            }
            catch { }
            try
            {
                string appDir = Path.GetDirectoryName(Application.ExecutablePath);
                if (!string.IsNullOrEmpty(appDir)) candidates.Add(Path.Combine(appDir, "导出"));
            }
            catch { }
            try { candidates.Add(Path.Combine(Path.GetTempPath(), "隐藏视频导出")); } catch { }

            for (int i = 0; i < candidates.Count; i++)
            {
                string candidate = candidates[i];
                if (string.IsNullOrEmpty(candidate)) continue;
                if (Probe(candidate) == null) return candidate;
            }
            return null;
        }

        public static string Hint()
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            if (Integrity.IsRestricted())
            {
                text.Append("\n\n当前程序以「").Append(Integrity.LevelText()).Append("」权限运行，桌面和文档目录通常不可写。")
                    .Append("请从资源管理器直接双击运行本程序。");
            }
            text.Append("\n如果换目录后仍被拒绝，可能是 Windows“受控文件夹访问”或杀毒软件拦截，")
                .Append("请在系统设置中允许本程序，或改用 D 盘等普通目录。");
            return text.ToString();
        }
    }
}
