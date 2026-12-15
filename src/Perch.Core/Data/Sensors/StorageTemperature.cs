using System.Buffers.Binary;

namespace Perch.Data.Sensors;

/// <summary>
/// Parses the output of <c>IOCTL_STORAGE_QUERY_PROPERTY</c> with <c>StorageDeviceTemperatureProperty</c> (52): a
/// <c>STORAGE_TEMPERATURE_DATA_DESCRIPTOR</c>. Kept pure and in Core so the byte layout is unit-tested without a
/// drive.
/// </summary>
/// <remarks>
/// Layout: Version (u32) @0, Size (u32) @4, CriticalTemperature (i16, °C) @8, WarningTemperature (i16) @10,
/// InfoCount (u16) @12, reserved to @24, then <c>InfoCount</c> × 16-byte <c>STORAGE_TEMPERATURE_INFO</c>:
/// Index (u16) @0, Temperature (i16, °C) @2, OverThreshold (i16) @4, UnderThreshold (i16) @6, flags @8..
/// </remarks>
public static class StorageTemperature
{
    public const int HeaderSize = 24, InfoSize = 16;

    public readonly record struct Sensor(int Index, double Celsius);

    public readonly record struct Data(double? CriticalCelsius, double? WarningCelsius, IReadOnlyList<Sensor> Sensors);

    /// <summary>Returns null when the buffer is too short or reports no sensors. Readings of 0 °C or below or
    /// above 150 °C are dropped (drives report 0 for an absent sensor).</summary>
    public static Data? Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < HeaderSize) return null;
        short critical = BinaryPrimitives.ReadInt16LittleEndian(buffer[8..]);
        short warning = BinaryPrimitives.ReadInt16LittleEndian(buffer[10..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(buffer[12..]);
        var sensors = new List<Sensor>(count);
        for (int i = 0; i < count; i++)
        {
            int at = HeaderSize + i * InfoSize;
            if (at + InfoSize > buffer.Length) break;
            int index = BinaryPrimitives.ReadUInt16LittleEndian(buffer[at..]);
            short temp = BinaryPrimitives.ReadInt16LittleEndian(buffer[(at + 2)..]);
            if (temp <= 0 || temp > 150) continue;
            sensors.Add(new Sensor(index, temp));
        }
        if (sensors.Count == 0) return null;
        return new Data(
            critical > 0 ? critical : null,
            warning > 0 ? warning : null,
            sensors);
    }

    /// <summary>The product name from a <c>STORAGE_DEVICE_DESCRIPTOR</c> (<c>StorageDeviceProperty</c>, 0):
    /// <c>ProductIdOffset</c> (u32) @16 points at a NUL-terminated ASCII string. Null when absent.</summary>
    public static string? ParseProductId(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 20) return null;
        int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer[16..]);
        if (offset <= 0 || offset >= buffer.Length) return null;
        var rest = buffer[offset..];
        int end = rest.IndexOf((byte)0);
        if (end < 0) end = rest.Length;
        var name = System.Text.Encoding.ASCII.GetString(rest[..end]).Trim();
        return name.Length == 0 ? null : name;
    }
}
