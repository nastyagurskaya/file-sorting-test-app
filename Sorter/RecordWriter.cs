using System.Globalization;
using Shared;

namespace Sorter;

internal sealed class RecordWriter(TextWriter writer)
{
    private readonly TextWriter _writer = writer;

    public void Write(LineRecord record)
    {
        Span<char> digits = stackalloc char[20];
        record.Number.TryFormat(digits, out var written, provider: CultureInfo.InvariantCulture);

        _writer.Write(digits[..written]);
        _writer.Write(LineRecord.Separator);
        _writer.Write(record.Text);
        _writer.Write('\n');
    }
}
