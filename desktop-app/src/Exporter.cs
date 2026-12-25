using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace HiddenMedia
{
    public static class Exporter
    {
        const int CopyChunk = 1024 * 1024;

        public delegate void ProgressHandler(int fileIndex, int fileCount, long done, long total, string fileName);

        public static void Export(DiscSource source, int blockSize, IList<MediaItem> items, string outputDir,
            bool overwrite, bool probe, CancellationToken token, ProgressHandler progress)
        {
            string dirError = WriteProbe.Check(outputDir);
            if (dirError != null)
                throw new UnauthorizedAccessException("无法写入导出目录 " + outputDir + "：" + dirError);
            Directory.CreateDirectory(outputDir);
            Dictionary<string, string> used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < items.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                MediaItem item = items[index];
                try
                {
                    string fileName = PickName(outputDir, item.Name, used, overwrite);
                    string dest = Path.Combine(outputDir, fileName);
                    ExportOne(source, blockSize, item, dest, token, index, items.Count, progress);
                    item.Bytes = item.Size;
                    item.Dest = dest;
                    if (probe) ProbeLocal(item, dest);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    item.Error = error.Message;
                }
            }
        }

        static void ExportOne(DiscSource source, int blockSize, MediaItem item, string dest,
            CancellationToken token, int index, int count, ProgressHandler progress)
        {
            string part = dest + ".part";
            MD5 md5 = MD5.Create();
            long written = 0;
            long total = item.Size;
            try
            {
                using (FileStream output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
                {
                    while (written < total)
                    {
                        token.ThrowIfCancellationRequested();
                        int length = (int)Math.Min(CopyChunk, total - written);
                        byte[] chunk = source.ReadAt(item.Extent * blockSize + written, length);
                        output.Write(chunk, 0, chunk.Length);
                        md5.TransformBlock(chunk, 0, chunk.Length, null, 0);
                        written += chunk.Length;
                        if (progress != null) progress(index, count, written, total, item.Name);
                    }
                }
                md5.TransformFinalBlock(new byte[0], 0, 0);
                string final = BitConverter.ToString(md5.Hash).Replace("-", "").ToLowerInvariant();
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
                item.Md5 = final;
            }
            catch
            {
                try { File.Delete(part); } catch { }
                throw;
            }
            finally
            {
                md5.Dispose();
            }
        }

        static string PickName(string dir, string name, Dictionary<string, string> used, bool overwrite)
        {
            string safe = Scanner.SanitizeSegment(name);
            string baseName = safe;
            string ext = "";
            int dot = safe.LastIndexOf('.');
            if (dot > 0 && dot < safe.Length - 1)
            {
                baseName = safe.Substring(0, dot);
                ext = safe.Substring(dot);
            }
            string candidate = baseName + ext;
            string key = candidate.ToLowerInvariant();
            if (overwrite && !used.ContainsKey(key)) { used[key] = candidate; return candidate; }
            int counter = 2;
            while (used.ContainsKey(key) || File.Exists(Path.Combine(dir, candidate)))
            {
                candidate = baseName + " (" + counter.ToString(CultureInfo.InvariantCulture) + ")" + ext;
                key = candidate.ToLowerInvariant();
                counter++;
            }
            used[key] = candidate;
            return candidate;
        }

        static void ProbeLocal(MediaItem item, string path)
        {
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024))
                {
                    long size = stream.Length;
                    MediaProbe.ReadFunc reader = delegate (long offset, int length)
                    {
                        byte[] buffer = new byte[length];
                        stream.Seek(offset, SeekOrigin.Begin);
                        int filled = 0;
                        while (filled < length)
                        {
                            int read = stream.Read(buffer, filled, length - filled);
                            if (read <= 0) break;
                            filled += read;
                        }
                        if (filled == length) return buffer;
                        byte[] shortBuffer = new byte[filled];
                        Array.Copy(buffer, shortBuffer, filled);
                        return shortBuffer;
                    };
                    item.Probe = MediaProbe.Probe(reader, size);
                }
            }
            catch
            {
                // Probing is advisory; an export that copied every byte still succeeds.
            }
        }

        public static string DefaultOutputDir()
        {
            string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (string.IsNullOrEmpty(videos))
                videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
            return Path.Combine(videos, "隐藏视频导出");
        }
    }
}
