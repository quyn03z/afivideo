using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Infrastructure.Storage;

/// <summary>Đếm công thức và video đã xào (trong thư mục của app), và dọn video cũ.</summary>
public sealed class RenderLibrary(AppPaths paths, IProjectRepository projects)
{
    public async Task<IReadOnlyList<ProjectStats>> ScanAsync(CancellationToken ct)
    {
        var result = new List<ProjectStats>();
        foreach (var summary in await projects.ListAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (summary.Error is not null)
                continue;
            Project project;
            try { project = await projects.LoadAsync(summary.Id, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { continue; }

            var videos = new List<RenderedVideo>();
            var folder = paths.Renders(project.Id);
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.mp4"))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        videos.Add(new RenderedVideo(file, info.LastWriteTime, info.Length, Mp4Seconds(file)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            result.Add(new ProjectStats(project.Id, project.Name, project.Clips.Count,
                project.Scripts.Count(s => !string.IsNullOrWhiteSpace(s.Text)),
                [.. videos.OrderByDescending(v => v.CreatedAt)]));
        }
        return result;
    }

    /// <summary>Xóa hẳn video (và file thông tin .json đi kèm). File đang mở ở chỗ khác thì bỏ qua.</summary>
    public static CleanupResult Delete(IEnumerable<RenderedVideo> videos)
    {
        int deleted = 0, failed = 0;
        long bytes = 0;
        foreach (var video in videos)
        {
            try
            {
                File.Delete(video.Path);
                deleted++;
                bytes += video.Bytes;
                File.Delete(Path.ChangeExtension(video.Path, ".json"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(video.Path))
                    failed++;
            }
        }
        return new CleanupResult(deleted, bytes, failed);
    }

    /// <summary>Đọc thời lượng từ hộp mvhd của file MP4 (không cần chạy ffprobe); đọc không được thì trả về 0.</summary>
    internal static double Mp4Seconds(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[16];
            return FindMvhd(stream, 0, stream.Length, header, depth: 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static double FindMvhd(Stream stream, long start, long end, byte[] buffer, int depth)
    {
        var position = start;
        while (position + 8 <= end)
        {
            stream.Position = position;
            if (stream.Read(buffer, 0, 8) < 8)
                return 0;
            long size = BinaryPrimitives.ReadUInt32BigEndian(buffer);
            var type = Encoding.ASCII.GetString(buffer, 4, 4);
            var headerSize = 8;
            if (size == 1)
            {
                if (stream.Read(buffer, 0, 8) < 8)
                    return 0;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(buffer);
                headerSize = 16;
            }
            else if (size == 0)
                size = end - position;
            if (size < headerSize || position + size > end)
                return 0;

            if (type == "moov" && depth == 0)
                return FindMvhd(stream, position + headerSize, position + size, buffer, depth + 1);
            if (type == "mvhd" && depth == 1)
            {
                stream.Position = position + headerSize;
                var body = new byte[32];
                if (stream.Read(body, 0, body.Length) < 20)
                    return 0;
                var (scale, duration) = body[0] == 1
                    ? (BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(20)), (double)BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(24)))
                    : (BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(12)), BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16)));
                return scale > 0 ? duration / scale : 0;
            }
            position += size;
        }
        return 0;
    }
}
