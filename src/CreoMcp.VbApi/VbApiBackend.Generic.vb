Option Strict On
Option Explicit On

Imports System.Reflection
Imports System.Threading
Imports CreoMcp.Core
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Generic
Imports Microsoft.Extensions.Logging
Imports pfcls

''' <summary>
''' The generic read layer: vbapi_describe from the interop metadata, vbapi_get along a path of
''' allowlisted read-only members. Each call starts again from the session or the model; no COM object is kept.
''' </summary>
Partial Public Class VbApiBackend

    Private Const MaxText = 2000
    Private Const SummaryProperties = 14

    Private Shared ReadOnly InteropTypes As New Lazy(Of Dictionary(Of String, Type))(
        Function()
            Return GetType(IpfcModel).Assembly.GetTypes().
                Where(Function(t) t.IsPublic AndAlso (t.Name.StartsWith("Ipfc", StringComparison.Ordinal) OrElse t.Name.StartsWith("Epfc", StringComparison.Ordinal) OrElse
                                                    t.Name.StartsWith("Cpfc", StringComparison.Ordinal) OrElse t.Name.StartsWith("CCpfc", StringComparison.Ordinal) OrElse
                                                    t.Name.StartsWith("CMpfc", StringComparison.Ordinal) OrElse t.Name.StartsWith("Cstring", StringComparison.Ordinal) OrElse
                                                    t.Name.StartsWith("Cint", StringComparison.Ordinal) OrElse t.Name.StartsWith("Creal", StringComparison.Ordinal) OrElse
                                                    t.Name.StartsWith("Cbool", StringComparison.Ordinal))).
                GroupBy(Function(t) t.Name, StringComparer.OrdinalIgnoreCase).
                ToDictionary(Function(g) g.Key, Function(g) g.First(), StringComparer.OrdinalIgnoreCase)
        End Function)

    ''' <summary>Member name → the Ipfc interfaces that declare it.</summary>
    Private Shared ReadOnly MemberIndex As New Lazy(Of Dictionary(Of String, List(Of Type)))(
        Function()
            Dim index As New Dictionary(Of String, List(Of Type))(StringComparer.OrdinalIgnoreCase)
            For Each t In InteropTypes.Value.Values.Where(Function(x) x.IsInterface AndAlso x.Name.StartsWith("Ipfc", StringComparison.Ordinal))
                For Each m In t.GetMembers().Where(Function(x) TypeOf x Is PropertyInfo OrElse (TypeOf x Is MethodInfo AndAlso Not CType(x, MethodInfo).IsSpecialName))
                    Dim list As List(Of Type) = Nothing
                    If Not index.TryGetValue(m.Name, list) Then
                        list = New List(Of Type)
                        index(m.Name) = list
                    End If
                    If Not list.Contains(t) Then list.Add(t)
                Next
            Next
            Return index
        End Function)

    Private Shared ReadOnly ApiAllow As New Lazy(Of ApiAllowlist)(
        Function()
            Dim file = IO.Path.Combine(AppContext.BaseDirectory, "vbapi-allowlist.json")
            If Not IO.File.Exists(file) Then
                Throw New CreoException(ErrorCode.NotSupportedByBackend, "vbapi-allowlist.json is missing next to the server.",
                    "Run tools/make-vbapi-allowlist.ps1 and rebuild, or use the curated tools.")
            End If
            Return ApiAllowlist.Parse(IO.File.ReadAllText(file))
        End Function)

    ' ---------------------------------------------------------------- vbapi_describe

    Public Function DescribeApiAsync(type As String, search As String, ct As CancellationToken) As Task(Of ApiTypeInfo) Implements Core.ICreoBackend.DescribeApiAsync
        ' Metadata only: no Creo call, so it works without a session and does not need the worker thread.
        _log.LogInformation("vbapi_describe {Type} {Search}", type, search)
        Return Task.FromResult(DescribeApi(type, search))
    End Function

    Private Shared Function DescribeApi(type As String, search As String) As ApiTypeInfo
        If Not String.IsNullOrWhiteSpace(search) Then
            Dim q = search.Trim()
            Dim hits As New List(Of String)
            hits.AddRange(InteropTypes.Value.Keys.Where(Function(k) k.Contains(q, StringComparison.OrdinalIgnoreCase) AndAlso (k.StartsWith("Ipfc", StringComparison.OrdinalIgnoreCase) OrElse k.StartsWith("Epfc", StringComparison.OrdinalIgnoreCase))).OrderBy(Function(k) k.Length))
            For Each kv In MemberIndex.Value.Where(Function(x) x.Key.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(Function(x) x.Key)
                hits.AddRange(kv.Value.Select(Function(x) $"{x.Name}.{kv.Key}"))
            Next
            Dim warnings As List(Of String) = Nothing
            If hits.Count > 80 Then warnings = New List(Of String) From {$"{hits.Count} hits, the first 80 are shown: search for a longer text."}
            Return New ApiTypeInfo With {.Kind = "search", .Matches = hits.Take(80).ToList(), .Warnings = warnings}
        End If
        If String.IsNullOrWhiteSpace(type) Then
            Throw New CreoException(ErrorCode.InvalidArgument, "Give type or search.", "e.g. type IpfcModel, or search Sheet.")
        End If
        Dim t = FindApiType(type.Trim())
        If t Is Nothing Then
            Dim like1 = InteropTypes.Value.Keys.Where(Function(k) k.Contains(type.Trim(), StringComparison.OrdinalIgnoreCase)).OrderBy(Function(k) k.Length).Take(15).ToList()
            Throw New CreoException(ErrorCode.InvalidArgument, $"The VB API has no type '{type}'.",
                If(like1.Count = 0, "Search with vbapi_describe(search: ...), e.g. search Sheet.", $"Close names: {String.Join(", ", like1)}."))
        End If
        If t.IsEnum Then
            Dim values = [Enum].GetNames(t).Select(Function(n) New ApiMemberInfo With {.Name = n, .Kind = "value", .Type = Convert.ToInt64([Enum].Parse(t, n)).ToString(Globalization.CultureInfo.InvariantCulture)}).ToList()
            Return New ApiTypeInfo With {.Type = t.Name, .Kind = "enum", .Members = values}
        End If
        Dim members As New List(Of ApiMemberInfo)
        For Each p In t.GetProperties().OrderBy(Function(x) x.Name)
            Dim idx = p.GetIndexParameters()
            members.Add(New ApiMemberInfo With {
                .Name = p.Name, .Kind = "property", .Type = FriendlyName(p.PropertyType),
                .Parameters = If(idx.Length = 0, Nothing, idx.Select(Function(x) $"{FriendlyName(x.ParameterType)} {x.Name}").ToList()),
                .Settable = p.CanWrite, .Access = If(p.CanRead, AccessText(t, p.Name), "blocked")})
        Next
        For Each m In t.GetMethods().Where(Function(x) Not x.IsSpecialName AndAlso x.DeclaringType Is t).OrderBy(Function(x) x.Name)
            members.Add(New ApiMemberInfo With {
                .Name = m.Name, .Kind = "method", .Type = FriendlyName(m.ReturnType),
                .Parameters = m.GetParameters().Select(Function(x) $"{FriendlyName(x.ParameterType)} {x.Name}{If(x.IsOptional, " (optional)", "")}").ToList(),
                .Access = AccessText(t, m.Name)})
        Next
        Dim implements1 = t.GetInterfaces().Select(Function(x) x.Name).Where(Function(n) n.StartsWith("Ipfc", StringComparison.Ordinal)).ToList()
        Return New ApiTypeInfo With {
            .Type = t.Name, .Kind = If(t.IsInterface, "interface", "class"), .Members = members,
            .Implements = If(implements1.Count = 0, Nothing, implements1),
            .Warnings = New List(Of String) From {
                "Only this type's own members are listed: the interop has no inheritance, so a part's IpfcModel and IpfcSolid members are under those types. vbapi_get finds a member on any type the object supports."}}
    End Function

    Private Shared Function FindApiType(name As String) As Type
        Dim t As Type = Nothing
        For Each candidate In {name, "Ipfc" & name, If(name.StartsWith("pfc", StringComparison.OrdinalIgnoreCase), "I" & name, Nothing), "Epfc" & name, "Cpfc" & name}
            If candidate IsNot Nothing AndAlso InteropTypes.Value.TryGetValue(candidate, t) Then Return t
        Next
        Return Nothing
    End Function

    Private Shared Function AccessText(t As Type, member As String) As String
        Select Case ApiAllow.Value.Check(t.Name, member).Access
            Case ApiAccess.Allowed : Return "allowed"
            Case ApiAccess.Review : Return "review"
            Case Else : Return "blocked"
        End Select
    End Function

    Private Shared Function FriendlyName(t As Type) As String
        If t Is Nothing Then Return Nothing
        If t Is GetType(Void) Then Return "void"
        If t Is GetType(Integer) Then Return "int"
        If t Is GetType(Double) Then Return "double"
        If t Is GetType(String) Then Return "string"
        If t Is GetType(Boolean) Then Return "bool"
        If t Is GetType(Object) Then Return "object"
        If t.IsByRef Then Return FriendlyName(t.GetElementType())
        Return t.Name
    End Function

    ' ---------------------------------------------------------------- vbapi_get

    Public Function ApiGetAsync(model As String, path As String, offset As Integer, limit As Integer, ct As CancellationToken) As Task(Of ApiGetResult) Implements Core.ICreoBackend.ApiGetAsync
        Dim parsed = ApiPath.Parse(path)
        If offset < 0 Then Throw New CreoException(ErrorCode.InvalidArgument, $"offset {offset} is negative.", "Use 0 for the first item.")
        If limit < 1 OrElse limit > 200 Then Throw New CreoException(ErrorCode.InvalidArgument, $"limit {limit} is out of range.", "Use 1 to 200 (default 50).")
        Dim allow = ApiAllow.Value
        Return RunAsync("vbapi_get",
            Function()
                Dim s = Session()
                Dim root As Object
                Dim rootType As Type
                If parsed.Root = "session" Then
                    root = s
                    rootType = GetType(IpfcBaseSession)
                Else
                    root = ResolveModel(s, model)
                    rootType = GetType(IpfcModel)
                End If
                Dim cur = root
                Dim curType = rootType
                Dim walked = parsed.Root
                For Each st In parsed.Steps
                    If cur Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{walked} is null (not found), so .{st.Name} cannot be read.", "Check the earlier part of the path, e.g. the name you looked up.")
                    End If
                    Dim r = ApiStepValue(s, root, cur, curType, st, walked, allowReview:=False)
                    cur = r.Value
                    curType = r.Type
                    walked &= If(st.Name = "Item" AndAlso st.Args IsNot Nothing AndAlso st.Args.Count = 1, $"[{st.Args(0).Text}]", "." & st.Name & If(st.Args Is Nothing, "", "(…)"))
                Next
                Return ApiResult(path.Trim(), cur, curType, offset, limit)
            End Function, ct, New With {model, path, offset, limit})
    End Function

    ''' <summary>One step: find the member on a type the object supports, check the allowlist, call it.</summary>
    Private Function ApiStepValue(s As IpfcBaseSession, root As Object, cur As Object, curType As Type, st As ApiStep, walked As String,
                                  allowReview As Boolean) As (Value As Object, Type As Type)
        Dim declaring As List(Of Type) = Nothing
        If Not MemberIndex.Value.TryGetValue(st.Name, declaring) Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"No VB API type has a member '{st.Name}' ({walked}).",
                $"See the members with vbapi_describe(type: ""{curType.Name}""), or search with vbapi_describe(search: ""{st.Name}"").")
        End If
        Dim supported = SupportedTypes(declaring, cur, curType)
        If supported.Count = 0 Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"{walked} ({FriendlyName(curType)}) has no member '{st.Name}'.",
                $"'{st.Name}' is a member of {String.Join(", ", declaring.Take(6).Select(Function(t) t.Name))}. See vbapi_describe(type: ""{curType.Name}"").")
        End If
        Dim refusal As String = Nothing
        For Each t In supported
            Dim memberName = t.GetMember(st.Name, BindingFlags.Public Or BindingFlags.Instance Or BindingFlags.IgnoreCase).FirstOrDefault()?.Name
            If memberName Is Nothing Then Continue For
            Dim check = ApiAllow.Value.Check(t.Name, memberName)
            If check.Access <> ApiAccess.Allowed AndAlso Not (allowReview AndAlso check.Access = ApiAccess.Review) Then
                refusal = $"{t.Name}.{memberName} {check.Why}"
                Continue For
            End If
            Return CallApiMember(s, root, cur, t, memberName, st, walked)
        Next
        Throw New CreoException(ErrorCode.NotAllowed, $"vbapi_get does not call {refusal}.",
            "Use a curated tool for changes; a member waiting for review can be approved by the user in vbapi-allowlist.json (review → approved).")
    End Function

    ''' <summary>Of the types that declare a member, those the object supports: the declared type first, then others (QueryInterface on the COM object).</summary>
    Private Shared Function SupportedTypes(declaring As List(Of Type), cur As Object, curType As Type) As List(Of Type)
        Dim own As New HashSet(Of Type)
        If curType.IsInterface Then own.Add(curType)
        For Each i In curType.GetInterfaces()
            own.Add(i)
        Next
        Return declaring.Where(Function(t) own.Contains(t)).Concat(declaring.Where(Function(t) Not own.Contains(t) AndAlso t.IsInstanceOfType(cur))).ToList()
    End Function

    ' ---------------------------------------------------------------- vbapi_call (test mode)

    Public Function ApiCallAsync(model As String, path As String, value As ApiArg, ct As CancellationToken) As Task(Of ApiCallResult) Implements Core.ICreoBackend.ApiCallAsync
        If Not _options.TestMode Then
            Throw New CreoException(ErrorCode.NotAllowed, "vbapi_call works only in test mode, and test mode is off.",
                "Use the curated tools. The user can turn test mode on for test files (CREOMCP_TESTMODE=true; CREOMCP_TESTFOLDER, default test inside the work folder) and restart the server.")
        End If
        Dim folder = TestModeRules.ResolveFolder(_workFolder.Root, _options.TestFolder)
        Dim parsed = ApiPath.Parse(path)
        If parsed.Steps.Count = 0 Then
            Throw New CreoException(ErrorCode.InvalidArgument, $"path '{path}' names no member to call.", "End it with the method or property, e.g. model.ListItems(EpfcITEM_DIMENSION)[0].Value with value 12.")
        End If
        Dim last = parsed.Steps(parsed.Steps.Count - 1)
        If value IsNot Nothing AndAlso last.Args IsNot Nothing Then
            Throw New CreoException(ErrorCode.InvalidArgument, "value sets a property: end the path with the property's name, without ( ).", "e.g. path model.ListItems(EpfcITEM_DIMENSION)[0].Value with value 12.")
        End If
        Return RunAsync("vbapi_call",
            Function()
                Dim s = Session()
                Dim root As Object
                Dim curType As Type
                Dim owner As IpfcModel = Nothing
                If parsed.Root = "session" Then
                    root = s
                    curType = GetType(IpfcBaseSession)
                Else
                    owner = ResolveModel(s, model)
                    root = owner
                    curType = GetType(IpfcModel)
                End If
                Dim cur = root
                Dim walked = parsed.Root
                For i = 0 To parsed.Steps.Count - 2
                    Dim st = parsed.Steps(i)
                    If cur Is Nothing Then
                        Throw New CreoException(ErrorCode.InvalidArgument, $"{walked} is null (not found), so .{st.Name} cannot be read.", "Check the earlier part of the path.")
                    End If
                    ' The way to the target: reads only (allowed ones, and those waiting for review, which are reads too).
                    Dim r = ApiStepValue(s, root, cur, curType, st, walked, allowReview:=True)
                    cur = r.Value
                    curType = r.Type
                    If cur IsNot Nothing AndAlso GetType(IpfcModel).IsInstanceOfType(cur) Then owner = CType(cur, IpfcModel)
                    walked &= If(st.Name = "Item" AndAlso st.Args IsNot Nothing AndAlso st.Args.Count = 1, $"[{st.Args(0).Text}]", "." & st.Name & If(st.Args Is Nothing, "", "(…)"))
                Next
                If cur Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{walked} is null (not found), so .{last.Name} cannot be called.", "Check the earlier part of the path.")
                End If

                ' The target member, on a type the object supports.
                Dim declaring As List(Of Type) = Nothing
                If Not MemberIndex.Value.TryGetValue(last.Name, declaring) Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"No VB API type has a member '{last.Name}'.", $"See vbapi_describe(type: ""{curType.Name}"").")
                End If
                Dim target As Type = Nothing
                Dim memberName As String = Nothing
                For Each t In SupportedTypes(declaring, cur, curType)
                    memberName = t.GetMember(last.Name, BindingFlags.Public Or BindingFlags.Instance Or BindingFlags.IgnoreCase).FirstOrDefault()?.Name
                    If memberName IsNot Nothing Then
                        target = t
                        Exit For
                    End If
                Next
                If target Is Nothing Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{walked} ({FriendlyName(curType)}) has no member '{last.Name}'.", $"See vbapi_describe(type: ""{curType.Name}"").")
                End If
                Dim blocked = TestModeRules.AlwaysBlockedReason(target.Name, memberName)
                If blocked IsNot Nothing Then
                    Throw New CreoException(ErrorCode.NotAllowed, $"vbapi_call does not call {target.Name}.{memberName}: {blocked}.", "This stays blocked in test mode too.")
                End If
                If owner Is Nothing Then
                    Throw New CreoException(ErrorCode.NotAllowed, $"{walked} belongs to no model, so vbapi_call does not change it.",
                        "Test mode changes only objects of a model whose file is in the test folder: start the path at model, or go through a model.")
                End If
                Dim origin = TryCast(owner.Origin, String)
                If String.IsNullOrWhiteSpace(origin) OrElse Not TestModeRules.IsInside(folder, origin) Then
                    Throw New CreoException(ErrorCode.NotAllowed,
                        $"{owner.FileName} is not in the test folder {folder} ({If(String.IsNullOrWhiteSpace(origin), "it was never saved", "it is at " & origin)}); nothing was changed.",
                        "Copy the file into the test folder and open it from there with open_model.")
                End If
                Dim allArgs = If(last.Args, CType(Array.Empty(Of ApiArg)(), IReadOnlyList(Of ApiArg))).ToList()
                If value IsNot Nothing Then allArgs.Add(value)
                For Each a In allArgs
                    If a.Kind = ApiArgKind.String Then TestModeRules.CheckPathArgument(a.Text, folder, $"{target.Name}.{memberName}")
                Next

                Dim before = FeatureIdsOf(owner)
                Dim result As Object = Nothing
                Dim resultType As Type = GetType(Void)
                ' Relative file names (Save, Copy, exports) land in the test folder; the user's working directory comes back after.
                Dim previous = s.GetCurrentDirectory()
                s.ChangeDirectory(folder)
                Try
                    If value IsNot Nothing Then
                        Dim prop = target.GetProperty(memberName)
                        If prop Is Nothing OrElse Not prop.CanWrite OrElse prop.GetIndexParameters().Length > 0 Then
                            Throw New CreoException(ErrorCode.InvalidArgument, $"{target.Name}.{memberName} is not a property that can be set.", "Call a method instead (no value); see vbapi_describe.")
                        End If
                        Try
                            prop.SetValue(cur, ConvertApiArg(value, prop.PropertyType, root, $"{target.Name}.{memberName}"))
                        Catch ex As TargetInvocationException When ex.InnerException IsNot Nothing
                            Throw CreoErrors.Translate(ex.InnerException, $"{walked}.{memberName}")
                        End Try
                    Else
                        Dim r = CallApiMember(s, root, cur, target, memberName, last, walked)
                        result = r.Value
                        resultType = r.Type
                    End If
                Finally
                    s.ChangeDirectory(previous)
                End Try
                Dim added = FeatureIdsOf(owner).Except(before).ToList()
                Dim warnings As New List(Of String)
                If GetType(IpfcSolid).IsInstanceOfType(owner) Then warnings.Add("Not regenerated: call regenerate to apply the change and see whether every feature still builds.")
                warnings.Add("vbapi_call has no automatic undo (only new features can be deleted). The file on disk changes only when saved.")
                Dim shown = If(resultType Is GetType(Void) OrElse resultType Is Nothing, Nothing, ApiResult(path.Trim(), result, resultType, 0, 50))
                Return New ApiCallResult With {
                    .Path = path.Trim(), .Model = owner.FileName, .Type = shown?.Type, .Value = shown?.Value, .Count = shown?.Count, .Items = shown?.Items,
                    .Modified = owner.IsModified, .NewFeatureIds = If(added.Count = 0, Nothing, added),
                    .Undo = If(added.Count = 0, Nothing, New UndoCall("delete_feature", New Dictionary(Of String, Object) From {{"model", owner.FileName}, {"feature_id", added.Min()}})),
                    .Warnings = warnings}
            End Function, ct, New With {model, path, .value = If(value Is Nothing, Nothing, value.Text)})
    End Function

    Private Function FeatureIdsOf(m As IpfcModel) As List(Of Integer)
        Dim ids As New List(Of Integer)
        If Not GetType(IpfcSolid).IsInstanceOfType(m) Then Return ids
        Try
            Dim items = CType(CObj(m), IpfcModelItemOwner).ListItems(EpfcModelItemType.EpfcITEM_FEATURE)
            If items IsNot Nothing Then
                For i = 0 To items.Count - 1
                    ids.Add(items.Item(i).Id)
                Next
            End If
        Catch ex As Exception
            _log.LogDebug(ex, "Feature ids not readable")
        End Try
        Return ids
    End Function

    Private Function CallApiMember(s As IpfcBaseSession, root As Object, cur As Object, t As Type, name As String, st As ApiStep, walked As String) As (Value As Object, Type As Type)
        Dim args = If(st.Args, CType(Array.Empty(Of ApiArg)(), IReadOnlyList(Of ApiArg)))
        Try
            Dim p = t.GetProperty(name)
            If p IsNot Nothing Then
                Dim idx = p.GetIndexParameters()
                If args.Count <> idx.Length Then
                    Throw New CreoException(ErrorCode.InvalidArgument, $"{t.Name}.{name} takes {idx.Length} index argument(s), {args.Count} given ({walked}).",
                        If(idx.Length = 0, $"Write .{name} without arguments.", $"Give {String.Join(", ", idx.Select(Function(x) $"{FriendlyName(x.ParameterType)} {x.Name}"))}."))
                End If
                Dim values = idx.Select(Function(x, i) ConvertApiArg(args(i), x.ParameterType, root, $"{t.Name}.{name}")).ToArray()
                Return (If(values.Length = 0, p.GetValue(cur), p.GetValue(cur, values)), p.PropertyType)
            End If
            Dim candidates = t.GetMethods().Where(Function(m) String.Equals(m.Name, name, StringComparison.Ordinal) AndAlso Not m.IsSpecialName).ToList()
            ' A missing object (Variant) argument is passed as null: Creo reads it as "none" (e.g. the current model).
            Dim method = candidates.FirstOrDefault(Function(m) args.Count <= m.GetParameters().Length AndAlso
                args.Count >= m.GetParameters().Count(Function(x) Not x.IsOptional AndAlso x.ParameterType IsNot GetType(Object)))
            If method Is Nothing Then
                Dim sig = String.Join(" | ", candidates.Select(Function(m) $"{name}({String.Join(", ", m.GetParameters().Select(Function(x) $"{FriendlyName(x.ParameterType)} {x.Name}"))})"))
                Throw New CreoException(ErrorCode.InvalidArgument, $"{t.Name}.{name} does not take {args.Count} argument(s) ({walked}).", $"Signature: {sig}.")
            End If
            Dim ps = method.GetParameters()
            Dim callArgs(ps.Length - 1) As Object
            For i = 0 To ps.Length - 1
                callArgs(i) = If(i < args.Count, ConvertApiArg(args(i), ps(i).ParameterType, root, $"{t.Name}.{name}"),
                                 If(ps(i).IsOptional, Type.Missing, Nothing))
            Next
            Return (method.Invoke(cur, callArgs), method.ReturnType)
        Catch ex As TargetInvocationException When ex.InnerException IsNot Nothing
            Throw CreoErrors.Translate(ex.InnerException, $"{walked}.{name}")
        End Try
    End Function

    Private Shared Function ConvertApiArg(a As ApiArg, target As Type, root As Object, member As String) As Object
        Dim tt = If(target.IsByRef, target.GetElementType(), target)
        Dim fail = Function() New CreoException(ErrorCode.InvalidArgument, $"{member}: '{a.Text}' does not fit a {FriendlyName(tt)} argument.",
            If(tt.IsEnum, $"Use a value of {tt.Name}, e.g. {String.Join(", ", [Enum].GetNames(tt).Take(4))}.", "Give a number, a ""text"", true/false, or an enum name."))
        Select Case a.Kind
            Case ApiArgKind.Null
                Return Nothing
            Case ApiArgKind.Bool
                If tt Is GetType(Boolean) OrElse tt Is GetType(Object) Then Return a.Text = "true"
            Case ApiArgKind.String
                If tt Is GetType(String) OrElse tt Is GetType(Object) Then Return a.Text
                If tt.IsEnum Then Return EnumValue(tt, a.Text, fail)
            Case ApiArgKind.Number
                Dim v = a.Number
                Dim whole = Math.Abs(v - Math.Round(v)) < 0.000000001
                If tt Is GetType(Double) Then Return v
                If tt Is GetType(Single) Then Return CSng(v)
                If (tt Is GetType(Integer) OrElse tt Is GetType(Short) OrElse tt Is GetType(Long)) AndAlso whole Then Return Convert.ChangeType(CLng(v), tt, Globalization.CultureInfo.InvariantCulture)
                If tt.IsEnum AndAlso whole Then Return [Enum].ToObject(tt, CInt(v))
                If tt Is GetType(Object) Then Return If(whole, CObj(CInt(v)), CObj(v))
            Case ApiArgKind.Name
                If tt.IsEnum Then Return EnumValue(tt, a.Text, fail)
                If String.Equals(a.Text, "model", StringComparison.OrdinalIgnoreCase) OrElse String.Equals(a.Text, "session", StringComparison.OrdinalIgnoreCase) Then
                    If tt.IsInstanceOfType(root) Then Return root
                End If
                If tt Is GetType(Integer) OrElse tt Is GetType(Object) Then
                    ' Many members take an enum as int or object (Variant): find the name in the Epfc enums.
                    For Each e In InteropTypes.Value.Values.Where(Function(x) x.IsEnum)
                        Dim hit = [Enum].GetNames(e).FirstOrDefault(Function(n) String.Equals(n, a.Text, StringComparison.OrdinalIgnoreCase))
                        If hit IsNot Nothing Then Return Convert.ToInt32([Enum].Parse(e, hit), Globalization.CultureInfo.InvariantCulture)
                    Next
                End If
        End Select
        Throw fail()
    End Function

    Private Shared Function EnumValue(t As Type, text As String, fail As Func(Of CreoException)) As Object
        For Each candidate In {text, "Epfc" & text}
            Dim hit = [Enum].GetNames(t).FirstOrDefault(Function(n) String.Equals(n, candidate, StringComparison.OrdinalIgnoreCase))
            If hit IsNot Nothing Then Return [Enum].Parse(t, hit)
        Next
        Throw fail()
    End Function

    ' ---------------------------------------------------------------- results

    Private Function ApiResult(path As String, value As Object, declared As Type, offset As Integer, limit As Integer) As ApiGetResult
        If value Is Nothing Then Return New ApiGetResult With {.Path = path, .Type = FriendlyName(declared), .Value = Nothing}
        Dim seq = SequenceOf(value, declared)
        If seq.Count IsNot Nothing Then
            Dim count = CInt(seq.Count.GetValue(value))
            Dim items As New List(Of Object)
            For i = offset To Math.Min(count, offset + limit) - 1
                Dim item As Object = Nothing
                Try
                    item = seq.Item.GetValue(value, {i})
                Catch ex As Exception
                    item = New Dictionary(Of String, Object) From {{"error", CreoErrors.Translate(If(ex.InnerException, ex), $"item {i}").Message}}
                End Try
                items.Add(Simple(item, seq.Item.PropertyType, summarize:=True))
            Next
            Dim warnings As List(Of String) = Nothing
            If offset + limit < count Then warnings = New List(Of String) From {$"{count} items; this page has {items.Count} from {offset}. Ask for the next page with offset {offset + limit}."}
            Return New ApiGetResult With {.Path = path, .Type = FriendlyName(declared), .Count = count, .Offset = offset, .Items = items,
                .Truncated = offset + limit < count, .Warnings = warnings}
        End If
        Return New ApiGetResult With {.Path = path, .Type = FriendlyName(declared), .Value = Simple(value, declared, summarize:=True)}
    End Function

    ''' <summary>Count and Item of a list type (CpfcFeatures, Cstringseq, ...), or nothing.</summary>
    Private Shared Function SequenceOf(value As Object, declared As Type) As (Count As PropertyInfo, Item As PropertyInfo)
        If value Is Nothing OrElse value.GetType().IsPrimitive OrElse TypeOf value Is String Then Return (Nothing, Nothing)
        Dim types As New List(Of Type)
        If declared IsNot Nothing Then
            types.Add(declared)
            types.AddRange(declared.GetInterfaces())
        End If
        For Each t In types
            Dim count = t.GetProperty("Count")
            Dim item = t.GetProperties().FirstOrDefault(Function(p) p.Name = "Item" AndAlso p.GetIndexParameters().Length = 1)
            If count IsNot Nothing AndAlso item IsNot Nothing Then Return (count, item)
        Next
        Return (Nothing, Nothing)
    End Function

    ''' <summary>A value for JSON: numbers, text, bools, enum names; an object as its type and simple properties.</summary>
    Private Function Simple(value As Object, declared As Type, summarize As Boolean) As Object
        If value Is Nothing Then Return Nothing
        If declared IsNot Nothing AndAlso declared.IsEnum Then
            Dim name = [Enum].GetName(declared, value)
            Return If(name, value)
        End If
        If TypeOf value Is String Then
            Dim text = CStr(value)
            Return If(text.Length > MaxText, text.Substring(0, MaxText) & "…", text)
        End If
        If value.GetType().IsPrimitive OrElse TypeOf value Is Decimal Then Return value
        If value.GetType().IsEnum Then Return value.ToString()
        If Not summarize Then Return Nothing
        Return Summary(value, declared)
    End Function

    Private Shared ReadOnly PreferredProperties As String() =
        {"Name", "FileName", "FullName", "InstanceName", "Id", "Symbol", "Type", "FeatType", "FeatTypeName", "Status", "Number", "Value", "DimValue", "Label", "Description", "Count"}

    ''' <summary>The object's declared type and up to 14 allowed simple properties (each read on its own; failures are left out).</summary>
    Private Function Summary(value As Object, declared As Type) As Dictionary(Of String, Object)
        Dim result As New Dictionary(Of String, Object) From {{"type", FriendlyName(declared)}}
        Dim sources As New List(Of Type)
        If declared IsNot Nothing Then
            If declared.IsInterface Then sources.Add(declared)
            sources.AddRange(declared.GetInterfaces().Where(Function(i) i.Name.StartsWith("Ipfc", StringComparison.Ordinal)))
        End If
        For Each extra In {GetType(IpfcNamedModelItem), GetType(IpfcModelItem), GetType(IpfcFeature), GetType(IpfcModel), GetType(IpfcBaseDimension), GetType(IpfcBaseParameter)}
            If Not sources.Contains(extra) AndAlso extra.IsInstanceOfType(value) Then sources.Add(extra)
        Next
        Dim props = sources.SelectMany(Function(t) t.GetProperties().Select(Function(p) (T:=t, P:=p))).
            Where(Function(x) x.P.CanRead AndAlso x.P.GetIndexParameters().Length = 0 AndAlso IsSimple(x.P.PropertyType)).
            GroupBy(Function(x) x.P.Name).Select(Function(g) g.First()).
            OrderBy(Function(x) If(Array.IndexOf(PreferredProperties, x.P.Name) < 0, 100, Array.IndexOf(PreferredProperties, x.P.Name))).ThenBy(Function(x) x.P.Name).ToList()
        For Each x In props
            If result.Count > SummaryProperties Then Exit For
            If ApiAllow.Value.Check(x.T.Name, x.P.Name).Access <> ApiAccess.Allowed Then Continue For
            Try
                Dim key = ToSnake(x.P.Name)
                If key = "type" Then key = "item_type"   ' "type" is the declared type of the object
                result(key) = Simple(x.P.GetValue(value), x.P.PropertyType, summarize:=False)
            Catch ex As Exception
                ' Not every property is readable on every object (XToolkitNotFound and the like): leave it out.
            End Try
        Next
        Return result
    End Function

    Private Shared Function IsSimple(t As Type) As Boolean
        Return t.IsPrimitive OrElse t.IsEnum OrElse t Is GetType(String) OrElse t Is GetType(Decimal)
    End Function

    Private Shared Function ToSnake(name As String) As String
        Dim sb As New Text.StringBuilder()
        For i = 0 To name.Length - 1
            Dim c = name(i)
            If Char.IsUpper(c) AndAlso i > 0 AndAlso (Char.IsLower(name(i - 1)) OrElse (i + 1 < name.Length AndAlso Char.IsLower(name(i + 1)))) Then sb.Append("_"c)
            sb.Append(Char.ToLowerInvariant(c))
        Next
        Return sb.ToString()
    End Function

End Class
