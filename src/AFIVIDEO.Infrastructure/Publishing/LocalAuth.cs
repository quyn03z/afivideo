using System.Net;
using System.Security.Cryptography;
using System.Text;
using AFIVIDEO.Core.Interfaces;

namespace AFIVIDEO.Infrastructure.Publishing;

/// <summary>Phần dùng chung khi liên kết tài khoản: nhận mã ủy quyền qua localhost, lưu bí mật mã hóa DPAPI.</summary>
internal static class LocalAuth
{
    /// <summary>Chờ trình duyệt chuyển về http://localhost:{port}/callback/ với đúng state; trả về mã ủy quyền.</summary>
    public static async Task<string> WaitForCodeAsync(int port, string state, string platform, CancellationToken ct)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/callback/");
        try { listener.Start(); }
        catch (HttpListenerException ex)
        {
            throw new UserException($"Không mở được cổng {port} để nhận mã ủy quyền. Hãy dán mã hoặc URL thủ công.", ex);
        }
        using var stop = ct.Register(listener.Stop);
        while (true)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            var query = context.Request.QueryString;
            var code = query["code"];
            var ok = !string.IsNullOrEmpty(code) && query["state"] == state;
            var html = ok
                ? $"<h2>✅ Đã liên kết {platform}. Bạn có thể đóng trang này và quay lại AFIVIDEO.</h2>"
                : $"<h2>❌ Không nhận được mã ủy quyền hợp lệ{(query["error_description"] is { } why ? ": " + WebUtility.HtmlEncode(why) : "")}. Hãy thử lại trong AFIVIDEO.</h2>";
            var bytes = Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>AFIVIDEO</title></head><body style=\"font-family:sans-serif;padding:40px\">{html}</body></html>");
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
            context.Response.Close();
            if (ok)
                return code!;
        }
    }

    /// <summary>Lấy giá trị "code=" trong URL; không có thì trả lại nguyên chuỗi.</summary>
    public static string ExtractCode(string codeOrUrl)
    {
        var text = codeOrUrl.Trim();
        var at = text.IndexOf("code=", StringComparison.Ordinal);
        if (at < 0)
            return text;
        var value = text[(at + 5)..];
        var end = value.IndexOfAny(['&', '#']);
        return Uri.UnescapeDataString(end < 0 ? value : value[..end]);
    }

    public static string? ReadProtected(string file)
    {
        try
        {
            return File.Exists(file)
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser))
                : null;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            return null; // Do tài khoản Windows khác lưu: coi như chưa có.
        }
    }

    public static void WriteProtected(string file, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            File.Delete(file);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }
}
