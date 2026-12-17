namespace Generator;

internal record GeneratorOptions(
    string Output,
    long SizeBytes,
    int? Seed,
    int? Workers = null)
{
    // Four workers beat ten in the three-run 1 GB medians for both measured block sizes.
    public int WorkerCount => Workers ?? Math.Min(Environment.ProcessorCount, 4);
}

internal record GenerationResult(long LinesWritten, long BytesWritten);
