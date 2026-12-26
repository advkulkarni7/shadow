namespace Shadow.Core;

// The contract's request rules (docs/northstar-v2.md, "Request"), written from the contract and
// never from either app's code. A request that breaks one of them must get HTTP 400.
public static class Validation
{
    public const int MaxIdLength = 48, MaxNameLength = 100;
    public const long MinSubtotalCents = 1, MaxSubtotalCents = 100_000_000;
    public static readonly string[] Tiers = ["Standard", "Gold"];

    // The first rule the request breaks, as a short reason, or null when the request is valid.
    public static string? Problem(Checkout request)
    {
        foreach (var (name, value) in new[]
        {
            ("requestId", request.RequestId), ("orderId", request.OrderId),
            ("paymentId", request.PaymentId), ("customerId", request.CustomerId)
        })
        {
            if (value is null) return $"{name} is missing";
            if (!IsId(value)) return $"{name} is not 1 to {MaxIdLength} characters of A-Z, 0-9 and hyphens";
        }
        // A name may hold any characters. Its length counts UTF-16 code units, which is what
        // string.Length counts, so an emoji outside the Basic Multilingual Plane counts as two.
        if (request.CustomerName is null) return "customerName is missing";
        if (request.CustomerName.Length is < 1 or > MaxNameLength)
            return $"customerName is not 1 to {MaxNameLength} UTF-16 code units";
        if (request.Tier is null) return "tier is missing";
        if (!Tiers.Contains(request.Tier, StringComparer.Ordinal)) return "tier is not Standard or Gold";
        if (request.SubtotalCents is not { } subtotal) return "subtotalCents is missing";
        if (subtotal < MinSubtotalCents || subtotal > MaxSubtotalCents)
            return FormattableString.Invariant($"subtotalCents is not from {MinSubtotalCents} to {MaxSubtotalCents:N0}");
        return null;
    }

    // An ID is 1 to 48 characters, each an uppercase letter A to Z, a digit 0 to 9 or a hyphen.
    public static bool IsId(string value) =>
        value.Length is >= 1 and <= MaxIdLength &&
        value.All(ch => ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-');
}
