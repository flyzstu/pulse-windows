using System.Text.RegularExpressions;

namespace Pulse.Core.Otp;

/// <summary>
/// Extracts verification codes or custom regex matches (supporting Unicode/Chinese characters)
/// from Pulse notifications. Built-in rules support 4-8 digit numeric and context-bound alphanumeric codes.
/// </summary>
public static partial class OtpExtractor
{
    private static readonly TimeSpan CustomRegexTimeout = TimeSpan.FromMilliseconds(150);

    private const string KeywordsPattern =
        @"(验证码|校验码|动态码|动态密码|确认码|安全码|登录码|短信码|随机码|激活码|口令|steam\s*guard|verification\s*code|security\s*code|login\s*code|sign[- ]?in\s*code|passcode|one[- ]?time(?:\s*code|\s*password)?|\botp\b|\bcode\b|\bpin\b)";

    private static readonly Regex KeywordRegex = new(
        KeywordsPattern,
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AfterKeywordRegex = new(
        @"(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|短信码|随机码|激活码|口令|verification\s*code|security\s*code|login\s*code|sign[- ]?in\s*code|passcode|one[- ]?time(?:\s*code|\s*password)?|\botp\b|\bcode\b|\bpin\b)[^\d]{0,12}(?<![A-Za-z\d-])(\d{4,8})(?![A-Za-z\d]|-[A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BeforeKeywordRegex = new(
        @"(?<![A-Za-z\d])(\d{4,8})(?![A-Za-z\d]|-[A-Za-z0-9])[^\d]{0,20}(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|短信码|随机码|verification\s*code|security\s*code|login\s*code|sign[- ]?in\s*code|passcode|\botp\b|\bcode\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AfterKeywordAlnumRegex = new(
        @"(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|激活码|steam\s*guard(?:\s*code)?|verification\s*code|security\s*code|login\s*code|sign[- ]?in\s*code|passcode|one[- ]?time(?:\s*code|\s*password)?|\botp\b|\bcode\b)[\s:：,，为是如下\-]{0,16}(?<![A-Za-z\d/#_])([A-Za-z0-9]{3,5}-[A-Za-z0-9]{3,5}|[A-Za-z0-9]{4,10})(?![A-Za-z\d/_])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BeforeKeywordAlnumRegex = new(
        @"(?<![A-Za-z\d/#_])([A-Za-z0-9]{3,5}-[A-Za-z0-9]{3,5}|[A-Za-z0-9]{4,10})(?![A-Za-z\d/_])[^\n]{0,20}(?:验证码|校验码|安全码|登录码|steam\s*guard|verification\s*code|security\s*code|login\s*code|sign[- ]?in\s*code|passcode|\botp\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StandaloneDigitsRegex = new(
        @"(?<![A-Za-z\d.\-/:尾])(\d{4,8})(?![A-Za-z\d.\-/:年月日元块分秒])",
        RegexOptions.Compiled);

    private static readonly Regex NumericCodeRegex = new(
        @"^\d{4,8}$",
        RegexOptions.Compiled);

    private static readonly Regex AlnumShapeRegex = new(
        @"^(?:[A-Za-z0-9]{4,10}|[A-Za-z0-9]{3,5}-[A-Za-z0-9]{3,5})$",
        RegexOptions.Compiled);

    private static readonly Regex NonOtpMixedRegex = new(
        @"^(?:2fa|mfa|3ds|utf8|utf16|http2|http3|tls12|tls13|ipv4|ipv6|sha256|sha1|md5|mp4|mp3|h264|x64|x86|arm64|win10|win11|ios\d+|v\d+(?:\.\d+)+|\d+(?:st|nd|rd|th|min|mins|sec|secs|hr|hrs|h|m|s|d|mb|gb|kb|px|pt|em|rem|am|pm))$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> UpperStopwords = new(StringComparer.Ordinal)
    {
        "CODE", "CODES", "LOGIN", "SIGNIN", "EMAIL", "VERIFY", "CLICK", "HELLO",
        "THANK", "ENTER", "BELOW", "VALID", "HTTPS", "ADMIN", "ERROR", "ALERT",
        "APPLE", "GMAIL", "CLOUD", "TOKEN", "RESET", "STEAM", "GUARD", "ORDER",
        "TOTAL", "PRICE", "PHONE", "INBOX", "REPLY", "NEVER", "SHARE",
    };

    private static readonly Regex UrlStripRegex = new(
        @"https?://[^\s)\]>""]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ExplicitOtpLineRegex = new(
        @"(?:^|\n)\s*验证码[：:]\s*([A-Z0-9]{3,5}-[A-Z0-9]{3,5}|[A-Z0-9]{4,10})\s*(?:\r?\n|$)",
        RegexOptions.Compiled);

    public static string? Extract(string? title, string? body) =>
        Extract(title, body, customPatterns: null);

    public static string? Extract(string? title, string? body, IReadOnlyList<string>? customPatterns)
    {
        if (customPatterns is { Count: > 0 })
        {
            var custom = ExtractByCustomPatterns(title, body, customPatterns);
            if (custom is not null)
            {
                return custom;
            }
        }

        var isSteam = (!string.IsNullOrEmpty(title) && title.Contains("steam", StringComparison.OrdinalIgnoreCase)) ||
                      (!string.IsNullOrEmpty(body) && body.Contains("steam", StringComparison.OrdinalIgnoreCase));

        var fromBody = ExtractFromText(body, isSteam);
        if (fromBody is not null)
        {
            return fromBody;
        }

        return ExtractFromText(title, isSteam);
    }

    /// <summary>
    /// Validates a user-supplied regex pattern (Unicode/Chinese supported).
    /// Returns null if valid, otherwise an error message.
    /// </summary>
    public static string? ValidatePattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        try
        {
            _ = new Regex(pattern.Trim(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, CustomRegexTimeout);
            return null;
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
    }

    public static bool IsValidCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }
        if (NumericCodeRegex.IsMatch(code))
        {
            return true;
        }
        return IsValidAlphanumericCode(code, allowSteamFiveLetters: true);
    }

    private static string? ExtractByCustomPatterns(string? title, string? body, IReadOnlyList<string> patterns)
    {
        foreach (var raw in patterns)
        {
            var pattern = raw?.Trim();
            if (string.IsNullOrEmpty(pattern))
            {
                continue;
            }

            Regex regex;
            try
            {
                regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, CustomRegexTimeout);
            }
            catch (ArgumentException)
            {
                continue;
            }

            var fromBody = MatchWithRegex(regex, body);
            if (fromBody is not null)
            {
                return fromBody;
            }

            var fromTitle = MatchWithRegex(regex, title);
            if (fromTitle is not null)
            {
                return fromTitle;
            }
        }

        return null;
    }

    private static string? MatchWithRegex(Regex regex, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        Match match;
        try
        {
            match = regex.Match(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        if (!match.Success)
        {
            return null;
        }

        string? value = null;
        var namedCode = match.Groups["code"];
        if (namedCode.Success)
        {
            value = namedCode.Value;
        }
        else if (match.Groups.Count > 1)
        {
            for (var i = 1; i < match.Groups.Count; i++)
            {
                if (match.Groups[i].Success)
                {
                    value = match.Groups[i].Value;
                    break;
                }
            }
        }

        value ??= match.Value;
        var trimmed = value.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? ExtractFromText(string? rawText, bool isSteam)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return null;
        }

        var text = UrlStripRegex.Replace(rawText, " ");
        if (!KeywordRegex.IsMatch(text))
        {
            return null;
        }

        var explicitLine = ExplicitOtpLineRegex.Match(text);
        if (explicitLine.Success && explicitLine.Groups.Count > 1)
        {
            var cand = explicitLine.Groups[1].Value;
            if (NumericCodeRegex.IsMatch(cand) || IsValidAlphanumericCode(cand, allowSteamFiveLetters: true))
            {
                return cand;
            }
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

        foreach (Match m in AfterKeywordAlnumRegex.Matches(text))
        {
            if (m.Groups.Count > 1)
            {
                var cand = m.Groups[1].Value;
                if (IsValidAlphanumericCode(cand, allowSteamFiveLetters: isSteam))
                {
                    return cand;
                }
            }
        }

        foreach (Match m in BeforeKeywordAlnumRegex.Matches(text))
        {
            if (m.Groups.Count > 1)
            {
                var cand = m.Groups[1].Value;
                if (IsValidAlphanumericCode(cand, allowSteamFiveLetters: isSteam))
                {
                    return cand;
                }
            }
        }

        var standaloneMatch = StandaloneDigitsRegex.Match(text);
        if (standaloneMatch.Success && standaloneMatch.Groups.Count > 1)
        {
            return standaloneMatch.Groups[1].Value;
        }

        return null;
    }

    private static bool IsValidAlphanumericCode(string token, bool allowSteamFiveLetters)
    {
        if (!AlnumShapeRegex.IsMatch(token))
        {
            return false;
        }
        var stripped = token.Replace("-", "", StringComparison.Ordinal);
        if (stripped.Length is < 4 or > 10)
        {
            return false;
        }
        if (NonOtpMixedRegex.IsMatch(stripped))
        {
            return false;
        }
        if (UpperStopwords.Contains(stripped.ToUpperInvariant()))
        {
            return false;
        }

        var digits = 0;
        var uppers = 0;
        var lowers = 0;
        foreach (var ch in stripped)
        {
            if (ch is >= '0' and <= '9')
            {
                digits++;
            }
            else if (ch is >= 'A' and <= 'Z')
            {
                uppers++;
            }
            else if (ch is >= 'a' and <= 'z')
            {
                lowers++;
            }
            else
            {
                return false;
            }
        }

        if (digits == stripped.Length)
        {
            return false;
        }
        if (digits == 0)
        {
            return allowSteamFiveLetters && lowers == 0 && stripped.Length == 5 && !token.Contains('-', StringComparison.Ordinal);
        }
        if (lowers > 0 && uppers > 0 && digits == 1 && stripped.Length <= 6 &&
            stripped[0] is >= 'A' and <= 'Z' && stripped[1] is >= 'a' and <= 'z')
        {
            return false;
        }
        return (uppers + lowers) >= 1 && digits >= 1;
    }
}
