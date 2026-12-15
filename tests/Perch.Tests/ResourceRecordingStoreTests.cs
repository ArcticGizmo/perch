using Perch.Data.Resources;
using Xunit;

namespace Perch.Tests;

/// <summary>The saved-recordings folder: listing newest first, pruning, and deleting one from the Recordings menu.</summary>
public sealed class ResourceRecordingStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "perch-tests", "store-" + Guid.NewGuid().ToString("N"));

    public ResourceRecordingStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string Recording(string stamp)
    {
        var path = Path.Combine(_dir, $"resources-{stamp}.jsonl");
        File.WriteAllText(path, "{}\n");
        return path;
    }

    [Fact]
    public void Deleting_a_recording_removes_only_that_file()
    {
        var older = Recording("20261213-090000");
        var newer = Recording("20261214-090000");

        Assert.True(ResourceRecordingStore.Delete(older, _dir));
        Assert.False(File.Exists(older));
        Assert.Equal([newer], ResourceRecordingStore.List(_dir).Select(f => f.FullName));
        Assert.False(ResourceRecordingStore.Delete(older, _dir));   // already gone
    }

    [Fact]
    public void Delete_refuses_anything_that_isnt_a_recording_in_the_folder()
    {
        var other = Path.Combine(_dir, "settings.json");
        File.WriteAllText(other, "{}");
        Assert.False(ResourceRecordingStore.Delete(other, _dir));
        Assert.True(File.Exists(other));

        var sub = Directory.CreateDirectory(Path.Combine(_dir, "nested")).FullName;
        var nested = Path.Combine(sub, "resources-20261214-090000.jsonl");
        File.WriteAllText(nested, "{}");
        Assert.False(ResourceRecordingStore.Delete(nested, _dir));
        Assert.False(ResourceRecordingStore.Delete(Path.Combine(_dir, "nested", "..", "settings.json"), _dir));
        Assert.True(File.Exists(nested));
        Assert.True(File.Exists(other));
    }
}
