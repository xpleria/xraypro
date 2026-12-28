namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// What was taken from a card, released in the opposite order. Of a card that does not answer nothing is released. If a
/// release fails, the card is given up, so that what is left counts as lost memory and nobody goes on with the card.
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
            try
            {
                release();
            }
            catch (Exception)
            {
                card.GiveUp();
            }
        }
    }
}
