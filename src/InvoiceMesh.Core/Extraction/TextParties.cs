using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// Who sends the invoice and who gets it. Every postcode with a city is the end of an address; the street and the name stand above it in the same column, or before it in the
/// same line. Which address is whose is decided by all that is known about them: a label above, the small line of the sender over the address window, the VAT id, the bank and
/// the telephone near it, the foot of the page. The name of a sender is often only in the picture of the letterhead: an address without a name stays an address, and its street
/// (<see cref="TextStreets"/>) is never taken for the name.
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

        /// <summary>What stands beside the street in a line of its own: "Hinterhaus", "2. OG".</summary>
        public string? Addition { get; set; }

        public string? AdditionWhere { get; set; }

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

        /// <summary>A label that names neither of the two stands above it: the place of the work, an object.</summary>
        public bool IsOfOther { get; set; }

        /// <summary>An address whose name the text does not say.</summary>
        public bool IsNameless => Name is null && Postcode is not null && Street is not null && TextStreets.CanBeStreet(Street);

        /// <summary>Only one line stands above the city, and nothing says whether it is a name or a street without a number: "Hinterdorf".</summary>
        public bool IsNameUnsure { get; set; }

        public List<(TextCell Anchor, int Top, int Bottom)> Places { get; } = [];
    }

    private static Regex Label(string pattern) => new($@"^(?:{pattern})\s*(?::|$)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly (Role Role, Regex Label)[] Labels =
    [
        (Role.Delivery, Label(@"liefer(?:adresse|anschrift)|lieferung\s+an|leistungsort|ship(?:ped)?\s*to|deliver(?:ed)?\s*to|delivery\s+address|adresse\s+de\s+livraison|livr[ée]\s+[àa]|direcci[óo]n\s+de\s+(?:entrega|env[íi]o)|indirizzo\s+di\s+(?:consegna|spedizione)|afleveradres|leveringsadresse?|leveransadress|adres\s+dostawy|dodac[íi]\s+adresa")),
        (Role.Buyer, Label(@"rechnungs-?\s?(?:empf[äa]nger(?:in)?|adresse|anschrift)|rechnung\s+(?:an|f[üu]r)|empf[äa]nger(?:in)?|kunde|kundin|auftraggeber(?:in)?|k[äa]ufer|leistungsempf[äa]nger|an|aan|f[üu]r|for|pour|voor|bill(?:ed)?\s*to|invoice(?:d)?\s+to|sold\s*to|credit\s+to|customer|client|buyer|to|factur[ée]e?\s+[àa]|facturer\s+[àa]|adresse\s+de\s+facturation|destinataire|facturar\s+a|cliente|datos\s+del\s+cliente|destinatario|spett\.?(?:le|\.?mo)?(?:\s+ditta)?|fatturare\s+a|cessionario(?:\s?/\s?committente)?(?:\s\(cliente\))?|klant|factuuradres|factuur\s+aan|faktureringsadress|kund|faktureres\s+(?:til)|kunde|fakturaadresse?|nabywca|odb[ěe]ratel|z[áa]kazn[íi]k|faturar\s+a|adquirente")),
        (Role.Seller, Label(@"lieferant|verk[äa]ufer|verkauft\s+(?:von|durch)|sold\s+by|vendu\s+par|vendido\s+por|venduto\s+da|verkocht\s+door|rechnungssteller|absender|auftragnehmer|leistungserbringer|seller|supplier|vendor|from|issued\s+by|vendeur|fournisseur|[ée]metteur|proveedor|vendedor|emisor|fornitore|cedente(?:\s?/\s?prestatore)?(?:\s\(fornitore\))?|mittente|van|leverancier|verkoper|leverant[öo]r|s[äa]ljare|leverand[øo]r|s[æe]lger|sprzedawca|dodavatel|fornecedor")),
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

    // A number belongs to the name of a city only behind these: "Paris Cedex 08", "Praha 1", "Dublin 8".
    private const string City = @"(?:['’][sS]-|['’][tT]\s)?\p{Lu}[\p{L}.'’\-]*(?:[ /](?:\p{L}[\p{L}.'’\-]*|\(\p{L}[\p{L}. ]*\))){0,5}(?:(?<=(?:cedex|CEDEX|Cedex|Praha|PRAHA|Brno|Plzeň|Ostrava|Neuchâtel|Genève|Lausanne|Zürich|Bern|Dublin|DUBLIN))\s\d{1,2}W?)?";

    [GeneratedRegex(@"^(?:(?<cc>[A-Z]{1,3})\s?[-–]\s?)?(?<pc>\d{4}\s?[A-Z]{2}(?=\s['’\p{Lu}])|\d{5}|\d{4}-\d{3}|\d{4}|\d{3}\s\d{2}|\d{2}-\d{3})\s+(?<city>" + City + @")$")]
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
    [GeneratedRegex(@"^(?:(?:haus|post|firmen)?anschrift|adress[es]?|address|indirizzo|direcci[óo]n|herrn?|frau|familie|firma|fa\.?|an(?:\s+(?:die|das|den|herrn|frau|firma))?|z\.\s?h(?:d|\.)\.?|messrs\.?|m\.|mme|mr\.?|mrs\.?|ms\.?|sr\.?|sra\.?|señora?|spett\.?\s?le|gentile(?:\s+signora)?|egr\.?|egregi[oa](?:\s+signora?)?|sig(?:nora?|\.(?:ra)?)?|exmo\.?(?:\(s\))?\.?\s+sr\.?(?:\(s\))?\.?|monsieur|madame|mademoiselle|mlle|de\s+heer|mevrouw|dhr\.?|mevr\.?)$", RegexOptions.IgnoreCase)]
    private static partial Regex HonorificRegex();

    [GeneratedRegex(@"^(?:herrn?|frau|z\.\s?hd?\.?|c/o|attn\.?|attention|abt(?:eilung|\.)?|department|dept\.?|zu\s+händen)\s", RegexOptions.IgnoreCase)]
    private static partial Regex PersonRegex();

    [GeneratedRegex(@"@|\bwww\.|https?:|(?<!\p{L})(?:tel|telefon|fax|mobil|fon|phone|iban|bic|steuer-?n|st\.-nr|ust|mwst|vat|uid|siret|siren|p\.?\s?iva|nif|cif|nip|dič|ič|org\.?\s?nr|btw|tva|kvk|hrb|amtsgericht|projekt|project|objekt|bauvorhaben|kostenstelle|kunden-?\s?n(?:r|ummer)|customer\s+(?:no|number|id))(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex NoAddressRegex();

    // The person in charge, or the person a letter is for: a line inside an address that is neither a name of the party nor a street.
    [GeneratedRegex(@"^(?:inh(?:aber(?:in)?)?|gesch[äa]ftsf[üu]hrer(?:in)?|gf|owner|prop(?:rietor)?|attn?|attention|z\.\s?h(?:d|\.)|zu\s+h[äa]nden|c/o|à\s+l['’]attention\s+de|t\.a\.v|all['’]attenzione\s+di)\s*[.:]|^(?:au\s+)?capital(?:e)?\s|^(?:siret|siren|rcs|r\.c\.s)\b", RegexOptions.IgnoreCase)]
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

    [GeneratedRegex(@"^(?:Herrn?|Frau|Monsieur|Madame|Mademoiselle|Mme|Mlle|Mevrouw|Mevr\.|[Dd]e heer|Dhr\.|Mr\.?|Mrs\.?|Ms\.?|Sig\.(?:ra)?|Sz\. P\.)\s+(?=\p{Lu}\S*\s+\S)")]
    private static partial Regex SalutationRegex();

    [GeneratedRegex(@"^van\s*(?::|$)", RegexOptions.IgnoreCase)]
    private static partial Regex RouteRegex();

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

        // "Rechnung an:     Muster GmbH, Lindenallee 7, 80331 München": the label is a cell of its own. One with an address below it, also over an empty line, is the head of another column.
        if (role == Role.None && pieces.Count > 1 && cell.Index > 0 && _page.Rows[cell.Row].Cells[cell.Index - 1] is var beside && beside.Text.TrimEnd().EndsWith(':') && RoleOf(beside.Text) is { Behind.Length: 0 } label
            && !((_page.Next(beside, 1, _skip) ?? _page.Rows.Skip(cell.Row + 1).Take(1).Where(r => !_skip(r.Index)).Select(r => _page.InColumn(beside, r)).FirstOrDefault()) is { } own && IsAddressLine(own.Text)))
        {
            role = label.Role;
        }

        // "Bauvorhaben: Lindenallee 7, 80331 München", in one cell or in two: neither of the two.
        var isOfOther = role == Role.None && (PlaceLabelRegex().IsMatch(cell.Text.Trim()) || cell.Index > 0 && IsLabelOfOther(_page.Rows[cell.Row].Cells[cell.Index - 1].Text));

        for (var i = 0; i < pieces.Count; i++)
        {
            var party = new Party { Label = role, IsOfOther = isOfOther };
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
        var nameFirst = before.Count >= 2 && (before[0].Any(char.IsDigit) && !HasLegalForm(before[0]) ? IsNameWithNumber(before) : !IsPartOfStreet(before, cell.Row, role)) || before.Count == 1 && !before[0].Any(char.IsDigit) && HasLegalForm(before[0]);
        if (!nameFirst && role == Role.None && !PlaceLabelRegex().IsMatch(cell.Text.Trim()))
        {
            while (lines.Count < 6 && (_page.Next(current, -1, _skip) ?? (current == cell ? OnlyAbove(cell) : _page.Next(cell with { Row = current.Row }, -1, _skip))) is { } cellAbove)
            {
                // "Kunde:" at the edge and the address indented below it: the label is nearer than what stands above in the column.
                if (Enumerable.Range(cellAbove.Row + 1, current.Row - cellAbove.Row - 1).Select(r => _page.Rows[r].Cells)
                    .FirstOrDefault(c => c.Count == 1 && c[0].Start <= current.Start && c[0].Start >= current.Start - 12 && RoleOf(c[0].Text) is { Role: not Role.None, Behind.Length: 0 }) is { } between)
                {
                    (party.Label, top) = (RoleOf(between[0].Text).Role, between[0].Row);
                    break;
                }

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

                if (IsPlaceLabel(cellAbove.Text))
                {
                    party.IsOfOther = true;
                    break;
                }

                // The country is the last line of the address before.
                if (CountryOf(cellAbove.Text) is not null)
                {
                    break;
                }

                if (!IsAddressLine(cellAbove.Text))
                {
                    belowSender = IsLineOfSender(cellAbove.Text);
                    party.IsOfOther |= IsLabelOfOther(cellAbove.Text);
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
                belowSender = IsLineOfSender(sender.Text);
                party.IsOfOther |= IsLabelOfOther(sender.Text);
            }
        }

        // "Bill to:" stands in the row above "The Steak House, 14 Harbour Road": the label asks for a name, so it is not that of a house.
        nameFirst |= lines.Count == 0 && before.Count >= 2 && party.Label is Role.Buyer or Role.Seller && TextStreets.IsNameOfHouse(before[0]) && TextStreets.KindOf(before[0]) == TextStreets.Kind.None;
        party.IsBelowSender = belowSender;
        if (before.Count == 0 && (lines.Count >= 3 || lines.Count == 2 && TextStreets.KindOf(lines[1].Text) == TextStreets.Kind.Street) && Counties.Contains(party.City!) && CityRegex().IsMatch(lines[0].Text))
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

        party.IsOneLine = before.Count > 0 && lines.Count == 0;
        if (before.Count > 0)
        {
            lines.Add(cell with { Text = string.Join(", ", before) });
        }

        TakeStreet(party, lines, before.Count > 0);
        var name = lines.FirstOrDefault(l => !HonorificRegex().IsMatch(l.Text.Trim()) && !PersonRegex().IsMatch(l.Text)) ?? lines.FirstOrDefault(l => !HonorificRegex().IsMatch(l.Text.Trim()));
        if (name is not null)
        {
            var text = PersonRegex().IsMatch(name.Text) ? TitleOfPersonRegex().Replace(name.Text, string.Empty) : name.Text;
            (party.Name, party.NameWhere) = (NameOf(text), _page.Where(name));
        }

        return top;
    }

    /// <summary>"Madame Hélène Courcelle": the name of a customer without the salutation. "Mr Smith" stays, and so does a shop that is called "Madame Coco".</summary>
    private static string WithoutSalutation(string name) => HasLegalForm(name) ? name : SalutationRegex().Replace(name, string.Empty);

    /// <summary>
    /// Takes the street and what belongs to it out of the lines of an address, from the top down; what is left are its names. The place says more than the words: the street is the lowest line with
    /// the number of a house. Without one it is a line with a word of a street, a post office box, or the one right above the city.
    /// </summary>
    private void TakeStreet(Party party, List<TextCell> lines, bool isLastStreet)
    {
        var kinds = lines.Select(l => TextStreets.KindOf(l.Text)).ToList();
        var street = Enumerable.Range(0, lines.Count).LastOrDefault(i => TextStreets.HasNumber(lines[i].Text) && (kinds[i] == TextStreets.Kind.Street || kinds[i] == TextStreets.Kind.Perhaps && !IsNameWithYear(i)), -1);

        // What only has the form of a street ("Schwarzer Bär 6") is one when no better line is there, or when another party stands between the two: the better one is the address of an owner, and this that of the manager.
        var formed = Enumerable.Range(0, lines.Count).LastOrDefault(i => TextStreets.IsFormOfStreet(lines[i].Text) && !PersonRegex().IsMatch(lines[i].Text) && !IsNameWithYear(i), -1);
        if (formed > street && (street < 0 || Enumerable.Range(street + 1, formed - street - 1).Any(i => kinds[i] == TextStreets.Kind.None)))
        {
            street = formed;
        }

        var word = Enumerable.Range(0, lines.Count).LastOrDefault(i => kinds[i] == TextStreets.Kind.Perhaps && !TextStreets.HasNumber(lines[i].Text), -1);
        street = word > street && (street < 0 || kinds[street] != TextStreets.Kind.Street) ? word : street;
        street = street >= 0 ? street : kinds.LastIndexOf(TextStreets.Kind.PostBox);
        street = street >= 0 ? street : kinds.LastIndexOf(TextStreets.Kind.Street);
        // Only the sender has his name as a picture. Below a label or the line of a sender the address begins with the name, unless that is certainly a street: "Jan van der Laan", "Kulturhaus 7".
        var beginsWithName = !isLastStreet && (party.Label is Role.Buyer or Role.Seller || party.IsBelowSender);
        if (street < 0 && lines.Count > 0 && (isLastStreet || lines.Count > 1 || !beginsWithName && TextStreets.IsNameOfHouse(lines[0].Text) || kinds[^1] == TextStreets.Kind.Addition
            || lines[0].Text.Any(char.IsDigit) && !HasLegalForm(lines[0].Text) && !TextStreets.IsName(lines[0].Text)))
        {
            street = lines.Count - 1;
        }

        if (beginsWithName && street == 0 && kinds[0] is TextStreets.Kind.None or TextStreets.Kind.Perhaps && !TextStreets.HasNumberOfHouse(lines[0].Text))
        {
            var below = kinds.FindLastIndex(k => k is TextStreets.Kind.None or TextStreets.Kind.PostBox);
            party.IsNameUnsure = below > 0 || TextStreets.CanBePerson(lines[0].Text) || TextStreets.HasYear(lines[0].Text);
            street = below > 0 ? below : party.IsNameUnsure ? -1 : 0;
        }

        if (street < 0)
        {
            party.IsNameUnsure |= party.Label == Role.None && lines.Count == 1 && !HasLegalForm(lines[0].Text) && !TextStreets.IsName(lines[0].Text);
            return;
        }

        (party.Street, party.StreetWhere) = (lines[street].Text, _page.Where(lines[street]));
        var first = street;
        while (first > 0 && kinds[first - 1] is TextStreets.Kind.Street or TextStreets.Kind.PostBox or TextStreets.Kind.Addition)
        {
            first--;
        }

        var beside = Enumerable.Range(first, lines.Count - first).Where(i => i != street).ToList();
        if (beside.Count > 0)
        {
            (party.Addition, party.AdditionWhere) = (string.Join(", ", beside.Select(i => lines[i].Text.Trim())), _page.Where(lines[beside[0]]));
        }

        var names = Enumerable.Range(0, first).Where(i => kinds[i] is TextStreets.Kind.None or TextStreets.Kind.Perhaps).Select(i => lines[i]).ToList();
        lines.Clear();
        lines.AddRange(names);

        // "TSV Neuhausen 1898", "Sport 2000": a year is no number of a house when another line can be the street.
        bool IsNameWithYear(int line) => TextStreets.HasYear(lines[line].Text) && Enumerable.Range(line + 1, lines.Count - line - 1).Any(i => kinds[i] != TextStreets.Kind.Addition);
    }

    /// <summary>
    /// "Zone artisanale Les Oliviers, 12 rue ...", "Clos des Peupliers, 9B": what stands first in the line belongs to the street. A house can have a name like a company ("Beacon House, 40 Weavers Way"): it is
    /// that of the company when a label asks for it, or when the text says it somewhere else as well.
    /// </summary>
    private bool IsPartOfStreet(List<string> pieces, int row, Role role)
        => TextStreets.IsNumberOnly(pieces[1]) || TextStreets.KindOf(pieces[0]) switch
        {
            TextStreets.Kind.None => role == Role.None && TextStreets.IsNameOfHouse(pieces[0]) && TextStreets.KindOf(pieces[1]) == TextStreets.Kind.Street && !IsSaidElsewhere(pieces[0], row),
            TextStreets.Kind.Perhaps => pieces.Skip(1).All(p => TextStreets.KindOf(p) is not (TextStreets.Kind.Street or TextStreets.Kind.Perhaps) && !TextStreets.IsFormOfStreet(p)),
            _ => true,
        };

    /// <summary>"Studio 47, Querstraße 47": the first piece has a number, but the second one is certainly the street.</summary>
    private static bool IsNameWithNumber(List<string> pieces)
        => TextStreets.KindOf(pieces[0]) is TextStreets.Kind.None or TextStreets.Kind.Perhaps && !TextStreets.IsNumberOnly(pieces[0]) && TextStreets.KindOf(pieces[1]) == TextStreets.Kind.Street;

    private List<string>? _keys;
    private int _lookups;

    private const int MaxLookups = 200;

    /// <summary>Whether another row or a mail address says a name as well. Bounded: every line of a text can be the address of another house.</summary>
    private bool IsSaidElsewhere(string name, int row)
    {
        if (Key(name) is not { Length: > 3 } key || ++_lookups > MaxLookups)
        {
            return false;
        }

        _keys ??= [.. _page.Rows.Select(r => Key(r.Text))];
        return _keys.Where((_, i) => i != row).Any(k => k.Contains(key, StringComparison.Ordinal)) || MailDomains.Any(d => Key(d).Contains(key, StringComparison.Ordinal));
    }

    /// <summary>The small line of the sender over the address window: name, street and city, or without the name when that is in the picture above.</summary>
    private bool IsLineOfSender(string text)
        => Pieces(text) is { Count: >= 2 } pieces && pieces.Any(p => IsPostcodeAndCity(p.Text)) && (pieces.Count >= 3 || TextStreets.KindOf(pieces[0].Text) == TextStreets.Kind.Street);

    /// <summary>"Objekt:", "Bauvorhaben": the address below is a place, not that of one of the two.</summary>
    private static bool IsPlaceLabel(string text) => PlaceLabelRegex().Match(text.Trim()) is { Success: true } m && m.Length >= text.Trim().TrimEnd(':').TrimEnd().Length;

    private static bool IsLabelOfOther(string text) => PlaceLabelRegex().IsMatch(text.Trim()) || text.TrimEnd().EndsWith(':') && !AddressLabelRegex().IsMatch(text);

    [GeneratedRegex(@"^(?:(?:objekt|projekt|bau|baustellen?|einsatz|montage|leistungs|ausf[üu]hrungs|abnahme|liefer|verbrauchs)(?:adresse|anschrift|ort|stelle)?|bauvorhaben|bv|standort|filiale|site|project|chantier|cantiere|obra)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceLabelRegex();

    [GeneratedRegex(@"(?:anschrift|adresse|address|sitz|kontakt|contact|si[èe]ge|sede|indirizzo|direcci[óo]n|adres)", RegexOptions.IgnoreCase)]
    private static partial Regex AddressLabelRegex();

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
                // "Van: Rotterdam   Naar: Duisburg" is the way of a load; the label counts over an address only.
                if (role == Role.None || RouteRegex().IsMatch(cell.Text) || _parties.Count >= 2 * MaxParties || _parties.Any(p => p.Label == role && p.Places.Any(l => row.Index >= l.Top && row.Index <= l.Bottom)))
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

                if (name is null || !IsAddressLine(name.Text) || HonorificRegex().IsMatch(name.Text) || !LooksLikeNameRegex().IsMatch(name.Text) || NumberWordRegex().IsMatch(name.Text) || IsStreetOf(name, role))
                {
                    continue;
                }

                var party = new Party { Label = role, Name = name.Text.Trim(), NameWhere = _page.Where(name) };
                party.Places.Add((name, row.Index, Math.Max(name.Row, row.Index)));
                _parties.Add(party);
            }
        }
    }

    /// <summary>"Leistungsort: Lindenallee 7": what a label names can be a street. What only looks like one is a name when the street stands below it, or when the label asks for a person or company.</summary>
    private bool IsStreetOf(TextCell name, Role role)
    {
        var below = _page.Next(name, 1, _skip)?.Text;
        return TextStreets.KindOf(name.Text) switch
        {
            TextStreets.Kind.None => role == Role.Delivery && TextStreets.IsFormOfStreet(name.Text),
            TextStreets.Kind.Perhaps => below is not null && Pieces(below).Any(p => IsPostcodeAndCity(p.Text)) || (role == Role.Delivery || TextStreets.HasNumber(name.Text)) && (below is null || TextStreets.KindOf(below) != TextStreets.Kind.Street),
            _ => true,
        };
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

                // The place of the work can be the address of the customer: that makes it no line of a sender.
                a.IsOneLine = a.IsOneLine && !(a.Name is null && a.IsOfOther) || b.IsOneLine && !(b.Name is null && b.IsOfOther);
                if (a.Name is null || b.Name is not null && !SameName(a, b) && b.Name.Length > a.Name.Length)
                {
                    (a.Name, a.NameWhere) = (b.Name, b.NameWhere);
                }

                if (a.Street is null)
                {
                    (a.Street, a.StreetWhere) = (b.Street, b.StreetWhere);
                }

                if (a.Addition is null)
                {
                    (a.Addition, a.AdditionWhere) = (b.Addition, b.AdditionWhere);
                }

                if (a.Postcode is null)
                {
                    (a.Postcode, a.City, a.CityWhere) = (b.Postcode, b.City, b.CityWhere);
                }

                a.Region ??= b.Region;
                a.Country ??= b.Country;
                a.IsNameUnsure &= b.IsNameUnsure;
                a.IsBelowSender |= b.IsBelowSender;
                a.Places.AddRange(b.Places);
                _parties.RemoveAt(j);
            }
        }
    }

    private void Decide()
    {
        Buyer = Labelled(Role.Buyer);
        Seller = Labelled(Role.Seller);
        Delivery = _parties.FirstOrDefault(p => p.Label == Role.Delivery && p.Name is not null);

        // "From: 14 Harbour Road, Leeds LS2 8JT" can be the start of a way: a label over an address without a name counts when no address with one is left for the place.
        var named = _parties.Count(p => p.Label == Role.None && p.Name is not null && p.Postcode is not null);
        Seller = Seller is { Name: null } && named > (Buyer is null ? 1 : 0) ? null : Seller;
        Buyer = Buyer is { Name: null } && named > (Seller is null ? 1 : 0) ? null : Buyer;
        SellerConfidence = Seller is null ? Confidence.Low : Confidence.Medium;
        BuyerConfidence = Buyer is null ? Confidence.Low : Confidence.Medium;

        // An address without a name can be any place the text speaks of. When there are enough with one, or only the sender is looked for, it counts as the first of the page, in the foot below the
        // sums, or with what only the sender or the customer has beside it. The tax id of a sender with a name says more than all of that.
        var open = _parties.Where(p => p.Label == Role.None && p.Postcode is not null && (p.Name is not null || p.IsNameless && !p.IsOfOther)).ToList();
        var first = _parties.Where(p => p.Postcode is not null).Select(p => p.Places[0].Anchor.Row).DefaultIfEmpty(0).Min();
        var foot = _page.Rows.Where(r => _skip(r.Index)).Select(r => r.Index).DefaultIfEmpty(_page.Rows.Count).Max();
        var isEnough = open.Count(p => p.Name is not null) >= (Seller is null ? 1 : 0) + (Buyer is null ? 1 : 0);
        if (isEnough || Buyer is not null)
        {
            var isKnown = isEnough && open.Any(p => p.Name is not null && !p.IsBelowSender && TaxEvidence(p) > 0);
            if (isEnough && open.Any(p => p.Name is not null && !p.IsBelowSender && p.Places[0].Anchor.Row == open.Min(o => o.Places[0].Anchor.Row) && (Buyer is not null || p.IsOneLine)))
            {
                open.RemoveAll(p => p.Name is null); // the letterhead has a name: a post office box in the foot is his as well
            }

            open.RemoveAll(p => p.Name is null && (isKnown ? TaxEvidence(p) <= 0 : !p.IsBelowSender && p.Places[0].Anchor.Row != first && p.Places[0].Anchor.Row < foot && !HasEvidence(p)));
        }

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

            // One address is labelled as that of the customer and only one other is left: that is the sender, when it has a name, evidence, or is the letterhead. Else the evidence has to be clear.
            SellerConfidence = Buyer is not null && alone && (Seller.Name is not null || HasEvidence(Seller) || Seller.Places[0].Anchor.Row == first && TextStreets.KindOf(Seller.Street!) == TextStreets.Kind.Street) || ranked[0].Score >= 4 && (alone || ranked[0].Score - ranked[1].Score >= 3) ? Confidence.Medium : Confidence.Low;
            open.Remove(Seller);
            if (Buyer is null && open.Count > 0)
            {
                Buyer = open.OrderBy(p => SellerScore(p, open)).ThenBy(p => p.Places[0].Anchor.Row).First();
                BuyerConfidence = SellerConfidence == Confidence.Medium && open.Count == 1 && Buyer.Name is not null ? Confidence.Medium : Confidence.Low;
            }
        }
        else if (Buyer is null && open.Count > 0)
        {
            Buyer = open.Find(p => p.Name is not null) ?? open[0];
            BuyerConfidence = open.Count == 1 && Buyer.Name is not null ? Confidence.Medium : Confidence.Low;
        }
    }

    private Party? Labelled(Role role)
        => _parties.Where(p => p.Label == role && (p.Name is not null || p.IsNameless)).OrderByDescending(p => p.Name is not null).ThenByDescending(p => p.Postcode is not null).FirstOrDefault();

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

    /// <summary>Whether more than its place says that an address is that of one of the two: an id, a telephone, an account beside it, or that it stands in the text twice.</summary>
    private bool HasEvidence(Party party)
        => party.Places.Count > 1 || TaxEvidence(party) != 0 || Near(party).Any(t => ContactRegex().IsMatch(t) || t.Contains("IBAN", StringComparison.OrdinalIgnoreCase));

    private int SellerScore(Party party, List<Party> all)
    {
        var score = party.IsOneLine ? 2 : 0;
        score += party.Places.Count > 1 ? 1 : 0;
        score -= party.Street is { } street && TextStreets.KindOf(street) == TextStreets.Kind.PostBox ? 1 : 0;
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
        Write(doc, Seller, SellerConfidence, "BT-27", "BT-35", "BT-36", "BT-37", "BT-38", "BT-39", "BT-40");
        Write(doc, Buyer, BuyerConfidence, "BT-44", "BT-50", "BT-51", "BT-52", "BT-53", "BT-54", "BT-55");
        if (Delivery is not null)
        {
            doc.Set("BT-70", Delivery.Name, Confidence.Medium, Delivery.NameWhere);
        }

        if (Seller?.Name is null || IsStreetOnly(Seller))
        {
            WriteNameOnly(doc);
        }
    }

    /// <summary>
    /// "Hinterdorf", "Le Bourg" as the only line of the sender: he has to print his street, but not his name as text. So the word is likely the street of a village and never his name, unless his
    /// mail address or his account has it too.
    /// </summary>
    private bool IsStreetOnly(Party party)
        => party is { IsNameUnsure: true, Name: { } name } && TextStreets.IsOneWord(name) && Key(name) is var key && !MailDomains.Any(d => Key(d).Contains(key, StringComparison.Ordinal)) && !Holders.Any(h => h.Contains(key, StringComparison.Ordinal));

    private void Write(SemanticDocument doc, Party? party, Confidence confidence, string name, string street, string addition, string city, string postcode, string region, string country)
    {
        if (party is null)
        {
            return;
        }

        if (name != "BT-27" || !IsStreetOnly(party))
        {
            doc.Set(name, name == "BT-44" && party.Name is not null ? WithoutSalutation(party.Name) : party.Name, party.IsNameUnsure ? Confidence.Low : confidence, party.NameWhere);
        }

        doc.Set(street, party.Street, confidence, party.StreetWhere);
        doc.Set(addition, party.Addition, confidence, party.AdditionWhere);
        doc.Set(city, party.City, confidence, party.CityWhere);
        doc.Set(postcode, party.Postcode, confidence, party.CityWhere);
        doc.Set(region, party.Region, confidence, party.CityWhere);
        doc.Set(country, party.Country, confidence, party.CityWhere);
    }

    /// <summary>No address of the sender, or one without a name: a name with a legal form at the top or in the foot is a guess. A street is none.</summary>
    private void WriteNameOnly(SemanticDocument doc)
    {
        var rows = _page.Rows.Where(r => !_skip(r.Index)).ToList();
        var cell = rows.Take(12).Concat(rows.TakeLast(12)).SelectMany(r => r.Cells).Select(c => c with { Text = Pieces(c.Text)[0].Text })
            .FirstOrDefault(c => HasLegalForm(c.Text) && IsAddressLine(c.Text) && LooksLikeCompany(c.Text) && !BankRegex().IsMatch(c.Text) && TextStreets.KindOf(c.Text) == TextStreets.Kind.None && _parties.All(p => Key(c.Text) != Key(p.Name))
                && !Belongs(Buyer, _page.Rows[c.Row], c.Start) && RoleOf(_page.Rows[c.Row].Text).Role != Role.Buyer);
        if (cell is null && rows.Count > 0 && rows[0].Cells is { Count: 1 } first && IsAddressLine(first[0].Text) && RoleOf(first[0].Text).Role == Role.None && _parties.All(p => Key(first[0].Text) != Key(p.Name))
            && TextStreets.KindOf(first[0].Text) == TextStreets.Kind.None && !TextStreets.IsFormOfStreet(first[0].Text) && !Belongs(Buyer, rows[0], first[0].Start) && !Belongs(Seller, rows[0], first[0].Start)
            && !(_page.Next(first[0], 1, _skip) is { } below && Pieces(below.Text).Any(p => IsPostcodeAndCity(p.Text))) && LooksLikeCompany(first[0].Text))
        {
            cell = first[0];
        }

        if (cell is not null)
        {
            doc.Set("BT-27", cell.Text, Confidence.Low, _page.Where(cell));
        }
    }

    /// <summary>The first line of a text is no name when it is the number of the page, an id, the owner, or a slogan ("Kühlen. Lüften. Warten.").</summary>
    private static bool LooksLikeCompany(string text)
        => LooksLikeNameRegex().IsMatch(text) && text.Count(char.IsDigit) < 5 && !NoCityRegex().IsMatch(text) && !InBetweenRegex().IsMatch(text.Trim()) && !SloganRegex().IsMatch(text.Trim());

    [GeneratedRegex(@"\p{L}{3,}[.!]\s+\p{Lu}.*[.!]$|[!?]$")]
    private static partial Regex SloganRegex();

    [GeneratedRegex(@"(?:bank|sparkasse|kasse)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex BankRegex();
}
