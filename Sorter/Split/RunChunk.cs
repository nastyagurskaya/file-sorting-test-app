using Shared;

namespace Sorter.Split;

internal readonly record struct RunChunk(string Path, List<LineRecord> Records);