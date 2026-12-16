using Shared;

namespace Sorter.Merge;

internal sealed class KWayMerger
{
    public long Merge(IReadOnlyList<TextReader> readers, TextWriter writer)
    {
        PriorityQueue<(LineRecord Record, int Run), LineRecord> queue = new(readers.Count, LineComparer.Instance);
        RecordWriter recordWriter = new(writer);

        for (var i = 0; i < readers.Count; i++)
        {
            if (TryReadRecord(readers[i], out var record))
            {
                queue.Enqueue((record, i), record);
            }
        }

        long lines = 0;

        while (queue.TryPeek(out var item, out _))
        {
            recordWriter.Write(item.Record);
            lines++;

            if (TryReadRecord(readers[item.Run], out var next))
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

    private static bool TryReadRecord(TextReader reader, out LineRecord record)
    {
        var line = reader.ReadLine();

        if (line is null)
        {
            record = default;
            return false;
        }

        if (!LineRecord.TryParse(line, out record))
        {
            throw new InvalidDataException($"Corrupt run file, cannot parse line: {line}");
        }

        return true;
    }
}
