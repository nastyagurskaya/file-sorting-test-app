using System.Text;
using Sorter.Split;

namespace Sorter.Merge;

internal sealed class MultiPassMerge(SorterOptions options, RunFiles runFiles)
{
    private const int BufferSize = 64 * 1024;
    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public int MergePasses { get; private set; }

    public long Run()
    {
        while (runFiles.Count > options.MergeFactor)
        {
            MergePasses++;
            string[] passInputs = [.. runFiles.Paths];

            for (var start = 0; start < passInputs.Length; start += options.MergeFactor)
            {
                var group = passInputs[start..Math.Min(start + options.MergeFactor, passInputs.Length)];
                var merged = runFiles.CreateRunPath();
                MergeFiles(group, merged);

                foreach (var input in group)
                {
                    runFiles.Delete(input);
                }
            }
        }

        var staging = $"{options.Output}.{runFiles.Tag}.tmp";

        try
        {
            var lines = MergeFiles(runFiles.Paths, staging);
            File.Move(staging, options.Output, overwrite: true);
            return lines;
        }
        finally
        {
            try
            {
                File.Delete(staging);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not delete temp file '{staging}': {exception.Message}");
            }
        }
    }

    private static long MergeFiles(IReadOnlyList<string> inputs, string outputPath)
    {
        List<StreamReader> readers = new(inputs.Count);

        try
        {
            for (var i = 0; i < inputs.Count; i++)
            {
                readers.Add(OpenSequentialReader(inputs[i]));
            }

            using StreamWriter writer = new(outputPath, append: false, _utf8NoBom, BufferSize);
            return new KWayMerger().Merge(readers, writer);
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader.Dispose();
            }
        }
    }

    private static StreamReader OpenSequentialReader(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan),
            _utf8NoBom, detectEncodingFromByteOrderMarks: false, BufferSize);
}
