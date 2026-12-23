using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Demo;

/// <summary>Pairs of "--name value".</summary>
internal sealed class Arguments
{
    private readonly Dictionary<string, string> _given = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);

    public Arguments(string[] args)
    {
        for (int i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || !_given.TryAdd(args[i][2..], args[i + 1]))
            {
                throw new ArgumentException($"{args[i]} is not an option, or it is there twice.");
            }
        }
    }

    public string? TextOrNull(string name)
    {
        _known.Add(name);
        return _given.GetValueOrDefault(name);
    }

    public string Text(string name, string? otherwise = null) =>
        TextOrNull(name) ?? otherwise ?? throw new ArgumentException($"--{name} is missing.");

    public double Number(string name, double otherwise) => TextOrNull(name) is string text ? Number(name, text) : otherwise;

    public ulong Seed(string name, ulong otherwise) => TextOrNull(name) is not string text
        ? otherwise
        : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value)
            ? value
            : throw new ArgumentException($"--{name}: a whole number from 0 is expected.");

    public string OneOf(string name, string usual, string other)
    {
        string text = TextOrNull(name) ?? usual;
        return text == usual || text == other ? text : throw new ArgumentException($"--{name}: {usual} or {other} is expected.");
    }

    public GeoPoint Place(string name)
    {
        string[] parts = Text(name).Split(',');
        return parts.Length == 2
            ? new GeoPoint(Number(name, parts[0]), Number(name, parts[1]))
            : throw new ArgumentException($"--{name}: latitude,longitude is expected.");
    }

    public void CheckAllKnown()
    {
        if (_given.Keys.FirstOrDefault(name => !_known.Contains(name)) is string unknown)
        {
            throw new ArgumentException($"--{unknown} is not an option.");
        }
    }

    private static double Number(string name, string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value
            : throw new ArgumentException($"--{name}: a number with a decimal point is expected.");
}
