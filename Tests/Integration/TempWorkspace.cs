namespace Tests.Integration;

internal sealed class TempWorkspace : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("file-sorting-tests-").FullName;

    public string Input => Path.Combine(_root, "input.txt");

    public string Output => Path.Combine(_root, "output.txt");

    public string Temp => Path.Combine(_root, "runs");

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
