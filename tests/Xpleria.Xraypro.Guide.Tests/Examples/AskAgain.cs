using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

#region example
public static class Patience
{
    /// <summary>Repeats a request, but only if the library says that this can help.</summary>
    public static async Task<T> AskAgainAsync<T>(Func<Task<T>> request, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await request();
            }
            catch (DataUnavailableException refused) when (refused.MayRetry && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
    }
}
#endregion
