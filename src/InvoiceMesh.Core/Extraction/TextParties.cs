using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// Who sends the invoice and who gets it. Every postcode with a city is the end of an address; the street and the name stand above it in the same column, or before it in the
/// same line. Which address is whose is decided by all that is known about them: a label above, the small line of the sender over the address window, the VAT id, the bank and
/// the telephone near it, the foot of the page.
/// </summary>
internal sealed partial class TextParties
{
    public enum Role
    {
        None,
        Seller,
        Buyer,
        Delivery,
        Other,
    }

    public sealed class Party
    {
        public string? Name { get; set; }

        public string? NameWhere { get; set; }

        public string? Street { get; set; }

        public string? StreetWhere { get; set; }

        public string? City { get; set; }

        public string? Postcode { get; set; }

        public string? Region { get; set; }

        public string? Country { get; set; }

        public string? CityWhere { get; set; }

        /// <summary>What a label says about it.</summary>
        public Role Label { get; set; }

        /// <summary>The whole address stands in one line: the line of the sender, or the foot of the paper.</summary>
        public bool IsOneLine { get; set; }

        /// <summary>The row and the cell right below a line of the sender: the address window.</summary>
        public bool IsBelowSender { get; set; }

        public List<(TextCell Anchor, int Top, int Bottom)> Places { get; } = [];
    }

    private static Regex Label(string pattern) => new($@"^(?:{pattern})\s*(?::|$)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly (Role Role, Regex Label)[] Labels =
    [
        (Role.Delivery, Label(@"liefer(?:adresse|anschrift)|lieferung\s+an|leistungsort|ship(?:ped)?\s*to|deliver(?:ed)?\s*to|delivery\s+address|adresse\s+de\s+livraison|livr[ée]\s+[àa]|direcci[óo]n\s+de\s+(?:entrega|env[íi]o)|indirizzo\s+di\s+(?:consegna|spedizione)|afleveradres|leveringsadresse?|leveransadress|adres\s+dostawy|dodac[íi]\s+adresa")),
        (Role.Buyer, Label(@"rechnungs-?\s?(?:empf[äa]nger(?:in)?|adresse|anschrift)|rechnung\s+(?:an|f[üu]r)|empf[äa]nger(?:in)?|kunde|kundin|auftraggeber(?:in)?|k[äa]ufer|leistungsempf[äa]nger|an|aan|f[üu]r|for|pour|voor|bill(?:ed)?\s*to|invoice(?:d)?\s+to|sold\s*to|credit\s+to|customer|client|buyer|to|factur[ée]e?\s+[àa]|facturer\s+[àa]|adresse\s+de\s+facturation|destinataire|facturar\s+a|cliente|datos\s+del\s+cliente|destinatario|spett\.?(?:le|\.?mo)?(?:\s+ditta)?|fatturare\s+a|klant|factuuradres|factuur\s+aan|faktureringsadress|kund|faktureres\s+(?:til)|kunde|fakturaadresse?|nabywca|odb[ěe]ratel|z[áa]kazn[íi]k|faturar\s+a|adquirente")),
        (Role.Seller, Label(@"lieferant|verk[äa]ufer|verkauft\s+(?:von|durch)|sold\s+by|vendu\s+par|vendido\s+por|venduto\s+da|verkocht\s+door|rechnungssteller|absender|auftragnehmer|leistungserbringer|seller|supplier|vendor|from|issued\s+by|vendeur|fournisseur|[ée]metteur|proveedor|vendedor|emisor|fornitore|cedente|mittente|leverancier|verkoper|leverant[öo]r|s[äa]ljare|leverand[øo]r|s[æe]lger|sprzedawca|dodavatel|fornecedor")),
    ];

    /// <summary>What a cell says as a label of an address, and the text behind it.</summary>
    public static (Role Role, string Behind) RoleOf(string text)
    {
        var t = text.Trim();

        // The Italian form of address stands before the name without a colon.
        if (AddressedRegex().Match(t) is { Success: true } addressed)
        {
            return (Role.Buyer, t[addressed.Length..]);
        }

        foreach (var (role, regex) in Labels)
        {
            if (regex.Match(t) is { Success: true } m)
            {
                return (role, t[m.Length..].Trim());
            }
        }

        return (Role.None, t);
    }

    [GeneratedRegex(@"^spett(?:\.\s?le|abile|\.)\.?\s+(?=\p{Lu})", RegexOptions.IgnoreCase)]
    private static partial Regex AddressedRegex();

    private static readonly Dictionary<string, string> Countries = Build(
        ("DE", "deutschland|germany|allemagne|alemania|germania|duitsland|d|de"), ("AT", "österreich|austria|autriche|oostenrijk|a|at"), ("CH", "schweiz|switzerland|suisse|suiza|svizzera|zwitserland|ch"),
        ("FR", "frankreich|france|francia|frankrijk|f|fr"), ("IT", "italien|italy|italie|italia|italië|i|it"), ("ES", "spanien|spain|espagne|españa|spagna|spanje|e|es"),
        ("NL", "niederlande|netherlands|the netherlands|pays-bas|países bajos|paesi bassi|nederland|nl"), ("BE", "belgien|belgium|belgique|bélgica|belgio|belgië|b|be"), ("LU", "luxemburg|luxembourg|l|lu"),
        ("GB", "großbritannien|vereinigtes königreich|united kingdom|great britain|england|royaume-uni|uk|gb"), ("IE", "irland|ireland|irlande|irlanda|ie"), ("US", "usa|united states|united states of america|vereinigte staaten|états-unis|us"),
        ("PL", "polen|poland|pologne|polonia|polska|pl"), ("CZ", "tschechien|czech republic|czechia|česko|česká republika|cz"), ("SE", "schweden|sweden|suède|sverige|s|se"), ("DK", "dänemark|denmark|danemark|danmark|dk"),
        ("NO", "norwegen|norway|norvège|norge|n|no"), ("FI", "finnland|finland|suomi|fi|fin"), ("PT", "portugal|p|pt"), ("LI", "liechtenstein|fl|li"), ("CA", "kanada|canada|ca"), ("SK", "slowakei|slovakia|slovensko|sk"), ("HU", "ungarn|hungary|magyarország|h|hu"));

    private static Dictionary<string, string> Build(params (string Code, string Names)[] countries)
        => countries.SelectMany(c => c.Names.Split('|').Select(n => (n, c.Code))).ToDictionary(c => c.n, c => c.Code, StringComparer.OrdinalIgnoreCase);

    /// <summary>The code of a country that is written out ("Österreich"); short forms count only before a postcode.</summary>
    private static string? CountryOf(string text) => text.Trim().Length > 3 && Countries.TryGetValue(text.Trim(), out var code) ? code : null;

    // ------------------------------------------------------------------------------------------------------------ addresses

    private const string City = @"\p{Lu}[\p{L}.'’\-]*(?:[ /](?:\p{L}[\p{L}.'’\-]*|\(\p{L}[\p{L}. ]*\))){0,5}";

    [GeneratedRegex(@"^(?:(?<cc>[A-Z]{1,3})\s?[-–]\s?)?(?<pc>\d{4}\s?[A-Z]{2}(?=\s\p{Lu})|\d{5}|\d{4}-\d{3}|\d{4}|\d{3}\s\d{2}|\d{2}-\d{3})\s+(?<city>" + City + @")$")]
    private static partial Regex PostcodeFirstRegex();

    [GeneratedRegex(@"^(?<city>" + City + @"),?\s+(?<pc>[A-Z]{1,2}\d[A-Z\d]?\s?\d[A-Z]{2}|[A-Z]\d[\dW]\s?[A-Z0-9]{4})$")]
    private static partial Regex PostcodeLastRegex();

    [GeneratedRegex(@"^(?<pc>[A-Z]{1,2}\d[A-Z\d]?\s?\d[A-Z]{2}|[A-Z]\d[\dW]\s?[A-Z0-9]{4})$")]
    private static partial Regex PostcodeOnlyRegex();

    [GeneratedRegex(@"^(?<st>A[KLRZ]|C[AOT]|D[CE]|FL|GA|HI|I[ADLN]|K[SY]|LA|M[ADEINOST]|N[CDEHJMVY]|O[HKR]|PA|RI|S[CD]|T[NX]|UT|V[AT]|W[AIVY])\s+(?<pc>\d{5}(?:-\d{4})?)$")]
    private static partial Regex StateRegex();

    [GeneratedRegex(@"^" + City + @"$")]
    private static partial Regex CityRegex();

    [GeneratedRegex(@"\s*[·•∙|]\s*|,\s+|\s+[-–]\s+")]
    private static partial Regex PieceRegex();

    [GeneratedRegex(@"\s\((?<p>[A-Z]{2})\)$")]
    private static partial Regex ProvinceRegex();

    // Words that say nothing about who it is; the name stands below them.
    [GeneratedRegex(@"^(?:herrn?|frau|familie|firma|fa\.?|an(?:\s+(?:die|das|den|herrn|frau|firma))?|z\.\s?h(?:d|\.)\.?|messrs\.?|m\.|mme|mr\.?|mrs\.?|ms\.?|sr\.?|sra\.?|señora?|spett\.?\s?le|gentile|egr\.?|egregio|sig(?:nora?|\.(?:ra)?)?|monsieur|madame|mademoiselle|mlle|de\s+heer|mevrouw|dhr\.?|mevr\.?)$", RegexOptions.IgnoreCase)]
    private static partial Regex HonorificRegex();

    [GeneratedRegex(@"^(?:herrn?|frau|z\.\s?hd?\.?|c/o|attn\.?|attention|abt(?:eilung|\.)?|department|dept\.?|zu\s+händen)\s", RegexOptions.IgnoreCase)]
    private static partial Regex PersonRegex();

    [GeneratedRegex(@"@|\bwww\.|https?:|(?<!\p{L})(?:tel|telefon|fax|mobil|fon|phone|iban|bic|steuer-?n|st\.-nr|ust|mwst|vat|uid|siret|siren|p\.?\s?iva|nif|cif|nip|dič|ič|org\.?\s?nr|btw|tva|kvk|hrb|amtsgericht|projekt|project|objekt|bauvorhaben|kostenstelle|kunden-?\s?n(?:r|ummer)|customer\s+(?:no|number|id))(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex NoAddressRegex();

    // The person in charge, or the person a letter is for: a line inside an address that is neither a name of the party nor a street.
    [GeneratedRegex(@"^(?:inh(?:aber(?:in)?)?|gesch[äa]ftsf[üu]hrer(?:in)?|gf|owner|prop(?:rietor)?|attn|attention|z\.\s?h(?:d|\.)|zu\s+h[äa]nden|c/o|à\s+l['’]attention\s+de|t\.a\.v|all['’]attenzione\s+di)\s*[.:]|^(?:au\s+)?capital(?:e)?\s|^(?:siret|siren|rcs|r\.c\.s)\b", RegexOptions.IgnoreCase)]
    private static partial Regex InBetweenRegex();

    // A county stands where other countries write the city; the town is the line above it.
    private static readonly HashSet<string> Counties = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bedfordshire", "Berkshire", "Buckinghamshire", "Cambridgeshire", "Cheshire", "Cornwall", "Cumbria", "Derbyshire", "Devon", "Dorset", "Durham", "County Durham", "East Sussex", "Essex", "Gloucestershire", "Hampshire",
        "Herefordshire", "Hertfordshire", "Kent", "Lancashire", "Leicestershire", "Lincolnshire", "Merseyside", "Middlesex", "Norfolk", "North Yorkshire", "Northamptonshire", "Northumberland", "Nottinghamshire", "Oxfordshire", "Rutland",
        "Shropshire", "Somerset", "South Yorkshire", "Staffordshire", "Suffolk", "Surrey", "Tyne and Wear", "Warwickshire", "West Midlands", "West Sussex", "West Yorkshire", "Wiltshire", "Worcestershire",
    };

    private static readonly string[] LegalForms =
    [
        "GmbH", "AG", "UG", "KG", "OHG", "oHG", "e.K.", "e. K.", "e.V.", "eG", "GbR", "mbH", "PartG", "SE", "Ltd", "Ltd.", "Limited", "LLC", "LLP", "Inc", "Inc.", "Corp", "Corp.", "PLC", "DAC", "GMBH", "LIMITED", "LTD", "LTD.", "INC", "INC.", "CORP", "CORP.", "S.R.L.", "S.P.A.", "S.A.S.", "S.A.", "SA", "S.L.", "SL", "SARL", "Sàrl", "S.A.R.L.", "SAS", "EURL",
        "S.p.A.", "SpA", "S.r.l.", "Srl", "snc", "B.V.", "BV", "N.V.", "NV", "AB", "A/S", "ApS", "Oy", "AS", "sp. z o.o.", "Sp. z o.o.", "s.c.", "s.r.o.", "a.s.", "Kft", "Lda.", "Lda",
    ];

    // One expression for all of them, built once: this is asked for every line of a text.
    private static readonly Regex LegalFormRegex = new($@"(?<![\p{{L}}.])(?:{string.Join('|', LegalForms.Select(Regex.Escape))})(?!\p{{L}})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool HasLegalForm(string text) => LegalFormRegex.IsMatch(text);

    [GeneratedRegex(@"^\d{4}\s?(?:N[EW]|S[EW])$")]
    private static partial Regex MilitaryNumberRegex();

    [GeneratedRegex(@"\b(?:Street|St|Road|Rd|Avenue|Ave|Lane|Drive|Boulevard|Blvd|Way|Court|Square|Terrace|Highway)\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex StreetWordRegex();

    [GeneratedRegex(@"^(?:Stück|Stk|Euro|EUR|Wörter|Seiten?|Blatt|Tage|Jahre?|Uhr)\b|\b(?:Rechnung|Invoice|Seite|Page)\b")]
    private static partial Regex NoCityRegex();

    [GeneratedRegex(@"^(?:Herrn?|Frau)\s+")]
    private static partial Regex TitleOfPersonRegex();

    [GeneratedRegex(@"\s+[·•∙|]\s+")]
    private static partial Regex BesideNameRegex();

    [GeneratedRegex(@"^\p{Lu}.*\p{L}{2}")]
    private static partial Regex LooksLikeNameRegex();

    [GeneratedRegex(@"^(?:Nr|No|Nummer|Number)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NumberWordRegex();

    [GeneratedRegex(@"^\p{L}{4,}")]
    private static partial Regex FirstWordRegex();

    [GeneratedRegex(@"\p{L}{5,}")]
    private static partial Regex LongWordRegex();

    private readonly TextPage _page;
    private readonly Func<int, bool> _skip;
    private readonly List<Party> _parties = [];

    private TextParties(TextPage page, Func<int, bool> skip) => (_page, _skip) = (page, skip);

    public Party? Seller { get; private set; }

    public Party? Buyer { get; private set; }

    public Party? Delivery { get; private set; }

    public Confidence SellerConfidence { get; private set; } = Confidence.Low;

    public Confidence BuyerConfidence { get; private set; } = Confidence.Low;

    /// <param name="skip">Rows that hold no address: the table of the lines and the sums.</param>
    public static TextParties Read(TextPage page, Func<int, bool> skip)
    {
        var parties = new TextParties(page, skip);
        parties.FindAddresses();
        parties.FindLabelledNames();
        parties.Merge();
        parties.Decide();
        return parties;
    }

    /// <summary>Whether a place in the text belongs to the block of a party: its address and what stands below it without a gap.</summary>
    public bool Belongs(Party? party, TextRow row, int position)
        => party is not null && party.Places.Any(p => row.Index >= p.Top && row.Index <= p.Bottom && InColumn(p.Anchor, row, position));

    private bool InColumn(TextCell anchor, TextRow row, int position)
    {
        if (row.Index == anchor.Row)
        {
            return position >= anchor.Start && position < anchor.End;
        }

        return _page.InColumn(anchor, row) is { } cell && position >= cell.Start && position < cell.End;
    }

    private static List<(string Text, int Start)> Pieces(string text)
    {
        var pieces = new List<(string, int)>();
        var at = 0;
        foreach (Match m in PieceRegex().Matches(text))
        {
            pieces.Add((text[at..m.Index].Trim(), at));
            at = m.Index + m.Length;
        }

        pieces.Add((text[at..].Trim(), at));
        return pieces;
    }

    /// <summary>Every address is compared with every other. A collective invoice names many places of delivery; who sends it and who gets it stands at the front or at the end.</summary>
    private const int MaxParties = 120;

    private void FindAddresses()
    {
        foreach (var row in _page.Rows.Where(r => !_skip(r.Index)))
        {
            foreach (var cell in row.Cells)
            {
                if (AddressIn(cell) is { } party)
                {
                    _parties.Add(party);
                }
            }
        }

        if (_parties.Count > MaxParties)
        {
            _page.LeftOut.Add($"{_parties.Count - MaxParties} der {_parties.Count} Anschriften, aus der Mitte des Textes");
            _parties.RemoveRange(MaxParties / 2, _parties.Count - MaxParties);
        }

        // Without empty lines the block of an address goes on into the next one: it ends where that begins.
        foreach (var party in _parties)
        {
            var (anchor, top, bottom) = party.Places[0];
            var next = _parties.Where(p => p != party && p.Places[0].Top > anchor.Row && p.Places[0].Top <= bottom && InColumn(anchor, _page.Rows[p.Places[0].Anchor.Row], p.Places[0].Anchor.Start)).Select(p => p.Places[0].Top).DefaultIfEmpty(bottom + 1).Min();
            party.Places[0] = (anchor, top, Math.Min(bottom, next - 1));
        }
    }

    private Party? AddressIn(TextCell cell)
    {
        var (role, text) = RoleOf(cell.Text);
        var pieces = Pieces(text);
        for (var i = 0; i < pieces.Count; i++)
        {
            var party = new Party { Label = role };
            var before = i;
            var after = i + 1;
            if (PostcodeFirstRegex().Match(pieces[i].Text) is { Success: true } m && (m.Groups["cc"].Length == 0 || Countries.ContainsKey(m.Groups["cc"].Value)) && !IsNumberedStreet(m.Groups["pc"].Value, m.Groups["city"].Value))
            {
                (party.Postcode, party.City) = (m.Groups["pc"].Value, m.Groups["city"].Value);
                party.Country = m.Groups["cc"].Length > 0 ? Countries[m.Groups["cc"].Value] : null;
                if (ProvinceRegex().Match(party.City) is { Success: true } province)
                {
                    (party.Region, party.City) = (province.Groups["p"].Value, party.City[..province.Index]);
                }
            }
            else if (PostcodeLastRegex().Match(pieces[i].Text) is { Success: true } last)
            {
                (party.Postcode, party.City) = (last.Groups["pc"].Value, last.Groups["city"].Value);
            }
            else if (i > 0 && CityRegex().IsMatch(pieces[i - 1].Text) && StateRegex().Match(pieces[i].Text) is { Success: true } us)
            {
                (party.Postcode, party.City, party.Region, before) = (us.Groups["pc"].Value, pieces[i - 1].Text, us.Groups["st"].Value, i - 1);
            }
            else if (i > 0 && CityRegex().IsMatch(pieces[i - 1].Text) && PostcodeOnlyRegex().IsMatch(pieces[i].Text))
            {
                (party.Postcode, party.City, before) = (pieces[i].Text, pieces[i - 1].Text, i - 1);
            }
            else if (pieces.Count == 1 && PostcodeOnlyRegex().IsMatch(pieces[0].Text) && _page.Next(cell, -1, _skip) is { } town && CityRegex().IsMatch(town.Text) && !HasLegalForm(town.Text))
            {
                (party.Postcode, party.City) = (pieces[0].Text, town.Text);
                party.CityWhere = _page.Where(town);
                cell = town;
            }
            else
            {
                continue;
            }

            if (!IsCity(party.City!) || TextValues.FindDates(pieces[i].Text, false).Count > 0)
            {
                continue;
            }

            party.CityWhere ??= _page.Where(cell);
            if (after < pieces.Count && CountryOf(pieces[after].Text) is { } country)
            {
                party.Country ??= country;
            }

            var top = Above(party, cell, pieces.Take(before).Select(p => p.Text).Where(p => p.Length > 0).ToList(), role);
            var bottom = Below(party, cell);
            party.Places.Add((cell, top, bottom));
            return party;
        }

        return null;
    }

    /// <summary>"1200 Market Street": where the number stands before the street it looks like a postcode with a city.</summary>
    private bool IsNumberedStreet(string number, string rest)
        => (number.Length <= 5 || MilitaryNumberRegex().IsMatch(number)) && (_page.IsAmerican || StreetWordRegex().IsMatch(rest));

    private static bool IsCity(string city)
        => city.Length is >= 2 and <= 45 && city.Count(char.IsLetter) >= 2 && TextInvoiceExtractor.UnitCode(city) is null && !NoCityRegex().IsMatch(city);

    /// <summary>The street and the name of an address: the pieces before the postcode, then the lines above in the same column. Returns the first row of the block.</summary>
    private int Above(Party party, TextCell cell, List<string> before, Role role)
    {
        var lines = new List<TextCell>();
        var top = cell.Row;
        var current = cell;
        var belowSender = false;

        // "Beacon House, 40 Weavers Way, Halifax HX1 5QW" below "PENNINE INSTRUMENTS LIMITED": the first piece is the name of a house, that of the company stands in the row above.
        if (before.Count >= 2 && role == Role.None && !HasLegalForm(before[0]) && !_page.Rows[cell.Row].AfterGap && _page.Next(cell, -1, _skip) is { } over && HasLegalForm(over.Text) && Pieces(over.Text).Count == 1 && IsAddressLine(over.Text))
        {
            (party.Name, party.NameWhere) = (over.Text.Trim(), _page.Where(over));
            (party.Street, party.StreetWhere) = (string.Join(", ", before), _page.Where(cell));
            party.IsOneLine = true;
            return over.Row;
        }

        // A line that is complete (name, street, city) needs nothing from above; neither does one that a label starts.
        var nameFirst = before.Count >= 2 && !(before[0].Any(char.IsDigit) && !HasLegalForm(before[0])) || before.Count == 1 && !before[0].Any(char.IsDigit) && HasLegalForm(before[0]);
        if (!nameFirst && role == Role.None)
        {
            while (lines.Count < 6 && (_page.Next(current, -1, _skip) ?? (current == cell ? OnlyAbove(cell) : _page.Next(cell with { Row = current.Row }, -1, _skip))) is { } cellAbove)
            {
                var (found, rest) = RoleOf(cellAbove.Text);
                if (found != Role.None)
                {
                    party.Label = found;
                    top = cellAbove.Row;
                    if (rest.Length > 1)
                    {
                        lines.Add(cellAbove with { Text = rest });
                    }
                    else if (!_page.HasColumns && cellAbove.Text.TrimEnd().EndsWith(':') && _page.Rows[cellAbove.Row].Cells is [_, var named] && IsAddressLine(named.Text))
                    {
                        lines.Add(named); // "Cliente:   Libreria snc", and the street begins at the edge again
                    }

                    break;
                }

                if (InBetweenRegex().IsMatch(cellAbove.Text.Trim()))
                {
                    current = cellAbove;
                    continue;
                }

                // The country is the last line of the address before.
                if (CountryOf(cellAbove.Text) is not null)
                {
                    break;
                }

                if (!IsAddressLine(cellAbove.Text))
                {
                    belowSender = Pieces(cellAbove.Text) is { Count: >= 3 } pieces && pieces.Any(p => IsPostcodeAndCity(p.Text));
                    break;
                }

                lines.Add(cellAbove);
                (current, top) = (cellAbove, cellAbove.Row);
            }

            // The label can stand over an empty line.
            if (party.Label == Role.None && lines.Count > 0 && _page.Rows[top].AfterGap && top > 0 && _page.InColumn(current, _page.Rows[top - 1]) is { } above && RoleOf(above.Text) is { Role: not Role.None, Behind.Length: 0 } label)
            {
                party.Label = label.Role;
            }

            // So can the line of the sender over the address window.
            if (party.Label == Role.None && !belowSender && lines.Count > 0 && _page.Rows[top].AfterGap && top > 0 && _page.InColumn(current, _page.Rows[top - 1]) is { } sender)
            {
                belowSender = Pieces(sender.Text) is { Count: >= 3 } pieces && pieces.Any(p => IsPostcodeAndCity(p.Text));
            }
        }

        party.IsBelowSender = belowSender;
        if (before.Count == 0 && lines.Count >= 3 && Counties.Contains(party.City!) && CityRegex().IsMatch(lines[0].Text))
        {
            (party.Region, party.City, party.CityWhere) = (party.City, lines[0].Text, _page.Where(lines[0]));
            lines.RemoveAt(0);
        }

        lines.Reverse();
        if (nameFirst)
        {
            (party.Name, party.NameWhere) = (before[0], _page.Where(cell));
            if (before.Count > 1)
            {
                (party.Street, party.StreetWhere) = (string.Join(", ", before.Skip(1)), _page.Where(cell));
            }

            party.IsOneLine = true;
            return top;
        }

        if (before.Count > 0)
        {
            (party.Street, party.StreetWhere) = (string.Join(", ", before), _page.Where(cell));
        }
        else if (lines.Count > 1 || lines.Count == 1 && lines[0].Text.Any(char.IsDigit) && !HasLegalForm(lines[0].Text))
        {
            (party.Street, party.StreetWhere) = (lines[^1].Text, _page.Where(lines[^1]));
            lines.RemoveAt(lines.Count - 1);
        }

        var name = lines.FirstOrDefault(l => !HonorificRegex().IsMatch(l.Text.Trim()) && !PersonRegex().IsMatch(l.Text)) ?? lines.FirstOrDefault(l => !HonorificRegex().IsMatch(l.Text.Trim()));
        if (name is not null)
        {
            var text = PersonRegex().IsMatch(name.Text) ? TitleOfPersonRegex().Replace(name.Text, string.Empty) : name.Text;
            (party.Name, party.NameWhere) = (NameOf(text), _page.Where(name));
        }

        return top;
    }

    /// <summary>
    /// Without columns nothing says to which of two blocks a row with a single cell belongs. But when a label stands beside the city ("2678 LX De Lier   Factuurnummer: 20261107"), the street above
    /// it can only be that of the address.
    /// </summary>
    private TextCell? OnlyAbove(TextCell cell)
        => !_page.HasColumns && cell is { Index: 0, Row: > 0 } && !_skip(cell.Row - 1) && _page.Rows[cell.Row].Cells is { Count: > 1 } cells && cells.Skip(1).All(c => c.Text.Contains(':', StringComparison.Ordinal))
           && _page.Rows[cell.Row - 1].Cells is [var only] && IsAddressLine(only.Text) ? only : null;

    /// <summary>The name of a line that also says what somebody does ("Ute Beispiel · Rednerin").</summary>
    private static string NameOf(string line) => BesideNameRegex().Split(line.Trim())[0].Trim();

    private bool IsAddressLine(string text)
        => text.Length <= 70 && !NoAddressRegex().IsMatch(text) && !text.Contains(':', StringComparison.Ordinal) && !text.Contains('€', StringComparison.Ordinal)
           && TextValues.FindDates(text, false).Count == 0 && !TextHead.IsHeading(text) && !Pieces(text).Any(p => IsPostcodeAndCity(p.Text)) && text.Any(char.IsLetter);

    /// <summary>"44135 Dortmund", "Ludlow SY8 1XX": the end of an address.</summary>
    private bool IsPostcodeAndCity(string text)
        => PostcodeFirstRegex().Match(text) is { Success: true } m && !IsNumberedStreet(m.Groups["pc"].Value, m.Groups["city"].Value) || PostcodeLastRegex().IsMatch(text);

    /// <summary>The last row of the block that starts with the address: country, VAT id, telephone stand there.</summary>
    private int Below(Party party, TextCell cell)
    {
        var (bottom, count) = (cell.Row, 0);
        while (count++ < 8 && _page.Next(cell with { Row = bottom }, 1, _skip) is { } below)
        {
            if (RoleOf(below.Text).Role != Role.None || TextHead.IsHeading(below.Text)
                || Pieces(below.Text) is { Count: >= 2 } pieces && pieces.Any(p => IsPostcodeAndCity(p.Text)))
            {
                break;
            }

            bottom = below.Row;
            if (count == 1 && CountryOf(below.Text) is { } country)
            {
                party.Country ??= country;
            }
        }

        return bottom;
    }

    /// <summary>"Kunde: Muster GmbH" without an address, or a label over a name.</summary>
    private void FindLabelledNames()
    {
        foreach (var row in _page.Rows.Where(r => !_skip(r.Index)))
        {
            foreach (var cell in row.Cells)
            {
                var (role, rest) = RoleOf(cell.Text);
                if (role == Role.None || _parties.Count >= 2 * MaxParties || _parties.Any(p => p.Label == role && p.Places.Any(l => row.Index >= l.Top && row.Index <= l.Bottom)))
                {
                    continue;
                }

                TextCell? name = rest.Length > 1 ? cell with { Text = rest } : null;
                if (name is null && cell.Text.TrimEnd().EndsWith(':') && row.Cells.ElementAtOrDefault(cell.Index + 1) is { } next && !next.Text.Contains(':', StringComparison.Ordinal))
                {
                    name = next;
                }

                if (name is null && row.Index + 1 < _page.Rows.Count && !_skip(row.Index + 1))
                {
                    name = _page.InColumn(cell, _page.Rows[row.Index + 1]);
                }

                if (name is null || !IsAddressLine(name.Text) || HonorificRegex().IsMatch(name.Text) || !LooksLikeNameRegex().IsMatch(name.Text) || NumberWordRegex().IsMatch(name.Text))
                {
                    continue;
                }

                var party = new Party { Label = role, Name = name.Text.Trim(), NameWhere = _page.Where(name) };
                party.Places.Add((name, row.Index, Math.Max(name.Row, row.Index)));
                _parties.Add(party);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------ which is whose

    private static string Key(string? text) => string.Concat((text ?? string.Empty).Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static bool SameName(Party a, Party b)
    {
        var (x, y) = (Key(a.Name), Key(b.Name));
        return x.Length > 3 && y.Length > 3 && (x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal));
    }

    /// <summary>The short form of a name at the same address: "Fernruf AG" for "Fernruf Telekommunikation AG".</summary>
    private static bool ShortName(Party a, Party b)
        => a.Street is not null && b.Street is not null && FirstWordRegex().Match(a.Name ?? string.Empty) is { Success: true } x && FirstWordRegex().Match(b.Name ?? string.Empty) is { Success: true } y
           && string.Equals(x.Value, y.Value, StringComparison.OrdinalIgnoreCase);

    /// <summary>The same party stands in several places of an invoice: at the top, over the address window, in the foot of every page.</summary>
    private void Merge()
    {
        for (var i = 0; i < _parties.Count; i++)
        {
            for (var j = _parties.Count - 1; j > i; j--)
            {
                var (a, b) = (_parties[i], _parties[j]);
                var sameAddress = a.Postcode is not null && a.Postcode == b.Postcode && (Key(a.Street) == Key(b.Street) || a.Street is null || b.Street is null);
                var conflict = a.Label != b.Label && a.Label != Role.None && b.Label != Role.None;

                // The line of the sender over the address window can have another name than the letterhead ("FMO GmbH"); its street says that it is the same.
                var senderLine = sameAddress && a.Street is not null && b.Street is not null && a.IsOneLine != b.IsOneLine && _parties.Any(p => p.IsBelowSender && p != a && p != b);
                if (conflict || !(senderLine || sameAddress && (a.Name is null || b.Name is null || SameName(a, b) || ShortName(a, b)) || SameName(a, b) && (a.Postcode is null || b.Postcode is null)))
                {
                    continue;
                }

                a.Label = a.Label == Role.None ? b.Label : a.Label;
                if (a.Name is null || b.Name is not null && !SameName(a, b) && b.Name.Length > a.Name.Length)
                {
                    (a.Name, a.NameWhere) = (b.Name, b.NameWhere);
                }

                if (a.Street is null)
                {
                    (a.Street, a.StreetWhere) = (b.Street, b.StreetWhere);
                }

                if (a.Postcode is null)
                {
                    (a.Postcode, a.City, a.CityWhere) = (b.Postcode, b.City, b.CityWhere);
                }

                a.Region ??= b.Region;
                a.Country ??= b.Country;
                a.IsOneLine |= b.IsOneLine;
                a.IsBelowSender |= b.IsBelowSender;
                a.Places.AddRange(b.Places);
                _parties.RemoveAt(j);
            }
        }
    }

    private void Decide()
    {
        Buyer = _parties.Where(p => p.Label == Role.Buyer && p.Name is not null).OrderByDescending(p => p.Postcode is not null).FirstOrDefault();
        Seller = _parties.Where(p => p.Label == Role.Seller && p.Name is not null).OrderByDescending(p => p.Postcode is not null).FirstOrDefault();
        Delivery = _parties.FirstOrDefault(p => p.Label == Role.Delivery && p.Name is not null);
        SellerConfidence = Seller is null ? Confidence.Low : Confidence.Medium;
        BuyerConfidence = Buyer is null ? Confidence.Low : Confidence.Medium;

        var open = _parties.Where(p => p.Label == Role.None && p.Name is not null && p.Postcode is not null).ToList();
        if (Seller is null && Buyer is null && open.FirstOrDefault(p => p.IsBelowSender) is { } window && open.Any(p => p != window && p.IsOneLine))
        {
            // The small line of the sender over the address window, as DIN 5008 has it.
            Buyer = window;
            BuyerConfidence = Confidence.Medium;
            open.Remove(window);
        }

        // The only address holds the id of somebody else than the sender, whose own id stands elsewhere: the paper has a picture for a letterhead, and the address is that of the customer.
        if (Seller is null && Buyer is null && open.Count == 1 && TaxEvidence(open[0]) < 0)
        {
            Buyer = open[0];
            return;
        }

        if (Seller is null && open.Count > 0)
        {
            var ranked = open.Select(p => (Party: p, Score: SellerScore(p, open))).OrderByDescending(p => p.Score).ToList();
            var alone = ranked.Count == 1;
            Seller = ranked[0].Party;

            // One address is labelled as that of the customer and only one other is left: that is the sender. Else the evidence has to be clear.
            SellerConfidence = Buyer is not null && alone || ranked[0].Score >= 4 && (alone || ranked[0].Score - ranked[1].Score >= 3) ? Confidence.Medium : Confidence.Low;
            open.Remove(Seller);
            if (Buyer is null && open.Count > 0)
            {
                Buyer = open.OrderBy(p => SellerScore(p, open)).ThenBy(p => p.Places[0].Anchor.Row).First();
                BuyerConfidence = SellerConfidence == Confidence.Medium && open.Count == 1 ? Confidence.Medium : Confidence.Low;
            }
        }
        else if (Buyer is null && open.Count > 0)
        {
            Buyer = open[0];
            BuyerConfidence = open.Count == 1 ? Confidence.Medium : Confidence.Low;
        }
    }

    [GeneratedRegex(@"(?<!\p{L})(?:ust|vat|uid|mwst|tva|btw|p\.?\s?iva|nif|cif|nip|dič|moms|org\.?\s?nr|siret|steuer-?\s?n|st\.-nr)", RegexOptions.IgnoreCase)]
    private static partial Regex TaxRegex();

    [GeneratedRegex(@"@|\bwww\.|(?<!\p{L})(?:tel|t[ée]l|telefon\p{L}*|phone|fon|mobil|fax)(?!\p{L})|\(\d{3}\)\s\d{3}-\d{4}", RegexOptions.IgnoreCase)]
    private static partial Regex ContactRegex();

    [GeneratedRegex(@"(?<![\w.+\-])[\w.+\-]+@(?<d>[\w.\-]+)")]
    private static partial Regex MailRegex();

    [GeneratedRegex(@"kontoinhaber|account\s+(?:holder|name)|titulaire|titular|intestatario|payable\s+to", RegexOptions.IgnoreCase)]
    private static partial Regex HolderRegex();

    private List<string>? _mailDomains;
    private List<string>? _holders;

    /// <summary>The domains of the mail addresses of the text.</summary>
    private List<string> MailDomains => _mailDomains ??= [.. _page.Rows.Select(r => MailRegex().Match(r.Text)).Where(m => m.Success).Select(m => m.Groups["d"].Value).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The rows that name the holder of an account.</summary>
    private List<string> Holders => _holders ??= [.. _page.Rows.Where(r => HolderRegex().IsMatch(r.Text)).Select(r => Key(r.Text)).Distinct(StringComparer.Ordinal)];

    // ------------------------------------------------------------------------------------------------------------ whose tax id

    /// <summary>A tax id of the text and where it stands.</summary>
    /// <param name="Kind">V: a VAT id, with or without its country (P.IVA, NIF); C: a number of the company (SIRET, KvK); T: a German tax number, which only the sender prints.</param>
    /// <param name="Block">The address it stands in or below; null when it stands somewhere else.</param>
    /// <param name="OfBuyer">Its label says that it is that of the customer ("Ihre USt-IdNr.").</param>
    private sealed record TaxId(char Kind, string Digits, TextRow Row, Party? Block, bool OfBuyer);

    [GeneratedRegex(@"(?<!\p{L})(?:(?<t>steuer\s*-?\s*(?:nummer|nr)|st\.?\s*-?\s*nr)|(?<c>siret|siren|kvk|cvr|org\.?\s?-?\s?n(?:umme)?r)|(?<v>p\.?\s?iva|partita\s+iva|nif|cif|nip))(?!\p{L})\.?[\s:.\-]{0,4}(?:nr\.?|n[°º]|nummer)?[\s:.]{0,4}(?<id>[A-Z]{0,2}\d[\d /.\-]{4,20}\d)", RegexOptions.IgnoreCase)]
    private static partial Regex TaxNumberRegex();

    /// <summary>What is his own, said by the words before it.</summary>
    [GeneratedRegex(@"(?<!\p{L})(?:ihre|your|votre|su|uw|vostra|kunden?|customer|client|cliente|klant|empfänger)(?!\p{L})", RegexOptions.IgnoreCase)]
    public static partial Regex OfBuyerRegex();

    [GeneratedRegex(@"(?<!\p{L})(?:iban|bic|swift|\p{L}*bank|sparkasse|\p{L}*kasse|geschäftsführer(?:in)?|gf|amtsgericht|registergericht|hr[ab]|handelsregister|steuernummer|steuer-nr|st\.-nr|sitz|rcs|capital|registered\s+(?:in|office)|company\s+(?:no|number)|kvk|cap\.?\s?soc|rea)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex ImprintRegex();

    /// <summary>Whether a row belongs to what a company prints about itself: its bank, its register, its managers.</summary>
    public bool IsImprint(TextRow row) => ImprintRegex().IsMatch(row.Text) || Beside(row, -1) || Beside(row, 1);

    private bool Beside(TextRow row, int step)
        => _page.Rows.ElementAtOrDefault(row.Index + step) is { } other && !(step < 0 ? row : other).AfterGap && ImprintRegex().IsMatch(other.Text);

    private List<TaxId>? _taxIds;

    private List<TaxId> TaxIds => _taxIds ??= [.. _page.Rows.Where(r => !_skip(r.Index)).SelectMany(TaxIdsOf).Take(MaxTaxIds)];

    private const int MaxTaxIds = 200;

    private IEnumerable<TaxId> TaxIdsOf(TextRow row)
    {
        TaxId At(char kind, string id, int index)
        {
            var cell = row.Cells.Last(c => c.Start <= index || c.Index == 0);
            return new TaxId(kind, string.Concat(id.Where(char.IsDigit)), row, _parties.FirstOrDefault(p => Belongs(p, row, index)), OfBuyerRegex().IsMatch(row.Text[cell.Start..Math.Max(cell.Start, index)]));
        }

        var found = TextValues.FindVatIds(row.Text).Where(v => !TextValues.IsValidIban(v.Id)).Select(v => At('V', v.Id, v.Index)).ToList();
        found.AddRange(TaxNumberRegex().Matches(row.Text).Select(m => At(m.Groups["t"].Success ? 'T' : m.Groups["c"].Success ? 'C' : 'V', m.Groups["id"].Value, m.Groups["id"].Index)).Where(t => found.All(f => f.Digits != t.Digits)));
        return found;
    }

    /// <summary>
    /// What the tax ids say about an address: 3 for the sender, -3 for the customer. The sender has to print his own id, but it can stand in the foot of the page, far from his address. So an id in
    /// an address is that of the sender only when no other one stands outside of all addresses; else that one is his, and the one in the address is the customer's (reverse charge names both).
    /// A German tax number outside says less: many print it beside their VAT id, so it only keeps an address further down from being taken for the sender.
    /// </summary>
    private int TaxEvidence(Party party)
    {
        var own = TaxIds.Where(t => t.Block == party).ToList();
        if (own.Count == 0 || own.Any(t => t.Kind == 'T'))
        {
            return own.Count > 0 || Near(party).Any(t => TaxRegex().IsMatch(t)) ? 3 : 0;
        }

        // The first nine digits of a SIRET are the SIREN; a P.IVA is the VAT id without its country.
        static bool Same(TaxId a, TaxId b) => a.Digits == b.Digits || a.Kind == 'C' && b.Kind == 'C' && (a.Digits.StartsWith(b.Digits, StringComparison.Ordinal) || b.Digits.StartsWith(a.Digits, StringComparison.Ordinal));
        var others = TaxIds.Where(t => t.Block is null).ToList();
        if (own.Any(t => t.OfBuyer || others.Any(o => o.OfBuyer && Same(o, t))))
        {
            return -3;
        }

        others.RemoveAll(o => o.OfBuyer);
        return others.Any(o => own.Any(t => Same(o, t))) ? 3
            : others.Any(o => own.Any(t => t.Kind == o.Kind)) ? -3
            : others.Any(o => o.Kind == 'T') && _parties.Any(p => p.Places[0].Anchor.Row < party.Places[0].Anchor.Row) ? 0
            : 3;
    }

    /// <summary>The texts of the block of an address, from the row of its city down.</summary>
    private List<string> Near(Party party)
        => [.. party.Places.SelectMany(p => Enumerable.Range(p.Anchor.Row, p.Bottom - p.Anchor.Row + 1).Select(r => (Row: _page.Rows[r], p.Anchor)))
            .Select(p => p.Row.Index == p.Anchor.Row ? p.Anchor.Text : _page.InColumn(p.Anchor, p.Row)?.Text ?? string.Empty)];

    private int SellerScore(Party party, List<Party> all)
    {
        var score = party.IsOneLine ? 2 : 0;
        score += party.Places.Count > 1 ? 1 : 0;
        score += party.Places[0].Anchor.Row == all.Min(p => p.Places[0].Anchor.Row) && party.Places[0].Anchor.Index == 0 ? 1 : 0;
        var near = Near(party);
        score += TaxEvidence(party);
        score += near.Any(t => ContactRegex().IsMatch(t)) ? 3 : 0;
        score += near.Any(t => t.Contains("IBAN", StringComparison.OrdinalIgnoreCase)) ? 2 : 0;

        // The name is also the holder of the account, or part of the mail address.
        var name = Key(party.Name);
        var inAddress = party.Name is null ? [] : LongWordRegex().Matches(party.Name).Select(m => m.Value.ToLowerInvariant()).ToList();
        score += inAddress.Any(w => MailDomains.Any(d => d.Contains(w, StringComparison.OrdinalIgnoreCase))) ? 2 : 0;
        score += name.Length > 5 && Holders.Any(h => h.Contains(name, StringComparison.Ordinal)) ? 3 : 0;

        // Side by side at the top: the sender stands on the right of the address window.
        if (party.Places[0].Anchor.Index > 0 && all.Any(o => o != party && o.Places[0].Anchor.Row == party.Places[0].Anchor.Row && o.Places[0].Anchor.Index == 0))
        {
            score += 2;
        }

        return score;
    }

    public void Write(SemanticDocument doc)
    {
        Write(doc, Seller, SellerConfidence, "BT-27", "BT-35", "BT-37", "BT-38", "BT-39", "BT-40");
        Write(doc, Buyer, BuyerConfidence, "BT-44", "BT-50", "BT-52", "BT-53", "BT-54", "BT-55");
        if (Delivery is not null)
        {
            doc.Set("BT-70", Delivery.Name, Confidence.Medium, Delivery.NameWhere);
        }

        if (Seller is null)
        {
            WriteNameOnly(doc);
        }
    }

    private static void Write(SemanticDocument doc, Party? party, Confidence confidence, string name, string street, string city, string postcode, string region, string country)
    {
        if (party is null)
        {
            return;
        }

        doc.Set(name, party.Name, confidence, party.NameWhere);
        doc.Set(street, party.Street, confidence, party.StreetWhere);
        doc.Set(city, party.City, confidence, party.CityWhere);
        doc.Set(postcode, party.Postcode, confidence, party.CityWhere);
        doc.Set(region, party.Region, confidence, party.CityWhere);
        doc.Set(country, party.Country, confidence, party.CityWhere);
    }

    /// <summary>No address of the sender: a name with a legal form at the top or in the foot is a guess.</summary>
    private void WriteNameOnly(SemanticDocument doc)
    {
        var rows = _page.Rows.Where(r => !_skip(r.Index)).ToList();
        var cell = rows.Take(12).Concat(rows.TakeLast(12)).SelectMany(r => r.Cells).Select(c => c with { Text = Pieces(c.Text)[0].Text })
            .FirstOrDefault(c => HasLegalForm(c.Text) && IsAddressLine(c.Text) && Key(c.Text) != Key(Buyer?.Name) && !Belongs(Buyer, _page.Rows[c.Row], c.Start) && RoleOf(_page.Rows[c.Row].Text).Role != Role.Buyer);
        if (cell is null && rows.Count > 0 && rows[0].Cells is { Count: 1 } first && IsAddressLine(first[0].Text) && RoleOf(first[0].Text).Role == Role.None && Key(first[0].Text) != Key(Buyer?.Name))
        {
            cell = first[0];
        }

        if (cell is not null)
        {
            doc.Set("BT-27", cell.Text, Confidence.Low, _page.Where(cell));
        }
    }
}
