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
''' show_hole_notes: the notes Creo makes for hole features (M6x12, ⌀6 H7...) in drawing views, the
''' way Annotate → Show Model Annotations → Notes does it. Same macro technique as show_model_axes.
''' </summary>
Partial Public Class VbApiBackend

    Public Function ShowHoleNotesAsync(model As String, view As String, ct As CancellationToken) As Task(Of ShowHoleNotesResult) Implements Core.ICreoBackend.ShowHoleNotesAsync
        Return RunAsync("show_hole_notes",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                If solid Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no part or assembly.", "Create the drawing with new_drawing_from_template.")
                End If
                Dim map = SheetMapOf(CType(CObj(d), IpfcSheetOwner))
                Dim views As New List(Of (V As IpfcView2D, P As ViewProjection))
                For Each v In NamedViews(d, If(String.IsNullOrWhiteSpace(view), Nothing, {view}))
                    Dim info = ViewInfo(v, "", map)
                    If info.Center IsNot Nothing Then views.Add((v, Projection(v, info, map)))
                Next

                Dim warnings As New List(Of String)
                Dim holes = HolesWithNotes(solid, warnings)
                Dim before = NotesById(d)
                Dim result As New List(Of HoleNoteInfo)
                Dim noted As New HashSet(Of Integer) ' the holes whose note is in the drawing
                Dim already = AdoptShownNotes(d, before, holes, noted, map)
                If holes.Count > 0 AndAlso views.Count > 0 Then
                    Dim buffer = CType(CObj(s), IpfcSession).CurrentSelectionBuffer
                    Dim picker As New CMpfcSelect()
                    Dim projections = views.Select(Function(x) x.P).ToList()
                    Dim targets = holes.Select(Function(h) (Hole:=h, Target:=HoleNotes.ChooseView(h.Axis, projections))).ToList()
                    Dim seen As New HashSet(Of Integer)(before.Keys)
                    Try
                        For Each group In targets.GroupBy(Function(t) t.Target.View)
                            Dim v = views.First(Function(x) x.V.Name = group.Key).V
                            buffer.Clear()
                            Dim offered = 0
                            For Each t In group
                                Try
                                    Dim sel = picker.CreateModelItemSelection(CType(CObj(t.Hole.Feature), IpfcModelItem), Nothing)
                                    sel.SelView2D = v
                                    buffer.AddSelection(sel)
                                    offered += 1
                                Catch ex As Exception
                                    _log.LogDebug(ex, "Hole {Id} not selectable in view {View}", t.Hole.Id, v.Name)
                                End Try
                            Next
                            If offered = 0 Then Continue For
                            s.RunMacro(ShowAnnotations.NotesMacro)
                            ' Creo reports nothing back: the notes that are new in the drawing are the ones it showed.
                            ' Registered at once, so that they can be removed even if a later view fails.
                            Dim added = NotesById(d).Where(Function(x) Not seen.Contains(x.Key)).OrderBy(Function(x) x.Key).ToList()
                            For Each n In added
                                OwnNotes(d)(n.Key) = New DrawingNoteInfo With {.Id = n.Key, .Text = HoleNotes.PlainText(NoteText(n.Value.GetInstructions(False)))}
                            Next
                            If AddCounts(added.Select(Function(n) n.Value), group.Select(Function(t) t.Hole).ToList(), warnings) Then
                                CType(CObj(d), IpfcModel2D).Regenerate() ' else the position of a changed note is not readable
                                Dim fresh = NotesById(d)
                                added = added.Where(Function(n) fresh.ContainsKey(n.Key)).Select(Function(n) New KeyValuePair(Of Integer, IpfcDetailNoteItem)(n.Key, fresh(n.Key))).ToList()
                            End If
                            For Each n In added
                                seen.Add(n.Key)
                                Dim text = HoleNotes.PlainText(NoteText(n.Value.GetInstructions(False)))
                                Dim id = HoleNotes.FeatureOf(NoteText(n.Value.GetInstructions(True)))
                                Dim hole = HoleOfNote(holes, noted, id, text)
                                If hole IsNot Nothing Then noted.Add(hole.Id)
                                FillText(holes, id, text)
                                Dim at = NotePosition(n.Value, map)
                                OwnNotes(d)(n.Key) = New DrawingNoteInfo With {.Id = n.Key, .Text = text, .Position = at}
                                result.Add(New HoleNoteInfo With {.NoteId = n.Key, .Text = text, .View = v.Name, .Position = at})
                            Next
                            If group.Any(Function(t) t.Target.Hidden) Then
                                warnings.Add($"No view{If(String.IsNullOrWhiteSpace(view), "", " you asked for")} looks at the open side of these holes, {v.Name} has them behind the part: " &
                                    $"{String.Join(", ", group.Where(Function(t) t.Target.Hidden).Select(Function(t) t.Hole.Text))}. " &
                                    "Better: undo, add the view from that side with add_projected_view, and show the notes again.")
                            End If
                            If group.Any(Function(t) t.Target.Narrow) Then
                                warnings.Add($"No view{If(String.IsNullOrWhiteSpace(view), "", " you asked for")} looks at the counterbore or countersink of these holes, {v.Name} shows only their narrow end: " &
                                    $"{String.Join(", ", group.Where(Function(t) t.Target.Narrow).Select(Function(t) t.Hole.Text))}. " &
                                    "Better: undo, add the view from the other side with add_projected_view, and show the notes again.")
                            End If
                            If group.Any(Function(t) Not t.Target.Circle) Then
                                warnings.Add($"No view{If(String.IsNullOrWhiteSpace(view), "", " you asked for")} shows these holes as circles, so their notes went to {v.Name}: " &
                                    $"{String.Join(", ", group.Where(Function(t) Not t.Target.Circle).Select(Function(t) t.Hole.Text))}. Check where the arrows point.")
                            End If
                        Next
                    Finally
                        Try
                            buffer.Clear()
                        Catch ex As Exception
                            _log.LogDebug(ex, "Selection buffer not cleared")
                        End Try
                    End Try
                End If

                ' Only notes found in the drawing count.
                Dim missing = holes.Where(Function(h) Not noted.Contains(h.Id)).Select(Function(h) h.Text).ToList()
                If missing.Count > 0 Then
                    If result.Count = 0 AndAlso already.Count = 0 Then
                        Throw ShowAnnotations.Ignored(d.FileName, $"hole notes ({String.Join(", ", missing)})", "show the holes' own dimensions with show_model_dimensions instead")
                    End If
                    warnings.Add($"{missing.Count} of {holes.Count} hole note(s) are not in the drawing, Creo did not show them: {String.Join(", ", missing)}. " &
                        "Call the tool again; if they stay away, dimension those holes with show_model_dimensions.")
                End If

                Dim undo As UndoCall = Nothing
                If result.Count > 0 Then
                    undo = New UndoCall("remove_drawing_note", New Dictionary(Of String, Object) From {
                        {"model", d.FileName}, {"note_ids", result.Select(Function(n) n.NoteId).ToArray()}})
                    warnings.Add("Creo chose the text positions: check with export_image, and move the ones that lie on an edge or another text with move_drawing_note.")
                End If
                Return New ShowHoleNotesResult With {
                    .Model = d.FileName, .Shown = result,
                    .AlreadyShown = If(already.Count = 0, Nothing, already),
                    .HoleDimensions = ShownHoleDimensions(d, solid, holes, map),
                    .Undo = undo, .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {model, view})
    End Function

    ''' <summary>
    ''' Writes "(2x)" under the notes of holes that are there more than once. The note in the drawing is a callout to the
    ''' part's note (&amp;Note_1:FID_416), so the text after it is in the drawing only and the values still follow the hole
    ''' (seen live). True when a note was changed.
    ''' </summary>
    Private Function AddCounts(notes As IEnumerable(Of IpfcDetailNoteItem), holes As List(Of NotedHole), warnings As List(Of String)) As Boolean
        Dim changed = False
        For Each note In notes
            Dim hole As NotedHole = Nothing
            Try
                Dim instructions = note.GetInstructions(True)
                Dim id = HoleNotes.FeatureOf(NoteText(instructions))
                hole = holes.Find(Function(h) id.HasValue AndAlso h.Id = id.Value)
                If hole Is Nothing Then Continue For
                Dim count = HoleNotes.CountLine(hole.Text, hole.Count)
                If count Is Nothing Then Continue For
                Dim lines = instructions.TextLines
                Dim above = lines.Item(lines.Count - 1).Texts.Item(0)
                Dim text = (New CCpfcDetailText()).Create(count)
                ' Without these the line gets the drawing's default font and size.
                text.FontName = above.FontName
                text.TextHeight = above.TextHeight
                text.TextWidthFactor = above.TextWidthFactor
                text.TextThickness = above.TextThickness
                text.TextSlantAngle = above.TextSlantAngle
                Dim parts As New CpfcDetailTexts()
                parts.Append(text)
                lines.Append((New CCpfcDetailTextLine()).Create(parts))
                instructions.TextLines = lines
                note.KeepArrowTypeAsIs(True)
                note.Modify(instructions)
                changed = True
            Catch ex As Exception
                _log.LogWarning(ex, "Count not added to a hole note")
                If hole IsNot Nothing Then warnings.Add($"Creo refused the count ({hole.Count}x) under the note {hole.Text}; add it in Creo.")
            End Try
        Next
        Return changed
    End Function

    Private NotInheritable Class NotedHole
        Public Property Id As Integer
        Public Property Feature As IpfcFeature
        Public Property Text As String
        ''' <summary>Where the hole opens to, or Nothing when it has no readable cylinder.</summary>
        Public Property Axis As HoleAxis
        ''' <summary>How many holes the note stands for: those of the feature and of pattern members without a note.</summary>
        Public Property Count As Integer = 1
    End Class

    ''' <summary>The hole features that own a note. Notes of the part itself (the title-block notes of the company start part) are left out.</summary>
    Private Function HolesWithNotes(solid As IpfcModel, warnings As List(Of String)) As List(Of NotedHole)
        Dim result = HoleNoteTexts(solid)
        Dim noted = result.Select(Function(h) h.Id).ToHashSet()
        Dim holeCount = 0
        Dim members As New Dictionary(Of Integer, Integer) ' pattern member without a note -> its leader
        If TypeOf solid Is IpfcSolid Then
            Dim all = CType(CObj(solid), IpfcSolid).ListFeaturesByType(True, EpfcFeatureType.EpfcFEATTYPE_HOLE)
            If all IsNot Nothing Then holeCount = all.Count
            For i = 0 To holeCount - 1
                Try
                    Dim id = CType(CObj(all.Item(i)), IpfcModelItem).Id
                    If noted.Contains(id) Then Continue For
                    Dim leader = all.Item(i).Pattern?.PatternLeader
                    If leader IsNot Nothing Then members(id) = CType(CObj(leader), IpfcModelItem).Id
                Catch ex As Exception
                    _log.LogDebug(ex, "Pattern of a hole not readable")
                End Try
            Next
        End If
        Dim axes = HoleAxes(solid, noted.Concat(members.Keys).ToHashSet())
        For Each h In result
            Dim axis As HoleAxis = Nothing
            If Not axes.TryGetValue(h.Id, axis) Then Continue For
            h.Axis = axis
            h.Count = axis.Count + members.Where(Function(m) m.Value = h.Id AndAlso axes.ContainsKey(m.Key)).Sum(Function(m) axes(m.Key).Count)
        Next
        If holeCount > result.Count Then
            warnings.Add($"{holeCount - result.Count} of {holeCount} hole feature(s) in {solid.FileName} have no note of their own (simple holes, or members of a pattern): dimension those with show_model_dimensions.")
        ElseIf holeCount = 0 Then
            warnings.Add($"{solid.FileName} has no hole features, so there are no hole notes (holes made as extruded cuts have none; an assembly drawing does not show its parts' notes). Use show_model_dimensions.")
        End If
        Return result
    End Function

    ''' <summary>The hole features that own a note, with its text. Axis is not read.</summary>
    Private Function HoleNoteTexts(solid As IpfcModel) As List(Of NotedHole)
        Dim result As New List(Of NotedHole)
        Dim notes = CType(CObj(solid), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_NOTE)
        If notes IsNot Nothing Then
            For i = 0 To notes.Count - 1
                Try
                    Dim note = CType(CObj(notes.Item(i)), IpfcNote)
                    ' The owner comes as a plain model item that does not cast to a feature (seen live): fetch it by id.
                    ' Notes of the part itself have no owner.
                    Dim owner = note.GetOwner()
                    If owner Is Nothing OrElse CType(owner.Type, EpfcModelItemType) <> EpfcModelItemType.EpfcITEM_FEATURE Then Continue For
                    Dim id = owner.Id
                    ' A feature can own more notes: a pattern leader had two unfilled templates ("METRIC_SIZE[.1]x...")
                    ' before the real "M3x8.0" (seen live). The first note counts, unless only a later one names a thread.
                    Dim known = result.Find(Function(h) h.Id = id)
                    If known IsNot Nothing AndAlso HoleThread.Of(known.Text) IsNot Nothing Then Continue For
                    Dim f = CType(CObj(solid), IpfcSolid).GetFeatureById(id)
                    If f Is Nothing OrElse CType(f.FeatType, EpfcFeatureType) <> EpfcFeatureType.EpfcFEATTYPE_HOLE Then Continue For
                    Dim lines = note.GetText(False)
                    Dim text As New List(Of String)
                    For k = 0 To lines.Count - 1
                        text.Add(HoleNotes.PlainText(lines.Item(k)))
                    Next
                    Dim joined = String.Join(" / ", text)
                    If known Is Nothing Then
                        result.Add(New NotedHole With {.Id = id, .Feature = f, .Text = joined})
                    ElseIf HoleThread.Of(joined) IsNot Nothing Then
                        known.Text = joined
                    End If
                Catch ex As Exception
                    _log.LogDebug(ex, "Model note not readable")
                End Try
            Next
        End If
        Return result
    End Function

    ''' <summary>Where the given hole features open to, read from the part's surfaces (the feature's own list also has consumed ones).</summary>
    Private Function HoleAxes(solid As IpfcModel, holeIds As ICollection(Of Integer)) As Dictionary(Of Integer, HoleAxis)
        Dim result As New Dictionary(Of Integer, HoleAxis)
        If holeIds.Count = 0 Then Return result
        Dim surfaces = CType(CObj(solid), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_SURFACE)
        If surfaces Is Nothing Then Return result
        Dim byHole As New Dictionary(Of Integer, List(Of HoleSurface))
        For i = 0 To surfaces.Count - 1
            Try
                Dim srf = TryCast(surfaces.Item(i), IpfcSurface)
                If srf Is Nothing Then Continue For
                Dim f = srf.GetFeature()
                If f Is Nothing Then Continue For
                Dim id = CType(CObj(f), IpfcModelItem).Id
                If Not holeIds.Contains(id) Then Continue For
                Dim direction As Vec3? = Nothing
                Dim origin As Vec3? = Nothing
                Dim radius = 0.0
                If srf.GetSurfaceType() = CInt(EpfcSurfaceType.EpfcSURFACE_CYLINDER) Then
                    Dim frame = CType(CObj(srf), IpfcTransformedSurface).CoordSys
                    direction = V3(frame.GetZAxis())
                    origin = V3(frame.GetOrigin())
                    radius = CType(CObj(srf), IpfcCylinder).Radius
                End If
                Dim box = srf.GetXYZExtents()
                If Not byHole.ContainsKey(id) Then byHole(id) = New List(Of HoleSurface)
                byHole(id).Add(New HoleSurface(radius, direction, V3(box.Item(0)), V3(box.Item(1)), origin))
            Catch ex As Exception
                _log.LogDebug(ex, "Surface of a hole not readable")
            End Try
        Next
        For Each h In byHole
            Dim axis = HoleNotes.AxisOf(h.Value)
            If axis IsNot Nothing Then result(h.Key) = axis
        Next
        Return result
    End Function

    Private Function NotesById(d As IpfcModel) As Dictionary(Of Integer, IpfcDetailNoteItem)
        Dim result As New Dictionary(Of Integer, IpfcDetailNoteItem)
        Dim items = CType(CObj(d), IpfcDetailItemOwner).ListDetailItems(EpfcDetailType.EpfcDETAIL_NOTE, Nothing)
        If items Is Nothing Then Return result
        For i = 0 To items.Count - 1
            Dim note = TryCast(items.Item(i), IpfcDetailNoteItem)
            If note IsNot Nothing Then result(CType(CObj(note), IpfcModelItem).Id) = note
        Next
        Return result
    End Function

    ''' <summary>Lower-left corner of the note's first line on the sheet, or Nothing.</summary>
    Private Function NotePosition(note As IpfcDetailNoteItem, map As SheetMap) As Double()
        Try
            ' Four corners as two pairs: upper left/right, then lower left/right (read live on an unrotated note).
            Dim corner = note.GetLineEnvelope(0).Item(1).Item(0)
            ' All zero: Creo has not drawn the note since it changed.
            If corner.Item(0) = 0 AndAlso corner.Item(1) = 0 Then Return Nothing
            Dim p = map.ToSheet(corner.Item(0), corner.Item(1))
            Return {Math.Round(p.X, 2), Math.Round(p.Y, 2)}
        Catch ex As Exception
            _log.LogDebug(ex, "Position of a note not readable")
            Return Nothing
        End Try
    End Function

    ''' <summary>
    ''' The hole notes the drawing already shows: notes with a leader that call out the note of one of the holes, or have
    ''' its text, also with lines added under it such as "(2x)". They count as the server's own from here on, so that they can be moved and removed after a restart too.
    ''' </summary>
    Private Function AdoptShownNotes(d As IpfcModel, notes As Dictionary(Of Integer, IpfcDetailNoteItem), holes As List(Of NotedHole), noted As HashSet(Of Integer), map As SheetMap) As List(Of DrawingNoteInfo)
        Dim result As New List(Of DrawingNoteInfo)
        For Each n In notes.OrderBy(Function(x) x.Key)
            Try
                Dim instructions = n.Value.GetInstructions(False)
                Dim text = HoleNotes.PlainText(NoteText(instructions))
                Dim id = HoleNotes.FeatureOf(NoteText(n.Value.GetInstructions(True)))
                Dim hole = HoleOfNote(holes, noted, id, text)
                If hole Is Nothing Then Continue For
                Dim leaders = instructions.Leader?.Leaders
                If leaders Is Nothing OrElse leaders.Count = 0 Then Continue For
                Dim info As New DrawingNoteInfo With {.Id = n.Key, .Text = text, .Position = NotePosition(n.Value, map)}
                OwnNotes(d)(n.Key) = info
                result.Add(info)
                noted.Add(hole.Id)
                FillText(holes, id, text)
            Catch ex As Exception
                _log.LogDebug(ex, "Note {Id} not readable", n.Key)
            End Try
        Next
        Return result
    End Function

    ''' <summary>
    ''' The hole a note of the drawing belongs to: the one in its callout, or without a callout one with the same text,
    ''' preferably one that has no note yet. Nothing when it is not a hole's note.
    ''' </summary>
    Private Shared Function HoleOfNote(holes As List(Of NotedHole), noted As HashSet(Of Integer), id As Integer?, text As String) As NotedHole
        If id.HasValue Then Return holes.Find(Function(h) h.Id = id.Value)
        Dim same = holes.Where(Function(h) HoleNotes.IsNoteOf(text, h.Text)).ToList()
        Return If(same.Find(Function(h) Not noted.Contains(h.Id)), same.FirstOrDefault())
    End Function

    ''' <summary>
    ''' Some notes read unfilled in the part ("⌀DIAMETER[.1] - THRU", seen live); only the drawing has their values. Then the
    ''' hole takes the text that the drawing shows.
    ''' </summary>
    Private Shared Sub FillText(holes As List(Of NotedHole), id As Integer?, shown As String)
        Dim hole = holes.Find(Function(h) id.HasValue AndAlso h.Id = id.Value)
        If hole IsNot Nothing AndAlso hole.Text.Contains("[.") Then hole.Text = shown.Split(ChrW(10))(0)
    End Sub

    ''' <summary>The holes' own dimensions that the drawing shows now, with whether the hole's note already gives them.</summary>
    Private Function ShownHoleDimensions(d As IpfcModel, solid As IpfcModel, holes As List(Of NotedHole), map As SheetMap) As List(Of DrawingDimensionInfo)
        Dim shown = ShownDimensions(d, solid, map)
        Dim result As New List(Of DrawingDimensionInfo)
        For Each h In holes
            Dim symbols As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Dim all As New List(Of (Value As Double, Type As String))
            Try
                Dim dims = h.Feature.ListSubItems(EpfcModelItemType.EpfcITEM_DIMENSION)
                If dims Is Nothing Then Continue For
                For i = 0 To dims.Count - 1
                    Dim b = CType(CObj(dims.Item(i)), IpfcBaseDimension)
                    symbols.Add(b.Symbol)
                    all.Add((Math.Round(b.DimValue, 6), DimTypeName(CType(b.DimType, EpfcDimensionType))))
                Next
            Catch ex As Exception
                _log.LogDebug(ex, "Dimensions of a hole not readable")
            End Try
            For Each x In shown.Where(Function(y) symbols.Contains(y.Symbol))
                result.Add(New DrawingDimensionInfo With {.Symbol = x.Symbol, .Value = x.Value, .Type = x.Type, .View = x.View, .Position = x.Position,
                    .InNote = HoleNotes.Repeats(h.Text, x.Value, x.Type, all)})
            Next
        Next
        Return result
    End Function

    ' ---------------------------------------------------------------- move_drawing_note

    Public Function MoveDrawingNoteAsync(model As String, noteId As Integer, position As Double(), ct As CancellationToken) As Task(Of MoveNoteResult) Implements Core.ICreoBackend.MoveDrawingNoteAsync
        Return RunAsync("move_drawing_note",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                Dim own = OwnNotes(d)
                Dim note As IpfcDetailNoteItem = Nothing
                If Not own.ContainsKey(noteId) OrElse Not NotesById(d).TryGetValue(noteId, note) Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"Note {noteId} of {d.FileName} was not added by this server, or it is gone.",
                        "Only notes from add_drawing_note and show_hole_notes can be moved. For hole notes from an earlier session call show_hole_notes once: it lists them in already_shown.")
                End If
                ShowAndActivate(s, d)
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                Dim sheet = SheetOf(sheets)
                Dim at = TitleBlockFields.SheetPosition(position, sheet.Width, sheet.Height)
                Dim map = SheetMapOf(sheets)
                Dim before = If(NotePosition(note, map), own(noteId).Position)

                Dim now = MoveNoteTo(d, noteId, note, at, map)
                Dim info As New DrawingNoteInfo With {.Id = noteId, .Text = own(noteId).Text, .Position = If(now, {Math.Round(at(0), 2), Math.Round(at(1), 2)})}
                own(noteId) = info
                Return New MoveNoteResult With {
                    .Model = d.FileName, .Note = info,
                    .Undo = If(before Is Nothing, Nothing, New UndoCall("move_drawing_note", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"note_id", noteId}, {"position", before}})),
                    .Warnings = If(now Is Nothing, New List(Of String) From {"Creo did not report where the text is now: check with export_image."}, Nothing)}
            End Function, ct, New With {model, noteId, position})
    End Function

    ''' <summary>
    ''' Puts the lower-left corner of the note's first line at a sheet position. Returns where the text is now, or Nothing
    ''' when Creo does not say.
    ''' </summary>
    Private Function MoveNoteTo(d As IpfcModel, noteId As Integer, note As IpfcDetailNoteItem, at As Double(), map As SheetMap) As Double()
        ' The attachment point is not the text's corner (with a leader it is the leader's end, on either side of the
        ' text). So place it, read where the text went, and correct by the difference.
        Dim target = {at(0), at(1)}
        Dim now As Double() = Nothing
        For attempt = 1 To 3
            PlaceNote(note, (New CCpfcFreeAttachment()).Create(ScreenPoint(target, map)))
            CType(CObj(d), IpfcModel2D).Regenerate() ' a repaint is not enough for GetLineEnvelope
            now = NotePosition(NotesById(d)(noteId), map)
            If now Is Nothing Then Exit For
            Dim dx = at(0) - now(0), dy = at(1) - now(1)
            If Math.Abs(dx) < 0.1 AndAlso Math.Abs(dy) < 0.1 Then Exit For
            target = {target(0) + dx, target(1) + dy}
            If attempt = 3 Then _log.LogInformation("Note {Id} is {Dx}, {Dy} mm off its target", noteId, dx, dy)
        Next
        Return now
    End Function

    ''' <summary>
    ''' Moves a note's text. A note with a leader goes through Modify: SetFreeAttachment also moves it, but cuts its link to
    ''' the model note, so that Creo offers the same hole note a second time (seen live).
    ''' </summary>
    Private Shared Sub PlaceNote(note As IpfcDetailNoteItem, place As IpfcFreeAttachment)
        Dim instructions = note.GetInstructions(True)
        Dim leader = instructions.Leader
        If leader?.Leaders Is Nothing OrElse leader.Leaders.Count = 0 Then
            note.SetFreeAttachment(place)
            Return
        End If
        ' The text belongs to the view of its hole (it moves with the view, and the view counts as not empty): keep that.
        Dim old = leader.ItemAttachment
        If old IsNot Nothing AndAlso CType(old.GetType(), EpfcAttachmentType) = EpfcAttachmentType.EpfcATTACH_FREE Then
            Dim view = CType(CObj(old), IpfcFreeAttachment).View
            If view IsNot Nothing Then place.View = view
        End If
        leader.ItemAttachment = CType(CObj(place), IpfcAttachment)
        instructions.Leader = leader
        note.KeepArrowTypeAsIs(True)
        note.Modify(instructions)
    End Sub

End Class
