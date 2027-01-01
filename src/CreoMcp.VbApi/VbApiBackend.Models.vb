Imports System.IO
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Paths
Imports Microsoft.Extensions.Logging
Imports pfcls

' Model tools: list_open_models, open_model, activate_model, new_part_from_template, close_model.
' Behaviour checked live on Creo 12.4 (M2 probe):
' - OpenFile ignores the descriptor Path; RetrieveModelWithOpts honours it. Origin is the real file path.
' - Copy/CopyAndRetrieve write to Creo's working directory and never overwrite (they add name.prt.N).
' - CreatePart makes an empty mmNs part, so new parts are copies of a template part.
Partial Public NotInheritable Class VbApiBackend

    ' ---------------------------------------------------------------- list_open_models

    Public Function ListOpenModelsAsync(ct As CancellationToken) As Task(Of ModelList) Implements Core.ICreoBackend.ListOpenModelsAsync
        Return RunAsync("list_open_models",
            Function()
                Dim s = Session()
                Dim active = ActiveModel(s)
                Dim list As New List(Of ModelSummary)
                For Each m In SessionModels(s)
                    list.Add(Summarize(s, m, active))
                Next
                Return New ModelList With {.Models = list, .ActiveModel = active?.FileName}
            End Function, ct)
    End Function

    ' ---------------------------------------------------------------- open_model

    Public Function OpenModelAsync(path As String, ct As CancellationToken) As Task(Of ModelResult) Implements Core.ICreoBackend.OpenModelAsync
        Dim full = _workFolder.Resolve(path)
        Dim fileName = CreoFiles.StripVersion(IO.Path.GetFileName(full))
        Dim kind = CreoFiles.KindOf(fileName)
        If Not kind.HasValue Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"'{path}' is not a part, assembly or drawing file.",
                "open_model opens .prt, .asm and .drw files.")
        End If
        Dim dir = IO.Path.GetDirectoryName(full)
        If CreoFiles.FindLatest(dir, fileName) Is Nothing Then
            Throw New CreoException(ErrorCode.ModelNotFound,
                $"No file {fileName} in {_workFolder.ToRelative(dir)} (work folder {_workFolder.Root}).",
                "Check the file name and folder. Paths are relative to the work folder, e.g. parts/bracket.prt.")
        End If

        Return RunAsync("open_model",
            Function()
                Dim s = Session()
                EnsureWorkDirectory(s)
                Dim warnings As New List(Of String)
                Dim m = s.GetModelFromFileName(fileName)
                If m IsNot Nothing Then
                    Dim loadedDir = ModelDirectory(m)
                    If loadedDir IsNot Nothing AndAlso Not SamePath(loadedDir, dir) Then
                        Throw New CreoException(ErrorCode.InvalidArgument,
                            $"Another {fileName} is already open in Creo, from {loadedDir}.",
                            "Creo can hold only one model with a name. Call close_model for it first, then open this file.")
                    End If
                    warnings.Add("The model was already open; it is now active.")
                Else
                    Dim descr = (New CCpfcModelDescriptor()).CreateFromFileName(fileName)
                    descr.Path = dir & IO.Path.DirectorySeparatorChar
                    Dim opts = (New CCpfcRetrieveModelOptions()).Create()
                    opts.AskUserAboutReps = False
                    m = s.RetrieveModelWithOpts(descr, opts)
                    Dim solid = TryCast(m, IpfcSolid)
                    If solid IsNot Nothing AndAlso solid.HasRetrievalErrors() Then
                        warnings.Add("Some features failed or were suppressed when the model was retrieved. Check list_features and regenerate.")
                    End If
                End If
                ShowAndActivate(s, m)
                Return New ModelResult With {.Model = Summarize(s, m, ActiveModel(s)), .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {path})
    End Function

    ' ---------------------------------------------------------------- activate_model

    Public Function ActivateModelAsync(fileName As String, ct As CancellationToken) As Task(Of ModelResult) Implements Core.ICreoBackend.ActivateModelAsync
        Return RunAsync("activate_model",
            Function()
                Dim s = Session()
                Dim m = FindInSession(s, fileName)
                ShowAndActivate(s, m)
                Return New ModelResult With {.Model = Summarize(s, m, ActiveModel(s))}
            End Function, ct, New With {fileName})
    End Function

    ' ---------------------------------------------------------------- new_part_from_template

    Public Function NewPartFromTemplateAsync(name As String, template As String, ct As CancellationToken) As Task(Of ModelResult) Implements Core.ICreoBackend.NewPartFromTemplateAsync
        Return NewFromTemplate("new_part_from_template", ModelKind.Part, name, If(String.IsNullOrWhiteSpace(template), _options.DefaultTemplate, template), ct)
    End Function

    Public Function NewAssemblyFromTemplateAsync(name As String, template As String, ct As CancellationToken) As Task(Of ModelResult) Implements Core.ICreoBackend.NewAssemblyFromTemplateAsync
        Return NewFromTemplate("new_assembly_from_template", ModelKind.Assembly, name, If(String.IsNullOrWhiteSpace(template), _options.DefaultAssemblyTemplate, template), ct)
    End Function

    ''' <summary>Copies a template part or assembly into the work folder root (CopyAndRetrieve) and makes it active.</summary>
    Private Function NewFromTemplate(tool As String, kind As ModelKind, name As String, template As String, ct As CancellationToken) As Task(Of ModelResult)
        Dim ext = CreoFiles.ExtensionOf(kind)
        Dim word = If(kind = ModelKind.Part, "part", "assembly")
        Dim newName = CreoFiles.ValidateNewName(name, kind)
        Dim newFile = newName & ext
        If CreoFiles.Exists(_workFolder.Root, newFile) Then
            Throw New CreoException(ErrorCode.FileExists,
                $"{newFile} already exists in the work folder.",
                $"Choose another name, or open the existing {word} with open_model.")
        End If
        Dim templateName = CreoFiles.ValidateNewName(template, kind, "template")
        Dim templateFile = templateName & ext
        If String.Equals(newName, templateName, StringComparison.OrdinalIgnoreCase) Then
            Throw New CreoException(ErrorCode.InvalidArgument,
                $"The new {word} cannot have the same name as its template ({templateName}).", "Choose another name.")
        End If
        Dim templateDir = FindTemplateDirectory(templateFile)

        Return RunAsync(tool,
            Function()
                Dim s = Session()
                EnsureWorkDirectory(s)
                If s.GetModelFromFileName(newFile) IsNot Nothing Then
                    Throw New CreoException(ErrorCode.FileExists,
                        $"A model named {newFile} is already open in Creo.",
                        "Choose another name, or use activate_model to work on the open one.")
                End If

                Dim templateModel = s.GetModelFromFileName(templateFile)
                Dim templateWasOpen = templateModel IsNot Nothing
                If templateWasOpen Then
                    ' Only use an open model as template if it is the template file itself, not a same-named model
                    ' from another folder (it could have the user's unsaved changes).
                    Dim openDir = ModelDirectory(templateModel)
                    If openDir Is Nothing OrElse Not SamePath(openDir, templateDir) Then
                        Throw New CreoException(ErrorCode.InvalidArgument,
                            $"A model named {templateFile} is open in Creo but is not the template from {templateDir}.",
                            "Close that model first (close_model), or choose another template.")
                    End If
                Else
                    Dim descr = (New CCpfcModelDescriptor()).CreateFromFileName(templateFile)
                    descr.Path = templateDir & IO.Path.DirectorySeparatorChar
                    Dim opts = (New CCpfcRetrieveModelOptions()).Create()
                    opts.AskUserAboutReps = False
                    templateModel = s.RetrieveModelWithOpts(descr, opts)
                End If

                Dim m As IpfcModel
                Try
                    ' Writes newName.prt(.N) to the working directory (= work folder) and loads it.
                    m = templateModel.CopyAndRetrieve(newName, Nothing)
                Finally
                    If Not templateWasOpen Then
                        Try
                            templateModel.Erase()
                        Catch ex As Exception
                            _log.LogInformation(ex, "Could not erase template {Template} from session", templateFile)
                        End Try
                    End If
                End Try
                ShowAndActivate(s, m)
                Return New ModelResult With {
                    .Model = Summarize(s, m, ActiveModel(s)),
                    .Warnings = {$"Created from template {templateFile}. The new file was written to the work folder; use save_model to save further changes."}}
            End Function, ct, New With {name, template})
    End Function

    ''' <summary>Finds the folder holding a template part: work folder "templates", then the configured template folders.</summary>
    Private Function FindTemplateDirectory(templateFile As String) As String
        Dim search = _options.TemplateSearchPath(_workFolder.Root)
        For Each folder In search
            If CreoFiles.Exists(folder, templateFile) Then Return folder
        Next
        Dim available = search.Where(AddressOf Directory.Exists).
            SelectMany(Function(d) Directory.EnumerateFiles(d, "*" & IO.Path.GetExtension(templateFile) & "*")).
            Select(Function(f) IO.Path.GetFileNameWithoutExtension(CreoFiles.StripVersion(IO.Path.GetFileName(f)))).
            Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Function(n) n).Take(40).ToList()
        Throw New CreoException(ErrorCode.InvalidArgument,
            $"Template {templateFile} was not found.",
            If(available.Count = 0, $"No {IO.Path.GetExtension(templateFile)} templates are configured.", "Available templates: " & String.Join(", ", available) & "."))
    End Function

    ' ---------------------------------------------------------------- close_model

    Public Function CloseModelAsync(fileName As String, discardChanges As Boolean, ct As CancellationToken) As Task(Of CloseResult) Implements Core.ICreoBackend.CloseModelAsync
        Return RunAsync("close_model",
            Function()
                Dim s = Session()
                Dim m = FindInSession(s, fileName)
                Dim modified = m.IsModified
                If modified Then
                    If Not discardChanges Then
                        Throw New CreoException(ErrorCode.InvalidArgument,
                            $"{m.FileName} has unsaved changes.",
                            "Call save_model first, or call close_model with discard_changes: true to lose the changes.")
                    End If
                    ' Never-saved models (no Origin) may be the user's unsaved work: treat them as outside the work folder,
                    ' unless this server created them (new_drawing_from_template), so its undo call works.
                    Dim modelDir = ModelDirectory(m)
                    Dim ours = modelDir Is Nothing AndAlso _createdUnsaved.Contains(m.FileName)
                    If Not ours AndAlso (modelDir Is Nothing OrElse Not _workFolder.Contains(modelDir)) Then
                        Throw New CreoException(ErrorCode.InvalidArgument,
                            $"{m.FileName} has unsaved changes and is not a file in the work folder.",
                            "The server does not discard changes to the user's own models. Ask the user to save or close it in Creo.")
                    End If
                End If

                Dim closedName = m.FileName
                Dim inWork = ModelDirectory(m) IsNot Nothing AndAlso _workFolder.Contains(ModelDirectory(m))
                Dim w = ModelWindow(s, m)
                ' Drawings: Erase only. Closing a drawing window whose views were made through the API and then opening
                ' another drawing window crashed Creo three times (access violation in its UI thread);
                ' Erase alone on a displayed drawing did not.
                If w IsNot Nothing AndAlso KindOf(CType(m.Type, EpfcModelType)) = ModelKind.Drawing Then w = Nothing
                If w IsNot Nothing Then
                    ' Creo ignores Close (and then Erase) on the current window: make another window current first.
                    LeaveWindow(s, w)
                    w.Close()
                End If
                Try
                    m.Erase()
                Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitInUse") OrElse CreoErrors.IsPfcError(ex, "XToolkitCantModify")
                    Throw New CreoException(ErrorCode.CreoError,
                        $"{closedName} is used by another open model (for example an assembly).",
                        "Close the model that uses it first.", Nothing, ex)
                End Try
                ' Erase returns without error when it leaves the model in session. EraseWithDependencies removed such a
                ' model live; use it only for work-folder models.
                If ModelInSession(s, closedName) AndAlso inWork Then
                    Try
                        m.EraseWithDependencies()
                    Catch ex As Exception When CreoErrors.IsPfcError(ex, "XModelNotInSession")
                    End Try
                End If
                If ModelInSession(s, closedName) Then
                    Throw New CreoException(ErrorCode.CreoError, $"Creo kept {closedName} in session after closing it.",
                        "Ask the user to close it in Creo (File > Close, then File > Manage Session > Erase Not Displayed).")
                End If
                Return New CloseResult With {.FileName = closedName, .DiscardedChanges = modified}
            End Function, ct, New With {fileName, discardChanges})
    End Function

    ' ---------------------------------------------------------------- helpers (worker thread only)

    Private Shared Function SessionModels(s As IpfcBaseSession) As List(Of IpfcModel)
        Dim result As New List(Of IpfcModel)
        Try
            Dim models = s.ListModels()
            If models Is Nothing Then Return result
            For i = 0 To models.Count - 1
                result.Add(models.Item(i))
            Next
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            ' empty session
        End Try
        Return result
    End Function

    ''' <summary>The model in the active window, or Nothing.</summary>
    Private Shared Function ActiveModel(s As IpfcBaseSession) As IpfcModel
        Try
            Return s.CurrentModel
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitBadContext") OrElse CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return Nothing
        End Try
    End Function

    ''' <summary>
    ''' Finds a model in session by file name ("piston.prt"). A name without extension is accepted when it
    ''' matches exactly one model.
    ''' </summary>
    Private Function FindInSession(s As IpfcBaseSession, fileName As String) As IpfcModel
        If String.IsNullOrWhiteSpace(fileName) Then
            Throw New CreoException(ErrorCode.InvalidArgument, "name is empty.", "Give the model's file name, e.g. piston.prt (see list_open_models).")
        End If
        Dim wanted = IO.Path.GetFileName(CreoFiles.StripVersion(fileName.Trim()))
        If CreoFiles.KindOf(wanted).HasValue Then
            Dim m = s.GetModelFromFileName(wanted)
            If m IsNot Nothing Then Return m
        Else
            Dim matches = SessionModels(s).Where(Function(x) String.Equals(x.InstanceName, wanted, StringComparison.OrdinalIgnoreCase)).ToList()
            If matches.Count = 1 Then Return matches(0)
            If matches.Count > 1 Then
                Throw New CreoException(ErrorCode.InvalidArgument,
                    $"'{fileName}' matches several open models: {String.Join(", ", matches.Select(Function(x) x.FileName))}.",
                    "Give the file name with extension, e.g. piston.prt.")
            End If
        End If
        Throw New CreoException(ErrorCode.ModelNotFound,
            $"No model {fileName} is open in Creo.",
            "Use list_open_models to see open models, or open_model to open a file from the work folder.")
    End Function

    ''' <summary>If w is Creo's current window, makes another window current (the first one in Creo's list).</summary>
    Private Shared Sub LeaveWindow(s As IpfcBaseSession, w As IpfcWindow)
        Dim current = s.CurrentWindow
        If current Is Nothing OrElse current.GetId() <> w.GetId() Then Return
        Dim windows = s.ListWindows()
        If windows Is Nothing Then Return
        For i = 0 To windows.Count - 1
            If windows.Item(i).GetId() <> w.GetId() Then
                s.CurrentWindow = windows.Item(i)
                Return
            End If
        Next
    End Sub

    Private Shared Function ModelWindow(s As IpfcBaseSession, m As IpfcModel) As IpfcWindow
        Try
            Return s.GetModelWindow(m)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return Nothing
        End Try
    End Function

    ''' <summary>
    ''' Shows the model in a window (creating one if needed) and makes it Creo's current model. Window.Activate only
    ''' brings the window forward; the current model follows BaseSession.CurrentWindow (seen live).
    ''' </summary>
    Private Shared Sub ShowAndActivate(s As IpfcBaseSession, m As IpfcModel)
        Dim w = ModelWindow(s, m)
        If w Is Nothing Then
            w = s.CreateModelWindow(m)
            m.Display()
        End If
        w.Activate()
        s.CurrentWindow = w
    End Sub

    ''' <summary>Folder of the model's file (from Origin, which may end in a version like ".prt.3"), or Nothing if never saved.</summary>
    Private Shared Function ModelDirectory(m As IpfcModel) As String
        Dim origin = m.Origin
        If String.IsNullOrWhiteSpace(origin) Then Return Nothing
        Return IO.Path.GetDirectoryName(origin)
    End Function

    Private Shared Function SamePath(a As String, b As String) As Boolean
        Return String.Equals(IO.Path.TrimEndingDirectorySeparator(IO.Path.GetFullPath(a)),
                             IO.Path.TrimEndingDirectorySeparator(IO.Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase)
    End Function

    Private Function Summarize(s As IpfcBaseSession, m As IpfcModel, active As IpfcModel) As ModelSummary
        Dim dir = ModelDirectory(m)
        Dim inWork = dir IsNot Nothing AndAlso _workFolder.Contains(dir)
        Dim shownPath As String = Nothing
        If dir IsNot Nothing Then
            Dim full = IO.Path.Combine(dir, m.FileName)
            shownPath = If(inWork, _workFolder.ToRelative(full), full)
        End If
        Return New ModelSummary With {
            .FileName = m.FileName,
            .Name = m.InstanceName,
            .Type = KindOf(CType(m.Type, EpfcModelType)), ' interop types this property as Integer
            .Path = shownPath,
            .InWorkFolder = inWork,
            .IsModified = m.IsModified,
            .Displayed = ModelWindow(s, m) IsNot Nothing,
            .Active = active IsNot Nothing AndAlso String.Equals(active.FileName, m.FileName, StringComparison.OrdinalIgnoreCase),
            .Units = UnitsOf(m)}
    End Function

    Private Shared Function KindOf(t As EpfcModelType) As ModelKind
        Select Case t
            Case EpfcModelType.EpfcMDL_PART : Return ModelKind.Part
            Case EpfcModelType.EpfcMDL_ASSEMBLY : Return ModelKind.Assembly
            Case EpfcModelType.EpfcMDL_DRAWING : Return ModelKind.Drawing
            Case Else : Return ModelKind.Other
        End Select
    End Function

    Private Function UnitsOf(m As IpfcModel) As String
        Dim solid = TryCast(m, IpfcSolid)
        If solid Is Nothing Then Return Nothing
        Try
            Return solid.GetPrincipalUnits().Name
        Catch ex As Exception
            _log.LogDebug(ex, "No units for {Model}", m.FileName)
            Return Nothing
        End Try
    End Function

    Private Shared Function NullIfEmpty(list As List(Of String)) As IReadOnlyList(Of String)
        If list.Count = 0 Then Return Nothing
        Return list
    End Function

End Class
