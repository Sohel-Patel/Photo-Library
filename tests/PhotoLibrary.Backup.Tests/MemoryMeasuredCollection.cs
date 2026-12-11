namespace PhotoLibrary.Backup.Tests;

/// <summary>
/// One test measures how much memory the whole process grows (a big file must never be held in memory). Tests that start a real
/// server or send big files would grow it too if they ran at the same moment, so they all belong to this collection: xunit runs
/// the tests of ONE collection one after the other.
/// </summary>
[CollectionDefinition(Name)]
public sealed class MemoryMeasuredCollection
{
    public const string Name = "Memory is measured";
}
