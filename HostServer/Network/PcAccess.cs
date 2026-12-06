using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace RemoteGameStreamer.Host.Network;

/// <summary>What a phone may learn about this PC, and its access password (stored only as a derived key).</summary>
public sealed record AccessInfo(uint DeviceId, string Name, byte[]? PasswordKey);

/// <summary>
/// The PC's permanent ID (nine digits, like 482 913 075) and its optional access password.
/// A phone that knows the password connects without the one-time PIN. The password itself never leaves
/// the phone: both sides derive the same 32-byte key from it (PBKDF2, salted with the ID), and the phone
/// sends that key inside the encrypted hello. Must match AccessKey in the phone app.
/// </summary>
public static class PcAccess
{
    public const int ProofSize = 32;
    public const int Iterations = 120_000;
    public const int MinPasswordLength = 6;

    public static uint NewDeviceId() => (uint)RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);

    /// <summary>"482 913 075".</summary>
    public static string Format(uint id)
    {
        string s = id.ToString("D9");
        return $"{s[..3]} {s[3..6]} {s[6..]}";
    }

    public static byte[] Derive(string password, uint id) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes("OmniDeck access " + id.ToString("D9")),
            Iterations, HashAlgorithmName.SHA256, ProofSize);

    public static bool Matches(byte[]? expected, ReadOnlySpan<byte> proof) =>
        expected is { Length: ProofSize } && proof.Length == ProofSize && CryptographicOperations.FixedTimeEquals(expected, proof);

    /// <summary>
    /// Home networks, link-local and VPN (Tailscale's 100.64.0.0/10) addresses. Lookups are only answered for
    /// these, so a port opened to the internet never tells strangers this PC's ID or name.
    /// </summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10
            || b[0] == 172 && b[1] is >= 16 and <= 31
            || b[0] == 192 && b[1] == 168
            || b[0] == 169 && b[1] == 254
            || b[0] == 100 && b[1] is >= 64 and <= 127;
    }
}
