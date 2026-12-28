using System.Security.Cryptography;
using System.Text;

namespace Kairo.Core;

public static class SecurityHelper
{
    public static (string Hash, string Salt) HashPin(string pin)
    {
        byte[] saltBytes = RandomNumberGenerator.GetBytes(16);
        byte[] pinBytes = Encoding.UTF8.GetBytes(pin);
        byte[] hashBytes = Rfc2898DeriveBytes.Pbkdf2(pinBytes, saltBytes, 100_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(hashBytes), Convert.ToBase64String(saltBytes));
    }

    public static bool VerifyPin(string pin, string? storedHash, string? storedSalt)
    {
        if (string.IsNullOrEmpty(storedHash) || string.IsNullOrEmpty(storedSalt))
            return true;

        try
        {
            byte[] saltBytes = Convert.FromBase64String(storedSalt);
            byte[] expectedHash = Convert.FromBase64String(storedHash);
            byte[] pinBytes = Encoding.UTF8.GetBytes(pin);
            byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(pinBytes, saltBytes, 100_000, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsPinConfigured(AppSettings settings) =>
        !string.IsNullOrEmpty(settings.ProtectionPinHash) &&
        !string.IsNullOrEmpty(settings.ProtectionPinSalt);

    public static bool HasValidUnlockToken(string tokenPath, DateTimeOffset utcNow)
    {
        try
        {
            if (!File.Exists(tokenPath))
                return false;

            string json = File.ReadAllText(tokenPath);
            var token = System.Text.Json.JsonSerializer.Deserialize<UnlockToken>(json);
            if (token is null)
                return false;

            return utcNow >= token.IssuedUtc.AddSeconds(-5) && utcNow <= token.ExpiresUtc;
        }
        catch
        {
            return false;
        }
    }
}
