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
        // Asked each time, because the driver may hang in the middle and come back when the card has been given up.
        while (card.Failure != CardFailure.Silent && _releases.TryPop(out Action? release))
        {
            release();
        }
    }
}
