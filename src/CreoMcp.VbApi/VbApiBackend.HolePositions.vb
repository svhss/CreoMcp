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
''' add_hole_position_dimensions: dimensions made in the drawing for where the holes are, in the view
''' that has their notes. Needed where the part has no such dimension (holes placed on a sketch or on datums).
''' </summary>
Partial Public Class VbApiBackend

    ''' <summary>More than this is a hole field: a table or the model's own dimensions read better.</summary>
    Private Const MaxPositionDimensions = 16

    Public Function AddHolePositionDimensionsAsync(model As String, view As String, fromX As String, fromY As String, ct As CancellationToken) As Task(Of HolePositionsResult) Implements Core.ICreoBackend.AddHolePositionDimensionsAsync
        Dim sides = HolePositions.ParseSides(fromX, fromY)
        Return RunAsync("add_hole_position_dimensions",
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

                Dim views = StraightViews(d, If(String.IsNullOrWhiteSpace(view), Nothing, {view}), map)
                If views.Count = 0 Then Throw New CreoException(ErrorCode.InvalidArgument, "No view looks straight at the part.", "Use a front, side, top or bottom view, not an isometric one.")

                ' Holes of the part, each in the view that sees its open side as a circle (the view of its note).
                Dim rims = RimsOfHoles(solid)
                Dim edges As New List(Of IpfcModelItem)
                Dim nowhere As New List(Of String)
                Dim projections = views.Select(Function(x) x.P).ToList()
                Dim placed = PlaceHoles(rims.Holes, projections, edges, nowhere)
                If rims.Holes.Count = 0 Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{solid.FileName} has no hole features.", "Holes made as extruded cuts have sketch dimensions: use show_model_dimensions.")
                End If
                If nowhere.Count > 0 Then
                    warnings.Add($"No view{If(String.IsNullOrWhiteSpace(view), "", " you asked for")} looks at the open side of these holes, so they got no position: {String.Join(", ", nowhere.Distinct())}. Add the view with add_projected_view, or omit view.")
                End If

                ' What the views already show, from Creo's drawn dimensions.
                Dim scene = SceneOf(s, d, solid, map)
                Dim shownBefore = ShownDimensions(d, solid, map)
                Dim plan As New List(Of (V As IpfcView2D, Name As String, D As PositionDimension))
                For Each target In views.Where(Function(x) placed.ContainsKey(x.P.Name))
                    Dim name = target.P.Name
                    Dim refs As New List(Of ReferenceEdge)
                    For Each side In {sides.X, sides.Y}
                        Dim edge = OuterEdge(rims.Planes, target.P, side)
                        If edge.Edge Is Nothing Then
                            warnings.Add($"{name}: the part has no straight edge at its {side} side, so the positions in that direction were left out. Try the other side with from_x / from_y.")
                            Continue For
                        End If
                        edges.Add(CType(CObj(edge.Edge), IpfcModelItem))
                        refs.Add(New ReferenceEdge(side = "left" OrElse side = "right", edge.At, edges.Count - 1, side & " edge"))
                    Next
                    Dim existing = LinearShown(shownBefore, scene.Dxf, target.P).Select(Function(x) New MeasuredPair(x.Horizontal, x.A, x.B, x.Text)).ToList()
                    Dim others = scene.Views.Where(Function(x) x.Name <> name).Select(Function(x) x.Box).ToList()
                    For Each x In HolePositions.Plan(target.P.Box, placed(name), refs, existing, others, sheet.Width, sheet.Height)
                        plan.Add((target.V, name, x))
                    Next
                Next
                If plan.Count > MaxPositionDimensions Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"The holes would need {plan.Count} position dimensions (limit {MaxPositionDimensions}); nothing was added.",
                        "Give one view, or show the model's own hole dimensions (e.g. a bolt circle) with show_model_dimensions: positions that are already shown are not repeated.")
                End If

                Dim added = CreatePositions(d, solid, plan, edges, projections, map, warnings)
                If plan.Count = 0 AndAlso placed.Count > 0 Then warnings.Add("Nothing to add: the views already give the positions of these holes.")
                Dim symbols = added.Symbols
                Return New HolePositionsResult With {
                    .Model = d.FileName, .Added = added.Shown,
                    .Undo = If(symbols.Count = 0, Nothing, New UndoCall("hide_drawing_dimensions", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"dimensions", symbols}})),
                    .Collisions = If(symbols.Count = 0, Nothing, CollisionsOf(s, d, solid, map, symbols)),
                    .Warnings = If(warnings.Count = 0, Nothing, warnings)}
            End Function, ct, New With {model, view, fromX, fromY})
    End Function

    ''' <summary>The views that look straight at the part (front, side, top...).</summary>
    Private Shared Function StraightViews(d As IpfcModel, names As IReadOnlyList(Of String), map As SheetMap) As List(Of (V As IpfcView2D, P As ViewProjection))
        Dim views As New List(Of (V As IpfcView2D, P As ViewProjection))
        For Each v In NamedViews(d, names)
            Dim info = ViewInfo(v, "", map)
            If info.Center Is Nothing Then Continue For
            Dim p = Projection(v, info, map)
            If p.AlongModelAxis Then views.Add((v, p))
        Next
        Return views
    End Function

    ''' <summary>Each hole in the view that sees its open side as a circle; its rim goes into <paramref name="edges"/>.</summary>
    Private Shared Function PlaceHoles(holes As List(Of HoleRims), projections As List(Of ViewProjection), edges As List(Of IpfcModelItem), nowhere As List(Of String)) As Dictionary(Of String, List(Of SheetHole))
        Dim placed As New Dictionary(Of String, List(Of SheetHole))
        For Each h In holes
            Dim target = HoleNotes.ChooseView(h.Axis, projections)
            If target Is Nothing OrElse Not target.Circle OrElse target.Hidden Then
                nowhere.Add(h.Label)
                Continue For
            End If
            Dim p = projections.First(Function(x) x.Name = target.View)
            If Not placed.ContainsKey(target.View) Then placed(target.View) = New List(Of SheetHole)
            For Each place In h.Places
                Dim center = p.Project(place.Origin)
                If placed(target.View).Any(Function(x) x.Center.DistanceTo(center) < HolePositions.Tolerance) Then Continue For
                Dim rim = place.Arcs.OrderByDescending(Function(a) Math.Round(a.Mid.Dot(p.TowardViewer), 4)).ThenBy(Function(a) a.Radius).FirstOrDefault()
                If rim.Edge Is Nothing Then Continue For
                edges.Add(CType(CObj(rim.Edge), IpfcModelItem))
                placed(target.View).Add(New SheetHole(h.Label, center, edges.Count - 1))
            Next
        Next
        Return placed
    End Function

    ''' <summary>The linear dimensions of a view with their ends on the sheet, from Creo's drawn dimensions.</summary>
    Private Shared Function LinearShown(shown As List(Of DrawingDimensionInfo), dxf As Dictionary(Of String, DxfDimension), p As ViewProjection) As List(Of ShownLinear)
        Dim result As New List(Of ShownLinear)
        For Each x In shown.Where(Function(y) y.View = p.Name AndAlso y.Type = "linear" AndAlso y.Position IsNot Nothing)
            Dim g As DxfDimension = Nothing
            If Not dxf.TryGetValue(x.Symbol, g) OrElse Not g.P13.HasValue OrElse Not g.P14.HasValue Then Continue For
            Dim a = g.P13.Value, b = g.P14.Value
            ' The measured value tells the direction (extension lines may start anywhere across it).
            Dim dx = Math.Abs(a.X - b.X), dy = Math.Abs(a.Y - b.Y), size = x.Value * p.Scale
            Dim text = New Point2(x.Position(0), x.Position(1))
            If Math.Abs(dx - size) < 0.1 AndAlso (g.Angle Mod 180) < 1 Then
                result.Add(New ShownLinear(x.Symbol, x.Value, True, a.X, b.X, text))
            ElseIf Math.Abs(dy - size) < 0.1 Then
                result.Add(New ShownLinear(x.Symbol, x.Value, False, a.Y, b.Y, text))
            End If
        Next
        Return result
    End Function

    ''' <summary>Creates the planned dimensions, regenerates the drawing and describes them; problems go into the warnings.</summary>
    Private Function CreatePositions(d As IpfcModel, solid As IpfcModel, plan As List(Of (V As IpfcView2D, Name As String, D As PositionDimension)), edges As List(Of IpfcModelItem),
                                     projections As List(Of ViewProjection), map As SheetMap, warnings As List(Of String)) As (Symbols As List(Of String), Shown As List(Of HolePositionInfo), Failed As HashSet(Of (String, Boolean)))
        Dim failed As New HashSet(Of (String, Boolean))
        Dim wasModified = solid.IsModified
        Dim added As New List(Of (Symbol As String, D As PositionDimension))
        For Each x In plan
            Try
                added.Add((CreatePositionDimension(d, x.V, x.D, edges, map), x.D))
            Catch ex As Runtime.InteropServices.COMException
                _log.LogInformation(ex, "Position dimension from {From} to {To} not created", x.D.From, x.D.To)
                failed.Add((x.Name, x.D.Horizontal))
                warnings.Add($"{x.Name}: Creo refused the dimension from {x.D.From} to {x.D.To} ({ex.Message}).")
            End Try
        Next
        Dim result As New List(Of HolePositionInfo)
        If added.Count > 0 Then
            CType(CObj(d), IpfcModel2D).Regenerate()
            Dim now = ShownDimensions(d, solid, map)
            For Each a In added
                Dim x = now.FirstOrDefault(Function(y) y.Symbol = a.Symbol)
                If x Is Nothing Then
                    warnings.Add($"{a.Symbol} was created but Creo does not list it as shown.")
                    Continue For
                End If
                Dim expected = Math.Abs(a.D.A - a.D.B) / projections.First(Function(p) p.Name = x.View).Scale
                If Math.Abs(expected - x.Value) > 0.01 Then warnings.Add($"{a.Symbol} measures {x.Value}, but {Math.Round(expected, 3)} was expected: check it.")
                result.Add(New HolePositionInfo With {.Symbol = x.Symbol, .Value = x.Value, .View = x.View, .Position = x.Position,
                    .Direction = If(a.D.Horizontal, "horizontal", "vertical"), .From = a.D.From, .To = a.D.To})
            Next
            If solid.IsModified AndAlso Not wasModified Then
                warnings.Add($"Creo stores these dimensions in {solid.FileName} (config option create_drawing_dims_only no), so the part is modified now too: save it together with the drawing. Its geometry did not change.")
            End If
            warnings.Add("Check with export_image; move texts with move_drawing_dimension(s).")
        End If
        Return (added.Select(Function(a) a.Symbol).ToList(), result, failed)
    End Function

    ''' <summary>Creates one linear dimension and returns its symbol. Do not read IsAssociative on it: it throws.</summary>
    Private Shared Function CreatePositionDimension(d As IpfcModel, v As IpfcView2D, x As PositionDimension, edges As List(Of IpfcModelItem), map As SheetMap) As String
        Dim attachments As New CpfcSelections()
        Dim senses As New CpfcDimensionSenses()
        Dim picker As New CMpfcSelect()
        For Each e In {(Key:=x.FromKey, Hole:=x.FromHole), (Key:=x.ToKey, Hole:=x.ToHole)}
            Dim sel = picker.CreateModelItemSelection(edges(e.Key), Nothing)
            sel.SelView2D = v
            attachments.Append(sel)
            If e.Hole Then
                senses.Append((New CCpfcPointDimensionSense()).Create(EpfcDimensionPointType.EpfcDIMPOINT_CENTER))
            Else
                senses.Append((New CCpfcEmptyDimensionSense()).Create())
            End If
        Next
        Dim at = map.ToScreen(x.Text.X, x.Text.Y)
        Dim text As New CpfcVector2D()
        text.Set(0, at.X)
        text.Set(1, at.Y)
        Dim hint = If(x.Horizontal, EpfcOrientationHint.EpfcORIENTHINT_HORIZONTAL, EpfcOrientationHint.EpfcORIENTHINT_VERTICAL)
        Dim made = CType(CObj(d), IpfcModel2D).CreateDrawingDimension((New CCpfcDrawingDimCreateInstructions()).Create(attachments, senses, text, hint))
        Return CType(CObj(made), IpfcBaseDimension).Symbol
    End Function

    ''' <summary>A hole feature with the places of its holes (one feature can drill several).</summary>
    Private NotInheritable Class HoleRims
        Public Property Label As String
        Public Property Axis As HoleAxis
        Public ReadOnly Property Places As New List(Of (Origin As Vec3, Arcs As List(Of (Edge As IpfcEdge, Mid As Vec3, Radius As Double))))
    End Class

    ''' <summary>
    ''' The holes with their round edges, and the part's planes. Edges come from the active surfaces: the part's own edge
    ''' list also has consumed ones.
    ''' </summary>
    ''' <param name="rounds">Collects the round edges of every feature too (holes made as cuts, slots), when given.</param>
    Private Function RimsOfHoles(solid As IpfcModel, Optional rounds As List(Of (Origin As Vec3, Edge As IpfcEdge, Mid As Vec3, Axis As Vec3)) = Nothing) As (Holes As List(Of HoleRims), Planes As List(Of (Normal As Vec3, Origin As Vec3, Surface As IpfcSurface)))
        Dim holes As New Dictionary(Of Integer, HoleRims)
        Dim planes As New List(Of (Normal As Vec3, Origin As Vec3, Surface As IpfcSurface))
        Dim ids As New HashSet(Of Integer)
        Dim features = CType(CObj(solid), IpfcSolid).ListFeaturesByType(True, EpfcFeatureType.EpfcFEATTYPE_HOLE)
        If features IsNot Nothing Then
            For i = 0 To features.Count - 1
                ids.Add(CType(CObj(features.Item(i)), IpfcModelItem).Id)
            Next
        End If
        If ids.Count = 0 AndAlso rounds Is Nothing Then Return (New List(Of HoleRims), planes)
        Dim axes = If(ids.Count = 0, New Dictionary(Of Integer, HoleAxis), HoleAxes(solid, ids))
        Dim notes = If(ids.Count = 0, New Dictionary(Of Integer, String), HolesWithNotes(solid, New List(Of String)).ToDictionary(Function(h) h.Id, Function(h) h.Text))
        Dim surfaces = CType(CObj(solid), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_SURFACE)
        For i = 0 To If(surfaces Is Nothing, 0, surfaces.Count) - 1
            Try
                Dim srf = TryCast(surfaces.Item(i), IpfcSurface)
                If srf Is Nothing Then Continue For
                Dim kind = CType(srf.GetSurfaceType(), EpfcSurfaceType)
                If kind = EpfcSurfaceType.EpfcSURFACE_PLANE Then
                    Dim cs = CType(CObj(srf), IpfcTransformedSurface).CoordSys
                    planes.Add((V3(cs.GetZAxis()), V3(cs.GetOrigin()), srf))
                    Continue For
                End If
                If kind <> EpfcSurfaceType.EpfcSURFACE_CYLINDER Then Continue For
                If rounds IsNot Nothing Then
                    Dim cylinder = CType(CObj(srf), IpfcTransformedSurface).CoordSys
                    Dim along = V3(cylinder.GetZAxis()).Unit
                    For Each e In EdgesOf(srf)
                        If Not e.Straight AndAlso Math.Abs((e.A - e.Mid).Dot(along)) < 0.001 Then rounds.Add((V3(cylinder.GetOrigin()), e.Edge, e.Mid, along))
                    Next
                End If
                Dim f = srf.GetFeature()
                If f Is Nothing Then Continue For
                Dim id = CType(CObj(f), IpfcModelItem).Id
                Dim axis As HoleAxis = Nothing
                If Not ids.Contains(id) OrElse Not axes.TryGetValue(id, axis) Then Continue For
                Dim frame = CType(CObj(srf), IpfcTransformedSurface).CoordSys
                Dim radius = CType(CObj(srf), IpfcCylinder).Radius
                Dim origin = V3(frame.GetOrigin())
                If radius < 0.001 OrElse Math.Abs(V3(frame.GetZAxis()).Unit.Dot(axis.Opening)) < 0.9999 Then Continue For

                Dim hole As HoleRims = Nothing
                If Not holes.TryGetValue(id, hole) Then
                    Dim text As String = Nothing
                    notes.TryGetValue(id, text)
                    hole = New HoleRims With {.Label = If(text, $"⌀{Math.Round(2 * radius, 3).ToString(Globalization.CultureInfo.InvariantCulture)} hole"), .Axis = axis}
                    holes(id) = hole
                End If
                Dim place = hole.Places.FindIndex(Function(x) (x.Origin - origin).Cross(axis.Opening).Length < 0.001)
                If place < 0 Then
                    hole.Places.Add((origin, New List(Of (Edge As IpfcEdge, Mid As Vec3, Radius As Double))))
                    place = hole.Places.Count - 1
                End If
                For Each e In EdgesOf(srf)
                    ' A rim lies in one plane across the axis; the seams of the cylinder run along it.
                    If Not e.Straight AndAlso Math.Abs((e.A - e.Mid).Dot(axis.Opening)) < 0.001 Then hole.Places(place).Arcs.Add((e.Edge, e.Mid, radius))
                Next
            Catch ex As Exception
                _log.LogDebug(ex, "Surface not readable")
            End Try
        Next
        Return (holes.Values.ToList(), planes)
    End Function

    Private Shared Function EdgesOf(srf As IpfcSurface) As List(Of (Edge As IpfcEdge, A As Vec3, Mid As Vec3, B As Vec3, Straight As Boolean))
        Dim result As New List(Of (Edge As IpfcEdge, A As Vec3, Mid As Vec3, B As Vec3, Straight As Boolean))
        Dim contours = srf.ListContours()
        For i = 0 To If(contours Is Nothing, 0, contours.Count) - 1
            Dim list = contours.Item(i).ListElements()
            For k = 0 To If(list Is Nothing, 0, list.Count) - 1
                Dim edge = list.Item(k)
                Dim curve = CType(CObj(edge), IpfcGeomCurve)
                Dim a = V3(curve.Eval3DData(0.0).Point), m = V3(curve.Eval3DData(0.5).Point), b = V3(curve.Eval3DData(1.0).Point)
                result.Add((edge, a, m, b, ((a + b) * 0.5 - m).Length < 0.0001))
            Next
        Next
        Return result
    End Function

    ''' <summary>The straight edge at a side of the view's outline (left, right, bottom, top) that is nearest to the viewer.</summary>
    Private Function OuterEdge(planes As List(Of (Normal As Vec3, Origin As Vec3, Surface As IpfcSurface)), p As ViewProjection, side As String) As (Edge As IpfcEdge, At As Double)
        Dim at = If(side = "left", p.Box.MinX, If(side = "right", p.Box.MaxX, If(side = "bottom", p.Box.MinY, p.Box.MaxY)))
        Return EdgeAt(planes, p, side = "left" OrElse side = "right", at)
    End Function

    ''' <summary>The straight edge of a plane at this place across the view that is nearest to the viewer.</summary>
    Private Function EdgeAt(planes As List(Of (Normal As Vec3, Origin As Vec3, Surface As IpfcSurface)), p As ViewProjection, horizontal As Boolean, at As Double) As (Edge As IpfcEdge, At As Double)
        Dim row = If(horizontal, p.RowX, p.RowY)
        Dim direction = New Vec3(row(0), row(1), row(2)).Unit
        Dim best As IpfcEdge = Nothing
        Dim bestAt = at, bestDepth = Double.MinValue, bestLength = 0.0
        For Each plane In planes
            If Math.Abs(plane.Normal.Unit.Dot(direction)) < 0.9999 Then Continue For
            Dim q = p.Project(plane.Origin)
            Dim here = If(horizontal, q.X, q.Y)
            If Math.Abs(here - at) > 0.1 Then Continue For
            Try
                For Each e In EdgesOf(plane.Surface).Where(Function(x) x.Straight)
                    Dim length = p.Project(e.A).DistanceTo(p.Project(e.B))
                    If length < 0.5 Then Continue For
                    Dim depth = Math.Round(e.Mid.Dot(p.TowardViewer), 4)
                    If depth > bestDepth OrElse (depth = bestDepth AndAlso length > bestLength) Then
                        best = e.Edge : bestAt = here : bestDepth = depth : bestLength = length
                    End If
                Next
            Catch ex As Exception
                _log.LogDebug(ex, "Edges of a plane not readable")
            End Try
        Next
        Return (best, bestAt)
    End Function

End Class
