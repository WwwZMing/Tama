using System.Buffers.Binary;
using System.Security.Cryptography;
using Tama.Core.Contracts;

namespace Tama.Services.Passwords;

/// <summary>密码强度评估、随机密码生成与 TOTP。实现 <see cref="IPasswordApi"/>。</summary>
public class PasswordService : IPasswordApi
{
    public PasswordStrengthResponse Strength(string password)
    {
        var score = password.Length switch
        {
            >= 20 => 40,
            >= 12 => 25,
            >= 8 => 15,
            _ => 0,
        };

        List<string> suggestions = [];
        if (password.Length < 12) suggestions.Add("Use 12+ characters");

        bool hasUpper = false, hasLower = false, hasDigit = false, hasSpecial = false;
        foreach (var ch in password)
        {
            if (char.IsAsciiLetterUpper(ch)) hasUpper = true;
            else if (char.IsAsciiLetterLower(ch)) hasLower = true;
            else if (char.IsAsciiDigit(ch)) hasDigit = true;
            else hasSpecial = true;
        }

        if (hasUpper) score += 15; else suggestions.Add("Add uppercase letters");
        if (hasLower) score += 15; else suggestions.Add("Add lowercase letters");
        if (hasDigit) score += 15; else suggestions.Add("Add numbers");
        if (hasSpecial) score += 15; else suggestions.Add("Add special characters");
        if (new HashSet<char>(password).Count >= 10) score += 10;

        var label = score switch
        {
            >= 80 => "Strong",
            >= 50 => "Fair",
            _ => "Weak",
        };
        return new PasswordStrengthResponse(score, label, suggestions);
    }

    public PasswordGenerateResponse Generate(PasswordGenerateRequest? req)
    {
        var length = req?.Length ?? 16;
        var options = req?.Options ?? [];

        var chars = "";
        if (options.GetValueOrDefault("uppercase", true)) chars += "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        if (options.GetValueOrDefault("lowercase", true)) chars += "abcdefghijklmnopqrstuvwxyz";
        if (options.GetValueOrDefault("numbers", true)) chars += "0123456789";
        if (options.GetValueOrDefault("symbols", true)) chars += "!@#$%^&*()_+-=[]{}|;:,.<>?";

        if (string.IsNullOrEmpty(chars)) chars = "abcdefghijklmnopqrstuvwxyz";

        // .NET 8+ 内置无偏 CSPRNG 字符采样，无取模偏差且无需管理 RandomNumberGenerator 生命周期
        return new PasswordGenerateResponse(RandomNumberGenerator.GetString(chars, length));
    }

    /// <summary>
    /// RFC 6238 TOTP 当前验证码。secret 支持 otpauth://totp/… URI（可带 digits/period/algorithm
    /// 参数）或裸 Base32 密钥；algorithm 支持 SHA1/SHA256/SHA512（默认 SHA1，主流站点均为此）。
    /// </summary>
    public TotpNowResponse Totp(string secret, long? timestamp = null)
    {
        if (string.IsNullOrWhiteSpace(secret))
            throw new Tama.Core.Exceptions.TamaException("TOTP secret is empty");

        int digits = 6, period = 30;
        var algorithm = "SHA1";
        var raw = secret.Trim();

        if (raw.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(raw);
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var s = query["secret"];
            if (string.IsNullOrEmpty(s))
                throw new Tama.Core.Exceptions.TamaException("otpauth URI missing secret");
            raw = s;
            if (int.TryParse(query["digits"], out var d) && d is >= 6 and <= 10) digits = d;
            if (int.TryParse(query["period"], out var p) && p is >= 15 and <= 120) period = p;
            if (!string.IsNullOrEmpty(query["algorithm"])) algorithm = query["algorithm"]!.ToUpperInvariant();
        }

        var key = Base32Decode(raw);
        if (key.Length == 0)
            throw new Tama.Core.Exceptions.TamaException("Invalid Base32 TOTP secret");

        var now = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, now / period);

        byte[] hash = algorithm switch
        {
            "SHA256" => HMACSHA256.HashData(key, counterBytes),
            "SHA512" => HMACSHA512.HashData(key, counterBytes),
            _ => HMACSHA1.HashData(key, counterBytes),
        };

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        var code = (binary % (int)Math.Pow(10, digits)).ToString().PadLeft(digits, '0');

        var remaining = period - (int)(now % period);
        return new TotpNowResponse(code, remaining, period);
    }

    /// <summary>Base32（RFC 4648）解码：容忍空格/横线/小写，忽略 padding。</summary>
    private static byte[] Base32Decode(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = new List<bool>(input.Length * 5);
        foreach (var c in input.ToUpperInvariant())
        {
            if (c is ' ' or '-' or '=') continue;
            var idx = alphabet.IndexOf(c);
            if (idx < 0) return []; // 非法字符 → 整体无效
            for (var bit = 4; bit >= 0; bit--) bits.Add((idx & (1 << bit)) != 0);
        }
        var bytes = new byte[bits.Count / 8];
        for (var i = 0; i < bytes.Length; i++)
            for (var bit = 0; bit < 8; bit++)
                if (bits[i * 8 + bit]) bytes[i] |= (byte)(1 << (7 - bit));
        return bytes;
    }
}
