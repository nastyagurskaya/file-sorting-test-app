using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Shared;

namespace Sorter.Split;

internal sealed class SplitPhase(SorterOptions options, RunFiles runFiles)
{
    private const int BufferSize = 64 * 1024;
    private const int ChannelCapacity = 2;
    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<long> RunAsync()
    {
        var workerCount = options.Workers ?? Environment.ProcessorCount;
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
                    await foreach (var chunk in channel.Reader.ReadAllAsync())
                    {
                        WriteChunk(chunk.Records, chunk.Path);
                        chunk.Records.Clear();
                        freeBuffers.Writer.TryWrite(chunk.Records);
                    }
                }
                catch (Exception exception)
                {
                    channel.Writer.TryComplete(exception);
                    throw;
                }
            });
        }

        try
        {
            return await ReadChunksAsync(channel.Writer, freeBuffers.Reader);
        }
        finally
        {
            await Task.WhenAll(workers);
        }
    }

    private async Task<long> ReadChunksAsync(
        ChannelWriter<RunChunk> writer,
        ChannelReader<List<LineRecord>> freeBuffers)
    {
        try
        {
            using var reader = OpenSequentialReader(options.Input);
            ChunkReader chunkReader = new(reader, options.ChunkSizeBytes);
            List<LineRecord> chunk = [];

            while (chunkReader.ReadChunk(chunk))
            {
                await HandOverAsync(writer, chunk);
                chunk = freeBuffers.TryRead(out var recycled) ? recycled : [];
            }

            return chunkReader.LinesSkipped;
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private async Task HandOverAsync(ChannelWriter<RunChunk> writer, List<LineRecord> chunk)
    {
        var path = runFiles.CreateRunPath();
        await writer.WriteAsync(new RunChunk(path, chunk));
    }

    private static void WriteChunk(List<LineRecord> chunk, string path)
    {
        CollectionsMarshal.AsSpan(chunk).Sort(LineComparer.Instance);
        using StreamWriter textWriter = new(path, append: false, _utf8NoBom, BufferSize);
        RecordWriter writer = new(textWriter);

        foreach (var record in chunk)
        {
            writer.Write(record);
        }
    }

    private static StreamReader OpenSequentialReader(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan),
            _utf8NoBom, detectEncodingFromByteOrderMarks: true, BufferSize);
}
