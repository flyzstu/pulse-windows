namespace Pulse.Core.Api;

public abstract class PulseException : Exception
{
    protected PulseException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    public virtual string UserMessage => Message;
}

public sealed class PulseNetworkException : PulseException
{
    public PulseNetworkException(Exception innerException)
        : base("网络连接失败", innerException)
    {
    }

    public override string UserMessage => "无法连接服务器，请检查网络与服务器地址";
}

public sealed class PulseHttpException : PulseException
{
    public int Status { get; }
    public string Code { get; }
    public string? RequestId { get; }

    public PulseHttpException(int status, string code, string serverMessage, string? requestId = null)
        : base(serverMessage)
    {
        Status = status;
        Code = code;
        RequestId = requestId;
    }

    public override string UserMessage
    {
        get
        {
            var suffix = string.IsNullOrWhiteSpace(RequestId) ? "" : $"（request_id: {RequestId}）";
            if (Status == 401 || Code == "unauthorized")
            {
                return "登录已失效，请重新登录";
            }

            return Code switch
            {
                "redirect_blocked" => "服务器返回重定向，已拒绝（防止会话跨域发送）",
                "csrf_failed" => "请求被服务器拒绝（CSRF/Origin 校验失败），请确认服务器地址与实际访问地址一致",
                "invalid_transition" => "当前消息状态不允许该操作",
                "not_found" => "消息不存在或已被删除",
                _ when Status is >= 500 and <= 599 => $"服务端错误（{Code}）：{Message}{suffix}",
                _ => $"请求失败（{Code}）：{Message}{suffix}",
            };
        }
    }
}

public sealed class PulseProtocolException : PulseException
{
    public PulseProtocolException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
