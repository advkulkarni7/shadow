using Shadow.Core;

namespace Shadow.Tests;

internal static class Extensions
{
    // The readable message of each violation, so assertions can compare the exact text.
    public static string[] Messages(this IEnumerable<Violation> violations) =>
        violations.Select(v => v.Message).ToArray();
}
