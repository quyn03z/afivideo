using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Tests;

public sealed class JsonProjectRepositoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFIVIDEO kiểm thử " + Guid.NewGuid().ToString("N"));
    private readonly JsonProjectRepository _repo;
    private string DirOf(Project p) => Path.Combine(_root, "projects", p.Id.ToString("N"));

    public JsonProjectRepositoryTests() => _repo = new JsonProjectRepository(new AppPaths(_root));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public async Task SaveThenLoad_KeepsEverything()
    {
        var p = new Project { Name = "Kem chống nắng" };
        p.Product.Info = "199K";
        p.Clips.Add(new MediaClip { Path = @"D:\Quay phim\cảnh 1.mp4", Role = ClipRole.BRoll });
        p.Scripts.Add(new ScriptVariant { Text = "Mua ngay" });
        p.Render.VoiceSpeed = 1.15;
        await _repo.SaveAsync(p);

        var loaded = await _repo.LoadAsync(p.Id);

        Assert.Equal("Kem chống nắng", loaded.Name);
        Assert.Equal("199K", loaded.Product.Info);
        Assert.Equal(ClipRole.BRoll, Assert.Single(loaded.Clips).Role);
        Assert.Equal("Mua ngay", Assert.Single(loaded.Scripts).Text);
        Assert.Equal(1.15, loaded.Render.VoiceSpeed);
    }

    [Fact]
    public async Task Save_KeepsOnlyFiveBackups_AndNoTempFile()
    {
        var p = new Project();
        for (var i = 0; i < 9; i++) await _repo.SaveAsync(p);

        Assert.Equal(5, Directory.GetFiles(Path.Combine(DirOf(p), "backups")).Length);
        Assert.Empty(Directory.GetFiles(DirOf(p), "*.tmp"));
    }

    [Fact]
    public async Task List_ReportsCorruptProject_WithoutFailing()
    {
        var good = new Project { Name = "Tốt" };
        var bad = new Project();
        await _repo.SaveAsync(good);
        await _repo.SaveAsync(bad);
        await File.WriteAllTextAsync(Path.Combine(DirOf(bad), "project.json"), "{ hỏng");

        var list = await _repo.ListAsync();

        Assert.Equal(2, list.Count);
        Assert.Null(list.Single(x => x.Id == good.Id).Error);
        Assert.NotNull(list.Single(x => x.Id == bad.Id).Error);
    }

    [Fact]
    public async Task Load_RejectsNewerSchema()
    {
        var p = new Project { SchemaVersion = 99 };
        await _repo.SaveAsync(p);
        await Assert.ThrowsAsync<InvalidDataException>(() => _repo.LoadAsync(p.Id));
    }

    [Fact]
    public async Task List_IsEmpty_WhenNoDataFolder() => Assert.Empty(await _repo.ListAsync());
}
