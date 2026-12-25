using System;
using System.Runtime.InteropServices;

namespace HiddenMedia
{
    /// <summary>
    /// Reads the process integrity level. A low-integrity token (0x1000) cannot
    /// write to Desktop, Documents and other medium-integrity locations, which
    /// is the usual reason an export fails with "access denied" the moment it
    /// starts.
    /// </summary>
    public static class Integrity
    {
        const int TokenIntegrityLevel = 25;
        const uint TokenQuery = 0x0008;

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr tokenHandle, int informationClass,
            IntPtr information, int informationLength, out int returnLength);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll")]
        static extern byte GetSidSubAuthorityCount(IntPtr sid);

        [DllImport("advapi32.dll")]
        static extern IntPtr GetSidSubAuthority(IntPtr sid, int index);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        /// <summary>Integrity RID: 0x1000 low, 0x2000 medium, 0x3000 high, 0x4000 system.</summary>
        public static int Level()
        {
            IntPtr token = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out token)) return 0x2000;
                int size;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
                if (size <= 0) return 0x2000;
                buffer = Marshal.AllocHGlobal(size);
                int written;
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out written)) return 0x2000;
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                if (sid == IntPtr.Zero) return 0x2000;
                return ReadRid(sid);
            }
            catch
            {
                return 0x2000;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        static int ReadRid(IntPtr sid)
        {
            byte revision = Marshal.ReadByte(sid, 0);
            byte count = Marshal.ReadByte(sid, 1);
            if (revision != 1 || count == 0) return 0x2000;
            IntPtr last = new IntPtr(sid.ToInt64() + 8 + (count - 1) * 4);
            return Marshal.ReadInt32(last);
        }

        public static string DebugInfo()
        {
            IntPtr token = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out token)) return "OpenProcessToken failed";
                int size;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
                if (size <= 0) return "size=" + size;
                buffer = Marshal.AllocHGlobal(size);
                int written;
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out written)) return "GetTokenInformation failed";
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                if (sid == IntPtr.Zero) return "sid=null";
                byte revision = Marshal.ReadByte(sid, 0);
                byte count = Marshal.ReadByte(sid, 1);
                return "size=" + size + " written=" + written + " sid=0x" + sid.ToInt64().ToString("X") +
                    " rev=" + revision + " count=" + count + " rid=0x" + ReadRid(sid).ToString("X");
            }
            catch (Exception error)
            {
                return "error " + error.Message;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        public static bool IsRestricted()
        {
            return Level() < 0x2000;
        }

        public static string LevelText()
        {
            int level = Level();
            if (level < 0x1000) return "不受信任";
            if (level < 0x2000) return "低完整性（受限）";
            if (level < 0x3000) return "标准";
            if (level < 0x4000) return "管理员";
            return "系统";
        }
    }
}
