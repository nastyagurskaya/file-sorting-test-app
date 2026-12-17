using System.Text;

namespace Sorter;

internal sealed class RunFiles(string tempFolder)
{
    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _runTag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> _paths = [];
    private int _nextRunIndex;

    public string Tag => _runTag;

    public int Count => _paths.Count;

    public IReadOnlyList<string> Paths => _paths;

    public string CreateRunPath()
    {
        var path = Path.Combine(tempFolder, $"run-{_runTag}-{_nextRunIndex++:D5}.tmp");
        _paths.Add(path);
        return path;
    }

    public void Delete(string path)
    {
        File.Delete(path);
        _paths.Remove(path);
    }

    public void DeleteAll()
    {
        foreach (var path in _paths.ToArray())
        {
            try
            {
                File.Delete(path);
                _paths.Remove(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not delete temp file '{path}': {exception.Message}");
            }
        }
    }

    public static StreamReader OpenSequentialReader(string path, bool detectEncodingFromByteOrderMarks) =>
        new(new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                SorterBufferSizes.FileStreamBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan),
            _utf8NoBom,
            detectEncodingFromByteOrderMarks,
            SorterBufferSizes.ReaderChars);

    public static StreamWriter OpenSequentialWriter(string path) =>
        new(new FileStream(
                path,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                SorterBufferSizes.FileStreamBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan),
            _utf8NoBom,
            SorterBufferSizes.WriterChars);
}
