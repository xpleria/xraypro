namespace Xpleria.Xraypro.Core;

/// <summary>Base class of the library's own errors.</summary>
public abstract class XrayproException : Exception
{
    /// <summary>Creates the error.</summary>
    protected XrayproException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Data that are needed are missing or cannot be read.</summary>
public sealed class DataUnavailableException : XrayproException
{
    /// <summary>Creates the error.</summary>
    /// <param name="sourceId">Source of the data.</param>
    /// <param name="message">What is missing.</param>
    /// <param name="mayRetry">True if trying again may help.</param>
    /// <param name="innerException">The cause, if there is one.</param>
    public DataUnavailableException(string sourceId, string message, bool mayRetry, Exception? innerException = null)
        : base($"{sourceId}: {message}", innerException)
    {
        SourceId = sourceId;
        MayRetry = mayRetry;
    }

    /// <summary>Source of the data.</summary>
    public string SourceId { get; }

    /// <summary>True if trying again may help.</summary>
    public bool MayRetry { get; }
}

/// <summary>A request is above the limits. What would fit is stated where it is known.</summary>
public sealed class RequestTooLargeException : XrayproException
{
    /// <summary>Creates the error.</summary>
    /// <param name="message">The estimate and what would fit.</param>
    public RequestTooLargeException(string message)
        : base(message)
    {
    }

    /// <summary>A pixel spacing that would fit, for images.</summary>
    public double? FittingPixelSpacingMetres { get; init; }

    /// <summary>A beam width that would fit, for spokes.</summary>
    public double? FittingBeamWidthDegrees { get; init; }

    /// <summary>A block length that would fit, for spokes.</summary>
    public double? FittingBlockLengthMetres { get; init; }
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
