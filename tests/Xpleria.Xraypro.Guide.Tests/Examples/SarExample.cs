using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Output;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class SarExample
{
    public static async Task<(SarArea First, SarArea Second)> RunAsync(ISceneSource scenes, PlatformState radar, GeoPoint place)
    {
        #region example
        // "scenes" is the scene source, "radar" the state of the aircraft, "place" the centre of the image.
        CancellationToken ct = CancellationToken.None;
        var imager = new SarImager(scenes, options: new SarOptions { MaxDegreeOfParallelism = 4 });
        Resolved<SarArea> first = await imager.ResolveAsync(
            new SarInputs { CentrePoint = place, SwathWidthMetres = 100 }, radar, ct);
        var request = new SarRequest { Area = first.Value, PixelSpacingMetres = 0.5 };

        // Ask what it needs before any work is done. If it is too large, take the finest pixels that fit.
        SarEstimate estimate = imager.Estimate(request);
        if (estimate.FittingPixelSpacingMetres is double spacing)
        {
            request = request with { PixelSpacingMetres = spacing };
        }

        // Written row by row, so the image is never in memory as a whole.
        await using (FileStream file = File.Create("first.png"))
        {
            ProductInfo info = await imager.RenderAsync(request, new PngWriter(file), ct);
            Console.WriteLine(info.Credits.ToDisplayText());
        }

        // The next image, farther from the radar. The series makes both match at the edge.
        GeoPoint next = Geodesy.From(place, first.Value.LookDirectionDegrees, 100).Point;
        Resolved<SarArea> second = await imager.ResolveAsync(
            new SarInputs { CentrePoint = next, SwathWidthMetres = 100 }, first.Value.Series, ct);
        await using (FileStream file = File.Create("second.png"))
        {
            await imager.RenderAsync(request with { Area = second.Value }, new PngWriter(file), ct);
        }
        #endregion

        return (first.Value, second.Value);
    }
}
