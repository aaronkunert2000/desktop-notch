using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Notch.Services;

/// <summary>Anthropic-API-Key, mit Windows-DPAPI an das Benutzerkonto gebunden gespeichert (Fallback: Umgebungsvariable ANTHROPIC_API_KEY).</summary>
public static class ClaudeCredentials
{
    private static readonly string FilePath = Path.Combine(Log.Dir, "claude.dat");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Notch.Claude.v1");

    public static bool Exists =>
        File.Exists(FilePath) || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"));

    public static string? Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            var env = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
        }
        catch (Exception ex)
        {
            Log.Error("Claude-API-Key nicht lesbar", ex);
            return null;
        }
    }

    public static void Save(string key)
    {
        Directory.CreateDirectory(Log.Dir);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser));
    }

    public static void Delete()
    {
        try { if (File.Exists(FilePath)) File.Delete(FilePath); }
        catch (Exception ex) { Log.Error("Claude-API-Key nicht löschbar", ex); }
    }
}
