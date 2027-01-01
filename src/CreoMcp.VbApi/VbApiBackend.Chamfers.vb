Option Strict On
Option Explicit On

Imports System.Threading
Imports CreoMcp.Core
Imports CreoMcp.Core.Drawing
Imports CreoMcp.Core.DrawingLibrary
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports Microsoft.Extensions.Logging
Imports pfcls

''' <summary>
''' dimension_chamfers: a linear dimension with "x45°" behind it instead of Creo's own chamfer
''' dimension. Where it goes is in Core.Drawing.Chamfers; here are the chamfer faces and the change itself.
''' </summary>
Partial Public Class VbApiBackend

    Public Function DimensionChamfersAsync(model As String, view As String, ct As CancellationToken) As Task(Of ChamferDimensionsResult) Implements Core.ICreoBackend.DimensionChamfersAsync
        Return RunAsync("dimension_chamfers",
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

                Dim views = StraightViews(d, If(String.IsNullOrWhiteSpace(view), Nothing, {view}), map).
                    OrderBy(Function(x) If(String.Equals(x.P.Name, "main_view", StringComparison.OrdinalIgnoreCase), 0, 1)).ToList()
                If views.Count = 0 Then Throw New CreoException(ErrorCode.InvalidArgument, "No view looks straight at the part.", "Use a front, side, top or bottom view, not an isometric one.")

                Dim edges As New List(Of IpfcModelItem)
                Dim faces = ChamferFaces(solid, edges)
                If faces.Count = 0 Then
                    warnings.Add($"{solid.FileName} has no chamfer features (a chamfer drawn in a sketch has sketch dimensions: show_model_dimensions).")
                    Return New ChamferDimensionsResult With {.Model = d.FileName, .Added = New List(Of ChamferDimensionInfo), .Replaced = New List(Of DrawingDimensionInfo), .Warnings = warnings}
                End If
                Dim other = faces.Where(Function(f) f.Size Is Nothing).Select(Function(f) f.Feature).Distinct().ToList()
                If other.Count > 0 Then warnings.Add($"Not a plain 45° chamfer, so left as it is: feature {String.Join(", ", other)}. Show its model dimensions with show_model_dimensions.")

                ' What the drawing already says about them: a dimension with x45° is done, the model's own one gives way.
                Dim owners = ChamferDimensionOwners(solid, faces.Select(Function(f) f.Feature).Distinct())
                Dim tolerances = OwnTolerances(d, solid)
                Dim shownBefore = ShownDimensions(d, solid, map)
                Dim suffixed = SuffixedSymbols(d, solid)
                Dim todo As New List(Of ChamferFace)
                Dim old As New List(Of DrawingDimensionInfo)
                For Each g In faces.Where(Function(f) f.Size.HasValue).GroupBy(Function(f) Math.Round(f.Size.Value, 3))
                    Dim size = g.Key
                    Dim ids = g.Select(Function(f) f.Feature).ToHashSet()
                    Dim done = shownBefore.FirstOrDefault(Function(x) suffixed.Contains(x.Symbol) AndAlso Math.Abs(x.Value - size) < 0.001)
                    If done IsNot Nothing Then
                        warnings.Add($"The {size.ToString(Globalization.CultureInfo.InvariantCulture)} mm chamfer already has its dimension ({done.Symbol}).")
                        Continue For
                    End If
                    Dim own = shownBefore.Where(
                        Function(x)
                            Dim feature = 0
                            Return owners.TryGetValue(x.Symbol, feature) AndAlso ids.Contains(feature) AndAlso Not other.Contains(feature) AndAlso
                                Math.Abs(x.Value - If(x.Type = "angular", 45, size)) < 0.001
                        End Function).ToList()
                    Dim exact = own.FirstOrDefault(Function(x) tolerances.ContainsKey(x.Symbol))
                    If exact IsNot Nothing Then
                        warnings.Add($"{exact.Symbol} ({exact.Value}) stays: it has its own tolerance, which a new dimension would lose.")
                        Continue For
                    End If
                    todo.AddRange(g)
                    old.AddRange(own)
                Next

                Dim scene = SceneOf(s, d, solid, map)
                Dim staying = shownBefore.Where(Function(x) Not old.Any(Function(o) o.Symbol = x.Symbol)).ToList()
                Dim targets = views.Select(Function(v) New ChamferView(v.P,
                    LinearShown(staying, scene.Dxf, v.P).Select(Function(x) New MeasuredPair(x.Horizontal, x.A, x.B, x.Text)).ToList())).ToList()
                Dim planned = Chamfers.Plan(todo, targets, scene.Views.Select(Function(x) x.Box).ToList(), sheet.Width, sheet.Height)
                If planned.Nowhere.Count > 0 Then
                    warnings.Add($"No view{If(String.IsNullOrWhiteSpace(view), "", " you asked for")} shows these chamfers from the side: {String.Join(", ", planned.Nowhere.Select(Function(x) x.ToString(Globalization.CultureInfo.InvariantCulture)))} mm. Omit view, or add one with add_projected_view.")
                End If

                Dim wasModified = solid.IsModified
                Dim made As New List(Of (Symbol As String, D As ChamferDimension))
                For Each x In planned.Add
                    Try
                        made.Add((CreateChamferDimension(d, views.First(Function(v) v.P.Name = x.View).V, x, edges, map), x))
                    Catch ex As Runtime.InteropServices.COMException
                        _log.LogInformation(ex, "Chamfer dimension of {Size} not created", x.Size)
                        warnings.Add($"{x.View}: Creo refused the dimension of the {x.Size.ToString(Globalization.CultureInfo.InvariantCulture)} mm chamfer ({ex.Message}).")
                    End Try
                Next

                ' The old ones go only when the new one is there.
                Dim replaced As New List(Of DrawingDimensionInfo)
                Dim covered = made.SelectMany(Function(m) m.D.Features.Select(Function(f) (Feature:=f, Size:=Math.Round(m.D.Size, 3)))).ToHashSet()
                For Each gone In old.Where(Function(x) covered.Any(Function(c) c.Feature = owners(x.Symbol) AndAlso (x.Type = "angular" OrElse Math.Abs(c.Size - x.Value) < 0.001)))
                    Dim target = FindShown(d, solid, gone.Symbol)
                    If target Is Nothing Then Continue For
                    replaced.Add(gone)
                    target.EraseFromModel2D()
                Next

                Dim added As New List(Of ChamferDimensionInfo)
                If made.Count > 0 Then
                    CType(CObj(d), IpfcModel2D).Regenerate()
                    Dim now = ShownDimensions(d, solid, map)
                    For Each m In made
                        Dim x = now.FirstOrDefault(Function(y) y.Symbol = m.Symbol)
                        If x Is Nothing Then
                            warnings.Add($"{m.Symbol} was created but Creo does not list it as shown.")
                            Continue For
                        End If
                        If Math.Abs(m.D.Size - x.Value) > 0.01 Then warnings.Add($"{m.Symbol} measures {x.Value}, but {Math.Round(m.D.Size, 3)} was expected: check it.")
                        added.Add(New ChamferDimensionInfo With {.Symbol = x.Symbol, .Value = x.Value, .Count = m.D.Count, .View = x.View, .Position = x.Position,
                            .Text = $"{Math.Round(x.Value, 3).ToString(Globalization.CultureInfo.InvariantCulture)}x45°{If(m.D.Count > 1, $" ({m.D.Count}x)", "")}"})
                    Next
                    If solid.IsModified AndAlso Not wasModified Then
                        warnings.Add($"Creo stores these dimensions in {solid.FileName} (config option create_drawing_dims_only no), so the part is modified now too: save it together with the drawing. Its geometry did not change.")
                    End If
                    warnings.Add("Check with export_image; move texts with move_drawing_dimension(s).")
                End If

                Dim symbols = made.Select(Function(m) m.Symbol).ToList()
                Dim undo As New List(Of UndoCall)
                If symbols.Count > 0 Then undo.Add(New UndoCall("hide_drawing_dimensions", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"dimensions", symbols}}))
                For Each g In replaced.GroupBy(Function(x) x.View)
                    undo.Add(New UndoCall("show_model_dimensions", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"view", g.Key}, {"dimensions", g.Select(Function(x) x.Symbol).ToList()}}))
                Next
                Return New ChamferDimensionsResult With {
                    .Model = d.FileName, .Added = added, .Replaced = replaced, .Undo = If(undo.Count = 0, Nothing, undo),
                    .Collisions = If(symbols.Count = 0, Nothing, CollisionsOf(s, d, solid, map, symbols)),
                    .Warnings = If(warnings.Count = 0, Nothing, warnings)}
            End Function, ct, New With {model, view})
    End Function

    ''' <summary>The flat and conical faces of the part's chamfer features; their edges go into <paramref name="edges"/>.</summary>
    Private Function ChamferFaces(solid As IpfcModel, edges As List(Of IpfcModelItem)) As List(Of ChamferFace)
        Dim result As New List(Of ChamferFace)
        Dim surfaces = CType(CObj(solid), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_SURFACE)
        For i = 0 To If(surfaces Is Nothing, 0, surfaces.Count) - 1
            Try
                Dim srf = TryCast(surfaces.Item(i), IpfcSurface)
                If srf Is Nothing Then Continue For
                Dim f = TryCast(srf.GetFeature(), IpfcFeature)
                If f Is Nothing OrElse CType(f.FeatType, EpfcFeatureType) <> EpfcFeatureType.EpfcFEATTYPE_CHAMFER Then Continue For
                Dim kind = CType(srf.GetSurfaceType(), EpfcSurfaceType)
                If kind <> EpfcSurfaceType.EpfcSURFACE_PLANE AndAlso kind <> EpfcSurfaceType.EpfcSURFACE_CONE Then Continue For
                Dim frame = CType(CObj(srf), IpfcTransformedSurface).CoordSys
                Dim direction = V3(frame.GetZAxis()).Unit, origin = V3(frame.GetOrigin())
                Dim flat As New List(Of ChamferEdge)
                Dim rims As New List(Of ChamferRim)
                Dim corners As New List(Of Vec3)
                For Each e In EdgesOf(srf)
                    corners.Add(e.A)
                    corners.Add(e.B)
                    If kind = EpfcSurfaceType.EpfcSURFACE_PLANE Then
                        If Not e.Straight Then Continue For
                        edges.Add(CType(CObj(e.Edge), IpfcModelItem))
                        flat.Add(New ChamferEdge(e.A, e.B, edges.Count - 1))
                    ElseIf Not e.Straight AndAlso Math.Abs((e.A - e.Mid).Dot(direction)) < 0.001 Then
                        Dim center = origin + direction * (e.A - origin).Dot(direction)
                        edges.Add(CType(CObj(e.Edge), IpfcModelItem))
                        rims.Add(New ChamferRim(center, (e.A - center).Length, edges.Count - 1))
                    End If
                Next
                result.Add(New ChamferFace(CType(CObj(f), IpfcModelItem).Id, direction, flat, rims, corners))
            Catch ex As Exception When IsUnreadable(ex)
                _log.LogDebug(ex, "Chamfer surface not readable")
            End Try
        Next
        Return result
    End Function

    ''' <summary>Which chamfer feature each of the model's chamfer dimensions belongs to, by symbol.</summary>
    Private Function ChamferDimensionOwners(solid As IpfcModel, features As IEnumerable(Of Integer)) As Dictionary(Of String, Integer)
        Dim result As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
        For Each id In features
            Dim items = CType(CObj(solid), IpfcSolid).GetFeatureById(id).ListSubItems(EpfcModelItemType.EpfcITEM_DIMENSION)
            For i = 0 To If(items Is Nothing, 0, items.Count) - 1
                result(CType(CObj(items.Item(i)), IpfcBaseDimension).Symbol) = id
            Next
        Next
        Return result
    End Function

    ''' <summary>The shown dimensions that already read "...x45°".</summary>
    Private Function SuffixedSymbols(d As IpfcModel, solid As IpfcModel) As HashSet(Of String)
        Dim result As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim shown = ShownList(d, solid)
        For i = 0 To If(shown Is Nothing, 0, shown.Count) - 1
            Try
                Dim x = CType(CObj(shown.Item(i)), IpfcBaseDimension)
                Dim lines As New List(Of String)
                For k = 0 To x.Texts.Count - 1
                    lines.Add(x.Texts.Item(k))
                Next
                If DimensionPurposes.IsChamferSuffix(DimensionText.Parse(lines).Suffix) Then result.Add(x.Symbol)
            Catch ex As Exception When IsUnreadable(ex)
                _log.LogDebug(ex, "Text of a dimension not readable")
            End Try
        Next
        Return result
    End Function

    ''' <summary>Creates the dimension between the ends of the sloped line and writes "x45°" (and the count) behind its value.</summary>
    Private Shared Function CreateChamferDimension(d As IpfcModel, v As IpfcView2D, x As ChamferDimension, edges As List(Of IpfcModelItem), map As SheetMap) As String
        Dim attachments As New CpfcSelections()
        Dim senses As New CpfcDimensionSenses()
        Dim picker As New CMpfcSelect()
        For Each e In {(Key:=x.KeyA, Point:=EpfcDimensionPointType.EpfcDIMPOINT_END1), (Key:=x.KeyB, Point:=EpfcDimensionPointType.EpfcDIMPOINT_END2)}
            Dim sel = picker.CreateModelItemSelection(edges(e.Key), Nothing)
            sel.SelView2D = v
            attachments.Append(sel)
            ' One sloped edge: its two ends. Two round edges: seen from the side each is a line of its own.
            If x.KeyA = x.KeyB Then
                senses.Append((New CCpfcPointDimensionSense()).Create(e.Point))
            Else
                senses.Append((New CCpfcEmptyDimensionSense()).Create())
            End If
        Next
        Dim at = map.ToScreen(x.Text.X, x.Text.Y)
        Dim text As New CpfcVector2D()
        text.Set(0, at.X)
        text.Set(1, at.Y)
        Dim hint = If(x.Horizontal, EpfcOrientationHint.EpfcORIENTHINT_HORIZONTAL, EpfcOrientationHint.EpfcORIENTHINT_VERTICAL)
        Dim made = CType(CObj(CType(CObj(d), IpfcModel2D).CreateDrawingDimension((New CCpfcDrawingDimCreateInstructions()).Create(attachments, senses, text, hint))), IpfcBaseDimension)

        ' As the user's drawings have it: the degree sign is "$" in the symbol font (between characters 1 and 2), the
        ' count is a second line. Creo ends each line with a line feed; left in, it shows as a gap before the x.
        Dim lines = made.Texts
        lines.Set(0, lines.Item(0).TrimEnd(ChrW(10), ChrW(13)) & "x45" & ChrW(1) & "$" & ChrW(2))
        If x.Count > 1 Then lines.Append($"({x.Count}x)")
        made.Texts = lines
        Return made.Symbol
    End Function

End Class
