using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>A ray tracer cannot start or cannot continue. Program faults are not reported this way,
/// except an invalid ray that was not sent to a graphics card: the processor can still make the image.</summary>
public sealed class RayTracerException : XrayproException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause, if there is one.</param>
    public RayTracerException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
