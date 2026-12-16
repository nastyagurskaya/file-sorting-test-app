using System.Text;
using Shared;

namespace Sorter.Split;

internal sealed class ChunkReader(TextReader reader, long chunkSizeBytes)
{
    private readonly TextReader _reader = reader;

    public long LinesSkipped { get; private set; }

    public bool ReadChunk(List<LineRecord> chunk)
    {
        long chunkBytes = 0;

        while (chunkBytes < chunkSizeBytes)
        {
            var line = _reader.ReadLine();
            if (line is null)
            {
                return chunk.Count > 0;
            }

            if (!LineRecord.TryParse(line, out var record))
            {
                LinesSkipped++;
                continue;
            }

            chunk.Add(record);
            chunkBytes += Encoding.UTF8.GetByteCount(line) + 1;
        }

        return chunk.Count > 0;
    }
}
