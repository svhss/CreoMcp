using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class ViewRolesTests
{
    private static readonly RawView Right = new() { Name = "side", Box = [146, 180, 154, 220], RowX = [0, -1, 0, 150], RowY = [0, 0, -1, 200], Scale = 1 };

    [Fact]
    public void Derive_MainViewAndTheViewsAroundIt()
    {
        var iso = new RawView { Name = "iso", Box = [150, 100, 200, 140], RowX = [0.7071, 0, -0.7071, 175], RowY = [-0.4082, 0.8165, -0.4082, 120], Scale = 1 };
        var rear = new RawView { Name = "rear", Box = [170, 180, 226, 220], RowX = [-1, 0, 0, 198], RowY = [0, 0, -1, 200], Scale = 1 };
        var detail = Samples.Top with { Name = "A", Scale = 5, OwnScale = true, RowX = [5, 0, 0, 30], RowY = [0, 0, -5, 60], Box = [10, 40, 50, 80] };
        var auxiliary = new RawView { Name = "C-C", Box = [10, 230, 60, 280], RowX = [0.7071, 0.7071, 0, 35], RowY = [0, 0, -1, 255], Scale = 1 };

        // The main view is found although it is not the first one.
        var views = ViewRoles.Derive([Samples.Front, iso, Right, Samples.Top, rear, detail, auxiliary], Samples.Plate());

        Assert.Equal(
        [
            ("front", ViewRole.ProjectedBelow, "top", "middle_face"), ("iso", ViewRole.Isometric, null, null), ("side", ViewRole.ProjectedRight, "top", "smallest_face"),
            ("top", ViewRole.Main, null, "largest_face"), ("rear", ViewRole.ProjectedRight, "side", "largest_face"), ("A", ViewRole.Detail, null, "largest_face"),
            ("C-C", ViewRole.Other, null, null),
        ], views.Select(v => (v.Name, v.Role, v.Parent, v.LooksAt)));
    }

    [Fact]
    public void Derive_AViewThatIsNotLinedUpIsOther()
    {
        var moved = Samples.Front with { Name = "moved", RowX = [1, 0, 0, 130], Box = [102, 146, 158, 154] };
        Assert.Equal([ViewRole.Main, ViewRole.Other], ViewRoles.Derive([Samples.Top, moved], Samples.Plate()).Select(v => v.Role));
    }

    [Fact]
    public void Derive_EachSheetHasItsOwnMainView()
    {
        var second = Samples.Front with { Sheet = 2 };
        Assert.Equal([ViewRole.Main, ViewRole.Main], ViewRoles.Derive([Samples.Top, second], Samples.Plate()).Select(v => v.Role));
    }

    [Fact]
    public void Derive_TurnedPartsAreSeenAlongOrAcrossTheAxis()
    {
        var views = ViewRoles.Derive([Samples.Top, Samples.Front], Samples.Shaft());
        Assert.Equal(["along_axis", "across_axis"], views.Select(v => v.LooksAt));
    }

    [Fact]
    public void Derive_NoViews() => Assert.Empty(ViewRoles.Derive([], Samples.Plate()));
}
