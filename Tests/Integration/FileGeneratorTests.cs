using System.Security.Cryptography;
using System.Text;
using Generator;
using Shared;

namespace Tests.Integration;

[Trait("Category", "Integration")]
public class FileGeneratorTests
{
    [Fact]
    public async Task ReportedCountsMatchTheFileOnDisk()
    {
        using TempWorkspace workspace = new();
        var result = await Generate(workspace, sizeBytes: 64 * 1024, seed: 42);

        Assert.Equal(File.ReadLines(workspace.Output).Count(), result.LinesWritten);
        Assert.Equal(new FileInfo(workspace.Output).Length, result.BytesWritten);
    }

    [Fact]
    public async Task ReplacesALongerExistingOutput()
    {
        using TempWorkspace workspace = new();
        File.WriteAllText(workspace.Output, new string('x', 64 * 1024));

        var result = await Generate(workspace, sizeBytes: 32 * 1024, seed: 42);

        Assert.Equal(result.BytesWritten, new FileInfo(workspace.Output).Length);
        Assert.Equal(result.LinesWritten, ReadRecords(workspace).Count);
    }

    [Fact]
    public async Task WritesAtLeastTheTargetWithAtMostOneLineOvershootPerBlock()
    {
        using TempWorkspace workspace = new();
        const long target = (2L * FileGenerator.BlockSizeBytes) + (1024 * 1024);

        var result = await Generate(workspace, target, seed: 42);

        var lines = File.ReadAllLines(workspace.Output);
        var blockCount = (target + FileGenerator.BlockSizeBytes - 1) / FileGenerator.BlockSizeBytes;
        var maximumLineBytes = lines.Max(line => Encoding.UTF8.GetByteCount(line) + 1);

        Assert.True(result.BytesWritten >= target, $"Wrote {result.BytesWritten} bytes, short of the {target} target.");
        Assert.True(result.BytesWritten - target <= blockCount * maximumLineBytes,
            $"Overshot by more than one line per block: wrote {result.BytesWritten} for target {target}.");
    }

    [Fact]
    public async Task SameSeedProducesIdenticalOutput()
    {
        using TempWorkspace first = new();
        using TempWorkspace second = new();

        await Generate(first, sizeBytes: 32 * 1024, seed: 7);
        await Generate(second, sizeBytes: 32 * 1024, seed: 7);

        Assert.Equal(File.ReadAllBytes(first.Output), File.ReadAllBytes(second.Output));
    }

    // Three blocks: one worker runs three full batches, two workers a full and a partial batch, four workers
    // one partial batch.
    [Fact]
    public async Task SameSeedProducesIdenticalOutputAcrossWorkerCounts()
    {
        const long size = (2L * FileGenerator.BlockSizeBytes) + (1024 * 1024);
        List<string> hashes = [];

        foreach (var workers in new[] { 1, 2, 4 })
        {
            using TempWorkspace workspace = new();
            await Generate(workspace, size, seed: 42, workers);
            await using var file = File.OpenRead(workspace.Output);
            hashes.Add(Convert.ToHexString(await SHA256.HashDataAsync(file)));
        }

        Assert.Single(hashes.Distinct());
    }

    [Fact]
    public async Task DifferentSeedsProduceDifferentOutput()
    {
        using TempWorkspace first = new();
        using TempWorkspace second = new();

        await Generate(first, sizeBytes: 32 * 1024, seed: 7);
        await Generate(second, sizeBytes: 32 * 1024, seed: 8);

        Assert.NotEqual(File.ReadAllBytes(first.Output), File.ReadAllBytes(second.Output));
    }

    [Fact]
    public async Task OmittedSeedProducesDifferentOutputOnEachRun()
    {
        using TempWorkspace first = new();
        using TempWorkspace second = new();

        await Generate(first, sizeBytes: 32 * 1024, seed: null);
        await Generate(second, sizeBytes: 32 * 1024, seed: null);

        Assert.NotEqual(File.ReadAllBytes(first.Output), File.ReadAllBytes(second.Output));
    }

    [Fact]
    public async Task ManyLinesShareTheSameText()
    {
        using TempWorkspace workspace = new();
        await Generate(workspace, sizeBytes: 512 * 1024, seed: 42);

        var records = ReadRecords(workspace);
        var distinctTexts = records.Select(record => record.Text).Distinct(StringComparer.Ordinal).Count();
        var mostRepeated = records.GroupBy(record => record.Text, StringComparer.Ordinal).Max(group => group.Count());

        Assert.True(distinctTexts * 5 < records.Count, $"Only {distinctTexts} distinct texts across {records.Count} lines is not enough reuse.");
        Assert.True(mostRepeated >= 5, $"The most common text appears just {mostRepeated} times.");
    }

    [Fact]
    public async Task MostNumbersStayInTheSmallRealisticRange()
    {
        using TempWorkspace workspace = new();
        await Generate(workspace, sizeBytes: 64 * 1024, seed: 42);

        var records = ReadRecords(workspace);
        var small = records.Count(record => record.Number is >= 1 and <= 99_999);

        Assert.All(records, record => Assert.True(record.Number >= 1, $"Generated a non-positive number: {record.Number}"));
        Assert.True(small * 10 >= records.Count * 9, $"Only {small} of {records.Count} numbers are in 1..99,999.");
    }

    // Every length from 1 to 19 digits, so generated data covers the int boundary and the long range,
    // not just tiny numbers plus a cluster of 19-digit ones.
    [Fact]
    public async Task ProducesNumbersOfEveryLengthUpToLong()
    {
        using TempWorkspace workspace = new();
        await Generate(workspace, sizeBytes: 512 * 1024, seed: 42);

        var lengths = ReadRecords(workspace).Select(record => record.Number.ToString().Length).ToHashSet();

        Assert.Equal(Enumerable.Range(1, 19), lengths.Order());
    }

    // The pool deliberately holds values such as "32. Cherry is the best" so generated data
    // exercises the parser's first-separator-only rule.
    [Fact]
    public async Task ProducesTextsThatThemselvesContainTheSeparator()
    {
        using TempWorkspace workspace = new();
        await Generate(workspace, sizeBytes: 512 * 1024, seed: 42);

        Assert.Contains(ReadRecords(workspace), record => record.Text.Contains(LineRecord.Separator, StringComparison.Ordinal));
    }

    // Case variants make the ordinal, case-sensitive comparison observable in generated data.
    [Fact]
    public async Task ProducesTextsThatDifferOnlyByCase()
    {
        using TempWorkspace workspace = new();
        await Generate(workspace, sizeBytes: 512 * 1024, seed: 42);

        HashSet<string> texts = [.. ReadRecords(workspace).Select(record => record.Text)];

        Assert.Contains(texts, text => text != text.ToUpperInvariant() && texts.Contains(text.ToUpperInvariant()));
    }

    [Fact]
    public async Task WritesUnixLineEndingsWithoutBom()
    {
        using TempWorkspace workspace = new();
        await Generate(workspace, sizeBytes: 32 * 1024, seed: 42);

        var bytes = File.ReadAllBytes(workspace.Output);

        Assert.False(bytes.Take(3).SequenceEqual<byte>([0xEF, 0xBB, 0xBF]), "Output starts with a UTF-8 BOM.");
        Assert.DoesNotContain((byte)'\r', bytes);
    }

    // FileSystemWatcher on macOS reports the file's creation but not its writes, so the test polls the length.
    [Fact]
    public async Task CancellationAfterTheFirstBlockLeavesNoOutputFile()
    {
        using TempWorkspace workspace = new();
        using CancellationTokenSource cancellation = new();
        FileGenerator generator = new(new GeneratorOptions(workspace.Output, 1L << 30, 42, Workers: 1));

        var generation = generator.GenerateAsync(cancellation.Token);
        while (!generation.IsCompleted && new FileInfo(workspace.Output) is not { Exists: true, Length: > 0 })
        {
            await Task.Delay(1);
        }

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generation);
        Assert.False(File.Exists(workspace.Output), "A cancelled generation left a partial output file.");
    }

    private static Task<GenerationResult> Generate(
        TempWorkspace workspace,
        long sizeBytes,
        int? seed,
        int? workers = null) =>
        new FileGenerator(new GeneratorOptions(workspace.Output, sizeBytes, seed, workers))
            .GenerateAsync();

    private static List<LineRecord> ReadRecords(TempWorkspace workspace)
    {
        List<LineRecord> records = [];

        foreach (var line in File.ReadLines(workspace.Output))
        {
            Assert.True(LineRecord.TryParse(line, out var record), $"Generator produced a malformed line: {line}");
            records.Add(record);
        }

        return records;
    }
}
