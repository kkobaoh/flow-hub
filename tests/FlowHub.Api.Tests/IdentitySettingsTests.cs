using FlowHub.Api.Composition;
using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Tests;

/// <summary>ログインと初期設定の設定の読み方のテスト。</summary>
public sealed class IdentitySettingsTests
{
    private static IConfigurationRoot Configuration(params (string Key, string Value)[] items) =>
        new ConfigurationBuilder().AddInMemoryCollection(items.Select(i => KeyValuePair.Create(i.Key, (string?)i.Value))).Build();

    [Fact]
    public void 書いていなければ既定値を使い初期設定のパスワードはいつも合わない()
    {
        var settings = new IdentitySettings(Configuration());

        Assert.Equal((5, TimeSpan.FromMinutes(15), 8), (settings.LoginFailureLimit, settings.LockDuration, settings.MinimumPasswordLength));
        Assert.Equal((TimeSpan.FromHours(8), TimeSpan.FromHours(8)), (settings.SetupIdleTimeout, settings.AdministratorIdleTimeout));
        Assert.False(settings.MatchesSetupPassword(""));
        Assert.False(settings.MatchesSetupPassword(null));
    }

    [Fact]
    public void 書いた値を読む()
    {
        var settings = new IdentitySettings(Configuration(
            ("Identity:LoginFailureLimit", "3"), ("Identity:LockDuration", "00:01:00"), ("Identity:MinimumPasswordLength", "12"),
            ("Identity:Setup:IdleTimeout", "01:00:00"), ("Identity:Administrator:IdleTimeout", "02:00:00")));

        Assert.Equal((3, TimeSpan.FromMinutes(1), 12), (settings.LoginFailureLimit, settings.LockDuration, settings.MinimumPasswordLength));
        Assert.Equal((TimeSpan.FromHours(1), TimeSpan.FromHours(2)), (settings.SetupIdleTimeout, settings.AdministratorIdleTimeout));
    }

    [Theory]
    [InlineData("Identity:LoginFailureLimit", "0")]
    [InlineData("Identity:LockDuration", "00:00:00")]
    [InlineData("Identity:MinimumPasswordLength", "-1")]
    public void 回数と時間と文字数が0以下ならどのキーかを添えて例外にする(string key, string value)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new IdentitySettings(Configuration((key, value))));

        Assert.Equal(key, error.ParamName);
    }

    [Fact]
    public void 初期設定のパスワードは設定を書き直したら次から使う()
    {
        var configuration = Configuration((IdentitySettings.SetupPasswordKey, "first"));
        var settings = new IdentitySettings(configuration);
        Assert.True(settings.MatchesSetupPassword("first"));
        Assert.False(settings.MatchesSetupPassword("First"));

        configuration[IdentitySettings.SetupPasswordKey] = "second";

        Assert.False(settings.MatchesSetupPassword("first"));
        Assert.True(settings.MatchesSetupPassword("second"));
    }
}
