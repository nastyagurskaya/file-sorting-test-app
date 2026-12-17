using Shared;

namespace Tests.Integration;

internal static class SortAssertions
{
    public static void AssertOrdered(string path)
    {
        LineRecord? previous = null;

        foreach (var line in File.ReadLines(path))
        {
            Assert.True(LineRecord.TryParse(line, out var current), $"Output holds a malformed line: {line}");

            if (previous is LineRecord earlier)
            {
                Assert.True(
                    LineComparer.Instance.Compare(earlier, current) <= 0,
                    $"Out of order: '{earlier.Number}. {earlier.Text}' precedes '{line}'.");
            }

            previous = current;
        }
    }

    // Same multiset of lines, so nothing was lost, duplicated or invented; ordinal sorting of both
    // sides makes the comparison independent of the order under test.
    public static void AssertSameLines(string inputPath, string outputPath)
    {
        List<string> expected = [.. File.ReadLines(inputPath)
            .Where(line => LineRecord.TryParse(line, out _))
            .Order(StringComparer.Ordinal)];

        List<string> actual = [.. File.ReadLines(outputPath).Order(StringComparer.Ordinal)];

        Assert.Equal(expected, actual);
    }
}
