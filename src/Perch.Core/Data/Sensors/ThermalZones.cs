using Perch.Platform;

namespace Perch.Data.Sensors;

/// <summary>How hot a sensor is, from comfortable to the firmware actively cooling the machine down.</summary>
public enum HeatLevel { Cool, Normal, Warm, Hot, Throttling }

/// <summary>
/// Pure helpers over raw temperature readings: friendly labels, the plausibility filter, heat levels, the
/// reading the overlay chip shows and unit formatting. Firmware names thermal zones however it likes
/// (<c>\_TZ.TSOC</c>, <c>\_TZ.TS0P</c>…), so only names that are unambiguous get a friendly label; the rest keep
/// their raw short name and the user can rename them.
/// </summary>
public static class ThermalZones
{
    /// <summary>Readings outside this range are not temperatures (some firmware exposes power figures such as
    /// <c>PSOC</c>/<c>PSYS</c> as thermal zones, and an empty zone reads 0 K).</summary>
    public const double MinPlausibleC = -20, MaxPlausibleC = 150;

    // Fixed bands for sensors that carry no limits of their own (ACPI zones, GPUs).
    public const double CoolBelowC = 45, WarmFromC = 75, HotFromC = 88;

    public static bool IsPlausible(TemperatureReading r) =>
        double.IsFinite(r.Celsius) && r.Celsius >= MinPlausibleC && r.Celsius <= MaxPlausibleC;

    /// <summary>The zone's short name: the part after the last '.' or '\' of an ACPI path, upper-cased
    /// (<c>\_TZ.TSOC</c> → <c>TSOC</c>).</summary>
    public static string ShortName(string rawName)
    {
        var s = rawName.Trim();
        int cut = Math.Max(s.LastIndexOf('.'), s.LastIndexOf('\\'));
        if (cut >= 0 && cut < s.Length - 1) s = s[(cut + 1)..];
        return s.ToUpperInvariant();
    }

    /// <summary>The label shown for a reading: the user's own label when set, else a friendly default.</summary>
    public static string Label(TemperatureReading r, IReadOnlyDictionary<string, string>? userLabels = null)
    {
        if (userLabels != null && userLabels.TryGetValue(r.Id, out var mine) && !string.IsNullOrWhiteSpace(mine))
            return mine.Trim();
        return r.Source switch
        {
            SensorSource.Gpu  => string.IsNullOrWhiteSpace(r.RawName) ? GpuKind(r.RawName) : r.RawName.Trim(),
            SensorSource.Disk => string.IsNullOrWhiteSpace(r.RawName) ? "Disk" : $"Disk · {r.RawName.Trim()}",
            _                 => ZoneLabel(ShortName(r.RawName)),
        };
    }

    /// <summary>A very short tag for the overlay chip ("SoC", "GPU", "Disk", or the zone's short name).</summary>
    public static string ShortLabel(TemperatureReading r, IReadOnlyDictionary<string, string>? userLabels = null)
    {
        if (userLabels != null && userLabels.TryGetValue(r.Id, out var mine) && !string.IsNullOrWhiteSpace(mine))
            return mine.Trim();
        return r.Source switch
        {
            SensorSource.Gpu  => GpuKind(r.RawName),
            SensorSource.Disk => "Disk",
            _                 => ZoneLabel(ShortName(r.RawName)),
        };
    }

    // NVML enumerates NVIDIA's NPU alongside the GPU; tell them apart by name.
    private static string GpuKind(string name) =>
        name.Contains("NPU", StringComparison.OrdinalIgnoreCase) ? "NPU" : "GPU";

    // Only names whose meaning is unambiguous across vendors. TS0P/TS1P look like CPU clusters on the dev machine
    // but that's a guess, so they keep their raw names.
    private static string ZoneLabel(string shortName) => shortName switch
    {
        "TSOC" or "SOC" or "SOCT"           => "SoC",
        "TGPU" or "GPU" or "GPUZ" or "GFXZ" => "GPU",
        "TCPU" or "CPU" or "CPUZ"           => "CPU",
        "TDLA"                              => "Accelerator",
        "TNPU" or "NPU"                     => "NPU",
        "TSKN" or "SKIN" or "SKN"           => "Skin",
        _ when shortName.StartsWith("BAT", StringComparison.Ordinal) => "Battery",
        _ when shortName.StartsWith("SKN", StringComparison.Ordinal) => "Skin",
        _                                   => shortName,
    };

    public static HeatLevel Level(TemperatureReading r)
    {
        // 0 is what an empty zone reports, not a zone throttled to nothing.
        if (r.PassiveLimitPercent is { } limit && limit > 0 && limit < 100) return HeatLevel.Throttling;
        if (r.CriticalCelsius is { } crit && crit > 0 && r.Celsius >= crit) return HeatLevel.Throttling;
        if (r.WarnCelsius is { } warn && warn > 0)
        {
            if (r.Celsius >= warn) return HeatLevel.Hot;
            if (r.Celsius >= warn - 10) return HeatLevel.Warm;
            return r.Celsius < CoolBelowC ? HeatLevel.Cool : HeatLevel.Normal;
        }
        if (r.Celsius >= HotFromC) return HeatLevel.Hot;
        if (r.Celsius >= WarmFromC) return HeatLevel.Warm;
        return r.Celsius < CoolBelowC ? HeatLevel.Cool : HeatLevel.Normal;
    }

    /// <summary>The readings worth showing: plausible, not hidden by the user, hottest first (ties by label so the
    /// order is stable between ticks).</summary>
    public static IReadOnlyList<TemperatureReading> Visible(
        IEnumerable<TemperatureReading> readings, IReadOnlyCollection<string>? hidden = null)
    {
        var list = new List<TemperatureReading>();
        foreach (var r in readings)
        {
            if (!IsPlausible(r)) continue;
            if (hidden != null && hidden.Contains(r.Id)) continue;
            list.Add(r);
        }
        list.Sort((a, b) =>
        {
            int c = b.Celsius.CompareTo(a.Celsius);
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        });
        return list;
    }

    /// <summary>The reading the overlay chip shows: the user's chosen sensor when it's present and visible,
    /// else the hottest visible one, else null (no chip).</summary>
    public static TemperatureReading? ChipReading(
        IReadOnlyList<TemperatureReading> visible, string? chosenId)
    {
        if (visible.Count == 0) return null;
        if (!string.IsNullOrEmpty(chosenId))
            foreach (var r in visible)
                if (r.Id == chosenId) return r;
        return visible[0];
    }

    public static double ToFahrenheit(double celsius) => celsius * 9 / 5 + 32;

    /// <summary>"80°" (or "176°" in Fahrenheit): the chip's compact figure, whole degrees.</summary>
    public static string FormatShort(double celsius, bool fahrenheit = false) =>
        $"{Math.Round(fahrenheit ? ToFahrenheit(celsius) : celsius):0}°";

    /// <summary>"80 °C" / "176 °F": the tooltip's figure.</summary>
    public static string Format(double celsius, bool fahrenheit = false) =>
        fahrenheit ? $"{Math.Round(ToFahrenheit(celsius)):0} °F" : $"{Math.Round(celsius):0} °C";

    public static string Describe(HeatLevel level) => level switch
    {
        HeatLevel.Cool       => "cool",
        HeatLevel.Normal     => "normal",
        HeatLevel.Warm       => "warm",
        HeatLevel.Hot        => "hot",
        HeatLevel.Throttling => "throttling",
        _                    => "",
    };
}
