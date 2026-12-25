using System.Globalization;
using Avalonia.Media;
using XBVault.Converters;
using XBVault.Services;

namespace XBVault.Tests;

public class ConvertersTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    [InlineData("true", false)]
    public void BoolInverseConverter_ConvertAndConvertBack(object? input, bool expected)
    {
        var conv = new BoolInverseConverter();
        Assert.Equal(expected, conv.Convert(input, typeof(bool), null, Inv));
        Assert.Equal(expected, conv.ConvertBack(input, typeof(bool), null, Inv));
    }

    [Theory]
    [InlineData(true, 0.35)]
    [InlineData(false, 1.0)]
    [InlineData(null, 1.0)]
    [InlineData("not-bool", 1.0)]
    public void BoolToOpacityConverter_ReturnsExpectedOpacity(object? input, double expected)
    {
        var conv = new BoolToOpacityConverter();
        Assert.Equal(expected, conv.Convert(input, typeof(double), null, Inv));
    }

    [Fact]
    public void BoolToOpacityConverter_ConvertBack_Throws()
    {
        Assert.Throws<NotImplementedException>(() =>
            new BoolToOpacityConverter().ConvertBack(1.0, typeof(bool), null, Inv));
    }

    [Fact]
    public void BoolToValueConverter_SelectsTrueOrFalseValue_AndConvertsTypes()
    {
        var conv = new BoolToValueConverter { TrueValue = "42", FalseValue = "0" };

        Assert.Equal("42", conv.Convert(true, typeof(string), null, Inv));
        Assert.Equal("0", conv.Convert(false, typeof(string), null, Inv));
        Assert.Equal("0", conv.Convert(null, typeof(string), null, Inv));

        // ChangeType conversion string -> int
        Assert.Equal(42, conv.Convert(true, typeof(int), null, Inv));

        // Unconvertible type falls back to raw value instead of throwing
        var raw = new BoolToValueConverter { TrueValue = "not-a-number" };
        Assert.Equal("not-a-number", raw.Convert(true, typeof(int), null, Inv));
    }

    [Fact]
    public void BoolToValueConverter_ConvertBack_Throws()
    {
        Assert.Throws<NotSupportedException>(() =>
            new BoolToValueConverter().ConvertBack("x", typeof(bool), null, Inv));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(50, true)]
    [InlineData(0, false)]
    [InlineData(-3, false)]
    [InlineData(null, false)]
    [InlineData("1", false)]
    public void IntToBoolConverter_PositiveOnly(object? input, bool expected)
    {
        var conv = new IntToBoolConverter();
        Assert.Equal(expected, conv.Convert(input, typeof(bool), null, Inv));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(-5, true)]
    [InlineData(null, true)]
    [InlineData("1", true)]
    public void IntToBoolInverseConverter_ZeroNegativeOrNonIntIsTrue(object? input, bool expected)
    {
        var conv = new IntToBoolInverseConverter();
        Assert.Equal(expected, conv.Convert(input, typeof(bool), null, Inv));
    }

    [Theory]
    [InlineData("hello", true)]
    [InlineData(" ", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData(123, false)]
    public void StringNotEmptyConverter_ChecksNonEmptyString(object? input, bool expected)
    {
        var conv = new StringNotEmptyConverter();
        Assert.Equal(expected, conv.Convert(input, typeof(bool), null, Inv));
    }

    [Fact]
    public void BoolToHighlightBgConverter_ReturnsHighlightOrTransparent()
    {
        var conv = new BoolToHighlightBgConverter();
        var on = conv.Convert(true, typeof(IBrush), null, Inv);
        var off = conv.Convert(false, typeof(IBrush), null, Inv);
        var nullVal = conv.Convert(null, typeof(IBrush), null, Inv);

        Assert.IsAssignableFrom<ISolidColorBrush>(on);
        Assert.NotEqual(Brushes.Transparent, on);
        Assert.Same(Brushes.Transparent, off);
        Assert.Same(Brushes.Transparent, nullVal);
    }

    [Theory]
    [InlineData(LogLevel.Trace, "#8AE234")]
    [InlineData(LogLevel.Debug, "#729FCF")]
    [InlineData(LogLevel.Info, "#EEEEEC")]
    [InlineData(LogLevel.Warn, "#FCE94F")]
    [InlineData(LogLevel.Error, "#EF2929")]
    [InlineData(LogLevel.Fatal, "#F57900")]
    public void LogLevelToBrushConverter_MapsEveryLogLevel(LogLevel level, string expectedHex)
    {
        var conv = new LogLevelToBrushConverter();
        var brush = Assert.IsType<SolidColorBrush>(conv.Convert(level, typeof(IBrush), null, Inv));
        Assert.Equal(Color.Parse(expectedHex), brush.Color);
    }

    [Fact]
    public void LogLevelToBrushConverter_NonLogLevel_ReturnsWhite()
    {
        var conv = new LogLevelToBrushConverter();
        Assert.Same(Brushes.White, conv.Convert("invalid", typeof(IBrush), null, Inv));
        Assert.Same(Brushes.White, conv.Convert(null, typeof(IBrush), null, Inv));
    }
}
