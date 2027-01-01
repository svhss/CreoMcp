Option Strict On
Option Explicit On

Imports System.Threading
Imports CreoMcp.Core
Imports CreoMcp.Core.Drawing
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Names
Imports Microsoft.Extensions.Logging
Imports pfcls

''' <summary>
''' Centerlines: the VB API cannot show model axes in a drawing view, so the server draws them as
''' detail lines in Creo's centerline font from the part's cylindrical surfaces and each view's transform.
''' </summary>
Partial Public Class VbApiBackend

    ''' <summary>Creo's line font for centerlines.</summary>
    Private Const CenterFont = "CTRLFONT"

    Public Function AddCenterLinesAsync(model As String, view As String, ct As CancellationToken) As Task(Of CenterLinesResult) Implements Core.ICreoBackend.AddCenterLinesAsync
        Return RunAsync("add_center_lines",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                If solid Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no part or assembly.", "Create the drawing with new_drawing_from_template.")
                End If
                Dim map = SheetMapOf(CType(CObj(d), IpfcSheetOwner))

                Dim cylinders As New List(Of Cylinder)
                Dim surfaces = CType(CObj(solid), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_SURFACE)
                If surfaces IsNot Nothing Then
                    For i = 0 To surfaces.Count - 1
                        Try
                            Dim srf = TryCast(surfaces.Item(i), IpfcSurface)
                            If srf Is Nothing OrElse srf.GetSurfaceType() <> CInt(EpfcSurfaceType.EpfcSURFACE_CYLINDER) Then Continue For
                            Dim cs = CType(CObj(srf), IpfcTransformedSurface).CoordSys
                            Dim box = srf.GetXYZExtents()
                            cylinders.Add(New Cylinder(V3(cs.GetOrigin()), V3(cs.GetZAxis()), CType(CObj(srf), IpfcCylinder).Radius, V3(box.Item(0)), V3(box.Item(1))))
                        Catch ex As Exception
                            _log.LogDebug(ex, "Surface not readable as a cylinder")
                        End Try
                    Next
                End If
                Dim axes = CenterLines.GroupAxes(cylinders)

                Dim views As New List(Of (V As IpfcView2D, P As ViewProjection))
                Dim all = CType(CObj(d), IpfcModel2D).List2DViews()
                If all IsNot Nothing Then
                    For i = 0 To all.Count - 1
                        Dim v = all.Item(i)
                        Dim info = ViewInfo(v, "", map)
                        If info.Center Is Nothing Then Continue For
                        views.Add((v, Projection(v, info, map)))
                    Next
                End If
                If Not String.IsNullOrWhiteSpace(view) Then
                    Dim name = NameMatch.Find(views.Select(Function(x) x.V.Name).ToList(), view)
                    If name Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{view}'.",
                            $"Use one of: {String.Join(", ", views.Select(Function(x) x.V.Name))}; or omit view for all views.")
                    End If
                    views = views.Where(Function(x) x.V.Name = name).ToList()
                End If

                Dim owner = CType(CObj(d), IpfcDetailItemOwner)
                Dim existing = DrawnCenterLines(owner, map).Select(Function(x) x.Line).ToList()
                Dim plan = CenterLines.Plan(axes, views.Select(Function(x) x.P).ToList(), existing)
                Dim created As New List(Of CenterLineInfo)
                For Each l In plan.Lines
                    Dim v = views.First(Function(x) x.V.Name = l.View).V
                    Dim line = (New CCpfcLineDescriptor()).Create(ScreenPoint({l.Line.A.X, l.Line.A.Y}, map), ScreenPoint({l.Line.B.X, l.Line.B.Y}, map))
                    Dim instr = (New CCpfcDetailEntityInstructions()).Create(CType(CObj(line), IpfcCurveDescriptor), v)
                    instr.FontName = CenterFont
                    Dim item = owner.CreateDetailItem(CType(CObj(instr), IpfcDetailCreateInstructions))
                    Try
                        CType(CObj(item), IpfcDetailEntityItem).Draw()
                    Catch ex As Exception
                        _log.LogDebug(ex, "Draw of a centerline failed (it shows after a repaint)")
                    End Try
                    created.Add(New CenterLineInfo With {.Id = CType(CObj(item), IpfcModelItem).Id, .View = l.View, .Kind = l.Kind,
                        .From = {Math.Round(l.Line.A.X, 2), Math.Round(l.Line.A.Y, 2)}, .To = {Math.Round(l.Line.B.X, 2), Math.Round(l.Line.B.Y, 2)}})
                Next
                Dim warnings As New List(Of String)
                If axes.Count = 0 Then warnings.Add($"{solid.FileName} has no full cylindrical surfaces (holes, pins, bosses), so there is nothing to draw.")
                If existing.Count > 0 Then warnings.Add($"{existing.Count} centerline(s) were already drawn; they were kept and not drawn twice.")
                warnings.Add("The centerlines are detail lines: they do not follow later model changes. After a change, remove them (undo) and add them again.")
                Return New CenterLinesResult With {
                    .Model = d.FileName, .Created = created, .Skipped = plan.Skipped, .Warnings = warnings,
                    .Undo = If(created.Count = 0, Nothing,
                        New UndoCall("remove_center_lines", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"ids", created.Select(Function(c) c.Id).ToList()}}))}
            End Function, ct, New With {model, view})
    End Function

    Public Function RemoveCenterLinesAsync(model As String, ids As IReadOnlyList(Of Integer), ct As CancellationToken) As Task(Of RemoveCenterLinesResult) Implements Core.ICreoBackend.RemoveCenterLinesAsync
        If ids Is Nothing OrElse ids.Count = 0 Then
            Throw New CreoException(ErrorCode.InvalidArgument, "ids is empty.", "Give the ids from add_center_lines (its undo has them).")
        End If
        Return RunAsync("remove_center_lines",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ShowAndActivate(s, d)
                Dim owner = CType(CObj(d), IpfcDetailItemOwner)
                Dim wanted As New HashSet(Of Integer)(ids)
                Dim removed As New List(Of Integer)
                Dim items = owner.ListDetailItems(EpfcDetailType.EpfcDETAIL_ENTITY, Nothing)
                If items IsNot Nothing Then
                    ' Collect first: deleting while walking the list changes it.
                    Dim hits As New List(Of IpfcDetailItem)
                    For i = 0 To items.Count - 1
                        Dim item = items.Item(i)
                        Dim id = CType(CObj(item), IpfcModelItem).Id
                        If Not wanted.Contains(id) Then Continue For
                        Dim font = TryCast(CType(CObj(item), IpfcDetailEntityItem).GetInstructions().FontName, String)
                        If Not String.Equals(font, CenterFont, StringComparison.OrdinalIgnoreCase) Then
                            Throw New CreoException(ErrorCode.InvalidArgument, $"Detail item {id} in {d.FileName} is not a centerline (line font {If(font, "default")}); nothing was removed.",
                                "Only centerlines can be removed with this tool.")
                        End If
                        hits.Add(item)
                    Next
                    For Each item In hits
                        Dim id = CType(CObj(item), IpfcModelItem).Id
                        item.Delete()
                        removed.Add(id)
                    Next
                End If
                Return New RemoveCenterLinesResult With {.Model = d.FileName, .Removed = removed, .Missing = ids.Where(Function(x) Not removed.Contains(x)).Distinct().ToList()}
            End Function, ct, New With {model, ids})
    End Function

    ''' <summary>Model → sheet for a view: the view transform (model → screen) followed by the sheet map.</summary>
    Private Shared Function Projection(v As IpfcView2D, info As DrawingViewInfo, map As SheetMap) As ViewProjection
        Dim t = v.GetTransform()
        Dim o = t.TransformPoint(P3(0, 0, 0))
        Dim x = t.TransformPoint(P3(1, 0, 0))
        Dim y = t.TransformPoint(P3(0, 1, 0))
        Dim z = t.TransformPoint(P3(0, 0, 1))
        Dim k = map.Scale
        Dim rowX = {(x.Item(0) - o.Item(0)) * k, (y.Item(0) - o.Item(0)) * k, (z.Item(0) - o.Item(0)) * k, o.Item(0) * k + map.OffsetX}
        Dim rowY = {(x.Item(1) - o.Item(1)) * k, (y.Item(1) - o.Item(1)) * k, (z.Item(1) - o.Item(1)) * k, o.Item(1) * k + map.OffsetY}
        Return New ViewProjection(info.Name, Box.Around(New Point2(info.Center(0), info.Center(1)), info.Size), rowX, rowY)
    End Function

    ''' <summary>Centerlines already in the drawing (detail lines in the centerline font), in sheet coordinates.</summary>
    Private Function DrawnCenterLines(owner As IpfcDetailItemOwner, map As SheetMap) As List(Of (Id As Integer, Line As Segment))
        Dim result As New List(Of (Integer, Segment))
        Dim items = owner.ListDetailItems(EpfcDetailType.EpfcDETAIL_ENTITY, Nothing)
        If items Is Nothing Then Return result
        For i = 0 To items.Count - 1
            Try
                Dim instr = CType(CObj(items.Item(i)), IpfcDetailEntityItem).GetInstructions()
                If Not String.Equals(TryCast(instr.FontName, String), CenterFont, StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim line = TryCast(instr.Geometry, IpfcLineDescriptor)
                If line Is Nothing Then Continue For
                Dim a = map.ToSheet(line.End1.Item(0), line.End1.Item(1))
                Dim b = map.ToSheet(line.End2.Item(0), line.End2.Item(1))
                result.Add((CType(CObj(items.Item(i)), IpfcModelItem).Id, New Segment(New Point2(a.X, a.Y), New Point2(b.X, b.Y))))
            Catch ex As Exception
                _log.LogDebug(ex, "Detail entity not readable")
            End Try
        Next
        Return result
    End Function

    Private Shared Function V3(p As CpfcPoint3D) As Vec3
        Return New Vec3(p.Item(0), p.Item(1), p.Item(2))
    End Function

    Private Shared Function V3(p As CpfcVector3D) As Vec3
        Return New Vec3(p.Item(0), p.Item(1), p.Item(2))
    End Function

    Private Shared Function P3(x As Double, y As Double, z As Double) As CpfcPoint3D
        Dim p As New CpfcPoint3D()
        p.Set(0, x)
        p.Set(1, y)
        p.Set(2, z)
        Return p
    End Function

End Class
