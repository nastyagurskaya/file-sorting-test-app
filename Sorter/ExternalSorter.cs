using Sorter.Merge;
using Sorter.Split;

namespace Sorter;

internal sealed class ExternalSorter(SorterOptions options)
{
    public SortResult Sort()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MergeFactor, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ChunkSizeBytes);

        if (options.Workers is { } workers)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers, nameof(options.Workers));
        }

        Directory.CreateDirectory(options.TempFolder);
        RunFiles runFiles = new(options.TempFolder);

        try
        {
            long skipped = new SplitPhase(options, runFiles).RunAsync().GetAwaiter().GetResult();
            var runCount = runFiles.Count;
            MultiPassMerge merge = new(options, runFiles);
            var linesWritten = merge.Run();

            return new SortResult(linesWritten, skipped, runCount, merge.MergePasses);
        }
        finally
        {
            runFiles.DeleteAll();
        }
    }
}
