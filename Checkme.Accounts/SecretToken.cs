using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Checkme.Accounts;

/// <summary>
/// Random tokens for sessions and invitations. The database holds their hash only (accounts-v1.md rule 6), so a
/// copy of the file lets nobody in.
/// </summary>
internal static class SecretToken
{
    private const int TokenBytes = 32;

    public static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));

    /// <summary>SHA-256 in hex, 64 characters.</summary>
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
