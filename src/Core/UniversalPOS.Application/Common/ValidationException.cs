namespace UniversalPOS.Application.Common;

/// <summary>Input to a use case is invalid. Messages are safe to show to the user.</summary>
public sealed class ValidationException : Exception
{
    public ValidationException(string message) : base(message) { }

    public ValidationException(string message, Exception innerException) : base(message, innerException) { }

    public ValidationException() { }
}
