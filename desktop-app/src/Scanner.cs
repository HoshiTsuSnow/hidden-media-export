using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HiddenMedia
{
    public sealed class MediaItem
    {
        public string Path;
        public string Name;
        public string Reason;
        public string Extension;
        public long Extent;
        public long Size;
        public bool Hidden;
        public long Bytes;
        public string Md5 = "";
        public string Dest = "";
        public ProbeResult Probe;
        public string Error = "";
    }

    public sealed class ScanResult
    {
        public string Target;
        public IsoVolume Volume;
        public List<MediaItem> Items = new List<MediaItem>();
        public int HiddenCount;
        public int VisibleCount;
    }

    public static class Scanner
    {
        public static readonly string[] DefaultExtensions = new string[]
        {
            "mp4", "m4v", "mkv", "webm", "avi", "divx", "mov", "wmv", "asf", "flv", "f4v",
            "mpg", "mpeg", "m2v", "vob", "ts", "m2ts", "mts", "rm", "rmvb", "3gp", "ogv", "ogm"
        };

        public static string ReasonText(string reason)
        {
            switch (reason)
            {
                case "not-in-joliet": return "不在 Joliet 目录视图中";
                case "joliet-stub": return "Joliet 中是小尺寸假条目";
                case "hidden-flag": return "目录记录带隐藏标志";
                case "joliet-hidden-only": return "仅在 Joliet 树中被隐藏";
                case "multi-extent-unsupported": return "多区段文件，暂不支持";
                case "visible": return "正常可见";
                default: return reason;
            }
        }

        public static ScanResult Scan(string target, string[] extensions)
        {
            ScanResult result = new ScanResult();
            result.Target = target;
            using (DiscSource source = DiscSource.Open(target))
            {
                IsoVolume volume = Iso9660.Read(source);
                result.Volume = volume;
                result.Target = source.Display;

                HashSet<string> allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string[] exts = extensions != null && extensions.Length > 0 ? extensions : DefaultExtensions;
                for (int i = 0; i < exts.Length; i++)
                {
                    string e = exts[i].Trim().TrimStart('.');
                    if (e.Length > 0) allowed.Add(e);
                }

                Dictionary<string, IsoEntry> joliet = new Dictionary<string, IsoEntry>(StringComparer.OrdinalIgnoreCase);
                if (volume.HasJoliet)
                {
                    for (int i = 0; i < volume.Joliet.Count; i++)
                    {
                        IsoEntry entry = volume.Joliet[i];
                        if (entry.IsDir) continue;
                        string key = Normalize(entry.Path);
                        if (!joliet.ContainsKey(key)) joliet[key] = entry;
                    }
                }

                HashSet<string> seen = new HashSet<string>();
                for (int i = 0; i < volume.Primary.Count; i++)
                {
                    IsoEntry entry = volume.Primary[i];
                    if (entry.IsDir) continue;
                    string ext = ExtensionOf(entry.Name);
                    if (!allowed.Contains(ext)) continue;

                    string reason;
                    if (entry.MultiExtent)
                    {
                        reason = "multi-extent-unsupported";
                    }
                    else if (!volume.HasJoliet)
                    {
                        reason = entry.Hidden ? "hidden-flag" : "visible";
                    }
                    else
                    {
                        IsoEntry twin;
                        if (!joliet.TryGetValue(Normalize(entry.Path), out twin)) reason = "not-in-joliet";
                        else if (twin.Extent != entry.Extent || twin.Size != entry.Size) reason = "joliet-stub";
                        else if (twin.Hidden || entry.Hidden) reason = "hidden-flag";
                        else reason = "visible";
                    }
                    Add(result, entry, reason, seen);
                }

                if (volume.HasJoliet)
                {
                    for (int i = 0; i < volume.Joliet.Count; i++)
                    {
                        IsoEntry entry = volume.Joliet[i];
                        if (entry.IsDir || entry.MultiExtent || !entry.Hidden) continue;
                        if (!allowed.Contains(ExtensionOf(entry.Name))) continue;
                        Add(result, entry, "joliet-hidden-only", seen);
                    }
                }
                result.Items.Sort(delegate (MediaItem a, MediaItem b) { return a.Extent.CompareTo(b.Extent); });
                ResolveSizes(source, volume, result.Items);
            }
            for (int i = 0; i < result.Items.Count; i++)
            {
                if (result.Items[i].Hidden) result.HiddenCount++;
                else result.VisibleCount++;
            }
            return result;
        }

        static long Be32(byte[] b, int o)
        {
            return ((long)b[o] << 24) | ((long)b[o + 1] << 16) | ((long)b[o + 2] << 8) | b[o + 3];
        }

        static long Be64(byte[] b, int o)
        {
            long value = 0;
            for (int i = 0; i < 8; i++) value = (value << 8) | b[o + i];
            return value;
        }

        /// <summary>
        /// Walk an MP4 box chain and return the end of its last valid box.
        /// A disc authored with 32-bit sizes stores 0x7FFFFFFF for anything
        /// above 2 GB; the container itself still records the real length.
        /// </summary>
        static long ContainerLength(DiscSource source, long offset, long limit)
        {
            try
            {
                byte[] head = source.ReadAt(offset, 16);
                if (head.Length < 12 || Encoding.ASCII.GetString(head, 4, 4) != "ftyp") return limit;
                long pos = 0;
                for (int guard = 0; guard < 64 && pos + 8 <= limit; guard++)
                {
                    byte[] h = source.ReadAt(offset + pos, 16);
                    if (h.Length < 8) break;
                    long size = Be32(h, 0);
                    int header = 8;
                    if (size == 1)
                    {
                        if (h.Length < 16) break;
                        size = Be64(h, 8);
                        header = 16;
                    }
                    else if (size == 0)
                    {
                        // Zero-size trailer after the last box is disc padding,
                        // not an "extends to end of file" box.
                        break;
                    }
                    if (size < header || pos + size > limit) break;
                    pos += size;
                }
                return pos > 0 ? pos : limit;
            }
            catch
            {
                return limit;
            }
        }

        /// <summary>
        /// Repair sizes that a 32-bit authoring tool clamped to 2 GB - 1, and
        /// any declared size that runs past the disc or into the next file.
        /// </summary>
        static void ResolveSizes(DiscSource source, IsoVolume volume, List<MediaItem> items)
        {
            long discBytes = volume.Bytes;
            for (int i = 0; i < items.Count; i++)
            {
                MediaItem item = items[i];
                long start = item.Extent * volume.BlockSize;
                bool clamped = item.Size >= 2147483647L;
                bool overflows = start + item.Size > discBytes;
                if (!clamped && !overflows) continue;

                long limit = discBytes - start;
                for (int k = i + 1; k < items.Count; k++)
                {
                    long nextStart = items[k].Extent * volume.BlockSize;
                    if (nextStart > start && nextStart - start < limit)
                    {
                        limit = nextStart - start;
                        break;
                    }
                }
                if (limit <= 0) continue;
                long real = ContainerLength(source, start, limit);
                if (real <= 0 || real > limit) real = limit;
                item.Size = real;
            }
        }

        static void Add(ScanResult result, IsoEntry entry, string reason, HashSet<string> seen)
        {
            string key = entry.Extent.ToString(CultureInfo.InvariantCulture) + ":" + entry.Size.ToString(CultureInfo.InvariantCulture);
            if (seen.Contains(key)) return;
            seen.Add(key);
            MediaItem item = new MediaItem();
            item.Path = entry.Path;
            item.Name = entry.Name;
            item.Extent = entry.Extent;
            item.Size = entry.Size;
            item.Reason = reason;
            item.Extension = ExtensionOf(entry.Name);
            item.Hidden = reason != "visible";
            result.Items.Add(item);
        }

        static string Normalize(string path)
        {
            return path.Replace('\\', '/').Trim('/').ToLowerInvariant();
        }

        public static string ExtensionOf(string name)
        {
            int dot = name.LastIndexOf('.');
            if (dot <= 0 || dot == name.Length - 1) return "";
            return name.Substring(dot + 1).ToLowerInvariant();
        }

        public static string SanitizeSegment(string segment)
        {
            if (segment == null) segment = "";
            StringBuilder sb = new StringBuilder(segment.Length);
            for (int i = 0; i < segment.Length; i++)
            {
                char c = segment[i];
                if (c < 0x20 || c == '<' || c == '>' || c == ':' || c == '"' || c == '/' || c == '\\' || c == '|' || c == '?' || c == '*')
                    sb.Append('_');
                else if (c == '\uFFFD')
                    continue;
                else
                    sb.Append(c);
            }
            string value = sb.ToString().Trim().TrimEnd('.');
            if (value.Length == 0) value = "unnamed";
            string[] reserved = { "con", "prn", "aux", "nul", "com1", "com2", "com3", "com4", "lpt1", "lpt2", "lpt3" };
            for (int i = 0; i < reserved.Length; i++)
                if (string.Equals(value, reserved[i], StringComparison.OrdinalIgnoreCase)) value = "_" + value;
            if (value.Length > 96) value = value.Substring(0, 96);
            return value;
        }

        public static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            if (unit == 0) return Math.Round(value).ToString(CultureInfo.InvariantCulture) + " " + units[unit];
            return (value >= 100 ? Math.Round(value).ToString(CultureInfo.InvariantCulture)
                : value.ToString("0.0", CultureInfo.InvariantCulture)) + " " + units[unit];
        }

        public static string FormatDuration(double seconds)
        {
            if (seconds <= 0 || double.IsNaN(seconds)) return "";
            int total = (int)Math.Round(seconds);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", h, m, s);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", m, s);
        }
    }
}
