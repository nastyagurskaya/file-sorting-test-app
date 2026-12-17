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

    // Every worker holds a whole chunk, so the cap keeps default split memory independent of the core count.
    public int WorkerCount => Workers ?? Math.Min(Environment.ProcessorCount, 4);
}

internal record SortResult(long LinesWritten, long LinesSkipped, int RunCount, int MergePasses);

internal static class SorterBufferSizes
{
    // Merge reader memory scales with the number of open runs.
    public const int ReaderChars = 64 * 1024;

    // Batching records amortizes async writes across many lines.
    public const int WriterChars = 64 * 1024;

    // TextReader and TextWriter own character buffers, so file-stream buffers stay minimal.
    public const int FileStreamBytes = 1;

    // Nineteen digits plus a sign fit every long.
    public const int NumberChars = 20;
}
