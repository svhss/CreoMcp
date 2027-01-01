Imports System.IO
Imports System.Threading
Imports CreoMcp.Core.Drawing
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Names
Imports CreoMcp.Core.Paths
Imports Microsoft.Extensions.Logging
Imports pfcls

' new_drawing_from_template. API facts, seen live on Creo 12.4:
' - CreateDrawingFromTemplate finds the template by name in the working directory or the template directory, so the
'   template file is copied into an empty temp folder and Creo's working directory points there for that one call.
' - XToolkitDrawingCreateErrors: the drawing is created anyway, some template contents failed (the message lists them).
' - CreateView needs the drawing displayed in the current window (XToolkitBadInputs otherwise).
' - View locations and outlines are in screen units: sheet units / SheetTransform(0,0) (points for a mm sheet).
' - Nothing is saved: the new drawing has no file until save_model.
Partial Public NotInheritable Class VbApiBackend

    ' Drawings this server created that may not be saved yet: close_model may discard them (the undo call).
    ' Only the worker thread touches it.
    Private ReadOnly _createdUnsaved As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)

    Public Function NewDrawingFromTemplateAsync(model As String, name As String, template As String, views As String, scale As Double?, frontView As String, ct As CancellationToken) As Task(Of NewDrawingResult) Implements Core.ICreoBackend.NewDrawingFromTemplateAsync
        Dim viewMode = DrawingLayout.ParseViews(views)
        If scale.HasValue AndAlso (Not (scale.Value > 0) OrElse Double.IsInfinity(scale.Value)) Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"scale {scale.Value} is not valid.",
                "Give a positive factor, e.g. 0.5 for 1:2 or 2 for 2:1, or omit it for an automatic scale.")
        End If
        Dim templateName = CreoFiles.ValidateNewName(If(String.IsNullOrWhiteSpace(template), _options.DefaultDrawingTemplate, template), ModelKind.Drawing, "template")
        Dim templateFile = templateName & ".drw"
        Dim templatePath = CreoFiles.FindLatest(FindTemplateDirectory(templateFile), templateFile)

        Return RunAsync("new_drawing_from_template",
            Function()
                Dim s = Session()
                EnsureWorkDirectory(s)
                Dim m = ResolveModel(s, model)
                Dim kind = KindOf(CType(m.Type, EpfcModelType))
                If kind <> ModelKind.Part AndAlso kind <> ModelKind.Assembly Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"A drawing shows a part or an assembly; {m.FileName} is neither.",
                        "Pass model with the file name of an open .prt or .asm (see list_open_models).")
                End If
                Dim solid = CType(m, IpfcSolid)
                Dim drawingName = CreoFiles.ValidateNewName(If(String.IsNullOrWhiteSpace(name), Path.GetFileNameWithoutExtension(m.FileName), name), ModelKind.Drawing)
                Dim drawingFile = drawingName & ".drw"
                If CreoFiles.Exists(_workFolder.Root, drawingFile) Then
                    Throw New CreoException(ErrorCode.FileExists, $"{drawingFile} already exists in the work folder.",
                        "Choose another name, or open the existing drawing with open_model.")
                End If
                If ModelInSession(s, drawingFile) Then
                    Throw New CreoException(ErrorCode.FileExists, $"A drawing {drawingFile} is already open in Creo.",
                        "Choose another name, or close that drawing first (close_model).")
                End If

                Dim warnings As New List(Of String)
                Dim orientation = FrontOrientation(m, frontView)
                Dim box As BoundingBox = Nothing
                If viewMode <> DrawingViews.None Then
                    box = Outline(solid)
                    If box Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} has no solid geometry to show in views.",
                            "Pass views: none to get only the template, or add geometry first.")
                    End If
                End If

                Dim drw = CreateFromTemplate(s, m, drawingName, drawingFile, templateName, templateFile, templatePath, warnings)
                _createdUnsaved.Add(drawingFile)
                ' CreateView needs the drawing displayed in the current window (seen live).
                ShowAndActivate(s, CType(CObj(drw), IpfcModel))
                Dim sheets = CType(CObj(drw), IpfcSheetOwner)
                Dim model2d = CType(CObj(drw), IpfcModel2D)
                Dim sheet = SheetOf(sheets)
                Dim map = SheetMapOf(sheets)

                Dim result As New List(Of DrawingViewInfo)
                Dim chosen As Double? = Nothing
                Dim existing = model2d.List2DViews()
                If existing IsNot Nothing AndAlso existing.Count > 0 Then
                    For i = 0 To existing.Count - 1
                        result.Add(ViewInfo(existing.Item(i), "template", map))
                    Next
                    If viewMode <> DrawingViews.None Then warnings.Add($"The template placed {existing.Count} view(s) itself; no views were added.")
                ElseIf viewMode <> DrawingViews.None Then
                    Dim ext = RotatedExtents(box, orientation)
                    Dim plan = DrawingLayout.Plan(sheet.Width, sheet.Height, ext(0), ext(1), ext(2), viewMode, scale)
                    chosen = plan.Scale
                    sheets.SetSheetScale(1, plan.Scale, m)
                    ' The instruction interfaces do not inherit IpfcView2DCreateInstructions in the interop: cast through Object.
                    Dim general = (New CCpfcGeneralViewCreateInstructions()).Create(m, 1, ScreenPoint(plan.Front, map), orientation)
                    Dim front = model2d.CreateView(CType(CObj(general), IpfcView2DCreateInstructions))
                    result.Add(ViewInfo(front, "front", map))
                    For Each pair In {(plan.Side, "side"), (plan.Below, "below")}
                        If pair.Item1 Is Nothing Then Continue For
                        Dim projection = (New CCpfcProjectionViewCreateInstructions()).Create(front, ScreenPoint(pair.Item1, map))
                        result.Add(ViewInfo(model2d.CreateView(CType(CObj(projection), IpfcView2DCreateInstructions)), pair.Item2, map))
                    Next
                    Try
                        model2d.Regenerate()
                    Catch ex As Exception
                        _log.LogInformation(ex, "Drawing regenerate after placing views failed")
                        warnings.Add("Creo reported a problem when regenerating the drawing after placing the views.")
                    End Try
                    If Not plan.Fits Then
                        warnings.Add($"At scale {DrawingLayout.ScaleText(plan.Scale)} the views do not fit the free part of the sheet. Use a larger template or a smaller scale.")
                    End If
                    For Each v In result
                        If v.Center IsNot Nothing AndAlso v.Size IsNot Nothing AndAlso
                           (v.Center(0) - v.Size(0) / 2 < 0 OrElse v.Center(1) - v.Size(1) / 2 < 0 OrElse
                            v.Center(0) + v.Size(0) / 2 > sheet.Width OrElse v.Center(1) + v.Size(1) / 2 > sheet.Height) Then
                            warnings.Add($"View {v.Name} reaches past the sheet edge. Use a smaller scale.")
                        End If
                    Next
                End If

                If ModelDirectory(m) Is Nothing OrElse Not _workFolder.Contains(ModelDirectory(m)) Then
                    warnings.Add($"{m.FileName} is outside the work folder ({If(ModelDirectory(m), "not saved")}). The drawing can be saved into the work folder, but when it is opened later Creo must find {m.FileName} there or in its search path: copy the model into the work folder if the drawing must open on its own.")
                End If
                warnings.Add($"The drawing is not saved yet. Check it with export_image, then save it with save_model (model: {drawingFile}).")
                Return New NewDrawingResult With {
                    .Model = Summarize(s, CType(CObj(drw), IpfcModel), ActiveModel(s)),
                    .DrawingModel = m.FileName,
                    .Template = templateFile,
                    .Format = FormatName(sheets),
                    .Sheet = sheet,
                    .Scale = chosen,
                    .ScaleText = If(chosen.HasValue, DrawingLayout.ScaleText(chosen.Value), Nothing),
                    .Views = result,
                    .Undo = New UndoCall("close_model", New Dictionary(Of String, Object) From {{"name", drawingFile}, {"discard_changes", True}}),
                    .Warnings = warnings}
            End Function, ct, New With {model, name, template, views, scale, frontView})
    End Function

    ''' <summary>
    ''' Creates the drawing from a copy of the template in an empty temp folder (Creo looks for the template by name in its
    ''' working directory), so nothing is ever written into the template's own folder.
    ''' </summary>
    Private Function CreateFromTemplate(s As IpfcBaseSession, m As IpfcModel, drawingName As String, drawingFile As String,
                                        templateName As String, templateFile As String, templatePath As String,
                                        warnings As List(Of String)) As IpfcDrawing
        Dim temp = NewTempFolder()
        Try
            File.Copy(templatePath, Path.Combine(temp, templateFile))
            Dim opts As New CpfcDrawingCreateOptions()
            opts.Append(EpfcDrawingCreateOption.EpfcDRAWINGCREATE_DISPLAY_DRAWING)
            s.ChangeDirectory(temp)
            Try
                Return s.CreateDrawingFromTemplate(drawingName, templateName, m.Descr, opts)
            Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitDrawingCreateErrors")
                ' The drawing exists; some template contents failed (docs: Drawing Creation Errors).
                warnings.AddRange(Core.Drawing.DrawingTemplateErrors.Parse(ex.Message))
                Dim drw = TryCast(FindDrawing(s, drawingFile), IpfcDrawing)
                If drw Is Nothing Then Throw
                Return drw
            End Try
        Finally
            s.ChangeDirectory(_workFolder.Root)
            DeleteQuietly(temp)
        End Try
    End Function

    Private Shared Function FindDrawing(s As IpfcBaseSession, fileName As String) As IpfcModel
        Try
            Return s.GetModelFromFileName(fileName)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound") OrElse CreoErrors.IsPfcError(ex, "XModelNotInSession")
            Return Nothing
        End Try
    End Function

    ''' <summary>
    ''' Orientation of the front view: rotation only (the docs forbid displacement and scale). Without a saved view it is
    ''' the identity: model X to the right, Y up, looking along -Z (the FRONT / ELOL plane).
    ''' </summary>
    Private Function FrontOrientation(m As IpfcModel, frontView As String) As IpfcTransform3D
        Dim mat As New CpfcMatrix3D()
        For i = 0 To 3
            For j = 0 To 3
                mat.Set(i, j, If(i = j, 1.0, 0.0))
            Next
        Next
        If Not String.IsNullOrWhiteSpace(frontView) Then
            Dim names = SavedViews(m)
            Dim match = NameMatch.Find(names, frontView)
            If match Is Nothing Then
                Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} has no saved view '{frontView}'.",
                    If(names.Count = 0, "The model has no saved views: omit front_view for the default front (X right, Y up).",
                       "Use one of: " & String.Join(", ", names) & "; or omit front_view for the default front (X right, Y up)."))
            End If
            Dim t = CType(m, IpfcViewOwner).GetView(match).Transform.Matrix
            For i = 0 To 2
                Dim len = Math.Sqrt(t.Item(i, 0) ^ 2 + t.Item(i, 1) ^ 2 + t.Item(i, 2) ^ 2)
                If len < 0.000000001 Then Continue For
                For j = 0 To 2
                    mat.Set(i, j, t.Item(i, j) / len)
                Next
            Next
        End If
        Return (New CCpfcTransform3D()).Create(mat)
    End Function

    ''' <summary>Extents of the model box in the front view: width (screen x), height (screen y), depth (screen z).</summary>
    Private Shared Function RotatedExtents(box As BoundingBox, orientation As IpfcTransform3D) As Double()
        Dim lo = {Double.MaxValue, Double.MaxValue, Double.MaxValue}
        Dim hi = {Double.MinValue, Double.MinValue, Double.MinValue}
        For corner = 0 To 7
            Dim p As New CpfcPoint3D()
            p.Set(0, If((corner And 1) = 0, box.Min(0), box.Max(0)))
            p.Set(1, If((corner And 2) = 0, box.Min(1), box.Max(1)))
            p.Set(2, If((corner And 4) = 0, box.Min(2), box.Max(2)))
            Dim q = orientation.TransformPoint(p)
            For k = 0 To 2
                lo(k) = Math.Min(lo(k), q.Item(k))
                hi(k) = Math.Max(hi(k), q.Item(k))
            Next
        Next
        Return {hi(0) - lo(0), hi(1) - lo(1), hi(2) - lo(2)}
    End Function

    ''' <summary>
    ''' Screen coordinates (view locations and outlines) to sheet coordinates: sheet = screen × scale + offset. Read from
    ''' the sheet transform. Seen live on an A4 sheet: scale 0.352 (= 25.4/72, screen units are points) and offset
    ''' (-71, 0) mm, so screen (0, 0) is not the sheet's lower-left corner.
    ''' </summary>
    Private Structure SheetMap
        Public Scale As Double, OffsetX As Double, OffsetY As Double
        Public Function ToScreen(x As Double, y As Double) As (X As Double, Y As Double)
            Return ((x - OffsetX) / Scale, (y - OffsetY) / Scale)
        End Function
        Public Function ToSheet(x As Double, y As Double) As (X As Double, Y As Double)
            Return (x * Scale + OffsetX, y * Scale + OffsetY)
        End Function
    End Structure

    Private Function SheetMapOf(sheets As IpfcSheetOwner, Optional sheet As Integer = 1) As SheetMap
        Try
            Dim m = sheets.GetSheetTransform(sheet).Matrix
            Dim f = m.Item(0, 0)
            If f > 0 Then Return New SheetMap With {.Scale = f, .OffsetX = m.Item(3, 0), .OffsetY = m.Item(3, 1)}
        Catch ex As Exception
            _log.LogInformation(ex, "No sheet transform; assuming points and no offset")
        End Try
        Return New SheetMap With {.Scale = 25.4 / 72}
    End Function

    Private Shared Function ScreenPoint(sheetPoint As Double(), map As SheetMap) As CpfcPoint3D
        Dim q = map.ToScreen(sheetPoint(0), sheetPoint(1))
        Dim p As New CpfcPoint3D()
        p.Set(0, q.X)
        p.Set(1, q.Y)
        p.Set(2, 0.0)
        Return p
    End Function

    Private Shared Function ViewInfo(v As IpfcView2D, role As String, map As SheetMap) As DrawingViewInfo
        Dim center As Double() = Nothing, size As Double() = Nothing
        Try
            Dim o = v.Outline
            Dim a = map.ToSheet(o.Item(0).Item(0), o.Item(0).Item(1))
            Dim b = map.ToSheet(o.Item(1).Item(0), o.Item(1).Item(1))
            center = {Math.Round((a.X + b.X) / 2, 2), Math.Round((a.Y + b.Y) / 2, 2)}
            size = {Math.Round(Math.Abs(b.X - a.X), 2), Math.Round(Math.Abs(b.Y - a.Y), 2)}
        Catch ex As Exception
        End Try
        Dim viewScale As Double? = Nothing
        Try
            viewScale = Math.Round(v.Scale, 6)
        Catch ex As Exception
        End Try
        Return New DrawingViewInfo With {.Name = v.Name, .Role = role, .Center = center, .Size = size, .Scale = viewScale}
    End Function

    Private Shared Function SheetOf(sheets As IpfcSheetOwner, Optional sheet As Integer = 1) As DrawingSheet
        Dim info = sheets.GetSheetInfo(sheet)
        Dim unit As String = Nothing
        Try
            unit = sheets.GetSheetUnits(sheet)?.Name
        Catch ex As Exception
        End Try
        Dim orientation As String = Nothing
        Select Case CType(info.Orientation, EpfcSheetOrientation)
            Case EpfcSheetOrientation.EpfcORIENT_PORTRAIT : orientation = "portrait"
            Case EpfcSheetOrientation.EpfcORIENT_LANDSCAPE : orientation = "landscape"
        End Select
        Return New DrawingSheet With {.Width = info.Width, .Height = info.Height, .Unit = unit, .Orientation = orientation}
    End Function

    Private Shared Function FormatName(sheets As IpfcSheetOwner) As String
        Try
            Dim f = sheets.GetSheetFormat(1)
            If f Is Nothing Then Return Nothing
            Return CType(CObj(f), IpfcModel).FileName
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

End Class
