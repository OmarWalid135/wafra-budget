using System.Text.Json.Serialization;

namespace Wafra.Core;

[JsonConverter(typeof(JsonStringEnumConverter<TxType>))]
public enum TxType
{
    [JsonStringEnumMemberName("expense")] Expense,
    [JsonStringEnumMemberName("income")] Income,
    [JsonStringEnumMemberName("transfer")] Transfer,
}

[JsonConverter(typeof(JsonStringEnumConverter<CategoryKind>))]
public enum CategoryKind
{
    [JsonStringEnumMemberName("daily")] Daily,
    [JsonStringEnumMemberName("monthly")] Monthly,
}

[JsonConverter(typeof(JsonStringEnumConverter<WalletKind>))]
public enum WalletKind
{
    [JsonStringEnumMemberName("cash")] Cash,
    [JsonStringEnumMemberName("bank")] Bank,
    [JsonStringEnumMemberName("ewallet")] Ewallet,
    [JsonStringEnumMemberName("card")] Card,
}

[JsonConverter(typeof(JsonStringEnumConverter<RecurringKind>))]
public enum RecurringKind
{
    [JsonStringEnumMemberName("tx")] Tx,
    [JsonStringEnumMemberName("goal")] Goal,
}

[JsonConverter(typeof(JsonStringEnumConverter<RecurrenceFreq>))]
public enum RecurrenceFreq
{
    [JsonStringEnumMemberName("monthly")] Monthly,
    [JsonStringEnumMemberName("weekly")] Weekly,
    /// <summary>Every 14 days from Recurring.Anchor (Day = the anchor's weekday).</summary>
    [JsonStringEnumMemberName("biweekly")] Biweekly,
}

[JsonConverter(typeof(JsonStringEnumConverter<DebtDirection>))]
public enum DebtDirection
{
    /// <summary>I lent money: they owe me.</summary>
    [JsonStringEnumMemberName("lent")] Lent,
    /// <summary>I borrowed money: I owe them.</summary>
    [JsonStringEnumMemberName("borrowed")] Borrowed,
}

[JsonConverter(typeof(JsonStringEnumConverter<AssetKind>))]
public enum AssetKind
{
    [JsonStringEnumMemberName("gold")] Gold,
    [JsonStringEnumMemberName("property")] Property,
    [JsonStringEnumMemberName("vehicle")] Vehicle,
    [JsonStringEnumMemberName("other")] Other,
}

/// <summary>Goal status; <see cref="GoalProgress.StatusKey"/> gives the JS string ('done', 'on_track', 'behind', 'no_deadline').</summary>
public enum GoalStatus { Done, OnTrack, Behind, NoDeadline }

/// <summary>Briefing kinds (JS: 'safe' | 'bill' | 'debt' | 'budget' | 'goal' | 'posted'; C# only: RecurringPaused, KindKey 'recurring_paused').</summary>
public enum BriefingKind { Safe, Bill, Debt, Budget, Goal, Posted, RecurringPaused, Income }

/// <summary>Ordered most urgent first (JS: 'high' | 'med' | 'low').</summary>
public enum Severity { High = 0, Med = 1, Low = 2 }

// ================================================================ bank SMS capture
[JsonConverter(typeof(JsonStringEnumConverter<CaptureDirection>))]
public enum CaptureDirection
{
    /// <summary>Money left the account (expense).</summary>
    [JsonStringEnumMemberName("debit")] Debit,
    /// <summary>Money arrived (income).</summary>
    [JsonStringEnumMemberName("credit")] Credit,
}

[JsonConverter(typeof(JsonStringEnumConverter<CaptureStatus>))]
public enum CaptureStatus
{
    [JsonStringEnumMemberName("pending")] Pending,
    [JsonStringEnumMemberName("approved")] Approved,
    [JsonStringEnumMemberName("dismissed")] Dismissed,
    /// <summary>Added automatically by an auto rule (TxId set). UndoAutoCapture returns it to Pending.</summary>
    [JsonStringEnumMemberName("auto")] Auto,
}

[JsonConverter(typeof(JsonStringEnumConverter<CaptureMode>))]
public enum CaptureMode
{
    /// <summary>Suggest the rule's category; the user confirms.</summary>
    [JsonStringEnumMemberName("ask")] Ask,
    /// <summary>Create the transaction immediately (with an Undo notification).</summary>
    [JsonStringEnumMemberName("auto")] Auto,
}

[JsonConverter(typeof(JsonStringEnumConverter<CaptureMatch>))]
public enum CaptureMatch
{
    [JsonStringEnumMemberName("equals")] Equals,
    [JsonStringEnumMemberName("contains")] Contains,
}

/// <summary>Where a bank SMS came from (W16). Only Receiver (the Android SMS receiver for an allowlisted sender) may auto-post;
/// every other origin becomes a pending capture that the user approves.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaptureOrigin>))]
public enum CaptureOrigin
{
    [JsonStringEnumMemberName("receiver")] Receiver,
    /// <summary>Share sheet / Apple Shortcuts.</summary>
    [JsonStringEnumMemberName("shared")] Shared,
    [JsonStringEnumMemberName("pasted")] Pasted,
    /// <summary>wafra://sms?sender=..&amp;text=.. link (untrusted: anyone can craft one).</summary>
    [JsonStringEnumMemberName("link")] Link,
}

/// <summary>IngestSms outcome. StatusKey (see SmsIngestResult) gives the snake_case string.</summary>
public enum SmsIngestStatus { IgnoredSender, IgnoredUnparsed, Duplicate, Pending, AutoAdded }
