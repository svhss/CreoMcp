using CreoMcp.Core.Errors;
using CreoMcp.Core.Generic;

namespace CreoMcp.Tests;

public sealed class GenericApiTests
{
    [Fact]
    public void Parse_StepsArgumentsAndIndex()
    {
        var p = ApiPath.Parse("model.GetParam(\"PART_NUMBER\").Value");
        Assert.Equal("model", p.Root);
        Assert.Equal(2, p.Steps.Count);
        Assert.Equal("GetParam", p.Steps[0].Name);
        Assert.Equal(new ApiArg(ApiArgKind.String, "PART_NUMBER"), Assert.Single(p.Steps[0].Args!));
        Assert.Null(p.Steps[1].Args);

        var q = ApiPath.Parse("Model.ListItems(EpfcITEM_DIMENSION)[2].Symbol");
        Assert.Equal("model", q.Root);
        Assert.Equal(ApiArgKind.Name, q.Steps[0].Args![0].Kind);
        Assert.Equal("Item", q.Steps[1].Name);
        Assert.Equal(2, q.Steps[1].Args![0].Number);

        var r = ApiPath.Parse("session.GetConfigOption(\"pro_unit_length\")");
        Assert.Equal("session", r.Root);
        var t = ApiPath.Parse("model.GetSheetScale(1, true, null, -2.5)");
        Assert.Equal([ApiArgKind.Number, ApiArgKind.Bool, ApiArgKind.Null, ApiArgKind.Number], t.Steps[0].Args!.Select(a => a.Kind));
    }

    [Theory]
    [InlineData("")]
    [InlineData("window.Model")]
    [InlineData("model..Name")]
    [InlineData("model.GetParam(\"X\"")]
    [InlineData("model.ListParams()[x]")]
    [InlineData("model Name")]
    public void Parse_Bad_IsInvalidArgument(string path)
        => Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => ApiPath.Parse(path)).Error.Code);

    [Fact]
    public void Allowlist_ReviewApprovedDenied()
    {
        var list = ApiAllowlist.Parse("""
            {"approved": ["IpfcBaseSession.GetModel"], "denied": ["IpfcModel.FileName"],
             "review": [{"member": "IpfcBaseSession.GetModel", "why": "returns a model"}, {"member": "IpfcWindow.Model", "why": "returns a model"}],
             "allow": {"IpfcModel": ["FileName", "ListParams"]}}
            """);
        Assert.Equal(ApiAccess.Allowed, list.Check("IpfcModel", "listparams").Access);
        Assert.Equal(ApiAccess.Blocked, list.Check("IpfcModel", "FileName").Access);
        Assert.Equal(ApiAccess.Allowed, list.Check("IpfcBaseSession", "GetModel").Access);
        Assert.Equal(ApiAccess.Review, list.Check("IpfcWindow", "Model").Access);
        Assert.Equal(ApiAccess.Blocked, list.Check("IpfcModel", "Save").Access);
    }

    [Fact]
    public void Allowlist_TheShippedFile_IsReadOnly()
    {
        var file = Path.Combine(CreoMcp.Tests.Integration.CreoHost.RepoRoot, "src", "CreoMcp.VbApi", "vbapi-allowlist.json");
        var list = ApiAllowlist.Parse(File.ReadAllText(file));
        Assert.True(list.AllowedCount > 1000);
        Assert.Equal(ApiAccess.Allowed, list.Check("IpfcModel", "FileName").Access);
        Assert.Equal(ApiAccess.Allowed, list.Check("IpfcSolid", "ListFeaturesByType").Access);
        foreach (var action in new[] { ("IpfcModel", "Save"), ("IpfcModel", "Erase"), ("IpfcModel", "Backup"), ("IpfcModel", "Delete"),
                     ("IpfcWindow", "Close"), ("IpfcBaseSession", "RetrieveModel"), ("IpfcSolid", "Regenerate"), ("IpfcModel", "Export") })
            Assert.NotEqual(ApiAccess.Allowed, list.Check(action.Item1, action.Item2).Access);
    }

    [Theory]
    [InlineData("IpfcModel", "Delete")]
    [InlineData("IpfcModel", "Erase")]
    [InlineData("IpfcModel", "Backup")]
    [InlineData("IpfcWindow", "Close")]
    [InlineData("IpfcBaseSession", "ChangeDirectory")]
    [InlineData("IpfcBaseSession", "PurgeAll")]
    [InlineData("IpfcSessionActionListener", "OnAfterModelPurge")]
    public void TestMode_AlwaysBlocked(string type, string member) => Assert.NotNull(TestModeRules.AlwaysBlockedReason(type, member));

    [Theory]
    [InlineData("IpfcModel", "Save")]
    [InlineData("IpfcDetailItem", "Delete")]
    [InlineData("IpfcBaseDimension", "Erase")]
    [InlineData("IpfcParameter", "SetScaledValue")]
    public void TestMode_ModelChangesAreNotAlwaysBlocked(string type, string member) => Assert.Null(TestModeRules.AlwaysBlockedReason(type, member));

    [Fact]
    public void TestMode_FolderAndPathArguments()
    {
        Assert.Equal(@"C:\Work\test", TestModeRules.ResolveFolder(@"C:\Work", "test"));
        Assert.Equal("NOT_ALLOWED", Code(() => TestModeRules.ResolveFolder(@"C:\Work", @"C:\Other")));
        Assert.Equal("NOT_ALLOWED", Code(() => TestModeRules.ResolveFolder(@"C:\Work", ".")));
        TestModeRules.CheckPathArgument("copy_1", @"C:\Work\test", "IpfcModel.Copy");
        TestModeRules.CheckPathArgument(@"C:\Work\test\sub\a.prt", @"C:\Work\test", "IpfcModel.Copy");
        Assert.Equal("NOT_ALLOWED", Code(() => TestModeRules.CheckPathArgument(@"C:\Work\other.prt", @"C:\Work\test", "IpfcModel.Copy")));
        Assert.Equal("NOT_ALLOWED", Code(() => TestModeRules.CheckPathArgument(@"..\a.prt", @"C:\Work\test", "IpfcModel.Copy")));
    }

    private static string Code(Action a)
    {
        var e = Assert.Throws<CreoException>(a);
        return System.Text.Json.JsonSerializer.Serialize(e.Error.Code).Trim('"');
    }

    [Theory]
    [InlineData("12", ApiArgKind.Number)]
    [InlineData("\"BASE\"", ApiArgKind.String)]
    [InlineData("true", ApiArgKind.Bool)]
    [InlineData("EpfcITEM_FEATURE", ApiArgKind.Name)]
    public void VbapiCall_ParsesValue(string text, ApiArgKind kind) => Assert.Equal(kind, CreoMcp.Host.Tools.GenericApiTools.ParseValue(text)!.Kind);
}
