using Shared;

namespace Tests.Unit;

[Trait("Category", "Unit")]
public class SizeParserTests
{
    [Theory]
    [InlineData("1", 1L)]
    [InlineData("2KB", 2L * 1024)]
    [InlineData("3mb", 3L * 1024 * 1024)]
    [InlineData("4gB", 4L * 1024 * 1024 * 1024)]
    [InlineData(" 5MB ", 5L * 1024 * 1024)]
    public void ParsesSupportedSizes(string input, long expectedBytes)
    {
        Assert.True(SizeParser.TryParse(input, out var actualBytes));
        Assert.Equal(expectedBytes, actualBytes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("-2KB")]
    [InlineData("1XB")]
    [InlineData("garbage")]
    [InlineData("9223372036854775808")]
    [InlineData("9223372037GB")]
    public void RejectsInvalidSizes(string? input)
    {
        Assert.False(SizeParser.TryParse(input, out var bytes));
        Assert.Equal(0L, bytes);
    }
}
