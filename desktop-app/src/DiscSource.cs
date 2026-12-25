using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HiddenMedia
{
    /// <summary>
    /// A readable disc surface: a raw optical drive or an ISO image file.
    /// All reads are widened to whole 2048-byte sectors because Windows rejects
    /// unaligned offsets and lengths on raw devices.
    /// </summary>
    public sealed class DiscSource : IDisposable
    {
        public const int SectorSize = 2048;
        static readonly string[] ImageExtensions = { ".iso", ".img", ".bin", ".nrg", ".mdf", ".udf" };

        readonly FileStream _stream;
        long _size;

        public string Display { get; private set; }
        public string Kind { get; private set; }
        public long Size { get { return _size; } }

        DiscSource(FileStream stream, string display, string kind, long size)
        {
            _stream = stream;
            Display = display;
            Kind = kind;
            _size = size;
        }

        public void SetSize(long value)
        {
            if (value > 0) _size = value;
        }

        public static DiscSource Open(string target)
        {
            string raw = (target ?? "").Trim();
            if (raw.Length == 0) throw new ArgumentException("请填写目标盘符或镜像路径。");

            if (IsWindows())
            {
                if (raw.Length == 1 && char.IsLetter(raw[0]))
                    return OpenDevice(raw.Substring(0, 1));
                if (raw.Length == 2 && raw[1] == ':' && char.IsLetter(raw[0]))
                    return OpenDevice(raw.Substring(0, 1));
                if (raw.Length == 3 && raw[1] == ':' && (raw[2] == '\\' || raw[2] == '/') && char.IsLetter(raw[0]))
                    return OpenDevice(raw.Substring(0, 1));
            }

            string resolved = raw;
            try { resolved = Path.GetFullPath(raw); }
            catch { resolved = raw; }

            if (File.Exists(resolved))
                return OpenImage(resolved);

            if (Directory.Exists(resolved))
            {
                if (IsWindows() && resolved.Length >= 2 && resolved[1] == ':')
                    return OpenDevice(resolved.Substring(0, 1));
                throw new IOException("\"" + raw + "\" 是文件夹；请改传盘符（如 E:）或 .iso 镜像路径。");
            }

            if (HasImageExtension(raw))
                throw new FileNotFoundException("找不到镜像文件 \"" + raw + "\"。");

            if (IsWindows() && raw.Length >= 2 && raw[1] == ':' && char.IsLetter(raw[0]))
                return OpenDevice(raw.Substring(0, 1));

            throw new IOException("无法打开 \"" + raw + "\"：既不是可读的镜像文件，也不是光驱盘符。");
        }

        static bool IsWindows()
        {
            return Environment.OSVersion.Platform == PlatformID.Win32NT;
        }

        static bool HasImageExtension(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            ext = ext.ToLowerInvariant();
            for (int i = 0; i < ImageExtensions.Length; i++)
                if (ImageExtensions[i] == ext) return true;
            return false;
        }

        static DiscSource OpenDevice(string letter)
        {
            string drive = letter.ToUpperInvariant() + ":";
            string path = "\\\\.\\" + drive;
            // FileStream rejects "\\.\X:" paths outright, so open the volume
            // with CreateFile and wrap the handle instead.
            SafeFileHandle handle = CreateFile(path, GenericRead, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int code = Marshal.GetLastWin32Error();
                string message = new Win32Exception(code).Message;
                throw new IOException("无法打开光驱 " + drive + "：" + message +
                    "。若目标是原始光驱，请以管理员身份运行本程序后重试。");
            }
            FileStream stream = new FileStream(handle, FileAccess.Read, 2048, false);
            return new DiscSource(stream, drive + "\\", "device", 0);
        }

        const uint GenericRead = 0x80000000;
        const uint FileShareRead = 0x00000001;
        const uint FileShareWrite = 0x00000002;
        const uint OpenExisting = 3;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        static DiscSource OpenImage(string path)
        {
            long size = new FileInfo(path).Length;
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.None);
            return new DiscSource(stream, path, "image", size);
        }

        public byte[] ReadAt(long offset, int length)
        {
            if (length <= 0) return new byte[0];
            if (offset < 0) throw new ArgumentOutOfRangeException("offset");
            long start = offset - (offset % SectorSize);
            int skip = (int)(offset - start);
            int need = skip + length;
            int sectors = (need + SectorSize - 1) / SectorSize;
            byte[] buffer = new byte[sectors * SectorSize];
            _stream.Seek(start, SeekOrigin.Begin);
            int filled = 0;
            while (filled < buffer.Length)
            {
                int read = _stream.Read(buffer, filled, buffer.Length - filled);
                if (read <= 0) break;
                filled += read;
            }
            if (filled < need)
                throw new IOException("读取字节 " + offset.ToString(CultureInfo.InvariantCulture) + " 时数据不足；光盘可能已被弹出。");
            byte[] result = new byte[length];
            Array.Copy(buffer, skip, result, 0, length);
            return result;
        }

        public byte[] ReadAt(long offset, long length)
        {
            if (length > int.MaxValue) throw new IOException("单次读取过大。");
            return ReadAt(offset, (int)length);
        }

        public void Dispose()
        {
            try { _stream.Dispose(); } catch { }
        }
    }
}
