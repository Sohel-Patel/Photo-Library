namespace PhotoLibrary.Backup.App;

/// <summary>What the app tells the person, once, about a backup that does not work. In the order of importance.
/// The names are saved on the phone, so never rename one.</summary>
public enum ReminderReason
{
    LoginLost,
    AccountTurnedOff,
    PhotosNotAllowed,
    ServerFull,

    /// <summary>A photo has waited for <see cref="ReminderRules.WaitLimit"/> and no backup finished meanwhile.</summary>
    WaitingTooLong,
}

/// <summary>When the app reminds the person (task 5.3, plan 3.3 and 3.4): once per reason, and again only after a full backup worked.</summary>
public static class ReminderRules
{
    /// <summary>How long a photo may wait before the app says something (question A3).</summary>
    public static readonly TimeSpan WaitLimit = TimeSpan.FromDays(5);

    /// <summary>
    /// True when a photo has waited too long and no run finished everything in that time. A clock that was moved back gives times in the
    /// future: then nothing is said.
    /// </summary>
    public static bool HasWaitedTooLong(DateTimeOffset? oldestWaitingSince, DateTimeOffset? lastFullBackup, DateTimeOffset now) =>
        oldestWaitingSince is { } since
        && now - since >= WaitLimit
        && (lastFullBackup is not { } full || now - full >= WaitLimit);

    /// <summary>
    /// The one thing to say now, or null. Only the most important problem counts: "log in again" is what the person can do, so "5 days" is
    /// not said on top of it, also when "log in again" was said already.
    /// </summary>
    public static ReminderReason? WhatToSay(IEnumerable<ReminderReason> problems, IReadOnlySet<ReminderReason> alreadySaid)
    {
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentNullException.ThrowIfNull(alreadySaid);

        ReminderReason? first = null;
        foreach (var problem in problems)
        {
            if (first is null || problem < first)
            {
                first = problem;
            }
        }

        return first is { } reason && !alreadySaid.Contains(reason) ? reason : null;
    }

    /// <summary>The saved form of "already said": "LoginLost,ServerFull".</summary>
    public static string ToText(IReadOnlySet<ReminderReason> reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        return string.Join(',', reasons.Order());
    }

    /// <summary>Reads <see cref="ToText"/>. A name this version does not know is left out.</summary>
    public static IReadOnlySet<ReminderReason> FromText(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(name => Enum.IsDefined(typeof(ReminderReason), name))
            .Select(Enum.Parse<ReminderReason>)
            .ToHashSet();
}
