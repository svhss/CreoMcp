namespace CreoMcp.Core.Session;

/// <summary>The startup grace period before the first connect to a new Creo session.</summary>
public static class CreoStartup
{
    /// <summary>Seconds left to wait before connecting, or 0 when Creo is old enough (or the start time is unknown).</summary>
    public static int SecondsToWait(DateTime? creoStarted, DateTime now, int graceSeconds)
    {
        if (creoStarted is null || graceSeconds <= 0) return 0;
        var left = graceSeconds - (now - creoStarted.Value).TotalSeconds;
        return left <= 0 ? 0 : (int)Math.Ceiling(left);
    }
}
