using Sorter.Merge;
using Sorter.Split;

namespace Sorter;

internal sealed class ExternalSorter(SorterOptions options)
{
    public async Task<SortResult> SortAsync(CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MergeFactor, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ChunkSizeBytes);

        if (options.Workers is { } workers)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers, nameof(options.Workers));
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(options.TempFolder);
        RunFiles runFiles = new(options.TempFolder);

        try
        {
            long skipped = await new SplitPhase(options, runFiles).RunAsync(cancellationToken);
            var runCount = runFiles.Count;
            MultiPassMerge merge = new(options, runFiles);
            var linesWritten = await merge.RunAsync(cancellationToken);

            return new SortResult(linesWritten, skipped, runCount, merge.MergePasses);
        }
        finally
        {
            runFiles.DeleteAll();
        }
    }
}
