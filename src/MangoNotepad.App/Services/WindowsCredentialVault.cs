using MangoNotepad.Core.Cloud;
using MangoNotepad.Core.Storage;
using Windows.Security.Credentials;

namespace MangoNotepad.App.Services;

/// <summary>
/// Uses Windows PasswordVault for installed/MSIX builds and DPAPI CurrentUser
/// encrypted vault for Portable builds so portable data stays self-contained
/// and never leaks credentials into the host Windows credential manager.
/// </summary>
public sealed class WindowsCredentialVault : ICredentialVault
{
    private const string VaultResource = "MangoNotepad.NaroSpace";
    private readonly AppPaths _paths;
    private readonly DpapiCredentialVault _dpapiFallback;

    public WindowsCredentialVault(AppPaths paths)
    {
        _paths = paths;
        _dpapiFallback = new DpapiCredentialVault(paths.CredentialVaultFile);
    }

    public void SaveSecret(string key, string value)
    {
        if (_paths.IsPortable)
        {
            _dpapiFallback.SaveSecret(key, value);
            return;
        }

        try
        {
            var vault = new PasswordVault();
            try
            {
                var existing = vault.Retrieve(VaultResource, key);
                vault.Remove(existing);
            }
            catch { }
            vault.Add(new PasswordCredential(VaultResource, key, value));
        }
        catch
        {
            _dpapiFallback.SaveSecret(key, value);
        }
    }

    public string? ReadSecret(string key)
    {
        if (_paths.IsPortable)
        {
            return _dpapiFallback.ReadSecret(key);
        }

        try
        {
            var vault = new PasswordVault();
            var cred = vault.Retrieve(VaultResource, key);
            cred.RetrievePassword();
            return cred.Password;
        }
        catch
        {
            return _dpapiFallback.ReadSecret(key);
        }
    }

    public void DeleteSecret(string key)
    {
        if (!_paths.IsPortable)
        {
            try
            {
                var vault = new PasswordVault();
                var cred = vault.Retrieve(VaultResource, key);
                vault.Remove(cred);
            }
            catch { }
        }
        _dpapiFallback.DeleteSecret(key);
    }
}
