using Generator;
using Shared;
using Sorter;

namespace Tests.Integration;

[Trait("Category", "Integration")]
public class GeneratorSorterPipelineTests
{
    [Fact]
    public async Task GeneratedFileSortsToAnOrderedPermutation()
    {
        using TempWorkspace workspace = new();
        await new FileGenerator(new GeneratorOptions(workspace.Input, 32 * 1024, 42, Workers: 4)).GenerateAsync();
        var inputLines = File.ReadAllLines(workspace.Input);

        var result = await new ExternalSorter(new SorterOptions(
            workspace.Input,
            workspace.Output,
            workspace.Temp,
            ChunkSizeBytes: 2 * 1024)).SortAsync();
        var outputLines = File.ReadAllLines(workspace.Output);

        Assert.Equal(inputLines.Length, result.LinesWritten);
        Assert.Equal(inputLines.Order(StringComparer.Ordinal), outputLines.Order(StringComparer.Ordinal));
        LineRecord? previous = null;
        foreach (var line in outputLines)
        {
            Assert.True(LineRecord.TryParse(line, out var current));
            if (previous is LineRecord earlier)
            {
                Assert.True(LineComparer.Instance.Compare(earlier, current) <= 0);
            }

            previous = current;
        }
    }

    [Fact]
    public async Task CancelledSortRemovesTemporaryFilesAndPreservesExistingOutput()
    {
        using TempWorkspace workspace = new();
        Directory.CreateDirectory(workspace.Temp);
        File.WriteAllLines(workspace.Input, Enumerable.Range(1, 10_000).Select(number => $"{number}. Text {number}"));
        File.WriteAllText(workspace.Output, "existing output");
        using CancellationTokenSource cancellation = new();
        using FileSystemWatcher watcher = new(workspace.Temp, "run-*.tmp")
        {
            NotifyFilter = NotifyFilters.FileName,
            EnableRaisingEvents = true
        };
        TaskCompletionSource runCreated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Created += (_, _) =>
        {
            cancellation.Cancel();
            runCreated.TrySetResult();
        };
        ExternalSorter sorter = new(new SorterOptions(
            workspace.Input,
            workspace.Output,
            workspace.Temp,
            ChunkSizeBytes: 1,
            Workers: 1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sorter.SortAsync(cancellation.Token));
        await runCreated.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(Directory.GetFiles(workspace.Temp));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(workspace.Output)!, "output.txt.*.tmp"));
        Assert.Equal("existing output", File.ReadAllText(workspace.Output));
    }
}
