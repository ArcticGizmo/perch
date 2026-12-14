using System.Buffers.Binary;
using Perch.Data.Sensors;
using Perch.Platform;
using Xunit;

namespace Perch.Tests;

/// <summary>System monitor SM1 (docs/system-monitor-plan.md): sensor labels, the plausibility filter, heat
/// levels, the chip's pick, the disk temperature descriptor parser and the demand-gated monitor.</summary>
public sealed class SensorTests
{
    private static TemperatureReading Zone(string name, double c, double? passive = 100) =>
        new("tz:" + name, name, SensorSource.ThermalZone, c, passive);

    [Theory]
    [InlineData(@"\_TZ.TSOC", "SoC")]
    [InlineData(@"\_TZ.TGPU", "GPU")]
    [InlineData(@"\_TZ.TDLA", "Accelerator")]
    [InlineData(@"\_TZ.BAT0", "Battery")]
    [InlineData(@"\_TZ.TS0P", "TS0P")]      // a guess (CPU cluster?) stays raw
    [InlineData("tz00", "TZ00")]
    public void Zone_labels_are_friendly_only_when_unambiguous(string raw, string expected) =>
        Assert.Equal(expected, ThermalZones.Label(Zone(raw, 50)));

    [Fact]
    public void Gpu_and_disk_labels_and_short_labels()
    {
        var gpu = new TemperatureReading("gpu:nvml:0", "NVIDIA RTX Spark N1X", SensorSource.Gpu, 57);
        var npu = new TemperatureReading("gpu:nvml:1", "NVIDIA NPU", SensorSource.Gpu, 61);
        var disk = new TemperatureReading("disk:0", "Micron 3500", SensorSource.Disk, 39);
        Assert.Equal("NVIDIA RTX Spark N1X", ThermalZones.Label(gpu));
        Assert.Equal("GPU", ThermalZones.ShortLabel(gpu));
        Assert.Equal("NPU", ThermalZones.ShortLabel(npu));
        Assert.Equal("Disk · Micron 3500", ThermalZones.Label(disk));
        Assert.Equal("Disk", ThermalZones.ShortLabel(disk));
    }

    [Fact]
    public void User_labels_win()
    {
        var labels = new Dictionary<string, string> { [@"tz:\_TZ.TS0P"] = "Big cores" };
        var r = Zone(@"\_TZ.TS0P", 60);
        Assert.Equal("Big cores", ThermalZones.Label(r, labels));
        Assert.Equal("Big cores", ThermalZones.ShortLabel(r, labels));
    }

    [Fact]
    public void Implausible_readings_and_hidden_sensors_are_dropped_and_the_rest_sorted_hottest_first()
    {
        var readings = new[]
        {
            Zone(@"\_TZ.TGPU", 58),
            Zone(@"\_TZ.PSOC", 3899),           // a power figure exposed as a zone
            Zone(@"\_SB.TPOL", -273.15, 0),     // an empty zone
            Zone(@"\_TZ.TSOC", 80),
            Zone(@"\_TZ.TS1P", 80),
            Zone(@"\_TZ.TUNC", 71),
        };
        var visible = ThermalZones.Visible(readings, [@"tz:\_TZ.TUNC"]);
        Assert.Equal([@"\_TZ.TS1P", @"\_TZ.TSOC", @"\_TZ.TGPU"], visible.Select(v => v.RawName));
    }

    [Theory]
    [InlineData(40, null, HeatLevel.Cool)]
    [InlineData(60, null, HeatLevel.Normal)]
    [InlineData(80, null, HeatLevel.Warm)]
    [InlineData(93, null, HeatLevel.Hot)]
    [InlineData(70, 62.0, HeatLevel.Throttling)]
    [InlineData(70, 0.0, HeatLevel.Normal)]    // 0 = an empty zone, not "throttled to nothing"
    public void Zone_heat_levels(double c, double? passive, HeatLevel expected) =>
        Assert.Equal(expected, ThermalZones.Level(Zone("TSOC", c, passive)));

    [Theory]
    [InlineData(39, HeatLevel.Cool)]
    [InlineData(60, HeatLevel.Normal)]
    [InlineData(78, HeatLevel.Warm)]
    [InlineData(86, HeatLevel.Hot)]
    [InlineData(88, HeatLevel.Throttling)]
    public void Disk_levels_follow_the_drive_own_limits(double c, HeatLevel expected) =>
        Assert.Equal(expected, ThermalZones.Level(
            new TemperatureReading("disk:0", "d", SensorSource.Disk, c, WarnCelsius: 86, CriticalCelsius: 88)));

    [Fact]
    public void Chip_shows_the_chosen_sensor_else_the_hottest()
    {
        var visible = ThermalZones.Visible([Zone("TSOC", 80), Zone("TGPU", 58)]);
        Assert.Equal("TSOC", ThermalZones.ChipReading(visible, null)?.RawName);
        Assert.Equal("TGPU", ThermalZones.ChipReading(visible, "tz:TGPU")?.RawName);
        Assert.Equal("TSOC", ThermalZones.ChipReading(visible, "tz:gone")?.RawName);
        Assert.Null(ThermalZones.ChipReading([], null));
    }

    [Fact]
    public void Formatting()
    {
        Assert.Equal("80°", ThermalZones.FormatShort(80.4));
        Assert.Equal("176°", ThermalZones.FormatShort(80, fahrenheit: true));
        Assert.Equal("80 °C", ThermalZones.Format(79.6));
    }

    // ── STORAGE_TEMPERATURE_DATA_DESCRIPTOR ─────────────────────────────────────

    private static byte[] Descriptor(short critical, short warning, params short[] temps)
    {
        var b = new byte[StorageTemperature.HeaderSize + temps.Length * StorageTemperature.InfoSize];
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(8), critical);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(10), warning);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), (ushort)temps.Length);
        for (int i = 0; i < temps.Length; i++)
        {
            int at = StorageTemperature.HeaderSize + i * StorageTemperature.InfoSize;
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), (ushort)i);
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(at + 2), temps[i]);
        }
        return b;
    }

    [Fact]
    public void Storage_descriptor_parses_limits_and_sensors()
    {
        var data = StorageTemperature.Parse(Descriptor(88, 86, 39, 41));
        Assert.NotNull(data);
        Assert.Equal(88, data!.Value.CriticalCelsius);
        Assert.Equal(86, data.Value.WarningCelsius);
        Assert.Equal([39.0, 41.0], data.Value.Sensors.Select(s => s.Celsius));
    }

    [Fact]
    public void Storage_descriptor_drops_absent_sensors_and_rejects_short_buffers()
    {
        Assert.Null(StorageTemperature.Parse(new byte[10]));
        Assert.Null(StorageTemperature.Parse(Descriptor(0, 0, 0)));
        var data = StorageTemperature.Parse(Descriptor(0, 0, 0, 45));
        Assert.Equal(45, Assert.Single(data!.Value.Sensors).Celsius);
        Assert.Null(data.Value.CriticalCelsius);
        // A count larger than the buffer holds reads what's there.
        var truncated = Descriptor(88, 86, 39, 41)[..(StorageTemperature.HeaderSize + StorageTemperature.InfoSize)];
        Assert.Single(StorageTemperature.Parse(truncated)!.Value.Sensors);
    }

    [Fact]
    public void Storage_device_descriptor_product_name()
    {
        var b = new byte[64];
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), 40);
        "Micron 3500 "u8.CopyTo(b.AsSpan(40));
        Assert.Equal("Micron 3500", StorageTemperature.ParseProductId(b));
        Assert.Null(StorageTemperature.ParseProductId(new byte[64]));   // offset 0 = absent
    }

    // ── SensorMonitor ────────────────────────────────────────────────────────────

    private sealed class FakeReader : ISensorReader
    {
        public readonly List<bool> Calls = new();
        public readonly List<bool> DetailCalls = new();
        public SensorSnapshot Read(bool includeDisks, bool includeGpuDetail = false)
        {
            Calls.Add(includeDisks);
            DetailCalls.Add(includeGpuDetail);
            var temps = new List<TemperatureReading> { Zone("TSOC", 70 + Calls.Count) };
            if (includeDisks) temps.Add(new TemperatureReading("disk:0", "d", SensorSource.Disk, 40));
            return new SensorSnapshot(DateTime.UtcNow, temps, []);
        }
        public void Dispose() { }
    }

    [Fact]
    public void Monitor_runs_only_while_a_demand_is_held()
    {
        using var m = new SensorMonitor(new FakeReader());
        Assert.False(m.IsRunning);
        m.SetDemand("chip", true);
        m.SetDemand("window", true);
        Assert.True(m.IsRunning);
        m.SetDemand("chip", false);
        Assert.True(m.IsRunning);
        m.SetDemand("window", false);
        Assert.False(m.IsRunning);
    }

    [Fact]
    public void Gpu_detail_is_read_only_while_a_detail_demand_is_held()
    {
        var reader = new FakeReader();
        using var m = new SensorMonitor(reader);
        m.SetDemand("chip", true);
        m.Sample();
        m.SetDemand("window", true, gpuDetail: true);
        m.Sample();
        m.SetDemand("window", false);
        m.Sample();
        Assert.Equal([false, true, false], reader.DetailCalls);
    }

    [Fact]
    public void Monitor_reads_disks_every_sixth_tick_and_carries_them_between()
    {
        var reader = new FakeReader();
        using var m = new SensorMonitor(reader);
        var seen = new List<SensorSnapshot>();
        m.Updated += seen.Add;
        for (int i = 0; i < SensorMonitor.DiskEveryTicks + 1; i++) m.Sample();

        Assert.Equal([true, false, false, false, false, false, true], reader.Calls);
        // Every snapshot carries the disk, including the ticks that didn't read it.
        Assert.All(seen, s => Assert.Contains(s.Temperatures, t => t.Source == SensorSource.Disk));
        Assert.Same(seen[^1], m.Latest);
    }
}
