using System.Globalization;
using Shared;

namespace Sorter;

internal sealed class RecordWriter(TextWriter writer)
{
    private static readonly int _prefixAndNewlineLength = SorterBufferSizes.NumberChars + LineRecord.Separator.Length + 1;

    private readonly TextWriter _writer = writer;
    private readonly char[] _buffer = new char[SorterBufferSizes.WriterChars];
    private int _length;

    public async ValueTask WriteAsync(LineRecord record, CancellationToken cancellationToken)
    {
        if (_buffer.Length - _length < _prefixAndNewlineLength)
        {
            await FlushBufferAsync(cancellationToken);
        }

        AppendPrefix(record);
        await AppendTextAsync(record.Text, cancellationToken);

        if (_length == _buffer.Length)
        {
            await FlushBufferAsync(cancellationToken);
        }

        _buffer[_length++] = '\n';
    }

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        await FlushBufferAsync(cancellationToken);
        await _writer.FlushAsync(cancellationToken);
    }

    private void AppendPrefix(LineRecord record)
    {
        Span<char> digits = stackalloc char[SorterBufferSizes.NumberChars];
        record.Number.TryFormat(digits, out var written, provider: CultureInfo.InvariantCulture);
        digits[..written].CopyTo(_buffer.AsSpan(_length));
        _length += written;

        LineRecord.Separator.AsSpan().CopyTo(_buffer.AsSpan(_length));
        _length += LineRecord.Separator.Length;
    }

    private async ValueTask AppendTextAsync(string text, CancellationToken cancellationToken)
    {
        var offset = 0;

        while (offset < text.Length)
        {
            if (_length == _buffer.Length)
            {
                await FlushBufferAsync(cancellationToken);
            }

            var count = Math.Min(text.Length - offset, _buffer.Length - _length);
            AppendTextSegment(text, offset, count);
            offset += count;
        }
    }

    private void AppendTextSegment(string text, int offset, int count)
    {
        text.AsSpan(offset, count).CopyTo(_buffer.AsSpan(_length));
        _length += count;
    }

    private async ValueTask FlushBufferAsync(CancellationToken cancellationToken)
    {
        if (_length == 0)
        {
            return;
        }

        await _writer.WriteAsync(_buffer.AsMemory(0, _length), cancellationToken);
        _length = 0;
    }
}
