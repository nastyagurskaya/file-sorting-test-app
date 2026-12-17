namespace Generator;

internal record GeneratorOptions(
    string Output,
    long SizeBytes,
    int? Seed,
    int? Workers = null)
{
    // The cap keeps block memory (2 × workers × BlockSize) independent of the core count; more workers can be faster.
    public int WorkerCount => Workers ?? Math.Min(Environment.ProcessorCount, 4);
}

internal record GenerationResult(long LinesWritten, long BytesWritten);
