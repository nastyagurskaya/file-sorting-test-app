using System.Text;
using Generator;
using Shared;

namespace Tests.Integration;

[Trait("Category", "Integration")]
public class FileGeneratorTests
{
    [Fact]
    public async Task EveryGeneratedLineIsWellFormed()
    {
        using TempWorkspace workspace = new();
        await Generate(workspace, sizeBytes: 64 * 1024, seed: 42);

        foreach (var line in File.ReadLines(workspace.Output))
        {
            Assert.True(LineRecord.TryParse(line, out _), $"Generator produced a malformed line: {line}");
        }
    }

    [Fact]
    public async Task ReportedCountsMatchTheFileOnDisk()
    {
        using TempWorkspace workspace = new();
        var result = await Generate(workspace, sizeBytes: 64 * 1024, seed: 42);

        Assert.Equal(File.ReadLines(workspace.Output).Count(), result.LinesWritten);
        Assert.Equal(new FileInfo(workspace.Output).Length, result.BytesWritten);
    }

    [Fact]
    public async Task ReplacesExistingOutputAndRemovesStagingFile()
    {
        using TempWorkspace workspace = new();
        File.WriteAllText(workspace.Output, "existing output");

        var result = await Generate(workspace, sizeBytes: 32 * 1024, seed: 42);

        Assert.Equal(result.BytesWritten, new FileInfo(workspace.Output).Length);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(workspace.Output)!, "output.txt.*.tmp"));
    }

    [Fact]
    public async Task WritesAtLeastTheTargetWithAtMostOneLineOvershootPerBlock()
    {
        using TempWorkspace workspace = new();
        const long target = 64 * 1024;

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

    [Fact]
    public async Task SameSeedProducesIdenticalOutputAcrossWorkerCounts()
    {
        using TempWorkspace singleWorker = new();
        using TempWorkspace fourWorkers = new();

        await Generate(singleWorker, sizeBytes: 128 * 1024, seed: 42, workers: 1);
        await Generate(fourWorkers, sizeBytes: 128 * 1024, seed: 42, workers: 4);

        Assert.Equal(File.ReadAllBytes(singleWorker.Output), File.ReadAllBytes(fourWorkers.Output));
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

    [Fact]
    public async Task CancellationAfterTheFirstBlockKeepsExistingOutputAndRemovesStagingFile()
    {
        using TempWorkspace workspace = new();
        File.WriteAllText(workspace.Output, "existing output");
        var outputFolder = Path.GetDirectoryName(workspace.Output)!;
        using CancellationTokenSource cancellation = new();
        using FileSystemWatcher watcher = new(outputFolder, "output.txt.*.tmp")
        {
            NotifyFilter = NotifyFilters.Size,
            EnableRaisingEvents = true
        };
        TaskCompletionSource blockWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += (_, _) =>
        {
            cancellation.Cancel();
            blockWritten.TrySetResult();
        };
        FileGenerator generator = new(new GeneratorOptions(workspace.Output, 1L << 30, 42, Workers: 1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.GenerateAsync(cancellation.Token));
        await blockWritten.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("existing output", File.ReadAllText(workspace.Output));
        Assert.Empty(Directory.GetFiles(outputFolder, "output.txt.*.tmp"));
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
