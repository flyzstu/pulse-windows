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
    public void Extract_NonOtpMessages_ReturnsNull(string title, string body)
    {
        var actual = OtpExtractor.Extract(title, body);
        Assert.Null(actual);
    }
}
