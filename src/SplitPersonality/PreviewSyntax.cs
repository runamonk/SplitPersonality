using System.Text.RegularExpressions;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace SplitPersonality;

// The preview starts partway through a file. Only color what we can see on each line.
internal static class PreviewSyntax
{
    private const string Values = """
        (?<String>"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|`[^`]*`)|(?<Number>\b(?:0[xX][\da-fA-F]+|\d+(?:\.\d+)?(?:[Ee][+-]?\d+)?)\b)
        """;
    private const string CComments = @"(?<Comment>//.*|/\*.*?(?:\*/|$))";
    private const string HashComments = @"(?<Comment>#.*)";
    private const string DashComments = @"(?<Comment>--.*)";
    private const string Common = "if|else|for|while|break|continue|return|true|false|null";

    private static Regex Rules(string comments, string words) =>
        new($@"{comments}|{Values}|(?<Keyword>\b(?:{words})\b)", RegexOptions.CultureInvariant);

    private static readonly Regex Code = Rules(CComments, Common +
        "|abstract|as|async|await|bool|boolean|byte|case|catch|char|class|const|decimal|default|do|double|enum|export|extends|finally|float|foreach|from|func|function|implements|import|in|int|interface|internal|is|let|long|namespace|new|object|override|package|partial|private|protected|public|readonly|record|short|static|string|struct|switch|this|throw|try|typeof|using|var|virtual|void|yield");
    private static readonly Regex Python = Rules(HashComments, Common +
        "|and|as|async|await|class|def|elif|except|False|finally|from|import|in|is|lambda|None|not|or|pass|raise|True|try|with|yield");
    private static readonly Regex Shell = Rules(HashComments, $"(?i:{Common}|do|done|elif|fi|then|function|foreach|param|switch|try|catch|export|local)");
    private static readonly Regex Lua = Rules(DashComments, Common + "|and|do|elseif|end|function|in|local|nil|not|or|repeat|then|until");
    private static readonly Regex Sql = Rules(DashComments, "(?i:select|from|where|join|inner|left|right|outer|on|as|and|or|not|null|in|is|insert|into|values|update|set|delete|create|table|drop|order|group|by|having|asc|desc|limit|distinct|case|when|then|else|end|union|all)");
    private static readonly Regex Json = Rules(CComments, "true|false|null");
    private static readonly Regex Markup = new(@"(?<Comment><!--.*?(?:-->|$))|(?<Keyword></?[\w:.-]+)|" + Values);

    public static Regex? For(string extension) => extension switch
    {
        "cs" or "c" or "h" or "cpp" or "hpp" or "java" or "js" or "jsx" or "ts" or "tsx" or "mjs" or "go" => Code,
        "py" or "pyw" => Python,
        "ps1" or "psm1" or "sh" or "bash" => Shell,
        "lua" => Lua,
        "sql" => Sql,
        "json" or "jsonc" => Json,
        "html" or "htm" or "xml" or "xaml" or "axaml" or "csproj" or "svg" => Markup,
        _ => null
    };

    public static void AddLine(InlineCollection runs, Regex? syntax, string line, int start, int length)
    {
        var position = 0;
        void AddTo(int end, string? brush = null)
        {
            while (position < end)
            {
                var matched = position >= start && position < start + length;
                var next = position < start ? Math.Min(end, start) : matched ? Math.Min(end, start + length) : end;
                var run = new Run(line[position..next]);
                if (brush != null) run.Bind(Run.ForegroundProperty, new DynamicResourceExtension(brush));
                if (matched)
                {
                    run.FontWeight = FontWeight.Bold;
                    run.TextDecorations = TextDecorations.Underline;
                }
                runs.Add(run);
                position = next;
            }
        }

        if (syntax != null)
        {
            foreach (Match token in syntax.Matches(line))
            {
                AddTo(token.Index);
                AddTo(token.Index + token.Length, token.Groups["Comment"].Success ? "AppCodeCommentBrush" :
                    token.Groups["String"].Success ? "AppCodeStringBrush" :
                    token.Groups["Number"].Success ? "AppCodeNumberBrush" : "AppCodeKeywordBrush");
            }
        }
        AddTo(line.Length);
    }
}
