using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shadow.Core;

// Independent oracle for the ordered checkout scenarios in scenarios/, following
// docs/northstar-v2.md. Never read an expected amount, owner, status or contract from either target.
public sealed class Rules
{
    // Receipt fields whose values each target generates. Their presence and format are checked,
    // but their values are never compared.
    public static readonly string[] IgnoredReceiptFields = ["receiptId", "processedAtUtc"];

    // The history as written into legacy, and what a correct migration makes of it in modern.
    private readonly State legacyHistory;
    private readonly State modernHistory;
    private readonly HashSet<string> historyKeys;

    // Every accepted order and its capture as modern holds them: the migrated clean history rows,
    // then each new order. A retry or a conflict is judged against these.
    private readonly Dictionary<string, Order> orders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Capture> payments = new(StringComparer.Ordinal);

    // The orders placed by requests, which both sides hold the same way.
    private readonly List<(Order Order, Capture Capture)> placed = [];

    public Rules(IEnumerable<HistoryRow>? history = null)
    {
        var rows = (history ?? []).ToArray();
        legacyHistory = Migration.Legacy(rows);
        modernHistory = Migration.Modern(rows);
        historyKeys = rows.Select(r => r.OrderId).ToHashSet(StringComparer.Ordinal);
        foreach (var order in modernHistory.Orders) orders.Add(order.OrderId, order);
        foreach (var capture in modernHistory.Captures) payments.Add(capture.PaymentId, capture);
    }

    // Each side is judged against its own expected ledger. They differ only where the history has
    // a row the migration rounds or leaves out.
    private State ExpectedLegacy() => State.From(legacyHistory.Orders.Concat(placed.Select(p => p.Order)),
        legacyHistory.Captures.Concat(placed.Select(p => p.Capture)));

    private State ExpectedModern() => State.From(orders.Values, payments.Values, modernHistory.Exceptions);

    // Step 0: the migration. It has no request and no reply. Legacy must still hold exactly its
    // history, and modern exactly the migrated rows and the exceptions, and nothing else.
    public Assessment CheckMigration(Observation legacy, Observation modern)
    {
        var expectedLegacy = ExpectedLegacy();
        var expectedModern = ExpectedModern();
        var left = new Findings(Side.Legacy);
        var right = new Findings(Side.Modern);
        CheckLedger(left, legacy, expectedLegacy, Checkout.Migration, RequestKind.Migration, Checkout.Migration.RequestId);
        CheckLedger(right, modern, expectedModern, Checkout.Migration, RequestKind.Migration, Checkout.Migration.RequestId);
        return new Assessment(RequestKind.Migration, null, AsModern(legacy.State).Equivalent(modern.State),
            Allocations(expectedLegacy, expectedModern, legacy.State, modern.State), true, true,
            left.All.ToArray(), right.All.ToArray(), [], []);
    }

    public Assessment Check(Checkout input, Observation legacy, Observation modern)
    {
        var kind = KindOf(input);
        // Only a new order changes the expected ledgers. A retry expects its original receipt,
        // which for an order from before the cutover is its history row as the migration converts it.
        Order? order = null;
        if (kind == RequestKind.New)
        {
            order = OrderFor(input);
            var capture = new Capture(order.PaymentReference, order.OrderId, order.SubtotalCents - order.DiscountCents);
            orders.Add(order.OrderId, order);
            payments.Add(capture.PaymentId, capture);
            placed.Add((order, capture));
        }
        else if (kind == RequestKind.Retry) order = orders[input.OrderId!];

        var expectedLegacy = ExpectedLegacy();
        var expectedModern = ExpectedModern();
        var receipt = order is null ? null : ReceiptFor(order);
        var left = Evaluate(Side.Legacy, legacy, expectedLegacy, receipt, input, kind);
        var right = Evaluate(Side.Modern, modern, expectedModern, receipt, input, kind);
        var allocations = Allocations(expectedLegacy, expectedModern, legacy.State, modern.State);

        // Receipts can only be compared when both replies arrived. Without an expected receipt only
        // the statuses are compared, and for a failed request any two 5xx statuses agree.
        bool? receiptsMatch = legacy.TransportError is null && modern.TransportError is null
            ? receipt is not null
                ? legacy.Status == modern.Status &&
                  JsonNode.DeepEquals(BusinessReceipt(legacy.Receipt), BusinessReceipt(modern.Receipt))
                : legacy.Status == modern.Status ||
                  (kind == RequestKind.Failed && IsServerError(legacy.Status) && IsServerError(modern.Status))
            : null;
        return new Assessment(kind, receiptsMatch, AsModern(legacy.State).Equivalent(modern.State), allocations,
            legacy.TransportError is null, modern.TransportError is null,
            left.Violations, right.Violations, left.MissingRows, right.MissingRows);
    }

    // Legacy's ledger as modern should hold it, so the two can be compared: each history ticket
    // converted by the migration rules, and every row written after the cutover as it is. Without
    // a history this changes nothing.
    private State AsModern(State legacy)
    {
        bool fromHistory(Order o) => historyKeys.Contains(o.OrderId);
        var historyPayments = legacy.Orders.Where(fromHistory).Select(o => o.PaymentReference).ToHashSet(StringComparer.Ordinal);
        var migrated = Migration.Apply(State.From(legacy.Orders.Where(fromHistory),
            legacy.Captures.Where(c => historyPayments.Contains(c.PaymentId))));
        return State.From(migrated.Orders.Concat(legacy.Orders.Where(o => !fromHistory(o))),
            migrated.Captures.Concat(legacy.Captures.Where(c => !historyPayments.Contains(c.PaymentId))), migrated.Exceptions);
    }

    // Cents by order. Expected is modern's; legacy's expected amount is given too where it differs.
    private static Allocation[] Allocations(State expectedLegacy, State expectedModern, State legacy, State modern)
    {
        var a = Totals(expectedModern);
        var e = Totals(expectedLegacy);
        var b = Totals(legacy);
        var c = Totals(modern);
        return a.Keys.Union(e.Keys).Union(b.Keys).Union(c.Keys).Order(StringComparer.Ordinal)
            .Select(id =>
            {
                var forModern = a.GetValueOrDefault(id);
                var forLegacy = e.GetValueOrDefault(id);
                return new Allocation(id, forModern, b.GetValueOrDefault(id), c.GetValueOrDefault(id),
                    forLegacy == forModern ? null : forLegacy);
            }).ToArray();
    }

    // The request's kind under the contract, from the request and the orders accepted before it:
    // invalid first, then an exact retry of an accepted order, then a conflict over a known ID.
    // A new order whose payment write is made to fail is a failed checkout, and accepts nothing.
    private string KindOf(Checkout input)
    {
        if (Validation.Problem(input) != null) return RequestKind.Invalid;
        var known = orders.GetValueOrDefault(input.OrderId!);
        if (known is null && !payments.ContainsKey(input.PaymentId!))
            return input.Fault == Fault.PaymentWriteFails ? RequestKind.Failed : RequestKind.New;
        // A retry repeats every business field of the request. The discount is not one: an order
        // from before the cutover keeps the discount its own pricing rule gave it.
        return known is not null && known.PaymentReference == input.PaymentId && known.CustomerId == input.CustomerId &&
               known.CustomerName == input.CustomerName && known.Tier == input.Tier && known.SubtotalCents == input.SubtotalCents
            ? RequestKind.Retry
            : RequestKind.Conflict;
    }

    // The order a valid request asks for, with the contract's discount.
    private static Order OrderFor(Checkout input)
    {
        var subtotal = input.SubtotalCents!.Value;
        var discount = input.Tier == "Gold" ? (subtotal + 5) / 10 : 0L;
        return new Order(input.OrderId!, input.CustomerId!, input.PaymentId!, input.Tier!, subtotal, discount,
            input.CustomerName!);
    }

    private static JsonObject ReceiptFor(Order order) => JsonSerializer.SerializeToNode(new
    {
        orderId = order.OrderId, paymentId = order.PaymentReference, customerId = order.CustomerId,
        customerName = order.CustomerName, subtotalCents = order.SubtotalCents, discountCents = order.DiscountCents,
        totalCents = order.SubtotalCents - order.DiscountCents
    })!.AsObject();

    private static bool IsServerError(int status) => status is >= 500 and <= 599;

    private static Dictionary<string, decimal> Totals(State state) => state.Captures
        .GroupBy(x => x.OrderId).ToDictionary(g => g.Key, g => g.Sum(x => x.Cents));

    private static JsonNode? BusinessReceipt(JsonElement value)
    {
        var node = JsonNode.Parse(value.GetRawText());
        if (node is JsonObject obj)
            foreach (var field in IgnoredReceiptFields) obj.Remove(field);
        return node;
    }

    // Collects one side's violations for one step.
    private sealed class Findings(string side)
    {
        public string Side => side;
        public List<Violation> All { get; } = [];

        public void Add(string rule, string key, string field, object? expected, object? actual, string message,
            params string?[] orders) =>
            All.Add(new Violation(side, rule, key, field, Text(expected), Text(actual), message,
                orders.OfType<string>().Distinct().ToArray()));
    }

    // Compares one side's evidence with the contract. Violations are proven by the evidence.
    // MissingRows lists the rows this new order should have written that are absent after a
    // lost reply. The request may never have arrived, or its write may still be in flight, so
    // their absence proves nothing. Rows that are present but wrong are still violations.
    // `receipt` is the expected receipt, or null for a rejected or failed request.
    private (Violation[] Violations, string[] MissingRows) Evaluate(string side, Observation actual,
        State expected, JsonObject? receipt, Checkout input, string kind)
    {
        var found = new Findings(side);
        // A request without an order ID is named by its request ID.
        var key = input.OrderId ?? input.RequestId;
        // A lost reply is missing evidence, not a violation. Skip the HTTP checks and judge only
        // the database. If the ledger is also correct, the step ends up Inconclusive.
        if (actual.TransportError is null)
        {
            if (receipt is null) CheckStatusOnly(found, actual, input, kind, key);
            else CheckReply(found, actual, receipt, key);
        }
        var missing = CheckLedger(found, actual, expected, input, kind, key);
        return (found.All.ToArray(), missing.ToArray());
    }

    // A rejected or failed request is judged on its status alone: its body may be empty or
    // describe the error. A failed checkout may answer with any 5xx status.
    private static void CheckStatusOnly(Findings f, Observation actual, Checkout input, string kind, string key)
    {
        if (kind == RequestKind.Failed)
        {
            if (!IsServerError(actual.Status))
                f.Add(RuleId.HttpStatus, key, "status", "5xx", actual.Status,
                    $"Expected an HTTP 5xx status for a checkout whose payment write failed, got {actual.Status}.", input.OrderId);
            return;
        }
        var (status, why) = kind == RequestKind.Invalid
            ? (400, $"an invalid request ({Validation.Problem(input)})")
            : (409, "a conflict with an earlier order");
        if (actual.Status != status)
            f.Add(RuleId.HttpStatus, key, "status", status, actual.Status,
                $"Expected HTTP {status} for {why}, got {actual.Status}.", input.OrderId);
    }

    // Checks the HTTP reply that did arrive where a receipt is expected. An empty or malformed
    // body is a violation.
    private static void CheckReply(Findings f, Observation actual, JsonObject expectedReceipt, string orderId)
    {
        if (actual.Status != 200)
            f.Add(RuleId.HttpStatus, orderId, "status", 200, actual.Status, $"Expected HTTP 200, got {actual.Status}.", orderId);
        if (actual.Body.Length == 0)
        {
            f.Add(RuleId.ReceiptContract, orderId, "body", "JSON receipt", "empty", "Response body is empty.", orderId);
            return;
        }
        if (!Reply.TryParse(actual.Body, out _))
        {
            f.Add(RuleId.ReceiptContract, orderId, "body", "JSON receipt", "invalid JSON",
                "Response body is not valid JSON.", orderId);
            return;
        }
        var json = actual.Receipt;
        if (json.ValueKind != JsonValueKind.Object)
        {
            f.Add(RuleId.ReceiptContract, orderId, "body", "JSON object", json.ValueKind.ToString(),
                "Receipt is not a JSON object.", orderId);
            return;
        }

        if (!json.TryGetProperty("receiptId", out var id) ||
            id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out _))
            f.Add(RuleId.ReceiptMetadata, orderId, "receiptId", "UUID string", Present(json, "receiptId"),
                "receiptId is missing or not a UUID string.", orderId);
        if (!json.TryGetProperty("processedAtUtc", out var when) ||
            when.ValueKind != JsonValueKind.String ||
            !when.TryGetDateTimeOffset(out var instant) || instant.Offset != TimeSpan.Zero ||
            !(when.GetString()!.EndsWith('Z') || when.GetString()!.EndsWith("+00:00", StringComparison.Ordinal)))
            f.Add(RuleId.ReceiptMetadata, orderId, "processedAtUtc", "UTC timestamp", Present(json, "processedAtUtc"),
                "processedAtUtc is missing or not a UTC timestamp.", orderId);

        // Every business field must be present with the exact value, and nothing else may be added.
        var receipt = (JsonObject)BusinessReceipt(json)!;
        foreach (var (field, want) in expectedReceipt)
        {
            if (!receipt.TryGetPropertyValue(field, out var got))
                f.Add(RuleId.ReceiptContract, orderId, field, want, null, $"Receipt field {field} is missing.", orderId);
            else if (!JsonNode.DeepEquals(got, want))
                f.Add(RuleId.ReceiptContract, orderId, field, want, got ?? (object)"null",
                    $"Receipt field {field}: expected {Text(want)}, found {Text(got) ?? "null"}.", orderId);
        }
        foreach (var (field, got) in receipt)
            if (!expectedReceipt.ContainsKey(field))
                f.Add(RuleId.ReceiptContract, orderId, field, null, got ?? (object)"null",
                    $"Receipt has unexpected field {field}.", orderId);
    }

    // Returns the rows that are missing without proof. Everything else goes into the findings.
    private List<string> CheckLedger(Findings f, Observation actual, State expected, Checkout input,
        string kind, string key)
    {
        var lost = actual.TransportError is not null;
        List<string> missing = [];
        // Only a new order expects new rows. A retry's rows were written earlier, and a rejected
        // request expects none, so for them a missing row is never unproven.
        bool unproven(string orderId) => lost && kind == RequestKind.New && orderId == input.OrderId;

        var byOrder = actual.State.Orders.ToLookup(o => o.OrderId);
        foreach (var want in expected.Orders)
        {
            var rows = byOrder[want.OrderId].ToArray();
            if (rows.Length == 0 && unproven(want.OrderId)) missing.Add($"{want.OrderId}: order not recorded.");
            else if (rows.Length == 0)
                f.Add(RuleId.OrderState, want.OrderId, "exists", true, false, $"{want.OrderId}: order missing.", want.OrderId);
            else if (rows.Length > 1)
                f.Add(RuleId.OrderState, want.OrderId, "count", 1, rows.Length,
                    $"{want.OrderId}: expected 1 order, found {rows.Length}.", want.OrderId);
            else CompareOrder(f, want, rows[0]);
        }
        var orderIds = expected.Orders.Select(o => o.OrderId).ToHashSet();
        foreach (var extra in actual.State.Orders.Where(o => !orderIds.Contains(o.OrderId)))
            f.Add(RuleId.OrderState, extra.OrderId, "exists", false, true, $"Unexpected order {extra.OrderId}.", extra.OrderId);

        var byPayment = actual.State.Captures.ToLookup(c => c.PaymentId);
        foreach (var want in expected.Captures)
        {
            var rows = byPayment[want.PaymentId].ToArray();
            if (rows.Length == 0 && unproven(want.OrderId))
            {
                missing.Add($"{want.PaymentId}: capture not recorded.");
                continue;
            }
            if (rows.Length != 1)
                f.Add(RuleId.CaptureCount, want.PaymentId, "count", 1, rows.Length,
                    $"{want.PaymentId}: expected 1 capture, found {rows.Length}.", want.OrderId);
            foreach (var row in rows)
            {
                if (row.OrderId != want.OrderId)
                    f.Add(RuleId.CaptureOwner, want.PaymentId, "orderId", want.OrderId, row.OrderId,
                        $"{want.PaymentId}: expected owner {want.OrderId}, found {row.OrderId}.", want.OrderId, row.OrderId);
                if (row.Cents != want.Cents)
                    f.Add(RuleId.CaptureAmount, want.PaymentId, "cents", want.Cents, row.Cents,
                        $"{want.PaymentId}: expected {want.Cents} cents, found {row.Cents}.", row.OrderId);
            }
        }
        var known = expected.Captures.Select(c => c.PaymentId).ToHashSet();
        foreach (var extra in actual.State.Captures.Where(c => !known.Contains(c.PaymentId)))
            f.Add(RuleId.UnexpectedCapture, extra.PaymentId, "exists", false, true,
                $"Unexpected capture {extra.PaymentId} on {extra.OrderId}.", extra.OrderId);

        // The migration's exceptions: every dirty history row listed once, and nothing else.
        var listed = actual.State.Exceptions.GroupBy(x => x.LegacyKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var want in expected.Exceptions.Where(x => !listed.ContainsKey(x.LegacyKey)))
            f.Add(RuleId.ExceptionMissing, want.LegacyKey, "listed", true, false,
                $"{want.LegacyKey}: a dirty history row is not listed as a migration exception ({want.Reason}).", want.LegacyKey);
        var dirty = expected.Exceptions.Select(x => x.LegacyKey).ToHashSet(StringComparer.Ordinal);
        foreach (var (legacyKey, count) in listed)
        {
            if (!dirty.Contains(legacyKey))
                f.Add(RuleId.ExceptionUnexpected, legacyKey, "listed", false, true,
                    $"{legacyKey}: listed as a migration exception, but {(historyKeys.Contains(legacyKey) ? "the row is clean" : "legacy has no such row")}.",
                    legacyKey);
            else if (count > 1)
                f.Add(RuleId.ExceptionUnexpected, legacyKey, "count", 1, count,
                    $"{legacyKey}: listed {count} times as a migration exception.", legacyKey);
        }

        if (kind == RequestKind.Retry && actual.ChangedKeys.Length > 0)
            f.Add(RuleId.RetryWrote, key, "changedKeys", 0, actual.ChangedKeys.Length,
                "Retry wrote to the ledger.", input.OrderId);
        if (kind == RequestKind.Failed && actual.ChangedKeys.Length > 0)
            f.Add(RuleId.PartialWrite, key, "changedKeys", 0, actual.ChangedKeys.Length,
                $"Failed checkout left {actual.ChangedKeys.Length} changed {(actual.ChangedKeys.Length == 1 ? "row" : "rows")} behind.",
                input.OrderId);
        if (RequestKind.IsRejected(kind) && actual.ChangedKeys.Length > 0)
            f.Add(RuleId.RejectedWrote, key, "changedKeys", 0, actual.ChangedKeys.Length,
                $"{(kind == RequestKind.Invalid ? "Invalid request" : "Conflicting request")} wrote to the ledger.",
                input.OrderId);
        // Inserts under the requested order are what a new order writes. After a retry, a rejected
        // request or a failed one they are reported once, by RETRY_WROTE, REJECTED_WROTE or PARTIAL_WRITE.
        // At step 0 every insert into modern is the migration's, judged by the ledger checks above.
        var migrationWrites = kind == RequestKind.Migration && f.Side == Side.Modern;
        foreach (var change in actual.ChangedKeys)
        {
            if (change.Operation == "I" && (migrationWrites || change.CurrentOwner == input.OrderId)) continue;
            var moved = $"{change.PreviousOwner ?? "none"} -> {change.CurrentOwner ?? "none"}";
            var allowed = kind == RequestKind.New ? $"I none -> {input.OrderId}" : migrationWrites ? "inserts only" : "no change";
            f.Add(RuleId.UnexpectedChange, change.CurrentOwner ?? change.PreviousOwner ?? "none", change.Table,
                allowed, $"{change.Operation} {moved}",
                $"Unexpected {change.Operation} on {change.Table}, owner {moved}.", change.PreviousOwner, change.CurrentOwner);
        }
        return missing;
    }

    private static void CompareOrder(Findings f, Order want, Order got)
    {
        Field("customerId", want.CustomerId, got.CustomerId);
        Field("customerName", want.CustomerName, got.CustomerName);
        Field("paymentReference", want.PaymentReference, got.PaymentReference);
        Field("tier", want.Tier, got.Tier);
        Field("subtotalCents", want.SubtotalCents, got.SubtotalCents);
        Field("discountCents", want.DiscountCents, got.DiscountCents);

        // Equals compares strings ordinally, so a name differs if any code unit does.
        void Field(string name, object expected, object actual)
        {
            if (!Equals(expected, actual))
                f.Add(RuleId.OrderState, want.OrderId, name, expected, actual,
                    $"{want.OrderId}: expected {name} {Text(expected)}, found {Text(actual)}.", want.OrderId);
        }
    }

    private static object? Present(JsonElement json, string name) => json.TryGetProperty(name, out var value) ? value : null;

    // Renders an expected or actual value for the report. Null means the value is absent.
    private static string? Text(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement element => element.GetRawText(),
        JsonValue node when node.TryGetValue<string>(out var text) => text,
        JsonNode node => node.ToJsonString(),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };
}
