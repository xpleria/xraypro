namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// What was taken from a card, released in the opposite order. Of a card that does not answer nothing is released.
/// </summary>
internal sealed class Owned(ICard card) : IDisposable
{
    private readonly Stack<Action> _releases = new();

    public void Add(Action release) => _releases.Push(release);

    public void Dispose()
    {
        if (card.Failure == CardFailure.Silent)
        {
            return;
        }

        while (_releases.TryPop(out Action? release))
        {
            release();
        }
    }
}
