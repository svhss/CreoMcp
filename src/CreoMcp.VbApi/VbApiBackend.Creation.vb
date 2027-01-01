Imports System.Diagnostics
Imports System.IO
Imports CreoMcp.Core
Imports CreoMcp.Core.Assembly
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Mapkeys
Imports CreoMcp.Core.Paths
Imports CreoMcp.Core.References
Imports CreoMcp.Core.Udf
Imports Microsoft.Extensions.Logging
Imports pfcls

' Fallback creation tools: list_udfs, place_udf, new_assembly_from_template (in Models), assemble_component,
' interference_check, run_mapkey.
Partial Public NotInheritable Class VbApiBackend

    ' ---------------------------------------------------------------- references

    ''' <summary>A resolved reference string: the item, the model that owns it and the component path (Nothing at the top).</summary>
    Private NotInheritable Class ResolvedRef
        Public Property Item As IpfcModelItem
        Public Property Owner As IpfcSolid
        Public Property Path As IpfcComponentPath
        ''' <summary>surface, datum_plane, axis, edge, csys or point.</summary>
        Public Property Kind As String
        Public Property IsPlanar As Boolean
        Public Property Text As String
    End Class

    ''' <summary>
    ''' Resolves datum:NAME, csys:NAME, geom:surface|edge|axis:ID in root, or in a placed component of root with comp:ID/...
    ''' Throws REFERENCE_NOT_FOUND with the fix.
    ''' </summary>
    Private Function ResolveReference(root As IpfcSolid, text As String, argumentName As String) As ResolvedRef
        Dim r = ReferenceString.Parse(text, argumentName)
        Dim owner = root
        Dim path As IpfcComponentPath = Nothing
        If r.InComponent Then
            Dim asm = TryCast(root, IpfcAssembly)
            If asm Is Nothing Then
                Throw New CreoException(ErrorCode.InvalidArgument, $"{argumentName} '{text}' names a component, but {CType(root, IpfcModel).FileName} is not an assembly.",
                    "Leave out the comp:ID/ prefix.")
            End If
            Dim ids As New Cintseq()
            For Each id In r.ComponentPath
                ids.Append(id)
            Next
            Try
                path = (New CMpfcAssembly()).CreateComponentPath(asm, ids)
                owner = path.Leaf
            Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                Throw New CreoException(ErrorCode.ReferenceNotFound, $"{argumentName} '{text}': no placed component with id(s) {String.Join("/", r.ComponentPath)} in {CType(root, IpfcModel).FileName}.",
                    "Use list_features on the assembly: the COMPONENT feature ids are the comp ids.", Nothing, ex)
            End Try
        End If
        Dim found = FindReferenceItem(owner, r)
        If found Is Nothing Then
            Dim ownerName = CType(owner, IpfcModel).FileName
            Throw New CreoException(ErrorCode.ReferenceNotFound, $"{argumentName} '{text}' was not found in {ownerName}.",
                $"Use list_references with model {ownerName} and copy a ref from its output; never guess names or ids.")
        End If
        found.Owner = owner
        found.Path = path
        found.Text = text
        Return found
    End Function

    Private Function FindReferenceItem(owner As IpfcSolid, r As ReferenceString) As ResolvedRef
        Dim items = CType(owner, IpfcModelItemOwner)
        Select Case r.Kind
            Case ReferenceKind.Datum
                ' Datum planes first (by item or feature name, like list_references), then axes, then points.
                For Each f In Features(owner, visibleOnly:=True)
                    If FeatTypeOf(f) <> EpfcFeatureType.EpfcFEATTYPE_DATUM_PLANE Then Continue For
                    If CType(f.Status, EpfcFeatureStatus) <> EpfcFeatureStatus.EpfcFEAT_ACTIVE Then Continue For
                    For Each item In SubItems(f, EpfcModelItemType.EpfcITEM_SURFACE)
                        Dim name = If(NameOf_(item), NameOf_(CType(f, IpfcModelItem)))
                        If String.Equals(name, r.Name, StringComparison.OrdinalIgnoreCase) Then
                            Return New ResolvedRef With {.Item = item, .Kind = "datum_plane", .IsPlanar = True}
                        End If
                    Next
                Next
                For Each item In ModelItems(items, EpfcModelItemType.EpfcITEM_AXIS, New List(Of String))
                    If String.Equals(If(NameOf_(item), $"AXIS_{item.Id}"), r.Name, StringComparison.OrdinalIgnoreCase) Then Return New ResolvedRef With {.Item = item, .Kind = "axis"}
                Next
                For Each item In ModelItems(items, EpfcModelItemType.EpfcITEM_POINT, New List(Of String))
                    If String.Equals(If(NameOf_(item), $"PNT_{item.Id}"), r.Name, StringComparison.OrdinalIgnoreCase) Then Return New ResolvedRef With {.Item = item, .Kind = "point"}
                Next
            Case ReferenceKind.Csys
                For Each item In ModelItems(items, EpfcModelItemType.EpfcITEM_COORD_SYS, New List(Of String))
                    If String.Equals(If(NameOf_(item), $"CSYS_{item.Id}"), r.Name, StringComparison.OrdinalIgnoreCase) Then Return New ResolvedRef With {.Item = item, .Kind = "csys"}
                Next
            Case ReferenceKind.Surface
                Dim item = ItemById(items, EpfcModelItemType.EpfcITEM_SURFACE, r.Id.Value)
                If item IsNot Nothing Then
                    Dim srf = CType(item, IpfcSurface)
                    Dim isDatum = False
                    Try
                        Dim ft = FeatTypeOf(srf.GetFeature())
                        isDatum = ft.HasValue AndAlso ft.Value = EpfcFeatureType.EpfcFEATTYPE_DATUM_PLANE
                    Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                    End Try
                    Return New ResolvedRef With {.Item = item, .Kind = If(isDatum, "datum_plane", "surface"),
                        .IsPlanar = CType(srf.GetSurfaceType(), EpfcSurfaceType) = EpfcSurfaceType.EpfcSURFACE_PLANE}
                End If
            Case ReferenceKind.Edge
                Dim item = ItemById(items, EpfcModelItemType.EpfcITEM_EDGE, r.Id.Value)
                If item IsNot Nothing Then Return New ResolvedRef With {.Item = item, .Kind = "edge"}
            Case ReferenceKind.Axis
                Dim item = ItemById(items, EpfcModelItemType.EpfcITEM_AXIS, r.Id.Value)
                If item IsNot Nothing Then Return New ResolvedRef With {.Item = item, .Kind = "axis"}
        End Select
        Return Nothing
    End Function

    Private Shared Function ItemById(owner As IpfcModelItemOwner, itemType As EpfcModelItemType, id As Integer) As IpfcModelItem
        Try
            Return owner.GetItemById(CInt(itemType), id)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound") OrElse CreoErrors.IsPfcError(ex, "XToolkitNotExist") OrElse CreoErrors.IsPfcError(ex, "XToolkitBadInputs")
            Return Nothing
        End Try
    End Function

    ''' <summary>Checks a resolved reference against the kind a UDF prompt expects (null = any).</summary>
    Private Shared Sub RequireKind(r As ResolvedRef, expected As String, what As String)
        If expected Is Nothing Then Return
        Dim ok As Boolean
        Select Case expected
            Case "surface" : ok = r.Kind = "surface" OrElse r.Kind = "datum_plane"
            Case "plane" : ok = r.Kind = "datum_plane" OrElse (r.Kind = "surface" AndAlso r.IsPlanar)
            Case Else : ok = r.Kind = expected
        End Select
        If Not ok Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"{what}: '{r.Text}' is a {r.Kind.Replace("_", " ")}, but a {expected.Replace("_", " ")} is expected.",
                "Pick a reference of that kind from list_references.")
        End If
    End Sub

    Private Shared Function Selection(r As ResolvedRef, path As IpfcComponentPath) As IpfcSelection
        Return (New CMpfcSelect()).CreateModelItemSelection(r.Item, path)
    End Function

    ' ---------------------------------------------------------------- list_udfs / place_udf

    Private Function Udfs() As UdfLibrary
        Return New UdfLibrary(Path.Combine(_workFolder.Root, UdfLibrary.FolderName))
    End Function

    Public Function ListUdfsAsync(ct As CancellationToken) As Task(Of UdfList) Implements ICreoBackend.ListUdfsAsync
        ' Reads only the work folder; no Creo call.
        Dim library = Udfs()
        Dim listed = library.List()
        Return Task.FromResult(New UdfList With {.Folder = UdfLibrary.FolderName, .Udfs = listed.Udfs, .Warnings = NullIfEmpty(listed.Warnings)})
    End Function

    Public Function PlaceUdfAsync(model As String, input As PlaceUdfInput, ct As CancellationToken) As Task(Of PlaceUdfResult) Implements ICreoBackend.PlaceUdfAsync
        Dim plan = Udfs().Plan(input)
        Return RunAsync("place_udf",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim solid = RequireSolid(m, "place_udf")
                RequireInWorkFolder(m, "place_udf")
                RequireNoFailures(m, solid, "place_udf")

                ' Resolve every reference before Creo is asked, so a typo never reaches CreateUDFGroup (which would prompt).
                Dim refs As New CpfcUDFReferences()
                Dim i = 0
                For Each entry In plan.References
                    Dim r = ResolveReference(solid, entry.Reference, $"references[""{entry.Prompt}""]")
                    RequireKind(r, entry.Type, $"references[""{entry.Prompt}""]")
                    Dim u = (New CCpfcUDFReference()).Create(entry.Prompt, Selection(r, r.Path))
                    If r.Path IsNot Nothing Then u.IsExternal = True
                    refs.Set(i, u)
                    i += 1
                Next

                Dim instr = (New CCpfcUDFCustomCreateInstructions()).Create(plan.Udf.Name)
                CType(CObj(instr), IpfcUDFGroupCreateInstructions).TurnOffFixModelUI = True ' base interface: cast through Object
                instr.DimDisplayType = EpfcUDFDimensionDisplayType.EpfcUDFDISPLAY_NORMAL
                instr.References = refs
                Select Case plan.Scale
                    Case UdfScaleMode.SameDims : instr.ScaleType = EpfcUDFScaleType.EpfcUDFSCALE_SAME_DIMS
                    Case UdfScaleMode.SameSize : instr.ScaleType = EpfcUDFScaleType.EpfcUDFSCALE_SAME_SIZE
                    Case Else
                        instr.ScaleType = EpfcUDFScaleType.EpfcUDFSCALE_CUSTOM
                        instr.Scale = plan.ScaleFactor.Value
                End Select
                If plan.VariantDimensions.Count > 0 Then
                    Dim vals As New CpfcUDFVariantValues()
                    For k = 0 To plan.VariantDimensions.Count - 1
                        vals.Set(k, (New CCpfcUDFVariantDimension()).Create(plan.VariantDimensions(k).Name, plan.VariantDimensions(k).Value))
                    Next
                    instr.VariantValues = vals
                End If
                If plan.Quadrant IsNot Nothing Then
                    Dim p As New CpfcPoint3D()
                    For k = 0 To 2
                        p.Set(k, plan.Quadrant(k))
                    Next
                    Dim q As New CpfcPoint3Ds()
                    q.Set(0, p)
                    instr.Quadrants = q
                End If

                ' Undo information: the feature ids before.
                Dim before = New HashSet(Of Integer)(Features(solid, visibleOnly:=False).Select(Function(f) CType(f, IpfcModelItem).Id))
                Dim group As IpfcFeatureGroup = Nothing
                ' CreateUDFGroup takes a name of at most 32 characters and finds the .gph in Creo's working directory
                ' (a path is refused, seen live), so the working directory is the udf folder for this call only.
                s.ChangeDirectory(Path.GetDirectoryName(plan.GphPath))
                Try
                    group = solid.CreateUDFGroup(CType(CObj(instr), IpfcUDFGroupCreateInstructions))
                Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                    Dim leftOver = Features(solid, visibleOnly:=False).Select(Function(f) CType(f, IpfcModelItem).Id).Where(Function(id) Not before.Contains(id)).ToList()
                    Throw New CreoException(ErrorCode.CreoError,
                        $"Creo could not place UDF {plan.Udf.Name} in {m.FileName} ({If(CreoErrors.PfcErrorName(ex), ex.Message)})." &
                        If(leftOver.Count > 0, $" Features {String.Join(", ", leftOver)} were created anyway.", ""),
                        "Check that each reference is the kind its prompt expects (list_udfs) and lies where the UDF can use it, then try again.", Nothing, ex)
                Finally
                    s.ChangeDirectory(_workFolder.Root)
                End Try

                Dim created As New List(Of IpfcFeature)
                Dim members = group.ListMembers()
                If members IsNot Nothing Then
                    For k = 0 To members.Count - 1
                        created.Add(members.Item(k))
                    Next
                End If
                If created.Count = 0 Then
                    created = Features(solid, visibleOnly:=False).Where(Function(f) Not before.Contains(CType(f, IpfcModelItem).Id)).ToList()
                End If
                If created.Count = 0 Then
                    Throw New CreoException(ErrorCode.CreoError, $"Creo reported UDF {plan.Udf.Name} as placed, but no new features are in {m.FileName}.",
                        "Check the model with list_features; tell the user if the UDF needs input in Creo.")
                End If
                Dim groupId = CType(created(0), IpfcModelItem).Id
                Dim createdIds = created.Select(Function(f) CType(f, IpfcModelItem).Id).ToList()

                Dim regen As RegenResult
                Try
                    regen = RegenerateChecked(m, solid)
                Catch ex As CreoException When ex.Error.Code = ErrorCode.RegenFailed
                    Throw New CreoException(ErrorCode.RegenFailed,
                        ex.Error.Message & $" The UDF's features ({String.Join(", ", createdIds)}) stay in the model: the VB API cannot delete them in no-resolve mode.",
                        "Tell the user. To remove them, close the model with close_model and discard_changes: true (after the user agrees) and open it again; then place the UDF with other references.",
                        ex.Error.FeatureId, ex)
                End Try

                Dim feats = created.Select(Function(f) DescribeFeature(f)).ToList()
                Dim dims As New List(Of DimensionInfo)
                For Each f In created
                    Dim fi = CType(f, IpfcModelItem)
                    For Each item In SubItems(f, EpfcModelItemType.EpfcITEM_DIMENSION)
                        Dim d = CType(item, IpfcBaseDimension)
                        dims.Add(New DimensionInfo With {
                            .Id = item.Id, .Symbol = d.Symbol, .Value = Math.Round(d.DimValue, 6),
                            .Type = DimTypeName(CType(d.DimType, EpfcDimensionType)), .FeatureId = fi.Id, .FeatureName = NameOf_(fi),
                            .RelationDriven = CType(d, IpfcBaseParameter).IsRelationDriven})
                    Next
                Next
                Dim warnings As New List(Of String) From {
                    "delete_feature on the group is the undo, but it needs Creo's resolve mode; without it, close the model with discard_changes (after the user agrees) and open it again."}
                Return New PlaceUdfResult With {
                    .Model = m.FileName, .Udf = plan.Udf.Name, .GroupId = groupId, .Features = feats, .Dimensions = dims, .Regen = regen,
                    .Undo = New UndoCall("delete_feature", New Dictionary(Of String, Object) From {{"model", m.FileName}, {"feature_id", groupId}}),
                    .Warnings = warnings}
            End Function, ct, New With {model, input.Udf, input.References, input.VariantDimensions, input.Scale, input.Quadrant})
    End Function

    ' ---------------------------------------------------------------- assemble_component

    Public Function AssembleComponentAsync(assembly As String, component As String, constraints As IReadOnlyList(Of ConstraintInput), ct As CancellationToken) As Task(Of AssembleResult) Implements ICreoBackend.AssembleComponentAsync
        Dim types = ConstraintTypes.Check(constraints)
        Dim full = _workFolder.Resolve(component, "component")
        Dim dir = Path.GetDirectoryName(full)
        Dim fileName = CreoFiles.StripVersion(Path.GetFileName(full)).ToLowerInvariant()
        Dim kind = CreoFiles.KindOf(fileName)
        If kind <> ModelKind.Part AndAlso kind <> ModelKind.Assembly Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"component '{component}' is not a part or assembly file.", "Give a .prt or .asm path relative to the work folder, e.g. parts/plate.prt.")
        End If
        If Not CreoFiles.Exists(dir, fileName) Then
            Throw New CreoException(ErrorCode.ModelNotFound, $"No file {fileName} in {_workFolder.ToRelative(dir)}.", "Give a path relative to the work folder; list the folder with the user if unsure.")
        End If

        Return RunAsync("assemble_component",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, assembly)
                Dim asm = TryCast(m, IpfcAssembly)
                If asm Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"assemble_component needs an assembly; {m.FileName} is not one.",
                        "Pass assembly with the file name of an open .asm, or create one with new_assembly_from_template.")
                End If
                Dim asmSolid = CType(m, IpfcSolid)
                RequireInWorkFolder(m, "assemble_component")
                RequireNoFailures(m, asmSolid, "assemble_component")
                If String.Equals(m.FileName, fileName, StringComparison.OrdinalIgnoreCase) Then
                    Throw New CreoException(ErrorCode.InvalidArgument, "An assembly cannot contain itself.", "Give another component.")
                End If

                ' The component: the open model if it is this file, else retrieved from the work folder.
                Dim comp = s.GetModelFromFileName(fileName)
                Dim retrieved = False
                If comp IsNot Nothing Then
                    Dim openDir = ModelDirectory(comp)
                    If openDir Is Nothing OrElse Not SamePath(openDir, dir) Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"A model named {fileName} is open in Creo but is not the file in {_workFolder.ToRelative(dir)}.",
                            "Close that model first (close_model), or give the path of the open one.")
                    End If
                Else
                    Dim descr = (New CCpfcModelDescriptor()).CreateFromFileName(fileName)
                    descr.Path = dir & Path.DirectorySeparatorChar
                    Dim opts = (New CCpfcRetrieveModelOptions()).Create()
                    opts.AskUserAboutReps = False
                    comp = s.RetrieveModelWithOpts(descr, opts)
                    retrieved = True
                End If
                Dim compSolid = CType(comp, IpfcSolid)

                ' Resolve all references before the component is added: a failed component cannot be deleted again
                ' in no-resolve mode.
                Dim rootPath = (New CMpfcAssembly()).CreateComponentPath(asm, New Cintseq())
                Dim cons As New CpfcComponentConstraints()
                Try
                    For k = 0 To types.Count - 1
                        Dim c = constraints(k)
                        Dim t = types(k)
                        Dim pfcType = CType([Enum].Parse(GetType(EpfcComponentConstraintType), t.PfcName), EpfcComponentConstraintType)
                        Dim cc = (New CCpfcComponentConstraint()).Create(pfcType)
                        If t.NeedsReferences Then
                            Dim ar = ResolveReference(asmSolid, c.AssemblyRef, $"constraints[{k}].assembly_ref")
                            Dim cr = ResolveReference(compSolid, c.ComponentRef, $"constraints[{k}].component_ref")
                            ' The assembly side needs a component path even for the assembly's own geometry (PTC example).
                            cc.AssemblyReference = Selection(ar, If(ar.Path, rootPath))
                            cc.ComponentReference = Selection(cr, Nothing)
                        End If
                        If c.Offset.HasValue Then cc.Offset = c.Offset.Value
                        cons.Insert(cons.Count, cc)
                    Next
                Catch ex As Exception
                    If retrieved Then EraseQuietly(comp)
                    Throw
                End Try

                Dim feat = CType(asm.AssembleComponent(compSolid, Nothing), IpfcComponentFeat)
                Dim compId = CType(feat, IpfcModelItem).Id
                Try
                    feat.SetConstraints(cons, Nothing)
                Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                    Throw New CreoException(ErrorCode.CreoError,
                        $"Creo refused the constraints for {fileName} ({If(CreoErrors.PfcErrorName(ex), ex.Message)}). The component (id {compId}) stays in {m.FileName}, packaged without constraints.",
                        "Check that each pair of references fits its constraint type (planes for mate/align, cylinders or axes for insert/align, csys for csys). " &
                        "To remove the component, close the assembly with close_model and discard_changes: true (after the user agrees).", compId, ex)
                End Try
                Dim regen As RegenResult
                Try
                    regen = RegenerateChecked(m, asmSolid)
                Catch ex As CreoException When ex.Error.Code = ErrorCode.RegenFailed
                    Throw New CreoException(ErrorCode.RegenFailed,
                        ex.Error.Message & $" The component {fileName} (id {compId}) stays in the assembly: the VB API cannot delete it in no-resolve mode.",
                        "Tell the user. To remove it, close the assembly with close_model and discard_changes: true (after the user agrees) and open it again.",
                        If(ex.Error.FeatureId, compId), ex)
                End Try

                Dim warnings As New List(Of String)
                Dim fully = Not feat.IsUnderconstrained
                If Not fully Then warnings.Add("The component is not fully constrained: it can still move. Add constraints until fully_constrained is true.")
                warnings.Add("delete_feature on the component is the undo, but it needs Creo's resolve mode; without it, close the assembly with discard_changes (after the user agrees).")
                Dim origin As IReadOnlyList(Of Double) = Nothing
                Try
                    origin = Vec(feat.Position.GetOrigin()).Select(AddressOf Rnd6).ToList()
                Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                End Try
                Return New AssembleResult With {
                    .Assembly = m.FileName, .Component = comp.FileName, .ComponentId = compId, .ConstraintCount = cons.Count,
                    .FullyConstrained = fully, .Origin = origin, .Regen = regen,
                    .Undo = New UndoCall("delete_feature", New Dictionary(Of String, Object) From {{"model", m.FileName}, {"feature_id", compId}}),
                    .Warnings = warnings}
            End Function, ct, New With {assembly, component, constraints})
    End Function

    Private Sub EraseQuietly(m As IpfcModel)
        Try
            m.Erase()
        Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
            _log.LogInformation(ex, "Could not erase {Model} from session", m.FileName)
        End Try
    End Sub

    ' ---------------------------------------------------------------- interference_check

    Public Function InterferenceCheckAsync(assembly As String, ct As CancellationToken) As Task(Of InterferenceResult) Implements ICreoBackend.InterferenceCheckAsync
        Return RunAsync("interference_check",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, assembly)
                Dim asm = TryCast(m, IpfcAssembly)
                If asm Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"interference_check works on assemblies only; {m.FileName} is not one.",
                        "Pass assembly with the file name of an open .asm (see list_open_models).")
                End If
                ' SolidOnly = True: the PTC example says False throws.
                Dim hits = (New CMpfcInterference()).CreateGlobalEvaluator(asm).ComputeGlobalInterference(True)
                Dim pairs As New List(Of InterferencePair)
                Dim warnings As New List(Of String)
                If hits IsNot Nothing Then
                    For k = 0 To hits.Count - 1
                        Dim g = hits.Item(k)
                        Dim vol As Double? = Nothing
                        Try
                            vol = Math.Round(g.Volume.ComputeVolume(), 6)
                        Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException AndAlso Not CreoErrors.IsDisconnected(ex)
                            warnings.Add($"Creo could not compute the volume of interference {k + 1}.")
                        Catch ex As NullReferenceException
                        End Try
                        pairs.Add(New InterferencePair With {.First = CompRef(g.SelParts.Sel1), .Second = CompRef(g.SelParts.Sel2), .Volume = vol})
                    Next
                End If
                Return New InterferenceResult With {
                    .Assembly = m.FileName, .Interferes = pairs.Count > 0, .Pairs = pairs,
                    .TotalVolume = Math.Round(pairs.Sum(Function(p) p.Volume.GetValueOrDefault()), 6),
                    .LengthUnit = LengthUnit(CType(m, IpfcSolid)), .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {assembly})
    End Function

    Private Shared Function CompRef(sel As IpfcSelection) As ComponentRef
        Dim ids As New List(Of Integer)
        Dim name As String = Nothing
        Dim p = sel.Path
        If p IsNot Nothing Then
            Dim seq = p.ComponentIds
            For k = 0 To seq.Count - 1
                ids.Add(seq.Item(k))
            Next
            name = CType(p.Leaf, IpfcModel).FileName
        End If
        If name Is Nothing AndAlso sel.SelModel IsNot Nothing Then name = sel.SelModel.FileName
        Return New ComponentRef With {.Model = If(name, "?"), .Path = ids}
    End Function

    ' ---------------------------------------------------------------- run_mapkey

    Public Function RunMapkeyAsync(name As String, ct As CancellationToken) As Task(Of MapkeyResult) Implements ICreoBackend.RunMapkeyAsync
        Dim mk = MapkeyFile.Find(_workFolder.Root, name)
        Return RunAsync("run_mapkey",
            Function()
                Dim s = Session()
                Dim before = ActiveModel(s)
                Dim countBefore As Integer? = Nothing
                Dim solidBefore = TryCast(before, IpfcSolid)
                If solidBefore IsNot Nothing Then countBefore = Features(solidBefore, visibleOnly:=True).Count
                ' In asynchronous mode the macro runs during the call (seen live: a regen macro had regenerated the part
                ' when RunMacro returned). Creo reports no result and no error.
                s.RunMacro(mk.Macro)
                EnsureWorkDirectory(s)
                Dim after = ActiveModel(s)
                Dim countAfter As Integer? = Nothing
                Dim sameModel = before IsNot Nothing AndAlso after IsNot Nothing AndAlso String.Equals(before.FileName, after.FileName, StringComparison.OrdinalIgnoreCase)
                If sameModel AndAlso TryCast(after, IpfcSolid) IsNot Nothing Then countAfter = Features(CType(after, IpfcSolid), visibleOnly:=True).Count
                Return New MapkeyResult With {
                    .Name = mk.Name, .Label = mk.Label, .ActiveModel = after?.FileName,
                    .FeatureCountBefore = If(sameModel, countBefore, Nothing), .FeatureCountAfter = countAfter,
                    .Warnings = {"Creo reports no result for macros. Check what happened with list_features, model_info or export_image, and look for an open dialog in Creo if nothing changed."}}
            End Function, ct, New With {name})
    End Function

End Class
