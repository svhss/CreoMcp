using System.Buffers.Binary;
using CreoMcp.Core.Drawing;
using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class PartFormTests
{
    /// <summary>Triangles of boxes that touch or stand apart: their sections add up.</summary>
    internal static double[] Boxes(params (double[] Min, double[] Max)[] boxes)
    {
        var result = new List<double>();
        foreach (var (lo, hi) in boxes)
            for (var axis = 0; axis < 3; axis++)
                foreach (var top in new[] { false, true })
                {
                    double[] P(bool u, bool v)
                    {
                        var p = new double[3];
                        p[axis] = top ? hi[axis] : lo[axis];
                        p[(axis + 1) % 3] = u ? hi[(axis + 1) % 3] : lo[(axis + 1) % 3];
                        p[(axis + 2) % 3] = v ? hi[(axis + 2) % 3] : lo[(axis + 2) % 3];
                        return p;
                    }
                    double[][] c = [P(false, false), P(true, false), P(true, true), P(false, true)];
                    int[] order = top ? [0, 1, 2, 0, 2, 3] : [0, 2, 1, 0, 3, 2];
                    result.AddRange(order.SelectMany(i => c[i]));
                }
        return [.. result];
    }

    private static int Filled(RawForm f) => f.Cells.Sum(c => System.Numerics.BitOperations.PopCount(c));

    [Fact]
    public void Of_ABoxIsFullEverywhere()
    {
        var f = PartGrid.Of(Boxes(([5, 5, 5], [15, 25, 35])))!;
        Assert.Equal([10, 20, 30], f.Size);
        Assert.Equal([5, 5, 5], f.Min);
        Assert.Equal(6000, f.Volume, 3);
        Assert.Equal(16 * 16 * 16, Filled(f));
    }

    [Fact]
    public void Of_AnLShapeIsFilledWhereItsLegsAre()
    {
        // Leg along x (40 x 20 x 10) and a leg up at its low end (10 x 20 x 30).
        var f = PartGrid.Of(Boxes(([0, 0, 0], [40, 20, 10]), ([0, 0, 10], [10, 20, 40])))!;
        Assert.Equal(14000, f.Volume, 3);
        for (var x = 0; x < 16; x++)
            for (var y = 0; y < 16; y++)
                for (var z = 0; z < 16; z++) Assert.Equal(x < 4 || z < 4, PartGrid.Has(f.Cells, x, y, z));
    }

    [Fact]
    public void Of_ATunnelStaysEmpty()
    {
        // Four walls around an empty middle, open along y.
        var f = PartGrid.Of(Boxes(([0, 0, 0], [16, 16, 4]), ([0, 0, 12], [16, 16, 16]), ([0, 0, 4], [4, 16, 12]), ([12, 0, 4], [16, 16, 12])))!;
        Assert.Equal((16 * 16 - 8 * 8) * 16, Filled(f));
        Assert.False(PartGrid.Has(f.Cells, 8, 3, 8));
    }

    [Fact]
    public void Of_SlantedFaces()
    {
        // A pyramid: base 10 x 10, height 10, a third of its box.
        double[] a = [0, 0, 0], b = [10, 0, 0], c = [10, 10, 0], d = [0, 10, 0], top = [5, 5, 10];
        double[][] corners = [a, c, b, a, d, c, a, b, top, b, c, top, c, d, top, d, a, top];
        var f = PartGrid.Of([.. corners.SelectMany(p => p)])!;
        Assert.Equal(1000 / 3.0, f.Volume, 3);
        Assert.Equal(1 / 3.0, Filled(f) / 4096.0, 0.02);
        Assert.True(PartGrid.Has(f.Cells, 8, 8, 14));
        Assert.False(PartGrid.Has(f.Cells, 1, 8, 14));
    }

    [Fact]
    public void Of_OtherCornerOrderAndNoSolid()
    {
        var box = Boxes(([0, 0, 0], [1, 2, 3]));
        // Mirrored: x and y change places.
        var mirrored = PartGrid.Of(box.Chunk(3).SelectMany(p => new[] { p[1], p[0], p[2] }).ToArray())!;
        Assert.Equal((6, 4096), (mirrored.Volume, Filled(mirrored)));
        Assert.Null(PartGrid.Of([]));
        Assert.Null(PartGrid.Of([.. Enumerable.Repeat(new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 4).SelectMany(x => x)]));
    }

    [Fact]
    public void CutTo_TakesOffWhatTheMeshDoesNotHave()
    {
        // A cylinder of 42 with two flats at 40, along z: Creo's box has the full 42 both ways.
        var form = PartGrid.Of(Boxes(([-20.9, -20, 0], [20.9, 20, 60])))!;
        var box = new FaceBox([-21, -21, 0], [21, 21, 60]).CutTo(form);
        Assert.Equal([-21, -20, 0], box.Min);
        Assert.Equal([21, 20, 60], box.Max);
    }

    [Fact]
    public void Read_ABinaryStlFile()
    {
        var file = new byte[84 + 50];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(80), 1);
        for (var i = 0; i < 9; i++) BinaryPrimitives.WriteSingleLittleEndian(file.AsSpan(84 + 12 + 4 * i), i);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8], StlMesh.Read(file));
        Assert.Equal([2, 1, 0], StlMesh.Read(file, p => new Vec3(p.Z, p.Y, p.X))[..3]);
        Assert.Throws<InvalidDataException>(() => StlMesh.Read(file.AsSpan(0, 100)));
        Assert.Throws<InvalidDataException>(() => StlMesh.Read(new byte[10]));
    }
}
