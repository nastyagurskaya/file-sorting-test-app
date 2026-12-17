using Shared;
using Sorter;

namespace Tests.Unit;

[Trait("Category", "Unit")]
public class RecordWriterTests
{
    private const int BufferChars = SorterBufferSizes.WriterChars;

    [Fact]
    public async Task WritesLongMaxValueAndEmptyTextAsParseableLine()
    {
        var output = await WriteAllAsync(new LineRecord(long.MaxValue, string.Empty));

        Assert.Equal($"{long.MaxValue}. \n", output);
        Assert.True(LineRecord.TryParse(output.TrimEnd('\n'), out var parsed));
        Assert.Equal(long.MaxValue, parsed.Number);
        Assert.Equal(string.Empty, parsed.Text);
    }

    [Fact]
    public async Task RoundTripsSeveralRecordsInOrder()
    {
        LineRecord[] records =
        [
            new(415, "Apple"),
            new(1, "32. Cherry is the best"),
            new(long.MaxValue, "Banana"),
            new(0, string.Empty),
            new(2, "Apple")
        ];

        var output = await WriteAllAsync(records);

        Assert.Equal(string.Concat(records.Select(record => $"{record}\n")), output);
        Assert.Equal(records, output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Parse));
    }

    // The first record leaves `free` chars; a 20-char long.MinValue prefix plus separator and newline needs 23,
    // so 23 fills the buffer exactly and 22 must flush before the prefix.
    [Theory]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    public async Task PrefixAtTheBufferBoundaryIsWrittenIntact(int free)
    {
        LineRecord[] records =
        [
            new(1, new string('a', BufferChars - free - 4)),
            new(long.MinValue, string.Empty),
            new(2, "b")
        ];

        var output = await WriteAllAsync(records);

        Assert.Equal(string.Concat(records.Select(record => $"{record}\n")), output);
    }

    // With 23 chars free, "1. " plus 20 text chars fills the buffer, so the newline goes after a flush.
    [Theory]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    public async Task NewlineAtTheBufferBoundaryIsWrittenIntact(int textLength)
    {
        LineRecord[] records =
        [
            new(1, new string('a', BufferChars - 27)),
            new(1, new string('b', textLength)),
            new(2, "c")
        ];

        var output = await WriteAllAsync(records);

        Assert.Equal(string.Concat(records.Select(record => $"{record}\n")), output);
    }

    [Theory]
    [InlineData(BufferChars + 17)]
    [InlineData((3 * BufferChars) + 5)]
    public async Task TextLongerThanTheBufferIsWrittenIntact(int textLength)
    {
        LineRecord[] records = [new(7, new string('x', textLength)), new(8, "after")];

        var output = await WriteAllAsync(records);

        Assert.Equal(string.Concat(records.Select(record => $"{record}\n")), output);
    }

    private static async Task<string> WriteAllAsync(params LineRecord[] records)
    {
        StringWriter output = new();
        RecordWriter writer = new(output);

        foreach (var record in records)
        {
            await writer.WriteAsync(record, CancellationToken.None);
        }

        await writer.FlushAsync(CancellationToken.None);
        return output.ToString();
    }

    private static LineRecord Parse(string line)
    {
        Assert.True(LineRecord.TryParse(line, out var record), $"Writer produced a malformed line: {line}");
        return record;
    }
}
