using System.Runtime.InteropServices;
using System.Threading.Channels;
using Shared;

namespace Sorter.Split;

internal sealed class SplitPhase(SorterOptions options, RunFiles runFiles)
{
    // Two pending chunks smooth brief worker imbalance without buffering one chunk per worker.
    private const int ChannelCapacity = 2;

    public async Task<long> RunAsync(CancellationToken cancellationToken)
    {
        var workerCount = options.WorkerCount;
        var channel = Channel.CreateBounded<RunChunk>(
            new BoundedChannelOptions(ChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = true
            });
        var freeBuffers = Channel.CreateUnbounded<List<LineRecord>>(
            new UnboundedChannelOptions { SingleReader = true });
        var workers = new Task[workerCount];

        for (var i = 0; i < workerCount; i++)
        {
            workers[i] = Task.Run(async () =>
            {
                try
                {
                    await foreach (var chunk in channel.Reader.ReadAllAsync(cancellationToken))
                    {
                        await WriteChunkAsync(chunk.Records, chunk.Path, cancellationToken);
                        chunk.Records.Clear();
                        freeBuffers.Writer.TryWrite(chunk.Records);
                    }
                }
                catch (Exception exception)
                {
                    channel.Writer.TryComplete(exception);
                    throw;
                }
            }, cancellationToken);
        }

        try
        {
            return await ReadChunksAsync(channel.Writer, freeBuffers.Reader, cancellationToken);
        }
        finally
        {
            await Task.WhenAll(workers);
        }
    }

    private async Task<long> ReadChunksAsync(
        ChannelWriter<RunChunk> writer,
        ChannelReader<List<LineRecord>> freeBuffers,
        CancellationToken cancellationToken)
    {
        try
        {
            using var reader = RunFiles.OpenSequentialReader(options.Input, detectEncodingFromByteOrderMarks: true);
            ChunkReader chunkReader = new(reader, options.ChunkSizeBytes);
            List<LineRecord> chunk = [];

            while (await chunkReader.ReadChunkAsync(chunk, cancellationToken))
            {
                await HandOverAsync(writer, chunk, cancellationToken);
                chunk = freeBuffers.TryRead(out var recycled) ? recycled : [];
            }

            return chunkReader.LinesSkipped;
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private async Task HandOverAsync(
        ChannelWriter<RunChunk> writer,
        List<LineRecord> chunk,
        CancellationToken cancellationToken)
    {
        var path = runFiles.CreateRunPath();
        await writer.WriteAsync(new RunChunk(path, chunk), cancellationToken);
    }

    private static async Task WriteChunkAsync(List<LineRecord> chunk, string path, CancellationToken cancellationToken)
    {
        CollectionsMarshal.AsSpan(chunk).Sort(LineComparer.Instance);
        await using StreamWriter textWriter = RunFiles.OpenSequentialWriter(path);
        RecordWriter writer = new(textWriter);

        foreach (var record in chunk)
        {
            await writer.WriteAsync(record, cancellationToken);
        }

        await writer.FlushAsync(cancellationToken);
    }
}
