namespace Sorter;

internal record SorterOptions(
    string Input,
    string Output,
    string TempFolder,
    long ChunkSizeBytes,
    int? Workers = null,
    int MergeFactor = SorterOptions.DefaultMergeFactor)
{
    public const int DefaultMergeFactor = 64;
}

internal record SortResult(long LinesWritten, long LinesSkipped, int RunCount, int MergePasses);
