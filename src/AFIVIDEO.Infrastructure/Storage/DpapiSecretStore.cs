using System.Security.Cryptography;
using System.Text;
using AFIVIDEO.Core.Interfaces;

namespace AFIVIDEO.Infrastructure.Storage;

/// <summary>Lưu API key, mã hóa theo tài khoản Windows hiện tại. Mỗi dịch vụ một file (claude.key, gemini.key).</summary>
public sealed class DpapiSecretStore(AppPaths paths, string fileName = "claude.key") : ISecretStore
{
    private string FilePath => Path.Combine(paths.Root, fileName);

    public string? Read()
    {
        try
        {
            return File.Exists(FilePath)
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser))
                : null;
        }
        catch (CryptographicException)
        {
            return null; // Key do tài khoản Windows khác lưu: coi như chưa nhập.
        }
    }

    public void Write(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            File.Delete(FilePath);
            return;
        }
        Directory.CreateDirectory(paths.Root);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
    }
}
