using Shared;

namespace Sorter.Merge;

internal static class KWayMerger
{
    public static async Task<long> MergeAsync(
        IReadOnlyList<TextReader> readers,
        TextWriter writer,
        CancellationToken cancellationToken)
    {
        PriorityQueue<(LineRecord Record, int Run), LineRecord> queue = new(readers.Count, LineComparer.Instance);
        RecordWriter recordWriter = new(writer);

        for (var i = 0; i < readers.Count; i++)
        {
            if (await ReadRecordAsync(readers[i], cancellationToken) is LineRecord record)
            {
                queue.Enqueue((record, i), record);
            }
        }

        long lines = 0;

        while (queue.TryPeek(out var item, out _))
        {
            await recordWriter.WriteAsync(item.Record, cancellationToken);
            lines++;

            if (await ReadRecordAsync(readers[item.Run], cancellationToken) is LineRecord next)
            {
                queue.DequeueEnqueue((next, item.Run), next);
            }
            else
            {
                queue.Dequeue();
            }
        }

        await recordWriter.FlushAsync(cancellationToken);
        return lines;
    }

    private static async ValueTask<LineRecord?> ReadRecordAsync(TextReader reader, CancellationToken cancellationToken)
    {
        var line = await reader.ReadLineAsync(cancellationToken);

        if (line is null)
        {
            return null;
        }

        if (!LineRecord.TryParse(line, out var record))
        {
            throw new InvalidDataException($"Corrupt run file, cannot parse line: {line}");
        }

        return record;
    }
}
