namespace Sorter.Merge;

internal sealed class MultiPassMerge(SorterOptions options, RunFiles runFiles)
{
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
                readers.Add(RunFiles.OpenSequentialReader(inputs[i], detectEncodingFromByteOrderMarks: false));
            }

            await using StreamWriter writer = RunFiles.OpenSequentialWriter(outputPath);
            return await KWayMerger.MergeAsync(readers, writer, cancellationToken);
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader.Dispose();
            }
        }
    }
}
