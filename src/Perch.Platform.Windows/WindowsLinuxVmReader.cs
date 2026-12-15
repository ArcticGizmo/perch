using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Perch.Data.Resources;
using Perch.Platform;

namespace Perch.Platform.Windows;

/// <summary>
/// Windows <see cref="ILinuxVmReader"/> (docs/system-monitor-plan.md SM6), unelevated, starting nothing:
/// <list type="bullet">
/// <item>running distros from <c>wsl.exe --list --running --quiet</c>, only when a WSL VM process is already up (a list
/// never starts the VM);</item>
/// <item><c>/proc/meminfo</c> through <c>\\wsl.localhost\&lt;distro&gt;</c> for a distro that list just named as
/// running (opening a stopped distro's share would start it);</item>
/// <item>Docker Engine read-only GETs over <c>\\.\pipe\docker_engine</c>, only when that pipe exists (connecting
/// doesn't start Docker Desktop);</item>
/// <item><c>%USERPROFILE%\.wslconfig</c>.</item>
/// </list>
/// </summary>
public sealed class WindowsLinuxVmReader : ILinuxVmReader
{
    private const string DockerPipe = "docker_engine";
    private static readonly TimeSpan DockerTimeout = TimeSpan.FromSeconds(3);
    private const int MaxReply = 4 << 20;
    private const int MaxContainers = 60;

    public LinuxVmRaw Read(bool wslVm)
    {
        var distros = wslVm ? RunningDistros() : [];
        string? distro = null, meminfo = null;
        // Every distro shares the VM's kernel, so any running one gives the VM-wide figures; docker-desktop's is
        // the one most likely up, and has nothing of the user's mounted.
        foreach (var d in distros.OrderBy(d => d == "docker-desktop" ? 0 : 1))
        {
            meminfo = ReadShareFile(d, @"proc\meminfo");
            if (meminfo is null) continue;
            distro = d;
            break;
        }

        string? info = null, containers = null;
        var stats = new List<string>();
        if (DockerPipeExists())
        {
            info = DockerGet("/info");
            containers = DockerGet("/containers/json");
            foreach (var id in RunningContainerIds(containers).Take(MaxContainers))
                if (DockerGet($"/containers/{id}/stats?stream=false&one-shot=true") is { } s) stats.Add(s);
        }

        return new LinuxVmRaw(DateTime.UtcNow, distros, distro, meminfo, info, containers, stats, ReadWslConfig());
    }

    // ── WSL ──────────────────────────────────────────────────────────────────

    private static IReadOnlyList<string> RunningDistros()
    {
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "wsl.exe");
            if (!File.Exists(exe)) return [];
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // Nothing to read from us; a GUI-launched parent has no console stdin to inherit (gh-child gotchas).
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("--list");
            psi.ArgumentList.Add("--running");
            psi.ArgumentList.Add("--quiet");
            psi.Environment["WSL_UTF8"] = "1";   // else wsl.exe writes UTF-16
            using var p = Process.Start(psi);
            if (p is null) return [];
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return [];
            }
            if (p.ExitCode != 0) return [];   // "no running distributions" exits non-zero
            return stdout.GetAwaiter().GetResult()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Trim('\0', '\uFEFF'))
                .Where(LinuxVm.IsSafeDistroName)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static string? ReadShareFile(string distro, string relative)
    {
        if (!LinuxVm.IsSafeDistroName(distro)) return null;
        foreach (var root in new[] { @"\\wsl.localhost\", @"\\wsl$\" })
        {
            try
            {
                using var fs = new FileStream(root + distro + @"\" + relative, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                var buffer = new char[64 * 1024];
                int n = reader.ReadBlock(buffer, 0, buffer.Length);
                if (n > 0) return new string(buffer, 0, n);
            }
            catch { }
        }
        return null;
    }

    private static string? ReadWslConfig()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
            if (!File.Exists(path) || new FileInfo(path).Length > 256 * 1024) return null;
            return File.ReadAllText(path);
        }
        catch
        {
            return null;
        }
    }

    // ── Docker ───────────────────────────────────────────────────────────────

    private static bool DockerPipeExists()
    {
        try { return File.Exists(@"\\.\pipe\" + DockerPipe); }
        catch { return false; }
    }

    private static IEnumerable<string> RunningContainerIds(string? listJson)
    {
        if (string.IsNullOrEmpty(listJson)) yield break;
        System.Text.Json.JsonDocument doc;
        try { doc = System.Text.Json.JsonDocument.Parse(listJson); }
        catch (System.Text.Json.JsonException) { yield break; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) yield break;
            foreach (var c in doc.RootElement.EnumerateArray())
                if (c.TryGetProperty("Id", out var id) && id.GetString() is { } s && s.All(char.IsAsciiHexDigit))
                    yield return s;
        }
    }

    // One HTTP/1.0 GET per connection: the engine closes the pipe after its reply, so reading to the end is the
    // whole response (no keep-alive to frame). Bounded in time and size.
    private static string? DockerGet(string path)
    {
        try
        {
            using var cts = new CancellationTokenSource(DockerTimeout);
            using var pipe = new NamedPipeClientStream(".", DockerPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.ConnectAsync(cts.Token).GetAwaiter().GetResult();
            var request = Encoding.ASCII.GetBytes($"GET {path} HTTP/1.0\r\nHost: docker\r\n\r\n");
            pipe.WriteAsync(request, cts.Token).AsTask().GetAwaiter().GetResult();
            pipe.FlushAsync(cts.Token).GetAwaiter().GetResult();

            using var reply = new MemoryStream();
            var buffer = new byte[16 * 1024];
            while (true)
            {
                int n = pipe.ReadAsync(buffer, cts.Token).AsTask().GetAwaiter().GetResult();
                if (n <= 0) break;
                reply.Write(buffer, 0, n);
                if (reply.Length > MaxReply) return null;
            }
            return LinuxVm.HttpBody(reply.GetBuffer().AsSpan(0, (int)reply.Length));
        }
        catch
        {
            return null;
        }
    }
}
