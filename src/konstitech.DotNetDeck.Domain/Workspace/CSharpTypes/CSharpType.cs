using System.Collections.Frozen;

namespace konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;

public static class CSharpType
{
    private const int MaximumNameLength = 128;
    private const string SourceTemplate = "namespace {0};\n\npublic {1} {2}\n{{\n}}\n";
    private static readonly FrozenSet<string> Keywords = new[]
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while", "var", "dynamic", "nint", "nuint", "record", "file",
        "required", "scoped", "allows", "field"
    }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> Devices = new[]
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6",
        "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static CSharpTypeIssue Render(CSharpTypeDraft draft, string? @namespace, out string? source)
    {
        source = null;
        string? kind = draft.Kind switch
        {
            CSharpTypeKind.Class => "class",
            CSharpTypeKind.Record => "record",
            CSharpTypeKind.Interface => "interface",
            CSharpTypeKind.Struct => "struct",
            _ => null
        };
        if (kind is null) return CSharpTypeIssue.InvalidKind;
        if (!ValidName(draft.Name)) return CSharpTypeIssue.InvalidName;
        if (!ValidNamespace(@namespace)) return CSharpTypeIssue.InvalidNamespace;
        source = string.Format(System.Globalization.CultureInfo.InvariantCulture, SourceTemplate, @namespace, kind, draft.Name);
        return CSharpTypeIssue.None;
    }

    private static bool ValidName(string? name) =>
        name is { Length: > 0 and <= MaximumNameLength } && Identifier(name) && !Devices.Contains(name);

    private static bool ValidNamespace(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        foreach (string part in value.Split('.'))
            if (!Identifier(part)) return false;
        return true;
    }

    private static bool Identifier(string value)
    {
        if (value.Length == 0 || !IdentifierStart(value[0]) || Keywords.Contains(value)) return false;
        foreach (char character in value.AsSpan(1))
            if (!IdentifierStart(character) && !char.IsAsciiDigit(character)) return false;
        return true;
    }

    private static bool IdentifierStart(char value) => char.IsAsciiLetter(value) || value == '_';
}
