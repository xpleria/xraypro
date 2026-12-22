namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>What a batch of rays asks for.</summary>
public enum RayQuery
{
    /// <summary>The nearest hit, with all its fields.</summary>
    Nearest,

    /// <summary>Only whether anything is hit.</summary>
    AnyHit,
}
