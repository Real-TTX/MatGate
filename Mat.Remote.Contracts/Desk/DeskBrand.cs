using System.Globalization;
using System.Text;

namespace Mat.Remote.Contracts.Desk;

// Step 16 (docs/thixdesk-plan.md): how QuickDesk looks for the customers of an organisation - its design, fetched at run time (GET DeskApi.BrandPath?code=...; feature "brand").
// The program file stays the one signed file of every customer: nothing of a design is in its name. A design changes the look and adds texts; it never changes the fixed
// warnings (the server's address, "Bereitgestellt mit MatDesk", the fixed sentence of the question, the red bar, "ANONYME VERBINDUNG", the notes on files/clipboard/USB).
//
// { "designId": "...", "version": 3, "name": "Muster IT", "accent": { "light": "#9333EA", "dark": "#B57BFF" }, "welcome": "...", "note": "...",
//   "contact": { "phone": "...", "email": "...", "web": "https://..." }, "questionNote": "...", "logo": "/desk/quick/brand/<designId>/<version>.png", "organisation": "..." }
//
// Version: counts up with every change of the design (the logo's address carries it, so a logo is cached for good). Name: the shown name, in the head instead of "QuickDesk".
// Accent: per mode, already checked by the server for contrast (WCAG >= 3:1). Note: paragraphs, no HTML/Markdown. QuestionNote: stands below the fixed sentence of the question.
// Logo: the server's own address of the PNG (null: none). What is not given is left out of the JSON.
public sealed record DeskBrand(string DesignId, int Version, string Name)
{
    public DeskBrandAccent? Accent { get; init; }

    public string? Welcome { get; init; }

    public string? Note { get; init; }

    public DeskBrandContact? Contact { get; init; }

    public string? QuestionNote { get; init; }

    public string? Logo { get; init; }

    public string? Organisation { get; init; }

    // The design with every field held to its rules (DeskBrandLimits): texts without control or formatting characters (bidi included), cut to their length; a colour that is
    // not "#RRGGBB", a contact that is not one, a logo that is not this design's own address - left out. Null when what is left is no design (its id, version or name).
    // The server sends only what passed this, and QuickDesk applies it again to what it reads.
    public DeskBrand? Clean()
    {
        var name = DeskBrandText.Clean(Name, DeskBrandLimits.NameLength);
        if (!DeskApi.IsDesignId(DesignId) || Version < 1 || name is null)
        {
            return null;
        }

        var accent = Accent is null ? null : new DeskBrandAccent(DeskBrandText.Colour(Accent.Light), DeskBrandText.Colour(Accent.Dark));
        var contact = Contact is null ? null : new DeskBrandContact(DeskBrandText.Phone(Contact.Phone), DeskBrandText.Email(Contact.Email), DeskBrandText.Web(Contact.Web));
        return new DeskBrand(DesignId, Version, name)
        {
            Accent = accent is { Light: null, Dark: null } ? null : accent,
            Welcome = DeskBrandText.Clean(Welcome, DeskBrandLimits.WelcomeLength),
            Note = DeskBrandText.Clean(Note, DeskBrandLimits.NoteLength, paragraphs: true),
            Contact = contact is { Phone: null, Email: null, Web: null } ? null : contact,
            QuestionNote = DeskBrandText.Clean(QuestionNote, DeskBrandLimits.QuestionNoteLength),
            Logo = Logo == DeskApi.BrandLogoPath(DesignId, Version) ? Logo : null,
            Organisation = DeskBrandText.Clean(Organisation, DeskBrandLimits.OrganisationLength),
        };
    }
}

// The accent colour per mode, "#RRGGBB".
public sealed record DeskBrandAccent(string? Light, string? Dark);

// The buttons "Anrufen" / "E-Mail" / "Website" (each optional; the web address is https).
public sealed record DeskBrandContact(string? Phone, string? Email, string? Web);

// A design an invitation may be given (GET DeskApi.DesignsPath): its id (DeskApi.IsDesignId), the name the organisation calls it, whether it is the default.
public sealed record DeskDesignChoice(string Id, string Name, bool IsDefault);

// A permanent link (step 16, "Dauer-Link"): a download address without an end, to one design and the waiting queue of an organisation - for a website, the signature of an
// e-mail, the customer's desktop. Its code (DeskApi.QuickLinkLength characters of DeskApi.QuickLinkAlphabet) counts like an invitation where the server takes invitations
// ("invite") and not at all where QuickDesk is off. The host program keeps the links (MatDesk: per organisation; Matgate: step 16 E) and the library asks it (IDeskBranding).
// QueueId: the waiting queue its hosts land in (DeskPerson.Queues says who sees it). Enabled: switched on by its organisation. Blocked: the organisation (or the design) is
// blocked by the server's administrator. MaxHosts: how many of its hosts may wait or run at once.
public sealed record DeskQuickLink(string Code, string DesignId)
{
    public string? QueueId { get; init; }

    // For the organisation only ("Website", "Signatur Max").
    public string? Note { get; init; }

    public bool Enabled { get; init; } = true;

    public bool Blocked { get; init; }

    public int MaxHosts { get; init; } = DeskApi.QuickLinkMaxHosts;
}

// The limits of a design (docs/thixdesk-plan.md, step 16, "Designs").
public static class DeskBrandLimits
{
    public const int InternalNameLength = 60;
    public const int NameLength = 60;
    public const int WelcomeLength = 200;
    public const int NoteLength = 500;
    public const int QuestionNoteLength = 200;
    public const int OrganisationLength = 60;
    public const int PhoneLength = 30;
    public const int EmailLength = 254;
    public const int WebLength = 200;

    // The logo the server hands out: always its own PNG, square, at most this big.
    public const int LogoSize = 256;
    public const int LogoMaxBytes = 200 * 1024;

    // The first bytes of every PNG.
    public static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
}

// How the fields of a design are held to their rules (DeskBrand.Clean).
public static class DeskBrandText
{
    // A text without control characters (paragraphs: line breaks stay, at most one empty line in a row) and without formatting characters (bidi overrides, zero-width
    // characters), trimmed and cut to its length; null when nothing is left.
    public static string? Clean(string? text, int maxLength, bool paragraphs = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(text.Length, maxLength + 16));
        var breaks = 0;
        foreach (var character in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))
        {
            if (character == '\n' && paragraphs)
            {
                if (++breaks <= 2)
                {
                    builder.Append('\n');
                }

                continue;
            }

            if (char.IsControl(character) || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.Format)
            {
                continue;
            }

            breaks = 0;
            builder.Append(character);
        }

        var clean = builder.ToString().Trim();
        if (clean.Length > maxLength)
        {
            clean = clean[..maxLength];
            if (char.IsHighSurrogate(clean[^1]))
            {
                clean = clean[..^1];
            }

            clean = clean.Trim();
        }

        return clean.Length == 0 ? null : clean;
    }

    // "#RRGGBB" (upper case), else null.
    public static string? Colour(string? value)
    {
        var colour = value?.Trim();
        return colour is { Length: 7 } && colour[0] == '#' && colour.Skip(1).All(char.IsAsciiHexDigit) ? colour.ToUpperInvariant() : null;
    }

    // Digits and "+ ( ) - / ." and blanks, with at least one digit; else null.
    public static string? Phone(string? value)
    {
        var phone = Clean(value, DeskBrandLimits.PhoneLength);
        return phone is not null && phone.Any(char.IsAsciiDigit) && phone.All(character => char.IsAsciiDigit(character) || character is '+' or '(' or ')' or '-' or '/' or '.' or ' ')
            ? phone
            : null;
    }

    // name@domain.tld without blanks or characters that could leave a mailto: address; else null.
    public static string? Email(string? value)
    {
        var email = value?.Trim();
        if (email is not { Length: > 0 and <= DeskBrandLimits.EmailLength } || email.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character is '<' or '>' or '"' or '\'' or '?' or '&' or ',' or ';' or ':' or '/' or '\\'))
        {
            return null;
        }

        var at = email.IndexOf('@');
        return at > 0 && at == email.LastIndexOf('@') && email.IndexOf('.', at) is var dot && dot > at + 1 && dot < email.Length - 1 ? email : null;
    }

    // An absolute https address without a user name; else null.
    public static string? Web(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.AbsoluteUri.Length <= DeskBrandLimits.WebLength
            ? uri.AbsoluteUri
            : null;
}
