namespace Xpleria.Xraypro.Core;

/// <summary>Base class of the library's own errors.</summary>
public abstract class XrayproException : Exception
{
    /// <summary>Creates the error.</summary>
    protected XrayproException(string message)
        : base(message)
    {
    }
}

/// <summary>A request is incomplete or impossible.</summary>
public sealed class InvalidRequestException : XrayproException
{
    /// <summary>Creates the error for one field of a request.</summary>
    /// <param name="field">Name of the refused field.</param>
    /// <param name="expected">What is wrong and what is expected.</param>
    public InvalidRequestException(string field, string expected)
        : base($"{field}: {expected}") => Field = field;

    /// <summary>Name of the refused field.</summary>
    public string Field { get; }
}
