using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;

namespace Perch.Data.Control;

/// <summary>
/// The wire contract between a second <c>perch</c> launch acting as a CLI (<c>perch --resume &lt;id&gt;</c>,
/// <c>perch -c</c>, <c>perch [dir]</c> — the <c>claude</c>-shaped arguments, docs/session-ui-plan.md Phase 3)
/// and the running tray: a local named pipe (<see cref="PipeName"/>), one newline-delimited JSON
/// <see cref="SessionOpenIntent"/> per connection, one <see cref="ControlReply"/> line back. Per-profile pipe
/// names keep a dev tray and an installed one apart.
///
/// <para>Hardened in review fixes CP10: the name carries the user (so two users on a shared/RDS host never
/// share a pipe), both ends open it <see cref="PipeOptions.CurrentUserOnly"/> (the server's ACL admits only
/// this user; the client verifies the server is owned by this user, so a pipe another user squatted under the
/// name is refused rather than handed the request), the client allows identification but never impersonation,
/// and the server bounds each request line in size (<see cref="MaxLineBytes"/>) and time
/// (<see cref="ReadTimeout"/>).</para>
/// </summary>
internal static class ControlProtocol
{
    /// <summary>This profile's pipe name for the current user — <c>perch-control-&lt;user&gt;</c> or
    /// <c>perch-control-dev-&lt;user&gt;</c>, where the user is the Windows SID (the account name elsewhere).</summary>
    public static string PipeName => PipeNameFor(AppProfile.IsDev, UserSuffix.Value);

    /// <summary>The options every end of the pipe opens it with.</summary>
    public const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    /// <summary>The client's impersonation level: the tray may learn who is calling, never act as them.</summary>
    public const TokenImpersonationLevel ClientImpersonation = TokenImpersonationLevel.Identification;

    /// <summary>The largest request line the server reads. A real intent is well under 1KB.</summary>
    public const int MaxLineBytes = 64 * 1024;

    /// <summary>How long the server waits for a connected client to send its line.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    internal static string PipeNameFor(bool dev, string user) => (dev ? "perch-control-dev-" : "perch-control-") + user;

    private static readonly Lazy<string> UserSuffix = new(ComputeUserSuffix);

    // The SID on Windows (stable across renames); the account name elsewhere, where .NET backs the pipe with a
    // Unix socket in the per-user temp dir anyway. Sanitised to a safe name charset either way.
    private static string ComputeUserSuffix()
    {
        string raw;
        try
        {
            raw = OperatingSystem.IsWindows()
                ? System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName
                : Environment.UserName;
        }
        catch { raw = Environment.UserName; }
        var clean = new string(raw.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(64).ToArray());
        return clean.Length > 0 ? clean : "user";
    }

    /// <summary>
    /// Reads one newline-terminated UTF-8 line, never buffering more than <paramref name="maxBytes"/>: returns the
    /// line (without <c>\r\n</c>), whatever arrived if the stream ends first (null if nothing did), and throws
    /// <see cref="InvalidDataException"/> once the line outgrows the cap. Cancellation (the read timeout) surfaces as
    /// <see cref="OperationCanceledException"/>. One request line per connection, so bytes after the newline are
    /// ignored.
    /// </summary>
    public static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[Math.Min(4096, maxBytes + 1)];
        using var line = new MemoryStream();
        while (true)
        {
            int n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n <= 0) return line.Length == 0 ? null : Decode(line);
            int nl = Array.IndexOf(buffer, (byte)'\n', 0, n);
            int take = nl >= 0 ? nl : n;
            if (line.Length + take > maxBytes) throw new InvalidDataException("Request line too long.");
            line.Write(buffer, 0, take);
            if (nl >= 0) return Decode(line);
        }
    }

    private static string Decode(MemoryStream line) => Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
}

/// <summary>
/// "Open a Perch session window" as parsed from claude-like command-line arguments. Exactly one of the
/// shapes: resume a specific id (<see cref="ResumeId"/>), pick a session to resume (<see cref="PickResume"/>,
/// a bare <c>--resume</c>), continue the folder's most recent session (<see cref="Continue"/>), or start
/// fresh in <see cref="Cwd"/>. <see cref="Model"/> / <see cref="PermissionMode"/> ride along when given.
/// <see cref="Target"/> says where a session that isn't running opens (a resume or <c>-c</c>); a running one is
/// brought forward wherever it is (docs/remembar-sessions-proposal.md).
/// </summary>
internal sealed record SessionOpenIntent(
    string Cwd,
    string? ResumeId = null,
    bool PickResume = false,
    bool Continue = false,
    string? Model = null,
    string? PermissionMode = null,
    Perch.Platform.MonitorGeometry? OriginMonitor = null,
    SessionOpenTarget Target = SessionOpenTarget.Window)
{
    /// <summary>Parses claude-shaped arguments. Returns null when nothing in <paramref name="args"/> asks for
    /// a session (no recognised flag and no existing-directory positional) — unknown flags such as
    /// <c>--autostarted</c> are ignored rather than treated as an intent, so ordinary tray launches are
    /// unaffected. A positional that is an existing directory becomes the working directory; otherwise
    /// <paramref name="currentDir"/> is used.</summary>
    public static SessionOpenIntent? FromArgs(IReadOnlyList<string> args, string currentDir)
    {
        string? cwd = null, resumeId = null, model = null, mode = null;
        bool pick = false, cont = false, any = false, terminal = false;

        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Count && !args[i + 1].StartsWith('-') ? args[++i] : null;
            switch (a)
            {
                case "--resume" or "-r":
                    any = true;
                    var id = Next();
                    if (id is not null && IsSessionId(id)) resumeId = id;
                    else
                    {
                        if (id is not null) i--;   // wasn't an id — leave it for the positional pass
                        pick = true;
                    }
                    break;
                case "--continue" or "-c":
                    any = true;
                    cont = true;
                    break;
                case "--session-id":
                    any = true;
                    if (Next() is { } sid && IsSessionId(sid)) resumeId = sid;
                    break;
                case "--model":
                    if (Next() is { } m && IsToken(m)) { model = m; any = true; }
                    break;
                case "--permission-mode":
                    if (Next() is { } pm && IsPermissionMode(pm)) { mode = pm; any = true; }
                    break;
                case "--terminal":
                    // Where a resume opens, not a request by itself: `perch --terminal` alone stays a tray launch.
                    terminal = true;
                    break;
                default:
                    if (!a.StartsWith('-') && cwd is null && Directory.Exists(a))
                    {
                        cwd = Path.GetFullPath(a);
                        any = true;
                    }
                    break;
            }
        }

        if (!any) return null;
        return new SessionOpenIntent(cwd ?? currentDir, resumeId, pick && resumeId is null, cont && resumeId is null, model, mode,
            Target: terminal ? SessionOpenTarget.Terminal : SessionOpenTarget.Window);
    }

    /// <summary>An intent to start a fresh session in <paramref name="cwd"/> — the bare <c>perch</c> case
    /// (nothing on the command line asked for a specific session), synthesised for an interactive launch.</summary>
    public static SessionOpenIntent StartFresh(string cwd) => new(cwd);

    public string ToJson()
    {
        var o = new JsonObject { ["cwd"] = Cwd };
        if (ResumeId is not null) o["resume"] = ResumeId;
        if (PickResume) o["pick"] = true;
        if (Continue) o["continue"] = true;
        if (Model is not null) o["model"] = Model;
        if (PermissionMode is not null) o["mode"] = PermissionMode;
        if (Target != SessionOpenTarget.Window) o["target"] = TargetWire(Target);
        if (OriginMonitor is { } m)
            o["monitor"] = new JsonObject
            {
                ["bx"] = m.BoundsX, ["by"] = m.BoundsY, ["bw"] = m.BoundsWidth, ["bh"] = m.BoundsHeight,
                ["wx"] = m.WorkX,   ["wy"] = m.WorkY,   ["ww"] = m.WorkWidth,   ["wh"] = m.WorkHeight,
                ["scale"] = m.Scale,
            };
        return o.ToJsonString();
    }

    /// <summary>
    /// Reads an intent sent over the control pipe or through the relaunch handoff file. Every field is held to the
    /// same rules <see cref="FromArgs"/> applies to a command line (review fixes CP13): the folder must be an
    /// existing absolute directory, a resume id must look like a session id, the model must be a plain token and
    /// the permission mode one Claude Code knows. Anything else rejects the whole request (null) rather than
    /// opening a session on a field that was dropped or guessed. <c>bypassPermissions</c> is allowed: a process
    /// running as the user can already start <c>claude</c> in that mode itself, and refusing it here would only
    /// break <c>perch --permission-mode bypassPermissions</c> while the tray runs.
    /// </summary>
    public static SessionOpenIntent? Parse(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o) return null;
            var cwd = TranscriptJson.AsString(o["cwd"]);
            var resume = TranscriptJson.AsString(o["resume"]);
            var model = TranscriptJson.AsString(o["model"]);
            var mode = TranscriptJson.AsString(o["mode"]);
            if (string.IsNullOrEmpty(cwd) || !Path.IsPathFullyQualified(cwd) || !Directory.Exists(cwd)) return null;
            if (resume is not null && !IsSessionId(resume)) return null;
            if (model is not null && !IsToken(model)) return null;
            if (mode is not null && !IsPermissionMode(mode)) return null;
            var target = SessionOpenTarget.Window;
            if (o["target"] is { } t && (TranscriptJson.AsString(t) is not { } ts || !TryParseTarget(ts, out target))) return null;
            return new SessionOpenIntent(
                cwd,
                resume,
                o["pick"]?.GetValue<bool>() ?? false,
                o["continue"]?.GetValue<bool>() ?? false,
                model,
                mode,
                ParseMonitor(o["monitor"] as JsonObject),
                target);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A fresh path for the detached relaunch's handoff file: <c>%TEMP%\perch-intent-&lt;32 hex&gt;.json</c>.</summary>
    public static string NewHandoffFile() => Path.Combine(Path.GetTempPath(), $"perch-intent-{Guid.NewGuid():N}.json");

    /// <summary>True only for a path <see cref="NewHandoffFile"/> could have produced: directly in the temp folder,
    /// named <c>perch-intent-&lt;32 lower-case hex&gt;.json</c>. <c>--open-intent-file</c> reads and then DELETES its
    /// file, so any other path is ignored, never touched (review fixes CP13).</summary>
    public static bool IsHandoffFile(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(dir, temp, StringComparison.OrdinalIgnoreCase)) return false;
            var name = Path.GetFileName(full);
            const string prefix = "perch-intent-", suffix = ".json";
            if (name.Length != prefix.Length + 32 + suffix.Length
                || !name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(suffix, StringComparison.Ordinal))
                return false;
            return name.AsSpan(prefix.Length, 32).ToString().All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
        }
        catch
        {
            return false;
        }
    }

    // Reads the optional launch-monitor hint back. A missing or malformed object → null (no hint), so the
    // tray falls back to its default placement rather than throwing.
    private static Perch.Platform.MonitorGeometry? ParseMonitor(JsonObject? m)
    {
        if (m is null) return null;
        try
        {
            int I(string k) => m[k]?.GetValue<int>() ?? 0;
            double scale = m["scale"]?.GetValue<double>() ?? 1.0;
            return new Perch.Platform.MonitorGeometry(
                I("bx"), I("by"), I("bw"), I("bh"),
                I("wx"), I("wy"), I("ww"), I("wh"),
                scale);
        }
        catch { return null; }
    }

    // Session ids are UUIDs; the CLI tolerates anything identifier-ish, and so do we (the controller
    // re-validates before it ever reaches a command line).
    /// <summary>A session id: 8+ ASCII letters, digits, <c>-</c> or <c>_</c>. Safe as a bare command-line token.</summary>
    internal static bool IsSessionId(string s) => ClaudeCli.IsSessionId(s);

    private static bool IsToken(string s) =>
        s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_');

    /// <summary>The permission modes Claude Code accepts for <c>--permission-mode</c> (the session window's own list).</summary>
    internal static readonly IReadOnlySet<string> PermissionModes =
        new HashSet<string>(StringComparer.Ordinal) { "default", "auto", "plan", "acceptEdits", "bypassPermissions" };

    private static bool IsPermissionMode(string s) => PermissionModes.Contains(s);

    private static string TargetWire(SessionOpenTarget t) => t switch
    {
        SessionOpenTarget.Terminal => "terminal",
        _ => "window",
    };

    // Exact, lower-case names only: the pipe is a contract, not a command line.
    private static bool TryParseTarget(string s, out SessionOpenTarget target)
    {
        switch (s)
        {
            case "window": target = SessionOpenTarget.Window; return true;
            case "terminal": target = SessionOpenTarget.Terminal; return true;
            default: target = SessionOpenTarget.Window; return false;
        }
    }
}

/// <summary>Where a session that isn't running opens. A running session is brought forward wherever it is.</summary>
internal enum SessionOpenTarget
{
    /// <summary>A Perch session window (the default).</summary>
    Window,

    /// <summary>A new terminal running <c>claude --resume</c>, under the user's <c>ReopenTerminal</c> choice.</summary>
    Terminal,
}

/// <summary>What the tray did with a request: the <c>action</c> field of a <see cref="ControlReply"/>. Wire names
/// are in <see cref="ControlReply.ActionWire"/>; a caller treats one it doesn't know as <see cref="Opened"/>.</summary>
internal enum ControlAction
{
    /// <summary>A running session was brought forward (its terminal, Claude Desktop, or its Perch view).</summary>
    Focused,

    /// <summary>The session is running but nothing on screen holds it (window hidden or closed, or an autonomous run).</summary>
    NoWindow,

    /// <summary>A session window opened (a resume, <c>-c</c>, a fresh session or the picker).</summary>
    Opened,

    /// <summary>A new terminal is resuming the session.</summary>
    Terminal,

    /// <summary>No terminal could be started; the resume command went to the clipboard.</summary>
    Copied,

    /// <summary>The request was refused or opening it threw.</summary>
    Failed,
}

/// <summary>The tray's one-line answer to a <see cref="SessionOpenIntent"/>. <see cref="Action"/> is null from a
/// tray older than the field, or for an action this build doesn't know.</summary>
internal sealed record ControlReply(bool Ok, string Message, ControlAction? Action = null)
{
    public string ToJson()
    {
        var o = new JsonObject { ["ok"] = Ok, ["message"] = Message };
        if (Action is { } a) o["action"] = ActionWire(a);
        return o.ToJsonString();
    }

    public static ControlReply? Parse(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o) return null;
            return new ControlReply(
                o["ok"]?.GetValue<bool>() ?? false,
                TranscriptJson.AsString(o["message"]) ?? "",
                ParseAction(TranscriptJson.AsString(o["action"])));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The wire name of <paramref name="a"/>.</summary>
    public static string ActionWire(ControlAction a) => a switch
    {
        ControlAction.Focused => "focused",
        ControlAction.NoWindow => "no-window",
        ControlAction.Opened => "opened",
        ControlAction.Terminal => "terminal",
        ControlAction.Copied => "copied",
        _ => "failed",
    };

    private static ControlAction? ParseAction(string? s) => s switch
    {
        "focused" => ControlAction.Focused,
        "no-window" => ControlAction.NoWindow,
        "opened" => ControlAction.Opened,
        "terminal" => ControlAction.Terminal,
        "copied" => ControlAction.Copied,
        "failed" => ControlAction.Failed,
        _ => null,
    };
}

/// <summary>How a resume by id is carried out. See <see cref="SessionOpenRouting.Decide"/>.</summary>
internal enum SessionOpenRoute
{
    /// <summary>Perch holds the session (running or not): show its Perch view.</summary>
    ShowPerchView,

    /// <summary>It's running somewhere else (a terminal, Claude Desktop): bring that forward.</summary>
    Focus,

    /// <summary>It isn't running: open a session window on it.</summary>
    OpenWindow,

    /// <summary>It isn't running: resume it in a new terminal.</summary>
    OpenTerminal,
}

/// <summary>
/// The one rule for "open this session" (docs/remembar-sessions-proposal.md): a session Perch holds shows its view; one
/// running anywhere else is brought forward, never resumed a second time; only a session nobody runs opens, where
/// <see cref="SessionOpenTarget"/> says. Every resume-by-id path in the app goes through it.
/// </summary>
internal static class SessionOpenRouting
{
    public static SessionOpenRoute Decide(bool perchHolds, bool live, SessionOpenTarget target) =>
        perchHolds ? SessionOpenRoute.ShowPerchView
        : live ? SessionOpenRoute.Focus
        : target == SessionOpenTarget.Terminal ? SessionOpenRoute.OpenTerminal
        : SessionOpenRoute.OpenWindow;
}
