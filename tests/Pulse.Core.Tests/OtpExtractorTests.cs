using Pulse.Core.Otp;
using Xunit;

namespace Pulse.Core.Tests;

public sealed class OtpExtractorTests
{
    [Theory]
    [InlineData("106831321051384", "【阡视新云上海科技】您的验证码为：601910，请勿泄露于他人！", "601910")]
    [InlineData("106868659996300001", "【腾讯科技】你正在登录微信，验证码422365。转发可能导致账号被盗。", "422365")]
    [InlineData("106944031040083", "【Keep】验证码：5159，您正在使用短信验证码登录功能", "5159")]
    [InlineData("106818132824592", "【支付宝】你正在进行支付宝登录验证，验证码208326。唯一热线：95188", "208326")]
    [InlineData("Google", "G-582910 is your Google verification code.", "582910")]
    [InlineData("Auth", "Your one-time passcode is 849201. Valid for 5 minutes.", "849201")]
    [InlineData("GitHub", "482910 is your verification code", "482910")]
    [InlineData("验证码 998877", "", "998877")]
    [InlineData("[腾讯云] 验证码 A9K2M7", "验证码：A9K2M7\n来源：腾讯云", "A9K2M7")]
    [InlineData("[Linear] 验证码 X4P9-K2L8", "验证码：X4P9-K2L8\n来源：Linear", "X4P9-K2L8")]
    [InlineData("[Steam] 验证码 V8K2M", "Steam Guard code: V8K2M", "V8K2M")]
    [InlineData("[Steam] 验证码 HQTKP", "验证码：HQTKP\n来源：Steam Support <noreply@steampowered.com>", "HQTKP")]
    [InlineData("Auth", "Verification code: 1234-ABCD", "1234-ABCD")]
    [InlineData("Auth", "验证码：A12345", "A12345")]
    public void Extract_ValidOtpMessages_ReturnsExpectedCode(string title, string body, string expected)
    {
        var actual = OtpExtractor.Extract(title, body);
        Assert.Equal(expected, actual);
        Assert.True(OtpExtractor.IsValidCode(actual));
    }

    [Theory]
    [InlineData("10687336808195518@botplatform.rcs.wo.cn", "【中国人保】您已成功投保意外伤害保险，保单号为 PEAA20264403Q000F0")]
    [InlineData("10687223131600130", "【淘宝闪购】你的订单超时权益已赔付2元可叠加红包")]
    [InlineData("Deploy", "Build #12345 succeeded in 42s")]
    [InlineData("106831321051384", "普通通知，没有关键词 123456")]
    [InlineData("Security", "Verification code expires in 15min over TLS13")]
    [InlineData("[Supabase] 登录验证链接", "验证链接：[Confirm signup](https://auth.example.com/verify?code=482910&type=magiclink)\n来源：Supabase")]
    public void Extract_NonOtpMessages_ReturnsNull(string title, string body)
    {
        var actual = OtpExtractor.Extract(title, body);
        Assert.Null(actual);
    }

    [Theory]
    [InlineData("PEAA20264403Q000F0")]
    [InlineData("TLS13")]
    [InlineData("15min")]
    public void IsValidCode_RejectsNonOtpTokens(string token)
    {
        Assert.False(OtpExtractor.IsValidCode(token));
    }

    [Fact]
    public void Extract_CustomChineseRegexPatterns_ExtractsGroupOrNamedCodeOrChineseChars()
    {
        var patterns = new[]
        {
            @"取件码[：:\s]*([0-9A-Za-z-]+)",
            @"暗号[：:](?<code>[\u4e00-\u9fa5]+)",
            @"口令【([^】]+)】",
        };

        Assert.Equal(
            "396947",
            OtpExtractor.Extract("106550450012648", "【欢猫驿站】快递员提醒您，请凭取件码396947到智能柜取件", patterns));

        Assert.Equal(
            "天王盖地虎",
            OtpExtractor.Extract("系统通知", "今日暗号：天王盖地虎，请查收", patterns));

        Assert.Equal(
            "芝麻开门2026",
            OtpExtractor.Extract("活动", "输入口令【芝麻开门2026】即可领取", patterns));
    }

    [Fact]
    public void Extract_CustomPatternFullMatchAndInvalidPatternFallback()
    {
        var patterns = new[]
        {
            @"[invalid(",
            @"[\u4e00-\u9fa5]{2}\d{4}",
        };

        Assert.Equal("取件8899", OtpExtractor.Extract("通知", "请凭 取件8899 领取", patterns));
        Assert.Equal("601910", OtpExtractor.Extract("1068", "您的验证码为：601910", patterns));

        Assert.NotNull(OtpExtractor.ValidatePattern("[invalid("));
        Assert.Null(OtpExtractor.ValidatePattern(@"取件码[：:\s]*([\u4e00-\u9fa5A-Za-z0-9]+)"));
    }
}
