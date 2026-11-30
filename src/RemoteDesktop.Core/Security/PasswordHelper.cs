using System.Security.Cryptography;
using System.Text;

namespace RemoteDesktop.Core.Security;

public static class PasswordHelper
{
    public const int PasswordLength = 6;
    public const int SessionTokenLength = 32;

    private const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string GeneratePassword()
    {
        return string.Create(
            PasswordLength,
            PasswordAlphabet,
            static (password, alphabet) =>
            {
                for (int i = 0; i < password.Length; i++)
                {
                    password[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
                }
            });
    }

    public static bool IsValidPassword(string? password)
    {
        if (password is null || password.Length != PasswordLength)
        {
            return false;
        }

        foreach (char character in password)
        {
            if (PasswordAlphabet.IndexOf(character) < 0)
            {
                return false;
            }
        }

        return true;
    }

    public static bool VerifyPassword(string expectedPassword, string candidate)
    {
        ArgumentNullException.ThrowIfNull(expectedPassword);
        ArgumentNullException.ThrowIfNull(candidate);

        if (!IsValidPassword(expectedPassword))
        {
            throw new ArgumentException("Mật khẩu Host phải gồm 6 ký tự hợp lệ.", nameof(expectedPassword));
        }

        Span<byte> expectedBytes = stackalloc byte[PasswordLength];
        Span<byte> candidateBytes = stackalloc byte[PasswordLength];
        candidateBytes.Clear();
        Encoding.ASCII.GetBytes(expectedPassword, expectedBytes);

        bool hasValidLength = candidate.Length == PasswordLength;
        if (hasValidLength)
        {
            Encoding.ASCII.GetBytes(candidate, candidateBytes);
        }

        bool matches = CryptographicOperations.FixedTimeEquals(expectedBytes, candidateBytes);
        CryptographicOperations.ZeroMemory(expectedBytes);
        CryptographicOperations.ZeroMemory(candidateBytes);

        return hasValidLength && IsValidPassword(candidate) && matches;
    }

    public static string GenerateSessionToken()
    {
        byte[] tokenBytes = RandomNumberGenerator.GetBytes(SessionTokenLength);
        try
        {
            return Convert.ToBase64String(tokenBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tokenBytes);
        }
    }
}
