Imports System.Threading
Imports CreoMcp.Core.Drawing
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Names
Imports Microsoft.Extensions.Logging
Imports pfcls

' Drawing annotations: title block fields, free notes, model dimensions shown in views;
' seen live on Creo 12.4:
' - The format's notes are listed with the drawing's own notes (ListDetailItems on the drawing). Their callouts (&NAME)
'   resolve from the drawn model's parameters when the format is placed; later value changes show, but a parameter
'   made afterwards does not (the note keeps "&NAME"; Regenerate, RegenerateSheet, SetSheetFormat did not help).
'   Parameters made on the drawing did not change the title block.
' - DetailItem.Delete removes a note (DetailNoteItem.Remove only undraws it).
' - CreateFreeNote makes a hidden note; Show throws XToolkitUnsupported but displays it. Callouts in the text are resolved.
' - BaseDimension.Show(DrawingDimensionShowInstructions(view)) shows a model dimension in a view; views that cannot show it
'   throw (XToolkitGeneralError / XToolkitInvalidMatrix). Dimension2D.Location moves the text (and the dimension line).
' - Model dimensions give no orientation (GetOrientationHint, GetDimensionSenses: XToolkitInvalidItem), and Erase does not
'   hide them: the AI places them with move_drawing_dimension and checks with export_image.
Partial Public NotInheritable Class VbApiBackend

    ' Notes this server added, per drawing file name. Only the worker thread touches it.
    Private ReadOnly _notes As New Dictionary(Of String, Dictionary(Of Integer, DrawingNoteInfo))(StringComparer.OrdinalIgnoreCase)

    ' ---------------------------------------------------------------- list_drawing_annotations

    Public Function ListDrawingAnnotationsAsync(model As String, ct As CancellationToken) As Task(Of DrawingAnnotations) Implements Core.ICreoBackend.ListDrawingAnnotationsAsync
        Return RunAsync("list_drawing_annotations",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                Dim solid = DrawnModel(d)
                Dim map = SheetMapOf(CType(CObj(d), IpfcSheetOwner))
                Dim warnings As New List(Of String)

                ' Callouts in the other notes (the format's), with whether the sheet shows a value: a callout that had no
                ' parameter when the format was placed stays "&NAME" even after the parameter is made (seen live).
                Dim own = OwnNotes(d)
                Dim names As New List(Of String)
                Dim filled As New Dictionary(Of String, Boolean)(StringComparer.OrdinalIgnoreCase)
                Dim other = 0
                Dim items = CType(CObj(d), IpfcDetailItemOwner).ListDetailItems(EpfcDetailType.EpfcDETAIL_NOTE, 1)
                If items IsNot Nothing Then
                    For i = 0 To items.Count - 1
                        Dim note = TryCast(items.Item(i), IpfcDetailNoteItem)
                        If note Is Nothing Then Continue For
                        If own.ContainsKey(CType(CObj(note), IpfcModelItem).Id) Then Continue For
                        other += 1
                        Try
                            Dim raw = NoteText(note.GetInstructions(True))
                            Dim shown = NoteText(note.GetInstructions(False))
                            For Each f In TitleBlockFields.Parse({raw})
                                If filled.ContainsKey(f) Then Continue For
                                names.Add(f)
                                filled(f) = shown.IndexOf("&" & f, StringComparison.OrdinalIgnoreCase) < 0
                            Next
                        Catch ex As Exception
                            _log.LogDebug(ex, "Note text not readable")
                        End Try
                    Next
                End If

                Dim fields As New List(Of TitleBlockField)
                For Each f In names
                    Dim value = If(solid Is Nothing, Nothing, ParamText(solid, f))
                    Dim source = If(value IsNot Nothing, "model", If(TitleBlockFields.SystemNames.Contains(f), "system", "missing"))
                    fields.Add(New TitleBlockField With {.Field = f, .Source = source, .Value = value, .Filled = filled(f)})
                Next
                Dim missing = fields.Where(Function(f) f.Source = "missing").Select(Function(f) f.Field).ToList()
                Dim stale = fields.Where(Function(f) f.Source = "model" AndAlso Not f.Filled).Select(Function(f) f.Field).ToList()
                If solid IsNot Nothing AndAlso missing.Count > 0 Then
                    warnings.Add($"Title block fields without a value: {String.Join(", ", missing)}. They come from the parameters of {solid.FileName}: set them there with set_parameter (create: true), then make the drawing again (close_model with discard_changes, then new_drawing_from_template). Creo fills a field only when the format is placed.")
                End If
                If stale.Count > 0 Then
                    warnings.Add($"{String.Join(", ", stale)}: the model has a value but the sheet still shows &NAME, because the parameter did not exist when the drawing was made. Make the drawing again (close_model with discard_changes, then new_drawing_from_template).")
                End If

                Return New DrawingAnnotations With {
                    .Model = d.FileName, .DrawingModel = solid?.FileName, .TitleBlock = fields,
                    .Notes = own.Values.OrderBy(Function(n) n.Id).ToList(), .OtherNoteCount = other,
                    .Dimensions = DimensionsInOwnWindow(s, d, solid, map), .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {model})
    End Function

    ' ---------------------------------------------------------------- add_drawing_note / remove_drawing_note

    Public Function AddDrawingNoteAsync(model As String, text As String, position As Double(), ct As CancellationToken) As Task(Of DrawingNoteResult) Implements Core.ICreoBackend.AddDrawingNoteAsync
        Dim lines = TitleBlockFields.NoteLines(text)
        Return RunAsync("add_drawing_note",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ' Notes and dimensions are shown only for the drawing in the current window (Show failed otherwise).
                ShowAndActivate(s, d)
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                Dim sheet = SheetOf(sheets)
                Dim at = TitleBlockFields.SheetPosition(position, sheet.Width, sheet.Height)
                Dim map = SheetMapOf(sheets)

                ' The format's font: Creo's default note font has no ő/ű, a national format font (magyar_iso30985font) has.
                Dim font = FormatFont(d)
                Dim textLines As New CpfcDetailTextLines()
                For Each line In lines
                    Dim parts As New CpfcDetailTexts()
                    ' An empty text item is refused: a blank line becomes one space.
                    Dim item = (New CCpfcDetailText()).Create(If(line.Length = 0, " ", line))
                    parts.Append(item)
                    textLines.Append((New CCpfcDetailTextLine()).Create(parts))
                Next
                Dim screen = map.ToScreen(at(0), at(1))
                Dim p As New CpfcPoint3D()
                p.Set(0, screen.X)
                p.Set(1, screen.Y)
                p.Set(2, 0.0)
                Dim attach = (New CCpfcFreeAttachment()).Create(p)
                Dim note = CType(CObj(d), IpfcDetailItemOwner).CreateFreeNote(textLines, attach)
                Dim id = CType(CObj(note), IpfcModelItem).Id
                Dim info As New DrawingNoteInfo With {.Id = id, .Text = String.Join(vbLf, lines), .Position = {Math.Round(at(0), 2), Math.Round(at(1), 2)}}
                ' Registered at once, so remove_drawing_note can delete it even if a step below fails.
                OwnNotes(d)(id) = info
                Dim problems As New List(Of String)
                If font IsNot Nothing Then
                    Try
                        Dim style = note.GetNoteTextStyle()
                        style.SetFont(font)
                        note.SetNoteTextStyle(style)
                    Catch ex As Exception
                        _log.LogInformation(ex, "Note font {Font} not set", font)
                        font = Nothing
                    End Try
                End If
                ' A new free note is not displayed. Show throws XToolkitUnsupported but displays it (seen live).
                Try
                    note.Show()
                Catch ex As Exception
                    _log.LogDebug(ex, "Note.Show")
                End Try
                Try
                    If Not note.IsDisplayed() Then note.SetDisplayed(True)
                Catch ex As Exception
                    _log.LogInformation(ex, "Note display state")
                    problems.Add("Creo may not display the note yet: check with export_image.")
                End Try
                Dim warnings As New List(Of String)(problems)
                If font Is Nothing AndAlso lines.Any(Function(l) l.Any(Function(c) AscW(c) > 255)) Then
                    warnings.Add("The text has letters outside Latin-1 (e.g. ő, ű). Creo's default note font may show them as boxes: check with export_image.")
                End If
                Return New DrawingNoteResult With {
                    .Model = d.FileName, .Note = info,
                    .Undo = New UndoCall("remove_drawing_note", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"note_id", id}}),
                    .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {model, text, position})
    End Function

    Public Function RemoveDrawingNoteAsync(model As String, noteIds As IReadOnlyList(Of Integer), ct As CancellationToken) As Task(Of RemoveNoteResult) Implements Core.ICreoBackend.RemoveDrawingNoteAsync
        Return RunAsync("remove_drawing_note",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                Dim own = OwnNotes(d)
                Dim wanted = noteIds.Distinct().ToList()
                Dim foreign = wanted.Where(Function(id) Not own.ContainsKey(id)).ToList()
                If wanted.Count = 0 OrElse foreign.Count > 0 Then
                    Throw New CreoException(ErrorCode.InvalidArgument,
                        If(wanted.Count = 0, "No note id was given.", $"Note {String.Join(", ", foreign)} was not added by this server to {d.FileName}; nothing was removed."),
                        "Only notes from add_drawing_note and show_hole_notes can be removed (see list_drawing_annotations). Other notes belong to the user or the format.")
                End If
                ' Delete, not Remove: Remove only undraws the note (and threw XToolkitGeneralError live). For a hole note,
                ' Delete takes it off the drawing only: the part keeps the note (checked live).
                Dim items = NotesById(d)
                For Each id In wanted
                    Dim item As IpfcDetailNoteItem = Nothing
                    If items.TryGetValue(id, item) Then
                        CType(CObj(item), IpfcDetailItem).Delete()
                    Else
                        _log.LogInformation("Note {Id} was already gone from {Drawing}", id, d.FileName)
                    End If
                    own.Remove(id)
                Next
                Return New RemoveNoteResult With {.Model = d.FileName, .NoteIds = wanted}
            End Function, ct, New With {model, noteIds})
    End Function

    ' ---------------------------------------------------------------- show_model_dimensions

    Public Function ShowModelDimensionsAsync(model As String, view As String, dimensions As IReadOnlyList(Of String), ct As CancellationToken) As Task(Of ShowDimensionsResult) Implements Core.ICreoBackend.ShowModelDimensionsAsync
        Return RunAsync("show_model_dimensions",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ' Notes and dimensions are shown only for the drawing in the current window (Show failed otherwise).
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                If solid Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no part or assembly.", "Create the drawing with new_drawing_from_template.")
                End If
                Dim model2d = CType(CObj(d), IpfcModel2D)
                Dim map = SheetMapOf(CType(CObj(d), IpfcSheetOwner))

                ' Largest view first: it shows the most (e.g. hole positions where the holes are circles).
                Dim views As New List(Of (V As IpfcView2D, Area As Double))
                Dim all = model2d.List2DViews()
                If all IsNot Nothing Then
                    For i = 0 To all.Count - 1
                        Dim v = all.Item(i)
                        Dim area = 0.0
                        Try
                            Dim o = v.Outline
                            area = Math.Abs((o.Item(1).Item(0) - o.Item(0).Item(0)) * (o.Item(1).Item(1) - o.Item(0).Item(1)))
                        Catch ex As Exception
                        End Try
                        views.Add((v, area))
                    Next
                End If
                If views.Count = 0 Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no views.", "Create the drawing with views: new_drawing_from_template with views standard.")
                End If
                Dim order = views.OrderByDescending(Function(x) x.Area).Select(Function(x) x.V).ToList()
                If Not String.IsNullOrWhiteSpace(view) Then
                    Dim match = NameMatch.Find(order.Select(Function(v) v.Name).ToList(), view)
                    If match Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{view}'.",
                            $"Use one of: {String.Join(", ", order.Select(Function(v) v.Name))}; or omit view to use all views.")
                    End If
                    order = order.Where(Function(v) v.Name = match).ToList()
                End If

                Dim already As New HashSet(Of String)(ShownDimensions(d, solid, map).Select(Function(x) x.Symbol), StringComparer.OrdinalIgnoreCase)
                ' Only these symbols when given (e.g. the undo of hide_drawing_dimensions).
                Dim only As HashSet(Of String) = Nothing
                If dimensions IsNot Nothing AndAlso dimensions.Any(Function(x) Not String.IsNullOrWhiteSpace(x)) Then
                    only = New HashSet(Of String)(dimensions.Where(Function(x) Not String.IsNullOrWhiteSpace(x)).Select(Function(x) x.Trim()), StringComparer.OrdinalIgnoreCase)
                End If
                Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                Dim skipped As New List(Of SkippedDimension)
                Dim dims = CType(CObj(solid), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_DIMENSION)
                If dims IsNot Nothing Then
                    For i = 0 To dims.Count - 1
                        Dim dimension = TryCast(dims.Item(i), IpfcBaseDimension)
                        If dimension Is Nothing Then Continue For
                        Dim symbol As String
                        Dim value As Double
                        Try
                            symbol = dimension.Symbol
                            value = dimension.DimValue
                        Catch ex As Exception
                            ' Placeholder dimensions of pattern members and UDF groups.
                            Continue For
                        End Try
                        If only IsNot Nothing AndAlso Not only.Contains(symbol) Then Continue For
                        seen.Add(symbol)
                        If already.Contains(symbol) Then Continue For
                        If Math.Abs(value) < 0.000000001 Then
                            skipped.Add(New SkippedDimension With {.Symbol = symbol, .Value = 0, .Reason = "value 0 (a sketch or placement offset)"})
                            Continue For
                        End If
                        Dim shown = False
                        For Each v In order
                            Try
                                dimension.Show((New CCpfcDrawingDimensionShowInstructions()).Create(v, Nothing))
                                shown = True
                                Exit For
                            Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException
                                ' This view cannot show it (not parallel to the view plane): try the next one.
                            End Try
                        Next
                        If Not shown Then
                            skipped.Add(New SkippedDimension With {.Symbol = symbol, .Value = Math.Round(value, 6),
                                .Reason = If(order.Count = 1, $"view {order(0).Name} cannot show it", "no view can show it (it is not parallel to any view, or it belongs to a pattern)")})
                        End If
                    Next
                End If
                If only IsNot Nothing Then
                    For Each missing In only.Where(Function(x) Not seen.Contains(x))
                        skipped.Add(New SkippedDimension With {.Symbol = missing, .Reason = $"{solid.FileName} has no dimension {missing}"})
                    Next
                End If
                Try
                    model2d.Regenerate()
                Catch ex As Exception
                    _log.LogInformation(ex, "Drawing regenerate after showing dimensions failed")
                End Try
                Dim result = ShownDimensions(d, solid, map)
                Dim warnings As New List(Of String) From {
                    "Creo places the dimensions where the model's sketch had them, so some overlap the views or each other (see collisions). Call arrange_drawing_dimensions next, then look with export_image."}
                Return New ShowDimensionsResult With {.Model = d.FileName, .Shown = result, .Skipped = skipped, .Warnings = warnings,
                    .Collisions = CollisionsOf(s, d, solid, map)}
            End Function, ct, New With {model, view})
    End Function

    ' ---------------------------------------------------------------- hide_drawing_dimensions

    Public Function HideDrawingDimensionsAsync(model As String, dimensions As IReadOnlyList(Of String), ct As CancellationToken) As Task(Of HideDimensionsResult) Implements Core.ICreoBackend.HideDrawingDimensionsAsync
        Dim wanted = If(dimensions, New List(Of String)()).Where(Function(x) Not String.IsNullOrWhiteSpace(x)).Select(Function(x) x.Trim()).
            Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        If wanted.Count = 0 Then
            Throw New CreoException(ErrorCode.InvalidArgument, "dimensions is empty.", "Give the symbols to hide, e.g. [""d22""] (see list_drawing_annotations).")
        End If
        Return RunAsync("hide_drawing_dimensions",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                Dim map = SheetMapOf(CType(CObj(d), IpfcSheetOwner))
                ' Check all first, so an unknown symbol hides nothing.
                Dim targets As New List(Of IpfcDimension2D)
                For Each symbol In wanted
                    Dim target = FindShown(d, solid, symbol)
                    If target Is Nothing Then
                        Dim shown = ShownDimensions(d, solid, map).Select(Function(x) x.Symbol).ToList()
                        Throw New CreoException(ErrorCode.InvalidArgument, $"Dimension '{symbol}' is not shown in {d.FileName}; nothing was hidden.",
                            If(shown.Count = 0, "The drawing shows no model dimensions.", $"Shown dimensions: {String.Join(", ", shown)}."))
                    End If
                    targets.Add(target)
                Next
                ' EraseFromModel2D removes the dimension from the drawing only; the model keeps it unchanged and
                ' Show brings it back (seen live).
                Dim hidden As New List(Of DrawingDimensionInfo)
                For Each target In targets
                    hidden.Add(DescribeShown(target, map))
                    target.EraseFromModel2D()
                Next
                Dim symbols = hidden.Select(Function(h) h.Symbol).ToList()
                Return New HideDimensionsResult With {
                    .Model = d.FileName, .Hidden = hidden,
                    .Undo = New UndoCall("show_model_dimensions", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"dimensions", symbols}}),
                    .Warnings = New List(Of String) From {
                        "The undo shows them again at Creo's default place; move them back with move_drawing_dimensions using the positions in hidden."}}
            End Function, ct, New With {model, dimensions})
    End Function

    ' ---------------------------------------------------------------- move_drawing_dimension

    Public Function MoveDrawingDimensionAsync(model As String, dimension As String, position As Double(), ct As CancellationToken) As Task(Of MoveDimensionResult) Implements Core.ICreoBackend.MoveDrawingDimensionAsync
        Return RunAsync("move_drawing_dimension",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ' Notes and dimensions are shown only for the drawing in the current window (Show failed otherwise).
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                Dim sheet = SheetOf(sheets)
                Dim at = TitleBlockFields.SheetPosition(position, sheet.Width, sheet.Height)
                Dim map = SheetMapOf(sheets)
                Dim target = FindShown(d, solid, dimension)
                If target Is Nothing Then
                    Dim shown = ShownDimensions(d, solid, map).Select(Function(x) x.Symbol).ToList()
                    Throw New CreoException(ErrorCode.InvalidArgument, $"Dimension '{dimension}' is not shown in {d.FileName}.",
                        If(shown.Count = 0, "Show the model's dimensions first with show_model_dimensions.", $"Shown dimensions: {String.Join(", ", shown)}."))
                End If
                Dim before = DescribeShown(target, map)
                SetLocation(target, map, at(0), at(1))
                Dim after = DescribeShown(target, map)
                Return New MoveDimensionResult With {
                    .Model = d.FileName, .Dimension = after, .Collisions = CollisionsOf(s, d, solid, map, {after.Symbol}),
                    .Undo = If(before.Position Is Nothing, Nothing,
                        New UndoCall("move_drawing_dimension", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"dimension", before.Symbol}, {"position", before.Position}}))}
            End Function, ct, New With {model, dimension, position})
    End Function

    ' ---------------------------------------------------------------- move_drawing_dimensions / arrange_drawing_dimensions

    Public Function MoveDrawingDimensionsAsync(model As String, moves As IReadOnlyList(Of DimensionPositionInput), ct As CancellationToken) As Task(Of ArrangeDimensionsResult) Implements Core.ICreoBackend.MoveDrawingDimensionsAsync
        If moves Is Nothing OrElse moves.Count = 0 Then
            Throw New CreoException(ErrorCode.InvalidArgument, "moves is empty.", "Give a list of {dimension, position}, e.g. [{""dimension"": ""d19"", ""position"": [40, 165]}].")
        End If
        Return RunAsync("move_drawing_dimensions",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ShowAndActivate(s, d)
                Dim solid = DrawnModel(d)
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                Dim sheet = SheetOf(sheets)
                Dim map = SheetMapOf(sheets)
                ' Check all first, so a bad entry moves nothing.
                Dim planned As New List(Of (Dim2 As IpfcDimension2D, At As Double()))
                For Each mv In moves
                    Dim at = TitleBlockFields.SheetPosition(mv?.Position, sheet.Width, sheet.Height, $"position of {mv?.Dimension}")
                    Dim target = FindShown(d, solid, mv.Dimension)
                    If target Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"Dimension '{mv.Dimension}' is not shown in {d.FileName}; nothing was moved.",
                            "Use symbols from show_model_dimensions or list_drawing_annotations.")
                    End If
                    planned.Add((target, at))
                Next
                Dim moved As New List(Of ArrangedDimension)
                For Each p In planned
                    Dim before = DescribeShown(p.Dim2, map)
                    SetLocation(p.Dim2, map, p.At(0), p.At(1))
                    moved.Add(New ArrangedDimension With {.Symbol = before.Symbol, .From = before.Position, .To = DescribeShown(p.Dim2, map).Position})
                Next
                Return New ArrangeDimensionsResult With {.Model = d.FileName, .Moved = moved, .Left = New List(Of SkippedDimension), .Undo = UndoMoves(d, moved),
                    .Collisions = CollisionsOf(s, d, solid, map, moved.Select(Function(m) m.Symbol).ToList())}
            End Function, ct, New With {model, moves})
    End Function

    Public Function ArrangeDrawingDimensionsAsync(model As String, view As String, ct As CancellationToken) As Task(Of ArrangeDimensionsResult) Implements Core.ICreoBackend.ArrangeDrawingDimensionsAsync
        Return RunAsync("arrange_drawing_dimensions",
            Function()
                Dim s = Session()
                Dim d = ResolveDrawing(s, model)
                ShowAndActivate(s, d)
                Return ArrangeShown(s, d, view)
            End Function, ct, New With {model, view})
    End Function

    ''' <summary>The layout of arrange_drawing_dimensions, also the first step of cleanup_drawing_dimensions. The drawing is in front.</summary>
    Private Function ArrangeShown(s As IpfcBaseSession, d As IpfcModel, view As String) As ArrangeDimensionsResult
        Dim solid = DrawnModel(d)
        Dim sheets = CType(CObj(d), IpfcSheetOwner)
        Dim sheet = SheetOf(sheets)
        Dim map = SheetMapOf(sheets)

        ' Views as boxes on the sheet (all of them are obstacles; only the chosen one is arranged).
        Dim views As New List(Of ArrangeView)
        Dim all = CType(CObj(d), IpfcModel2D).List2DViews()
        If all IsNot Nothing Then
            For i = 0 To all.Count - 1
                Dim info = ViewInfo(all.Item(i), "", map)
                If info.Center IsNot Nothing Then views.Add(New ArrangeView(info.Name, Box.Around(New Point2(info.Center(0), info.Center(1)), info.Size)))
            Next
        End If
        Dim viewName As String = Nothing
        If Not String.IsNullOrWhiteSpace(view) Then
            viewName = NameMatch.Find(views.Select(Function(v) v.Name).ToList(), view)
            If viewName Is Nothing Then
                Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{view}'.",
                    $"Use one of: {String.Join(", ", views.Select(Function(v) v.Name))}; or omit view to arrange all views.")
            End If
        End If

        Dim shown = ShownList(d, solid)
        Dim dims As New List(Of (Dim2 As IpfcDimension2D, Info As DrawingDimensionInfo))
        If shown IsNot Nothing Then
            For i = 0 To shown.Count - 1
                Try
                    Dim info = DescribeShown(shown.Item(i), map)
                    If info.Position IsNot Nothing AndAlso info.View IsNot Nothing Then dims.Add((shown.Item(i), info))
                Catch ex As Exception
                    _log.LogDebug(ex, "Shown dimension not readable")
                End Try
            Next
        End If
        If dims.Count = 0 Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no model dimensions.", "Show them first with show_model_dimensions.")
        End If

        ' Creo tells no direction for shown dimensions; its DXF has each one's angle and extension points.
        Dim dxf = DxfDimensions.Parse(ExportDxfText(s, d))
        Dim match = DxfDimensions.Match(dims.Select(Function(x) (x.Info.Symbol, x.Info.Value, New Point2(x.Info.Position(0), x.Info.Position(1)))), dxf)
        Dim left As New List(Of SkippedDimension)
        Dim input As New List(Of ArrangeDimension)
        For Each x In dims
            If viewName IsNot Nothing AndAlso Not String.Equals(x.Info.View, viewName, StringComparison.OrdinalIgnoreCase) Then Continue For
            Dim found As DxfDimension = Nothing
            If match.TryGetValue(x.Info.Symbol, found) Then
                input.Add(New ArrangeDimension(x.Info.Symbol, x.Info.View, New Point2(x.Info.Position(0), x.Info.Position(1)), found))
            Else
                left.Add(New SkippedDimension With {.Symbol = x.Info.Symbol, .Value = x.Info.Value, .Reason = "not found in Creo's DXF output"})
            End If
        Next
        Dim usable As New Box(DrawingLayout.LeftMargin, sheet.Height * DrawingLayout.TitleBlockFraction,
                              sheet.Width - DrawingLayout.OtherMargin, sheet.Height - DrawingLayout.OtherMargin)
        Dim plan = DimensionArranger.Arrange(views, input, usable)

        Dim moved As New List(Of ArrangedDimension)
        For Each mv In plan.Moves
            Dim x = dims.First(Function(y) y.Info.Symbol = mv.Symbol)
            Dim tx = Math.Min(Math.Max(mv.To.X, 0), sheet.Width)
            Dim ty = Math.Min(Math.Max(mv.To.Y, 0), sheet.Height)
            SetLocation(x.Dim2, map, tx, ty)
            moved.Add(New ArrangedDimension With {.Symbol = mv.Symbol, .From = x.Info.Position, .To = DescribeShown(x.Dim2, map).Position, .Placement = mv.Placement})
        Next
        For Each l In plan.Left
            left.Add(New SkippedDimension With {.Symbol = l.Symbol, .Value = dims.First(Function(y) y.Info.Symbol = l.Symbol).Info.Value, .Reason = l.Reason})
        Next

        ' Second pass on what Creo actually drew: texts on texts, on other dimensions' lines or on views.
        Dim mine As New HashSet(Of String)(input.Select(Function(x) x.Symbol), StringComparer.OrdinalIgnoreCase)
        Dim scene = SceneOf(s, d, solid, map)
        Dim fixes = DimensionArranger.Resolve(scene.Shapes, scene.Dxf, scene.Views, usable, mine)
        For Each fx In fixes
            Dim x = dims.First(Function(y) String.Equals(y.Info.Symbol, fx.Symbol, StringComparison.OrdinalIgnoreCase))
            SetLocation(x.Dim2, map, Math.Min(Math.Max(fx.To.X, 0), sheet.Width), Math.Min(Math.Max(fx.To.Y, 0), sheet.Height))
            Dim now = DescribeShown(x.Dim2, map).Position
            Dim earlier = moved.FirstOrDefault(Function(m) String.Equals(m.Symbol, fx.Symbol, StringComparison.OrdinalIgnoreCase))
            If earlier IsNot Nothing Then
                moved(moved.IndexOf(earlier)) = New ArrangedDimension With {.Symbol = earlier.Symbol, .From = earlier.From, .To = now, .Placement = earlier.Placement & ", then " & fx.Placement}
            Else
                moved.Add(New ArrangedDimension With {.Symbol = x.Info.Symbol, .From = x.Info.Position, .To = now, .Placement = fx.Placement})
            End If
        Next
        Dim collisions = If(fixes.Count = 0, FilterCollisions(DimensionGeometry.Find(scene.Shapes, scene.Views), mine), CollisionsOf(s, d, solid, map, mine))

        Dim warnings As New List(Of String)
        If collisions IsNot Nothing AndAlso collisions.Count > 0 Then
            warnings.Add($"{collisions.Count} collision(s) remain (see collisions): move those dimensions with move_drawing_dimension, or hide duplicates with hide_drawing_dimensions.")
        End If
        Dim repeats = DimensionArranger.Duplicates(dims.Select(Function(x) (x.Info.Symbol, x.Info.Value, x.Info.Type)))
        If repeats.Count > 0 Then
            warnings.Add("Same value shown more than once: " &
                String.Join("; ", repeats.Select(Function(g) $"{dims.First(Function(x) x.Info.Symbol = g(0)).Info.Value} ({String.Join(", ", g)})")) &
                ". If they are the same feature repeated (holes of one size, one depth in every hole), keep one, hide the rest with hide_drawing_dimensions, and say the count in a note (e.g. 4×).")
        End If
        warnings.Add("This is a first layout from rules. Check each view with export_image (view = the view name) and fix single dimensions with move_drawing_dimension.")
        Return New ArrangeDimensionsResult With {.Model = d.FileName, .Moved = moved, .Left = left, .Undo = UndoMoves(d, moved), .Warnings = warnings, .Collisions = collisions}
    End Function

    ''' <summary>
    ''' Moves the dimension text to (x, y) on the sheet. Creo may put it elsewhere (diameter texts follow their leader),
    ''' so the position is read back and corrected up to twice.
    ''' </summary>
    Private Shared Sub SetLocation(target As IpfcDimension2D, map As SheetMap, x As Double, y As Double)
        Dim aimX = x, aimY = y
        For attempt = 0 To 2
            Dim screen = map.ToScreen(aimX, aimY)
            Dim p As New CpfcPoint3D()
            p.Set(0, screen.X)
            p.Set(1, screen.Y)
            p.Set(2, 0.0)
            target.Location = p
            Dim got = target.Location
            Dim now = map.ToSheet(got.Item(0), got.Item(1))
            Dim errX = x - now.X, errY = y - now.Y
            If Math.Abs(errX) < 0.5 AndAlso Math.Abs(errY) < 0.5 Then Return
            aimX += errX
            aimY += errY
        Next
    End Sub

    Private Shared Function UndoMoves(d As IpfcModel, moved As List(Of ArrangedDimension)) As UndoCall
        Dim back = moved.Where(Function(m) m.From IsNot Nothing).
            Select(Function(m) CObj(New Dictionary(Of String, Object) From {{"dimension", m.Symbol}, {"position", m.From}})).ToList()
        If back.Count = 0 Then Return Nothing
        Return New UndoCall("move_drawing_dimensions", New Dictionary(Of String, Object) From {{"model", d.FileName}, {"moves", back}})
    End Function

    ''' <summary>
    ''' The drawn dimensions as Creo draws them: text boxes and lines from the drawing's DXF, with the
    ''' views as boxes. One DXF export (about 1 s).
    ''' </summary>
    Private Function SceneOf(s As IpfcBaseSession, d As IpfcModel, solid As IpfcModel, map As SheetMap) As (Views As List(Of ArrangeView), Shapes As List(Of DimensionShape), Dxf As Dictionary(Of String, DxfDimension))
        Dim views As New List(Of ArrangeView)
        Dim all = CType(CObj(d), IpfcModel2D).List2DViews()
        If all IsNot Nothing Then
            For i = 0 To all.Count - 1
                Dim info = ViewInfo(all.Item(i), "", map)
                If info.Center IsNot Nothing Then views.Add(New ArrangeView(info.Name, Box.Around(New Point2(info.Center(0), info.Center(1)), info.Size)))
            Next
        End If
        Dim shown = If(solid Is Nothing, New List(Of DrawingDimensionInfo), ShownDimensions(d, solid, map)).Where(Function(x) x.Position IsNot Nothing).ToList()
        Dim shapes As New List(Of DimensionShape)
        Dim dxfBy As New Dictionary(Of String, DxfDimension)(StringComparer.OrdinalIgnoreCase)
        If shown.Count = 0 Then Return (views, shapes, dxfBy)
        Dim text = ExportDxfText(s, d)
        Dim match = DxfDimensions.Match(shown.Select(Function(x) (x.Symbol, x.Value, New Point2(x.Position(0), x.Position(1)))), DxfDimensions.Parse(text))
        Dim blocks = DimensionGeometry.ParseBlocks(text)
        For Each x In shown
            Dim found As DxfDimension = Nothing
            If Not match.TryGetValue(x.Symbol, found) Then Continue For
            dxfBy(x.Symbol) = found
            Dim block As BlockShape = Nothing
            If found.Block Is Nothing OrElse Not blocks.TryGetValue(found.Block, block) OrElse Not block.Text.HasValue Then Continue For
            shapes.Add(New DimensionShape(x.Symbol, x.View, block.Text.Value, block.Lines, New Point2(x.Position(0), x.Position(1)), block.TextWidth, block.TextHeight))
        Next
        Return (views, shapes, dxfBy)
    End Function

    ''' <summary>Collisions of the drawn dimensions; with <paramref name="only"/>, those that involve these symbols.</summary>
    Private Function CollisionsOf(s As IpfcBaseSession, d As IpfcModel, solid As IpfcModel, map As SheetMap, Optional only As ICollection(Of String) = Nothing) As List(Of DimensionCollision)
        Try
            Dim scene = SceneOf(s, d, solid, map)
            Return FilterCollisions(DimensionGeometry.Find(scene.Shapes, scene.Views), only)
        Catch ex As Exception When TypeOf ex IsNot CreoException OrElse CType(ex, CreoException).Error.Code = ErrorCode.CreoError
            ' The positions are set; a missing check should not fail the move.
            _log.LogInformation(ex, "No collision check")
            Return Nothing
        End Try
    End Function

    Private Shared Function FilterCollisions(all As IReadOnlyList(Of DimensionCollision), only As ICollection(Of String)) As List(Of DimensionCollision)
        Dim set1 = If(only Is Nothing, Nothing, New HashSet(Of String)(only, StringComparer.OrdinalIgnoreCase))
        Return all.Where(Function(c) set1 Is Nothing OrElse set1.Contains(c.Symbol) OrElse set1.Contains(c.With)).Take(40).ToList()
    End Function

    ''' <summary>The drawing as DXF text (current sheet), written into a temp folder and read back.</summary>
    Private Function ExportDxfText(s As IpfcBaseSession, d As IpfcModel) As String
        Dim tmp = NewTempFolder()
        Try
            s.ChangeDirectory(tmp)
            Try
                d.Export("arrange.dxf", CType(CObj((New CCpfcDXFExportInstructions()).Create()), IpfcExportInstructions))
            Finally
                s.ChangeDirectory(_workFolder.Root)
            End Try
            Dim file = IO.Directory.GetFiles(tmp, "*.dxf").FirstOrDefault()
            If file Is Nothing Then
                Throw New CreoException(ErrorCode.CreoError, $"Creo wrote no DXF for {d.FileName}, so the server cannot see what the sheet shows.",
                    "Ask the user to look for an open dialog in Creo, then try again. Single dimensions can still be placed with move_drawing_dimension.")
            End If
            Return IO.File.ReadAllText(file, Text.Encoding.Latin1)
        Finally
            DeleteQuietly(tmp)
        End Try
    End Function

    ' ---------------------------------------------------------------- helpers (worker thread only)

    Private Function ResolveDrawing(s As IpfcBaseSession, model As String) As IpfcModel
        Dim m = ResolveModel(s, model)
        If KindOf(CType(m.Type, EpfcModelType)) <> ModelKind.Drawing Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} is not a drawing.",
                "Pass model with the drawing's file name, e.g. bracket.drw (see list_open_models), or make one with new_drawing_from_template.")
        End If
        Return m
    End Function

    Private Function OwnNotes(d As IpfcModel) As Dictionary(Of Integer, DrawingNoteInfo)
        Dim result As Dictionary(Of Integer, DrawingNoteInfo) = Nothing
        If Not _notes.TryGetValue(d.FileName, result) Then
            result = New Dictionary(Of Integer, DrawingNoteInfo)
            _notes(d.FileName) = result
        End If
        Return result
    End Function

    ''' <summary>The font most of the drawing's other notes use (the format's), or Nothing.</summary>
    Private Function FormatFont(d As IpfcModel) As String
        Dim counts As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
        Dim own = OwnNotes(d)
        Dim items = CType(CObj(d), IpfcDetailItemOwner).ListDetailItems(EpfcDetailType.EpfcDETAIL_NOTE, 1)
        If items Is Nothing Then Return Nothing
        For i = 0 To items.Count - 1
            Dim note = TryCast(items.Item(i), IpfcDetailNoteItem)
            If note Is Nothing OrElse own.ContainsKey(CType(CObj(note), IpfcModelItem).Id) Then Continue For
            Try
                Dim f = NullIfBlank(note.GetNoteTextStyle().GetFont())
                If f IsNot Nothing Then counts(f) = If(counts.ContainsKey(f), counts(f), 0) + 1
            Catch ex As Exception
            End Try
        Next
        If counts.Count = 0 Then Return Nothing
        Return counts.OrderByDescending(Function(kv) kv.Value).First().Key
    End Function

    ''' <summary>The part or assembly the drawing shows (its current solid, else the first model).</summary>
    Private Function DrawnModel(d As IpfcModel) As IpfcModel
        Dim model2d = CType(CObj(d), IpfcModel2D)
        Try
            Dim current = model2d.GetCurrentSolid()
            If current IsNot Nothing Then Return current
        Catch ex As Exception
            _log.LogDebug(ex, "No current solid")
        End Try
        Dim models = model2d.ListModels()
        If models Is Nothing OrElse models.Count = 0 Then Return Nothing
        Return models.Item(0)
    End Function

    Private Shared Function NoteText(instructions As IpfcDetailNoteInstructions) As String
        Dim lines = instructions.TextLines
        Dim sb As New Text.StringBuilder()
        If lines Is Nothing Then Return ""
        For i = 0 To lines.Count - 1
            If i > 0 Then sb.Append(vbLf)
            Dim texts = lines.Item(i).Texts
            If texts Is Nothing Then Continue For
            For j = 0 To texts.Count - 1
                sb.Append(texts.Item(j).Text)
            Next
        Next
        Return sb.ToString()
    End Function

    ''' <summary>A parameter of the model as text, or Nothing when it has none of that name.</summary>
    Private Function ParamText(m As IpfcModel, name As String) As String
        Dim p As IpfcParameter
        Try
            p = CType(CObj(m), IpfcParameterOwner).GetParam(name)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return Nothing
        End Try
        If p Is Nothing Then Return Nothing
        Dim info = DescribeParameter(p)
        If info.Value Is Nothing Then Return ""
        Return Convert.ToString(info.Value, Globalization.CultureInfo.InvariantCulture)
    End Function

    Private Function ShownList(d As IpfcModel, solid As IpfcModel) As CpfcDimension2Ds
        If solid Is Nothing Then Return Nothing
        Try
            Return CType(CObj(d), IpfcModel2D).ListShownDimensions(solid, EpfcModelItemType.EpfcITEM_DIMENSION)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return Nothing
        End Try
    End Function

    Private Function ShownDimensions(d As IpfcModel, solid As IpfcModel, map As SheetMap) As List(Of DrawingDimensionInfo)
        Dim result As New List(Of DrawingDimensionInfo)
        Dim shown = ShownList(d, solid)
        If shown Is Nothing Then Return result
        For i = 0 To shown.Count - 1
            Try
                result.Add(DescribeShown(shown.Item(i), map))
            Catch ex As Exception
                _log.LogDebug(ex, "Shown dimension not readable")
            End Try
        Next
        Return result
    End Function

    ''' <summary>
    ''' ShownDimensions for a tool that only reads. Creo gives Dimension2D.Location in the coordinates of the current
    ''' window: with a part in front the positions are wrong without any error (seen live). So the
    ''' drawing's window comes to the front for the read, and the user's window comes back after it.
    ''' </summary>
    Private Function DimensionsInOwnWindow(s As IpfcBaseSession, d As IpfcModel, solid As IpfcModel, map As SheetMap) As List(Of DrawingDimensionInfo)
        Dim before = s.CurrentWindow
        If String.Equals(before?.Model?.FileName, d.FileName, StringComparison.OrdinalIgnoreCase) Then Return ShownDimensions(d, solid, map)
        ShowAndActivate(s, d)
        Try
            Return ShownDimensions(d, solid, map)
        Finally
            Try
                If before IsNot Nothing Then
                    before.Activate()
                    s.CurrentWindow = before
                End If
            Catch ex As Exception
                _log.LogDebug(ex, "The previous window could not be activated again")
            End Try
        End Try
    End Function

    Private Function FindShown(d As IpfcModel, solid As IpfcModel, symbol As String) As IpfcDimension2D
        Dim shown = ShownList(d, solid)
        If shown Is Nothing OrElse String.IsNullOrWhiteSpace(symbol) Then Return Nothing
        For i = 0 To shown.Count - 1
            Dim x = shown.Item(i)
            If String.Equals(CType(CObj(x), IpfcBaseDimension).Symbol, symbol.Trim(), StringComparison.OrdinalIgnoreCase) Then Return x
        Next
        Return Nothing
    End Function

    Private Shared Function DescribeShown(x As IpfcDimension2D, map As SheetMap) As DrawingDimensionInfo
        Dim b = CType(CObj(x), IpfcBaseDimension)
        Dim position As Double() = Nothing
        Try
            Dim l = x.Location
            Dim q = map.ToSheet(l.Item(0), l.Item(1))
            position = {Math.Round(q.X, 2), Math.Round(q.Y, 2)}
        Catch ex As Exception
        End Try
        Dim viewName As String = Nothing
        Try
            viewName = x.GetView().Name
        Catch ex As Exception
        End Try
        Return New DrawingDimensionInfo With {
            .Symbol = b.Symbol, .Value = Math.Round(b.DimValue, 6), .Type = DimTypeName(CType(b.DimType, EpfcDimensionType)),
            .View = viewName, .Position = position}
    End Function

End Class
