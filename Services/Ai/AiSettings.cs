using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PcVerim.Services.Ai;

/// <summary>
/// Asistan ayarları. API anahtarı Windows DPAPI ile bu kullanıcıya özel şifrelenip
/// %LOCALAPPDATA%\PcVerim\settings.json içinde tutulur; düz metin olarak diske yazılmaz.
/// </summary>
public sealed class AiSettings
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcVerim");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PcVerim.ai.v1");

    public string? EncryptedKey { get; set; }
    public string AboutMe { get; set; } = "";

    /// <summary>"cli" (Claude Code aboneliği) ya da "api" (API anahtarı). Boşsa: CLI varsa o.</summary>
    public string? Backend { get; set; }

    public static AiSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AiSettings>(File.ReadAllText(FilePath)) ?? new AiSettings();
        }
        catch { }
        return new AiSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void SetApiKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            EncryptedKey = null;
            return;
        }
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser);
        EncryptedKey = Convert.ToBase64String(bytes);
    }

    /// <summary>Kayıtlı anahtar; yoksa ANTHROPIC_API_KEY ortam değişkeni.</summary>
    public string? GetApiKey()
    {
        if (!string.IsNullOrEmpty(EncryptedKey))
        {
            try
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(EncryptedKey), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                // başka kullanıcıda/bilgisayarda şifrelenmiş; yok say
            }
        }
        var env = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        return string.IsNullOrWhiteSpace(env) ? null : env;
    }

    public string KeySource =>
        !string.IsNullOrEmpty(EncryptedKey) ? "kayıtlı" :
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")) ? "ortam değişkeni" : "yok";
}
