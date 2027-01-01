Option Strict On
Option Explicit On

Imports System.IO
Imports System.Threading
Imports CreoMcp.Core
Imports CreoMcp.Core.Drawing
Imports CreoMcp.Core.DrawingLibrary
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Geometry
Imports CreoMcp.Core.Paths
Imports Microsoft.Extensions.Logging
Imports pfcls

''' <summary>
''' IDrawingReader: reads a finished drawing and its part for the drawing library.
''' It changes the current sheet and window, and saves nothing.
''' </summary>
Partial Public Class VbApiBackend

    ''' <summary>File name of the drawing opened by OpenDrawingAsync. Only the worker thread touches it.</summary>
    Private _openedDrawing As String

    ''' <summary>Table cell addresses. Making one takes about 9 ms, as long as reading a cell, so they are used again.</summary>
    Private ReadOnly _cells As New Dictionary(Of (Row As Integer, Column As Integer), IpfcTableCell)
    Private _cellMaker As CCpfcTableCell

    Public Function OpenDrawingAsync(path As String, ct As CancellationToken) As Task Implements IDrawingReader.OpenDrawingAsync
        Dim full = _workFolder.Resolve(path)
        Dim staging = IO.Path.Combine(_workFolder.Root, IDrawingReader.StagingFolder) & IO.Path.DirectorySeparatorChar
        If Not full.StartsWith(staging, StringComparison.OrdinalIgnoreCase) Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"'{path}' is not in the staging folder {staging}.", "The drawing reader opens only copies in the staging folder.")
        End If
        Dim fileName = CreoFiles.StripVersion(IO.Path.GetFileName(full))
        Dim dir = IO.Path.GetDirectoryName(full)
        Dim kind = CreoFiles.KindOf(fileName)
        If Not kind.HasValue OrElse kind.Value <> ModelKind.Drawing Then Throw New CreoException(ErrorCode.InvalidArgument, $"'{path}' is not a drawing file.", "Give a .drw file.")
        If CreoFiles.FindLatest(dir, fileName) Is Nothing Then Throw New CreoException(ErrorCode.ModelNotFound, $"No file {fileName} in {dir}.", "Copy the drawing and its part to the staging folder first.")

        Return RunAsync("open_drawing_copy",
            Function()
                Dim s = Session()
                Dim open = SessionModels(s)
                If open.Count > 0 Then
                    ' The cleaning after the drawing would remove hidden models too, also the user's.
                    Throw New CreoException(ErrorCode.InvalidArgument,
                        $"The Creo session is not empty: {String.Join(", ", open.Take(10).Select(Function(x) x.FileName))}. Nothing was opened.",
                        "Save and close all models in Creo, then use File > Manage Session > Erase Not Displayed.")
                End If
                EnsureWorkDirectory(s)
                Dim descr = (New CCpfcModelDescriptor()).CreateFromFileName(fileName)
                descr.Path = dir & IO.Path.DirectorySeparatorChar
                Dim opts = (New CCpfcRetrieveModelOptions()).Create()
                opts.AskUserAboutReps = False
                ' Set before the call: whatever a failed retrieve leaves in the session is ours to remove.
                _openedDrawing = fileName
                Using window As New MissingModelWindow(CreoProcessId(), _log)
                    Try
                        Dim m = s.RetrieveModelWithOpts(descr, opts)
                        ShowAndActivate(s, m)
                    Catch ex As Exception When window.Closed > 0 AndAlso Not CreoErrors.IsDisconnected(ex)
                        Throw New CreoException(ErrorCode.ModelNotFound, $"Creo did not open {fileName}: a model it needs is missing.",
                            "Skip this drawing. Its file can name another model than the one beside it, for example after a rename.", Nothing, ex)
                    End Try
                    ' It opened, but incomplete: its facts would be wrong.
                    If window.Closed > 0 Then Throw New CreoException(ErrorCode.ModelNotFound, $"Creo opened {fileName} without a model it needs.", "Skip this drawing.")
                End Using
                Return True
            End Function, ct, New With {path})
    End Function

    ''' <summary>The one running Creo; Connect does not allow more.</summary>
    Private Shared Function CreoProcessId() As Integer
        Return Process.GetProcessesByName("xtop").Select(Function(p) p.Id).DefaultIfEmpty(-1).First()
    End Function

    Public Function CloseDrawingAsync(ct As CancellationToken) As Task Implements IDrawingReader.CloseDrawingAsync
        Return RunAsync("close_drawing_copy",
            Function()
                If _openedDrawing Is Nothing Then Return True
                Dim s = Session()
                Dim m = SessionModels(s).FirstOrDefault(Function(x) String.Equals(x.FileName, _openedDrawing, StringComparison.OrdinalIgnoreCase))
                ' Erase only, never Window.Close: closing drawing windows crashed Creo.
                If m IsNot Nothing Then m.Erase()
                If SessionModels(s).Count > 0 Then s.EraseUndisplayedModels()
                _notes.Remove(_openedDrawing)
                Dim left = SessionModels(s)
                If left.Count > 0 Then
                    Throw New CreoException(ErrorCode.CreoError, $"After closing {_openedDrawing} these models are still in the session: {String.Join(", ", left.Take(10).Select(Function(x) x.FileName))}.",
                        "Close them in Creo, then use File > Manage Session > Erase Not Displayed.")
                End If
                _openedDrawing = Nothing
                Return True
            End Function, ct)
    End Function

    Public Function ReadDrawingAsync(options As DrawingReadOptions, ct As CancellationToken) As Task(Of RawDrawing) Implements IDrawingReader.ReadDrawingAsync
        Return RunAsync("read_drawing",
            Function()
                If _openedDrawing Is Nothing Then Throw New CreoException(ErrorCode.NoActiveModel, "No drawing is open for reading.", "Call OpenDrawingAsync first.")
                Dim s = Session()
                Dim d = ResolveDrawing(s, _openedDrawing)
                Dim solid = DrawnModel(d)
                If solid Is Nothing Then Throw New CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no model.", "Skip this drawing.")
                If KindOf(CType(solid.Type, EpfcModelType)) <> ModelKind.Part Then
                    Throw New CreoException(ErrorCode.NotSupportedByBackend, $"{d.FileName} shows {solid.FileName}, which is not a part.", "The library has drawings of single parts only.")
                End If
                Dim part = CType(CObj(solid), IpfcSolid)
                Dim sheets = CType(CObj(d), IpfcSheetOwner)
                RequireMillimeters(LengthUnit(part), solid.FileName, "Skip this drawing.")

                Dim warnings As New List(Of String)
                Dim models = CType(CObj(d), IpfcModel2D).ListModels()
                Dim others As New List(Of IpfcModel)
                For i = 0 To If(models?.Count, 0) - 1
                    If KindOf(CType(models.Item(i).Type, EpfcModelType)) <> ModelKind.Part Then
                        Throw New CreoException(ErrorCode.NotSupportedByBackend, $"{d.FileName} also shows {models.Item(i).FileName}, which is not a part.", "The library has drawings of single parts only.")
                    End If
                    If Not String.Equals(models.Item(i).FileName, solid.FileName, StringComparison.OrdinalIgnoreCase) Then others.Add(models.Item(i))
                Next
                If others.Count > 0 Then warnings.Add($"The drawing shows {others.Count + 1} models; the facts about the part are those of {solid.FileName}.")

                ' Dimension positions follow the current window and sheet, and the DXF export has the current sheet only.
                ShowAndActivate(s, d)
                Dim watch = Stopwatch.StartNew()
                Dim all = Features(part, visibleOnly:=True).ToList()
                Dim shownModels As New List(Of ShownModel) From {New ShownModel(solid, Nothing, DimensionOwners(all))}
                For Each other In others
                    shownModels.Add(New ShownModel(other, other.FileName, DimensionOwners(Features(CType(CObj(other), IpfcSolid), visibleOnly:=True).ToList())))
                Next
                Lap("dimension owners", watch)
                Dim cells = CellNotes(d, warnings)
                Lap("table cells", watch)
                Dim symbolNames As New Dictionary(Of Integer, String)
                Dim fields As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
                Dim rawSheets As New List(Of RawSheet), rawViews As New List(Of RawView), rawDimensions As New List(Of RawDimension)
                Dim rawNotes As New List(Of RawNote), rawSymbols As New List(Of RawSymbol)
                For sheet = 1 To sheets.NumberOfSheets
                    sheets.CurrentSheetNumber = sheet
                    Dim map = SheetMapOf(sheets, sheet)
                    rawSheets.Add(ReadSheet(sheets, sheet, solid))
                    rawViews.AddRange(ReadViews(d, sheet, map, warnings))
                    Lap("views", watch)
                    rawDimensions.AddRange(ReadDimensions(s, d, shownModels, sheet, map, warnings))
                    Lap("dimensions", watch)
                    rawNotes.AddRange(ReadNotes(d, solid, sheet, map, cells, fields, warnings))
                    Lap("notes", watch)
                    rawSymbols.AddRange(ReadSymbols(d, sheet, map, symbolNames, warnings))
                    Lap("symbols", watch)
                Next
                If sheets.NumberOfSheets > 1 Then sheets.CurrentSheetNumber = 1

                Dim filled = fields.Where(Function(f) f.Value.Length > 0).OrderBy(Function(f) f.Key, StringComparer.OrdinalIgnoreCase).ToList()
                Dim rawPart = ReadPart(solid, part, all, warnings)
                Lap("part", watch)
                Return New RawDrawing With {
                    .FileName = d.FileName, .ModelFile = solid.FileName, .Sheets = rawSheets, .Views = rawViews, .Dimensions = rawDimensions,
                    .Notes = rawNotes, .Symbols = rawSymbols,
                    .TitleBlockFields = filled.Select(Function(f) f.Key).ToList(),
                    .TitleBlockValues = filled.Where(Function(f) options.TitleBlockValueFields.Contains(f.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(Function(f) f.Key, Function(f) f.Value),
                    .Part = rawPart, .Warnings = warnings}
            End Function, ct)
    End Function

    ''' <summary>Logs how long a part of the reading took.</summary>
    Private Sub Lap(what As String, watch As Stopwatch)
        _log.LogDebug("read_drawing: {What} {Ms} ms", what, watch.ElapsedMilliseconds)
        watch.Restart()
    End Sub

    Private Shared Sub RequireMillimeters(unit As String, what As String, hint As String)
        If String.Equals(unit, "mm", StringComparison.OrdinalIgnoreCase) Then Return
        Throw New CreoException(ErrorCode.NotSupportedByBackend, $"{what} has the length unit {If(unit, "unknown")}; the library compares sizes in mm only.", hint)
    End Sub

    Private Function ReadSheet(sheets As IpfcSheetOwner, sheet As Integer, solid As IpfcModel) As RawSheet
        Dim info = SheetOf(sheets, sheet)
        RequireMillimeters(info.Unit, $"Sheet {sheet}", "Skip this drawing.")
        Dim format As String = Nothing
        Try
            format = NullIfBlank(sheets.GetSheetFormatDescr(sheet)?.GetFileName())
        Catch ex As Exception
            _log.LogDebug(ex, "Sheet {Sheet} has no readable format", sheet)
        End Try
        Dim scale As Double? = Nothing
        Try
            scale = Math.Round(sheets.GetSheetScale(sheet, solid), 6)
        Catch ex As Exception
            _log.LogDebug(ex, "Scale of sheet {Sheet} not readable", sheet)
        End Try
        Return New RawSheet With {.Number = sheet, .Width = Math.Round(info.Width, 2), .Height = Math.Round(info.Height, 2), .Format = format, .Scale = scale}
    End Function

    Private Function ReadViews(d As IpfcModel, sheet As Integer, map As SheetMap, warnings As List(Of String)) As List(Of RawView)
        Dim result As New List(Of RawView)
        For Each v In AllViews(d)
            If v.GetSheetNumber() <> sheet Then Continue For
            Dim info = ViewInfo(v, "", map)
            If info.Center Is Nothing Then
                warnings.Add($"View {info.Name} on sheet {sheet} has no outline and was left out.")
                Continue For
            End If
            Dim p = Projection(v, info, map)
            Dim display = v.Display
            result.Add(New RawView With {
                .Name = info.Name, .Sheet = sheet, .Box = {R(p.Box.MinX), R(p.Box.MinY), R(p.Box.MaxX), R(p.Box.MaxY)},
                .RowX = p.RowX.Select(AddressOf Rnd6).ToArray(), .RowY = p.RowY.Select(AddressOf Rnd6).ToArray(),
                .Scale = info.Scale, .OwnScale = v.GetIsScaleUserdefined(), .Style = StyleName(display), .TangentEdges = TangentName(display)})
        Next
        Return result
    End Function

    ' ---------------------------------------------------------------- dimensions

    ''' <summary>A part on the drawing. Name is Nothing for the one whose facts are read.</summary>
    Private NotInheritable Class ShownModel
        Public ReadOnly Model As IpfcModel
        Public ReadOnly Name As String
        Public ReadOnly Owners As Dictionary(Of String, (Id As Integer, Type As String))

        Public Sub New(model As IpfcModel, name As String, owners As Dictionary(Of String, (Id As Integer, Type As String)))
            Me.Model = model
            Me.Name = name
            Me.Owners = owners
        End Sub
    End Class

    ''' <summary>The feature that owns each dimension of the part, by symbol.</summary>
    Private Function DimensionOwners(features As List(Of IpfcFeature)) As Dictionary(Of String, (Id As Integer, Type As String))
        Dim result As New Dictionary(Of String, (Id As Integer, Type As String))(StringComparer.OrdinalIgnoreCase)
        For Each f In features
            Dim id = CType(f, IpfcModelItem).Id
            Dim type As String = Nothing
            For Each item In SubItems(f, EpfcModelItemType.EpfcITEM_DIMENSION)
                Try
                    If type Is Nothing Then type = FeatureTypeName(f, FeatTypeOf(f))
                    result.TryAdd(CType(CObj(item), IpfcBaseDimension).Symbol, (id, type))
                Catch ex As Exception When IsUnreadable(ex)
                    ' Placeholders of pattern members, and dimensions Creo gives no access to
                    ' (XToolkitCantAccess). Only this one is left out.
                    _log.LogDebug("A dimension of feature {Id} is not readable: {Error}", id, CreoErrors.PfcErrorName(ex))
                End Try
            Next
        Next
        Return result
    End Function

    ''' <summary>
    ''' The dimensions on one sheet. ListShownDimensions of a part also returns the dimensions made in the drawing (ad...),
    ''' and it returns those of all sheets. It is asked for each part the drawing shows.
    ''' </summary>
    Private Function ReadDimensions(s As IpfcBaseSession, d As IpfcModel, models As List(Of ShownModel), sheet As Integer, map As SheetMap,
                                    warnings As List(Of String)) As List(Of RawDimension)
        Dim found As New List(Of RawDimension)
        Dim unreadable = 0
        For Each model In models
            For Each type In {EpfcModelItemType.EpfcITEM_DIMENSION, EpfcModelItemType.EpfcITEM_REF_DIMENSION}
                Dim shown As CpfcDimension2Ds = Nothing
                Try
                    shown = CType(CObj(d), IpfcModel2D).ListShownDimensions(model.Model, type)
                Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
                End Try
                If shown Is Nothing Then Continue For
                For i = 0 To shown.Count - 1
                    Try
                        Dim x = shown.Item(i)
                        If x.GetView().GetSheetNumber() <> sheet Then Continue For
                        Dim read = ReadDimension(x, map, model.Owners, model.Name)
                        ' The same one again, listed for two models.
                        If model.Name IsNot Nothing AndAlso found.Any(Function(f) IsSamePlace(f, read)) Then Continue For
                        found.Add(read)
                    Catch ex As Exception
                        unreadable += 1
                        _log.LogDebug(ex, "Shown dimension not readable")
                    End Try
                Next
            Next
        Next
        ' Older drawings keep the dimensions made in the drawing in their own file (add0, ...), and the part does not list
        ' them.
        Dim known As New HashSet(Of String)(found.Select(Function(x) x.Symbol), StringComparer.OrdinalIgnoreCase)
        Dim oneSheet = CType(CObj(d), IpfcSheetOwner).NumberOfSheets = 1
        For Each type In {EpfcModelItemType.EpfcITEM_DIMENSION, EpfcModelItemType.EpfcITEM_REF_DIMENSION}
            Dim own As CpfcModelItems = Nothing
            Try
                own = CType(CObj(d), IpfcModelItemOwner).ListItems(CInt(type))
            Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            End Try
            If own Is Nothing Then Continue For
            For i = 0 To own.Count - 1
                Try
                    If known.Contains(CType(CObj(own.Item(i)), IpfcBaseDimension).Symbol) Then Continue For
                    Dim x = CType(CObj(own.Item(i)), IpfcDimension2D)
                    If Not x.IsDisplayed Then Continue For
                    Dim view = x.GetView()
                    ' Without a view it can only be placed when there is one sheet.
                    If If(view Is Nothing, Not oneSheet, view.GetSheetNumber() <> sheet) Then Continue For
                    found.Add(ReadDimension(x, map, models(0).Owners, Nothing))
                Catch ex As Exception
                    unreadable += 1
                    _log.LogDebug(ex, "Dimension of the drawing not readable")
                End Try
            Next
        Next
        If unreadable > 0 Then warnings.Add($"{unreadable} dimension(s) could not be read (sheet {sheet}).")

        ' Direction and extension lines are only in the DXF export.
        Dim dxfDimensions = Core.Drawing.DxfDimensions.Parse(ExportDxfText(s, d))
        ' By number, not by symbol: two parts can both have a d1.
        Dim match = Core.Drawing.DxfDimensions.Match(Enumerable.Range(0, found.Count).Where(Function(n) found(n).Position IsNot Nothing).
                                                         Select(Function(n) (NumberKey(n), found(n).Value, New Point2(found(n).Position(0), found(n).Position(1)))), dxfDimensions)
        If dxfDimensions.Count > found.Count Then warnings.Add($"Sheet {sheet} has {dxfDimensions.Count} dimensions, but only {found.Count} could be read.")
        Dim missing As New List(Of String)
        For i = 0 To found.Count - 1
            Dim dxf As DxfDimension = Nothing
            If Not match.TryGetValue(NumberKey(i), dxf) Then
                ' Only linear dimensions need it: for the others the value and the owner say enough.
                If found(i).Type = "linear" Then missing.Add(found(i).Symbol)
                Continue For
            End If
            Dim line = LinearGeometry.Of(dxf)
            If line IsNot Nothing Then found(i) = WithLine(found(i), line)
        Next
        If missing.Count > 0 Then warnings.Add($"No DXF geometry for {String.Join(", ", missing)} (sheet {sheet}).")
        Return found
    End Function

    Private Shared Function NumberKey(n As Integer) As String
        Return n.ToString(Globalization.CultureInfo.InvariantCulture)
    End Function

    Private Shared Function IsSamePlace(a As RawDimension, b As RawDimension) As Boolean
        If Not String.Equals(a.Symbol, b.Symbol, StringComparison.OrdinalIgnoreCase) OrElse a.View <> b.View Then Return False
        If a.Position Is Nothing OrElse b.Position Is Nothing Then Return a.Position Is b.Position
        Return a.Position.SequenceEqual(b.Position)
    End Function

    ''' <param name="model">Only for a dimension of another part than the one whose facts are read.</param>
    Private Shared Function ReadDimension(x As IpfcDimension2D, map As SheetMap, owners As Dictionary(Of String, (Id As Integer, Type As String)), model As String) As RawDimension
        Dim info = DescribeShown(x, map)
        Dim lines As New List(Of String)
        Dim texts = CType(CObj(x), IpfcBaseDimension).Texts
        If texts IsNot Nothing Then
            For i = 0 To texts.Count - 1
                lines.Add(texts.Item(i))
            Next
        End If
        Dim text = DimensionText.Parse(lines)
        Dim owner As (Id As Integer, Type As String) = Nothing
        Dim owned = owners.TryGetValue(info.Symbol, owner)
        Dim tolerance = ToleranceOf(x.GetTolerance(), info.Value)
        Return New RawDimension With {
            .Symbol = info.Symbol, .Value = info.Value, .Type = info.Type, .View = info.View, .Position = info.Position,
            .DiameterSign = text.DiameterSign OrElse info.Type = "diameter", .Prefix = text.Prefix, .Suffix = text.Suffix,
            .UpperDeviation = tolerance.Upper, .LowerDeviation = tolerance.Lower, .Fit = tolerance.Fit,
            .FeatureId = If(owned, owner.Id, New Integer?()), .FeatureType = If(owned, owner.Type, Nothing), .Model = model}
    End Function

    ''' <summary>VB has no "with" for records.</summary>
    Private Shared Function WithLine(x As RawDimension, line As LinearGeometry) As RawDimension
        Return New RawDimension With {
            .Symbol = x.Symbol, .Value = x.Value, .Type = x.Type, .View = x.View, .Position = x.Position, .DiameterSign = x.DiameterSign, .Prefix = x.Prefix, .Suffix = x.Suffix,
            .UpperDeviation = x.UpperDeviation, .LowerDeviation = x.LowerDeviation, .Fit = x.Fit, .FeatureId = x.FeatureId, .FeatureType = x.FeatureType, .Model = x.Model,
            .Angle = line.Angle, .Ordinate = line.Ordinate, .From = {R(line.From.X), R(line.From.Y)}, .To = {R(line.To.X), R(line.To.Y)}}
    End Function

    ''' <summary>A tolerance of the dimension itself; the fit table "NONE" means the general tolerance.</summary>
    Private Shared Function ToleranceOf(t As IpfcDimTolerance, value As Double) As (Upper As Double?, Lower As Double?, Fit As String)
        If t Is Nothing Then Return (Nothing, Nothing, Nothing)
        Dim o = CObj(t)
        Select Case CType(t.Type, EpfcDimToleranceType)
            Case EpfcDimToleranceType.EpfcDIMTOL_PLUS_MINUS
                Dim x = CType(o, IpfcDimTolPlusMinus)
                Return (Rnd6(x.Plus), Rnd6(-x.Minus), Nothing)
            Case EpfcDimToleranceType.EpfcDIMTOL_SYMMETRIC, EpfcDimToleranceType.EpfcDIMTOL_SYMMETRIC_SUPERSCRIPT
                Dim x = CType(o, IpfcDimTolSymmetric)
                Return (Rnd6(x.Value), Rnd6(-x.Value), Nothing)
            Case EpfcDimToleranceType.EpfcDIMTOL_LIMITS
                Dim x = CType(o, IpfcDimTolLimits)
                Return (Rnd6(x.UpperLimit - value), Rnd6(x.LowerLimit - value), Nothing)
            Case EpfcDimToleranceType.EpfcDIMTOL_ISODIN
                Dim x = CType(o, IpfcDimTolISODIN)
                If String.IsNullOrWhiteSpace(x.TableName) OrElse String.Equals(x.TableName, "NONE", StringComparison.OrdinalIgnoreCase) Then Return (Nothing, Nothing, Nothing)
                Return (Nothing, Nothing, x.TableName & x.TableColumn.ToString(Globalization.CultureInfo.InvariantCulture))
        End Select
        Return (Nothing, Nothing, Nothing)
    End Function

    ' ---------------------------------------------------------------- notes and symbols

    ''' <summary>An error of Creo about one item; the connection itself still works.</summary>
    Private Shared Function IsUnreadable(ex As Exception) As Boolean
        Return CreoErrors.PfcErrorName(ex) IsNot Nothing AndAlso Not CreoErrors.IsDisconnected(ex)
    End Function

    Private Function CellAt(row As Integer, column As Integer) As IpfcTableCell
        Dim cell As IpfcTableCell = Nothing
        If _cells.TryGetValue((row, column), cell) Then Return cell
        If _cellMaker Is Nothing Then _cellMaker = New CCpfcTableCell()
        cell = _cellMaker.Create(row, column)
        _cells((row, column)) = cell
        Return cell
    End Function

    ''' <summary>
    ''' The notes that are table cells, by id: whether the table comes from the format (the title block), and the text with
    ''' its callouts. IpfcTable.GetText is about ten times faster than the instructions of the note, and it also reads
    ''' cells whose instructions throw XToolkitBadInputs.
    ''' </summary>
    Private Function CellNotes(d As IpfcModel, warnings As List(Of String)) As Dictionary(Of Integer, (FromFormat As Boolean, Raw As String, Shown As String))
        Dim result As New Dictionary(Of Integer, (FromFormat As Boolean, Raw As String, Shown As String))
        Dim tables = CType(CObj(d), IpfcTableOwner).ListTables()
        If tables Is Nothing Then Return result
        Dim unreadable = 0
        For i = 0 To tables.Count - 1
            Dim table = tables.Item(i)
            Dim fromFormat = False
            For segment = 0 To table.GetSegmentCount() - 1
                If table.CheckIfIsFromFormat(table.GetSegmentSheet(segment)) Then fromFormat = True
            Next
            Dim rows = table.GetRowCount(), columns = table.GetColumnCount()
            For row = 1 To rows
                For column = 1 To columns
                    Dim note As IpfcModelItem = Nothing
                    Dim cell = CellAt(row, column)
                    Try
                        note = table.GetCellNote(cell)
                    Catch ex As Exception When IsUnreadable(ex)
                    End Try
                    ' An empty or merged cell.
                    If note Is Nothing Then Continue For
                    Try
                        Dim raw = CellTextOf(table, cell, EpfcParamMode.EpfcDWGTABLE_FULL)
                        Dim shown = If(fromFormat OrElse NoteMarkup.IsPlain(raw), raw, ShownCellText(table, cell, note))
                        result(note.Id) = (fromFormat, raw, shown)
                    Catch ex As Exception When IsUnreadable(ex)
                        unreadable += 1
                        _log.LogDebug(ex, "Table cell {Row}, {Column} not readable", row, column)
                    End Try
                Next
            Next
        Next
        If unreadable > 0 Then warnings.Add($"{unreadable} table cell(s) could not be read.")
        Return result
    End Function

    ''' <summary>The text of a cell with callouts or formatting as the sheet shows it.</summary>
    Private Shared Function ShownCellText(table As IpfcTable, cell As IpfcTableCell, note As IpfcModelItem) As String
        Try
            Return NoteText(CType(CObj(note), IpfcDetailNoteItem).GetInstructions(False))
        Catch ex As Exception When IsUnreadable(ex)
            Return CellTextOf(table, cell, EpfcParamMode.EpfcDWGTABLE_NORMAL)
        End Try
    End Function

    Private Shared Function CellTextOf(table As IpfcTable, cell As IpfcTableCell, mode As EpfcParamMode) As String
        Dim text = table.GetText(cell, CInt(mode))
        Dim lines As New List(Of String)
        If text IsNot Nothing Then
            For i = 0 To text.Count - 1
                lines.Add(text.Item(i))
            Next
        End If
        Return CellText.Of(lines)
    End Function

    ''' <summary>
    ''' The notes of one sheet. Title block cells are not notes of the drawing: only their fields go to <paramref name="fields"/>,
    ''' with the value from the part ("" when it has none).
    ''' </summary>
    Private Function ReadNotes(d As IpfcModel, solid As IpfcModel, sheet As Integer, map As SheetMap, cells As Dictionary(Of Integer, (FromFormat As Boolean, Raw As String, Shown As String)),
                               fields As Dictionary(Of String, String), warnings As List(Of String)) As List(Of RawNote)
        Dim result As New List(Of RawNote)
        Dim items = CType(CObj(d), IpfcDetailItemOwner).ListDetailItems(EpfcDetailType.EpfcDETAIL_NOTE, sheet)
        If items Is Nothing Then Return result
        Dim unreadable = 0
        For i = 0 To items.Count - 1
            Try
                Dim item = items.Item(i)
                Dim id = CType(CObj(item), IpfcModelItem).Id
                Dim cell As (FromFormat As Boolean, Raw As String, Shown As String) = Nothing
                Dim inTable = cells.TryGetValue(id, cell)
                If cell.FromFormat Then
                    For Each f In TitleBlockFields.Parse({cell.Raw})
                        If Not fields.ContainsKey(f) Then fields(f) = If(TitleBlockFields.SystemNames.Contains(f), f, If(ParamText(solid, f), "").Trim())
                    Next
                    Continue For
                End If
                Dim note = TryCast(item, IpfcDetailNoteItem)
                If note Is Nothing Then Continue For
                If inTable Then
                    ' A cell has no leader and is in no view.
                    result.Add(New RawNote With {.Id = id, .Sheet = sheet, .RawText = cell.Raw, .Text = HoleNotes.PlainText(cell.Shown), .InTable = True, .Position = NotePosition(note, map)})
                    Continue For
                End If
                Dim instructions = note.GetInstructions(True)
                Dim raw = NoteText(instructions)
                ' Asking again takes 50 ms.
                Dim shown = If(NoteMarkup.IsPlain(raw), raw, NoteText(note.GetInstructions(False)))
                Dim leaders = instructions.Leader
                result.Add(New RawNote With {
                    .Id = id, .Sheet = sheet, .RawText = raw, .Text = HoleNotes.PlainText(shown), .InTable = False,
                    .View = LeaderView(leaders), .Position = NotePosition(note, map), .HasLeader = leaders?.Leaders IsNot Nothing AndAlso leaders.Leaders.Count > 0})
            Catch ex As Exception
                unreadable += 1
                _log.LogDebug(ex, "Note not readable")
            End Try
        Next
        If unreadable > 0 Then warnings.Add($"{unreadable} note(s) could not be read (sheet {sheet}).")
        Return result
    End Function

    Private Function ReadSymbols(d As IpfcModel, sheet As Integer, map As SheetMap, names As Dictionary(Of Integer, String), warnings As List(Of String)) As List(Of RawSymbol)
        Dim result As New List(Of RawSymbol)
        Dim items = CType(CObj(d), IpfcDetailItemOwner).ListDetailItems(EpfcDetailType.EpfcDETAIL_SYM_INSTANCE, sheet)
        If items Is Nothing Then Return result
        Dim unreadable = 0
        For i = 0 To items.Count - 1
            Try
                Dim instructions = CType(CObj(items.Item(i)), IpfcDetailSymbolInstItem).GetInstructions(False)
                Dim definition = instructions.SymbolDef
                Dim definitionId = CType(CObj(definition), IpfcModelItem).Id
                Dim name As String = Nothing
                If Not names.TryGetValue(definitionId, name) Then
                    name = definition.GetInstructions().Name
                    names(definitionId) = name
                End If
                Dim leaders = instructions.InstAttachment
                Dim position As Double() = Nothing
                Dim free = TryCast(CObj(leaders?.ItemAttachment), IpfcFreeAttachment)
                If free IsNot Nothing Then
                    Dim q = map.ToSheet(free.AttachmentPoint.Item(0), free.AttachmentPoint.Item(1))
                    position = {R(q.X), R(q.Y)}
                End If
                result.Add(New RawSymbol With {.Id = CType(CObj(items.Item(i)), IpfcModelItem).Id, .Sheet = sheet, .Definition = name, .View = LeaderView(leaders), .Position = position})
            Catch ex As Exception
                unreadable += 1
                _log.LogDebug(ex, "Symbol not readable")
            End Try
        Next
        If unreadable > 0 Then warnings.Add($"{unreadable} symbol(s) could not be read (sheet {sheet}).")
        Return result
    End Function

    ''' <summary>The view a note or symbol points into, or Nothing.</summary>
    Private Shared Function LeaderView(leaders As IpfcDetailLeaders) As String
        If leaders Is Nothing Then Return Nothing
        Dim targets As New HashSet(Of String)
        If leaders.Leaders IsNot Nothing Then
            For i = 0 To leaders.Leaders.Count - 1
                AddTarget(targets, leaders.Leaders.Item(i))
            Next
        End If
        If targets.Count = 0 Then AddTarget(targets, leaders.ItemAttachment)
        Return targets.FirstOrDefault()
    End Function

    ' ---------------------------------------------------------------- the part

    ''' <summary>The same facts for a part that is open: find_similar_drawings compares it with the library. Changes nothing.</summary>
    Public Function GetPartFactsAsync(model As String, ct As CancellationToken) As Task(Of RawPart) Implements ICreoBackend.GetPartFactsAsync
        Const NoExamples = "The library has drawings of single parts in mm only. Work without examples."
        Return RunAsync("part_facts",
            Function()
                Dim m = ResolveModel(Session(), model)
                If KindOf(CType(m.Type, EpfcModelType)) = ModelKind.Drawing Then
                    Dim drawn = DrawnModel(m)
                    If drawn Is Nothing Then Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} shows no model.", "Pass model with the file name of an open part.")
                    m = drawn
                End If
                If KindOf(CType(m.Type, EpfcModelType)) <> ModelKind.Part Then Throw New CreoException(ErrorCode.NotSupportedByBackend, $"{m.FileName} is not a part.", NoExamples)
                Dim part = CType(CObj(m), IpfcSolid)
                RequireMillimeters(LengthUnit(part), m.FileName, NoExamples)
                Dim warnings As New List(Of String)
                Dim facts = ReadPart(m, part, Features(part, visibleOnly:=True).ToList(), warnings)
                For Each w In warnings
                    _log.LogInformation("part_facts: {Warning}", w)
                Next
                Return facts
            End Function, ct, New With {model})
    End Function

    Private Function ReadPart(solid As IpfcModel, part As IpfcSolid, features As List(Of IpfcFeature), warnings As List(Of String)) As RawPart
        Dim volume As Double? = Nothing
        Try
            ' The volume does not depend on the density.
            volume = Math.Round(part.GetMassPropertyWithDensity(Nothing, CInt(EpfcMPDensityUse.EpfcMP_DENSITY_USE_IF_MISSING), 1.0).Volume, 3)
        Catch ex As Exception
            _log.LogDebug(ex, "No volume for {Model}", solid.FileName)
            warnings.Add($"The volume of {solid.FileName} is not available.")
        End Try

        Dim types As New SortedDictionary(Of String, Integer)(StringComparer.Ordinal)
        Dim byId As New Dictionary(Of Integer, IpfcFeature)
        For Each f In features
            If CType(f.Status, EpfcFeatureStatus) <> EpfcFeatureStatus.EpfcFEAT_ACTIVE Then Continue For
            byId(CType(f, IpfcModelItem).Id) = f
            Dim name = FeatureTypeName(f, FeatTypeOf(f))
            If name IsNot Nothing Then types(name) = If(types.ContainsKey(name), types(name), 0) + 1
        Next

        ' Creo gives the box of a cylinder or cone face without its trimming: the slots of one part made the outline of the
        ' body 4 mm too large. A concave cylinder is never outermost, so the box comes from the other faces.
        Dim cylinderFaces As New List(Of CylinderFace), otherFaces As New List(Of FaceBox), convexFaces As New List(Of FaceBox)
        For Each x In SolidFaces(part, warnings)
            Try
                If x.Face.EvalArea() <= 0 Then Continue For
                If x.Face.GetSurfaceType() = CInt(EpfcSurfaceType.EpfcSURFACE_CYLINDER) Then
                    Dim id = If(x.Feature Is Nothing, New Integer?(), CType(CObj(x.Feature), IpfcModelItem).Id)
                    Dim face = CylinderFaceOf(x.Face, x.Item, id)
                    If face Is Nothing Then Continue For
                    cylinderFaces.Add(face)
                    If Not face.Concave Then convexFaces.Add(BoxOf(x.Face))
                Else
                    otherFaces.Add(BoxOf(x.Face))
                End If
            Catch ex As Exception
                ' EvalArea throws XToolkitOutOfRange for near-zero area.
                _log.LogDebug(ex, "Surface {Id} not readable", x.Item.Id)
            End Try
        Next
        Dim box = FaceBox.Around(otherFaces.Concat(convexFaces).ToList())
        If box Is Nothing Then warnings.Add($"{solid.FileName} has no solid geometry.")
        Dim cylinders = CylinderGroups.Build(cylinderFaces)
        Dim holes = CylinderGroups.Holes(cylinders)
        Dim form = ReadForm(solid, volume, warnings)
        If form IsNot Nothing AndAlso box IsNot Nothing Then box = box.CutTo(form)
        Dim notes = HoleNoteTexts(solid).ToDictionary(Function(h) h.Id, Function(h) h.Text)
        Return New RawPart With {
            .FileName = solid.FileName, .Material = If(MaterialOf(solid)?.Name = "PTC_SYSTEM_MTRL_PROPS", Nothing, MaterialOf(solid)?.Name), .BoxMin = box?.Min, .BoxMax = box?.Max, .Volume = volume, .Form = form, .FeatureTypes = types,
            .Holes = holes.Select(Function(h) HoleEnds.ToRaw(h, holes, otherFaces, HoleThread.Of(NoteOfHole(h, byId, notes)))).ToList(),
            .OuterCylinders = cylinders.Where(Function(c) c.Kind = "boss" OrElse c.Kind = "partial_convex").
                Select(Function(c) New RawCylinder With {.Diameter = c.Diameter, .Axis = c.Direction, .Length = c.Length, .SweepDeg = c.SweepDeg}).ToList()}
    End Function

    ''' <summary>Exports a mesh to a temporary file and measures it. The model is not changed and nothing is kept.</summary>
    Private Function ReadForm(solid As IpfcModel, volume As Double?, warnings As List(Of String)) As RawForm
        Dim tmp = NewTempFolder()
        Try
            Dim items = CType(CObj(solid), IpfcModelItemOwner).ListItems(CInt(EpfcModelItemType.EpfcITEM_COORD_SYS))
            If items Is Nothing OrElse items.Count = 0 Then
                warnings.Add($"{solid.FileName} has no coordinate system, so its form was not read.")
                Return Nothing
            End If
            Dim s = Session()
            Dim name = items.Item(0).GetName()
            Dim t = CType(CObj(items.Item(0)), IpfcCoordSystem).CoordSys
            Dim o = Vec(t.GetOrigin()), x = Vec(t.GetXAxis()), y = Vec(t.GetYAxis()), z = Vec(t.GetZAxis())
            s.ChangeDirectory(tmp)
            Try
                Dim instructions = (New CCpfcSTLBinaryExportInstructions()).Create(name)
                ' 1 to 10. The default (3) made a round housing 4 % too large.
                CType(CObj(instructions), IpfcCoordSysExportInstructions).Quality = 8
                solid.Export("form.stl", CType(CObj(instructions), IpfcExportInstructions))
            Finally
                s.ChangeDirectory(_workFolder.Root)
            End Try
            Dim file = IO.Directory.GetFiles(tmp, "*.stl*").FirstOrDefault()
            If file Is Nothing Then Throw New IO.FileNotFoundException("Creo wrote no STL file.")
            Dim mesh = StlMesh.Read(IO.File.ReadAllBytes(file),
                Function(p) New Vec3(o(0) + p.X * x(0) + p.Y * y(0) + p.Z * z(0), o(1) + p.X * x(1) + p.Y * y(1) + p.Z * z(1), o(2) + p.X * x(2) + p.Y * y(2) + p.Z * z(2)))
            Dim form = PartGrid.Of(mesh)
            _log.LogDebug("Form of {Model}: {Triangles} triangles, volume {Mesh} (Creo: {Volume})", solid.FileName, mesh.Length \ 9, form?.Volume, volume)
            ' A mesh that is not closed gives a wrong grid.
            If form Is Nothing OrElse (volume.HasValue AndAlso Math.Abs(form.Volume - volume.Value) > 0.05 * volume.Value) Then
                warnings.Add($"The mesh of {solid.FileName} does not fit its volume, so its form was not read.")
                Return Nothing
            End If
            Return form
        Catch ex As Exception
            _log.LogWarning(ex, "No form for {Model}", solid.FileName)
            warnings.Add($"The form of {solid.FileName} could not be read.")
            Return Nothing
        Finally
            DeleteQuietly(tmp)
        End Try
    End Function

    Private Shared Function BoxOf(face As IpfcSurface) As FaceBox
        Dim extents = face.GetXYZExtents()
        Return New FaceBox(Vec(extents.Item(0)), Vec(extents.Item(1)))
    End Function

    ''' <summary>The note of the feature that made the hole. A pattern member has none of its own: then its leader's.</summary>
    Private Function NoteOfHole(hole As HoleRef, features As Dictionary(Of Integer, IpfcFeature), notes As Dictionary(Of Integer, String)) As String
        For Each id In hole.FeatureIds
            Dim text As String = Nothing
            If notes.TryGetValue(id, text) Then Return text
            Dim f As IpfcFeature = Nothing
            If Not features.TryGetValue(id, f) Then Continue For
            Try
                Dim leader = f.Pattern?.PatternLeader
                If leader IsNot Nothing AndAlso notes.TryGetValue(CType(CObj(leader), IpfcModelItem).Id, text) Then Return text
            Catch ex As Exception
                _log.LogDebug(ex, "Pattern of feature {Id} not readable", id)
            End Try
        Next
        Return Nothing
    End Function

    Private Shared Function R(x As Double) As Double
        Return Math.Round(x, 2)
    End Function

End Class
