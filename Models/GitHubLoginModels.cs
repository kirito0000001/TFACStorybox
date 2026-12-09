namespace GalExcleTools;

/// <summary>GitHub Device Flow 第一步拿到的设备码。</summary>
internal sealed record GitHubDeviceCode(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    int IntervalSeconds,
    int ExpiresInSeconds);

/// <summary>登录成功：token + 账号名（token 本身进凭据管理器）。</summary>
internal sealed record GitHubLoginResult(string Token, string Login);
