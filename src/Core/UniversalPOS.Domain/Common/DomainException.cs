namespace UniversalPOS.Domain.Common;

/// <summary>Thrown when a domain invariant is violated.</summary>
public sealed class DomainException : Exception
{
    public DomainException(string message) : base(message) { }

    public DomainException(string message, Exception innerException) : base(message, innerException) { }

    public DomainException() { }
}
