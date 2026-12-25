using System;
using System.Collections.Generic;
using System.Text;

namespace HiddenMedia
{
    public sealed class ProbeResult
    {
        public string Container = "unknown";
        public double DurationSec;
        public int Width;
        public int Height;
        public string Codec = "";
        public string AudioCodec = "";
        public bool? Plaintext;
        public string Detail = "";
    }

    /// <summary>
    /// Identifies a media container and, for MP4, checks that the sample data is
    /// a plain playable stream rather than encrypted bytes.
    /// </summary>
    public static class MediaProbe
    {
        public delegate byte[] ReadFunc(long offset, int length);

        static int Be16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }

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

        sealed class Box
        {
            public string Type;
            public long Start;   // content start
            public long End;
        }

        static List<Box> Boxes(byte[] data, int start, int end)
        {
            List<Box> list = new List<Box>();
            int pos = start;
            while (pos + 8 <= end)
            {
                long size = Be32(data, pos);
                string type = Encoding.ASCII.GetString(data, pos + 4, 4);
                int header = 8;
                if (size == 1)
                {
                    if (pos + 16 > end) break;
                    size = Be64(data, pos + 8);
                    header = 16;
                }
                else if (size == 0)
                {
                    size = end - pos;
                }
                if (size < header || pos + size > end) break;
                Box box = new Box();
                box.Type = type;
                box.Start = pos + header;
                box.End = pos + size;
                list.Add(box);
                pos += (int)size;
            }
            return list;
        }

        static List<Box> Find(byte[] data, int start, int end, string[] path)
        {
            List<Box> current = new List<Box>();
            Box root = new Box();
            root.Type = "";
            root.Start = start;
            root.End = end;
            current.Add(root);
            for (int i = 0; i < path.Length; i++)
            {
                List<Box> next = new List<Box>();
                for (int c = 0; c < current.Count; c++)
                {
                    List<Box> children = Boxes(data, (int)current[c].Start, (int)current[c].End);
                    for (int k = 0; k < children.Count; k++)
                        if (children[k].Type == path[i]) next.Add(children[k]);
                }
                current = next;
                if (current.Count == 0) return current;
            }
            return current;
        }

        static string MagicContainer(byte[] head)
        {
            if (head.Length >= 4 && head[0] == 0x1a && head[1] == 0x45 && head[2] == 0xdf && head[3] == 0xa3) return "matroska";
            if (head.Length >= 12 && Encoding.ASCII.GetString(head, 0, 4) == "RIFF" && Encoding.ASCII.GetString(head, 8, 4) == "AVI ") return "avi";
            if (head.Length >= 4 && head[0] == 0 && head[1] == 0 && head[2] == 1 && head[3] == 0xba) return "mpeg-ps";
            if (head.Length >= 4 && Encoding.ASCII.GetString(head, 0, 3) == "FLV") return "flv";
            if (head.Length >= 8 && Be32(head, 0) == 0x3026b275L && Be32(head, 4) == 0x8e66cf11L) return "asf";
            if (head.Length >= 4 && Encoding.ASCII.GetString(head, 0, 4) == ".RMF") return "realmedia";
            if (head.Length > 188 && head[0] == 0x47 && head[188] == 0x47) return "mpeg-ts";
            return null;
        }

        public static ProbeResult Probe(ReadFunc read, long size)
        {
            ProbeResult result = new ProbeResult();
            if (size < 16) return result;
            byte[] head = read(0, (int)Math.Min(64, size));
            if (head.Length >= 12 && Encoding.ASCII.GetString(head, 4, 4) == "ftyp")
                return ProbeMp4(read, size);
            string magic = MagicContainer(head);
            if (magic != null)
            {
                result.Container = magic;
                result.Detail = "recognized " + magic + " container";
            }
            return result;
        }

        static ProbeResult ProbeMp4(ReadFunc read, long size)
        {
            ProbeResult result = new ProbeResult();
            result.Container = "mp4";

            List<Box> top = new List<Box>();
            long pos = 0;
            while (pos + 8 <= size && top.Count < 128)
            {
                byte[] header = read(pos, (int)Math.Min(32, size - pos));
                if (header.Length < 8) break;
                long boxSize = Be32(header, 0);
                string type = Encoding.ASCII.GetString(header, 4, 4);
                long boxHeader = 8;
                if (boxSize == 1)
                {
                    if (header.Length < 16) break;
                    boxSize = Be64(header, 8);
                    boxHeader = 16;
                }
                else if (boxSize == 0)
                {
                    boxSize = size - pos;
                }
                if (boxSize < boxHeader || pos + boxSize > size) break;
                Box box = new Box();
                box.Type = type;
                box.Start = pos + boxHeader;
                box.End = pos + boxSize;
                top.Add(box);
                pos += boxSize;
            }

            Box moov = null;
            Box mdat = null;
            for (int i = 0; i < top.Count; i++)
            {
                if (top[i].Type == "moov" && moov == null) moov = top[i];
                if (top[i].Type == "mdat" && mdat == null) mdat = top[i];
            }
            if (moov == null || mdat == null)
            {
                result.Plaintext = false;
                result.Detail = "missing moov or mdat box";
                return result;
            }
            long moovSize = moov.End - moov.Start;
            if (moovSize > 16L * 1024 * 1024)
            {
                result.Detail = "moov box too large to inspect";
                return result;
            }
            byte[] moovData = read(moov.Start, (int)moovSize);

            List<Box> mvhd = Find(moovData, 0, moovData.Length, new string[] { "mvhd" });
            if (mvhd.Count > 0)
            {
                int start = (int)mvhd[0].Start;
                byte version = moovData[start];
                if (version == 1)
                {
                    long timescale = Be32(moovData, start + 20);
                    long duration = Be64(moovData, start + 24);
                    if (timescale > 0) result.DurationSec = (double)duration / timescale;
                }
                else
                {
                    long timescale = Be32(moovData, start + 12);
                    long duration = Be32(moovData, start + 16);
                    if (timescale > 0) result.DurationSec = (double)duration / timescale;
                }
            }

            List<Box> traks = Find(moovData, 0, moovData.Length, new string[] { "trak" });
            List<Box> videoTrak = null;
            for (int i = 0; i < traks.Count; i++)
            {
                List<Box> hdlr = Find(moovData, (int)traks[i].Start, (int)traks[i].End, new string[] { "mdia", "hdlr" });
                if (hdlr.Count == 0) continue;
                string kind = Encoding.ASCII.GetString(moovData, (int)hdlr[0].Start + 8, 4);
                List<Box> stsd = Find(moovData, (int)traks[i].Start, (int)traks[i].End, new string[] { "mdia", "minf", "stbl", "stsd" });
                if (stsd.Count == 0) continue;
                int s = (int)stsd[0].Start;
                string format = Encoding.ASCII.GetString(moovData, s + 12, 4);
                if (kind == "vide" && result.Codec.Length == 0)
                {
                    result.Codec = format;
                    result.Width = Be16(moovData, s + 40);
                    result.Height = Be16(moovData, s + 42);
                    videoTrak = traks;
                }
                else if (kind == "soun" && result.AudioCodec.Length == 0)
                {
                    result.AudioCodec = format;
                }
            }

            // First video sample: a NAL length prefix that exactly fills the
            // declared sample size proves the mdat is not encrypted.
            for (int i = 0; i < traks.Count; i++)
            {
                List<Box> hdlr = Find(moovData, (int)traks[i].Start, (int)traks[i].End, new string[] { "mdia", "hdlr" });
                if (hdlr.Count == 0) continue;
                string kind = Encoding.ASCII.GetString(moovData, (int)hdlr[0].Start + 8, 4);
                if (kind != "vide") continue;
                List<Box> stsz = Find(moovData, (int)traks[i].Start, (int)traks[i].End, new string[] { "mdia", "minf", "stbl", "stsz" });
                List<Box> stco = Find(moovData, (int)traks[i].Start, (int)traks[i].End, new string[] { "mdia", "minf", "stbl", "stco" });
                if (stsz.Count == 0 || stco.Count == 0) break;
                int zs = (int)stsz[0].Start;
                long count = Be32(moovData, zs + 8);
                long firstSize = Be32(moovData, zs + 12);
                long firstOffset = Be32(moovData, (int)stco[0].Start + 8);
                if (count > 0 && firstSize >= 5 && firstOffset + firstSize <= size)
                {
                    int probeLength = (int)Math.Min(firstSize, 1024 * 1024);
                    byte[] sample = read(firstOffset, probeLength);
                    long sampled = 0;
                    int nals = 0;
                    bool valid = true;
                    while (sampled + 5 <= sample.Length)
                    {
                        long nalLength = Be32(sample, (int)sampled);
                        if (nalLength < 1 || sampled + 4 + nalLength > firstSize) { valid = false; break; }
                        int type = sample[sampled + 4] & 0x1f;
                        if (type <= 0 || type >= 24) { valid = false; break; }
                        sampled += 4 + nalLength;
                        nals++;
                        if (nals > 64) break;
                    }
                    bool exact = firstSize <= probeLength;
                    result.Plaintext = valid && nals > 0 && (!exact || sampled == firstSize);
                }
                break;
            }

            result.Detail = "MP4 " + (result.Codec.Length == 0 ? "?" : result.Codec) + "/" +
                (result.AudioCodec.Length == 0 ? "?" : result.AudioCodec) + " " +
                result.Width.ToString() + "x" + result.Height.ToString();
            return result;
        }
    }
}
