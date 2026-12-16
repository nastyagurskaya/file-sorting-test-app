using System.Text;
using Sorter.Split;

namespace Sorter.Merge;

internal sealed class MultiPassMerge(SorterOptions options, RunFiles runFiles)
{
    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public int MergePasses { get; private set; }

    public async Task<long> RunAsync(CancellationToken cancellationToken)
    {
        while (runFiles.Count > options.MergeFactor)
        {
            MergePasses++;
            string[] passInputs = [.. runFiles.Paths];

            for (var start = 0; start < passInputs.Length; start += options.MergeFactor)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group = passInputs[start..Math.Min(start + options.MergeFactor, passInputs.Length)];
                var merged = runFiles.CreateRunPath();
                await MergeFilesAsync(group, merged, cancellationToken);

                foreach (var input in group)
                {
                    runFiles.Delete(input);
                }
            }
        }

        var staging = $"{options.Output}.{runFiles.Tag}.tmp";

        try
        {
            var lines = await MergeFilesAsync(runFiles.Paths, staging, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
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

    private static async Task<long> MergeFilesAsync(
        IReadOnlyList<string> inputs,
        string outputPath,
        CancellationToken cancellationToken)
    {
        List<StreamReader> readers = new(inputs.Count);

        try
        {
            for (var i = 0; i < inputs.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                readers.Add(OpenSequentialReader(inputs[i]));
            }

            await using StreamWriter writer = OpenSequentialWriter(outputPath);
            return await new KWayMerger().MergeAsync(readers, writer, cancellationToken);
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
        new(new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                SorterBufferSizes.FileStreamBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan),
            _utf8NoBom,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: SorterBufferSizes.ReaderChars);

    private static StreamWriter OpenSequentialWriter(string path) =>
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
