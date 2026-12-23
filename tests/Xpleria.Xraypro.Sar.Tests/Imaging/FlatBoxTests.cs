using Xpleria.Xraypro.Sar.Imaging;
using static Xpleria.Xraypro.Sar.Tests.Imaging.LineTracerTests;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

public sealed class FlatBoxTests
{
    [Fact]
    public async Task ABoxOfNoHeightThrowsNoShadow()
    {
        // Rows 30 to 89 cross the box, columns 80 to 119 hold it; its base is below the ground, its top level with it.
        (RowSums flat, _) = await Render(Mesh((_, _) => 0, Box(-20, 0, -15, 15, 0)), Frame);
        Assert.Equal(0, Dark(flat));

        // Control: 1 m high it does, in the same rows: 3.35 m of ground behind it and 0.3 m of its roof's shift.
        (RowSums raised, _) = await Render(Mesh((_, _) => 0, Box(-20, 0, -15, 15, 1)), Frame);
        Assert.InRange(Dark(raised), 60 * 6, 60 * 8);

        static int Dark(RowSums sums) => Enumerable.Range(0, sums.Rows)
            .Sum(row => Enumerable.Range(0, sums.Columns).Count(column => !sums.IsLit(row, column)));
    }
}
