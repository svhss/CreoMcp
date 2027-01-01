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

' Drawing views: list_drawing_views, set_view_display, delete_drawing_views (seen live on Creo 12.4).
' - IpfcView2D.Display: change the structure Creo returned and set it back. A new one with ShowConceptModel = True
'   fails with XToolkitNoLicense (skeletons), so the server never builds its own.
' - IpfcView2D.Delete(False) refuses a view that others are projected from (XToolkitGeneralError).
Partial Public Class VbApiBackend

    Private Shared ReadOnly StyleNames As New Dictionary(Of EpfcDisplayStyle, String) From {
        {EpfcDisplayStyle.EpfcDISPSTYLE_DEFAULT, "default"},
        {EpfcDisplayStyle.EpfcDISPSTYLE_WIREFRAME, "wireframe"},
        {EpfcDisplayStyle.EpfcDISPSTYLE_HIDDEN_LINE, "hidden_line"},
        {EpfcDisplayStyle.EpfcDISPSTYLE_NO_HIDDEN, "no_hidden"},
        {EpfcDisplayStyle.EpfcDISPSTYLE_SHADED, "shaded"},
        {EpfcDisplayStyle.EpfcDISPSTYLE_FOLLOW_ENVIRONMENT, "follow_environment"},
        {EpfcDisplayStyle.EpfcDISPSTYLE_SHADED_WITH_EDGES, "shaded_with_edges"}}

    Private Shared ReadOnly TangentNames As New Dictionary(Of EpfcTangentEdgeDisplayStyle, String) From {
        {EpfcTangentEdgeDisplayStyle.EpfcTANEDGE_DEFAULT, "default"},
        {EpfcTangentEdgeDisplayStyle.EpfcTANEDGE_NONE, "none"},
        {EpfcTangentEdgeDisplayStyle.EpfcTANEDGE_CENTERLINE, "centerline"},
        {EpfcTangentEdgeDisplayStyle.EpfcTANEDGE_PHANTOM, "phantom"},
        {EpfcTangentEdgeDisplayStyle.EpfcTANEDGE_DIMMED, "dimmed"},
        {EpfcTangentEdgeDisplayStyle.EpfcTANEDGE_SOLID, "solid"}}

    Public Function ListDrawingViewsAsync(model As String, ct As CancellationToken) As Task(Of DrawingViewList) Implements Core.ICreoBackend.ListDrawingViewsAsync
        Return RunAsync("list_drawing_views",
            Function()
                Dim d = ResolveDrawing(Session(), model)
                Return New DrawingViewList With {.Model = d.FileName, .Views = DescribeViews(d).Select(Function(x) x.Info).ToList()}
            End Function, ct, New With {model})
    End Function

    Public Function SetViewDisplayAsync(model As String, views As IReadOnlyList(Of String), style As String, tangentEdges As String, ct As CancellationToken) As Task(Of ViewDisplayResult) Implements Core.ICreoBackend.SetViewDisplayAsync
        Dim newStyle = ViewRules.ParseStyle(style)
        Dim newTangent = ViewRules.ParseTangent(tangentEdges)
        If newStyle Is Nothing AndAlso newTangent Is Nothing Then
            Throw New CreoException(ErrorCode.InvalidArgument, "Neither style nor tangent_edges is given.", "Give style, e.g. hidden_line.")
        End If
        Return RunAsync("set_view_display",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                Dim chosen = NamedViews(d, views)
                ShowAndActivate(s, d)
                Dim done As New List(Of ViewDisplayChange)
                For Each v In chosen
                    Dim display = v.Display
                    Dim oldStyle = StyleName(display), oldTangent = TangentName(display)
                    If newStyle IsNot Nothing Then display.Style = StyleNames.First(Function(x) x.Value = newStyle).Key
                    If newTangent IsNot Nothing Then display.TangentStyle = TangentNames.First(Function(x) x.Value = newTangent).Key
                    v.Display = display
                    Dim now = v.Display
                    done.Add(New ViewDisplayChange With {.View = v.Name, .Style = StyleName(now), .TangentEdges = TangentName(now),
                        .PreviousStyle = oldStyle, .PreviousTangentEdges = oldTangent})
                Next
                RepaintQuietly(s)

                Dim warnings As New List(Of String)
                Dim undo As UndoCall = Nothing
                Dim first = done(0)
                If done.All(Function(x) x.PreviousStyle = first.PreviousStyle AndAlso x.PreviousTangentEdges = first.PreviousTangentEdges) Then
                    Dim args As New Dictionary(Of String, Object) From {{"model", d.FileName}, {"views", done.Select(Function(x) x.View).ToList()}}
                    If newStyle IsNot Nothing AndAlso ViewRules.Styles.Contains(first.PreviousStyle) Then args("style") = first.PreviousStyle
                    If newTangent IsNot Nothing AndAlso ViewRules.TangentStyles.Contains(first.PreviousTangentEdges) Then args("tangent_edges") = first.PreviousTangentEdges
                    If args.Count > 2 Then undo = New UndoCall("set_view_display", args)
                Else
                    warnings.Add("The views had different displays before, so there is no single undo call: set each view back to its previous_style and previous_tangent_edges.")
                End If
                Return New ViewDisplayResult With {.Model = d.FileName, .Views = done, .Undo = undo, .Warnings = If(warnings.Count = 0, Nothing, warnings)}
            End Function, ct, New With {model, views, style, tangentEdges})
    End Function

    Public Function DeleteDrawingViewsAsync(model As String, views As IReadOnlyList(Of String), emptyOnly As Boolean, ct As CancellationToken) As Task(Of DeleteViewsResult) Implements Core.ICreoBackend.DeleteDrawingViewsAsync
        Dim named = views IsNot Nothing AndAlso views.Any(Function(x) Not String.IsNullOrWhiteSpace(x))
        If named = emptyOnly Then
            Throw New CreoException(ErrorCode.InvalidArgument, "Give either views or empty_only: true.", "See list_drawing_views for the view names and which views are empty.")
        End If
        Return RunAsync("delete_drawing_views",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                Dim all = DescribeViews(d)
                Dim open As List(Of (View As IpfcView2D, Info As DrawingViewDetails))
                If emptyOnly Then
                    If all.Count > 0 AndAlso all.All(Function(x) x.Info.Empty) Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"No view of {d.FileName} has dimensions or notes yet; nothing was deleted.",
                            "Call show_model_dimensions first, or name the views to delete.")
                    End If
                    open = all.Where(Function(x) x.Info.Empty).ToList()
                Else
                    Dim names = NamedViews(d, views).Select(Function(v) v.Name).ToList()
                    open = all.Where(Function(x) names.Contains(x.Info.Name)).ToList()
                End If

                ' Projected views first: Creo refuses a view while others are projected from it. Repeat until nothing changes.
                Dim deleted As New List(Of DrawingViewDetails)
                Dim failures As New Dictionary(Of String, String)
                If open.Count > 0 Then ShowAndActivate(s, d)
                Dim progress = True
                While progress AndAlso open.Count > 0
                    progress = False
                    For Each x In Enumerable.Reverse(open).ToList()
                        Try
                            x.View.Delete(False)
                            deleted.Add(x.Info)
                            open.Remove(x)
                            failures.Remove(x.Info.Name)
                            progress = True
                        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitGeneralError")
                            failures(x.Info.Name) = "Creo refused: other views are projected from it"
                        Catch ex As Runtime.InteropServices.COMException
                            _log.LogInformation(ex, "View {View} not deleted", x.Info.Name)
                            failures(x.Info.Name) = $"Creo refused: {ex.Message}"
                        End Try
                    Next
                End While
                If deleted.Count = 0 AndAlso Not emptyOnly Then
                    Throw New CreoException(ErrorCode.InvalidArgument,
                        $"Nothing was deleted from {d.FileName}: {String.Join("; ", failures.Select(Function(f) $"{f.Key}: {f.Value}"))}.",
                        "Name the projected views together with the view they come from.")
                End If
                If deleted.Count > 0 Then RepaintQuietly(s)

                Dim kept = all.Where(Function(x) Not deleted.Contains(x.Info)).Select(Function(x) New KeptView With {
                    .View = x.Info.Name,
                    .Reason = If(failures.ContainsKey(x.Info.Name), failures(x.Info.Name), If(x.Info.KeepReason, "not named"))}).ToList()
                Dim warnings As New List(Of String)
                If deleted.Count = 0 Then
                    warnings.Add("No empty view was deleted.")
                Else
                    warnings.Add($"A projected view can be placed again with add_projected_view (without its dimensions and notes), a general view cannot. {d.FileName} is not saved: its file, if there is one, still has the views until save_model.")
                End If
                Dim lost = deleted.SelectMany(Function(x) x.Dimensions).Distinct().ToList()
                If lost.Count > 0 Then warnings.Add($"Dimensions {String.Join(", ", lost)} left the drawing with their views; show_model_dimensions can show them in another view.")
                If kept.Count = 0 Then warnings.Add("The drawing has no views now.")
                Return New DeleteViewsResult With {.Model = d.FileName, .Deleted = deleted, .Kept = kept, .Warnings = warnings}
            End Function, ct, New With {model, views, emptyOnly})
    End Function

    Public Function AddProjectedViewAsync(model As String, side As String, parent As String, gap As Double, ct As CancellationToken) As Task(Of AddViewResult) Implements Core.ICreoBackend.AddProjectedViewAsync
        Dim where = ProjectedView.ParseSide(side)
        Return RunAsync("add_projected_view",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                Dim solid = DrawnModel(d)
                Dim box = If(TypeOf CObj(solid) Is IpfcSolid, Outline(CType(CObj(solid), IpfcSolid)), Nothing)
                If box Is Nothing Then Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no solid geometry to project.", "Create the drawing with new_drawing_from_template.")
                Dim from = NamedViews(d, If(String.IsNullOrWhiteSpace(parent), Nothing, {parent})).First()
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                Dim map = SheetMapOf(sheets)
                Dim info = ViewInfo(from, "", map)
                If info.Center Is Nothing Then Throw New CreoException(ErrorCode.CreoError, $"The outline of view {from.Name} is not readable.", "Use another parent view.")
                Dim place = ProjectedView.Place(Projection(from, info, map), New Vec3(box.Min(0), box.Min(1), box.Min(2)), New Vec3(box.Max(0), box.Max(1), box.Max(2)), where, gap)
                Dim others = DescribeViews(d)
                Dim hit = others.Where(Function(x) x.Info.Center IsNot Nothing AndAlso x.Info.Sheet = from.GetSheetNumber() AndAlso
                    Drawing.Box.Around(New Point2(x.Info.Center(0), x.Info.Center(1)), x.Info.Size).Overlaps(place)).Select(Function(x) x.Info.Name).ToList()
                If hit.Count > 0 Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"The new view would lie on {String.Join(", ", hit)}; nothing was added.", "Use another side, or another gap.")
                End If
                ShowAndActivate(s, d)

                Dim model2d = CType(CObj(d), IpfcModel2D)
                Dim center = place.Center
                Dim projected = (New CCpfcProjectionViewCreateInstructions()).Create(from, ScreenPoint({center.X, center.Y}, map))
                Dim added = model2d.CreateView(CType(CObj(projected), IpfcView2DCreateInstructions))
                Dim name = added.Name
                Dim warnings As New List(Of String)
                Try
                    model2d.Regenerate()
                Catch ex As Exception
                    _log.LogInformation(ex, "Drawing regenerate after adding a view failed")
                    warnings.Add("Creo reported a problem when regenerating the drawing after adding the view.")
                End Try

                Dim details = DescribeViews(d).First(Function(x) x.Info.Name = name).Info
                Dim real = If(details.Center Is Nothing, place, Drawing.Box.Around(New Point2(details.Center(0), details.Center(1)), details.Size))
                Dim sheet = SheetOf(sheets)
                If real.MinX < 0 OrElse real.MinY < 0 OrElse real.MaxX > sheet.Width OrElse real.MaxY > sheet.Height Then
                    warnings.Add("The view reaches past the sheet edge: use a smaller gap or another side.")
                End If
                Dim texts = ShownDimensions(d, solid, map).Where(Function(x) x.Position IsNot Nothing AndAlso real.Contains(New Point2(x.Position(0), x.Position(1)), 2)).Select(Function(x) x.Symbol).ToList()
                If texts.Count > 0 Then warnings.Add($"Dimensions {String.Join(", ", texts)} lie on the new view: move them with move_drawing_dimension.")
                warnings.Add("The new view has no axes, dimensions or notes yet. Check it with export_image.")
                Return New AddViewResult With {
                    .Model = d.FileName, .View = details,
                    .Undo = New UndoCall("delete_drawing_views", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"views", {name}}}),
                    .Warnings = warnings}
            End Function, ct, New With {model, side, parent, gap})
    End Function

    ' ---------------------------------------------------------------- helpers

    Private Shared Function StyleName(display As IpfcViewDisplay) As String
        Dim name As String = Nothing
        Return If(StyleNames.TryGetValue(CType(display.Style, EpfcDisplayStyle), name), name, Nothing)
    End Function

    Private Shared Function TangentName(display As IpfcViewDisplay) As String
        Dim name As String = Nothing
        Return If(TangentNames.TryGetValue(CType(display.TangentStyle, EpfcTangentEdgeDisplayStyle), name), name, Nothing)
    End Function

    Private Shared Function AllViews(d As IpfcModel) As List(Of IpfcView2D)
        Dim result As New List(Of IpfcView2D)
        Dim all = CType(CObj(d), IpfcModel2D).List2DViews()
        If all IsNot Nothing Then
            For i = 0 To all.Count - 1
                result.Add(all.Item(i))
            Next
        End If
        Return result
    End Function

    ''' <summary>The named views, or all views when none are named. An unknown name is an error before anything is changed.</summary>
    Private Shared Function NamedViews(d As IpfcModel, names As IReadOnlyList(Of String)) As List(Of IpfcView2D)
        Dim all = AllViews(d)
        If all.Count = 0 Then Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no views.", "Create the drawing with views: new_drawing_from_template with views standard.")
        Dim wanted = If(names, New List(Of String)()).Where(Function(x) Not String.IsNullOrWhiteSpace(x)).ToList()
        If wanted.Count = 0 Then Return all
        Dim known = all.Select(Function(v) v.Name).ToList()
        Dim matches As New HashSet(Of String)
        For Each w In wanted
            Dim match = NameMatch.Find(known, w)
            If match Is Nothing Then
                Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{w}'; nothing was changed.", $"Use one of: {String.Join(", ", known)}.")
            End If
            matches.Add(match)
        Next
        Return all.Where(Function(v) matches.Contains(v.Name)).ToList()
    End Function

    ''' <summary>Every view with its display and what it carries.</summary>
    Private Function DescribeViews(d As IpfcModel) As List(Of (View As IpfcView2D, Info As DrawingViewDetails))
        Dim map = SheetMapOf(CType(CObj(d), IpfcSheetOwner))
        Dim dims = DimensionsByView(d)
        Dim notes = NotesByView(d)
        Dim result As New List(Of (View As IpfcView2D, Info As DrawingViewDetails))
        For Each v In AllViews(d)
            Dim basic = ViewInfo(v, "", map)
            Dim display = v.Display
            Dim shown = If(dims.ContainsKey(basic.Name), dims(basic.Name), New List(Of String))
            Dim noteCount = If(notes.ContainsKey(basic.Name), notes(basic.Name), 0)
            Dim pictorial = basic.Center IsNot Nothing AndAlso Not Projection(v, basic, map).AlongModelAxis
            Dim keep = ViewRules.KeepReason(New ViewContent(basic.Name, shown.Count, noteCount, pictorial, v.GetIsScaleUserdefined()))
            Dim shows As String = Nothing
            Try
                shows = v.GetModel()?.FileName
            Catch ex As Exception
                _log.LogDebug(ex, "Model of view {View} not readable", basic.Name)
            End Try
            result.Add((v, New DrawingViewDetails With {
                .Name = basic.Name, .Sheet = v.GetSheetNumber(), .ViewModel = shows, .Center = basic.Center, .Size = basic.Size, .Scale = basic.Scale,
                .Style = StyleName(display), .TangentEdges = TangentName(display), .Dimensions = shown, .Notes = noteCount,
                .Empty = keep Is Nothing, .KeepReason = keep}))
        Next
        Return result
    End Function

    ''' <summary>Dimensions per view: shown model dimensions of every drawn model, and dimensions made in the drawing.</summary>
    Private Function DimensionsByView(d As IpfcModel) As Dictionary(Of String, List(Of String))
        Dim result As New Dictionary(Of String, List(Of String))
        Dim add = Sub(item As Object)
                      Dim x = TryCast(item, IpfcDimension2D)
                      If x Is Nothing Then Return
                      Dim v = x.GetView()
                      If v Is Nothing Then Return
                      If Not result.ContainsKey(v.Name) Then result(v.Name) = New List(Of String)
                      result(v.Name).Add(CType(CObj(x), IpfcBaseDimension).Symbol)
                  End Sub
        Dim model2d = CType(CObj(d), IpfcModel2D)
        Dim models = model2d.ListModels()
        For Each type In {EpfcModelItemType.EpfcITEM_DIMENSION, EpfcModelItemType.EpfcITEM_REF_DIMENSION}
            If models IsNot Nothing Then
                For i = 0 To models.Count - 1
                    Dim shown As CpfcDimension2Ds = Nothing
                    Try
                        shown = model2d.ListShownDimensions(models.Item(i), type)
                    Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
                    End Try
                    If shown Is Nothing Then Continue For
                    For k = 0 To shown.Count - 1
                        add(shown.Item(k))
                    Next
                Next
            End If
            Dim own As CpfcModelItems = Nothing
            Try
                own = CType(CObj(d), IpfcModelItemOwner).ListItems(type)
            Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            End Try
            If own Is Nothing Then Continue For
            For k = 0 To own.Count - 1
                add(own.Item(k))
            Next
        Next
        Return result
    End Function

    ''' <summary>How many notes and symbols point into each view (by their leaders).</summary>
    Private Function NotesByView(d As IpfcModel) As Dictionary(Of String, Integer)
        Dim result As New Dictionary(Of String, Integer)
        For Each type In {EpfcDetailType.EpfcDETAIL_NOTE, EpfcDetailType.EpfcDETAIL_SYM_INSTANCE}
            Dim items = CType(CObj(d), IpfcDetailItemOwner).ListDetailItems(type, Nothing)
            If items Is Nothing Then Continue For
            For i = 0 To items.Count - 1
                Try
                    Dim leaders As IpfcDetailLeaders
                    If type = EpfcDetailType.EpfcDETAIL_NOTE Then
                        leaders = CType(CObj(items.Item(i)), IpfcDetailNoteItem).GetInstructions(False).Leader
                    Else
                        leaders = CType(CObj(items.Item(i)), IpfcDetailSymbolInstItem).GetInstructions(False).InstAttachment
                    End If
                    If leaders Is Nothing Then Continue For
                    Dim targets As New HashSet(Of String)
                    AddTarget(targets, leaders.ItemAttachment)
                    If leaders.Leaders IsNot Nothing Then
                        For k = 0 To leaders.Leaders.Count - 1
                            AddTarget(targets, leaders.Leaders.Item(k))
                        Next
                    End If
                    For Each t In targets
                        result(t) = If(result.ContainsKey(t), result(t), 0) + 1
                    Next
                Catch ex As Exception
                    _log.LogDebug(ex, "Leader of a note or symbol not readable")
                End Try
            Next
        Next
        Return result
    End Function

    Private Shared Sub AddTarget(targets As HashSet(Of String), attachment As IpfcAttachment)
        If attachment Is Nothing Then Return
        Dim view As IpfcView2D = Nothing
        Select Case CType(attachment.GetType(), EpfcAttachmentType)
            Case EpfcAttachmentType.EpfcATTACH_PARAMETRIC : view = CType(CObj(attachment), IpfcParametricAttachment).AttachedGeometry?.SelView2D
            Case EpfcAttachmentType.EpfcATTACH_OFFSET : view = CType(CObj(attachment), IpfcOffsetAttachment).AttachedGeometry?.SelView2D
            Case EpfcAttachmentType.EpfcATTACH_FREE : view = CType(CObj(attachment), IpfcFreeAttachment).View
        End Select
        If view IsNot Nothing AndAlso Not view.IsBackground Then targets.Add(view.Name)
    End Sub

    Private Sub RepaintQuietly(s As IpfcBaseSession)
        Try
            s.CurrentWindow.Repaint()
        Catch ex As Exception
            _log.LogDebug(ex, "Repaint failed")
        End Try
    End Sub

End Class
