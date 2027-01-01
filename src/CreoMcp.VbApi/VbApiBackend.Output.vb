Imports System.Drawing
Imports System.Drawing.Imaging
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Paths
Imports Microsoft.Extensions.Logging
Imports System.IO
Imports System.Threading
Imports pfcls

' Regeneration and output: regenerate, export_step, export_image.
Partial Public NotInheritable Class VbApiBackend

    Private Shared ReadOnly StepExtensions As String() = {".stp", ".step"}
    Private Const TempFolderName As String = ".creomcp_tmp"

    ' ---------------------------------------------------------------- regenerate

    Public Function RegenerateAsync(model As String, ct As CancellationToken) As Task(Of RegenResult) Implements Core.ICreoBackend.RegenerateAsync
        Return RunAsync("regenerate",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim solid = RequireSolid(m, "regenerate")
                RequireInWorkFolder(m, "regenerate")
                Return RegenerateChecked(m, solid)
            End Function, ct, New With {model})
    End Function

    ''' <summary>
    ''' Regenerates without the Fix Model UI. Throws REGEN_FAILED when features fail. Used by regenerate and, from M5,
    ''' by every change tool.
    ''' </summary>
    Private Sub RegenerateSolid(m As IpfcModel, solid As IpfcSolid, warnings As List(Of String))
        Dim instr = (New CCpfcRegenInstructions()).Create(False, Nothing, Nothing)
        Dim regenError As Exception = Nothing
        Try
            solid.Regenerate(instr)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitRegenerateAgain")
            warnings.Add("Relations required a second regeneration.")
            solid.Regenerate(instr)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitUnattachedFeats")
            warnings.Add("Regeneration finished, but the model has unattached features.")
        Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
            regenError = ex
        End Try

        Dim failed = FailedFeatures(solid)
        If failed.Count > 0 Then Throw RegenFailed(m, failed, regenError)
        If regenError IsNot Nothing Then
            ' Creo refused the regeneration without marking a feature as failed.
            Throw New CreoException(ErrorCode.RegenFailed,
                $"Regeneration of {m.FileName} failed: {If(CreoErrors.PfcErrorName(regenError), regenError.Message)}.",
                "Check the last change with list_features and list_dimensions, undo it, and regenerate again.",
                inner:=regenError)
        End If
    End Sub

    ''' <summary>Features Creo reports as failed, then active features left unregenerated after them, in tree order.</summary>
    Private Shared Function FailedFeatures(solid As IpfcSolid) As List(Of FailedFeature)
        Dim failedIds = New HashSet(Of Integer)(FailedFeatureIds(solid))
        Dim result As New List(Of FailedFeature)
        For Each f In Features(solid, visibleOnly:=False)
            Dim item = CType(f, IpfcModelItem)
            Dim isFailed = failedIds.Contains(item.Id)
            Dim unregen = CType(f.Status, EpfcFeatureStatus) = EpfcFeatureStatus.EpfcFEAT_UNREGENERATED
            If Not isFailed AndAlso Not unregen Then Continue For
            result.Add(New FailedFeature With {
                .Id = item.Id, .Name = NameOf_(item), .Type = FeatureTypeName(f, FeatTypeOf(f)),
                .Status = If(isFailed, "failed", "unregenerated")})
        Next
        ' The cause first: features Creo lists as failed, then the ones that were not regenerated after them.
        Return result.OrderBy(Function(x) If(x.Status = "failed", 0, 1)).ToList()
    End Function

    Private Shared Function RegenFailed(m As IpfcModel, failed As List(Of FailedFeature), inner As Exception) As CreoException
        Dim first = failed(0)
        Dim label = Function(x As FailedFeature) $"{If(x.Name, x.Type)} (id {x.Id}, {x.Type}, {x.Status})"
        Dim listed = String.Join("; ", failed.Take(8).Select(label))
        If failed.Count > 8 Then listed &= $"; and {failed.Count - 8} more"
        Return New CreoException(ErrorCode.RegenFailed,
            $"Regeneration of {m.FileName} failed at {label(first)}. Failed features: {listed}.",
            $"Check the dimensions and references of {If(first.Name, "feature " & first.Id)} (list_dimensions with feature_id {first.Id}); " &
            "set the last changed value back or fix the reference, then regenerate again.",
            first.Id, inner)
    End Function

    ''' <summary>Change tools work only on models whose file is in the work folder.</summary>
    Private Sub RequireInWorkFolder(m As IpfcModel, toolName As String)
        Dim dir = ModelDirectory(m)
        If dir Is Nothing OrElse Not _workFolder.Contains(dir) Then
            Throw New CreoException(ErrorCode.InvalidArgument,
                $"{toolName} changes only models in the work folder; {m.FileName} is {If(dir Is Nothing, "not saved yet", "from " & dir)}.",
                "Ask the user to copy the model into the work folder, close this one, and open the copy with open_model.")
        End If
    End Sub

    ' ---------------------------------------------------------------- export_step

    Public Function ExportStepAsync(model As String, path As String, overwrite As Boolean, ct As CancellationToken) As Task(Of ExportResult) Implements Core.ICreoBackend.ExportStepAsync
        Return RunAsync("export_step",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                RequireSolid(m, "export_step")
                Dim target = OutputFiles.Prepare(_workFolder, path, m.InstanceName.ToLowerInvariant() & ".stp", StepExtensions, overwrite)
                EnsureDisplayed(s, m)

                Dim tmp = NewTempFolder()
                Try
                    ' ExportIntf3D adds the extension itself; the file name must not have one.
                    m.ExportIntf3D(IO.Path.Combine(tmp, m.InstanceName.ToLowerInvariant()), CInt(EpfcExportType.EpfcEXPORT_STEP), Nothing)
                    Dim produced = IO.Directory.GetFiles(tmp).FirstOrDefault(
                        Function(f) StepExtensions.Contains(IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    If produced Is Nothing Then
                        Throw New CreoException(ErrorCode.CreoError, $"Creo reported no error but wrote no STEP file for {m.FileName}.",
                            "Regenerate the model and try again; check that Creo can export STEP interactively.")
                    End If
                    Dim existed = IO.File.Exists(target)
                    IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(target))
                    IO.File.Move(produced, target, overwrite:=True)
                    Return New ExportResult With {
                        .Model = m.FileName, .Format = "STEP", .Path = _workFolder.ToRelative(target),
                        .Bytes = New IO.FileInfo(target).Length, .Overwritten = existed}
                Finally
                    DeleteQuietly(tmp)
                End Try
            End Function, ct, New With {model, path, overwrite})
    End Function

    ' ---------------------------------------------------------------- export_drawing

    Public Function ExportDrawingAsync(model As String, format As String, path As String, overwrite As Boolean, ct As CancellationToken) As Task(Of ExportResult) Implements Core.ICreoBackend.ExportDrawingAsync
        Dim kind = DrawingExportFormat.Parse(format)
        Dim extensions = DrawingExportFormat.Extensions(kind)
        Return RunAsync("export_drawing",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                If KindOf(CType(m.Type, EpfcModelType)) <> ModelKind.Drawing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} is not a drawing.",
                        "Pass the drawing's file name, e.g. bracket.drw. For a part or assembly use export_step.")
                End If
                Dim baseName = m.InstanceName.ToLowerInvariant()
                Dim target = OutputFiles.Prepare(_workFolder, path, baseName & extensions(0), extensions, overwrite)
                Dim sheetCount = CType(CObj(m), IpfcSheetOwner).NumberOfSheets
                Dim warnings As New List(Of String)
                ShowAndActivate(s, m)

                Dim tmp = NewTempFolder()
                Try
                    ' Export writes into Creo's working directory, so point it at an empty temp folder.
                    s.ChangeDirectory(tmp)
                    Try
                        If kind = "PDF" Then
                            m.Export(baseName & ".pdf", PdfInstructions(allSheets:=True))
                        Else
                            m.Export(baseName & ".dxf", CType(CObj((New CCpfcDXFExportInstructions()).Create()), IpfcExportInstructions))
                        End If
                    Finally
                        s.ChangeDirectory(_workFolder.Root)
                    End Try
                    Dim produced = IO.Directory.GetFiles(tmp).
                        Where(Function(f) extensions.Contains(IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).
                        OrderBy(Function(f) f.Length).ThenBy(Function(f) f, StringComparer.OrdinalIgnoreCase).ToList()
                    If produced.Count = 0 Then
                        Throw New CreoException(ErrorCode.CreoError, $"Creo reported no error but wrote no {kind} file for {m.FileName}.",
                            "Check the drawing in Creo (export it there once by hand), then retry.")
                    End If
                    ' More files (one DXF per sheet): written next to the target, never over existing files without overwrite.
                    Dim dir = IO.Path.GetDirectoryName(target)
                    Dim more As New List(Of String)
                    For Each extra In produced.Skip(1)
                        Dim dest = IO.Path.Combine(dir, IO.Path.GetFileNameWithoutExtension(target) & "_" & IO.Path.GetFileName(extra))
                        If IO.File.Exists(dest) AndAlso Not overwrite Then
                            Throw New CreoException(ErrorCode.FileExists, $"{_workFolder.ToRelative(dest)} already exists in the work folder.",
                                "Choose another file name, or pass overwrite: true if the user agreed to replace it.")
                        End If
                        more.Add(dest)
                    Next
                    Dim existed = IO.File.Exists(target)
                    IO.Directory.CreateDirectory(dir)
                    IO.File.Move(produced(0), target, overwrite:=True)
                    For i = 1 To produced.Count - 1
                        IO.File.Move(produced(i), more(i - 1), overwrite:=True)
                    Next
                    If kind = "DXF" AndAlso sheetCount > 1 AndAlso more.Count = 0 Then
                        warnings.Add($"The drawing has {sheetCount} sheets; Creo wrote one DXF file (normally the current sheet).")
                    End If
                    Return New ExportResult With {
                        .Model = m.FileName, .Format = kind, .Path = _workFolder.ToRelative(target),
                        .Bytes = New IO.FileInfo(target).Length, .Overwritten = existed, .Sheets = sheetCount,
                        .MoreFiles = If(more.Count = 0, Nothing, more.Select(Function(f) _workFolder.ToRelative(f)).ToList()),
                        .Warnings = NullIfEmpty(warnings)}
                Finally
                    DeleteQuietly(tmp)
                End Try
            End Function, ct, New With {model, format, path, overwrite})
    End Function

    ''' <summary>PDF instructions without starting a PDF viewer; all sheets or the current one.</summary>
    Private Shared Function PdfInstructions(allSheets As Boolean) As IpfcExportInstructions
        Dim instructions = (New CCpfcPDFExportInstructions()).Create()
        Dim options As New CpfcPDFOptions()
        Dim sheets = (New CCpfcPDFOption()).Create()
        sheets.OptionType = EpfcPDFOptionType.EpfcPDFOPT_SHEETS
        sheets.OptionValue = (New CMpfcArgument()).CreateIntArgValue(CInt(If(allSheets, EpfcPrintSheets.EpfcPRINT_ALL_SHEETS, EpfcPrintSheets.EpfcPRINT_CURRENT_SHEET)))
        options.Append(sheets)
        Dim viewer = (New CCpfcPDFOption()).Create()
        viewer.OptionType = EpfcPDFOptionType.EpfcPDFOPT_LAUNCH_VIEWER
        viewer.OptionValue = (New CMpfcArgument()).CreateBoolArgValue(False)
        options.Append(viewer)
        instructions.Options = options
        Return CType(CObj(instructions), IpfcExportInstructions)
    End Function

    ' ---------------------------------------------------------------- export_image

    Public Function ExportImageAsync(model As String, view As String, width As Integer, height As Integer, path As String, overwrite As Boolean, ct As CancellationToken) As Task(Of ImageResult) Implements Core.ICreoBackend.ExportImageAsync
        Return RunAsync("export_image",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim savePath = If(path Is Nothing, Nothing,
                    OutputFiles.Prepare(_workFolder, path, m.InstanceName.ToLowerInvariant() & ".png", {".png"}, overwrite))
                Dim isDrawing = KindOf(CType(m.Type, EpfcModelType)) = ModelKind.Drawing
                Dim views = If(isDrawing, New List(Of String), SavedViews(m))
                Dim viewName As String = Nothing
                If view IsNot Nothing AndAlso Not isDrawing Then
                    viewName = Core.Names.NameMatch.Find(views, view)
                    If viewName Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} has no saved view '{view}'.",
                            If(views.Count = 0, "This model has no saved views: leave view empty for the current orientation.",
                               $"Use one of: {String.Join(", ", views)}; or leave view empty for the current orientation."))
                    End If
                End If

                ShowAndActivate(s, m)
                Dim w = ModelWindow(s, m)
                Dim warnings As New List(Of String)
                Dim tmp = NewTempFolder()
                Try
                    ' The saved view stays in the window afterwards: SetCurrentViewTransform refuses every transform
                    ' (XToolkitBadInputs), so the earlier orientation cannot be restored.
                    ' RetrieveView does not mark the model as modified.
                    If isDrawing Then
                        ' A drawing view: crop the sheet to the view and its shown dimensions (a check per view, M9f).
                        Dim crop As (MinX As Double, MinY As Double, MaxX As Double, MaxY As Double)? = Nothing
                        Dim shownView = "sheet 1"
                        If view IsNot Nothing Then
                            crop = DrawingViewCrop(m, view, shownView)
                        End If
                        Dim img = DrawingImage(s, m, width, height, tmp, warnings, crop)
                        If savePath IsNot Nothing Then
                            IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(savePath))
                            IO.File.WriteAllBytes(savePath, img.Png)
                        End If
                        Return New ImageResult With {
                            .Model = m.FileName, .View = shownView, .Width = img.Width, .Height = img.Height,
                            .Path = If(savePath Is Nothing, Nothing, _workFolder.ToRelative(savePath)),
                            .Warnings = NullIfEmpty(warnings), .Png = img.Png}
                    End If
                    If viewName IsNot Nothing Then CType(m, IpfcViewOwner).RetrieveView(viewName)
                    w.Repaint()
                    Dim bmp = IO.Path.Combine(tmp, "image.bmp")
                    ' Size is in inches at a DPI: pixels = inches × DPI (checked live; Creo's default is 400 DPI).
                    Dim instr = CType((New CCpfcBitmapImageExportInstructions()).Create(width / 100.0, height / 100.0), IpfcRasterImageExportInstructions)
                    instr.DotsPerInch = CInt(EpfcDotsPerInch.EpfcRASTERDPI_100)
                    instr.ImageDepth = CInt(EpfcRasterDepth.EpfcRASTERDEPTH_24)
                    w.ExportRasterImage(bmp, instr)
                    Dim png = ToPng(bmp, width, height, warnings)
                    If savePath IsNot Nothing Then
                        IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(savePath))
                        IO.File.WriteAllBytes(savePath, png)
                    End If
                    Return New ImageResult With {
                        .Model = m.FileName, .View = If(viewName, "current"), .Width = width, .Height = height,
                        .Path = If(savePath Is Nothing, Nothing, _workFolder.ToRelative(savePath)),
                        .AvailableViews = NullIfEmpty(views), .Warnings = NullIfEmpty(warnings), .Png = png}
                Finally
                    DeleteQuietly(tmp)
                End Try
            End Function, ct, New With {model, view, width, height, path, overwrite})
    End Function

    ''' <summary>
    ''' Image of sheet 1 of a drawing. Window.ExportRasterImage and ExportCurrentRasterImage throw XToolkitGeneralError for
    ''' drawings (BMP, JPEG and TIFF, seen live), so the drawing is exported to PDF and the first page is rendered with
    ''' Windows.Data.Pdf, fitted into width × height with the sheet's aspect ratio.
    ''' </summary>
    ''' <summary>
    ''' The part of the sheet (mm) that shows one drawing view: its outline plus the texts of its shown dimensions,
    ''' with a margin, inside the sheet.
    ''' </summary>
    Private Function DrawingViewCrop(m As IpfcModel, view As String, ByRef label As String) As (MinX As Double, MinY As Double, MaxX As Double, MaxY As Double)
        Dim d = m
        Dim sheets = CType(CObj(d), IpfcSheetOwner)
        Dim sheet = SheetOf(sheets)
        Dim map = SheetMapOf(sheets)
        Dim infos As New List(Of DrawingViewInfo)
        Dim all = CType(CObj(d), IpfcModel2D).List2DViews()
        If all IsNot Nothing Then
            For i = 0 To all.Count - 1
                Dim info = ViewInfo(all.Item(i), "", map)
                If info.Center IsNot Nothing Then infos.Add(info)
            Next
        End If
        Dim name = Core.Names.NameMatch.Find(infos.Select(Function(v) v.Name).ToList(), view)
        If name Is Nothing Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} has no view '{view}'.",
                If(infos.Count = 0, "The drawing has no views: leave view empty for the whole sheet.",
                   $"Use one of: {String.Join(", ", infos.Select(Function(v) v.Name))}; or leave view empty for the whole sheet."))
        End If
        Dim v0 = infos.First(Function(v) v.Name = name)
        Dim minX = v0.Center(0) - v0.Size(0) / 2, maxX = v0.Center(0) + v0.Size(0) / 2
        Dim minY = v0.Center(1) - v0.Size(1) / 2, maxY = v0.Center(1) + v0.Size(1) / 2
        Dim solid = DrawnModel(d)
        If solid IsNot Nothing Then
            For Each x In ShownDimensions(d, solid, map)
                If x.Position Is Nothing OrElse Not String.Equals(x.View, name, StringComparison.OrdinalIgnoreCase) Then Continue For
                minX = Math.Min(minX, x.Position(0) - 6) : maxX = Math.Max(maxX, x.Position(0) + 6)
                minY = Math.Min(minY, x.Position(1) - 4) : maxY = Math.Max(maxY, x.Position(1) + 4)
            Next
        End If
        Const margin = 8.0
        label = name
        Return (Math.Max(0, minX - margin), Math.Max(0, minY - margin), Math.Min(sheet.Width, maxX + margin), Math.Min(sheet.Height, maxY + margin))
    End Function

    Private Function DrawingImage(s As IpfcBaseSession, m As IpfcModel, width As Integer, height As Integer, tmp As String,
                                  warnings As List(Of String),
                                  Optional crop As (MinX As Double, MinY As Double, MaxX As Double, MaxY As Double)? = Nothing) As (Png As Byte(), Width As Integer, Height As Integer)
        Dim pdfName = "sheet.pdf"
        Dim sheetSize = SheetOf(CType(CObj(m), IpfcSheetOwner))
        s.ChangeDirectory(tmp)
        Try
            ' Current sheet only and no PDF viewer (Creo's default may open one for every image).
            m.Export(pdfName, PdfInstructions(allSheets:=False))
        Finally
            s.ChangeDirectory(_workFolder.Root)
        End Try
        Dim pdfPath = IO.Path.Combine(tmp, pdfName)
        If Not IO.File.Exists(pdfPath) Then
            Throw New CreoException(ErrorCode.CreoError, $"Creo wrote no PDF for {m.FileName}.", "Check the drawing in Creo, then retry.")
        End If
        Dim file = Windows.Storage.StorageFile.GetFileFromPathAsync(pdfPath).AsTask().GetAwaiter().GetResult()
        Dim doc = Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file).AsTask().GetAwaiter().GetResult()
        Dim page = doc.GetPage(0)
        Try
            ' The page is the sheet: mm to page units (DIPs) by the sheet width; the page's y runs down.
            Dim srcW = page.Size.Width, srcH = page.Size.Height
            Dim source As Windows.Foundation.Rect? = Nothing
            If crop.HasValue AndAlso sheetSize.Width > 0 Then
                Dim c = crop.Value
                Dim u = page.Size.Width / sheetSize.Width
                source = New Windows.Foundation.Rect(c.MinX * u, (sheetSize.Height - c.MaxY) * u, (c.MaxX - c.MinX) * u, (c.MaxY - c.MinY) * u)
                srcW = CSng(source.Value.Width)
                srcH = CSng(source.Value.Height)
            End If
            Dim k = Math.Min(width / srcW, height / srcH)
            Dim w = Math.Max(1, CInt(Math.Round(srcW * k)))
            Dim h = Math.Max(1, CInt(Math.Round(srcH * k)))
            Dim opts As New Windows.Data.Pdf.PdfPageRenderOptions With {.DestinationWidth = CUInt(w), .DestinationHeight = CUInt(h)}
            If source.HasValue Then opts.SourceRect = source.Value
            Using stream As New Windows.Storage.Streams.InMemoryRandomAccessStream()
                page.RenderToStreamAsync(stream, opts).AsTask().GetAwaiter().GetResult()
                Using net = stream.GetInputStreamAt(0).AsStreamForRead(), ms As New IO.MemoryStream()
                    net.CopyTo(ms)
                    If w <> width OrElse h <> height Then warnings.Add($"The image is {w} × {h} to keep the proportions.")
                    Return (ms.ToArray(), w, h)
                End Using
            End Using
        Finally
            page.Dispose()
        End Try
    End Function

    ''' <summary>Names of the model's saved views (empty when it has none).</summary>
    Private Shared Function SavedViews(m As IpfcModel) As List(Of String)
        Dim result As New List(Of String)
        Dim owner = TryCast(m, IpfcViewOwner)
        If owner Is Nothing Then Return result
        Dim views As CpfcViews = Nothing
        Try
            views = owner.ListViews()
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        If views Is Nothing Then Return result
        For i = 0 To views.Count - 1
            Dim name = TryCast(views.Item(i).Name, String)
            If Not String.IsNullOrWhiteSpace(name) Then result.Add(name)
        Next
        Return result
    End Function

    ''' <summary>Converts Creo's BMP to PNG, scaling to the requested size if Creo made it a little different.</summary>
    Private Shared Function ToPng(bmpPath As String, width As Integer, height As Integer, warnings As List(Of String)) As Byte()
        Using src = New Bitmap(bmpPath)
            Using ms As New IO.MemoryStream()
                If src.Width = width AndAlso src.Height = height Then
                    src.Save(ms, ImageFormat.Png)
                Else
                    Using scaled = New Bitmap(src, width, height)
                        scaled.Save(ms, ImageFormat.Png)
                    End Using
                End If
                Return ms.ToArray()
            End Using
        End Using
    End Function

    ''' <summary>Creo exports only displayed models: show the model in a window if it has none.</summary>
    Private Shared Sub EnsureDisplayed(s As IpfcBaseSession, m As IpfcModel)
        If ModelWindow(s, m) Is Nothing Then ShowAndActivate(s, m)
    End Sub

    ''' <summary>A new empty folder for Creo output, under the work folder's hidden temp folder.</summary>
    Private Function NewTempFolder() As String
        Dim parent = IO.Path.Combine(_workFolder.Root, TempFolderName)
        ' Leftovers whose delete failed (Creo can hold an exported file for a moment) go when the next folder is made.
        If IO.Directory.Exists(parent) Then
            For Each old In IO.Directory.GetDirectories(parent)
                If IO.Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddMinutes(-10) Then DeleteQuietly(old, attempts:=1)
            Next
        End If
        Dim dir = IO.Path.Combine(parent, Guid.NewGuid().ToString("N"))
        IO.Directory.CreateDirectory(dir)
        Return dir
    End Function

    Private Sub DeleteQuietly(dir As String, Optional attempts As Integer = 10)
        For i = 1 To attempts
            Try
                IO.Directory.Delete(dir, recursive:=True)
                Return
            Catch ex As IO.DirectoryNotFoundException
                Return
            Catch ex As Exception When TypeOf ex Is IO.IOException OrElse TypeOf ex Is UnauthorizedAccessException
                If i = attempts Then
                    _log.LogInformation(ex, "Could not delete temp folder {Dir}", dir)
                Else
                    Thread.Sleep(100)
                End If
            End Try
        Next
    End Sub

End Class
