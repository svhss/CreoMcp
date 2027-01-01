using System.Runtime.InteropServices;
using CreoMcp.Core.Errors;
using CreoMcp.VbApi;

namespace CreoMcp.Tests;

public class CreoErrorsTests
{
    [Theory]
    [InlineData("pfcExceptions::XToolkitCantModify", "XToolkitCantModify")] // live Creo 12.4 format
    [InlineData("pfcExceptions::XToolkitNotFound", "XToolkitNotFound")]
    [InlineData("pfcXToolkitAmbiguous", "XToolkitAmbiguous")]
    [InlineData("IpfcXToolkitBadInputs", "XToolkitBadInputs")]
    public void Reads_pfc_error_name(string message, string expected)
    {
        Assert.Equal(expected, CreoErrors.PfcErrorName(new COMException(message)));
    }

    [Fact]
    public void Non_pfc_message_has_no_name()
    {
        Assert.Null(CreoErrors.PfcErrorName(new InvalidOperationException("something else")));
    }

    [Fact]
    public void IsPfcError_ignores_case_of_documented_spellings()
    {
        Assert.True(CreoErrors.IsPfcError(new COMException("pfcExceptions::XProeWasNotConnected"), "XProEWasNotConnected"));
    }

    [Fact]
    public void Rpc_failure_is_disconnect_and_negative_hresult_does_not_throw()
    {
        Assert.True(CreoErrors.IsDisconnected(new COMException("rpc", unchecked((int)0x800706BA))));
        Assert.False(CreoErrors.IsDisconnected(new COMException("pfcExceptions::XToolkitCantModify", unchecked((int)0x80020009))));
    }

    [Fact]
    public void Live_format_maps_to_error_code()
    {
        var translated = CreoErrors.Translate(new COMException("pfcExceptions::XToolkitBadInputs"), "test_op");
        Assert.Equal(ErrorCode.InvalidArgument, translated.Error.Code);
    }
}
