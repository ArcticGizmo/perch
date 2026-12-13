using System.Text.Json;

namespace Perch.Data.Remembar;

/// <summary>Where the connection to Remembar's tray stands.</summary>
internal enum RemembarFeed
{
    /// <summary>The integration is off: nothing is connected or polled.</summary>
    Off,
    /// <summary>On, but no snapshot yet (the first connect is in flight).</summary>
    Connecting,
    /// <summary>No Remembar tray is running for this profile (installed for a release Perch, dev for a dev one).</summary>
    NotRunning,
    /// <summary>Connected: <see cref="RemembarStatus"/> is the tray's latest snapshot.</summary>
    Live,
}

/// <summary>One outstanding task, as much of it as the overlay's tooltip shows.</summary>
/// <param name="Bucket"><c>overdue</c>, <c>upcoming</c> or <c>later</c>.</param>
/// <param name="DueText">The due date as Remembar words it ("Tomorrow 3:00 pm"); null when undated.</param>
internal sealed record RemembarTask(string Title, string Bucket, bool Doing, string? DueText);

/// <summary>
/// What Remembar's strip counts: outstanding tasks per bucket (they add up to every outstanding task), plus the
/// tasks themselves in the list's order, for the tooltip.
/// </summary>
internal sealed record RemembarStatus(int Overdue, int Upcoming, int Later, int Doing, IReadOnlyList<RemembarTask> Tasks)
{
    public static readonly RemembarStatus Empty = new(0, 0, 0, 0, []);

    /// <summary>
    /// Reads one line of Remembar's <c>watch</c> stream (<c>TaskSnapshot</c>, schema 1, a public contract: a consumer
    /// ignores any type or field it doesn't know). Null for anything that isn't a snapshot (a <c>tray</c> line, an
    /// unknown type, a malformed or partial line): never throws.
    /// </summary>
    public static RemembarStatus? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "type") != "snapshot") return null;

            int overdue = 0, upcoming = 0, later = 0, doing = 0;
            if (root.TryGetProperty("counts", out var c) && c.ValueKind == JsonValueKind.Object)
            {
                overdue = Int(c, "overdue");
                upcoming = Int(c, "upcoming");
                later = Int(c, "later");
                doing = Int(c, "doing");
            }

            var tasks = new List<RemembarTask>();
            if (root.TryGetProperty("tasks", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in list.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.Object) continue;
                    // Outstanding only: a snapshot asked with --all carries done ones too, and they have no bucket.
                    if (Str(t, "bucket") is not { Length: > 0 } bucket || Str(t, "title") is not { } title) continue;
                    tasks.Add(new RemembarTask(title, bucket, Str(t, "stage") == "doing", Str(t, "dueText")));
                }
            }
            return new RemembarStatus(overdue, upcoming, later, doing, tasks);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? Math.Max(0, n) : 0;

    public bool Equals(RemembarStatus? other) =>
        other is not null && Overdue == other.Overdue && Upcoming == other.Upcoming && Later == other.Later
        && Doing == other.Doing && Tasks.SequenceEqual(other.Tasks);

    public override int GetHashCode() => HashCode.Combine(Overdue, Upcoming, Later, Doing, Tasks.Count);
}
