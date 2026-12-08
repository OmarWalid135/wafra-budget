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
public enum BriefingKind { Safe, Bill, Debt, Budget, Goal, Posted, RecurringPaused }

/// <summary>Ordered most urgent first (JS: 'high' | 'med' | 'low').</summary>
public enum Severity { High = 0, Med = 1, Low = 2 }
