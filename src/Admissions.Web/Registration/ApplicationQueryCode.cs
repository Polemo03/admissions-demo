using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace Admissions.Web.Registration;

internal static class ApplicationQueryCode
{
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private static readonly PasswordHasher<string> Hasher = new();
    private static readonly string MissingCodeHash = Hasher.HashPassword(string.Empty, Guid.NewGuid().ToString("N"));

    internal static bool Verify(string? hash, string code)
    {
        // 查無資料也執行同樣的雜湊驗證，搭配相同錯誤提示。
        var result = Hasher.VerifyHashedPassword(string.Empty, hash ?? MissingCodeHash, code);
        return hash is not null && result != PasswordVerificationResult.Failed;
    }

    internal static (string Hash, string Code) Generate()
    {
        var code = RandomNumberGenerator.GetString(Alphabet, 12);
        return (Hasher.HashPassword(string.Empty, code), code);
    }

    internal static string Format(string code) => $"{code[..4]}-{code[4..8]}-{code[8..]}";

    internal static (string Hash, string ProtectedValue) Issue(IDataProtectionProvider protection, Guid submissionKey)
    {
        var (hash, code) = Generate();
        // 雜湊供日後登入驗證；加密副本只供這次送出流程交付原碼。
        return (hash, Protector(protection, submissionKey).Protect(code));
    }

    internal static string? ReadDisplayValue(IDataProtectionProvider protection, Guid submissionKey, string protectedValue)
    {
        try
        {
            var code = Protector(protection, submissionKey).Unprotect(protectedValue);
            return code.Length == 12 ? Format(code) : null;
        }
        catch (CryptographicException)
        {
            // 無法解密時仍能顯示報名結果，但不顯示查詢碼。
            return null;
        }
    }

    private static IDataProtector Protector(IDataProtectionProvider protection, Guid submissionKey)
        => protection.CreateProtector($"Admissions.ApplicationQueryCode.v1:{submissionKey:N}");
}
