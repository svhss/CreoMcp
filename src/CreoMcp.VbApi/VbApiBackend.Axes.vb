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
''' show_model_axes: the model's own datum axes in drawing views, the way Annotate → Show Model
''' Annotations → Datums → select all → OK does it. The VB API has no call for this, so the server puts the features
''' that own axes into Creo's selection buffer (each tied to the view) and runs that dialog as a macro.
''' </summary>
Partial Public Class VbApiBackend

    Public Function ShowModelAxesAsync(model As String, view As String, includeDatumAxes As Boolean, ct As CancellationToken) As Task(Of ShowAxesResult) Implements Core.ICreoBackend.ShowModelAxesAsync
        Return RunAsync("show_model_axes",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                If solid Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no part or assembly.", "Create the drawing with new_drawing_from_template.")
                End If

                ' The features that own axes: holes, revolves, cylinders, extruded arcs (when the part was made with
                ' show_axes_for_extr_arcs YES). Datum axis features (the template's X/Y/Z) only on request.
                Dim owners As New Dictionary(Of Integer, (Feature As IpfcFeature, Axes As List(Of String)))
                Dim axisItems As New Dictionary(Of String, IpfcModelItem)
                Dim skippedDatums As New List(Of String)
                Dim axes = CType(CObj(solid), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_AXIS)
                If axes IsNot Nothing Then
                    For i = 0 To axes.Count - 1
                        Try
                            Dim a = CType(CObj(axes.Item(i)), IpfcAxis)
                            Dim f = TryCast(a.GetFeature(), IpfcFeature)
                            If f Is Nothing Then Continue For
                            Dim type = CType(f.FeatType, EpfcFeatureType)
                            Dim fid = CType(CObj(f), IpfcModelItem).Id
                            Dim name = TryCast(CType(CObj(a), IpfcModelItem).GetName(), String)
                            If type = EpfcFeatureType.EpfcFEATTYPE_COORD_SYS OrElse type = EpfcFeatureType.EpfcFEATTYPE_DATUM_PLANE Then Continue For
                            If type = EpfcFeatureType.EpfcFEATTYPE_DATUM_AXIS AndAlso Not includeDatumAxes Then
                                skippedDatums.Add(If(name, fid.ToString(Globalization.CultureInfo.InvariantCulture)))
                                Continue For
                            End If
                            If Not owners.ContainsKey(fid) Then owners(fid) = (f, New List(Of String))
                            If name IsNot Nothing Then
                                owners(fid).Axes.Add(name)
                                axisItems(name) = CType(CObj(a), IpfcModelItem)
                            End If
                        Catch ex As Exception
                            _log.LogDebug(ex, "Axis not readable")
                        End Try
                    Next
                End If

                Dim views As New List(Of IpfcView2D)
                Dim all = CType(CObj(d), IpfcModel2D).List2DViews()
                If all IsNot Nothing Then
                    For i = 0 To all.Count - 1
                        views.Add(all.Item(i))
                    Next
                End If
                If Not String.IsNullOrWhiteSpace(view) Then
                    Dim name = NameMatch.Find(views.Select(Function(x) x.Name), view)
                    If name Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{view}'.",
                            $"Use one of: {String.Join(", ", views.Select(Function(x) x.Name))}; or omit view for all views.")
                    End If
                    views = views.Where(Function(x) x.Name = name).ToList()
                End If

                Dim warnings As New List(Of String)
                Dim done As New List(Of ShowAxesView)
                Dim notShown As New List(Of String)
                Dim solidWasModified = solid.IsModified
                If owners.Count = 0 Then
                    warnings.Add($"{solid.FileName} has no axes to show{If(skippedDatums.Count > 0, $" (datum axes {String.Join(", ", skippedDatums)} left out: include_datum_axes shows them)", "")}. " &
                        "Holes and revolves have axes; extruded arcs only when the part was made with show_axes_for_extr_arcs YES. add_center_lines draws centerlines instead.")
                Else
                    Dim buffer = CType(CObj(s), IpfcSession).CurrentSelectionBuffer
                    Dim picker As New CMpfcSelect()
                    ' A view without hidden lines gets no axes of the holes it does not show: seen from behind or from the side (the user's rule).
                    Dim plain = views.Where(Function(v) CType(v.Display.Style, EpfcDisplayStyle) = EpfcDisplayStyle.EpfcDISPSTYLE_NO_HIDDEN).Select(Function(v) v.Name).ToHashSet()
                    Dim holeIds = owners.Where(Function(o) CType(o.Value.Feature.FeatType, EpfcFeatureType) = EpfcFeatureType.EpfcFEATTYPE_HOLE).Select(Function(o) o.Key).ToHashSet()
                    Dim openings = If(plain.Count = 0, New Dictionary(Of Integer, HoleAxis), HoleAxes(solid, holeIds))
                    Dim sheets = CType(CObj(d), IpfcSheetOwner)
                    Dim map = SheetMapOf(sheets)
                    Dim lines = SheetScene.Lines(ExportDxfText(s, d))
                    For Each v In views
                        buffer.Clear()
                        Dim offered As New List(Of String)
                        Dim behind As New List(Of String)
                        Dim info = ViewInfo(v, "", map)
                        Dim seen = If(plain.Contains(v.Name) AndAlso info.Center IsNot Nothing, Projection(v, info, map), Nothing)
                        For Each entry In owners
                            Dim o = entry.Value
                            Dim opening As HoleAxis = Nothing
                            If seen IsNot Nothing AndAlso openings.TryGetValue(entry.Key, opening) AndAlso opening.InvisibleIn(seen) Then
                                behind.AddRange(o.Axes)
                                Continue For
                            End If
                            Try
                                Dim sel = picker.CreateModelItemSelection(CType(CObj(o.Feature), IpfcModelItem), Nothing)
                                sel.SelView2D = v
                                buffer.AddSelection(sel)
                                offered.AddRange(o.Axes)
                            Catch ex As Exception
                                _log.LogDebug(ex, "Feature {Id} not selectable in view {View}", CType(CObj(o.Feature), IpfcModelItem).Id, v.Name)
                            End Try
                        Next
                        If behind.Count > 0 Then warnings.Add($"{v.Name} shows no hidden lines, so the axes of the holes it does not show were left out: {String.Join(", ", behind.Distinct())}. In a section view that cuts through them: set_view_display hidden_line, show_model_axes for this view, then no_hidden again.")
                        If offered.Count = 0 Then Continue For
                        s.RunMacro(ShowAnnotations.AxesMacro)
                        ' Creo reports nothing back, so look at the drawing: which axes count as displayed, and which lines the view has now.
                        Dim displayed = offered.Distinct().Where(Function(n) IsDisplayed(buffer, picker, axisItems(n), v)).ToList()
                        Dim after = SheetScene.Lines(ExportDxfText(s, d))
                        Dim outcome As AxesOutcome
                        If info.Center Is Nothing OrElse v.GetSheetNumber() <> sheets.CurrentSheetNumber Then
                            ' The DXF has the current sheet only.
                            outcome = If(displayed.Count > 0, AxesOutcome.Shown, AxesOutcome.NotShown)
                            If displayed.Count > 0 Then warnings.Add($"{v.Name} is not on the current sheet: the drawing shows these axes, but whether this view does was not checked.")
                        Else
                            outcome = ShowAnnotations.Judge(lines, after, Box.Around(New Point2(info.Center(0), info.Center(1)), info.Size), displayed.Count)
                        End If
                        lines = after
                        _log.LogInformation("Axes in {View}: {Outcome}, {Displayed} of {Offered} displayed", v.Name, outcome, displayed.Count, offered.Distinct().Count())
                        If outcome = AxesOutcome.NotShown Then
                            notShown.Add(v.Name)
                            Continue For
                        End If
                        done.Add(New ShowAxesView With {.View = v.Name, .Axes = displayed, .AlreadyShown = If(outcome = AxesOutcome.AlreadyShown, True, CType(Nothing, Boolean?))})
                        Dim missing = offered.Distinct().Except(displayed).ToList()
                        If missing.Count > 0 Then warnings.Add($"Creo did not show these axes in {v.Name}: {String.Join(", ", missing)}.")
                    Next
                    Try
                        buffer.Clear()
                    Catch ex As Exception
                        _log.LogDebug(ex, "Selection buffer not cleared")
                    End Try
                    If notShown.Count > 0 Then
                        If done.Count = 0 Then
                            Throw ShowAnnotations.Ignored(d.FileName, $"model axes ({String.Join(", ", notShown)})", "draw centerlines with add_center_lines instead")
                        End If
                        warnings.Add($"Creo showed no axes in {String.Join(", ", notShown)} (checked in the drawing): call the tool again with that view, or use add_center_lines there.")
                    End If
                End If
                If skippedDatums.Count > 0 AndAlso owners.Count > 0 Then warnings.Add($"Datum axes {String.Join(", ", skippedDatums)} were left out (include_datum_axes shows them).")
                If Not solidWasModified AndAlso solid.IsModified Then
                    warnings.Add($"{solid.FileName} now counts as modified: Creo keeps which axes a drawing shows in the part. Save both with save_model when the drawing is kept, or close the part without saving to drop it.")
                End If
                warnings.Add("Each listed view shows its axes: as a line where the axis lies in the view, as a cross where it points out of it. Check with export_image.")
                warnings.Add("Shown axes follow the model. The server cannot erase them again (no API, and Creo's erase command ignores a preselection); erase them in Creo if needed.")
                Return New ShowAxesResult With {.Model = d.FileName, .Views = done, .NotShown = NullIfEmpty(notShown), .Warnings = warnings}
            End Function, ct, New With {model, view, includeDatumAxes})
    End Function

    ''' <summary>
    ''' Whether the drawing displays the axis, in any view: Creo leaves an axis that it does not display out of the
    ''' selection buffer, without an error (seen live). Clears the buffer.
    ''' </summary>
    Private Function IsDisplayed(buffer As IpfcSelectionBuffer, picker As CMpfcSelect, axis As IpfcModelItem, v As IpfcView2D) As Boolean
        Try
            buffer.Clear()
            Dim sel = picker.CreateModelItemSelection(axis, Nothing)
            sel.SelView2D = v
            buffer.AddSelection(sel)
            Dim contents = buffer.Contents
            Return contents IsNot Nothing AndAlso contents.Count > 0
        Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
            _log.LogDebug(ex, "Axis not selectable in view {View}", v.Name)
            Return False
        End Try
    End Function

End Class
