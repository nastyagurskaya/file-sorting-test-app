using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Shared;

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

// RunCount is what phase 1 produced; MergePasses counts the intermediate passes before the final merge.
internal record SortResult(long LinesWritten, long LinesSkipped, int RunCount, int MergePasses);

internal sealed class ExternalSorter(SorterOptions options)
{
    // Readers allocate a byte buffer plus a char buffer (~3x this), writers a char plus byte buffer (~5x), so large
    // buffers multiply by every run open during a merge.
    private const int BufferSize = 64 * 1024;
    private const int ChannelCapacity = 2;

    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Unique per instance so concurrent sorts sharing --temp don't write to each other's run files.
    private readonly string _runTag = Guid.NewGuid().ToString("N")[..8];

    private long _skipped;
    private int _mergePasses;
    private int _nextRunIndex;

    public SortResult Sort()
    {
        // A factor of 1 would merge each run into a copy of itself and never finish.
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MergeFactor, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ChunkSizeBytes);

        if (options.Workers is { } workers)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers, nameof(options.Workers));
        }

        _skipped = 0;
        _mergePasses = 0;

        Directory.CreateDirectory(options.TempFolder);
        List<string> runFiles = [];

        try
        {
            SplitAsync(runFiles).GetAwaiter().GetResult();
            var runCount = runFiles.Count;
            var lines = Merge(runFiles);

            return new SortResult(lines, _skipped, runCount, _mergePasses);
        }
        finally
        {
            DeleteTempFiles(runFiles);
        }
    }

    private async Task SplitAsync(List<string> runFiles)
    {
        var workerCount = options.Workers ?? Environment.ProcessorCount;

        var channel =
            Channel.CreateBounded<(string Path, List<LineRecord> Records)>(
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
                    await foreach (var (path, records) in channel.Reader.ReadAllAsync())
                    {
                        WriteChunk(records, path);
                        records.Clear();
                        freeBuffers.Writer.TryWrite(records);
                    }
                }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex);
                    throw;
                }
            });
        }

        try
        {
            await ReadChunksAsync(channel.Writer, freeBuffers.Reader, runFiles);
        }
        finally
        {
            await Task.WhenAll(workers);
        }
    }

    private async Task ReadChunksAsync(
        ChannelWriter<(string Path, List<LineRecord> Records)> writer,
        ChannelReader<List<LineRecord>> freeBuffers,
        List<string> runFiles)
    {
        List<LineRecord> chunk = [];
        long chunkBytes = 0;
        string? line;

        try
        {
            using var reader = OpenSequentialReader(options.Input, detectEncodingFromByteOrderMarks: true);

            while ((line = reader.ReadLine()) is not null)
            {
                if (!LineRecord.TryParse(line, out var record))
                {
                    _skipped++;
                    continue;
                }

                chunk.Add(record);
                chunkBytes += Encoding.UTF8.GetByteCount(line) + 1;

                if (chunkBytes >= options.ChunkSizeBytes)
                {
                    await HandOverAsync(writer, chunk, runFiles);
                    chunk = freeBuffers.TryRead(out var recycled) ? recycled : [];
                    chunkBytes = 0;
                }
            }

            if (chunk.Count > 0)
            {
                await HandOverAsync(writer, chunk, runFiles);
            }
        }
        finally
        {
            writer.Complete();
        }
    }

    private async Task HandOverAsync(ChannelWriter<(string Path, List<LineRecord> Records)> writer, List<LineRecord> chunk, List<string> runFiles)
    {
        var path = NextRunPath();
        runFiles.Add(path);
        await writer.WriteAsync((path, chunk));
    }

    private string NextRunPath() => Path.Combine(options.TempFolder, $"run-{_runTag}-{_nextRunIndex++:D5}.tmp");

    private void WriteChunk(List<LineRecord> chunk, string path)
    {
        // Sorts the List's own backing array via a Span instead of Array.Sort on a ToArray() copy —
        // Array.Sort needs an array, but chunk never needs to grow again here, so no copy is required.
        CollectionsMarshal.AsSpan(chunk).Sort(LineComparer.Instance);

        using StreamWriter writer = new(path, append: false, _utf8NoBom, BufferSize);

        foreach (var record in chunk)
        {
            WriteRecord(writer, record);
        }
    }

    // Runs are merged in groups of MergeFactor until few enough remain for one final merge, so open
    // file handles and read buffers stay bounded however many runs phase 1 produced.
    private long Merge(List<string> runFiles)
    {
        while (runFiles.Count > options.MergeFactor)
        {
            _mergePasses++;
            string[] passInputs = [.. runFiles];

            for (var start = 0; start < passInputs.Length; start += options.MergeFactor)
            {
                var group = passInputs[start..Math.Min(start + options.MergeFactor, passInputs.Length)];
                var merged = NextRunPath();
                runFiles.Add(merged);

                MergeFiles(group, merged);

                // Delete inputs as soon as they are merged: keeps temp at ~1x the data, and keeps
                // runFiles equal to what is on disk for Sort's cleanup.
                foreach (var input in group)
                {
                    File.Delete(input);
                    runFiles.Remove(input);
                }
            }
        }

        // Merged into a staging file beside the output and moved into place only when complete, so a failure
        // never leaves a truncated output (or a destroyed input, when both paths are the same).
        var staging = $"{options.Output}.{_runTag}.tmp";

        try
        {
            var lines = MergeFiles(runFiles, staging);
            File.Move(staging, options.Output, overwrite: true);
            return lines;
        }
        finally
        {
            DeleteTempFiles([staging]);
        }
    }

    private static long MergeFiles(IReadOnlyList<string> inputs, string outputPath)
    {
        List<StreamReader> readers = new(inputs.Count);
        PriorityQueue<(LineRecord Record, int Run), LineRecord> queue = new(inputs.Count, LineComparer.Instance);

        try
        {
            using StreamWriter writer = new(outputPath, append: false, _utf8NoBom, BufferSize);

            for (var i = 0; i < inputs.Count; i++)
            {
                readers.Add(OpenSequentialReader(inputs[i], detectEncodingFromByteOrderMarks: false));

                if (TryReadRecord(readers[i], inputs[i], out var record))
                {
                    queue.Enqueue((record, i), record);
                }
            }

            long lines = 0;

            while (queue.TryPeek(out var item, out _))
            {
                WriteRecord(writer, item.Record);
                lines++;

                if (TryReadRecord(readers[item.Run], inputs[item.Run], out var next))
                {
                    queue.DequeueEnqueue((next, item.Run), next);
                }
                else
                {
                    queue.Dequeue();
                }
            }

            return lines;
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader.Dispose();
            }
        }
    }

    // SequentialScan hints the OS to read ahead. The FileStream is unbuffered (bufferSize 1) because StreamReader
    // already buffers; the path-based StreamReader constructor sets neither.
    private static StreamReader OpenSequentialReader(string path, bool detectEncodingFromByteOrderMarks) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan),
            _utf8NoBom, detectEncodingFromByteOrderMarks, BufferSize);

    private static bool TryReadRecord(StreamReader reader, string path, out LineRecord record)
    {
        var line = reader.ReadLine();

        if (line is null)
        {
            record = default;
            return false;
        }

        if (!LineRecord.TryParse(line, out record))
        {
            throw new InvalidDataException($"Corrupt run file '{path}', cannot parse line: {line}");
        }

        return true;
    }

    // No string per record: at hundreds of millions of records that is the dominant allocation.
    // 20 chars fit any long (19 digits plus sign), so TryFormat cannot run out of room.
    private static void WriteRecord(StreamWriter writer, LineRecord record)
    {
        Span<char> digits = stackalloc char[20];
        record.Number.TryFormat(digits, out var written, provider: CultureInfo.InvariantCulture);

        writer.Write(digits[..written]);
        writer.Write(LineRecord.Separator);
        writer.Write(record.Text);
        writer.Write('\n');
    }

    private static void DeleteTempFiles(List<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not delete temp file '{path}': {exception.Message}");
            }
        }
    }
}
