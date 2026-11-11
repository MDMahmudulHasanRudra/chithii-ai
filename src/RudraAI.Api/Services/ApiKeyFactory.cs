using System.Security.Cryptography;
using System.Text;

namespace RudraAI.Api.Services;

public static class ApiKeyFactory
{
    public const string Prefix = "rudra_";

    public static string Create() =>
        Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace("+", "").Replace("/", "").Replace("=", "");

    /// <summary>First 14 characters are safe to display; the rest never leaves the client.</summary>
    public static string DisplayPrefix(string key) => key.Length <= 14 ? key : key[..14];

    public static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
}
