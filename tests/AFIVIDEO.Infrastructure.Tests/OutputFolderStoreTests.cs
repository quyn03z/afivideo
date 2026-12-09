using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Tests;

public sealed class OutputFolderStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFI out " + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Fact]
    public void Folder_IsRememberedAcrossInstances_AndCanBeCleared()
    {
        var paths = new AppPaths(_root);
        Assert.Null(new OutputFolderStore(paths).Folder);

        var folder = Path.Combine(_root, "Video của tôi");
        new OutputFolderStore(paths).Folder = folder;
        Assert.Equal(folder, new OutputFolderStore(paths).Folder); // App mở lại vẫn nhớ.

        new OutputFolderStore(paths).Folder = null;
        Assert.Null(new OutputFolderStore(paths).Folder);
    }

    [Fact]
    public void CopyInto_CreatesFolder_AndNeverOverwrites()
    {
        var video = Path.Combine(_root, "video-01.mp4");
        Directory.CreateDirectory(_root);
        File.WriteAllText(video, "a");
        var folder = Path.Combine(_root, "out", "sub");

        var first = OutputFolderStore.CopyInto(video, folder);
        var second = OutputFolderStore.CopyInto(video, folder);

        Assert.Equal(Path.Combine(folder, "video-01.mp4"), first);
        Assert.Equal(Path.Combine(folder, "video-01 (2).mp4"), second);
        Assert.True(File.Exists(video)); // Bản trong app vẫn giữ để xem lại và lên lịch đăng.
    }
}
