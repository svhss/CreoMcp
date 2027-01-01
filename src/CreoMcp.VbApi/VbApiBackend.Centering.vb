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
''' center_drawing_views: all views of the sheet move by the same amount, with everything that belongs
''' to them. Seen live: IpfcView2D.Translate moves a view with its dimensions, axes and leader notes. A projected view follows
''' its parent only in the direction in which the two are aligned, and it ignores a move in that direction without an error.
''' So the parent goes first and then each view gets what is still missing.
''' </summary>
Partial Public Class VbApiBackend

    Private Structure SheetNote
        Public Id As Integer, Text As String, Box As Drawing.Box, Note As IpfcDetailNoteItem
    End Structure

    Public Function CenterDrawingViewsAsync(model As String, offset As Double(), ct As CancellationToken) As Task(Of CenterViewsResult) Implements Core.ICreoBackend.CenterDrawingViewsAsync
        Return RunAsync("center_drawing_views",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ' Dimensions, notes and the DXF are right only for the drawing in the current window.
                ShowAndActivate(s, d)
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                Dim model2d = CType(CObj(d), IpfcModel2D)
                Dim number = sheets.CurrentSheetNumber
                Dim sheet = SheetOf(sheets, number)
                Dim map = SheetMapOf(sheets, number)
                Dim given = ViewCentering.Offset(offset, sheet.Width, sheet.Height)
                Dim views = NamedViews(d, Nothing).Where(Function(v) v.GetSheetNumber() = number).ToList()
                If views.Count = 0 Then Throw New CreoException(ErrorCode.InvalidArgument, $"Sheet {number} of {d.FileName} has no views.", "Go to a sheet with views in Creo first.")
                Dim start = views.ToDictionary(Function(v) v.Name, Function(v) CenterOf(v, map))

                Dim warnings As New List(Of String)
                Dim items = SheetScene.Parse(ExportDxfText(s, d))
                Dim names = start.Keys.ToHashSet()
                Dim notes = NotesOfViews(d, number, names, items, views.Select(Function(v) ViewBox(v, map)).ToList(), map)
                Dim parts = ViewCentering.Parts(views.Select(Function(v) ViewBox(v, map)), items, notes.Attached.Concat(notes.Free).Select(Function(n) n.Box))
                Dim block = ViewCentering.Around(parts)

                Dim shift As Point2
                Dim area As Drawing.Box? = Nothing
                If given.HasValue Then
                    shift = given.Value
                    If block.MinX + shift.X < 0 OrElse block.MinY + shift.Y < 0 OrElse block.MaxX + shift.X > sheet.Width OrElse block.MaxY + shift.Y > sheet.Height Then
                        warnings.Add("The views or their dimensions now reach past the sheet edge.")
                    End If
                Else
                    Dim plan = ViewCentering.Plan(items, sheet.Width, sheet.Height, parts)
                    shift = plan.Shift
                    area = plan.Area
                    If Not plan.FitsX Then warnings.Add($"The views with their dimensions are {block.Width:0} mm wide, the free area {plan.Area.Width:0} mm: not moved sideways. Move notes closer, or use a smaller scale or a larger sheet.")
                    If Not plan.FitsY Then warnings.Add($"The views with their dimensions are {block.Height:0} mm high, the free area {plan.Area.Height:0} mm: not moved up or down. Reduce the gaps, or use a smaller scale or a larger sheet.")
                End If

                Dim movedViews As New List(Of MovedView)
                Dim movedNotes As New List(Of DrawingNoteInfo)
                If shift.X <> 0 OrElse shift.Y <> 0 Then
                    MoveViews(views, start, shift, map)
                    model2d.Regenerate()
                    For Each v In views
                        Dim now = CenterOf(v, map), was = start(v.Name)
                        movedViews.Add(New MovedView With {.View = v.Name, .From = Rounded(was), .To = Rounded(now)})
                        If now.DistanceTo(was + shift) > 0.5 Then warnings.Add($"View {v.Name} did not follow completely: it is at [{now.X:0.0}, {now.Y:0.0}] instead of [{was.X + shift.X:0.0}, {was.Y + shift.Y:0.0}].")
                    Next
                    For Each n In notes.Free
                        Dim at = {n.Box.MinX + shift.X, n.Box.MinY + shift.Y}
                        Try
                            Dim now = MoveNoteTo(d, n.Id, NotesById(d)(n.Id), at, map)
                            movedNotes.Add(New DrawingNoteInfo With {.Id = n.Id, .Text = n.Text, .Position = If(now, {Math.Round(at(0), 2), Math.Round(at(1), 2)})})
                        Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                            _log.LogInformation(ex, "Note {Id} not moved", n.Id)
                            warnings.Add($"Note {n.Id} ({n.Text}) could not be moved along: move it with move_drawing_note.")
                        End Try
                    Next
                    RefreshOwnNotes(d, map)
                    Dim symbols = ReadSymbols(d, number, map, New Dictionary(Of Integer, String), warnings).
                        Where(Function(x) x.View Is Nothing AndAlso x.Position IsNot Nothing AndAlso parts.Any(Function(p) p.Contains(New Point2(x.Position(0), x.Position(1)), ViewCentering.Reach))).Select(Function(x) x.Definition).ToList()
                    If symbols.Count > 0 Then warnings.Add($"Symbols placed freely at the views stayed where they were: {String.Join(", ", symbols)}. Move them in Creo.")
                    RepaintQuietly(s)
                    warnings.Add("Check the sheet with export_image.")
                Else
                    If warnings.Count = 0 Then warnings.Add("The views are already centered; nothing was moved.")
                End If

                Return New CenterViewsResult With {
                    .Model = d.FileName, .Shift = Rounded(shift), .Views = movedViews, .Notes = movedNotes,
                    .Block = BoxArray(New Drawing.Box(block.MinX + shift.X, block.MinY + shift.Y, block.MaxX + shift.X, block.MaxY + shift.Y)),
                    .FreeArea = If(area.HasValue, BoxArray(area.Value), Nothing),
                    .Undo = If(movedViews.Count = 0, Nothing, New UndoCall("center_drawing_views", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"offset", Rounded(New Point2(-shift.X, -shift.Y))}})),
                    .Warnings = warnings}
            End Function, ct, New With {model, offset})
    End Function

    ''' <summary>Moves every view by the shift, parents before the views projected from them (Creo lists them in that order).</summary>
    Private Shared Sub MoveViews(views As List(Of IpfcView2D), start As Dictionary(Of String, Point2), shift As Point2, map As SheetMap)
        For pass = 1 To 3
            Dim done = True
            For Each v In views
                Dim missing = start(v.Name) + shift - CenterOf(v, map)
                If Math.Abs(missing.X) < 0.01 AndAlso Math.Abs(missing.Y) < 0.01 Then Continue For
                Dim by As New CpfcVector3D()
                by.Set(0, missing.X / map.Scale)
                by.Set(1, missing.Y / map.Scale)
                by.Set(2, 0.0)
                v.Translate(by)
                done = False
            Next
            If done Then Return
        Next
    End Sub

    Private Shared Function ViewBox(v As IpfcView2D, map As SheetMap) As Drawing.Box
        Dim o = v.Outline
        Dim a = map.ToSheet(o.Item(0).Item(0), o.Item(0).Item(1))
        Dim b = map.ToSheet(o.Item(1).Item(0), o.Item(1).Item(1))
        Return New Drawing.Box(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y))
    End Function

    Private Shared Function CenterOf(v As IpfcView2D, map As SheetMap) As Point2
        Return ViewBox(v, map).Center
    End Function

    ''' <summary>
    ''' The notes that belong to the views: those with a leader into a view (Creo moves them with it), and free notes on
    ''' or right beside a view, a dimension or such a note, e.g. "(2x)" beside a diameter (the server has to move them).
    ''' </summary>
    Private Function NotesOfViews(d As IpfcModel, sheet As Integer, views As HashSet(Of String), items As IReadOnlyList(Of SheetItem), boxes As List(Of Drawing.Box), map As SheetMap) As (Attached As List(Of SheetNote), Free As List(Of SheetNote))
        Dim attached As New List(Of SheetNote), candidates As New List(Of SheetNote)
        Dim tables = items.Where(Function(i) i.Kind = "ACAD_TABLE").Select(Function(i) i.Box).ToList()
        Dim list = CType(CObj(d), IpfcDetailItemOwner).ListDetailItems(EpfcDetailType.EpfcDETAIL_NOTE, sheet)
        If list Is Nothing Then Return (attached, candidates)
        For i = 0 To list.Count - 1
            Try
                Dim note = TryCast(list.Item(i), IpfcDetailNoteItem)
                If note Is Nothing Then Continue For
                Dim first = NoteLineBox(note, 0, map)
                If Not first.HasValue OrElse tables.Any(Function(t) t.Contains(first.Value.Center)) Then Continue For
                Dim instructions = note.GetInstructions(False)
                Dim lines = {first.Value}.ToList()
                For l = 1 To If(instructions.TextLines?.Count, 1) - 1
                    Dim box = NoteLineBox(note, l, map)
                    If box.HasValue Then lines.Add(box.Value)
                Next
                Dim found As New SheetNote With {.Id = CType(CObj(note), IpfcModelItem).Id, .Text = HoleNotes.PlainText(NoteText(instructions)), .Box = ViewCentering.Around(lines), .Note = note}
                Dim view = LeaderView(instructions.Leader)
                If view Is Nothing Then
                    candidates.Add(found)
                ElseIf views.Contains(view) Then
                    attached.Add(found)
                End If
            Catch ex As Exception When Not CreoErrors.IsDisconnected(ex)
                _log.LogDebug(ex, "Note not readable")
            End Try
        Next
        Dim parts = ViewCentering.Parts(boxes, items, attached.Select(Function(n) n.Box))
        Return (attached, candidates.Where(Function(n) ViewCentering.Belongs(parts, n.Box)).ToList())
    End Function

    ''' <summary>The box of one text line of a note, or Nothing when Creo has not drawn it.</summary>
    Private Shared Function NoteLineBox(note As IpfcDetailNoteItem, line As Integer, map As SheetMap) As Drawing.Box?
        Dim envelope = note.GetLineEnvelope(line)
        Dim corners As New List(Of Point2)
        For i = 0 To 1
            For j = 0 To 1
                Dim p = envelope.Item(i).Item(j)
                If p.Item(0) = 0 AndAlso p.Item(1) = 0 Then Return Nothing
                Dim q = map.ToSheet(p.Item(0), p.Item(1))
                corners.Add(New Point2(q.X, q.Y))
            Next
        Next
        Return New Drawing.Box(corners.Min(Function(c) c.X), corners.Min(Function(c) c.Y), corners.Max(Function(c) c.X), corners.Max(Function(c) c.Y))
    End Function

    ''' <summary>The remembered positions of the server's own notes, read again after the views moved.</summary>
    Private Sub RefreshOwnNotes(d As IpfcModel, map As SheetMap)
        Dim own = OwnNotes(d)
        If own.Count = 0 Then Return
        Dim notes = NotesById(d)
        For Each id In own.Keys.ToList()
            Dim note As IpfcDetailNoteItem = Nothing
            If Not notes.TryGetValue(id, note) Then Continue For
            Dim position = NotePosition(note, map)
            If position IsNot Nothing Then own(id) = New DrawingNoteInfo With {.Id = id, .Text = own(id).Text, .Position = position}
        Next
    End Sub

    Private Shared Function Rounded(p As Point2) As Double()
        Return {Math.Round(p.X, 2), Math.Round(p.Y, 2)}
    End Function

    Private Shared Function BoxArray(b As Drawing.Box) As Double()
        Return {Math.Round(b.MinX, 1), Math.Round(b.MinY, 1), Math.Round(b.MaxX, 1), Math.Round(b.MaxY, 1)}
    End Function

End Class
