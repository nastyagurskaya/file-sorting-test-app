using Shared;
using Sorter;

namespace Tests.Unit;

[Trait("Category", "Unit")]
public class RecordWriterTests
{
    [Fact]
    public async Task WritesLongMaxValueAndEmptyTextAsParseableLine()
    {
        StringWriter output = new();
        RecordWriter writer = new(output);

        await writer.WriteAsync(new LineRecord(long.MaxValue, string.Empty), CancellationToken.None);
        await writer.FlushAsync(CancellationToken.None);

        Assert.Equal($"{long.MaxValue}. \n", output.ToString());
        Assert.True(LineRecord.TryParse(output.ToString().TrimEnd('\n'), out var parsed));
        Assert.Equal(long.MaxValue, parsed.Number);
        Assert.Equal(string.Empty, parsed.Text);
    }

    [Fact]
    public async Task FlushesWithinARecordWhenTextCrossesBufferBoundary()
    {
        string text = new('x', SorterBufferSizes.WriterChars + 17);
        StringWriter output = new();
        RecordWriter writer = new(output);

        await writer.WriteAsync(new LineRecord(7, text), CancellationToken.None);
        await writer.FlushAsync(CancellationToken.None);

        var line = output.ToString().TrimEnd('\n');
        Assert.True(LineRecord.TryParse(line, out var parsed));
        Assert.Equal(7, parsed.Number);
        Assert.Equal(text, parsed.Text);
    }
}
