using Generator;
using Shared;

string? output = null;
string? size = null;
int? seed = null;
int? workers = null;
var valid = args.Length % 2 == 0;

for (var i = 0; valid && i < args.Length; i += 2)
{
    switch (args[i])
    {
        case "--output":
            output = args[i + 1];
            break;
        case "--size":
            size = args[i + 1];
            break;
        case "--seed":
            valid = int.TryParse(args[i + 1], out var parsedSeed);
            if (valid)
            {
                seed = parsedSeed;
            }
            break;
        case "--workers":
            valid = int.TryParse(args[i + 1], out var parsedWorkers) && parsedWorkers > 0;
            if (valid)
            {
                workers = parsedWorkers;
            }
            break;
        default:
            valid = false;
            break;
    }
}

if (!valid || output is null || size is null || !SizeParser.TryParse(size, out var sizeBytes))
{
    Console.Error.WriteLine("Usage: Generator --output <path> --size <bytes|10KB|100MB|2GB> [--seed <int>] [--workers <n> (default: min(cores, 4))]");
    return 1;
}

using CancellationTokenSource cancellationTokenSource = new();
ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellationTokenSource.Cancel();
};
Console.CancelKeyPress += cancelHandler;

GenerationResult result;
try
{
    result = await new FileGenerator(new GeneratorOptions(output, sizeBytes, seed, workers))
        .GenerateAsync(cancellationTokenSource.Token);
}
catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
{
    return 130;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Generation failed: {exception.Message}");
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancelHandler;
}

Console.WriteLine($"Wrote {result.LinesWritten:N0} lines, {result.BytesWritten:N0} bytes to {output}{(seed is null ? "" : $" (seed {seed})")}.");
return 0;