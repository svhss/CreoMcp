using System.Text.Json;

namespace CreoMcp.Core.Generic;

public enum ApiAccess
{
    /// <summary>vbapi_get may call it.</summary>
    Allowed,
    /// <summary>Waits for a person's decision (move it to approved in the allowlist file).</summary>
    Review,
    /// <summary>Not a read (an action, a setter, a callback), or denied.</summary>
    Blocked,
}

/// <summary>
/// The members vbapi_get may call: vbapi-allowlist.json, made by tools/make-vbapi-allowlist.ps1 from the interop
/// metadata and reviewed by a person. allow ∪ approved, minus denied.
/// </summary>
public sealed class ApiAllowlist
{
    private readonly HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _denied = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _review = new(StringComparer.OrdinalIgnoreCase);

    public int AllowedCount => _allowed.Count;
    public int ReviewCount => _review.Count;

    public static ApiAllowlist Parse(string json)
    {
        var list = new ApiAllowlist();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("allow", out var allow))
        {
            foreach (var type in allow.EnumerateObject())
                foreach (var member in type.Value.EnumerateArray())
                    list._allowed.Add($"{type.Name}.{member.GetString()}");
        }
        if (root.TryGetProperty("review", out var review))
        {
            foreach (var r in review.EnumerateArray())
            {
                var member = r.GetProperty("member").GetString();
                if (member is not null) list._review[member] = r.TryGetProperty("why", out var why) ? why.GetString() ?? "" : "";
            }
        }
        if (root.TryGetProperty("approved", out var approved))
        {
            foreach (var a in approved.EnumerateArray())
            {
                var member = a.GetString();
                if (member is null) continue;
                list._allowed.Add(member);
                list._review.Remove(member);
            }
        }
        if (root.TryGetProperty("denied", out var denied))
        {
            foreach (var d in denied.EnumerateArray())
                if (d.GetString() is { } member) list._denied.Add(member);
        }
        return list;
    }

    /// <summary>Access of Type.Member (e.g. IpfcModel.ListParams), with the reason when it is not allowed.</summary>
    public (ApiAccess Access, string? Why) Check(string type, string member)
    {
        var key = $"{type}.{member}";
        if (_denied.Contains(key)) return (ApiAccess.Blocked, "denied in vbapi-allowlist.json");
        if (_allowed.Contains(key)) return (ApiAccess.Allowed, null);
        if (_review.TryGetValue(key, out var why)) return (ApiAccess.Review, $"waits for review in vbapi-allowlist.json ({why})");
        return (ApiAccess.Blocked, "not a read-only member (only Get/List/Is/... methods and property reads without side effects are allowed)");
    }
}
