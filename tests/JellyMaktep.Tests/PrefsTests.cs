using JellyMaktep.Prefs;

namespace JellyMaktep.Tests;

public sealed class PrefsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellymaktep-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Hide_filler_list_is_per_user_replaced_and_deduplicated()
    {
        var store = new PrefsStore(_folder);
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        Assert.Empty(store.Load(alice).HideFillerSeries);
        store.SetHideFiller(alice, [a, b, a, Guid.Empty]);
        Assert.Equal([a, b], new PrefsStore(_folder).Load(alice).HideFillerSeries);
        Assert.Empty(store.Load(bob).HideFillerSeries);

        store.SetHideFiller(alice, [b]);
        Assert.Equal([b], store.Load(alice).HideFillerSeries);
        store.SetHideFiller(alice, []);
        Assert.Empty(store.Load(alice).HideFillerSeries);
    }
}
