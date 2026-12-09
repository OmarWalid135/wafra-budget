namespace Wafra.Host.Tests;

/// <summary>SQLiteAsyncConnection.ResetPool() is process-wide: SQLite test classes must not run in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SqliteCollection
{
    public const string Name = "sqlite";
}
