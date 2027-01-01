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
''' cleanup_drawing_dimensions: Creo's own Cleanup Dimensions. The VB API has no call for it, so the
''' server puts the shown dimensions into Creo's selection buffer (each tied to its view) and runs the dialog as a macro,
''' the same way as show_model_axes.
''' </summary>
Partial Public Class VbApiBackend

    Public Function CleanupDrawingDimensionsAsync(model As String, view As String, offset As Double?, increment As Double?, arrangeFirst As Boolean, ct As CancellationToken) As Task(Of ArrangeDimensionsResult) Implements Core.ICreoBackend.CleanupDrawingDimensionsAsync
        Dim macro = DimensionCleanup.Macro(
            DimensionCleanup.Distance(offset, DimensionCleanup.DefaultOffset, "offset"),
            DimensionCleanup.Distance(increment, DimensionCleanup.DefaultIncrement, "increment"))
        Return RunAsync("cleanup_drawing_dimensions",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ' The macro acts on the current window, and dimension positions are only right there.
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                Dim map = SheetMapOf(CType(CObj(d), IpfcSheetOwner))
                Dim names As New HashSet(Of String)(NamedViews(d, {view}).Select(Function(v) v.Name), StringComparer.OrdinalIgnoreCase)
                Dim before = ShownDimensions(d, solid, map)
                If Not before.Any(Function(x) x.View IsNot Nothing AndAlso names.Contains(x.View)) Then
                    Throw New CreoException(ErrorCode.InvalidArgument,
                        $"{d.FileName} shows no model dimensions{If(String.IsNullOrWhiteSpace(view), "", $" in {names.First()}")}.", "Show them first with show_model_dimensions.")
                End If

                Dim warnings As New List(Of String)
                If arrangeFirst Then ArrangeShown(s, d, view)
                Dim arranged = ShownDimensions(d, solid, map)

                Dim left As New List(Of SkippedDimension)
                Dim selected As New List(Of String)
                Dim buffer = CType(CObj(s), IpfcSession).CurrentSelectionBuffer
                Dim picker As New CMpfcSelect()
                buffer.Clear()
                Try
                    Dim shown = ShownList(d, solid)
                    For i = 0 To shown.Count - 1
                        Dim info = DescribeShown(shown.Item(i), map)
                        If info.View Is Nothing OrElse Not names.Contains(info.View) Then Continue For
                        Try
                            Dim sel = picker.CreateModelItemSelection(CType(CObj(shown.Item(i)), IpfcModelItem), Nothing)
                            sel.SelView2D = shown.Item(i).GetView()
                            buffer.AddSelection(sel)
                            selected.Add(info.Symbol)
                        Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                            _log.LogDebug(ex, "Dimension {Symbol} not selectable", info.Symbol)
                            left.Add(New SkippedDimension With {.Symbol = info.Symbol, .Value = info.Value, .Reason = "Creo could not select it"})
                        End Try
                    Next
                    ' Without a selection Creo would wait for the user to pick one.
                    If selected.Count > 0 Then s.RunMacro(macro)
                Finally
                    Try
                        buffer.Clear()
                    Catch ex As Exception
                        _log.LogDebug(ex, "Selection buffer not cleared")
                    End Try
                End Try

                Dim after = ShownDimensions(d, solid, map)
                Dim moved = DimensionCleanup.Moved(before, after)
                If DimensionCleanup.Moved(arranged, after).Count = 0 Then
                    warnings.Add("Creo's cleanup moved nothing: the dimensions were already evenly spaced, or Creo did not run it (macros report nothing back). Look with export_image, and check Creo for an open dialog.")
                End If
                Dim collisions = CollisionsOf(s, d, solid, map, selected)
                If collisions IsNot Nothing AndAlso collisions.Count > 0 Then
                    warnings.Add($"{collisions.Count} collision(s) remain (see collisions): move those dimensions with move_drawing_dimension, or hide duplicates with hide_drawing_dimensions.")
                End If
                warnings.Add("Notes are not checked: look with export_image, and move notes that now lie on a dimension with move_drawing_note.")
                Return New ArrangeDimensionsResult With {.Model = d.FileName, .Moved = moved, .Left = left, .Undo = UndoMoves(d, moved), .Warnings = warnings, .Collisions = collisions}
            End Function, ct, New With {model, view, offset, increment, arrangeFirst})
    End Function

End Class
