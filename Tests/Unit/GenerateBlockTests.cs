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
        var block = GenerateBlock(1024, seed: 42);
        var lines = Encoding.UTF8.GetString(block.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.True(LineRecord.TryParse(line, out _), $"Generated malformed line: {line}"));
    }

    [Fact]
    public void MeetsBudgetWithAtMostOneLineOvershoot()
    {
        const int budget = 1024;
        var block = GenerateBlock(budget, seed: 42);
        var lines = Encoding.UTF8.GetString(block.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var finalLineBytes = Encoding.UTF8.GetByteCount(lines[^1]) + 1;

        Assert.True(block.Length >= budget);
        Assert.InRange(block.Length - budget, 0, finalLineBytes - 1);
    }

    [Fact]
    public void SameSeedProducesTheSameBytes()
    {
        var first = GenerateBlock(4096, seed: 17);
        var second = GenerateBlock(4096, seed: 17);

        Assert.Equal(first.ToArray(), second.ToArray());
    }

    private static ReadOnlyMemory<byte> GenerateBlock(int budget, int seed) =>
        FileGenerator.GenerateBlock(
            budget,
            seed,
            new byte[FileGenerator.BlockSizeBytes + 1024]);
}
