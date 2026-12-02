namespace SplitMate.Domain;

public enum GroupType
{
    Home = 0,
    Trip = 1,
    Couple = 2,
    Other = 3
}

/// <summary>How an expense's cost is divided between participants.</summary>
public enum SplitType
{
    /// <summary>Everyone selected owes the same amount.</summary>
    Equal = 0,
    /// <summary>Each participant's owed amount is entered exactly.</summary>
    Exact = 1,
    /// <summary>Each participant owes a percentage (must total 100).</summary>
    Percent = 2,
    /// <summary>Each participant owes in proportion to a number of shares.</summary>
    Shares = 3,
    /// <summary>Split equally after applying +/- adjustments to individuals.</summary>
    Adjustment = 4
}

public enum RepeatInterval
{
    None = 0,
    Daily = 1,
    Weekly = 2,
    Fortnightly = 3,
    Monthly = 4,
    Yearly = 5
}

public enum ActivityType
{
    ExpenseAdded = 0,
    ExpenseUpdated = 1,
    ExpenseDeleted = 2,
    ExpenseRestored = 3,
    PaymentAdded = 4,
    PaymentUpdated = 5,
    PaymentDeleted = 6,
    PaymentRestored = 7,
    CommentAdded = 8,
    GroupCreated = 9,
    GroupUpdated = 10,
    GroupDeleted = 11,
    MemberAdded = 12,
    MemberRemoved = 13,
    MemberLeft = 14,
    FriendAdded = 15,
    FriendRemoved = 16,
    Reminder = 17
}
