using Shared;
using Sorter.Merge;

namespace Tests.Unit;

[Trait("Category", "Unit")]
public class KWayMergerTests
{
    [Fact]
    public async Task MergesInterleavedRunsInOrder()
    {
        string[] runs = ["1. Apple\n4. Cherry\n", "2. Banana\n3. Date\n"];
        StringWriter output = new();

        var linesWritten = await Merge(runs, output);

        Assert.Equal(4L, linesWritten);
        Assert.Equal(["1. Apple", "2. Banana", "4. Cherry", "3. Date"], output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task SupportsEmptyRuns()
    {
        StringWriter output = new();

        var linesWritten = await Merge([string.Empty, "2. B\n", string.Empty, "1. A\n"], output);

        Assert.Equal(2L, linesWritten);
        Assert.Equal("1. A\n2. B\n", output.ToString());
    }

    [Fact]
    public async Task BreaksTextTiesByNumber()
    {
        StringWriter output = new();

        await Merge(["9. Apple\n", "1. Apple\n", "4. Apple\n"], output);

        Assert.Equal(["1. Apple", "4. Apple", "9. Apple"], output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task MergesSingleRun()
    {
        StringWriter output = new();

        var linesWritten = await Merge(["1. A\n2. B\n"], output);

        Assert.Equal(2L, linesWritten);
        Assert.Equal("1. A\n2. B\n", output.ToString());
    }

    [Fact]
    public async Task CorruptRunThrowsInvalidDataException()
    {
        StringWriter output = new();

        await Assert.ThrowsAsync<InvalidDataException>(() => Merge(["1. A\nmalformed\n"], output));
    }

    private static Task<long> Merge(IReadOnlyList<string> runs, TextWriter output)
    {
        TextReader[] readers = [.. runs.Select(run => new StringReader(run))];
        return new KWayMerger().MergeAsync(readers, output, CancellationToken.None);
    }
}
