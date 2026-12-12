namespace UniversalPOS.Application.Abstractions;

/// <summary>Generates UUID v7 ids on the device.</summary>
public interface IIdGenerator
{
    Guid NewId();
}

public sealed class GuidV7Generator : IIdGenerator
{
    public Guid NewId() => Guid.CreateVersion7();
}
