using CreoMcp.Core.Errors;
using CreoMcp.Core.Profile;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Host;

/// <summary>Hands the user profile to the AI along with other results. A profile that cannot be read never fails a tool.</summary>
public sealed class ProfileText(UserProfile profile, ILogger<ProfileText> log)
{
    private const string General = "Tools for the user's running Creo Parametric session. Call creo_status first in a conversation: " +
                                   "it also returns the user's standing preferences (user profile), which you follow without being asked again.";

    public void EnsureExists()
    {
        try
        {
            profile.EnsureExists();
        }
        catch (CreoException ex)
        {
            log.LogWarning(ex, "User profile not created");
        }
    }

    /// <summary>The MCP server instructions: what the server is, and the profile as it is now.</summary>
    public string Instructions() => Text() is { } text ? $"{General}\n\n{text}" : General;

    /// <summary>The profile as extra content for a tool result; nothing when it holds no preferences.</summary>
    public IEnumerable<ContentBlock>? Content() => Text() is { } text ? [new TextContentBlock { Text = text }] : null;

    private string? Text()
    {
        try
        {
            return UserProfile.ForAi(profile.Read());
        }
        catch (CreoException ex)
        {
            log.LogWarning(ex, "User profile not readable");
            return null;
        }
    }
}
