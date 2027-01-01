Imports System.Text.RegularExpressions
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Paths
Imports Microsoft.Extensions.Logging
Imports pfcls

' Change tools: set_dimension, set_parameter, suppress/resume/delete_feature, save_model.
' Every change regenerates; a failed regeneration undoes the change first.
Partial Public NotInheritable Class VbApiBackend

    Private Shared ReadOnly ParamName As New Regex("^[A-Za-z][A-Za-z0-9_]{0,30}$", RegexOptions.Compiled)

    ' ---------------------------------------------------------------- set_dimension

    Public Function SetDimensionAsync(model As String, featureId As Integer?, dimension As String, value As Double, ct As CancellationToken) As Task(Of ChangeResult) Implements Core.ICreoBackend.SetDimensionAsync
        If Double.IsNaN(value) OrElse Double.IsInfinity(value) Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"value {value} is not a number.", "Give the new value in model units, e.g. 25.")
        End If
        Return RunAsync("set_dimension",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim solid = RequireSolid(m, "set_dimension")
                RequireInWorkFolder(m, "set_dimension")
                RequireNoFailures(m, solid, "set_dimension")

                Dim item = FindDimension(solid, dimension)
                Dim owner = DimensionOwner(solid, item.Id)
                Dim ownerItem = If(owner Is Nothing, Nothing, CType(owner, IpfcModelItem))
                If featureId.HasValue AndAlso (ownerItem Is Nothing OrElse ownerItem.Id <> featureId.Value) Then
                    Throw New CreoException(ErrorCode.ReferenceNotFound,
                        $"Dimension {dimension} does not belong to feature {featureId}{If(ownerItem Is Nothing, "", $" (it belongs to {FeatureLabel(owner)})")}.",
                        "Use list_dimensions with feature_id to see that feature's dimensions.")
                End If
                Dim d = CType(item, IpfcBaseDimension)
                Dim symbol = d.Symbol
                If CType(d, IpfcBaseParameter).IsRelationDriven Then
                    Throw New CreoException(ErrorCode.InvalidArgument,
                        $"Dimension {symbol} is driven by a relation; a value set here would be overwritten.",
                        "Change the parameter or dimension that the relation uses instead (get_parameters, list_dimensions).")
                End If
                Dim dimType = CType(d.DimType, EpfcDimensionType)
                If (dimType = EpfcDimensionType.EpfcDIM_DIAMETER OrElse dimType = EpfcDimensionType.EpfcDIM_RADIAL) AndAlso value <= 0 Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{symbol} is a {DimTypeName(dimType)} dimension; {value} is not a valid size.",
                        "Give a positive value.")
                End If

                Dim where = If(owner Is Nothing, "", $" of {FeatureLabel(owner)}")
                Dim old = Math.Round(d.DimValue, 6)
                d.DimValue = value
                Dim regen = RegenerateOrUndo(m, solid,
                    Sub() d.DimValue = old,
                    $"{symbol} is {old} again",
                    $"The value {value} for {symbol}{where} breaks the model. Choose another value, or check list_dimensions for the dimension you meant.")
                Return New ChangeResult With {
                    .Model = m.FileName, .Change = $"{symbol}{where}: {old} -> {value}",
                    .OldValue = old, .NewValue = value, .Regen = regen,
                    .Undo = New UndoCall("set_dimension", New Dictionary(Of String, Object) From {{"model", m.FileName}, {"dimension", symbol}, {"value", old}})}
            End Function, ct, New With {model, featureId, dimension, value})
    End Function

    ''' <summary>A driving dimension by symbol ("d9", any case) or by id ("12").</summary>
    Private Shared Function FindDimension(solid As IpfcSolid, dimension As String) As IpfcModelItem
        Dim wanted = If(dimension, "").Trim()
        If wanted.Length = 0 Then
            Throw New CreoException(ErrorCode.InvalidArgument, "dimension is empty.", "Give a dimension symbol from list_dimensions, e.g. d12.")
        End If
        Dim id As Integer
        Dim byId = Integer.TryParse(wanted, id)
        Dim items = CType(solid, IpfcModelItemOwner).ListItems(CInt(EpfcModelItemType.EpfcITEM_DIMENSION))
        If items IsNot Nothing Then
            For i = 0 To items.Count - 1
                Dim item = items.Item(i)
                If byId AndAlso item.Id = id Then Return item
                If String.Equals(CType(item, IpfcBaseDimension).Symbol, wanted, StringComparison.OrdinalIgnoreCase) Then Return item
            Next
        End If
        Throw New CreoException(ErrorCode.ReferenceNotFound, $"No dimension {wanted} in {CType(solid, IpfcModel).FileName}.",
            "Use list_dimensions to get dimension symbols such as d12. Reference dimensions cannot be set.")
    End Function

    ''' <summary>The feature that owns a dimension (the VB API has no direct accessor).</summary>
    Private Shared Function DimensionOwner(solid As IpfcSolid, dimensionId As Integer) As IpfcFeature
        For Each f In Features(solid, visibleOnly:=False)
            For Each item In SubItems(f, EpfcModelItemType.EpfcITEM_DIMENSION)
                If item.Id = dimensionId Then Return f
            Next
        Next
        Return Nothing
    End Function

    Private Shared Function FeatureLabel(f As IpfcFeature) As String
        Dim item = CType(f, IpfcModelItem)
        Return $"{If(NameOf_(item), FeatureTypeName(f, FeatTypeOf(f)))} (id {item.Id})"
    End Function

    ' ---------------------------------------------------------------- set_parameter

    Public Function SetParameterAsync(model As String, featureId As Integer?, name As String, value As ParameterInput, create As Boolean, ct As CancellationToken) As Task(Of ChangeResult) Implements Core.ICreoBackend.SetParameterAsync
        If String.IsNullOrWhiteSpace(name) Then
            Throw New CreoException(ErrorCode.InvalidArgument, "name is empty.", "Give a parameter name from get_parameters, e.g. DESCRIPTION.")
        End If
        name = name.Trim()
        Return RunAsync("set_parameter",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                RequireInWorkFolder(m, "set_parameter")
                Dim solid = TryCast(m, IpfcSolid)
                If solid IsNot Nothing Then RequireNoFailures(m, solid, "set_parameter")
                Dim owner As IpfcParameterOwner
                If featureId.HasValue Then
                    owner = CType(FeatureById(RequireSolid(m, "set_parameter with feature_id"), featureId.Value), IpfcParameterOwner)
                Else
                    owner = CType(m, IpfcParameterOwner)
                End If

                Dim p As IpfcParameter = Nothing
                Try
                    p = owner.GetParam(name)
                Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
                End Try

                Dim oldValue As Object = Nothing
                Dim converted As Object
                Dim undoAction As Action
                Dim created = False
                If p Is Nothing Then
                    If Not create Then
                        Throw New CreoException(ErrorCode.ReferenceNotFound, $"No parameter {name} in {If(featureId.HasValue, $"feature {featureId}", m.FileName)}.",
                            "Use get_parameters to see the parameters (names are not case-sensitive), or pass create: true to add a new one.")
                    End If
                    If Not ParamName.IsMatch(name) Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"'{name}' is not a valid parameter name.",
                            "Use 1–31 letters, digits or '_', starting with a letter, e.g. PART_NUMBER.")
                    End If
                    converted = value.ConvertTo(value.NewParameterType, name)
                    p = owner.CreateParam(name.ToUpperInvariant(), ToParamValue(converted))
                    created = True
                    Dim newParam = p
                    undoAction = Sub() newParam.Delete()
                Else
                    Dim info = DescribeParameter(p)
                    If info.RelationDriven Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"Parameter {info.Name} is driven by a relation; a value set here would be overwritten.",
                            "Change the parameter that the relation uses instead.")
                    End If
                    converted = value.ConvertTo(info.Type, info.Name)
                    oldValue = info.Value
                    Dim bp = CType(p, IpfcBaseParameter)
                    Dim oldPv = bp.Value
                    bp.Value = ToParamValue(converted)
                    undoAction = Sub() bp.Value = oldPv
                End If
                Dim pname = CType(p, IpfcNamedModelItem).Name

                Dim regen As RegenResult = Nothing
                If solid IsNot Nothing Then
                    regen = RegenerateOrUndo(m, solid, undoAction,
                        If(created, $"{pname} was removed again", $"{pname} is {Shown(oldValue)} again"),
                        $"The value {Shown(converted)} for {pname} breaks the model through a relation. Choose another value.")
                End If
                Dim undo As UndoCall = Nothing
                If Not created Then
                    Dim args As New Dictionary(Of String, Object) From {{"model", m.FileName}, {"name", pname}, {"value", oldValue}}
                    If featureId.HasValue Then args("feature_id") = featureId.Value
                    undo = New UndoCall("set_parameter", args)
                End If
                Return New ChangeResult With {
                    .Model = m.FileName,
                    .Change = If(created, $"created {pname} = {Shown(converted)}", $"{pname}: {Shown(oldValue)} -> {Shown(converted)}"),
                    .OldValue = oldValue, .NewValue = converted, .Regen = regen, .Undo = undo}
            End Function, ct, New With {model, featureId, name, value, create})
    End Function

    Private Shared Function ToParamValue(v As Object) As IpfcParamValue
        Dim f As New CMpfcModelItem()
        If TypeOf v Is String Then Return f.CreateStringParamValue(CStr(v))
        If TypeOf v Is Double Then Return f.CreateDoubleParamValue(CDbl(v))
        If TypeOf v Is Integer Then Return f.CreateIntParamValue(CInt(v))
        If TypeOf v Is Boolean Then Return f.CreateBoolParamValue(CBool(v))
        Throw New ArgumentException($"Unsupported parameter value {v}")
    End Function

    Private Shared Function Shown(v As Object) As String
        If v Is Nothing Then Return "(not set)"
        If TypeOf v Is String Then Return $"""{v}"""
        If TypeOf v Is Boolean Then Return CBool(v).ToString().ToLowerInvariant()
        Return Convert.ToString(v, Globalization.CultureInfo.InvariantCulture)
    End Function

    ' ---------------------------------------------------------------- suppress / resume / delete

    Public Function SuppressFeatureAsync(model As String, featureId As Integer, ct As CancellationToken) As Task(Of ChangeResult) Implements Core.ICreoBackend.SuppressFeatureAsync
        Return FeatureOperation("suppress_feature", model, featureId, ct)
    End Function

    Public Function ResumeFeatureAsync(model As String, featureId As Integer, ct As CancellationToken) As Task(Of ChangeResult) Implements Core.ICreoBackend.ResumeFeatureAsync
        Return FeatureOperation("resume_feature", model, featureId, ct)
    End Function

    Public Function DeleteFeatureAsync(model As String, featureId As Integer, ct As CancellationToken) As Task(Of ChangeResult) Implements Core.ICreoBackend.DeleteFeatureAsync
        Return FeatureOperation("delete_feature", model, featureId, ct)
    End Function

    ''' <summary>
    ''' Suppress / resume / delete through ExecuteFeatureOps. In Creo's default no-resolve mode this throws
    ''' XToolkitBadContext (seen live), reported as NOT_SUPPORTED_BY_BACKEND. Not verified in resolve mode.
    ''' </summary>
    Private Function FeatureOperation(tool As String, model As String, featureId As Integer, ct As CancellationToken) As Task(Of ChangeResult)
        Return RunAsync(tool,
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim solid = RequireSolid(m, tool)
                RequireInWorkFolder(m, tool)
                Dim f = FeatureById(solid, featureId)
                Dim label = FeatureLabel(f)
                Dim suppressed = IsSuppressed(CType(f.Status, EpfcFeatureStatus))
                If tool = "suppress_feature" AndAlso suppressed Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{label} is already suppressed.", "Use resume_feature to bring it back.")
                End If
                If tool = "resume_feature" AndAlso Not suppressed Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{label} is not suppressed.", "Use list_features to see which features are suppressed.")
                End If
                If tool <> "resume_feature" Then RequireNoFailures(m, solid, tool)

                Dim before = FeatureStates(solid)
                Dim ops As New CpfcFeatureOperations()
                Select Case tool
                    Case "suppress_feature" : ops.Append(f.CreateSuppressOp())
                    Case "resume_feature"
                        Dim op = f.CreateResumeOp()
                        op.WithParents = True
                        ops.Append(op)
                    Case Else : ops.Append(f.CreateDeleteOp())
                End Select
                Try
                    solid.ExecuteFeatureOps(ops, (New CCpfcRegenInstructions()).Create(False, Nothing, Nothing))
                Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitBadContext")
                    Throw New CreoException(KnownErrors.FeatureOpsNeedResolveMode(tool), ex)
                End Try
                Dim after = FeatureStates(solid)
                Dim affected = before.Keys.Where(Function(id) Not after.ContainsKey(id) OrElse after(id) <> before(id)).ToList()

                Dim regen = RegenerateChecked(m, solid)
                Dim undo As UndoCall = Nothing
                If tool = "suppress_feature" Then undo = New UndoCall("resume_feature", New Dictionary(Of String, Object) From {{"model", m.FileName}, {"feature_id", featureId}})
                If tool = "resume_feature" Then undo = New UndoCall("suppress_feature", New Dictionary(Of String, Object) From {{"model", m.FileName}, {"feature_id", featureId}})
                Dim verb = If(tool = "suppress_feature", "suppressed", If(tool = "resume_feature", "resumed", "deleted"))
                Return New ChangeResult With {
                    .Model = m.FileName, .Change = $"{verb} {label}" & If(affected.Count > 1, $" and {affected.Count - 1} more feature(s)", ""),
                    .AffectedFeatureIds = affected, .Regen = regen, .Undo = undo,
                    .Warnings = If(tool = "delete_feature", {"A deleted feature cannot be brought back, except by closing the model without saving (close_model with discard_changes) and opening it again."}, Nothing)}
            End Function, ct, New With {model, featureId})
    End Function

    Private Shared Function FeatureStates(solid As IpfcSolid) As Dictionary(Of Integer, Integer)
        Dim result As New Dictionary(Of Integer, Integer)
        For Each f In Features(solid, visibleOnly:=False)
            result(CType(f, IpfcModelItem).Id) = CInt(f.Status)
        Next
        Return result
    End Function

    ' ---------------------------------------------------------------- save_model

    Public Function SaveModelAsync(model As String, name As String, overwrite As Boolean, ct As CancellationToken) As Task(Of SaveResult) Implements Core.ICreoBackend.SaveModelAsync
        Return RunAsync("save_model",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim kind = KindOf(CType(m.Type, EpfcModelType))
                If kind = ModelKind.Other Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"save_model saves parts, assemblies and drawings; {m.FileName} is not one.",
                        "Pass model with the file name of a .prt, .asm or .drw.")
                End If
                ' A model that was never saved (a new drawing from new_drawing_from_template) has no Origin. Creo writes it
                ' into its working directory, which is the work folder root (seen live).
                Dim neverSaved = String.IsNullOrWhiteSpace(m.Origin)
                Dim dir As String
                If neverSaved Then
                    EnsureWorkDirectory(s)
                    dir = _workFolder.Root
                    Dim target = If(name Is Nothing, m.FileName, CreoFiles.ValidateNewName(name, kind) & IO.Path.GetExtension(m.FileName))
                    If CreoFiles.Exists(dir, target) AndAlso Not overwrite Then
                        Throw New CreoException(ErrorCode.FileExists, $"{target} already exists in the work folder.",
                            "Pass name with another name, or overwrite: true if the user agreed (Creo then writes a new version; older versions stay).")
                    End If
                Else
                    RequireInWorkFolder(m, "save_model")
                    dir = ModelDirectory(m)
                    If _workFolder.ToRelative(dir).Split("/"c)(0).Equals("templates", StringComparison.OrdinalIgnoreCase) Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{m.FileName} is in the templates folder; templates are never changed.",
                            "Create a part from it with new_part_from_template and save that one.")
                    End If
                End If
                If kind = ModelKind.Drawing Then RequireNoModifiedDependents(s, m)
                Dim solid = TryCast(m, IpfcSolid)
                If solid IsNot Nothing Then RequireNoFailures(m, solid, "save_model")
                If Not m.CheckIsSaveAllowed(False) Then
                    Throw New CreoException(ErrorCode.CreoError, $"Creo does not allow saving {m.FileName} now.",
                        "Ask the user to check the model in Creo (for example a read-only file or an open dialog).")
                End If

                Dim renamedFrom As String = Nothing
                Dim warnings As New List(Of String)
                Dim ext = IO.Path.GetExtension(m.FileName)
                Dim newBase = If(name Is Nothing, Nothing, CreoFiles.ValidateNewName(name, kind))
                If newBase IsNot Nothing AndAlso Not String.Equals(newBase & ext, m.FileName, StringComparison.OrdinalIgnoreCase) Then
                    Dim newFile = newBase & ext
                    If ModelInSession(s, newFile) Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"A model {newFile} is already open in Creo.",
                            "Choose another name, or close that model first.")
                    End If
                    If CreoFiles.Exists(dir, newFile) AndAlso Not overwrite Then
                        Throw New CreoException(ErrorCode.FileExists, $"{newFile} already exists in {_workFolder.ToRelative(dir)}.",
                            "Choose another name, or pass overwrite: true if the user agreed (Creo then writes a new version; older versions stay).")
                    End If
                    renamedFrom = m.FileName
                    Dim oldBase = IO.Path.GetFileNameWithoutExtension(m.FileName)
                    RenameInSessionOnly(s, m, newBase)
                    Try
                        m.Save()
                    Catch
                        RenameInSessionOnly(s, m, oldBase)
                        Throw
                    End Try
                    warnings.Add($"The model in session is now {m.FileName}; the file {renamedFrom} on disk is unchanged. Open models that use it now refer to {m.FileName}.")
                Else
                    m.Save()
                End If
                Return New SaveResult With {
                    .Model = m.FileName, .Path = _workFolder.ToRelative(m.Origin), .RenamedFrom = renamedFrom, .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {model, name, overwrite})
    End Function

    ''' <summary>
    ''' Saving a drawing also writes every shown model with unsaved changes (seen live: the part got a new version),
    ''' which may be a file outside the work folder. Formats are not written. So refuse while a shown model or one of its
    ''' dependencies (assembly components) has unsaved changes.
    ''' </summary>
    Private Sub RequireNoModifiedDependents(s As IpfcBaseSession, drawing As IpfcModel)
        Dim queue As New Queue(Of IpfcModel)
        Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim shown = CType(CObj(drawing), IpfcModel2D).ListModels()
        If shown IsNot Nothing Then
            For i = 0 To shown.Count - 1
                queue.Enqueue(shown.Item(i))
            Next
        End If
        While queue.Count > 0
            Dim m = queue.Dequeue()
            If m Is Nothing OrElse Not seen.Add(m.FileName) Then Continue While
            Dim kind = KindOf(CType(m.Type, EpfcModelType))
            If kind <> ModelKind.Part AndAlso kind <> ModelKind.Assembly Then Continue While
            If m.IsModified Then
                Dim where = If(ModelDirectory(m) IsNot Nothing AndAlso _workFolder.Contains(ModelDirectory(m)),
                    $"Save {m.FileName} first with save_model, or ask the user whether to discard its changes.",
                    $"{m.FileName} is outside the work folder, so the server never writes it: ask the user to save or discard its changes in Creo first.")
                Throw New CreoException(ErrorCode.InvalidArgument,
                    $"{drawing.FileName} shows {m.FileName}, which has unsaved changes. Saving the drawing would write {m.FileName} too.", where)
            End If
            Dim deps As CpfcDependencies = Nothing
            Try
                deps = m.ListDependencies()
            Catch ex As Exception
                _log.LogDebug(ex, "No dependencies for {Model}", m.FileName)
            End Try
            If deps Is Nothing Then Continue While
            For i = 0 To deps.Count - 1
                Try
                    Dim dep = s.GetModelFromDescr(deps.Item(i).DepModel)
                    If dep IsNot Nothing Then queue.Enqueue(dep)
                Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound") OrElse CreoErrors.IsPfcError(ex, "XModelNotInSession")
                End Try
            Next
        End While
    End Sub

    ''' <summary>
    ''' Renames the model in session only. Creo ignores RenameFilesToo and renames the files on disk too when they are in
    ''' its working directory (seen live), so the working directory points to an empty temp folder while
    ''' Rename runs. Save afterwards writes into the model's own folder.
    ''' </summary>
    Private Sub RenameInSessionOnly(s As IpfcBaseSession, m As IpfcModel, newBase As String)
        Dim previous = s.GetCurrentDirectory()
        Dim temp = NewTempFolder()
        Try
            s.ChangeDirectory(temp)
            m.Rename(newBase, False)
        Finally
            s.ChangeDirectory(previous)
            DeleteQuietly(temp)
        End Try
    End Sub

    Private Shared Function ModelInSession(s As IpfcBaseSession, fileName As String) As Boolean
        Try
            Return s.GetModelFromFileName(fileName) IsNot Nothing
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound") OrElse CreoErrors.IsPfcError(ex, "XModelNotInSession")
            Return False
        End Try
    End Function

    ' ---------------------------------------------------------------- shared

    ''' <summary>Regenerates; returns the result or throws REGEN_FAILED (see RegenerateSolid).</summary>
    Private Function RegenerateChecked(m As IpfcModel, solid As IpfcSolid) As RegenResult
        Dim warnings As New List(Of String)
        Dim sw = Stopwatch.StartNew()
        RegenerateSolid(m, solid, warnings)
        Return New RegenResult With {
            .Model = m.FileName, .Regenerated = True, .FeatureCount = Features(solid, visibleOnly:=True).Count,
            .DurationMs = sw.ElapsedMilliseconds, .Warnings = NullIfEmpty(warnings)}
    End Function

    ''' <summary>
    ''' Regenerates after a change. On REGEN_FAILED, runs undo, regenerates again, and throws REGEN_FAILED saying whether
    ''' the model is back to its state before the change.
    ''' </summary>
    Private Function RegenerateOrUndo(m As IpfcModel, solid As IpfcSolid, undo As Action, undoneText As String, hint As String) As RegenResult
        Try
            Return RegenerateChecked(m, solid)
        Catch ex As CreoException When ex.Error.Code = ErrorCode.RegenFailed
            Dim restored As String
            Try
                undo()
                RegenerateSolid(m, solid, New List(Of String))
                restored = $" The change was undone: {undoneText}, and the model regenerates."
            Catch undoEx As Exception When Not CreoErrors.IsDisconnected(undoEx)
                restored = $" Undoing the change failed too ({undoEx.Message}); the model still has failed features. Use list_features to check it."
            End Try
            Throw New CreoException(ErrorCode.RegenFailed, ex.Error.Message & restored, hint, ex.Error.FeatureId, ex)
        End Try
    End Function

    ''' <summary>A change on a model that already has failed features would report failures it did not cause.</summary>
    Private Shared Sub RequireNoFailures(m As IpfcModel, solid As IpfcSolid, tool As String)
        Dim failed = FailedFeatures(solid)
        If failed.Count = 0 Then Return
        Dim first = failed(0)
        Throw New CreoException(ErrorCode.RegenFailed,
            $"{m.FileName} already has failed features ({String.Join(", ", failed.Take(5).Select(Function(x) $"{If(x.Name, x.Type)} id {x.Id}"))}); {tool} was not run.",
            "Fix the failure first: undo the last change (see its undo field) and call regenerate.", first.Id)
    End Sub

End Class
