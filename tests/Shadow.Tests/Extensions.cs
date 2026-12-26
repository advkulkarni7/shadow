using System.Text;
using Shadow.Core;

namespace Shadow.Tests;

// Whether text fits Windows-1252, the code page of the databases' default collation, using the
// code page table that ships with .NET.
internal static class Windows1252
{
    private static readonly Encoding Strict = Create();

    private static Encoding Create()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static bool Fits(string text)
    {
        try
        {
            Strict.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }
}

internal static class Extensions
{
    // The readable message of each violation, so assertions can compare the exact text.
    public static string[] Messages(this IEnumerable<Violation> violations) =>
        violations.Select(v => v.Message).ToArray();
}
