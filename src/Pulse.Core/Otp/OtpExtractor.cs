using System.Text.RegularExpressions;

namespace Pulse.Core.Otp;

/// <summary>
/// Extracts 4-8 digit SMS/email verification codes from Pulse notification text.
/// Ported directly from pulse-android's OtpExtractor.kt for identical behavior.
/// </summary>
public static partial class OtpExtractor
{
    private const string KeywordsPattern =
        @"(验证码|校验码|动态码|动态密码|确认码|安全码|登录码|短信码|随机码|激活码|口令|verification\s*code|security\s*code|passcode|one[- ]?time(?:\s*code|\s*password)?|\botp\b|\bcode\b|\bpin\b)";

    private static readonly Regex KeywordRegex = new(
        KeywordsPattern,
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AfterKeywordRegex = new(
        @"(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|短信码|随机码|激活码|口令|verification\s*code|security\s*code|passcode|one[- ]?time(?:\s*code|\s*password)?|\botp\b|\bcode\b|\bpin\b)[^\d]{0,12}(?<![\d-])(\d{4,8})(?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BeforeKeywordRegex = new(
        @"(?<![\d])(\d{4,8})(?!\d)[^\d]{0,20}(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|短信码|随机码|verification\s*code|security\s*code|passcode|\botp\b|\bcode\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StandaloneDigitsRegex = new(
        @"(?<![\d.\-/:尾])(\d{4,8})(?![\d.\-/:年月日元块分秒])",
        RegexOptions.Compiled);

    private static readonly Regex ValidCodeRegex = new(
        @"^\d{4,8}$",
        RegexOptions.Compiled);

    public static string? Extract(string? title, string? body)
    {
        var fromBody = ExtractFromText(body);
        if (fromBody is not null)
        {
            return fromBody;
        }

        return ExtractFromText(title);
    }

    public static bool IsValidCode(string? code) =>
        !string.IsNullOrEmpty(code) && ValidCodeRegex.IsMatch(code);

    private static string? ExtractFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (!KeywordRegex.IsMatch(text))
        {
            return null;
        }

        var afterMatch = AfterKeywordRegex.Match(text);
        if (afterMatch.Success && afterMatch.Groups.Count > 1)
        {
            return afterMatch.Groups[1].Value;
        }

        var beforeMatch = BeforeKeywordRegex.Match(text);
        if (beforeMatch.Success && beforeMatch.Groups.Count > 1)
        {
            return beforeMatch.Groups[1].Value;
        }

        var standaloneMatch = StandaloneDigitsRegex.Match(text);
        if (standaloneMatch.Success && standaloneMatch.Groups.Count > 1)
        {
            return standaloneMatch.Groups[1].Value;
        }

        return null;
    }
}
