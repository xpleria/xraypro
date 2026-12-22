namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>Finds what rays hit. Implementations differ in where they compute, not in what they answer.</summary>
public interface IRayTracer
{
    /// <summary>Name and version of the tracer, as recorded with every image.</summary>
    string Name { get; }

    /// <summary>Builds the search structures for a geometry.</summary>
    /// <param name="geometry">The geometry; the scene may keep a reference to it.</param>
    /// <param name="ct">Cancels the preparation.</param>
    /// <exception cref="RayTracerException">The tracer cannot work, for example for lack of memory.</exception>
    ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct);
}
