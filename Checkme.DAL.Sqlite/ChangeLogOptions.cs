namespace Checkme.DAL.Sqlite;

/// <summary>Configuration section <c>ChangeLog</c>: how much of each list's change log is kept.</summary>
public sealed class ChangeLogOptions
{
    public const string Section = "ChangeLog";

    /// <summary>The default retention: api-v2.md rule 9 promises at least the last 1,000 changes per list.</summary>
    public const int DefaultMaxChangesPerList = 1000;

    /// <summary>
    /// Changes kept per list; older ones are deleted when a write adds new ones. At least 1. A value below
    /// <see cref="DefaultMaxChangesPerList"/> breaks api-v2.md rule 9 and is meant for tests only.
    /// </summary>
    public int MaxChangesPerList { get; set; } = DefaultMaxChangesPerList;
}
