namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>
/// Heavy speed tests run on their own, after the parallel tests, so they neither slow the other timing checks down nor get
/// slowed down by them on a shared CI runner.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SpeedCollection
{
    public const string Name = "Speed (not parallel)";
}
