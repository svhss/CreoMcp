Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Geometry
Imports Microsoft.Extensions.Logging
Imports pfcls

' Read-only structure tools: list_features, list_references, get_parameters, list_dimensions, model_info.
' API facts:
' - Base COM interfaces are not inherited by the interop: Id/GetName need CType(x, IpfcModelItem).
' - Enum-typed properties come back as Integer: CType(f.Status, EpfcFeatureStatus).
' - Point3D/Vector3D/Outline3D are read with .Item(i); Outline3D = [min, max] (inferred from the examples).
' Read-only: nothing here changes a model, so these tools work on any open model, also outside the work folder.
Partial Public NotInheritable Class VbApiBackend

    ' ---------------------------------------------------------------- list_features

    Public Function ListFeaturesAsync(model As String, includeHidden As Boolean, ct As CancellationToken) As Task(Of FeatureList) Implements Core.ICreoBackend.ListFeaturesAsync
        Return RunAsync("list_features",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim solid = RequireSolid(m, "list_features")
                Dim result As New List(Of FeatureInfo)
                For Each f In Features(solid, visibleOnly:=Not includeHidden)
                    result.Add(DescribeFeature(f))
                Next
                Dim failed = FailedFeatureIds(solid)
                Return New FeatureList With {.Model = m.FileName, .Features = FeatureList.WithChildren(result), .FailedFeatureIds = If(failed.Count = 0, Nothing, failed)}
            End Function, ct, New With {model, includeHidden})
    End Function

    Private Function DescribeFeature(f As IpfcFeature) As FeatureInfo
        Dim item = CType(f, IpfcModelItem)
        Dim ft = FeatTypeOf(f)
        Dim typeName = FeatureTypeName(f, ft)
        Dim component As String = Nothing
        If ft = EpfcFeatureType.EpfcFEATTYPE_COMPONENT Then
            Try
                component = CType(f, IpfcComponentFeat).ModelDescr.GetFileName().ToLowerInvariant()
            Catch ex As Exception
                _log.LogDebug(ex, "No model for component feature {Id}", item.Id)
            End Try
        End If
        Dim subtype As String = Nothing
        Try
            subtype = NullIfBlank(f.FeatSubType)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        Return New FeatureInfo With {
            .Id = item.Id,
            .Name = NameOf_(item),
            .Number = FeatureNumber(f),
            .Type = typeName,
            .Subtype = subtype,
            .Status = StatusName(CType(f.Status, EpfcFeatureStatus)),
            .Visible = f.IsVisible,
            .Parents = ParentIds(f),
            .Component = component}
    End Function

    ''' <summary>
    ''' The feature type, or Nothing when Creo throws "Unknown pfcFeatureType" (seen live on Creo 12.4 for feature
    ''' types the VB API enum does not cover).
    ''' </summary>
    Private Shared Function FeatTypeOf(f As IpfcFeature) As EpfcFeatureType?
        Try
            Return CType(f.FeatType, EpfcFeatureType)
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

    ''' <summary>
    ''' The enum name without its prefix (EpfcFEATTYPE_PROTRUSION -> PROTRUSION, EpfcFEAT_NEWBODY -> NEWBODY).
    ''' Falls back to Creo's FeatTypeName text when the enum value is unknown.
    ''' </summary>
    Private Shared Function FeatureTypeName(f As IpfcFeature, ft As EpfcFeatureType?) As String
        If ft.HasValue Then
            Dim name = ft.Value.ToString()
            For Each prefix In {"EpfcFEATTYPE_", "EpfcFEAT_"}
                If name.StartsWith(prefix, StringComparison.Ordinal) Then Return name.Substring(prefix.Length)
            Next
        End If
        Try
            Dim text = NullIfBlank(f.FeatTypeName)
            If text IsNot Nothing Then Return text.ToUpperInvariant()
        Catch ex As Exception
        End Try
        Return "UNKNOWN"
    End Function

    Private Shared Function StatusName(st As EpfcFeatureStatus) As String
        Select Case st
            Case EpfcFeatureStatus.EpfcFEAT_ACTIVE : Return "active"
            Case EpfcFeatureStatus.EpfcFEAT_SUPPRESSED : Return "suppressed"
            Case EpfcFeatureStatus.EpfcFEAT_UNREGENERATED : Return "unregenerated"
            Case EpfcFeatureStatus.EpfcFEAT_INACTIVE : Return "inactive"
            Case EpfcFeatureStatus.EpfcFEAT_FAMILY_TABLE_SUPPRESSED : Return "family_table_suppressed"
            Case EpfcFeatureStatus.EpfcFEAT_SIMP_REP_SUPPRESSED : Return "simp_rep_suppressed"
            Case EpfcFeatureStatus.EpfcFEAT_PROGRAM_SUPPRESSED : Return "program_suppressed"
            Case Else : Return "unknown"
        End Select
    End Function

    Private Shared Function IsSuppressed(st As EpfcFeatureStatus) As Boolean
        Return st = EpfcFeatureStatus.EpfcFEAT_SUPPRESSED OrElse st = EpfcFeatureStatus.EpfcFEAT_FAMILY_TABLE_SUPPRESSED OrElse
               st = EpfcFeatureStatus.EpfcFEAT_SIMP_REP_SUPPRESSED OrElse st = EpfcFeatureStatus.EpfcFEAT_PROGRAM_SUPPRESSED
    End Function

    ''' <summary>Regeneration number; Nothing for suppressed or unregenerated features (the property is null then).</summary>
    Private Shared Function FeatureNumber(f As IpfcFeature) As Integer?
        Try
            Dim n = f.Number
            If n Is Nothing Then Return Nothing
            Return Convert.ToInt32(n)
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

    Private Function ParentIds(f As IpfcFeature) As IReadOnlyList(Of Integer)
        Try
            Dim parents = f.ListParents()
            If parents Is Nothing OrElse parents.Count = 0 Then Return Nothing
            Dim ids As New List(Of Integer)
            For i = 0 To parents.Count - 1
                ids.Add(CType(parents.Item(i), IpfcModelItem).Id)
            Next
            Return ids
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return Nothing
        End Try
    End Function

    ' ---------------------------------------------------------------- list_references

    Public Function ListReferencesAsync(model As String, maxSurfaces As Integer, ct As CancellationToken) As Task(Of ReferenceList) Implements Core.ICreoBackend.ListReferencesAsync
        Return RunAsync("list_references",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim solid = RequireSolid(m, "list_references")
                Dim warnings As New List(Of String)
                Dim planes As New List(Of DatumPlaneRef)
                Dim surfaces As New List(Of SurfaceRef)
                Dim cylFaces As New List(Of CylinderFace)

                ' Datum planes: surfaces of visible, active datum plane features. Hidden datum plane features are
                ' internal sketch planes (named "no_name"), so they are skipped.
                For Each f In Features(solid, visibleOnly:=True)
                    If CType(f.Status, EpfcFeatureStatus) <> EpfcFeatureStatus.EpfcFEAT_ACTIVE Then Continue For
                    If FeatTypeOf(f) <> EpfcFeatureType.EpfcFEATTYPE_DATUM_PLANE Then Continue For
                    For Each item In SubItems(f, EpfcModelItemType.EpfcITEM_SURFACE)
                        Dim p = DescribeDatumPlane(CType(item, IpfcSurface), item, f)
                        If p IsNot Nothing Then planes.Add(p)
                    Next
                Next

                Dim owner = CType(solid, IpfcModelItemOwner)
                For Each x In SolidFaces(solid, warnings)
                    AddSurface(surfaces, cylFaces, x.Face, x.Item, x.Feature)
                Next

                Dim cylinders = CylinderGroups.Build(cylFaces)

                Dim axes As New List(Of AxisRef)
                For Each item In ModelItems(owner, EpfcModelItemType.EpfcITEM_AXIS, warnings)
                    axes.Add(DescribeAxis(CType(item, IpfcAxis), item, cylinders))
                Next
                Dim csys As New List(Of CsysRef)
                For Each item In ModelItems(owner, EpfcModelItemType.EpfcITEM_COORD_SYS, warnings)
                    Dim c = CType(item, IpfcCoordSystem)
                    Dim t = c.CoordSys
                    Dim name = If(NameOf_(item), $"CSYS_{item.Id}")
                    csys.Add(New CsysRef With {
                        .Ref = "csys:" & name, .Name = name, .Id = item.Id, .FeatureId = OwnerFeatureId(Function() c.GetFeature()),
                        .Origin = Vec(t.GetOrigin()), .XAxis = Vec(t.GetXAxis()), .YAxis = Vec(t.GetYAxis()), .ZAxis = Vec(t.GetZAxis())})
                Next
                Dim points As New List(Of PointRef)
                Dim pointsWithoutGeometry = 0
                For Each item In ModelItems(owner, EpfcModelItemType.EpfcITEM_POINT, warnings)
                    ' Internal points (for example the placement point of a hole on a sheet metal part) have no
                    ' geometry: Point throws XToolkitInvalidType (seen live). They cannot be referenced, so skip them.
                    Dim position As Double()
                    Try
                        Dim pt = CType(item, IpfcPoint).Point
                        If pt Is Nothing Then pointsWithoutGeometry += 1 : Continue For
                        position = Vec(pt)
                    Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitInvalidType") OrElse CreoErrors.IsPfcError(ex, "XToolkitNotFound")
                        pointsWithoutGeometry += 1
                        Continue For
                    End Try
                    Dim name = If(NameOf_(item), $"PNT_{item.Id}")
                    points.Add(New PointRef With {
                        .Ref = "datum:" & name, .Name = name, .Id = item.Id,
                        .Position = position})
                Next
                If pointsWithoutGeometry > 0 Then warnings.Add($"{pointsWithoutGeometry} internal point(s) without geometry were left out.")

                Dim limit = Math.Clamp(maxSurfaces, 0, 500)
                Dim sorted = surfaces.OrderByDescending(Function(x) If(x.Area, 0.0)).Take(limit).ToList()
                Return New ReferenceList With {
                    .Model = m.FileName,
                    .LengthUnit = LengthUnit(solid),
                    .DatumPlanes = planes, .Axes = axes, .CoordinateSystems = csys, .Points = points,
                    .Surfaces = sorted, .SurfaceCount = surfaces.Count,
                    .Cylinders = cylinders.Take(300).ToList(), .CylinderCount = cylinders.Count, .Holes = CylinderGroups.Holes(cylinders),
                    .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {model, maxSurfaces})
    End Function

    ''' <summary>
    ''' The faces of the solid with the feature that made them. ListItems(ITEM_SURFACE) lists exactly the solid geometry.
    ''' Walking every feature's sub items also returns internal sketch-plane surfaces with no area (seen live on
    ''' piston.prt), so that walk is only the fallback for multi-body parts, where ListItems refuses.
    ''' </summary>
    Private Shared Function SolidFaces(solid As IpfcSolid, warnings As List(Of String)) As List(Of (Face As IpfcSurface, Item As IpfcModelItem, Feature As IpfcFeature))
        Dim result As New List(Of (Face As IpfcSurface, Item As IpfcModelItem, Feature As IpfcFeature))
        Dim solidSurfaces As IpfcModelItems = Nothing
        Dim multibody = False
        Try
            solidSurfaces = CType(solid, IpfcModelItemOwner).ListItems(CInt(EpfcModelItemType.EpfcITEM_SURFACE))
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitMultibodyUnsupported")
            multibody = True
        End Try
        If solidSurfaces IsNot Nothing Then
            For i = 0 To solidSurfaces.Count - 1
                Dim item = solidSurfaces.Item(i)
                Dim srf = CType(item, IpfcSurface)
                Dim f As IpfcFeature = Nothing
                Try
                    f = srf.GetFeature()
                Catch ex As Exception
                End Try
                result.Add((srf, item, f))
            Next
        ElseIf multibody Then
            warnings.Add("Multi-body part: surfaces were collected per feature and may include construction faces.")
            For Each f In Features(solid, visibleOnly:=True)
                If CType(f.Status, EpfcFeatureStatus) <> EpfcFeatureStatus.EpfcFEAT_ACTIVE Then Continue For
                Dim ft = FeatTypeOf(f)
                If ft = EpfcFeatureType.EpfcFEATTYPE_DATUM_PLANE OrElse ft = EpfcFeatureType.EpfcFEATTYPE_DATUM_SURFACE OrElse
                   ft = EpfcFeatureType.EpfcFEATTYPE_DATUM_QUILT Then Continue For
                For Each item In SubItems(f, EpfcModelItemType.EpfcITEM_SURFACE)
                    result.Add((CType(item, IpfcSurface), item, f))
                Next
            Next
        End If
        Return result
    End Function

    Private Function DescribeDatumPlane(srf As IpfcSurface, item As IpfcModelItem, f As IpfcFeature) As DatumPlaneRef
        Dim name = If(NameOf_(item), NameOf_(CType(f, IpfcModelItem)))
        If name Is Nothing Then Return Nothing
        Dim origin As Double() = Nothing, normal As Double() = Nothing
        Try
            Dim t = CType(srf, IpfcTransformedSurface).CoordSys
            origin = Vec(t.GetOrigin())
            normal = Vec(t.GetZAxis())
        Catch ex As Exception
            _log.LogDebug(ex, "No geometry for datum plane {Name}", name)
        End Try
        Return New DatumPlaneRef With {
            .Ref = "datum:" & name, .Name = name, .Id = item.Id, .FeatureId = CType(f, IpfcModelItem).Id,
            .Origin = origin, .Normal = normal}
    End Function

    ''' <summary>Adds the surface unless it has no measurable area (then it is not a real face).</summary>
    Private Sub AddSurface(list As List(Of SurfaceRef), cylFaces As List(Of CylinderFace), srf As IpfcSurface, item As IpfcModelItem, f As IpfcFeature)
        Dim d = DescribeSurface(srf, item, f)
        If d.Area.GetValueOrDefault() <= 0 Then Return
        list.Add(d)
        If d.Kind = "cylinder" Then
            Dim face = CylinderFaceOf(srf, item, d.FeatureId)
            If face IsNot Nothing Then cylFaces.Add(face)
        End If
    End Sub

    ''' <summary>
    ''' The cylinder data for merging split faces (CylinderGroups). u is the angle in radians and v the distance along
    ''' the CoordSys Z axis (seen live: half-cylinders u = [0, pi] and [pi, 2 pi], v = the axial range). INWARD
    ''' orientation means the material is outside the cylinder: a hole (seen live on holes, a tube bore and an inner
    ''' fillet; the tube's outer face is OUTWARD).
    ''' </summary>
    Private Function CylinderFaceOf(srf As IpfcSurface, item As IpfcModelItem, featureId As Integer?) As CylinderFace
        Try
            Dim t = CType(srf, IpfcTransformedSurface).CoordSys
            Dim uv = srf.GetUVExtents()
            Dim a = uv.Item(0), b = uv.Item(1)
            Dim inward = CType(srf.GetOrientation(), EpfcSurfaceOrientation) = EpfcSurfaceOrientation.EpfcSURFACEORIENT_INWARD
            Dim o = t.GetOrigin(), z = t.GetZAxis()
            Return New CylinderFace(item.Id, featureId, CType(srf, IpfcCylinder).Radius,
                                    {o.Item(0), o.Item(1), o.Item(2)}, {z.Item(0), z.Item(1), z.Item(2)},
                                    a.Item(0), b.Item(0), a.Item(1), b.Item(1), inward)
        Catch ex As Exception
            _log.LogDebug(ex, "No cylinder data for surface {Id}", item.Id)
            Return Nothing
        End Try
    End Function

    Private Function DescribeSurface(srf As IpfcSurface, item As IpfcModelItem, f As IpfcFeature) As SurfaceRef
        Dim kind = CType(srf.GetSurfaceType(), EpfcSurfaceType)
        Dim area As Double? = Nothing
        Try
            area = Math.Round(srf.EvalArea(), 4)
        Catch ex As Exception
            ' XToolkitOutOfRange for near-zero area
        End Try
        Dim center As Double() = Nothing
        Try
            Dim ext = srf.GetXYZExtents()
            Dim a = Vec(ext.Item(0)), b = Vec(ext.Item(1))
            center = {Rnd6((a(0) + b(0)) / 2), Rnd6((a(1) + b(1)) / 2), Rnd6((a(2) + b(2)) / 2)}
        Catch ex As Exception
        End Try
        Dim normal As Double() = Nothing, radius As Double? = Nothing, axisDir As Double() = Nothing
        Try
            Select Case kind
                Case EpfcSurfaceType.EpfcSURFACE_PLANE
                    ' e3 = du x dv; outward normal is e3 for OUTWARD orientation, -e3 for INWARD (inferred from the
                    ' parameterization docs; checked live on a block).
                    Dim z = Vec(CType(srf, IpfcTransformedSurface).CoordSys.GetZAxis())
                    If CType(srf.GetOrientation(), EpfcSurfaceOrientation) = EpfcSurfaceOrientation.EpfcSURFACEORIENT_INWARD Then
                        z = {Rnd6(-z(0)), Rnd6(-z(1)), Rnd6(-z(2))}
                    End If
                    normal = z
                Case EpfcSurfaceType.EpfcSURFACE_CYLINDER
                    radius = Math.Round(CType(srf, IpfcCylinder).Radius, 6)
                    axisDir = Vec(CType(srf, IpfcTransformedSurface).CoordSys.GetZAxis())
                Case EpfcSurfaceType.EpfcSURFACE_CONE
                    axisDir = Vec(CType(srf, IpfcTransformedSurface).CoordSys.GetZAxis())
            End Select
        Catch ex As Exception
            _log.LogDebug(ex, "No geometry details for surface {Id}", item.Id)
        End Try
        Dim fi = If(f Is Nothing, Nothing, CType(f, IpfcModelItem))
        Return New SurfaceRef With {
            .Ref = "geom:surface:" & item.Id, .Id = item.Id, .FeatureId = fi?.Id, .FeatureName = If(fi Is Nothing, Nothing, NameOf_(fi)),
            .Kind = SurfaceKindName(kind), .Area = area, .Center = center, .Normal = normal, .Radius = radius, .AxisDirection = axisDir}
    End Function

    Private Shared Function SurfaceKindName(k As EpfcSurfaceType) As String
        Select Case k
            Case EpfcSurfaceType.EpfcSURFACE_PLANE : Return "plane"
            Case EpfcSurfaceType.EpfcSURFACE_CYLINDER : Return "cylinder"
            Case EpfcSurfaceType.EpfcSURFACE_CONE : Return "cone"
            Case EpfcSurfaceType.EpfcSURFACE_TORUS : Return "torus"
            Case EpfcSurfaceType.EpfcSURFACE_REVOLVED : Return "revolved"
            Case EpfcSurfaceType.EpfcSURFACE_FILLET : Return "fillet"
            Case EpfcSurfaceType.EpfcSURFACE_SPLINE, EpfcSurfaceType.EpfcSURFACE_CYLINDRICAL_SPLINE : Return "spline"
            Case EpfcSurfaceType.EpfcSURFACE_NURBS : Return "nurbs"
            Case Else : Return "other"
        End Select
    End Function

    Private Function DescribeAxis(ax As IpfcAxis, item As IpfcModelItem, cylinders As IReadOnlyList(Of CylinderRef)) As AxisRef
        Dim name = If(NameOf_(item), $"AXIS_{item.Id}")
        Dim origin As Double() = Nothing, dir As Double() = Nothing, radius As Double? = Nothing
        Try
            Dim srf = ax.Surf ' throws NotFound for a free datum axis
            If srf IsNot Nothing AndAlso CType(srf.GetSurfaceType(), EpfcSurfaceType) = EpfcSurfaceType.EpfcSURFACE_CYLINDER Then
                Dim t = CType(srf, IpfcTransformedSurface).CoordSys
                origin = Vec(t.GetOrigin())
                dir = Vec(t.GetZAxis())
                radius = Math.Round(CType(srf, IpfcCylinder).Radius, 6)
            End If
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        Dim featureId = OwnerFeatureId(Function() ax.GetFeature())
        If origin Is Nothing AndAlso featureId.HasValue Then
            ' Hole axes have no Surf (seen live), but the hole's cylinders lie on the axis: use them when the feature's
            ' cylinders are all on one axis line.
            Dim own = cylinders.Where(Function(c) c.FeatureIds.Contains(featureId.Value)).ToList()
            If own.Count > 0 AndAlso own.Select(Function(c) c.AxisGroup).Distinct().Count() = 1 Then
                origin = own(0).Start
                dir = own(0).Direction
            End If
        End If
        Return New AxisRef With {
            .Ref = "datum:" & name, .Name = name, .Id = item.Id, .FeatureId = featureId,
            .Origin = origin, .Direction = dir, .Radius = radius}
    End Function

    Private Shared Function OwnerFeatureId(getFeature As Func(Of IpfcFeature)) As Integer?
        Try
            Dim f = getFeature()
            If f Is Nothing Then Return Nothing
            Return CType(f, IpfcModelItem).Id
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

    ' ---------------------------------------------------------------- get_parameters

    Public Function GetParametersAsync(model As String, featureId As Integer?, ct As CancellationToken) As Task(Of ParameterList) Implements Core.ICreoBackend.GetParametersAsync
        Return RunAsync("get_parameters",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim owner As IpfcParameterOwner
                If featureId.HasValue Then
                    owner = CType(FeatureById(RequireSolid(m, "get_parameters with feature_id"), featureId.Value), IpfcParameterOwner)
                Else
                    owner = CType(m, IpfcParameterOwner)
                End If
                Dim list As New List(Of ParameterInfo)
                Dim params As IpfcParameters = Nothing
                Try
                    params = owner.ListParams()
                Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
                End Try
                If params IsNot Nothing Then
                    For i = 0 To params.Count - 1
                        list.Add(DescribeParameter(params.Item(i)))
                    Next
                End If
                Return New ParameterList With {.Model = m.FileName, .FeatureId = featureId, .Parameters = list}
            End Function, ct, New With {model, featureId})
    End Function

    Private Function DescribeParameter(p As IpfcParameter) As ParameterInfo
        Dim bp = CType(p, IpfcBaseParameter)
        Dim valueType = "not_set"
        Dim value As Object = Nothing
        Dim v = bp.Value
        If v IsNot Nothing Then
            Select Case CType(v.discr, EpfcParamValueType)
                Case EpfcParamValueType.EpfcPARAM_STRING : valueType = "string" : value = v.StringValue
                Case EpfcParamValueType.EpfcPARAM_INTEGER : valueType = "integer" : value = v.IntValue
                Case EpfcParamValueType.EpfcPARAM_DOUBLE : valueType = "real" : value = v.DoubleValue
                Case EpfcParamValueType.EpfcPARAM_BOOLEAN : valueType = "boolean" : value = v.BoolValue
                Case EpfcParamValueType.EpfcPARAM_NOTE : valueType = "note" : value = v.NoteId
            End Select
        End If
        Dim units As String = Nothing
        Try
            Dim u = p.Units
            If u IsNot Nothing Then units = NullIfBlank(u.Name)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        Dim description As String = Nothing
        Try
            description = NullIfBlank(TryCast(p.Description, String))
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        Return New ParameterInfo With {
            .Name = CType(p, IpfcNamedModelItem).Name, .Type = valueType, .Value = value, .Units = units, .Description = description,
            .RelationDriven = bp.IsRelationDriven, .Designated = bp.IsDesignated}
    End Function

    ' ---------------------------------------------------------------- list_dimensions

    Public Function ListDimensionsAsync(model As String, featureId As Integer?, ct As CancellationToken) As Task(Of DimensionList) Implements Core.ICreoBackend.ListDimensionsAsync
        Return RunAsync("list_dimensions",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim solid = RequireSolid(m, "list_dimensions")
                Dim feats As IEnumerable(Of IpfcFeature)
                If featureId.HasValue Then
                    feats = {FeatureById(solid, featureId.Value)}
                Else
                    feats = Features(solid, visibleOnly:=True)
                End If
                Dim list As New List(Of DimensionInfo)
                Dim skipped As New List(Of String)
                For Each f In feats
                    Dim fi = CType(f, IpfcModelItem)
                    Dim fname = NameOf_(fi)
                    Dim bad = 0
                    For Each item In SubItems(f, EpfcModelItemType.EpfcITEM_DIMENSION)
                        ' Pattern members and UDF group heads list placeholder dimensions whose Symbol throws
                        ' XToolkitGeneralError or XToolkitBadInputs (seen live). They cannot be changed, so skip them.
                        Dim info As DimensionInfo
                        Try
                            Dim d = CType(item, IpfcBaseDimension)
                            info = New DimensionInfo With {
                                .Id = item.Id, .Symbol = d.Symbol, .Value = Math.Round(d.DimValue, 6),
                                .Type = DimTypeName(CType(d.DimType, EpfcDimensionType)),
                                .FeatureId = fi.Id, .FeatureName = fname,
                                .RelationDriven = CType(d, IpfcBaseParameter).IsRelationDriven}
                        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitGeneralError") OrElse CreoErrors.IsPfcError(ex, "XToolkitBadInputs")
                            bad += 1
                            Continue For
                        End Try
                        list.Add(info)
                    Next
                    If bad > 0 Then skipped.Add($"{bad} placeholder dimension(s) of {FeatureLabel(f)} could not be read and were left out")
                Next
                Dim warnings As List(Of String) = Nothing
                If skipped.Count > 0 Then
                    warnings = New List(Of String) From {String.Join("; ", skipped) &
                        ". This is normal for pattern members and UDF group heads: change the pattern leader's or the group's member feature's dimensions instead."}
                End If
                Return New DimensionList With {.Model = m.FileName, .FeatureId = featureId, .LengthUnit = LengthUnit(solid), .Dimensions = list, .Warnings = warnings}
            End Function, ct, New With {model, featureId})
    End Function

    Private Shared Function DimTypeName(t As EpfcDimensionType) As String
        Select Case t
            Case EpfcDimensionType.EpfcDIM_LINEAR : Return "linear"
            Case EpfcDimensionType.EpfcDIM_RADIAL : Return "radial"
            Case EpfcDimensionType.EpfcDIM_DIAMETER : Return "diameter"
            Case EpfcDimensionType.EpfcDIM_ANGULAR : Return "angular"
            Case Else : Return "other"
        End Select
    End Function

    ' ---------------------------------------------------------------- model_info

    Public Function GetModelInfoAsync(model As String, ct As CancellationToken) As Task(Of ModelInfo) Implements Core.ICreoBackend.GetModelInfoAsync
        Return RunAsync("model_info",
            Function()
                Dim s = Session()
                Dim m = ResolveModel(s, model)
                Dim summary = Summarize(s, m, ActiveModel(s))
                Dim solid = TryCast(m, IpfcSolid)
                If solid Is Nothing Then Return New ModelInfo With {.Model = summary}

                Dim warnings As New List(Of String)
                Dim units As UnitsInfo = Nothing
                Try
                    Dim us = solid.GetPrincipalUnits()
                    units = New UnitsInfo With {
                        .System = us.Name,
                        .Length = us.GetUnit(CInt(EpfcUnitType.EpfcUNIT_LENGTH))?.Name,
                        .Mass = us.GetUnit(CInt(EpfcUnitType.EpfcUNIT_MASS))?.Name}
                Catch ex As Exception
                    warnings.Add("Units could not be read.")
                End Try

                Dim material = MaterialOf(m)
                Dim mass As MassInfo = Nothing
                Try
                    ' A material without density (Creo's default PTC_SYSTEM_MTRL_PROPS) makes GetMassProperty throw
                    ' XToolkitGeneralError (seen live), so then compute with density 1.0 where it is missing.
                    Dim hasDensity = material IsNot Nothing AndAlso material.Density.GetValueOrDefault() > 0
                    Dim isPart = CType(m.Type, EpfcModelType) = EpfcModelType.EpfcMDL_PART
                    ' Creo's placeholder material with density exactly 1 is not a real density either (seen live on a
                    ' production part: 53 t for a 15 x 135 x 60 mm part).
                    Dim placeholder = hasDensity AndAlso material.Name = "PTC_SYSTEM_MTRL_PROPS" AndAlso Math.Abs(material.Density.Value - 1.0) < 0.000000001
                    Dim mp As IpfcMassProperty
                    If hasDensity OrElse Not isPart Then
                        mp = solid.GetMassProperty(Nothing)
                    Else
                        mp = solid.GetMassPropertyWithDensity(Nothing, CInt(EpfcMPDensityUse.EpfcMP_DENSITY_USE_IF_MISSING), 1.0)
                    End If
                    mass = New MassInfo With {
                        .Volume = Math.Round(mp.Volume, 6), .SurfaceArea = Math.Round(mp.SurfaceArea, 6),
                        .Density = mp.Density, .Mass = Math.Round(mp.Mass, 9),
                        .CenterOfGravity = Vec(mp.GravityCenter),
                        .MassIsReal = (hasDensity AndAlso Not placeholder) OrElse Not isPart}
                    If isPart AndAlso Not hasDensity Then
                        warnings.Add(If(material Is Nothing, "No material is assigned", $"Material {material.Name} has no density") &
                                     ": mass equals volume (density 1.0). Do not report it as a real mass.")
                    ElseIf isPart AndAlso placeholder Then
                        warnings.Add("Material PTC_SYSTEM_MTRL_PROPS is Creo's placeholder with density 1: mass equals volume. Do not report it as a real mass.")
                    End If
                Catch ex As Exception
                    _log.LogDebug(ex, "No mass properties for {Model}", m.FileName)
                    warnings.Add("Mass properties are not available (empty or not regenerated model).")
                End Try

                Dim box = Outline(solid)
                If box Is Nothing Then warnings.Add("Bounding box is not available (no solid geometry).")

                Dim all = Features(solid, visibleOnly:=True)
                Dim suppressed = all.Where(Function(f) IsSuppressed(CType(f.Status, EpfcFeatureStatus))).Count()
                Return New ModelInfo With {
                    .Model = summary, .Units = units, .Material = material, .MassProperties = mass, .BoundingBox = box,
                    .FeatureCount = all.Count, .SuppressedFeatureCount = suppressed, .FailedFeatureCount = FailedFeatureIds(solid).Count,
                    .Warnings = NullIfEmpty(warnings)}
            End Function, ct, New With {model})
    End Function

    Private Function MaterialOf(m As IpfcModel) As MaterialInfo
        Dim part = TryCast(m, IpfcPart)
        If part Is Nothing Then Return Nothing
        Dim mat As IpfcMaterial = Nothing
        Try
            mat = part.CurrentMaterial
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        If mat Is Nothing Then Return Nothing
        Dim density As Double? = Nothing, densityUnits As String = Nothing
        Try
            Dim prop = mat.GetPropertyValue(CInt(EpfcMaterialPropertyType.EpfcMTL_PROP_MASS_DENSITY))
            If prop IsNot Nothing Then
                density = prop.Value
                densityUnits = NullIfBlank(TryCast(prop.Units, String))
            End If
        Catch ex As Exception
            Try
                density = mat.MassDensity
            Catch
            End Try
        End Try
        Return New MaterialInfo With {.Name = mat.Name, .Density = density, .DensityUnits = densityUnits}
    End Function

    ''' <summary>
    ''' Bounding box of the solid geometry: the union of the outlines of all non-construction bodies. EvalOutline also
    ''' counts datum planes (they cannot be excluded), so its box is larger than the part.
    ''' Nothing when the part has no solid geometry.
    ''' </summary>
    Private Function Outline(solid As IpfcSolid) As BoundingBox
        Dim lo As Double() = Nothing, hi As Double() = Nothing
        Try
            Dim bodies = CType(solid, IpfcModelItemOwner).ListItems(CInt(EpfcModelItemType.EpfcITEM_BODY))
            If bodies Is Nothing Then Return Nothing
            For i = 0 To bodies.Count - 1
                Dim body = TryCast(bodies.Item(i), IpfcSolidBody)
                If body Is Nothing OrElse body.IsConstruction() Then Continue For
                Dim ol = body.GetOutline()
                If ol Is Nothing Then Continue For ' a body without geometry (empty part)
                Dim a = Vec(ol.Item(0)), b = Vec(ol.Item(1))
                If lo Is Nothing Then
                    lo = a : hi = b
                Else
                    For k = 0 To 2
                        lo(k) = Math.Min(lo(k), a(k)) : hi(k) = Math.Max(hi(k), b(k))
                    Next
                End If
            Next
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return Nothing
        Catch ex As Runtime.InteropServices.COMException
            _log.LogDebug(ex, "Body outline failed")
            Return Nothing
        End Try
        If lo Is Nothing Then Return Nothing
        Dim size = {Rnd6(hi(0) - lo(0)), Rnd6(hi(1) - lo(1)), Rnd6(hi(2) - lo(2))}
        If size.Any(Function(x) x < 0 OrElse Double.IsNaN(x) OrElse x > 1.0E+20) Then Return Nothing
        Return New BoundingBox With {.Min = lo, .Max = hi, .Size = size}
    End Function

    ' ---------------------------------------------------------------- shared helpers (worker thread only)

    ''' <summary>The named model, or the active model when name is empty.</summary>
    Private Function ResolveModel(s As IpfcBaseSession, name As String) As IpfcModel
        If Not String.IsNullOrWhiteSpace(name) Then Return FindInSession(s, name)
        Dim m = ActiveModel(s)
        If m Is Nothing Then
            Throw New CreoException(ErrorCode.NoActiveModel, "No model is active in Creo.",
                "Open a model with open_model, or pass model with the file name of an open model (see list_open_models).")
        End If
        Return m
    End Function

    Private Shared Function RequireSolid(m As IpfcModel, toolName As String) As IpfcSolid
        Dim solid = TryCast(m, IpfcSolid)
        If solid Is Nothing Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"{toolName} works on parts and assemblies; {m.FileName} is not one.",
                "Pass model with the file name of a part (.prt) or assembly (.asm).")
        End If
        Return solid
    End Function

    Private Shared Function FeatureById(solid As IpfcSolid, id As Integer) As IpfcFeature
        Dim f As IpfcFeature = Nothing
        Try
            f = solid.GetFeatureById(id)
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotExist") OrElse CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        If f Is Nothing Then
            Throw New CreoException(ErrorCode.ReferenceNotFound, $"No feature with id {id} in {CType(solid, IpfcModel).FileName}.",
                "Use list_features to get feature IDs.")
        End If
        Return f
    End Function

    ''' <summary>
    ''' All features in the order Creo lists them. Uses ListItems(ITEM_FEATURE): ListFeaturesByType with a null
    ''' type ("all types") throws "Unknown pfcFeatureType" on Creo 12.4.
    ''' </summary>
    Private Shared Function Features(solid As IpfcSolid, visibleOnly As Boolean) As List(Of IpfcFeature)
        Dim result As New List(Of IpfcFeature)
        Dim items As IpfcModelItems = Nothing
        Try
            items = CType(solid, IpfcModelItemOwner).ListItems(CInt(EpfcModelItemType.EpfcITEM_FEATURE))
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        If items Is Nothing Then Return result
        For i = 0 To items.Count - 1
            Dim f = CType(items.Item(i), IpfcFeature)
            If visibleOnly AndAlso Not f.IsVisible Then Continue For
            result.Add(f)
        Next
        Return result
    End Function

    Private Shared Function FailedFeatureIds(solid As IpfcSolid) As List(Of Integer)
        Dim ids As New List(Of Integer)
        Try
            Dim failed = solid.ListFailedFeatures()
            If failed IsNot Nothing Then
                For i = 0 To failed.Count - 1
                    ids.Add(CType(failed.Item(i), IpfcModelItem).Id)
                Next
            End If
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        Return ids
    End Function

    Private Shared Function SubItems(f As IpfcFeature, itemType As EpfcModelItemType) As List(Of IpfcModelItem)
        Dim result As New List(Of IpfcModelItem)
        Dim items As IpfcModelItems = Nothing
        Try
            items = f.ListSubItems(CInt(itemType))
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        End Try
        If items Is Nothing Then Return result
        For i = 0 To items.Count - 1
            result.Add(items.Item(i))
        Next
        Return result
    End Function

    Private Shared Function ModelItems(owner As IpfcModelItemOwner, itemType As EpfcModelItemType, warnings As List(Of String)) As List(Of IpfcModelItem)
        Dim result As New List(Of IpfcModelItem)
        Dim items As IpfcModelItems = Nothing
        Try
            items = owner.ListItems(CInt(itemType))
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitMultibodyUnsupported")
            warnings.Add($"Creo cannot list {itemType} items of a multi-body part through the VB API.")
        End Try
        If items Is Nothing Then Return result
        For i = 0 To items.Count - 1
            result.Add(items.Item(i))
        Next
        Return result
    End Function

    ''' <summary>The item's name, or Nothing when it has none (GetName throws NotFound, or returns "no_name").</summary>
    Private Shared Function NameOf_(item As IpfcModelItem) As String
        Try
            Dim name = NullIfBlank(TryCast(item.GetName(), String))
            If String.Equals(name, "no_name", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Return name
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return Nothing
        End Try
    End Function

    Private Function LengthUnit(solid As IpfcSolid) As String
        Try
            Return solid.GetPrincipalUnits().GetUnit(CInt(EpfcUnitType.EpfcUNIT_LENGTH))?.Name
        Catch ex As Exception
            _log.LogDebug(ex, "No length unit")
            Return Nothing
        End Try
    End Function

    Private Shared Function Vec(p As IpfcPoint3D) As Double()
        Return {Rnd6(p.Item(0)), Rnd6(p.Item(1)), Rnd6(p.Item(2))}
    End Function

    Private Shared Function Vec(v As IpfcVector3D) As Double()
        Return {Rnd6(v.Item(0)), Rnd6(v.Item(1)), Rnd6(v.Item(2))}
    End Function

    Private Shared Function Rnd6(x As Double) As Double
        Dim r = Math.Round(x, 6)
        Return If(r = 0, 0.0, r) ' no -0
    End Function

    Private Shared Function NullIfBlank(s As String) As String
        Return If(String.IsNullOrWhiteSpace(s), Nothing, s)
    End Function

End Class
