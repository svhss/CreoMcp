using System.Globalization;
using System.Text;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Generic;

public enum ApiArgKind { Number, String, Bool, Null, Name }

/// <summary>A literal argument: a number, "text", true/false, null, or a name (an enum value such as EpfcITEM_DIMENSION, or the root model/session).</summary>
public sealed record ApiArg(ApiArgKind Kind, string Text)
{
    public double Number => double.Parse(Text, CultureInfo.InvariantCulture);
}

/// <summary>One step of a path: a property or method, with arguments when it is called (Args null for a plain property).</summary>
public sealed record ApiStep(string Name, IReadOnlyList<ApiArg>? Args);

/// <summary>
/// A read path for vbapi_get: root, then steps, e.g. <c>model.GetParam("PART_NUMBER").Value</c> or
/// <c>model.ListFeatures()[3].FeatType</c>. <c>[n]</c> is short for <c>.Item(n)</c>.
/// </summary>
public sealed record ApiPath(string Root, IReadOnlyList<ApiStep> Steps)
{
    public static readonly string[] Roots = ["session", "model"];

    public static ApiPath Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new CreoException(ErrorCode.InvalidArgument, "path is empty.", "Start with model or session, e.g. model.ListParams() or session.ConnectionId.");
        var s = text.Trim();
        var i = 0;
        string Ident()
        {
            var start = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
            if (i == start) throw Bad($"a name was expected at position {start + 1}");
            return s[start..i];
        }
        CreoException Bad(string what) => new(ErrorCode.InvalidArgument, $"path '{s}': {what}.",
            "Write it like model.GetParam(\"PART_NUMBER\").Value or model.ListFeatures()[0].Number; strings in double quotes.");
        void SkipSpaces() { while (i < s.Length && s[i] == ' ') i++; }

        var root = Ident();
        if (!Roots.Contains(root, StringComparer.OrdinalIgnoreCase))
            throw new CreoException(ErrorCode.InvalidArgument, $"path '{s}' starts with '{root}'.", "Start with model (the model argument or the active model) or session.");
        var steps = new List<ApiStep>();
        while (i < s.Length)
        {
            SkipSpaces();
            if (i >= s.Length) break;
            if (s[i] == '.')
            {
                i++;
                var name = Ident();
                List<ApiArg>? args = null;
                SkipSpaces();
                if (i < s.Length && s[i] == '(')
                {
                    i++;
                    args = [];
                    SkipSpaces();
                    while (i < s.Length && s[i] != ')')
                    {
                        args.Add(Arg());
                        SkipSpaces();
                        if (i < s.Length && s[i] == ',') { i++; SkipSpaces(); }
                        else if (i < s.Length && s[i] != ')') throw Bad($"',' or ')' was expected at position {i + 1}");
                    }
                    if (i >= s.Length) throw Bad("')' is missing");
                    i++;
                }
                steps.Add(new ApiStep(name, args));
            }
            else if (s[i] == '[')
            {
                i++;
                SkipSpaces();
                var start = i;
                while (i < s.Length && char.IsDigit(s[i])) i++;
                if (i == start) throw Bad($"an index was expected at position {start + 1}");
                var index = s[start..i];
                SkipSpaces();
                if (i >= s.Length || s[i] != ']') throw Bad("']' is missing");
                i++;
                steps.Add(new ApiStep("Item", [new ApiArg(ApiArgKind.Number, index)]));
            }
            else throw Bad($"'.' or '[' was expected at position {i + 1}");
        }
        return new ApiPath(root.ToLowerInvariant(), steps);

        ApiArg Arg()
        {
            if (i >= s.Length) throw Bad("an argument is missing");
            var c = s[i];
            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length) i++;
                    sb.Append(s[i++]);
                }
                if (i >= s.Length) throw Bad("a closing \" is missing");
                i++;
                return new ApiArg(ApiArgKind.String, sb.ToString());
            }
            if (char.IsDigit(c) || c == '-' || c == '+' || c == '.')
            {
                var start = i;
                i++;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] is '.' or 'e' or 'E' or '-' or '+')) i++;
                var num = s[start..i];
                if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) throw Bad($"'{num}' is not a number");
                return new ApiArg(ApiArgKind.Number, num);
            }
            var name = Ident();
            return name.ToLowerInvariant() switch
            {
                "true" or "false" => new ApiArg(ApiArgKind.Bool, name.ToLowerInvariant()),
                "null" or "nothing" => new ApiArg(ApiArgKind.Null, "null"),
                _ => new ApiArg(ApiArgKind.Name, name),
            };
        }
    }
}
