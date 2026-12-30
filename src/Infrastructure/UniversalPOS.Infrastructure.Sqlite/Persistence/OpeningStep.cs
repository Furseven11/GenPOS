namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

/// <summary>What <see cref="DatabaseInitializer"/> is doing, for the loading screen.</summary>
public enum OpeningWork
{
    PuttingAside,
    Restoring,
    SavingCopy,
    Updating,
    Checking,
}

/// <param name="Done">Steps finished, only while <see cref="OpeningWork.Updating"/>; the other work can't say how far it is.</param>
/// <param name="Of">All steps, or 0 when not known.</param>
public sealed record OpeningStep(OpeningWork Work, int Done = 0, int Of = 0);
