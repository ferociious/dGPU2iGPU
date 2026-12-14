using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using dGPU2iGPU.Core;

namespace dGPU2iGPU.App.Auth;

/// <summary>
/// Stores the sign-in snapshot in a DPAPI-protected file (current Windows
/// user only). A missing or unreadable file loads as signed out so the free
/// tier never breaks; a failed save throws so data loss is never silent.
/// </summary>
public sealed class DpapiTokenStore : ITokenStore
{
    private readonly string _path;
    private readonly ISwitchLog _log;

    public DpapiTokenStore(string path, ISwitchLog? log = null)
    {
        _path = path;
        _log = log ?? NullSwitchLog.Instance;
    }

    public StoredAuth? Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            var protectedBytes = Convert.FromBase64String(File.ReadAllText(_path).Trim());
            var bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<StoredAuth>(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception ex)
        {
            _log.Warn($"Saved sign-in could not be read ({ex.Message}); treating as signed out.");
            return null;
        }
    }

    public void Save(StoredAuth auth)
    {
        var json = JsonSerializer.Serialize(auth);
        var protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser);
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(_path, Convert.ToBase64String(protectedBytes));
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Saved sign-in could not be deleted ({ex.Message}); it will be ignored on next start.");
        }
    }
}
