using System.Security.Cryptography;

namespace Styx.Infrastructure.XGridCatalog.Packages;

/// <summary>Empreinte d'un zip : SHA256 en hexadécimal minuscule.</summary>
public static class PackageHash
{
    public static string Compute(Stream content)
    {
        byte[] hash = SHA256.HashData(content);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
