namespace Xpleria.Xraypro.Core;

/// <summary>A limit of a valid result. A failure is an exception, never a notice.</summary>
/// <param name="Code">Stable code, for example "range.clipped-to-region".</param>
/// <param name="Text">What it means for this result.</param>
public sealed record Notice(string Code, string Text);

/// <summary>A result together with what has to be said about it.</summary>
/// <typeparam name="T">What was resolved.</typeparam>
public sealed record Resolved<T>
{
    /// <summary>Creates the result.</summary>
    public Resolved(T value, IEnumerable<Notice>? notices = null, CreditSet? credits = null)
    {
        Value = value;
        Notices = notices is null ? [] : [.. notices];
        Credits = credits ?? CreditSet.None;
    }

    /// <summary>The result.</summary>
    public T Value { get; }

    /// <summary>Limits of the result.</summary>
    public System.Collections.Immutable.ImmutableArray<Notice> Notices { get; }

    /// <summary>Credits of the data used to resolve it.</summary>
    public CreditSet Credits { get; }
}
