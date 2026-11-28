using Microsoft.Extensions.Options;

namespace MC.Erp.Common.Security;

/// <summary>JWT 配置的啟動校驗：簽名金鑰是安全根，不能讓 appsettings 裡公開的預設佔位值靜默跑起來。
/// 校驗規則集中在這裡，Identity.Checks 直接調用同一套，不重複寫。</summary>
public static class JwtOptionsValidation
{
    public const int MinSecretKeyLength = 32;
    private const string PlaceholderPrefix = "CHANGE_ME";

    public static OptionsBuilder<JwtOptions> ValidateJwtOptions(this OptionsBuilder<JwtOptions> builder)
        => builder
            .Validate(options => !string.IsNullOrWhiteSpace(options.SecretKey)
                                 && options.SecretKey.Length >= MinSecretKeyLength,
                $"Jwt:SecretKey 至少要有 {MinSecretKeyLength} 個字元（HS256 的密鑰建議 32 位元以上）")
            .Validate(options => !(options.SecretKey ?? "").StartsWith(PlaceholderPrefix, StringComparison.Ordinal),
                "Jwt:SecretKey 仍是預設佔位值；請用 dotnet user-secrets set \"Jwt:SecretKey\" \"<隨機 32+ 字元>\" 或環境變數 Jwt__SecretKey 設定")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer)
                                 && !string.IsNullOrWhiteSpace(options.Audience),
                "Jwt:Issuer / Jwt:Audience 不可為空");
}
