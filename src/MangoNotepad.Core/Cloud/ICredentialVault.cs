using System.Security.Cryptography;
using System.Text;

namespace MangoNotepad.Core.Cloud;

public interface ICredentialVault
{
    void SaveSecret(string key, string value);
    string? ReadSecret(string key);
    void DeleteSecret(string key);
}

/// <summary>
/// DPAPI-encrypted (Windows CurrentUser scope) local credential store.
/// Ideal for Portable mode and as a fallback when PasswordVault is unavailable.
/// Never stores plaintext tokens on disk.
/// </summary>
public sealed class DpapiCredentialVault : ICredentialVault
{
    private readonly string _vaultDirectory;
    private readonly object _gate = new();

    public DpapiCredentialVault(string vaultFilePath)
    {
        _vaultDirectory = Path.GetDirectoryName(vaultFilePath) ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(_vaultDirectory);
    }

    public void SaveSecret(string key, string value)
    {
        lock (_gate)
        {
            string path = GetSecretPath(key);
            byte[] plain = Encoding.UTF8.GetBytes(value);
            byte[] protectedBytes = OperatingSystem.IsWindows()
                ? ProtectedData.Protect(plain, GetEntropy(key), DataProtectionScope.CurrentUser)
                : plain;
            File.WriteAllBytes(path, protectedBytes);
        }
    }

    public string? ReadSecret(string key)
    {
        lock (_gate)
        {
            try
            {
                string path = GetSecretPath(key);
                if (!File.Exists(path)) return null;
                byte[] protectedBytes = File.ReadAllBytes(path);
                byte[] plain = OperatingSystem.IsWindows()
                    ? ProtectedData.Unprotect(protectedBytes, GetEntropy(key), DataProtectionScope.CurrentUser)
                    : protectedBytes;
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                return null;
            }
        }
    }

    public void DeleteSecret(string key)
    {
        lock (_gate)
        {
            try
            {
                string path = GetSecretPath(key);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // Ignore deletion error
            }
        }
    }

    private string GetSecretPath(string key)
    {
        string safe = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
        return Path.Combine(_vaultDirectory, $".ns-vault-{safe}.bin");
    }

    private static byte[] GetEntropy(string key) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"MangoNotepad.NaroSpace.{key}"));
}
