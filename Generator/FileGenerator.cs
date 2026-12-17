namespace Generator;

internal sealed class FileGenerator(GeneratorOptions options)
{
    // At 4 workers on 1 GB, 4 MB blocks were about 19% faster than 1 MB for about 21 MiB more peak RSS.
    internal const int BlockSizeBytes = 4 * 1024 * 1024;

    public async Task<GenerationResult> GenerateAsync(CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.SizeBytes);
        var workers = options.WorkerCount;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers, nameof(options.Workers));

        Random masterRandom = options.Seed is int seed ? new Random(seed) : new Random();
        var blockCount = (options.SizeBytes + BlockSizeBytes - 1) / BlockSizeBytes;
        // Two buffer sets bound block memory to 2 × workers × BlockSize; a full batch runs exactly `workers` generations.
        var streamsPerSet = (int)Math.Min(workers, blockCount);
        var streamCapacity = (int)Math.Min(BlockSizeBytes, options.SizeBytes) + BlockGenerator.MaximumLineBytes;
        var writing = CreateBuffers(streamsPerSet, streamCapacity);
        var generating = CreateBuffers(streamsPerSet, streamCapacity);
        long lines = 0;
        long bytes = 0;

        FileStream output = new(
            options.Output,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 0,
            FileOptions.Asynchronous);
        var batchSize = (int)Math.Min(workers, blockCount);
        var batch = GenerateBatch(generating, firstBlock: 0, batchSize, masterRandom, cancellationToken);

        try
        {
            var nextBlock = (long)batchSize;

            while (batchSize > 0)
            {
                var lineCounts = await batch;
                (writing, generating) = (generating, writing);
                batchSize = (int)Math.Min(workers, blockCount - nextBlock);
                batch = GenerateBatch(generating, nextBlock, batchSize, masterRandom, cancellationToken);
                nextBlock += batchSize;

                for (var i = 0; i < lineCounts.Length; i++)
                {
                    await output.WriteAsync(writing[i].GetBuffer().AsMemory(0, (int)writing[i].Length), cancellationToken);
                    bytes += writing[i].Length;
                    lines += lineCounts[i];
                }
            }

            await output.DisposeAsync();
            return new GenerationResult(lines, bytes);
        }
        catch
        {
            await ((Task)batch).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await output.DisposeAsync();
            File.Delete(options.Output);
            throw;
        }
    }

    private Task<int[]> GenerateBatch(
        MemoryStream[] buffers,
        long firstBlock,
        int batchSize,
        Random masterRandom,
        CancellationToken cancellationToken)
    {
        var blocks = new Task<int>[batchSize];

        for (var i = 0; i < batchSize; i++)
        {
            var buffer = buffers[i];
            buffer.Position = 0;
            buffer.SetLength(0);
            var budget = (int)Math.Min(BlockSizeBytes, options.SizeBytes - ((firstBlock + i) * BlockSizeBytes));
            var blockSeed = masterRandom.Next();
            blocks[i] = Task.Run(() => BlockGenerator.GenerateBlock(buffer, budget, blockSeed, cancellationToken), cancellationToken);
        }

        return Task.WhenAll(blocks);
    }

    private static MemoryStream[] CreateBuffers(int count, int capacity)
    {
        var buffers = new MemoryStream[count];

        for (var i = 0; i < count; i++)
        {
            buffers[i] = new MemoryStream(capacity);
        }

        return buffers;
    }
}
