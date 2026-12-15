using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>シリアルナンバー（docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）のテスト。</summary>
public class SerialNumberTests
{
    [Theory]
    [InlineData("DR0001", "DR", 1)]
    [InlineData("AA9999", "AA", 9999)]
    [InlineData("ZZ0000", "ZZ", 0)]
    public void 大文字のアルファベット2文字と数字4桁なら決まった形で先頭の2文字と通し番号を読める(string value, string prefix, int number)
    {
        var serial = new SerialNumber(value);

        var form = Assert.IsType<StandardSerialForm>(serial.Form);
        Assert.Equal(prefix, form.Prefix);
        Assert.Equal(number, form.Number);
        Assert.Equal(value, serial.Value);
        Assert.Equal(value, serial.ToString());
    }

    [Theory]
    [InlineData("D-1")] // これまでの ID のような形（記号と番号）
    [InlineData("dr0001")] // 小文字
    [InlineData("DR001")] // 数字が3桁
    [InlineData("DR00001")] // 数字が5桁
    [InlineData("D10001")] // 先頭がアルファベット2文字でない
    [InlineData("ＤＲ0001")] // 全角のアルファベット
    [InlineData("DR０００１")] // 全角の数字
    [InlineData(" DR0001")] // 前に空白
    public void 形が違っても受け付け決まった形でないとわかる(string value)
    {
        var serial = new SerialNumber(value);

        Assert.IsType<NonStandardSerialForm>(serial.Form);
        Assert.Equal(value, serial.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void 空のシリアルナンバーは作れない(string value)
    {
        Assert.ThrowsAny<ArgumentException>(() => new SerialNumber(value));
    }

    [Fact]
    public void 同じ文字なら同じシリアルナンバーで大文字と小文字は別のものにする()
    {
        Assert.Equal(new SerialNumber("DR0001"), new SerialNumber("DR0001"));
        Assert.NotEqual(new SerialNumber("DR0001"), new SerialNumber("dr0001"));
    }
}
