using CreoMcp.Core.Geometry;
using Xunit;

namespace CreoMcp.Tests;

// Made-up faces, in the form in which Creo gives them.
public class CylinderGroupsTests
{
    private const double Pi = Math.PI;

    private static CylinderFace Face(int id, int feat, double r, double[] o, double[] z, double u0, double u1, double v0, double v1, bool concave)
        => new(id, feat, r, o, z, u0, u1, v0, v1, concave);

    [Fact]
    public void Tube_gives_one_bore_and_one_outer_cylinder_on_one_axis()
    {
        double[] o = [0, -15, 0], y = [0, 1, 0];
        var c = CylinderGroups.Build([
            Face(272, 259, 10, o, y, Pi, 2 * Pi, 0.5, 29.5, true),
            Face(274, 259, 10, o, y, 0, Pi, 0.5, 29.5, true),
            Face(276, 259, 14, o, y, 0, Pi, 0.5, 29.5, false),
            Face(278, 259, 14, o, y, Pi, 2 * Pi, 0.5, 29.5, false),
        ]);

        Assert.Equal(2, c.Count);
        var bore = Assert.Single(c, x => x.Kind == "hole");
        var outer = Assert.Single(c, x => x.Kind == "boss");
        Assert.Equal(20, bore.Diameter);
        Assert.Equal(28, outer.Diameter);
        Assert.Equal(bore.AxisGroup, outer.AxisGroup);
        Assert.Equal(360, bore.SweepDeg);
        Assert.Equal(29, bore.Length, 6);
        Assert.Equal([0, -14.5, 0], bore.Start);
        Assert.Equal([0, 14.5, 0], bore.End);
        Assert.Equal(["geom:surface:272", "geom:surface:274"], bore.Surfaces);
        Assert.Equal([259], bore.FeatureIds);
    }

    [Fact]
    public void Counterbored_holes_are_one_axis_group_each_and_flipped_axes_are_normalized()
    {
        double[] down = [0, -1, 0], up = [0, 1, 0];
        double[] a = [120, 13.1, 0], b = [-80, -13.1, -30];
        var c = CylinderGroups.Build([
            Face(806, 801, 4.5, a, down, 0, Pi, 3.1, 13.6, true),
            Face(808, 801, 7.5, a, down, 0, Pi, 13.6, 23.1, true),
            Face(814, 801, 4.5, a, down, -Pi, 0, 3.1, 13.6, true),
            Face(816, 801, 7.5, a, down, -Pi, 0, 13.6, 23.1, true),
            Face(946, 941, 4.5, b, up, 0, Pi, 3.1, 13.6, true),
            Face(948, 941, 7.5, b, up, 0, Pi, 13.6, 23.1, true),
            Face(954, 941, 4.5, b, up, -Pi, 0, 3.1, 13.6, true),
            Face(956, 941, 7.5, b, up, -Pi, 0, 13.6, 23.1, true),
        ]);

        Assert.Equal(4, c.Count);
        Assert.All(c, x => Assert.Equal("hole", x.Kind));
        Assert.Equal(2, c.Select(x => x.AxisGroup).Distinct().Count());

        var first = c.Where(x => x.FeatureIds.Contains(801)).ToList();
        Assert.Single(first.Select(x => x.AxisGroup).Distinct());
        var drill = Assert.Single(first, x => x.Diameter == 9);
        var counterbore = Assert.Single(first, x => x.Diameter == 15);
        Assert.Equal([0, 1, 0], drill.Direction);
        Assert.Equal([120, -0.5, 0], drill.Start);
        Assert.Equal([120, 10, 0], drill.End);
        Assert.Equal(9.5, counterbore.Length, 6);
        Assert.Equal([120, -10, 0], counterbore.Start);

        // Two counterbored holes, not four: the drill and the counterbore touch.
        var holes = CylinderGroups.Holes(c);
        Assert.Equal(2, holes.Count);
        var h = Assert.Single(holes, x => x.FeatureIds.Contains(801));
        Assert.Equal(9, h.Diameter);
        Assert.Equal([15, 9], h.Steps);
        Assert.Equal(20, h.Length, 6);
        Assert.Equal(4, h.Surfaces.Count);
    }

    [Fact]
    public void Holes_skip_bosses_and_split_separate_ranges()
    {
        double[] o = [0, 0, 0], x = [1, 0, 0];
        var c = CylinderGroups.Build([
            Face(1, 10, 3, o, x, 0, 2 * Pi, 0, 5, true),
            Face(2, 11, 3, o, x, 0, 2 * Pi, 20, 25, true),
            Face(3, 12, 10, o, x, 0, 2 * Pi, 0, 25, false),
            Face(4, 13, 5, [0, 30, 0], x, 0, Pi / 2, 0, 5, true),
        ]);
        var holes = CylinderGroups.Holes(c);
        Assert.Equal(2, holes.Count);
        Assert.All(holes, h => Assert.Equal(6, h.Diameter));
        Assert.Equal([0, 0, 0], holes[0].Start);
        Assert.Equal([20, 0, 0], holes[1].Start);
    }

    [Fact]
    public void Inner_fillet_is_partial_concave()
    {
        var c = CylinderGroups.Build([Face(751, 750, 10, [-60, 35, -25], [0, -1, 0], 0, Pi / 2, 25, 45, true)]);
        var f = Assert.Single(c);
        Assert.Equal("partial_concave", f.Kind);
        Assert.Equal(90, f.SweepDeg, 2);
        Assert.Equal(20, f.Length, 6);
    }

    [Fact]
    public void Separate_ranges_on_one_axis_stay_separate_cylinders_in_one_group()
    {
        double[] o = [0, 0, 0], x = [1, 0, 0];
        var c = CylinderGroups.Build([
            Face(1, 10, 3, o, x, 0, 2 * Pi, 0, 5, true),
            Face(2, 11, 3, o, x, 0, 2 * Pi, 20, 25, true),
            Face(3, 12, 3, [0, 50, 0], x, 0, 2 * Pi, 0, 5, true),
        ]);
        Assert.Equal(3, c.Count);
        Assert.Equal(c[0].AxisGroup, c[1].AxisGroup);
        Assert.NotEqual(c[0].AxisGroup, c[2].AxisGroup);
    }

    [Fact]
    public void Faces_with_a_zero_axis_are_ignored()
    {
        Assert.Empty(CylinderGroups.Build([Face(1, 1, 3, [0, 0, 0], [0, 0, 0], 0, Pi, 0, 1, true)]));
    }
}
