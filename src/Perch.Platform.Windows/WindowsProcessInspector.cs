using System.Runtime.InteropServices;
using System.Text;
using Perch.Platform;

namespace Perch.Platform.Windows;

/// <summary>
/// Windows <see cref="IProcessInspector"/> (docs/system-monitor-plan.md SM5), unelevated:
/// <list type="bullet">
/// <item>threads from <c>NtQuerySystemInformation(SystemProcessInformation)</c>: the <c>SYSTEM_THREAD_INFORMATION</c>
/// entries after the process's own (no handle, any process); each thread's start address from
/// <c>NtQueryInformationThread(ThreadQuerySetWin32StartAddress)</c>, read once per thread;</item>
/// <item>modules (<c>EnumProcessModulesEx</c>), the memory map (<c>VirtualQueryEx</c>, mapped files named through
/// <c>GetMappedFileName</c>) and the working set (<c>QueryWorkingSet</c>) through one
/// <c>PROCESS_QUERY_INFORMATION | PROCESS_VM_READ</c> handle, which Windows grants for the user's own processes. No
/// process memory is read.</item>
/// </list>
/// </summary>
public sealed class WindowsProcessInspector : IProcessInspector
{
    private readonly Lock _gate = new();
    private IntPtr _buffer;
    private int _bufferSize;
    // (pid, tid) → start address; 0 when it couldn't be read (not retried).
    private readonly Dictionary<(int, int), ulong> _starts = new();
    private int _startsPid;

    public IReadOnlyList<ThreadSample>? ReadThreads(int pid)
    {
        if (IntPtr.Size != 8) return null;   // the offsets below are the 64-bit layouts
        lock (_gate)
        {
            try
            {
                if (_startsPid != pid) { _starts.Clear(); _startsPid = pid; }
                if (!Query(out int returned)) return null;
                long offset = 0;
                while (offset >= 0 && offset < returned)
                {
                    IntPtr e = _buffer + (int)offset;
                    int next = Marshal.ReadInt32(e, 0);
                    if ((int)Marshal.ReadInt64(e, 80) == pid)
                    {
                        int count = Marshal.ReadInt32(e, 4);
                        var threads = new List<ThreadSample>(count);
                        for (int i = 0; i < count; i++)
                        {
                            IntPtr t = e + ProcessInfoSize + i * ThreadInfoSize;
                            long kernel = Marshal.ReadInt64(t, 0), user = Marshal.ReadInt64(t, 8);
                            int tid = (int)Marshal.ReadInt64(t, 48);
                            int priority = Marshal.ReadInt32(t, 56);
                            int state = Marshal.ReadInt32(t, 68), wait = Marshal.ReadInt32(t, 72);
                            threads.Add(new ThreadSample(tid, TimeSpan.FromTicks(kernel + user), priority, state, wait, StartOf(pid, tid)));
                        }
                        return threads;
                    }
                    if (next <= 0) break;
                    offset += next;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }
    }

    private ulong StartOf(int pid, int tid)
    {
        if (_starts.TryGetValue((pid, tid), out var known)) return known;
        ulong address = 0;
        foreach (uint access in new[] { THREAD_QUERY_LIMITED_INFORMATION, THREAD_QUERY_INFORMATION })
        {
            IntPtr h = OpenThread(access, false, (uint)tid);
            if (h == IntPtr.Zero) continue;
            try
            {
                if (NtQueryInformationThread(h, ThreadQuerySetWin32StartAddress, out IntPtr start, IntPtr.Size, out _) == 0)
                {
                    address = (ulong)start.ToInt64();
                    break;
                }
            }
            finally
            {
                CloseHandle(h);
            }
        }
        _starts[(pid, tid)] = address;
        return address;
    }

    public (ProcessDeepRead? Read, string? Error) ReadDeep(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, (uint)pid);
        if (h == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return (null, err == ERROR_ACCESS_DENIED
                ? "Windows won't let Perch open this process without admin: it runs as SYSTEM or another user, or is protected. The threads above come from the system snapshot, which needs no handle."
                : err == ERROR_INVALID_PARAMETER ? "The process has exited." : $"Couldn't open the process (error {err}).");
        }
        try
        {
            var modules = Modules(h);
            var regions = Regions(h, modules);
            var ws = WorkingSet(h);
            return (new ProcessDeepRead(modules, regions, ws, Environment.SystemPageSize), null);
        }
        catch (Exception ex)
        {
            return (null, "Couldn't read the process: " + ex.Message);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    private static List<ModuleInfo> Modules(IntPtr h)
    {
        var result = new List<ModuleInfo>();
        var handles = new IntPtr[1024];
        if (!EnumProcessModulesEx(h, handles, handles.Length * IntPtr.Size, out int needed, LIST_MODULES_ALL)) return result;
        if (needed > handles.Length * IntPtr.Size)
        {
            handles = new IntPtr[needed / IntPtr.Size + 64];
            if (!EnumProcessModulesEx(h, handles, handles.Length * IntPtr.Size, out needed, LIST_MODULES_ALL)) return result;
        }
        var path = new StringBuilder(1024);
        for (int i = 0; i < needed / IntPtr.Size; i++)
        {
            path.Clear();
            if (GetModuleFileNameExW(h, handles[i], path, path.Capacity) == 0) continue;
            if (!GetModuleInformation(h, handles[i], out var info, Marshal.SizeOf<MODULEINFO>())) continue;
            string full = path.ToString();
            result.Add(new ModuleInfo(Path.GetFileName(full), full, (ulong)info.lpBaseOfDll.ToInt64(), info.SizeOfImage));
        }
        return result;
    }

    private static List<MemoryRegion> Regions(IntPtr h, List<ModuleInfo> modules)
    {
        var result = new List<MemoryRegion>();
        var names = new Dictionary<long, string?>();   // allocation base → mapped file name
        var devices = DeviceMap();
        long address = 0;
        int guard = 0;
        while (guard++ < 1_000_000 && VirtualQueryEx(h, (IntPtr)address, out var mbi, Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) != 0)
        {
            long size = mbi.RegionSize.ToInt64();
            if (size <= 0) break;
            if (mbi.State != MEM_FREE)
            {
                var kind = mbi.Type switch { MEM_IMAGE => RegionKind.Image, MEM_MAPPED => RegionKind.Mapped, _ => RegionKind.Private };
                string? name = null;
                if (kind != RegionKind.Private)
                {
                    long allocation = mbi.AllocationBase.ToInt64();
                    if (!names.TryGetValue(allocation, out name))
                    {
                        name = kind == RegionKind.Image
                            ? modules.FirstOrDefault(m => (long)m.Base == allocation).Name
                            : null;
                        name ??= MappedName(h, mbi.AllocationBase, devices);
                        names[allocation] = name;
                    }
                }
                result.Add(new MemoryRegion((ulong)mbi.BaseAddress.ToInt64(), size, mbi.State == MEM_COMMIT, kind, name));
            }
            long nextAddress = mbi.BaseAddress.ToInt64() + size;
            if (nextAddress <= address) break;
            address = nextAddress;
        }
        return result;
    }

    // The file behind a mapped view, with its \Device\HarddiskVolumeN prefix turned back into a drive letter.
    private static string? MappedName(IntPtr h, IntPtr address, Dictionary<string, string> devices)
    {
        var sb = new StringBuilder(1024);
        if (GetMappedFileNameW(h, address, sb, sb.Capacity) == 0) return null;
        string path = sb.ToString();
        foreach (var (device, drive) in devices)
            if (path.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase))
                return drive + path[device.Length..];
        return path;
    }

    private static Dictionary<string, string> DeviceMap()
    {
        var map = new Dictionary<string, string>();
        foreach (var drive in Environment.GetLogicalDrives())
        {
            string letter = drive.TrimEnd('\\');
            var sb = new StringBuilder(512);
            if (QueryDosDeviceW(letter, sb, sb.Capacity) != 0) map[sb.ToString()] = letter;
        }
        return map;
    }

    private static ulong[] WorkingSet(IntPtr h)
    {
        int capacity = 64 * 1024;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int bytes = (capacity + 1) * IntPtr.Size;
            IntPtr buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                if (QueryWorkingSet(h, buffer, bytes))
                {
                    long count = Marshal.ReadInt64(buffer);
                    var entries = new ulong[Math.Min(count, capacity)];
                    for (int i = 0; i < entries.Length; i++)
                        entries[i] = (ulong)Marshal.ReadInt64(buffer, (i + 1) * IntPtr.Size);
                    return entries;
                }
                if (Marshal.GetLastWin32Error() != ERROR_BAD_LENGTH) return [];
                capacity = (int)Math.Min(int.MaxValue / 16, Marshal.ReadInt64(buffer) + 16 * 1024);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return [];
    }

    private bool Query(out int returned)
    {
        returned = 0;
        int size = Math.Max(_bufferSize, 512 * 1024);
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (_buffer == IntPtr.Zero || size > _bufferSize)
            {
                if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                _buffer = Marshal.AllocHGlobal(size);
                _bufferSize = size;
            }
            int status = NtQuerySystemInformation(SystemProcessInformation, _buffer, _bufferSize, out int needed);
            if (status == 0) { returned = needed; return true; }
            if (status != STATUS_INFO_LENGTH_MISMATCH) return false;
            size = Math.Max(needed + 64 * 1024, _bufferSize * 2);
        }
        return false;
    }

    // ── Interop ──────────────────────────────────────────────────────────────────

    private const int SystemProcessInformation = 5;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    private const int ProcessInfoSize = 256, ThreadInfoSize = 80;   // 64-bit SYSTEM_PROCESS/THREAD_INFORMATION
    private const int ThreadQuerySetWin32StartAddress = 9;
    private const uint THREAD_QUERY_INFORMATION = 0x0040, THREAD_QUERY_LIMITED_INFORMATION = 0x0800;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_VM_READ = 0x0010;
    private const uint LIST_MODULES_ALL = 3;
    private const uint MEM_COMMIT = 0x1000, MEM_FREE = 0x10000, MEM_IMAGE = 0x1000000, MEM_MAPPED = 0x40000;
    private const int ERROR_ACCESS_DENIED = 5, ERROR_INVALID_PARAMETER = 87, ERROR_BAD_LENGTH = 24;

    [StructLayout(LayoutKind.Sequential)]
    private struct MODULEINFO { public IntPtr lpBaseOfDll; public int SizeOfImage; public IntPtr EntryPoint; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationThread(IntPtr thread, int infoClass, out IntPtr info, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualQueryEx(IntPtr process, IntPtr address, out MEMORY_BASIC_INFORMATION info, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int QueryDosDeviceW(string deviceName, StringBuilder target, int max);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EnumProcessModulesEx(IntPtr process, [Out] IntPtr[] modules, int cb, out int needed, uint filter);

    [DllImport("psapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetModuleFileNameExW(IntPtr process, IntPtr module, StringBuilder name, int size);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetModuleInformation(IntPtr process, IntPtr module, out MODULEINFO info, int cb);

    [DllImport("psapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetMappedFileNameW(IntPtr process, IntPtr address, StringBuilder name, int size);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool QueryWorkingSet(IntPtr process, IntPtr buffer, int size);
}
