using System.Text.Json;

namespace Shadow.Core;

// One request as a scenario lists it. A null field was left out of the request, which the
// contract treats as missing. RequestId names the step, so every scenario request has one.
// Fault is not sent: it tells Shadow to make something fail on both sides for this request.
public sealed record Checkout(string RequestId, string? OrderId, string? CustomerId,
    string? PaymentId, string? Tier, long? SubtotalCents, string? CustomerName)
{
    public string? Fault { get; init; }
}

// The faults a scenario can set up for one request. Shadow injects them on both sides.
public static class Fault
{
    // Writing this request's payment fails: legacy's Tickets row, modern's Captures row.
    public const string PaymentWriteFails = "payment-write-fails";

    public static readonly string[] All = [PaymentWriteFails];
}

// What the contract expects a request to be, worked out before either reply is judged.
// Invalid requests and conflicts are rejected: they must be refused and write nothing. A failed
// request is a new order whose payment cannot be written: it must get a 5xx and write nothing.
public static class RequestKind
{
    public const string New = "New", Retry = "Retry", Invalid = "Invalid", Conflict = "Conflict", Failed = "Failed";

    public static bool IsRejected(string kind) => kind is Invalid or Conflict;
}

// CustomerName is held exactly as stored. Record equality compares it ordinally, code unit by code unit.
public sealed record Order(string OrderId, string CustomerId, string PaymentReference, string Tier,
    long SubtotalCents, long DiscountCents, string CustomerName);
public sealed record Capture(string PaymentId, string OrderId, long Cents);

public sealed record State(Order[] Orders, Capture[] Captures)
{
    public static State Empty => new([], []);

    public static State From(IEnumerable<Order> orders, IEnumerable<Capture> captures) =>
        new(orders.OrderBy(x => x.OrderId, StringComparer.Ordinal).ToArray(),
            captures.OrderBy(x => x.PaymentId, StringComparer.Ordinal)
                .ThenBy(x => x.OrderId, StringComparer.Ordinal)
                .ThenBy(x => x.Cents).ToArray());

    public bool Equivalent(State other) =>
        Orders.SequenceEqual(other.Orders) && Captures.SequenceEqual(other.Captures);

    public long TotalCents => Captures.Sum(x => x.Cents);
}

public sealed record ChangedKey(string Table, string Key, string Operation, long Version,
    string? PreviousOwner, string? CurrentOwner);
// What came back over HTTP for one request. Status 0 means no response arrived, and
// TransportError says why. Receipt is the parsed body, or JSON null when the body is empty
// or not valid JSON. It is never default(JsonElement), which throws as soon as it is read.
public sealed record Reply(int Status, string Body, JsonElement Receipt, string? TransportError)
{
    private static readonly JsonElement JsonNull = JsonSerializer.SerializeToElement<object?>(null);

    public static Reply Received(int status, string body)
    {
        TryParse(body, out var receipt);
        return new Reply(status, body, receipt, null);
    }

    public static Reply Lost(string error) => new(0, "", JsonNull, error);

    internal static bool TryParse(string body, out JsonElement value)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            value = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            value = JsonNull;
            return false;
        }
    }
}

public sealed record Observation(int Status, string Body, JsonElement Receipt, string? TransportError,
    State State, long StartVersion, long EndVersion, ChangedKey[] ChangedKeys);
public sealed record Allocation(string OrderId, long Expected, long Legacy, long Modern);

public static class Side
{
    public const string Legacy = "Legacy", Modern = "Modern";
}

// Stable IDs for the contract's rules. Each violation names exactly one.
public static class RuleId
{
    public const string
        CaptureOwner = "CAPTURE_OWNER", CaptureCount = "CAPTURE_COUNT", CaptureAmount = "CAPTURE_AMOUNT",
        OrderState = "ORDER_STATE", ReceiptContract = "RECEIPT_CONTRACT", ReceiptMetadata = "RECEIPT_METADATA",
        HttpStatus = "HTTP_STATUS", RetryWrote = "RETRY_WROTE", UnexpectedChange = "UNEXPECTED_CHANGE",
        UnexpectedCapture = "UNEXPECTED_CAPTURE", RejectedWrote = "REJECTED_WROTE", PartialWrite = "PARTIAL_WRITE";

    // Rules about what happened at one step: the reply it got and the writes it made. They never
    // carry over to the next step, so a match there is a new occurrence and always New.
    // Every other rule describes ledger state, which can persist.
    public static readonly string[] Events =
        [HttpStatus, ReceiptContract, ReceiptMetadata, RetryWrote, RejectedWrote, PartialWrite, UnexpectedChange];
}

// One contract violation on one side. Key is the business key (an order or payment ID) and
// Field names what was compared. Expected and Actual are null when a value is absent.
// Orders lists every order the violation touches.
public sealed record Violation(string Side, string Rule, string Key, string Field, string? Expected, string? Actual,
    string Message, string[] Orders)
{
    public const string New = "New", Persisting = "Persisting";

    // Identifies the same problem across steps. It leaves out the expected and actual values,
    // so a defect whose amount changes from step to step stays one issue.
    public string Fingerprint => $"{Side}|{Rule}|{Key}|{Field}";

    // New unless the previous step on the same side had a violation with this fingerprint and
    // the rule describes ledger state. Event rules are always New.
    public string Persistence { get; init; } = New;
}

// What a step is, judged from both sides' violations and how complete the evidence is.
public static class StepClass
{
    public const string
        Passed = "Passed", MigrationRegression = "MigrationRegression", LegacyDefectFixed = "LegacyDefectFixed",
        SharedViolation = "SharedViolation", NeedsReview = "NeedsReview", Inconclusive = "Inconclusive";

    public static readonly string[] All =
        [Passed, MigrationRegression, LegacyDefectFixed, SharedViolation, NeedsReview, Inconclusive];
}

// Kind is the request's kind under the contract (RequestKind).
// ReceiptsMatch is null when either reply was lost, so the receipts could not be compared. For a
// rejected or failed request it compares the statuses alone, because those bodies are not judged:
// equal codes, or for a failed request any two 5xx codes.
// LegacyReplied and ModernReplied are false when that side's reply never arrived.
// The MissingRows arrays list rows a new order should have written that are absent after a
// lost reply. Their absence proves nothing, so they are not violations.
public sealed record Assessment(string Kind, bool? ReceiptsMatch, bool StateMatches, Allocation[] ByOrder,
    bool LegacyReplied, bool ModernReplied, Violation[] LegacyViolations, Violation[] ModernViolations,
    string[] LegacyMissingRows, string[] ModernMissingRows)
{
    public string Classification => Classifier.Classify(this);
    public string Verdict => Classifier.VerdictOf(Classification);

    public bool HasMissingRows() => LegacyMissingRows.Length != 0 || ModernMissingRows.Length != 0;
}

public sealed record Step(Checkout Request, Observation Legacy, Observation Modern, Assessment Check);

// One row per fingerprint across the whole run: where it first and last appeared, and in how many steps.
public sealed record Issue(string Fingerprint, string Side, string Rule, string Key, string Field,
    string? Expected, string? Actual, string Message, string FirstStep, string LastStep, int StepCount, string[] Orders)
{
    // The fingerprint without the business key: the IssueGroup this issue belongs to.
    public string Group => $"{Side}|{Rule}|{Field}";
}

// One defect usually hits many orders, and each order is a separate issue. A group gathers the
// issues with the same side, rule and field: its affected keys, how many issues, where it began.
public sealed record IssueGroup(string Id, string Side, string Rule, string Field, string[] Keys, int IssueCount,
    string FirstStep, string Example);

// Groups are the headline: one per defect. Issues keep one row per key for drill-down.
// StepsByClassification counts steps per class. CentsByOrder is the ledger after the last step.
// LegacyDefectsFixed lists the fingerprints of legacy issues that modern does not repeat; they never block.
public sealed record Summary(Dictionary<string, int> StepsByClassification, IssueGroup[] Groups, Issue[] Issues,
    string[] AffectedOrders, Allocation[] CentsByOrder, string[] LegacyDefectsFixed);

// IgnoredReceiptFields names the receipt fields whose values were never compared, so a viewer
// can mark them without knowing the rules. Stopped says why the run ended before its last
// request because evidence was missing. Error records a failure of Shadow itself, which also
// ends the run early.
public sealed record Report(string Scenario, string Variant, string Verdict, string[] IgnoredReceiptFields,
    Step[] Steps, Summary Summary, string? Stopped, string? Error);
