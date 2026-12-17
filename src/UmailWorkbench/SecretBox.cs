using System;
using System.Security.Cryptography;
using System.Text;

namespace UmailWorkbench;

/// <summary>
/// 本机密码保管箱：用 Windows DPAPI（当前用户作用域）加密。
/// 加密后的密文只有本机当前 Windows 账号能解密，换机器/换用户会解不开（此时提示重新输入）。
/// 目的是配置文件里不落明文密码。
/// </summary>
public static class SecretBox
{
    /// <summary>密文前缀，用来区分「DPAPI 密文」和旧版的明文。</summary>
    private const string Prefix = "dpapi:";

    /// <summary>是否是 DPAPI 密文。</summary>
    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>加密明文。DPAPI 不可用时退回明文，保证功能不丢。</summary>
    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        try
        {
            byte[] raw = Encoding.UTF8.GetBytes(plain);
            byte[] blob = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(blob);
        }
        catch
        {
            // 极端情况下（策略限制）退回明文，至少数据不丢
            return plain;
        }
    }

    /// <summary>解密密文。非密文按明文返回；解密失败返回空串（需重新录入）。</summary>
    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!IsProtected(stored)) return stored;
        try
        {
            string b64 = stored.Substring(Prefix.Length);
            byte[] blob = Convert.FromBase64String(b64);
            byte[] raw = ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return "";
        }
    }
}
