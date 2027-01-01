Option Strict On
Option Explicit On

Imports System.Threading
Imports CreoMcp.Core
Imports CreoMcp.Core.Drawing
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports Microsoft.Extensions.Logging
Imports pfcls

''' <summary>
''' dimension_from_base: one base point for the part. The rules are in Core.Drawing.BasePoint; here is
''' what they need from Creo (ends of the shown dimensions, edges and holes at these places) and the change itself.
''' </summary>
Partial Public Class VbApiBackend

    Public Function DimensionFromBaseAsync(model As String, view As String, fromX As String, fromY As String, keep As IReadOnlyList(Of String), ct As CancellationToken) As Task(Of BaseDimensionsResult) Implements Core.ICreoBackend.DimensionFromBaseAsync
        HolePositions.ParseSides(fromX, fromY)
        Dim wanted = If(keep, New List(Of String)()).Where(Function(x) Not String.IsNullOrWhiteSpace(x)).Select(Function(x) x.Trim()).ToList()
        Return RunAsync("dimension_from_base",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                Dim solid = DrawnModel(d)
                If solid Is Nothing OrElse KindOf(CType(solid.Type, EpfcModelType)) <> ModelKind.Part Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} does not show a part.", "This tool works on drawings of parts only.")
                End If
                ShowAndActivate(s, d)
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                Dim map = SheetMapOf(sheets)
                Dim sheet = SheetOf(sheets)
                Dim warnings As New List(Of String)

                ' The base point is the same corner of the part in all views, so it does not depend on the view asked for.
                Dim all = StraightViews(d, Nothing, map).OrderBy(Function(x) If(String.Equals(x.P.Name, "main_view", StringComparison.OrdinalIgnoreCase), 0, 1)).ToList()
                If all.Count = 0 Then Throw New CreoException(ErrorCode.InvalidArgument, "No view looks straight at the part.", "Use a front, side, top or bottom view, not an isometric one.")
                Dim projections = all.Select(Function(x) x.P).ToList()
                Dim sides = BasePoint.Sides(projections, fromX, fromY)
                Dim chosen = all
                If Not String.IsNullOrWhiteSpace(view) Then
                    Dim names = NamedViews(d, {view}).Select(Function(v) v.Name).ToList()
                    chosen = all.Where(Function(x) names.Contains(x.P.Name)).ToList()
                    If chosen.Count = 0 Then Throw New CreoException(ErrorCode.InvalidArgument, $"{names(0)} does not look straight at the part.", $"Use one of: {String.Join(", ", projections.Select(Function(p) p.Name))}.")
                End If

                Dim shownBefore = ShownDimensions(d, solid, map)
                Dim unknown = wanted.Where(Function(k) Not shownBefore.Any(Function(x) String.Equals(x.Symbol, k, StringComparison.OrdinalIgnoreCase))).ToList()
                If unknown.Count > 0 Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"keep: {String.Join(", ", unknown)} is not shown in {d.FileName}; nothing was changed.", $"Shown dimensions: {String.Join(", ", shownBefore.Select(Function(x) x.Symbol))}.")
                End If
                Dim fixedOnes = OwnTolerances(d, solid)
                For Each k In wanted
                    fixedOnes(k) = "you asked to keep it"
                Next

                Dim rounds As New List(Of (Origin As Vec3, Edge As IpfcEdge, Mid As Vec3, Axis As Vec3))
                Dim rims = RimsOfHoles(solid, rounds)
                Dim edges As New List(Of IpfcModelItem)
                Dim nowhere As New List(Of String)
                Dim placed = PlaceHoles(rims.Holes, projections, edges, nowhere)
                If nowhere.Count > 0 Then
                    warnings.Add($"No view looks at the open side of these holes, so they got no position: {String.Join(", ", nowhere.Distinct())}. Add the view with add_projected_view.")
                End If

                Dim scene = SceneOf(s, d, solid, map)
                Dim plan As New List(Of (V As IpfcView2D, Name As String, D As PositionDimension))
                Dim replace As New List(Of (View As String, D As ShownLinear))
                For Each target In chosen
                    Dim p = target.P
                    Dim bases As New List(Of ReferenceEdge)
                    For Each side In {sides(p.Name).X, sides(p.Name).Y}
                        Dim edge = OuterEdge(rims.Planes, p, side)
                        If edge.Edge Is Nothing Then
                            warnings.Add($"{p.Name}: the part has no straight edge at its {side} side, so that direction was left as it is. Try the other side with from_x / from_y.")
                            Continue For
                        End If
                        edges.Add(CType(CObj(edge.Edge), IpfcModelItem))
                        bases.Add(New ReferenceEdge(side = "left" OrElse side = "right", edge.At, edges.Count - 1, side & " edge"))
                    Next
                    Dim shown = LinearShown(shownBefore, scene.Dxf, p).Select(
                        Function(x)
                            Dim reason As String = Nothing
                            Return If(fixedOnes.TryGetValue(x.Symbol, reason), New ShownLinear(x.Symbol, x.Value, x.Horizontal, x.A, x.B, x.Text, reason), x)
                        End Function).ToList()
                    Dim holes As List(Of SheetHole) = Nothing
                    If Not placed.TryGetValue(p.Name, holes) Then holes = New List(Of SheetHole)
                    Dim others = scene.Views.Where(Function(x) x.Name <> p.Name).Select(Function(x) x.Box).ToList()
                    Dim found = BasePoint.Plan(p.Box, holes, bases, shown, AttachPoints(shown, p, rounds, rims.Planes, edges), others, sheet.Width, sheet.Height)
                    plan.AddRange(found.Add.Select(Function(x) (target.V, p.Name, x)))
                    replace.AddRange(found.Replace.Select(Function(x) (p.Name, x)))
                    For Each k In found.Kept
                        warnings.Add($"{p.Name}: {k.Dimension.Symbol} ({k.Dimension.Value}) still starts at the opposite side: {k.Reason}.")
                    Next
                Next
                If plan.Count > MaxPositionDimensions Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"This would need {plan.Count} new dimensions (limit {MaxPositionDimensions}); nothing was changed.",
                        "Give one view, or show the model's own dimensions first (show_model_dimensions): those that fit the base point are not repeated.")
                End If

                Dim added = CreatePositions(d, solid, plan, edges, projections, map, warnings)
                ' The old ones go only when the new ones of the same view and direction are there.
                Dim replaced As New List(Of DrawingDimensionInfo)
                For Each gone In replace.Where(Function(x) Not added.Failed.Contains((x.View, x.D.Horizontal)))
                    Dim old = FindShown(d, solid, gone.D.Symbol)
                    If old Is Nothing Then Continue For
                    replaced.Add(DescribeShown(old, map))
                    old.EraseFromModel2D()
                Next
                If added.Symbols.Count = 0 AndAlso replaced.Count = 0 Then warnings.Add("Nothing to change: the shown dimensions already start at the base point.")

                Dim undo As New List(Of UndoCall)
                If added.Symbols.Count > 0 Then undo.Add(New UndoCall("hide_drawing_dimensions", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"dimensions", added.Symbols}}))
                For Each g In replaced.GroupBy(Function(x) x.View)
                    undo.Add(New UndoCall("show_model_dimensions", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"view", g.Key}, {"dimensions", g.Select(Function(x) x.Symbol).ToList()}}))
                Next
                Return New BaseDimensionsResult With {
                    .Model = d.FileName, .Added = added.Shown, .Replaced = replaced,
                    .Base = projections.Select(Function(p) New BaseSide With {.View = p.Name, .X = sides(p.Name).X, .Y = sides(p.Name).Y}).ToList(),
                    .Undo = If(undo.Count = 0, Nothing, undo),
                    .Collisions = If(added.Symbols.Count = 0, Nothing, CollisionsOf(s, d, solid, map, added.Symbols)),
                    .Warnings = If(warnings.Count = 0, Nothing, warnings)}
            End Function, ct, New With {model, view, fromX, fromY, keep})
    End Function

    ''' <summary>Shown dimensions with their own tolerance or fit: another dimension would lose it.</summary>
    Private Function OwnTolerances(d As IpfcModel, solid As IpfcModel) As Dictionary(Of String, String)
        Dim result As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        Dim shown = ShownList(d, solid)
        For i = 0 To If(shown Is Nothing, 0, shown.Count) - 1
            Try
                Dim x = shown.Item(i)
                Dim b = CType(CObj(x), IpfcBaseDimension)
                Dim t = ToleranceOf(x.GetTolerance(), b.DimValue)
                If t.Upper.HasValue OrElse t.Lower.HasValue OrElse t.Fit IsNot Nothing Then result(b.Symbol) = "it has its own tolerance"
            Catch ex As Exception When IsUnreadable(ex)
                _log.LogDebug(ex, "Tolerance not readable")
            End Try
        Next
        Return result
    End Function

    ''' <summary>
    ''' What is at the ends of the shown dimensions: the center of a round edge that is a circle in this view (from any
    ''' feature, also a hole made as a cut), or a straight edge of a plane.
    ''' </summary>
    Private Function AttachPoints(shown As List(Of ShownLinear), p As ViewProjection, rounds As List(Of (Origin As Vec3, Edge As IpfcEdge, Mid As Vec3, Axis As Vec3)),
                                  planes As List(Of (Normal As Vec3, Origin As Vec3, Surface As IpfcSurface)), edges As List(Of IpfcModelItem)) As List(Of AttachPoint)
        Dim result As New List(Of AttachPoint)
        Dim circles = rounds.Where(Function(r) Math.Abs(r.Axis.Dot(p.TowardViewer)) > 0.9999).
            Select(Function(r) (At:=p.Project(r.Origin), r.Edge, Depth:=Math.Round(r.Mid.Dot(p.TowardViewer), 4))).OrderByDescending(Function(r) r.Depth).ToList()
        For Each x In shown
            For Each at In {x.A, x.B}
                If result.Any(Function(r) r.Horizontal = x.Horizontal AndAlso Math.Abs(r.At - at) < BasePoint.Tolerance) Then Continue For
                Dim circle = circles.FirstOrDefault(Function(c) Math.Abs(If(x.Horizontal, c.At.X, c.At.Y) - at) < BasePoint.Tolerance)
                If circle.Edge IsNot Nothing Then
                    edges.Add(CType(CObj(circle.Edge), IpfcModelItem))
                    result.Add(New AttachPoint(x.Horizontal, If(x.Horizontal, circle.At.X, circle.At.Y), edges.Count - 1, "hole center", True))
                    Continue For
                End If
                Dim edge = EdgeAt(planes, p, x.Horizontal, at)
                If edge.Edge Is Nothing Then Continue For
                edges.Add(CType(CObj(edge.Edge), IpfcModelItem))
                result.Add(New AttachPoint(x.Horizontal, edge.At, edges.Count - 1, "edge", False))
            Next
        Next
        Return result
    End Function

End Class
