using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CrdlGui.Services;

/// <summary>
/// Stores the etp_rt cookie with DPAPI, scoped to the current Windows user. A
/// cookie is a credential that logs straight into the account, so it must never
/// sit on disk in plaintext.
/// </summary>
public static class SecureStore
{
    private static string StorePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CrdlGui",
            "cookie.bin");

    public static void SaveCookie(string cookie)
    {
        try
        {
            var directory = Path.GetDirectoryName(StorePath)!;
            Directory.CreateDirectory(directory);

            if (string.IsNullOrEmpty(cookie))
            {
                if (File.Exists(StorePath)) File.Delete(StorePath);
                return;
            }

            var plain = Encoding.UTF8.GetBytes(cookie);
            var encrypted = ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(StorePath, encrypted);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // Losing the saved cookie is annoying, not fatal; the user can retype it.
        }
    }

    public static string? LoadCookie()
    {
        try
        {
            if (!File.Exists(StorePath)) return null;
            var encrypted = File.ReadAllBytes(StorePath);
            var plain = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Simple persisted settings that are not secrets.</summary>
public sealed class AppSettings
{
    public string? WvdPath { get; set; }
    public string? OutputDirectory { get; set; }
    public string VideoQuality { get; set; } = "1080p";
    public string AudioQuality { get; set; } = "192k";
    public int DelayMinutes { get; set; } = 3;
    public string Language { get; set; } = "en";

    private static string PathFile =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CrdlGui",
            "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = PathFile;
            if (!File.Exists(path)) return new AppSettings();
            var json = File.ReadAllText(path);
            return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(PathFile)!;
            Directory.CreateDirectory(directory);
            File.WriteAllText(PathFile, System.Text.Json.JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
