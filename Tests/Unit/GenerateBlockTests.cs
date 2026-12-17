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
        MemoryStream stream = new();

        var lines = BlockGenerator.GenerateBlock(stream, 4096, seed: 42);

        Assert.Equal(stream.ToArray().Count(value => value == (byte)'\n'), lines);
    }

    [Fact]
    public void MeetsBudgetWithAtMostOneLineOvershoot()
    {
        const int budget = 1024;
        var block = GenerateBlock(budget, seed: 42);
        var finalLineBytes = Encoding.UTF8.GetByteCount(SplitLines(block)[^1]) + 1;

        Assert.True(block.Length >= budget);
        Assert.InRange(block.Length - budget, 0, finalLineBytes - 1);
    }

    [Fact]
    public void SameSeedProducesTheSameBytes()
    {
        var first = GenerateBlock(4096, seed: 17);
        var second = GenerateBlock(4096, seed: 17);

        Assert.Equal(first, second);
    }

    private static byte[] GenerateBlock(int budget, int seed)
    {
        MemoryStream stream = new();
        BlockGenerator.GenerateBlock(stream, budget, seed);
        return stream.ToArray();
    }

    private static string[] SplitLines(byte[] block) =>
        Encoding.UTF8.GetString(block).Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
