using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Perch.Data.Sensors;
using Perch.Platform;

namespace Perch.Platform.Windows;

/// <summary>
/// Windows <see cref="ISensorReader"/>, all unelevated (see docs/system-monitor-scope.md):
/// <list type="bullet">
/// <item>ACPI thermal zones through PDH (<c>\Thermal Zone Information(*)</c>: high-precision temperature in tenths
/// of a kelvin, and the passive limit that says the firmware is throttling);</item>
/// <item>NVIDIA GPUs through <c>nvml.dll</c>, only on a detail read (the Resource monitor is open) and only if the
/// driver installed it: the library costs Perch ~21 MB resident, so a tray that never opens the monitor never loads
/// it. NVML is shut down again on the first plain read after the monitor closes, but the DLL itself stays mapped:
/// once <c>nvmlInit</c> has run it pins itself in the process (FreeLibrary doesn't unload it; checked outside Perch
/// too). The overlay chip gets GPU heat from a firmware thermal zone where there is one;</item>
/// <item>disk temperatures through <c>IOCTL_STORAGE_QUERY_PROPERTY</c> on <c>\\.\PhysicalDriveN</c> opened with no
/// access rights, which needs no admin;</item>
/// <item>every graphics adapter's memory: DXGI for the sizes (once), the <c>GPU Adapter Memory</c> counters for the
/// use, and on a detail read the <c>GPU Engine</c> and <c>GPU Process Memory</c> counters for utilisation and use per
/// process (see <see cref="GpuCounters"/>).</item>
/// </list>
/// Every source fails soft: one that errors is skipped (and, for NVML, not retried this run).
/// </summary>
public sealed class WindowsSensorReader : ISensorReader
{
    private const int MaxDrives = 16;

    private readonly Lock _gate = new();
    private IntPtr _pdhQuery;
    private IntPtr _tempCounter, _passiveCounter;
    private bool _highPrecision;
    private bool _pdhFailed;
    private readonly Nvml _nvml = new();
    private long _installedRam = -1;
    // Drive index → product name (null = no temperature support), read once per drive.
    private readonly Dictionary<int, string?> _driveNames = new();
    private bool _disposed;

    public SensorSnapshot Read(bool includeDisks, bool includeGpuDetail = false)
    {
        lock (_gate)
        {
            if (_disposed) return SensorSnapshot.Empty;
            var temps = new List<TemperatureReading>();
            var gpus = new List<GpuAdapterReading>();
            try { ReadThermalZones(temps); } catch { }
            if (includeGpuDetail) { try { _nvml.Read(temps, gpus); } catch { } }
            else _nvml.Release();
            if (includeDisks) { try { ReadDisks(temps); } catch { } }
            IReadOnlyList<GpuMemoryAdapter> adapters = [];
            IReadOnlyDictionary<int, GpuProcessUsage> processes = new Dictionary<int, GpuProcessUsage>();
            try { (adapters, processes) = ReadGpuMemory(includeGpuDetail); } catch { }
            return new SensorSnapshot(DateTime.UtcNow, temps, gpus, InstalledRam())
            {
                Adapters = adapters,
                GpuProcesses = processes,
            };
        }
    }

    // ── GPU memory (DXGI + PDH) ──────────────────────────────────────────────────

    private readonly record struct DxgiAdapter(string Luid, string Name, long Dedicated, long Shared, string Identity);
    private List<DxgiAdapter>? _dxgi;
    private IntPtr _gpuQuery, _gpuDedicated, _gpuShared;
    private IntPtr _gpuDetailQuery, _gpuEngine, _gpuProcCommitted;
    private bool _gpuFailed, _gpuDetailFailed;

    private (IReadOnlyList<GpuMemoryAdapter>, IReadOnlyDictionary<int, GpuProcessUsage>) ReadGpuMemory(bool detail)
    {
        _dxgi ??= EnumerateDxgi();
        if (_dxgi.Count == 0) return ([], new Dictionary<int, GpuProcessUsage>());

        var dedicatedUsed = new Dictionary<string, long>();
        var sharedUsed = new Dictionary<string, long>();
        var counterLuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!_gpuFailed)
        {
            if (_gpuQuery == IntPtr.Zero)
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out _gpuQuery) != 0
                    || PdhAddEnglishCounterW(_gpuQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _gpuDedicated) != 0
                    || PdhAddEnglishCounterW(_gpuQuery, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _gpuShared) != 0)
                    _gpuFailed = true;
            }
            if (!_gpuFailed && PdhCollectQueryData(_gpuQuery) == 0)
            {
                var dedicatedArray = ReadArray(_gpuDedicated);
                foreach (var name in dedicatedArray.Keys)
                    if (GpuCounters.Parse(name) is { Pid: null } i) counterLuids.Add(i.Luid);
                Sum(dedicatedArray, dedicatedUsed);
                Sum(ReadArray(_gpuShared), sharedUsed);
            }
        }

        Dictionary<string, double> adapterUtil = new();
        IReadOnlyDictionary<int, GpuProcessUsage> processes = new Dictionary<int, GpuProcessUsage>();
        if (detail && !_gpuDetailFailed)
        {
            if (_gpuDetailQuery == IntPtr.Zero)
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out _gpuDetailQuery) != 0
                    || PdhAddEnglishCounterW(_gpuDetailQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpuEngine) != 0
                    || PdhAddEnglishCounterW(_gpuDetailQuery, @"\GPU Process Memory(*)\Total Committed", IntPtr.Zero, out _gpuProcCommitted) != 0)
                    _gpuDetailFailed = true;
            }
            // Engine utilisation is a rate: the first collect only primes it, so it reads from the second detail read on.
            if (!_gpuDetailFailed && PdhCollectQueryData(_gpuDetailQuery) == 0)
            {
                var (byAdapter, byProcess) = GpuCounters.Utilization(ReadArray(_gpuEngine));
                adapterUtil = byAdapter;
                processes = GpuCounters.Processes(ReadArray(_gpuProcCommitted), byProcess);
            }
        }

        // A shadow listing of a GPU DXGI already gave (a DisplayLink dock adds one) would double its memory.
        var real = GpuCounters.RealAdapters(_dxgi.Select(a => (a.Luid, a.Identity)).ToList(), counterLuids);
        var adapters = _dxgi.Where(a => real.Contains(a.Luid)).Select(a => new GpuMemoryAdapter(a.Luid, a.Name, a.Dedicated,
            dedicatedUsed.GetValueOrDefault(a.Luid), a.Shared, sharedUsed.GetValueOrDefault(a.Luid),
            adapterUtil.TryGetValue(a.Luid, out var u) ? u : null)).ToList();
        return (adapters, processes);
    }

    // Instance values summed by adapter LUID (an adapter can expose several physical-adapter instances).
    private static void Sum(Dictionary<string, double> values, Dictionary<string, long> byLuid)
    {
        foreach (var (name, value) in values)
            if (GpuCounters.Parse(name) is { Pid: null } i && double.IsFinite(value) && value > 0)
                byLuid[i.Luid] = byLuid.GetValueOrDefault(i.Luid) + (long)value;
    }

    // Every hardware graphics adapter, from IDXGIFactory1::EnumAdapters1 + IDXGIAdapter1::GetDesc1 through the COM
    // vtables (no D3D device is created). Sizes don't change while Windows runs, so this is read once.
    private static List<DxgiAdapter> EnumerateDxgi()
    {
        var result = new List<DxgiAdapter>();
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");   // IDXGIFactory1
        if (CreateDXGIFactory1(ref iid, out var factory) != 0 || factory == IntPtr.Zero) return result;
        IntPtr desc = Marshal.AllocHGlobal(DescSize);
        try
        {
            var enumAdapters = Slot<EnumAdapters1Fn>(factory, 12);
            for (uint i = 0; i < 16; i++)
            {
                if (enumAdapters(factory, i, out var adapter) != 0 || adapter == IntPtr.Zero) break;
                try
                {
                    if (Slot<GetDesc1Fn>(adapter, 10)(adapter, desc) != 0) continue;
                    uint flags = (uint)Marshal.ReadInt32(desc, 304);
                    if ((flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue;
                    string name = (Marshal.PtrToStringUni(desc, 128) ?? "").Split('\0')[0].Trim();
                    long dedicated = Marshal.ReadIntPtr(desc, 272).ToInt64();
                    long shared = Marshal.ReadIntPtr(desc, 288).ToInt64();
                    uint low = (uint)Marshal.ReadInt32(desc, 296);
                    int high = Marshal.ReadInt32(desc, 300);
                    if (dedicated <= 0 && shared <= 0) continue;
                    // Vendor, device, subsystem, revision (offsets 256-268) and the sizes: what a shadow listing repeats.
                    string identity = $"{(uint)Marshal.ReadInt32(desc, 256):X4}:{(uint)Marshal.ReadInt32(desc, 260):X4}:"
                                      + $"{(uint)Marshal.ReadInt32(desc, 264):X8}:{(uint)Marshal.ReadInt32(desc, 268):X}:{dedicated}:{shared}";
                    result.Add(new DxgiAdapter(GpuCounters.LuidKey(high, low), name.Length > 0 ? name : "GPU", dedicated, shared, identity));
                }
                finally
                {
                    Release(adapter);
                }
            }
        }
        catch
        {
        }
        finally
        {
            Marshal.FreeHGlobal(desc);
            Release(factory);
        }
        return result;
    }

    private const int DescSize = 312;   // DXGI_ADAPTER_DESC1
    private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDesc1Fn(IntPtr self, IntPtr desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(IntPtr self);

    private static T Slot<T>(IntPtr comObject, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(comObject), slot * IntPtr.Size));

    private static void Release(IntPtr comObject)
    {
        try { if (comObject != IntPtr.Zero) Slot<ReleaseFn>(comObject, 2)(comObject); } catch { }
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    private long InstalledRam()
    {
        if (_installedRam < 0)
        {
            try { _installedRam = GetPhysicallyInstalledSystemMemory(out var kb) ? (long)kb * 1024 : 0; }
            catch { _installedRam = 0; }
        }
        return _installedRam;
    }

    // ── Thermal zones (PDH) ──────────────────────────────────────────────────────

    private void ReadThermalZones(List<TemperatureReading> into)
    {
        if (_pdhFailed) return;
        if (_pdhQuery == IntPtr.Zero)
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) != 0) { _pdhFailed = true; return; }
            // High Precision Temperature (tenths of a kelvin) is newer; fall back to whole kelvin.
            _highPrecision = PdhAddEnglishCounterW(_pdhQuery,
                @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out _tempCounter) == 0;
            if (!_highPrecision &&
                PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _tempCounter) != 0)
            {
                _pdhFailed = true;
                return;
            }
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(*)\% Passive Limit", IntPtr.Zero, out _passiveCounter) != 0)
                _passiveCounter = IntPtr.Zero;
        }
        if (PdhCollectQueryData(_pdhQuery) != 0) return;

        var temps = ReadArray(_tempCounter);
        var passive = _passiveCounter != IntPtr.Zero ? ReadArray(_passiveCounter) : null;
        foreach (var (name, raw) in temps)
        {
            double kelvin = _highPrecision ? raw / 10.0 : raw;
            double? limit = passive != null && passive.TryGetValue(name, out var p) ? p : null;
            into.Add(new TemperatureReading("tz:" + name, name, SensorSource.ThermalZone, kelvin - 273.15, limit));
        }
    }

    // One wildcard counter → instance name → value. Duplicate instance names keep the first.
    private static Dictionary<string, double> ReadArray(IntPtr counter)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        uint size = 0;
        int status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out uint count, IntPtr.Zero);
        if (status != PDH_MORE_DATA || size == 0) return result;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out count, buffer) != 0) return result;
            int itemSize = IntPtr.Size + 16;   // szName pointer + PDH_FMT_COUNTERVALUE (CStatus, pad, double)
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * itemSize;
                string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                uint cstatus = (uint)Marshal.ReadInt32(item, IntPtr.Size);
                if (string.IsNullOrEmpty(name) || cstatus > 1) continue;
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
                result.TryAdd(name, value);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return result;
    }

    // ── Disks (IOCTL_STORAGE_QUERY_PROPERTY) ─────────────────────────────────────

    private void ReadDisks(List<TemperatureReading> into)
    {
        for (int drive = 0; drive < MaxDrives; drive++)
        {
            if (_driveNames.TryGetValue(drive, out var known) && known is null) continue;   // no temperature support
            using var handle = CreateFileW($@"\\.\PhysicalDrive{drive}", 0, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                // Drives are numbered from 0 without gaps in practice; stop at the first missing one.
                if (Marshal.GetLastWin32Error() == ERROR_FILE_NOT_FOUND) break;
                continue;
            }

            var buffer = new byte[1024];
            if (!Query(handle, StorageDeviceTemperatureProperty, buffer, out int got)
                || StorageTemperature.Parse(buffer.AsSpan(0, got)) is not { } data)
            {
                _driveNames[drive] = null;
                continue;
            }
            if (!_driveNames.TryGetValue(drive, out var name))
            {
                var desc = new byte[1024];
                name = Query(handle, StorageDeviceProperty, desc, out int dgot)
                    ? StorageTemperature.ParseProductId(desc.AsSpan(0, dgot)) : null;
                name ??= $"Drive {drive}";
                _driveNames[drive] = name;
            }

            // The first sensor is the drive's composite temperature; the rest are internal and add clutter.
            var s = data.Sensors[0];
            into.Add(new TemperatureReading($"disk:{drive}", name!, SensorSource.Disk, s.Celsius,
                WarnCelsius: data.WarningCelsius, CriticalCelsius: data.CriticalCelsius));
        }
    }

    private static bool Query(SafeFileHandle handle, int propertyId, byte[] output, out int returned)
    {
        var query = new byte[12];                  // STORAGE_PROPERTY_QUERY
        BitConverter.TryWriteBytes(query.AsSpan(0), propertyId);
        BitConverter.TryWriteBytes(query.AsSpan(4), 0); // PropertyStandardQuery
        bool ok = DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length,
            output, output.Length, out returned, IntPtr.Zero);
        return ok && returned > 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_pdhQuery != IntPtr.Zero) PdhCloseQuery(_pdhQuery);
            _pdhQuery = IntPtr.Zero;
            if (_gpuQuery != IntPtr.Zero) PdhCloseQuery(_gpuQuery);
            _gpuQuery = IntPtr.Zero;
            if (_gpuDetailQuery != IntPtr.Zero) PdhCloseQuery(_gpuDetailQuery);
            _gpuDetailQuery = IntPtr.Zero;
            _nvml.Dispose();
        }
    }

    // ── NVML (NVIDIA only, optional) ─────────────────────────────────────────────

    private sealed class Nvml : IDisposable
    {
        private bool _tried, _ok;
        private IntPtr _lib;
        private InitFn? _shutdown;
        private CountFn? _count;
        private HandleFn? _handle;
        private NameFn? _name;
        private TempFn? _temp;
        private PowerFn? _power;
        private UtilFn? _util;
        private readonly Dictionary<uint, string> _names = new();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CountFn(out uint count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HandleFn(uint index, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NameFn(IntPtr device, byte[] name, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int TempFn(IntPtr device, int sensor, out uint celsius);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PowerFn(IntPtr device, out uint milliwatts);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int UtilFn(IntPtr device, out NvmlUtilization util);

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization { public uint Gpu; public uint Memory; }

        private bool Ensure()
        {
            if (_tried) return _ok;
            _tried = true;
            try
            {
                // The driver installs nvml.dll into System32; older drivers used the NVSMI folder.
                string nvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVSMI", "nvml.dll");
                string system = Path.Combine(Environment.SystemDirectory, "nvml.dll");
                if (!NativeLibrary.TryLoad(system, out _lib) && !NativeLibrary.TryLoad(nvsmi, out _lib)) return false;
                var init = Get<InitFn>("nvmlInit_v2");
                _shutdown = Get<InitFn>("nvmlShutdown");
                _count = Get<CountFn>("nvmlDeviceGetCount_v2");
                _handle = Get<HandleFn>("nvmlDeviceGetHandleByIndex_v2");
                _name = Get<NameFn>("nvmlDeviceGetName");
                _temp = Get<TempFn>("nvmlDeviceGetTemperature");
                _power = Get<PowerFn>("nvmlDeviceGetPowerUsage");
                _util = Get<UtilFn>("nvmlDeviceGetUtilizationRates");
                if (init is null || _count is null || _handle is null || init() != 0) { Unload(); return false; }
                _ok = true;
            }
            catch
            {
                Unload();
            }
            return _ok;
        }

        private T? Get<T>(string export) where T : Delegate =>
            NativeLibrary.TryGetExport(_lib, export, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

        public void Read(List<TemperatureReading> temps, List<GpuAdapterReading> gpus)
        {
            if (!Ensure()) return;
            if (_count!(out uint count) != 0) return;
            for (uint i = 0; i < count && i < 8; i++)
            {
                if (_handle!(i, out var dev) != 0) continue;
                if (!_names.TryGetValue(i, out var name))
                {
                    var buf = new byte[96];
                    name = _name != null && _name(dev, buf, (uint)buf.Length) == 0
                        ? System.Text.Encoding.UTF8.GetString(buf, 0, Math.Max(0, Array.IndexOf(buf, (byte)0))).Trim()
                        : $"GPU {i}";
                    if (name.Length == 0) name = $"GPU {i}";
                    _names[i] = name;
                }
                double? celsius = _temp != null && _temp(dev, 0, out uint t) == 0 ? t : null;
                double? watts = _power != null && _power(dev, out uint mw) == 0 ? mw / 1000.0 : null;
                double? util = _util != null && _util(dev, out var u) == 0 ? u.Gpu : null;
                string id = $"gpu:nvml:{i}";
                gpus.Add(new GpuAdapterReading(id, name, celsius, watts, util));
                if (celsius is { } c) temps.Add(new TemperatureReading(id, name, SensorSource.Gpu, c));
            }
        }

        private void Unload()
        {
            _ok = false;
            if (_lib != IntPtr.Zero) { try { NativeLibrary.Free(_lib); } catch { } }
            _lib = IntPtr.Zero;
        }

        /// <summary>Shuts NVML down (its threads and state) and drops our reference; the next <see cref="Read"/>
        /// initialises it again. The DLL stays mapped regardless: NVML pins itself once initialised.</summary>
        public void Release()
        {
            if (!_tried) return;
            Dispose();
            _tried = false;
            _names.Clear();
        }

        public void Dispose()
        {
            if (_ok) { try { _shutdown?.Invoke(); } catch { } }
            Unload();
        }
    }

    // ── Interop ──────────────────────────────────────────────────────────────────

    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);
    private const int StorageDeviceProperty = 0;
    private const int StorageDeviceTemperatureProperty = 52;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    private const int ERROR_FILE_NOT_FOUND = 2;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize,
        out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, byte[] inBuffer, int inBufferSize,
        byte[] outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);
}
