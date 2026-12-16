using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Shared;

namespace Generator;

internal record GeneratorOptions(
    string Output,
    long SizeBytes,
    int? Seed,
    int? Workers = null);

internal record GenerationResult(long LinesWritten, long BytesWritten);

internal sealed class FileGenerator(GeneratorOptions options)
{
    // The 1 GB benchmarks favored 4 MB blocks; recycling bounds their memory cost.
    internal const int BlockSizeBytes = 4 * 1024 * 1024;
    private const int StreamWriterBufferChars = 1024;
    private const int MaximumNumberChars = 20;

    // Four workers beat ten in the three-run 1 GB medians for both measured block sizes.
    private const int DefaultMaxWorkers = 4;

    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] _textPool = BuildTextPool();
    private static readonly int _maximumLineBytes = MaximumNumberChars + LineRecord.Separator.Length +
        Encoding.UTF8.GetMaxByteCount(_textPool.Max(text => text.Length)) + 1;

    public async Task<GenerationResult> GenerateAsync(CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.SizeBytes);
        var workerCount = options.Workers ?? Math.Min(Environment.ProcessorCount, DefaultMaxWorkers);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount, nameof(options.Workers));

        using CancellationTokenSource linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // The semaphore caps blocks being generated at workers; the channel caps blocks held in memory at
        // workers queued plus the one being written.
        using SemaphoreSlim generationSlots = new(workerCount, workerCount);
        var channel = Channel.CreateBounded<Task<ReadOnlyMemory<byte>>>(
            new BoundedChannelOptions(workerCount)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = true,
                SingleReader = true
            });
        var freeBuffers = Channel.CreateUnbounded<byte[]>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var staging = $"{options.Output}.{Guid.NewGuid().ToString("N")[..8]}.tmp";

        var producer = ProduceBlocksAsync(channel.Writer, freeBuffers.Reader, generationSlots, linkedCancellation.Token);
        try
        {
            var result = await WriteBlocksAsync(channel.Reader, freeBuffers.Writer, staging, linkedCancellation.Token);
            await producer;
            linkedCancellation.Token.ThrowIfCancellationRequested();
            File.Move(staging, options.Output, overwrite: true);
            return result;
        }
        catch
        {
            linkedCancellation.Cancel();
            try
            {
                await producer;
            }
            catch (OperationCanceledException) when (linkedCancellation.IsCancellationRequested)
            {
            }

            // Queued blocks must finish before the semaphore they release is disposed.
            while (channel.Reader.TryRead(out var pending))
            {
                await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            throw;
        }
        finally
        {
            try
            {
                if (File.Exists(staging))
                {
                    File.Delete(staging);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not delete temp file '{staging}': {exception.Message}");
            }
        }
    }

    private static async Task<GenerationResult> WriteBlocksAsync(
        ChannelReader<Task<ReadOnlyMemory<byte>>> blocks,
        ChannelWriter<byte[]> freeBuffers,
        string path,
        CancellationToken cancellationToken)
    {
        await using FileStream output = new(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 0,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        long lines = 0;
        long bytes = 0;

        await foreach (var blockTask in blocks.ReadAllAsync(cancellationToken))
        {
            var block = await blockTask;
            await output.WriteAsync(block, cancellationToken);
            bytes += block.Length;
            lines += CountLines(block.Span);
            MemoryMarshal.TryGetArray(block, out ArraySegment<byte> segment);
            freeBuffers.TryWrite(segment.Array!);
        }

        return new GenerationResult(lines, bytes);
    }

    private async Task ProduceBlocksAsync(
        ChannelWriter<Task<ReadOnlyMemory<byte>>> writer,
        ChannelReader<byte[]> freeBuffers,
        SemaphoreSlim generationSlots,
        CancellationToken cancellationToken)
    {
        Random masterRandom = options.Seed is int seed ? new Random(seed) : new Random();
        long remaining = options.SizeBytes;

        try
        {
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!await writer.WaitToWriteAsync(cancellationToken))
                {
                    break;
                }

                await generationSlots.WaitAsync(cancellationToken);
                var budget = (int)Math.Min(BlockSizeBytes, remaining);
                var blockSeed = masterRandom.Next();
                var buffer = freeBuffers.TryRead(out var recycled)
                    ? recycled
                    : new byte[checked(BlockSizeBytes + _maximumLineBytes)];
                var block = Task.Run(() =>
                {
                    try
                    {
                        return GenerateBlock(budget, blockSeed, buffer, cancellationToken);
                    }
                    finally
                    {
                        generationSlots.Release();
                    }
                }, cancellationToken);
                // Cannot fail: this is the only writer and WaitToWriteAsync saw room, so every started block is
                // either written or drained.
                writer.TryWrite(block);
                remaining -= budget;
            }

            writer.TryComplete();
        }
        catch (Exception exception)
        {
            writer.TryComplete(exception);
            throw;
        }
    }

    internal static ReadOnlyMemory<byte> GenerateBlock(
        int budget,
        int seed,
        byte[] buffer,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        using MemoryStream stream = new(buffer, 0, buffer.Length, writable: true, publiclyVisible: true);
        stream.SetLength(0);
        stream.Position = 0;
        using (StreamWriter writer = new(stream, _utf8NoBom, StreamWriterBufferChars, leaveOpen: true) { NewLine = "\n" })
        {
            Random random = new(seed);
            long bytes = 0;

            while (bytes < budget)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = new LineRecord(NextNumber(random), _textPool[random.Next(_textPool.Length)]).ToString();
                var byteLength = Encoding.UTF8.GetByteCount(line) + 1;
                writer.WriteLine(line);
                bytes += byteLength;
            }
        }

        return new ReadOnlyMemory<byte>(buffer, 0, checked((int)stream.Length));
    }

    private static long CountLines(ReadOnlySpan<byte> block)
    {
        long lines = 0;
        foreach (var value in block)
        {
            if (value == (byte)'\n')
            {
                lines++;
            }
        }

        return lines;
    }

    // Mostly small numbers like the brief's example. About 1 in 100 gets a random length of 1-19 digits:
    // a uniform draw over the whole long range would be almost always 19 digits and never hit the int boundary.
    private static long NextNumber(Random random)
    {
        if (random.Next(100) != 0)
        {
            return random.Next(1, 100_000);
        }

        var digits = random.Next(1, 20);
        long low = 1;
        for (var i = 1; i < digits; i++)
        {
            low *= 10;
        }

        return random.NextInt64(low, digits == 19 ? long.MaxValue : low * 10);
    }

    private static string[] BuildTextPool()
    {
        string[] special =
        [
            "A", "Z", "a", "z",
            "Apple", "apple", "APPLE", "Apple pie", "Apple pie filling", "Application", "Applications",
            "Banana", "banana", "Banana split",
            "Cherry", "cherry", "Cherry 2.0", "Cherry is the best", "32. Cherry is the best",
            "Date", "date", "Date 1.1.2026",
            "Fig", "Fig 3",
            "Grape", "Grape 1.5 kg",
            "Version 1.9", "Version 1.10",
            "Item 42", "Item 042",
            "Zebra", "zebra",
            "Olive oil 0.5 l", "Olive oil 0.75 l",
            "Mango", "Mango 100%",
            "Kiwi", "kiwi 2",
            "Quince jam, 3 jars",
            "A very long text value that exists to mix line lengths in the generated file"
        ];

        string[] adjectives =
        [
            "Red", "Green", "Blue", "Yellow", "Purple", "Orange", "Silver", "Golden", "Bitter",
            "Sweet", "Sour", "Fresh", "Frozen", "Dried", "Wild", "Sunny", "Cloudy", "Quiet",
            "Loud", "Ancient", "Modern", "Hidden", "Bright", "Gentle"
        ];

        string[] nouns =
        [
            "Apple", "Banana", "Cherry", "Date", "Elderberry", "Fig", "Grape", "Honeydew", "Kiwi",
            "Lemon", "Mango", "Nectarine", "Olive", "Peach", "Quince", "Raspberry", "Strawberry",
            "Tangerine", "Walnut", "Apricot", "Blueberry", "Cranberry", "Dragonfruit", "Grapefruit",
            "Lime", "Melon", "Papaya", "Pear", "Plum", "Pomegranate", "Pumpkin", "Currant", "Coconut",
            "Almond", "Chestnut", "Hazelnut", "Pistachio", "Blackberry", "Gooseberry", "Persimmon"
        ];

        var pool = new string[special.Length + (adjectives.Length * nouns.Length)];
        special.CopyTo(pool, 0);
        var index = special.Length;

        foreach (var adjective in adjectives)
        {
            foreach (var noun in nouns)
            {
                pool[index++] = $"{adjective} {noun}";
            }
        }

        return pool;
    }
}
