using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Matgate.Web;

// The one style sheet every page links: the toolkit MatUi (Assets/matui, copied unchanged) and MatGate's own additions
// (Assets/matgate.css, matgate.pages.css). The older rules of the page frame stand between the two halves of MatUi, by layers:
//
//   matui-base   tokens, the accents of the apps, the base (reset, type, focus)
//   mg           MatGate's rules written before it used MatUi - every <style> of the pages says @layer mg
//   matui        the components of MatUi: whatever carries a mat- class looks like MatUi, whatever an older rule says
//   (no layer)   matgate.css and matgate.pages.css, last: what only MatGate has (tabs in the header bar, the desk; the
//                frame of a page), in MatUi's tokens
//
// So a page moves to MatUi by its markup alone, and a rule of the frame that nothing uses any more can go.
internal static partial class MatUiStyles
{
    private static readonly string[] Base = ["tokens", "apps", "base"];
    private static readonly string[] Components = ["shell", "controls", "forms", "pickers", "lists", "dialogs", "layout"];

    internal static readonly byte[] Bytes = Encoding.UTF8.GetBytes(Compose());

    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Bytes))[..12].ToLowerInvariant();

    // The address changes with the content, so the browser may keep the file for good.
    internal static readonly string Href = "/ui/matgate.css?v=" + Hash;

    internal static bool IsCurrent(string? version) => string.Equals(version, Hash, StringComparison.Ordinal);

    // MatUi's icons (matui-icons.svg) by name, for those MatGate has no drawing of its own for.
    private static readonly Dictionary<string, string> Icons = Symbols().Matches(Text("matui/matui-icons.svg"))
        .ToDictionary(symbol => symbol.Groups[1].Value, symbol => symbol.Groups[2].Value.Trim(), StringComparer.Ordinal);

    internal static string? IconPath(string name) => Icons.GetValueOrDefault(name);

    private static string Compose()
    {
        var css = new StringBuilder("@layer matui-base, mg, matui;\n");
        css.Append("@layer matui-base {\n").AppendJoin('\n', Base.Select(part => Read($"matui/matui.{part}.css"))).Append("\n}\n");
        css.Append("@layer matui {\n").AppendJoin('\n', Components.Select(part => Read($"matui/matui.{part}.css"))).Append("\n}\n");
        css.Append(Read("matgate.css")).Append('\n').Append(Read("matgate.pages.css"));
        return css.ToString();
    }

    // Without the comments and the indentation: a third of the files is explanation. In matgate.css § stands for the page
    // while it is the shell of a wide screen, and ¤ for any other page of its own that has the menu column.
    private static string Read(string name) => Indentation().Replace(Comments().Replace(Text(name), ""), "\n")
        .Replace("§", "html[data-shell-layout=\"1\"]:not([data-viewer]):not([data-embedded=\"1\"]):not([data-view-mode=\"minimal\"])", StringComparison.Ordinal)
        .Replace("¤", "html[data-shell-layout=\"0\"]:not([data-viewer]):not([data-embedded=\"1\"]):has(> body > header .shell-nav-row)", StringComparison.Ordinal);

    private static string Text(string name)
    {
        using var stream = typeof(MatUiStyles).Assembly.GetManifestResourceStream("ui/" + name)
            ?? throw new InvalidOperationException("Embedded style sheet missing: " + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex("""<symbol id="mat-i-([a-z0-9-]+)"[^>]*>(.*?)</symbol>""", RegexOptions.Singleline)]
    private static partial Regex Symbols();

    [GeneratedRegex(@"\s*\n\s*")]
    private static partial Regex Indentation();
}
