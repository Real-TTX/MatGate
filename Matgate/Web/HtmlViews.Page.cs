using System.Text.RegularExpressions;

namespace Matgate.Web;

// The frame every page behind the sign-in shares, in MatUi's markup: where one is (SHELL-08), the title with one line under it
// (SHELL-09), and tables whose cells know their column, so that a row is a card on a phone (TABLE-02). What the frame adds to
// MatUi's own rules stands in Assets/matgate.pages.css.
public sealed partial class HtmlViews
{
    // A step of the way to a page: its name, and where it leads. No address: a place that only the menu opens - a link to it
    // would open MatGate inside its own tab.
    internal readonly record struct Crumb(string Label, string Href = "");

    // The way to the page, its title, and one line about it (subHtml is markup already). The last step is the page itself.
    internal static string PageHead(bool de, IReadOnlyList<Crumb> way, string title, string subHtml = "", string current = "")
    {
        var steps = string.Join("", way.Select(step => step.Href.Length == 0
            ? $"<li>{E(step.Label)}</li>"
            : $"""<li><a href="{A(step.Href)}">{E(step.Label)}</a></li>"""));
        var sub = string.IsNullOrWhiteSpace(subHtml) ? "" : $"""<p class="mat-page__sub">{subHtml}</p>""";
        return $"""
            <nav class="mat-crumbs" aria-label="{A(de ? "Pfad" : "Breadcrumb")}"><ol>{steps}<li aria-current="page">{E(current.Length == 0 ? title : current)}</li></ol></nav>
            <header class="mat-page__head"><div class="mat-page__title"><h1>{E(title)}</h1>{sub}</div></header>
            """;
    }

    // The one line under the title of an area of the administration.
    private static string AdminAreaNote(string area, bool de) => area switch
    {
        "connections" => de ? "Ordner und Verbindungen, und wer sie benutzen darf." : "Folders and connections, and who may use them.",
        "users" => de ? "Wer sich anmelden darf." : "Who may sign in.",
        "groups" => de ? "Rechte für mehrere Benutzer auf einmal." : "Rights for several users at once.",
        "sso" => de ? "Mit MatIdentity oder Microsoft anmelden statt mit einem Passwort." : "Sign in with MatIdentity or Microsoft instead of a password.",
        "workspaces" => de ? "Ordner, die über einen Link nach außen offen sind." : "Folders that are open to others through a link.",
        "browser" => de ? "Echte Browser für Seiten, die der eingebaute nicht zeigt." : "Real browsers for pages the built-in one cannot show.",
        "desk" => de ? "Rechner, die über QuickDesk und MatDesk erreichbar sind." : "Machines reached through QuickDesk and MatDesk.",
        _ => "",
    };

    // A list with the switch between its two views in the bar above it.
    private static string WithViewSwitch(string listHtml, string viewSwitch) =>
        listHtml.Replace("<div class=\"mat-toolbar\">", "<div class=\"mat-toolbar\">" + viewSwitch, StringComparison.Ordinal);

    // Writes the name of its column on every cell of the rows, taken from the headings - so a heading is written once. The
    // column of the buttons has none; a cell that spans the table or has a label of its own keeps what it has.
    internal static string LabelCells(string headersHtml, string rowsHtml)
    {
        var labels = HeadingCell().Matches(headersHtml)
            .Select(heading => heading.Groups[1].Value.Contains("mat-table__cell-actions", StringComparison.Ordinal) ? "" : Markup().Replace(heading.Groups[2].Value, "").Trim())
            .ToList();
        return TableRow().Replace(rowsHtml, row =>
        {
            var column = 0;
            return row.Groups[1].Value + BodyCell().Replace(row.Groups[2].Value, cell =>
            {
                var label = column < labels.Count ? labels[column] : "";
                column++;
                var attributes = cell.Groups[1].Value;
                return label.Length == 0 || attributes.Contains("colspan", StringComparison.Ordinal) || attributes.Contains("data-label=", StringComparison.Ordinal)
                    ? cell.Value
                    : $"<td data-label=\"{label.Replace("\"", "&quot;", StringComparison.Ordinal)}\"{attributes}>";
            });
        });
    }

    [GeneratedRegex(@"<th\b([^>]*)>(.*?)</th>", RegexOptions.Singleline)]
    private static partial Regex HeadingCell();

    [GeneratedRegex(@"(<tr\b[^>]*>)(.*?</tr>)", RegexOptions.Singleline)]
    private static partial Regex TableRow();

    [GeneratedRegex(@"<td\b([^>]*)>")]
    private static partial Regex BodyCell();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Markup();
}
