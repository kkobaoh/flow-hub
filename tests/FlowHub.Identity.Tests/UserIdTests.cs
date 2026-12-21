using FlowHub.Identity.Domain;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Tests;

public class UserIdTests
{
    [Theory]
    [InlineData("setup")]
    [InlineData("　setup ")]
    [InlineData("")]
    [InlineData("　 ")]
    public void 空または初期設定専用のIDは登録できない(string input)
    {
        Assert.Throws<ArgumentException>(() => new UserId(input));
        Assert.False(UserId.TryCreate(input, out var id));
        Assert.Null(id);
    }

    [Fact]
    public void 登録できるIDなら作れる()
    {
        Assert.True(UserId.TryCreate("  Setup　", out var id));
        Assert.Equal(new UserId("Setup"), id);
        Assert.False(UserId.TryCreate(null, out _));
    }

    [Fact]
    public void 前後の空白を除き大文字と小文字を区別する()
    {
        Assert.Equal(new UserId("Setup"), new UserId("  Setup　"));
        Assert.NotEqual(new UserId("Setup"), new UserId("SETUP"));
    }
}
