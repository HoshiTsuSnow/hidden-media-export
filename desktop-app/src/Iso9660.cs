using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace HiddenMedia
{
    /// <summary>One file or directory record found in an ISO 9660 tree.</summary>
    public sealed class IsoEntry
    {
        public string Path;
        public string Name;
        public long Extent;
        public long Size;
        public byte Flags;
        public bool IsDir;
        public bool Hidden;
        public bool MultiExtent;
    }

    public sealed class IsoVolume
    {
        public int BlockSize = 2048;
        public long VolumeSpaceSize;
        public long Bytes;
        public string VolumeId = "";
        public string SystemId = "";
        public bool HasJoliet;
        public List<IsoEntry> Primary = new List<IsoEntry>();
        public List<IsoEntry> Joliet = new List<IsoEntry>();
    }

    /// <summary>Reads an ISO 9660 (CDFS) volume from a drive or an image file.</summary>
    public static class Iso9660
    {
        public const int SectorSize = 2048;

        static ushort Le16(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        static long Le32(byte[] b, int o)
        {
            return (long)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        static Encoding _gbk;
        static Encoding Gbk
        {
            get
            {
                if (_gbk == null)
                {
                    try
                    {
                        _gbk = Encoding.GetEncoding(936, EncoderFallback.ReplacementFallback,
                            new DecoderReplacementFallback("\uFFFD"));
                    }
                    catch
                    {
                        _gbk = Encoding.GetEncoding(1252);
                    }
                }
                return _gbk;
            }
        }

        static string Ascii(byte[] raw, int start, int length)
        {
            StringBuilder sb = new StringBuilder(length);
            for (int i = 0; i < length; i++)
            {
                byte c = raw[start + i];
                if (c == 0) break;
                sb.Append(c >= 0x20 && c < 0x7f ? (char)c : '\uFFFD');
            }
            return sb.ToString();
        }

        static string TrimId(byte[] raw, int start, int length)
        {
            int end = start;
            while (end < start + length && raw[end] != 0) end++;
            bool high = false;
            for (int i = start; i < end; i++) if (raw[i] >= 0x80) { high = true; break; }
            string text = high
                ? Gbk.GetString(raw, start, end - start)
                : Ascii(raw, start, end - start);
            return text.TrimEnd(' ', '\u0000');
        }

        sealed class Record
        {
            public int Length;
            public long Extent;
            public long Size;
            public byte Flags;
            public string Name;
            public bool Self;
            public bool IsDir { get { return (Flags & 0x02) != 0; } }
            public bool Hidden { get { return (Flags & 0x01) != 0; } }
            public bool MultiExtent { get { return (Flags & 0x80) != 0; } }
        }

        static Record ParseRecord(byte[] buffer, int offset, bool joliet)
        {
            int length = buffer[offset];
            if (length < 34 || offset + length > buffer.Length) return null;
            Record r = new Record();
            r.Length = length;
            r.Extent = Le32(buffer, offset + 2);
            r.Size = Le32(buffer, offset + 10);
            r.Flags = buffer[offset + 25];
            int nameLength = buffer[offset + 32];
            if (offset + 33 + nameLength > buffer.Length) return null;
            r.Self = nameLength == 1 && (buffer[offset + 33] == 0 || buffer[offset + 33] == 1);
            if (r.Self)
            {
                r.Name = "";
            }
            else if (joliet)
            {
                r.Name = Encoding.BigEndianUnicode.GetString(buffer, offset + 33, nameLength);
            }
            else
            {
                bool high = false;
                for (int i = 0; i < nameLength; i++) if (buffer[offset + 33 + i] >= 0x80) { high = true; break; }
                r.Name = high
                    ? Gbk.GetString(buffer, offset + 33, nameLength)
                    : Encoding.ASCII.GetString(buffer, offset + 33, nameLength);
            }
            if (r.Name.EndsWith(";1", StringComparison.Ordinal)) r.Name = r.Name.Substring(0, r.Name.Length - 2);
            return r;
        }

        /// <summary>
        /// Detect a directory whose record was disguised as a small file.
        ///
        /// Some discs store the real directory record with the directory bit
        /// cleared and the associated-file bit set, giving a 2 KB "file" that a
        /// normal reader never descends into. The extent still begins with a
        /// valid self record, which is what this check looks for.
        /// </summary>
        static bool TryDirectory(DiscSource source, int blockSize, long extent, long declaredSize, out long directorySize)
        {
            directorySize = 0;
            if (declaredSize <= 0 || declaredSize > 65536) return false;
            byte[] head;
            try { head = source.ReadAt(extent * blockSize, SectorSize); }
            catch { return false; }
            if (head.Length < 34) return false;
            int length = head[0];
            if (length < 34 || length > SectorSize) return false;
            if ((head[25] & 0x02) == 0) return false;
            if (Le32(head, 2) != extent) return false;
            if (head[32] != 1 || (head[33] != 0 && head[33] != 1)) return false;
            long size = Le32(head, 10);
            if (size <= 0 || size > 1024 * 1024) return false;
            directorySize = size;
            return true;
        }

        sealed class Frame
        {
            public long Extent;
            public long Size;
            public string Prefix;
        }

        static List<IsoEntry> Walk(DiscSource source, int blockSize, long rootExtent, long rootSize, bool joliet, int limit)
        {
            List<IsoEntry> entries = new List<IsoEntry>();
            Stack<Frame> stack = new Stack<Frame>();
            HashSet<string> seen = new HashSet<string>();
            Frame rootFrame = new Frame();
            rootFrame.Extent = rootExtent;
            rootFrame.Size = rootSize;
            rootFrame.Prefix = "";
            stack.Push(rootFrame);
            int guard = 0;
            while (stack.Count > 0)
            {
                Frame frame = stack.Pop();
                string key = frame.Extent.ToString(CultureInfo.InvariantCulture) + ":" + frame.Size.ToString(CultureInfo.InvariantCulture);
                if (seen.Contains(key)) continue;
                seen.Add(key);
                int count = (int)((frame.Size + SectorSize - 1) / SectorSize);
                byte[] data = source.ReadAt(frame.Extent * blockSize, count * SectorSize);
                int offset = 0;
                while (offset < data.Length)
                {
                    int length = data[offset];
                    if (length == 0)
                    {
                        offset = (offset / SectorSize + 1) * SectorSize;
                        continue;
                    }
                    if (offset + length > data.Length) break;
                    Record record = ParseRecord(data, offset, joliet);
                    offset += length;
                    if (record == null || record.Self) continue;
                    IsoEntry entry = new IsoEntry();
                    entry.Name = record.Name;
                    entry.Path = frame.Prefix.Length == 0 ? record.Name : frame.Prefix + "/" + record.Name;
                    entry.Extent = record.Extent;
                    entry.Size = record.Size;
                    entry.Flags = record.Flags;
                    entry.IsDir = record.IsDir;
                    entry.Hidden = record.Hidden;
                    entry.MultiExtent = record.MultiExtent;
                    entries.Add(entry);
                    if (entries.Count > limit) throw new InvalidDataException("目录项超过上限，已中止");
                    long childSize = record.Size;
                    bool descend = record.IsDir;
                    if (!descend)
                    {
                        long disguised;
                        if (TryDirectory(source, blockSize, record.Extent, record.Size, out disguised))
                        {
                            descend = true;
                            childSize = disguised;
                            entry.IsDir = true;
                        }
                    }
                    if (descend)
                    {
                        Frame child = new Frame();
                        child.Extent = record.Extent;
                        child.Size = childSize;
                        child.Prefix = entry.Path;
                        stack.Push(child);
                    }
                    guard++;
                    if (guard > limit * 4) throw new InvalidDataException("目录结构异常，已中止");
                }
            }
            return entries;
        }

        public static IsoVolume Read(DiscSource source)
        {
            byte[] descriptors = source.ReadAt(16L * SectorSize, 16 * SectorSize);
            int pvd = -1;
            int svd = -1;
            for (int index = 0; index < 16; index++)
            {
                int offset = index * SectorSize;
                string id = Encoding.ASCII.GetString(descriptors, offset + 1, 5);
                if (id != "CD001") continue;
                byte type = descriptors[offset];
                if (type == 1 && pvd < 0) pvd = offset;
                if (type == 2 && svd < 0)
                {
                    if (descriptors[offset + 88] == 0x25 && descriptors[offset + 89] == 0x2f) svd = offset;
                }
                if (type == 255) break;
            }
            if (pvd < 0)
                throw new InvalidDataException("第 16 扇区没有 ISO 9660 主卷描述符：这可能是 UDF 光盘、音频 CD 或空盘，暂不支持。");

            IsoVolume volume = new IsoVolume();
            volume.BlockSize = Le16(descriptors, pvd + 128);
            if (volume.BlockSize <= 0) volume.BlockSize = SectorSize;
            volume.VolumeSpaceSize = Le32(descriptors, pvd + 80);
            volume.Bytes = volume.VolumeSpaceSize * volume.BlockSize;
            volume.VolumeId = TrimId(descriptors, pvd + 40, 32);
            volume.SystemId = TrimId(descriptors, pvd + 8, 32);

            Record root = ParseRecord(descriptors, pvd + 156, false);
            if (root == null) throw new InvalidDataException("主卷描述符损坏：缺少根目录记录。");
            volume.Primary = Walk(source, volume.BlockSize, root.Extent, root.Size, false, 200000);

            if (svd >= 0)
            {
                Record jroot = ParseRecord(descriptors, svd + 156, true);
                if (jroot != null)
                {
                    volume.HasJoliet = true;
                    volume.Joliet = Walk(source, volume.BlockSize, jroot.Extent, jroot.Size, true, 200000);
                }
            }

            if (source.Size <= 0 && volume.Bytes > 0) source.SetSize(volume.Bytes);
            return volume;
        }
    }
}
