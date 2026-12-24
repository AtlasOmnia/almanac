using System.Security.Cryptography;
using System.Text;

namespace Almanac.App.Services;

internal interface ITokenProtector
{
    byte[] Protect(byte[] clear);
    byte[] Unprotect(byte[] cipher);
}

internal sealed class DpapiTokenProtector : ITokenProtector
{
    public byte[] Protect(byte[] clear)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Sync credentials require Windows DPAPI.");
        return ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
    }
    public byte[] Unprotect(byte[] cipher)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Sync credentials require Windows DPAPI.");
        return ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
    }
}

internal sealed class SyncTokenStorage(string path, ITokenProtector protector)
{
    public bool Exists => File.Exists(path);
    public void Save(string token)
    {
        var clear = Encoding.UTF8.GetBytes(token);
        try { AtomicFile.Write(path, protector.Protect(clear)); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public string? Load()
    {
        if (!Exists) return null;
        var clear = protector.Unprotect(File.ReadAllBytes(path));
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void Delete()
    {
        // Do not fall back to a backup bearer token after explicit unpair/revocation.
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
    }
}
