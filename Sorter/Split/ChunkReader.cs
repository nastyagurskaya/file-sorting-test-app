using System.Text;
using Shared;

namespace Sorter.Split;

internal sealed class ChunkReader(TextReader reader, long chunkSizeBytes)
{
    private readonly TextReader _reader = reader;

    public long LinesSkipped { get; private set; }

    public async Task<bool> ReadChunkAsync(List<LineRecord> chunk, CancellationToken cancellationToken)
    {
        long chunkBytes = 0;

        while (chunkBytes < chunkSizeBytes)
        {
            var line = await _reader.ReadLineAsync(cancellationToken);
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
