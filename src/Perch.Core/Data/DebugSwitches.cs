namespace Perch.Data;

/// <summary>
/// The opt-in debug logs switched on by environment variable (review fixes CP16). They used to write wherever
/// they liked (<c>PERCH_SESSION_LOG</c> took any path and appended every raw line of a session's stream, prompts
/// and tool output included, uncapped; <c>PERCH_VDM_DEBUG</c> wrote to <c>%TEMP%</c>) and nothing showed they were
/// on. Now:
/// <list type="bullet">
///   <item>the value only switches a log on — any non-empty value other than <c>0</c>/<c>false</c>. It is
///     <b>never</b> used as a path: every log goes to Perch's own per-user <see cref="DiagnosticLog.Dir"/>;</item>
///   <item>each file is size-capped (it starts over past the cap);</item>
///   <item><see cref="ActiveWarning"/> names whatever is on, and the tray shows it, so a switch set by
///     accident (or by something else) is visible.</item>
/// </list>
/// </summary>
public static class DebugSwitches
{
    public const string SessionLogVar = "PERCH_SESSION_LOG";
    public const string VdmDebugVar = "PERCH_VDM_DEBUG";

    public const string SessionLogFile = "session-stream.log";
    public const string VdmLogFile = "vdm.log";

    // A raw session stream is bulky (it's every line), so it gets a larger cap than the one-line-per-event logs.
    public const long SessionLogMaxBytes = 32L * 1024 * 1024;

    public static bool SessionLogOn => IsOn(SessionLogVar);
    public static bool VdmDebugOn => IsOn(VdmDebugVar);

    /// <summary>A one-line warning naming the switches that are on, or null when none is.</summary>
    public static string? ActiveWarning => Warning(SessionLogOn, VdmDebugOn);

    internal static string? Warning(bool sessionLog, bool vdm)
    {
        var on = new List<string>(2);
        if (sessionLog) on.Add($"{SessionLogVar} (records full session output)");
        if (vdm) on.Add(VdmDebugVar);
        return on.Count == 0 ? null : $"Debug logging on: {string.Join(", ", on)} — see {DiagnosticLog.Dir}";
    }

    // ── Local update feed (testing) ─────────────────────────────────────────────────────────────────────────

    /// <summary>Points the in-app updater at a local folder of Velopack packages (a <c>publish.bat</c>
    /// <c>releases\</c>) instead of GitHub, so an update, or the switch to the native ARM64 build, can be tested
    /// end to end before anything is released.</summary>
    public const string UpdateSourceVar = "PERCH_UPDATE_SOURCE";

    /// <summary>The local folder <see cref="UpdateSourceVar"/> names, or null when it's unset or not usable.</summary>
    public static string? UpdateSourceDir => UpdateSourceDirFrom(Environment.GetEnvironmentVariable(UpdateSourceVar));

    /// <summary>A one-line warning that updates come from <see cref="UpdateSourceDir"/>, or null when they come
    /// from GitHub. The tray and Settings → About both show it, so a test feed left behind can't go unnoticed.</summary>
    public static string? UpdateSourceWarning =>
        UpdateSourceDir is { } dir ? $"Updates come from {dir} ({UpdateSourceVar}), not GitHub" : null;

    /// <summary>Accepts only an absolute path to an existing local folder. Not a URL, and not a UNC share
    /// (<c>\\server\share</c>), so the variable can't send the updater to another machine.</summary>
    internal static string? UpdateSourceDirFrom(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string v = value.Trim().Trim('"');
        if (v.StartsWith(@"\\", StringComparison.Ordinal) || v.StartsWith("//", StringComparison.Ordinal)) return null;
        if (!Path.IsPathFullyQualified(v)) return null;
        try { return Directory.Exists(v) ? Path.GetFullPath(v) : null; }
        catch { return null; }
    }

    internal static bool IsOn(string variable) => IsOnValue(Environment.GetEnvironmentVariable(variable));

    internal static bool IsOnValue(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Trim() != "0"
        && !value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
}
