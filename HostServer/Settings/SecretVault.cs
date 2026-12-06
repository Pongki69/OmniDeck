using System.Security.Cryptography;
using System.Text;

namespace RemoteGameStreamer.Host.Settings;

/// <summary>
/// Keeps secrets in settings.json encrypted for the signed-in Windows user (DPAPI), so copying the file to another
/// account or PC gives nothing usable. Stored as "dpapi1:" + Base64. Plain Base64 is what versions before this wrote:
/// it is still read, and <see cref="NeedsUpgrade"/> says to re-save it protected.
/// </summary>
public static class SecretVault
{
    private const string Prefix = "dpapi1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OmniDeck secret v1");

    public static string Protect(byte[] secret) =>
        Prefix + Convert.ToBase64String(ProtectedData.Protect(secret, Entropy, DataProtectionScope.CurrentUser));

    /// <summary>The secret, or null when there is none or it can't be read (another Windows user, or damaged).</summary>
    public static byte[]? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            return stored.StartsWith(Prefix, StringComparison.Ordinal)
                ? ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), Entropy, DataProtectionScope.CurrentUser)
                : Convert.FromBase64String(stored); // written by an older version
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    public static bool NeedsUpgrade(string? stored) => !string.IsNullOrEmpty(stored) && !stored.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The protected form of an older plain value, or null to keep it as it is: only when it reads back the same,
    /// so a failed migration never loses the secret.
    /// </summary>
    public static string? Upgrade(string stored)
    {
        if (!NeedsUpgrade(stored) || Unprotect(stored) is not { } plain) return null;
        try
        {
            string protectedValue = Protect(plain);
            return Unprotect(protectedValue) is { } back && back.AsSpan().SequenceEqual(plain) ? protectedValue : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
