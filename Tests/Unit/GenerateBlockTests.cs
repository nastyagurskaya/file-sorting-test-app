using System.Text;
using Generator;
using Shared;

namespace Tests.Unit;

[Trait("Category", "Unit")]
public class GenerateBlockTests
{
    [Fact]
    public void GeneratesWellFormedLines()
    {
        var lines = SplitLines(GenerateBlock(1024, seed: 42));

        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.True(LineRecord.TryParse(line, out _), $"Generated malformed line: {line}"));
    }

    [Fact]
    public void ReportsTheNumberOfLinesItWrote()
    {
        var block = GenerateBlock(4096, seed: 42);

        Assert.Equal(block.Bytes.Span.Count((byte)'\n'), block.Lines);
    }

    [Fact]
    public void MeetsBudgetWithAtMostOneLineOvershoot()
    {
        const int budget = 1024;
        var block = GenerateBlock(budget, seed: 42);
        var finalLineBytes = Encoding.UTF8.GetByteCount(SplitLines(block)[^1]) + 1;

        Assert.True(block.Bytes.Length >= budget);
        Assert.InRange(block.Bytes.Length - budget, 0, finalLineBytes - 1);
    }

    [Fact]
    public void SameSeedProducesTheSameBytes()
    {
        var first = GenerateBlock(4096, seed: 17);
        var second = GenerateBlock(4096, seed: 17);

        Assert.Equal(first.Bytes.ToArray(), second.Bytes.ToArray());
    }

    private static GeneratedBlock GenerateBlock(int budget, int seed) =>
        FileGenerator.GenerateBlock(
            budget,
            seed,
            new byte[FileGenerator.BlockSizeBytes + 1024]);

    private static string[] SplitLines(GeneratedBlock block) =>
        Encoding.UTF8.GetString(block.Bytes.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
