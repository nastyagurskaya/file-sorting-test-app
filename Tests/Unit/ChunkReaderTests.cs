using Shared;
using Sorter.Split;

namespace Tests.Unit;

[Trait("Category", "Unit")]
public class ChunkReaderTests
{
    [Fact]
    public async Task ChunksRespectByteBudgetBoundaries()
    {
        ChunkReader reader = new(new StringReader("1. A\n2. B\n3. C\n"), chunkSizeBytes: 6);
        List<LineRecord> first = [];
        List<LineRecord> second = [];
        List<LineRecord> third = [];

        Assert.True(await reader.ReadChunkAsync(first, CancellationToken.None));
        Assert.True(await reader.ReadChunkAsync(second, CancellationToken.None));
        Assert.False(await reader.ReadChunkAsync(third, CancellationToken.None));
        Assert.Equal(["A", "B"], first.Select(record => record.Text));
        Assert.Equal(["C"], second.Select(record => record.Text));
    }

    [Fact]
    public async Task CountsAndExcludesMalformedLines()
    {
        ChunkReader reader = new(new StringReader("bad\n1. Apple\n"), chunkSizeBytes: 1);
        List<LineRecord> chunk = [];

        Assert.True(await reader.ReadChunkAsync(chunk, CancellationToken.None));

        Assert.Equal(1L, reader.LinesSkipped);
        Assert.Equal([new LineRecord(1, "Apple")], chunk);
    }

    [Fact]
    public async Task EmptyInputProducesNoChunk()
    {
        ChunkReader reader = new(new StringReader(string.Empty), chunkSizeBytes: 1);
        List<LineRecord> chunk = [];

        Assert.False(await reader.ReadChunkAsync(chunk, CancellationToken.None));
        Assert.Empty(chunk);
        Assert.Equal(0L, reader.LinesSkipped);
    }

    [Fact]
    public async Task SingleHugeLineFormsItsOwnChunk()
    {
        var text = new string('x', 100_000);
        ChunkReader reader = new(new StringReader($"1. {text}\n"), chunkSizeBytes: 1);
        List<LineRecord> chunk = [];

        Assert.True(await reader.ReadChunkAsync(chunk, CancellationToken.None));
        Assert.Single(chunk);
        Assert.Equal(text, chunk[0].Text);
        Assert.False(await reader.ReadChunkAsync([], CancellationToken.None));
    }
}
