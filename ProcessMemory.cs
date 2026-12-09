using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// Read-only wrapper around Win32 process memory APIs for inspecting a target 64-bit process.
/// </summary>
public sealed class ProcessMemory : IDisposable
{
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;
    private const uint STILL_ACTIVE = 259;
    private const uint IMAGE_SCN_MEM_EXECUTE = 0x20000000;
    private const uint IMAGE_SCN_MEM_WRITE = 0x80000000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr h, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W entry);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
    }

    public struct CodeRegion
    {
        public ulong Start;
        public uint Size;
    }

    private IntPtr handle = IntPtr.Zero;

    public int Pid { get; private set; }
    public bool IsOpen { get { return handle != IntPtr.Zero && handle != new IntPtr(-1); } }

    public bool Open(int pid)
    {
        if (IsOpen) Dispose();
        handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, pid);
        Pid = IsOpen ? pid : 0;
        return IsOpen;
    }

    public bool IsAlive()
    {
        if (!IsOpen) return false;
        uint code;
        return GetExitCodeProcess(handle, out code) && code == STILL_ACTIVE;
    }

    public ulong GetModuleBase(string moduleName)
    {
        ulong baseAddr;
        uint size;
        return GetModuleInfo(moduleName, out baseAddr, out size) ? baseAddr : 0;
    }

    public bool GetModuleInfo(string moduleName, out ulong baseAddr, out uint size)
    {
        baseAddr = 0;
        size = 0;
        if (!IsOpen || string.IsNullOrEmpty(moduleName)) return false;

        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, Pid);
        if (snap == new IntPtr(-1)) return false;
        try
        {
            MODULEENTRY32W me = new MODULEENTRY32W();
            me.dwSize = (uint)Marshal.SizeOf(typeof(MODULEENTRY32W));
            if (Module32FirstW(snap, ref me))
            {
                do
                {
                    if (string.Equals(me.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                    {
                        baseAddr = (ulong)me.modBaseAddr.ToInt64();
                        size = me.modBaseSize;
                        return baseAddr != 0;
                    }
                }
                while (Module32NextW(snap, ref me));
            }
            return false;
        }
        finally { CloseHandle(snap); }
    }

    public static bool IsValidUserAddress(ulong address)
    {
        return address >= 0x10000 && address <= 0x7FFFFFFFFFFF;
    }

    public bool ReadBytes(ulong address, byte[] buffer, int count)
    {
        if (!IsOpen || !IsValidUserAddress(address) || buffer == null || count <= 0 || count > buffer.Length)
            return false;

        IntPtr read;
        return ReadProcessMemory(handle, (IntPtr)(long)address, buffer, (IntPtr)count, out read)
               && read.ToInt64() == count;
    }

    public T Read<T>(ulong address) where T : struct
    {
        int size = Marshal.SizeOf(typeof(T));
        byte[] buf = new byte[size];
        if (!ReadBytes(address, buf, size)) return default(T);
        GCHandle h = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try { return (T)Marshal.PtrToStructure(h.AddrOfPinnedObject(), typeof(T)); }
        finally { h.Free(); }
    }

    public ulong ReadPtr(ulong address)
    {
        byte[] buf = new byte[8];
        return ReadBytes(address, buf, 8) ? BitConverter.ToUInt64(buf, 0) : 0;
    }

    public int ReadInt(ulong address)
    {
        byte[] buf = new byte[4];
        return ReadBytes(address, buf, 4) ? BitConverter.ToInt32(buf, 0) : 0;
    }

    public byte ReadByte(ulong address)
    {
        byte[] buf = new byte[1];
        return ReadBytes(address, buf, 1) ? buf[0] : (byte)0;
    }

    public float ReadFloat(ulong address)
    {
        byte[] buf = new byte[4];
        return ReadBytes(address, buf, 4) ? BitConverter.ToSingle(buf, 0) : 0f;
    }

    public float[] ReadMatrix(ulong address)
    {
        byte[] buf = new byte[64];
        if (!ReadBytes(address, buf, 64)) return null;
        float[] m = new float[16];
        Buffer.BlockCopy(buf, 0, m, 0, 64);
        return m;
    }

    public bool ReadVec3(ulong address, byte[] buf12, out float x, out float y, out float z)
    {
        x = 0f; y = 0f; z = 0f;
        if (buf12 == null || buf12.Length < 12 || !ReadBytes(address, buf12, 12)) return false;
        x = BitConverter.ToSingle(buf12, 0);
        y = BitConverter.ToSingle(buf12, 4);
        z = BitConverter.ToSingle(buf12, 8);
        return true;
    }

    public bool ReadIntFast(ulong address, byte[] buf4, out int value)
    {
        value = 0;
        if (buf4 == null || buf4.Length < 4 || !ReadBytes(address, buf4, 4)) return false;
        value = BitConverter.ToInt32(buf4, 0);
        return true;
    }

    public bool ReadMatrixFast(ulong address, byte[] buf64, float[] dst16)
    {
        if (buf64 == null || buf64.Length < 64 || dst16 == null || dst16.Length < 16) return false;
        if (!ReadBytes(address, buf64, 64)) return false;
        Buffer.BlockCopy(buf64, 0, dst16, 0, 64);
        return true;
    }

    public string ReadName(ulong address, int max)
    {
        if (!IsOpen || !IsValidUserAddress(address) || max <= 0) return string.Empty;

        byte[] buf = new byte[max];
        IntPtr readPtr;
        bool ok = ReadProcessMemory(handle, (IntPtr)(long)address, buf, (IntPtr)max, out readPtr);
        int avail = (int)readPtr.ToInt64();
        if (!ok && avail <= 0)
        {
            int fallback = Math.Min(max, 16);
            if (!ReadProcessMemory(handle, (IntPtr)(long)address, buf, (IntPtr)fallback, out readPtr))
                return string.Empty;
            avail = (int)readPtr.ToInt64();
        }
        if (avail <= 0) return string.Empty;
        if (avail > max) avail = max;

        int len = Array.IndexOf(buf, (byte)0, 0, avail);
        if (len < 0) len = avail;
        if (len <= 0) return string.Empty;

        string text = Encoding.UTF8.GetString(buf, 0, len);
        StringBuilder sb = null;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] < ' ')
            {
                if (sb == null) sb = new StringBuilder(text, 0, i, text.Length);
            }
            else if (sb != null)
            {
                sb.Append(text[i]);
            }
        }
        return sb != null ? sb.ToString() : text;
    }

    public List<CodeRegion> GetExecutableRegions(ulong moduleBase, uint moduleSize)
    {
        List<CodeRegion> regions = GetSections(moduleBase, moduleSize, IMAGE_SCN_MEM_EXECUTE, 0);
        if (regions.Count == 0 && moduleSize > 0)
        {
            regions.Add(new CodeRegion { Start = moduleBase, Size = Math.Min(moduleSize, 64u * 1024u * 1024u) });
        }
        return regions;
    }

    public List<CodeRegion> GetWritableDataRegions(ulong moduleBase, uint moduleSize)
    {
        return GetSections(moduleBase, moduleSize, IMAGE_SCN_MEM_WRITE, IMAGE_SCN_MEM_EXECUTE);
    }

    public List<CodeRegion> GetReadableDataRegions(ulong moduleBase, uint moduleSize)
    {
        return GetSections(moduleBase, moduleSize, 0, IMAGE_SCN_MEM_EXECUTE);
    }

    private List<CodeRegion> GetSections(ulong moduleBase, uint moduleSize, uint requiredFlags, uint forbiddenFlags)
    {
        List<CodeRegion> regions = new List<CodeRegion>();
        byte[] hdr = new byte[0x1000];
        if (ReadBytes(moduleBase, hdr, hdr.Length) && hdr[0] == 'M' && hdr[1] == 'Z')
        {
            int lfanew = BitConverter.ToInt32(hdr, 0x3C);
            if (lfanew > 0 && lfanew + 0x18 < hdr.Length && BitConverter.ToUInt32(hdr, lfanew) == 0x00004550)
            {
                ushort numSections = BitConverter.ToUInt16(hdr, lfanew + 6);
                ushort optSize = BitConverter.ToUInt16(hdr, lfanew + 20);
                int secTable = lfanew + 24 + optSize;
                for (int i = 0; i < numSections && secTable + 40 <= hdr.Length; i++, secTable += 40)
                {
                    uint vSize = BitConverter.ToUInt32(hdr, secTable + 8);
                    uint vAddr = BitConverter.ToUInt32(hdr, secTable + 12);
                    uint chars = BitConverter.ToUInt32(hdr, secTable + 36);
                    if ((chars & requiredFlags) == requiredFlags && (chars & forbiddenFlags) == 0 && vSize > 0 && vAddr < moduleSize)
                    {
                        uint clamped = Math.Min(vSize, moduleSize - vAddr);
                        regions.Add(new CodeRegion { Start = moduleBase + vAddr, Size = clamped });
                    }
                }
            }
        }
        return regions;
    }

    public List<ulong> FindPointerRvas(ulong moduleBase, List<CodeRegion> regions, HashSet<ulong> targets, int maxHits)
    {
        List<ulong> rvas = new List<ulong>();
        if (!IsOpen || regions == null || targets == null || targets.Count == 0) return rvas;

        const int chunkSize = 0x100000;
        byte[] buf = new byte[chunkSize];

        for (int r = 0; r < regions.Count; r++)
        {
            ulong regStart = regions[r].Start;
            ulong regEnd = regStart + regions[r].Size;
            ulong cursor = regStart;

            while (cursor < regEnd)
            {
                int toRead = (int)Math.Min((ulong)chunkSize, regEnd - cursor);
                if (toRead < 8) break;

                if (ReadBytes(cursor, buf, toRead))
                {
                    for (int off = 0; off + 8 <= toRead; off += 8)
                    {
                        ulong val = BitConverter.ToUInt64(buf, off);
                        if (targets.Contains(val))
                        {
                            rvas.Add((cursor + (ulong)off) - moduleBase);
                            if (rvas.Count >= maxHits) return rvas;
                        }
                    }
                }
                else
                {
                    for (ulong p = cursor; p < cursor + (ulong)toRead; p += 0x1000)
                    {
                        int pageRead = (int)Math.Min(0x1000UL, regEnd - p);
                        if (pageRead >= 8 && ReadBytes(p, buf, pageRead))
                        {
                            for (int off = 0; off + 8 <= pageRead; off += 8)
                            {
                                ulong val = BitConverter.ToUInt64(buf, off);
                                if (targets.Contains(val))
                                {
                                    rvas.Add((p + (ulong)off) - moduleBase);
                                    if (rvas.Count >= maxHits) return rvas;
                                }
                            }
                        }
                    }
                }
                cursor += (ulong)chunkSize;
            }
        }
        return rvas;
    }

    public List<ulong> FindPattern(List<CodeRegion> regions, string idaPattern, int maxResults)
    {
        List<ulong> hits = new List<ulong>();
        if (!IsOpen || regions == null || regions.Count == 0 || string.IsNullOrEmpty(idaPattern))
            return hits;

        byte[] pat;
        bool[] mask;
        if (!ParsePattern(idaPattern, out pat, out mask) || pat.Length == 0)
            return hits;

        const int chunkSize = 0x100000;
        byte[] buf = new byte[chunkSize + pat.Length];
        int overlap = pat.Length - 1;

        for (int r = 0; r < regions.Count; r++)
        {
            ulong regStart = regions[r].Start;
            ulong regEnd = regStart + regions[r].Size;
            ulong cursor = regStart;

            while (cursor < regEnd)
            {
                int toRead = (int)Math.Min((ulong)(chunkSize + overlap), regEnd - cursor);
                if (toRead < pat.Length) break;

                if (ReadBytes(cursor, buf, toRead))
                {
                    ScanBuffer(buf, toRead, cursor, pat, mask, hits, maxResults);
                    if (hits.Count >= maxResults) return hits;
                }
                else
                {
                    // Fallback page-by-page inside unreadable regions.
                    for (ulong p = cursor; p < cursor + (ulong)toRead; p += 0x1000)
                    {
                        int pageRead = (int)Math.Min((ulong)(0x1000 + overlap), regEnd - p);
                        if (pageRead >= pat.Length && ReadBytes(p, buf, pageRead))
                        {
                            ScanBuffer(buf, pageRead, p, pat, mask, hits, maxResults);
                            if (hits.Count >= maxResults) return hits;
                        }
                    }
                }

                cursor += (ulong)chunkSize;
            }
        }
        return hits;
    }

    public ulong ResolveRipRva(ulong moduleBase, uint moduleSize, ulong instrAddr, int dispOffset, int instrLen)
    {
        if (!IsValidUserAddress(instrAddr)) return 0;
        int disp = ReadInt(instrAddr + (ulong)dispOffset);
        long target = (long)instrAddr + instrLen + disp;
        if (target <= (long)moduleBase || target >= (long)(moduleBase + moduleSize)) return 0;
        return (ulong)(target - (long)moduleBase);
    }

    private static void ScanBuffer(byte[] buf, int len, ulong baseAddr, byte[] pat, bool[] mask, List<ulong> hits, int maxResults)
    {
        int limit = len - pat.Length;
        byte first = pat[0];
        bool firstMask = mask[0];

        for (int i = 0; i <= limit; i++)
        {
            if (firstMask && buf[i] != first) continue;

            bool match = true;
            for (int j = 1; j < pat.Length; j++)
            {
                if (mask[j] && buf[i + j] != pat[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                hits.Add(baseAddr + (ulong)i);
                if (hits.Count >= maxResults) return;
            }
        }
    }

    private static bool ParsePattern(string idaPattern, out byte[] pat, out bool[] mask)
    {
        string[] tokens = idaPattern.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        pat = new byte[tokens.Length];
        mask = new bool[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i];
            if (t == "?" || t == "??")
            {
                pat[i] = 0;
                mask[i] = false;
            }
            else
            {
                byte b;
                if (!byte.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
                    return false;
                pat[i] = b;
                mask[i] = true;
            }
        }
        return true;
    }

    public void Dispose()
    {
        if (IsOpen) CloseHandle(handle);
        handle = IntPtr.Zero;
        Pid = 0;
    }
}
