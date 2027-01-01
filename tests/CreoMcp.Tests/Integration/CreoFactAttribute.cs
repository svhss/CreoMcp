namespace CreoMcp.Tests.Integration;

/// <summary>
/// A test that needs a running Creo Parametric 12.4 session. Skipped unless CREOMCP_IT=1.
/// Run: $env:CREOMCP_IT='1'; dotnet test --filter Category=Creo
/// </summary>
public sealed class CreoFactAttribute : FactAttribute
{
    public CreoFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CREOMCP_IT") != "1")
        {
            Skip = "Needs a running Creo session; set CREOMCP_IT=1.";
        }
    }
}
