using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// What a line of an address says by its words: whether it is the street. A name that is only in the picture of a letterhead is not in the text, and then the street is the first line of the address:
/// it must not be taken for the name. No list knows every street, and a name can look like one ("Stockwerkeigentümer Seidenweg 12", "Penny Lane"): <see cref="TextParties"/> decides by the place of the
/// line, with the help of these kinds.
/// </summary>
internal static partial class TextStreets
{
    public enum Kind
    {
        /// <summary>The words do not say that it is a street.</summary>
        None,

        /// <summary>A street or a name: "Lände 7", "School Road", "Hansen Seidenweg 12". Above the city it is the street, above a street it is a name.</summary>
        Perhaps,

        /// <summary>What stands beside a street: "Hinterhaus", "2. OG", "Suite 400".</summary>
        Addition,

        /// <summary>"Postfach 12 34": it can stand beside a street and instead of one.</summary>
        PostBox,

        /// <summary>A street with a number, or an estate.</summary>
        Street,
    }

    /// <summary>No line of an address is longer. It also keeps the expressions below from a line that is thousands of characters long.</summary>
    private const int MaxLength = 90;

    /// <summary>What a line is that can have several pieces ("Unit 4, Mill Lane", "Lindenallee 7, Hinterhaus"). One that begins with something else ("Galerie Nord, Lindenallee 7") is no street.</summary>
    public static Kind KindOf(string line)
    {
        if (Prepare(line) is not { } text)
        {
            return Kind.None;
        }

        var pieces = PieceRegex().Split(text).Select(p => p.Trim().TrimEnd(')')).Where(p => p.Length > 0).ToList();
        var kinds = pieces.Select(KindOfPiece).ToList();
        if (kinds.Count < 2)
        {
            return kinds.FirstOrDefault();
        }

        return kinds[0] switch
        {
            // Behind the street anything can stand: a floor, a part of the town.
            Kind.Street or Kind.PostBox => kinds[0],
            Kind.None => kinds.Skip(1).All(k => k == Kind.Addition) && !IsName(pieces[0]) && pieces.Skip(1).Any(HasNumber) ? Kind.Addition : Kind.None,
            _ => kinds.Contains(Kind.Street) || kinds.Contains(Kind.Perhaps) && pieces.Exists(HasNumber) ? Kind.Street : kinds.Max(),
        };
    }

    /// <summary>Whether a line has the form of a street, whatever its words are: a few words and the number of a house behind them ("Schwarzer Bär 6") or before them ("27 Montée de la Grande Côte").</summary>
    public static bool IsFormOfStreet(string line)
        => Prepare(line) is { } said && KindOf(line) is Kind.None && WithoutAddition(said) is var text && !IsOther(text) && text.Count(char.IsDigit) <= 9 && (HouseNumberRegex().IsMatch(text) || NumberBeforeRegex().IsMatch(text)) && text.Count(c => c == ' ') <= 7;

    /// <summary>Whether the line right above a city can be its street: it is one by its words, or it has a number and nothing says that it is something else.</summary>
    public static bool CanBeStreet(string line)
        => KindOf(line) != Kind.None || IsNameOfHouse(line) || Prepare(line) is { } text && HasNumber(text) && text.Count(char.IsDigit) <= 9 && !IsOther(text);

    /// <summary>Whether a line ends with a number that is likely a year: "TSV Neuhausen 1898".</summary>
    public static bool HasYear(string text) => YearRegex().IsMatch(text.TrimEnd());

    /// <summary>"Petra Damm", "Jan van der Laan", "Peter Steinweg": the last word is a surname as well.</summary>
    public static bool CanBePerson(string text) => SurnameRegex().IsMatch(text.Trim()) && !LeadRegex().IsMatch(text.Trim().Split(' ')[0]);

    /// <summary>Whether a line has a number that can be that of a house.</summary>
    public static bool HasNumber(string text) => text.Any(char.IsDigit);

    /// <summary>"988/31", "12-14", "7 b": a number at the end of a line that only a house has.</summary>
    public static bool HasNumberOfHouse(string text) => NumberOfHouseRegex().IsMatch(text.TrimEnd());

    /// <summary>"9B", "s/n": the number of a house in a piece of its own.</summary>
    public static bool IsNumberOnly(string text) => NumberOnlyRegex().IsMatch(text.Trim());

    /// <summary>"Beacon House": in an English address it stands before the street, but a company can have such a name as well.</summary>
    public static bool IsNameOfHouse(string text) => HouseRegex().IsMatch(text.Trim());

    /// <summary>One word, or one behind an article: "Hinterdorf", "Le Bourg", "The Shambles".</summary>
    public static bool IsOneWord(string text) => OneWordRegex().IsMatch(text.Trim());

    /// <summary>Whether the first word says that it is the name of somebody: "Hotel Bellevue", "WEG Lindenallee 7".</summary>
    public static bool IsName(string text) => PartyRegex().IsMatch(text.Trim());

    [GeneratedRegex(@"^(?:(?:the|le|la|les|il|lo|el|los|las|der|die|das|de|het)\s|l['’]|'t\s)?\p{L}[\p{L}\-]*$", RegexOptions.IgnoreCase)]
    private static partial Regex OneWordRegex();

    private static bool IsOther(string text) => TextParties.HasLegalForm(text) || PartyRegex().IsMatch(text) || SentenceRegex().IsMatch(text);

    /// <summary>The line without what stands around it, with the number of the house beside the street: "12, rue de la Paix", "Clos des Peupliers, 9B".</summary>
    private static string? Prepare(string line)
    {
        var text = line.Trim();
        if (text.Length is < 2 or > MaxLength || text.Contains(':', StringComparison.Ordinal) || text.Contains('@', StringComparison.Ordinal))
        {
            return null;
        }

        text = NumberFirstRegex().Replace(text.TrimStart('·', '•', '|', ',', '-', '–').TrimStart(), "$1 ");
        text = NumberBehindRegex().Replace(text, " $1", 1);

        // "Lindenallee 7 Hinterhaus": as if there were a comma.
        return BehindNumberRegex().Replace(text, m => AdditionRegex().IsMatch(m.Groups["rest"].Value) ? $"{m.Groups["street"].Value}, {m.Groups["rest"].Value}" : m.Value, 1);
    }

    /// <summary>The line without the floors and buildings at its end.</summary>
    private static string WithoutAddition(string text)
    {
        while (text.LastIndexOf(',') is > 0 and var at && KindOfPiece(text[(at + 1)..].Trim()) == Kind.Addition)
        {
            text = text[..at];
        }

        return text;
    }

    private static Kind KindOfPiece(string text)
    {
        if (PostBoxRegex().IsMatch(text))
        {
            return Kind.PostBox;
        }

        // Before the legal forms: "88 Harbor Dr SE" is no company.
        if (NumberedEnglishRegex().IsMatch(text) || EstateRegex().IsMatch(text))
        {
            return Kind.Street;
        }

        // "Località Pian dei Mori snc" is a street without a number, "Riva Costruzioni snc" a company.
        if (RomanceRegex().IsMatch(text) && WithoutNumberRegex().IsMatch(text))
        {
            return Kind.Perhaps;
        }

        if (TextParties.HasLegalForm(text) || PartyRegex().IsMatch(text) || SentenceRegex().IsMatch(text))
        {
            return Kind.None;
        }

        if (AdditionRegex().IsMatch(text))
        {
            return Kind.Addition;
        }

        if (ZoneRegex().IsMatch(text) || ShortZoneRegex().IsMatch(text) || SlavicRegex().IsMatch(text))
        {
            return Kind.Street;
        }

        if (RomanceRegex().IsMatch(text))
        {
            return HasNumber(text) ? Kind.Street : Kind.Perhaps;
        }

        if (EnglishRegex().IsMatch(text))
        {
            return Kind.Perhaps;
        }

        // The languages that write the number behind the street: the word before the number says what it is.
        var number = HouseNumberRegex().Match(text);
        var words = (number.Success ? text[..number.Index] : text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 7 || char.IsLower(words[0][0]))
        {
            return Kind.None;
        }

        var last = words[^1];
        if (number.Success)
        {
            return StreetWordRegex().IsMatch(last) && words[..^1].All(w => LeadRegex().IsMatch(w) || AdjectiveRegex().IsMatch(w)) && words.Length > 1
                   || StreetEndRegex().IsMatch(last) && words[..^1].All(LeadRegex().IsMatch)
                   || words.Length > 1 && (PlaceRegex().IsMatch(words[0]) || StreetWordRegex().IsMatch(words[0]) && ToRegex().IsMatch(words[1])) ? Kind.Street
                : StreetEndRegex().IsMatch(last) || WeakEndRegex().IsMatch(last) || StreetWordRegex().IsMatch(last) && words.Length > 1 || words.Length == 1 && last.Length >= 4 && last.All(c => char.IsLetter(c) || c is '-' or '\'' or '’' or '.') ? Kind.Perhaps
                : Kind.None;
        }

        // Without a number only a word that nothing else has: "Dorfstraße", "Am Alten Weg". A person can be called Rosenberg, a village Schönfeld.
        return StreetEndRegex().IsMatch(last) || StreetWordRegex().IsMatch(last) && words.Length > 1 || words.Length is > 1 and <= 4 && PrepositionRegex().IsMatch(words[0]) ? Kind.Perhaps : Kind.None;
    }

    /// <summary>"12, rue de la Paix": the comma behind the number of a house.</summary>
    [GeneratedRegex(@"^(\d{1,5}\s?(?:bis|ter|quater|[a-z])?)\s?,\s*", RegexOptions.IgnoreCase)]
    private static partial Regex NumberFirstRegex();

    /// <summary>"Clos des Peupliers, 9B": the comma before it.</summary>
    [GeneratedRegex(@"\s?,\s*(\d{1,4}\s?[a-z]{0,2}|s/n|snc)(?=\s*(?:$|[,(]))", RegexOptions.IgnoreCase)]
    private static partial Regex NumberBehindRegex();

    [GeneratedRegex(@"^(?:n[°º.]?\s?|nr\.?\s?)?\d{1,4}\s?[a-z]{0,2}$|^(?:s/n|snc|s\.n\.c\.|sn)$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberOnlyRegex();

    [GeneratedRegex(@"\s\d{1,4}(?:\s?[a-z]|\s?[a-z]?\s?[-–/]\s?\d{1,4}\s?[a-z]?)$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberOfHouseRegex();

    [GeneratedRegex(@"\s(?:1[89]|20)\d{2}$")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"^\p{Lu}[\p{L}\-]+\s(?:(?:van|de|van de[rn]?|von|zur?)\s)?(?:Damm|Ring|Wall|Graben|Steig|Markt|Weg|Lane|Laan|Straat|Plein|\p{Lu}\p{Ll}{2,}weg)$")]
    private static partial Regex SurnameRegex();

    [GeneratedRegex(@"^(?<street>\D*\p{L}\D*\s\d{1,4}\s?[a-z]?(?:\s?[-–/]\s?\d{1,4}\s?[a-z]?)?)\s+(?<rest>[^,(]+)(?=$|[,(])", RegexOptions.IgnoreCase)]
    private static partial Regex BehindNumberRegex();

    [GeneratedRegex(@"\s(?:snc|s\.n\.c\.|s/n|s\.n\.|sn)$", RegexOptions.IgnoreCase)]
    private static partial Regex WithoutNumberRegex();

    [GeneratedRegex(@",\s*|\s+[-–/·•|]\s+|\s*\(")]
    private static partial Regex PieceRegex();

    /// <summary>"7", "21 b", "12-14", "40/12", "12/3/4", "Nr. 5", "7 bus 201" at the end of a line.</summary>
    [GeneratedRegex(@"(?:(?<=\p{L}\.)|\s)\s*(?:(?:nr|no|n)\.?\s?[°º]?\s?|č\.\s?|[°º]\s?|h\s)?\d{1,4}(?:\s?[a-z]|\s?-[a-z]|\s(?:bis|ter|hs))?(?:\s?[-–/+&]\s?\d{1,4}\s?[a-z]?){0,3}(?:\s(?:bus|bte\.?|bo[îi]te|top|t[üu]r|m\.|lok\.?)\s?\d{1,4}|\s1/2)?$", RegexOptions.IgnoreCase)]
    private static partial Regex HouseNumberRegex();

    /// <summary>"27 Usher's Quay", "128-132 Bd de la Villette".</summary>
    [GeneratedRegex(@"^\d{1,5}\s?[a-z]?(?:\s?[-–/]\s?\d{1,5}\s?[a-z]?)?\s+\p{L}{2,}", RegexOptions.IgnoreCase)]
    private static partial Regex NumberBeforeRegex();

    /// <summary>"Arbeiten in der Lindenallee 7": somebody tells what was done where. A street has such a word at its beginning only, or behind a word like "Weg".</summary>
    [GeneratedRegex(@"^(?!(?:(?:am|an|auf|im|in|zum|zur|unter|hinter|hinterm|vor|vorm|beim|bei|[üu]ber|alte[rnsm]?|neue[rnsm]?)|\p{L}*(?:stra(?:ß|ss)e|str\.|weg|platz|allee|ring|ufer|promenade|haus|hof))\s)\p{L}[\p{L}.\-]*\s(?:.*\s)?(?:in|an|am|auf|im|bei|beim|f[üu]r|zum|zur|vom|mit|und|at|for)\s", RegexOptions.IgnoreCase)]
    private static partial Regex SentenceRegex();

    [GeneratedRegex(@"^(?:postfach|p\.?\s?o\.?\s?box|post\s+office\s+box|box\s\d|bo[îi]te\s+postale|b\.?\s?p\.?\s\d|cs\s\d{4,}|case\s+postale|c\.?\s?p\.?\s\d|casella\s+postale|apartado|apdo\.?|apt?do|postbus|postboks|caixa\s+postal|skrytka|skr\.\s?poczt\.)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex PostBoxRegex();

    [GeneratedRegex(@"^(?:hinterhaus|vorderhaus|hinterhof|seitenfl[üu]gel|r[üu]ckgeb[äa]ude|gartenhaus|erdgescho(?:ss|ß)|dachgescho(?:ss|ß)|souterrain|hochparterre|parterre|rez-de-chauss[ée]e|(?:\d{1,2}\s?\.?\s?)?(?:og|ug|eg|dg|stock(?:werk)?|etage|obergescho(?:ss|ß)|untergescho(?:ss|ß)|floor|[ée]tage|piano|planta|verdieping|v[åa]ning|sal|tr\.?)(?:\s(?:links|rechts|mitte|li\.?|re\.?|\p{L}|\d{1,3}))?|haus\s+(?:[a-z]|\d{1,3}\s?[a-z]?)|(?:geb[äa]ude|geb\.|halle|block|aufgang|eingang|treppe|stiege|top|t[üu]r|tor|trakt|fl[üu]gel|suite|ste\.?|unit|flat|apartment|apt\.?|room|floor|level|objekt|building|bldg\.?|b[âa]timent|b[âa]t\.?|escalier|esc\.?|porte|appt\.?|appartement|r[ée]sidence|scala|interno|int\.?|palazzina|edificio|edif\.?|nave|local|planta|piso|puerta|bus|hus|opgang|budova|lokal)(?:\s+#?(?:\p{L}|[\p{L}.\-]{0,6}\d[\p{L}\d.\-]{0,8}|nord|s[üu]d|ost|west|links|rechts)){1,2}|\d{1,2}\s?[ºª°]\s?\p{L}{0,3}|\d{1,2}(?:st|nd|rd|th)\s+floor|\d{1,2}[eè](?:me|r)?\s+[ée]tage|(?:ortsteil|stadtteil|ot|lieu-dit)\s+\p{Lu}[\p{L}\- ]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex AdditionRegex();

    [GeneratedRegex(@"^(?:zone\s+(?:artisanale|industrielle|commerciale|d['’]\s?activit[ée]s?)|zoning(?:\s+industriel)?|parc\s+(?:d['’]\s?activit[ée]s?|industriel|d['’]affaires)|centre\s+commercial|lieu[\s-]dit|pol[íi]gono(?:\s+industrial)?|pol\.\s?ind\.?|parque\s+(?:empresarial|industrial)|zona\s+industriale?|z\.\s?i\.|(?:gewerbe|industrie|technologie|business)(?:gebiet|park|zone)|industriepark|industrie(?:zone|terrein)|bedrijven(?:terrein|park))(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex ZoneRegex();

    [GeneratedRegex(@"^(?:ZA|ZI|ZAC|ZAE|Z\.\s?A\.|Z\.\s?I\.)\s+(?:de|du|des|la|le|les|d['’]|\p{Lu})")]
    private static partial Regex ShortZoneRegex();

    [GeneratedRegex(@"^(?:[\p{L}\d.'’\-]+\s+){1,5}(?:(?:industrial|trading|business|enterprise|retail|technology|science)\s+(?:estate|park|centre|center))$|^(?:unit|suite|flat|apt\.?)\s+\w{1,4}\s+(?:[\p{L}.'’\-]+\s+){1,4}" + EnglishWords + @"\.?$|^[nsew]?\d{1,5}\s+(?:county|state)\s+(?:rd|road|hwy|highway|route)\s+\w{1,4}$", RegexOptions.IgnoreCase)]
    private static partial Regex EstateRegex();

    [GeneratedRegex(@"^(?:(?:ul|al|os|pl|n[áa]m)\.\s*|(?:ulica|aleja|aleje|osiedle|plac|rynek|n[áa]m[ěe]st[íi]|t[řr][íi]da)\s+)[\p{L}\d]", RegexOptions.IgnoreCase)]
    private static partial Regex SlavicRegex();

    [GeneratedRegex(@"^(?:\d{1,4}\s?(?:bis|ter|quater|[a-d])?(?:\s?[-–/]\s?\d{1,4})?\s+)?(?:(?:premi[èe]re|grande?|petite?|vieux|vieille)\s+)?(?:rue|avenue|av\.?|boulevard|bd\.?|bld\.?|boul\.|place|all[ée]es?|impasse|chemin|ch\.|chauss[ée]e|route|rte\.?|quai|cours|passage|sentier|mont[ée]e|clos|faubourg|esplanade|rond-point|via|viale|v\.le|piazza|p\.zza|piazzale|corso|c\.so|largo|vicolo|strada|lungomare|localit[àa]|loc\.|contrada|frazione|fraz\.|fondamenta|riva|salita|calle|c/(?!o(?!\p{L}))|avda\.?|avenida|plaza|pza\.?|paseo|p[ºo]\.?|rambla|carretera|ctra\.?|camino|cuesta|ronda|traves[íi]a|glorieta|rua|travessa|pra[çc]a|estrada|alameda)(?<=[./'’]|(?=\s))\s*(?=[\p{L}\d'’])", RegexOptions.IgnoreCase)]
    private static partial Regex RomanceRegex();

    private const string EnglishWords = @"(?:street|st|road|rd|avenue|ave|lane|ln|drive|dr|boulevard|blvd|way|court|ct|square|sq|terrace|highway|hwy|close|crescent|parkway|pkwy|place|pl|row|walk|gardens|grove|hill|mews|quay|wharf|broadway|circle|cir|trail|trl|pike|turnpike|park|estate|yard|parade|rise|green)";

    [GeneratedRegex(@"^\d{1,5}[a-z]?(?:\s?[-–/]\s?\d{1,5}[a-z]?)?,?\s+(?:[\p{L}\d][\p{L}\d.'’\-]*\s+){0,5}" + EnglishWords + @"\.?(?:\s+(?:[ns]\.?[ew]?\.?|[ew]\.?|north|south|east|west))?(?:\s+(?:suite|ste\.?|unit|apt\.?|floor|#)\s?#?\w{1,5})?$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedEnglishRegex();

    [GeneratedRegex(@"^(?:\p{Lu}[\p{L}.'’\-]*\s+){1,4}(?i:street|st|road|rd|avenue|ave|lane|ln|drive|boulevard|blvd|terrace|crescent|highway|hwy|parkway|pkwy)\.?$")]
    private static partial Regex EnglishRegex();

    [GeneratedRegex(@"^(?:\d{1,4}[A-Za-z]?\s+)?(?:\p{Lu}[\p{L}.'’\-]*\s+){1,3}(?i:house|cottages?|lodge|barn|buildings?|mansions?|chambers|tower)$")]
    private static partial Regex HouseRegex();

    /// <summary>Words that begin a name, a department, or a place that is none of the two parties. A house has the name of its street: "WEG Lindenallee 7".</summary>
    [GeneratedRegex(@"^(?:WEG|BV|SV|TSV|TuS|FC|SC|VfB|VfL|SpVgg|VvE|Brf|(?i:sport(?:verein|union|club)|(?:musik|gesang|turn|f[öo]rder|sch[üu]tzen)verein|association|associazione|asociaci[óo]n|associa[çc][ãa]o|stichting|vereniging|foreningen|boldklubben|pe[ñn]a|grupo|cin[ée]ma|(?:wohnungs|stockwerk|mit)?eigent[üu]mer(?:gemeinschaft)?|miteigent[üu]mer\p{L}*|haus(?:gemeinschaft|verwaltung)|bauherren\p{L}*|erben\p{L}*|familie|eheleute|herrn?|frau|firma|fa\.|(?:grund|haupt|real|volks|musik|fahr)?schule|gymnasium|kita|kindergarten|kinderkrippe|hort|(?:arzt|zahnarzt|tierarzt)?praxis|zahnarzt|hotel|pension|gasthof|gasthaus|gastst[äa]tte|wirtshaus|g[äa]stehaus|eis(?:caf[ée]|diele)|caf[ée]|bistro|bar|club|kneipe|restaurant|ristorante|trattoria|pizzeria|osteria|b[äa]ckerei|metzgerei|fleischerei|konditorei|apotheke|buchhandlung|blumen|studio|agentur|atelier|galerie|museum|theater|kino|radio|kanzlei|autohaus|(?:kfz-?)?werkstatt|salon|friseur|kiosk|museo|galleria|garage|team|abteilung|abt\.?|referat|dezernat|sachgebiet|raum|zimmer|station|einkauf|buchhaltung|kostenstelle|objekt\p{L}*(?!\s\p{L}$)|projekt|bauvorhaben|baustelle\p{L}*|filiale|standort|lager|werk|abnahmestelle|lieferstelle|verbrauchsstelle|leistungsort|einsatzort|montageort|lieferung|gemeinde|stadt|stadtverwaltung|landkreis|finanzamt|amt|verein|kirchengemeinde|mairie|commune|[ée]cole|comune|scuola|ayuntamiento|colegio|c[âa]mara|gemeente|kommune|kunde|kunden-?\p{L}*|rechnung\p{L}*|auftrag\p{L}*|bestellung|angebot|seite|page|position|pos\.?|artikel|menge|summe|betrag|tel\.?|telefon|fax|mobil|stand|jahr|ausgabe|version|invoice|facture|fattura|factura|order))(?![\p{L}\-])")]
    private static partial Regex PartyRegex();

    /// <summary>The end of a word that nothing but a street has: "Lindenallee", "Storgatan", "Molenstraat", "Dr.-Külz-Ring".</summary>
    [GeneratedRegex(@"\p{L}{2,}[\-.]?(?:stra(?:ß|ss)e|str\.?|weg|allee|gasse|g[äa]ssle|g[äa]sschen|chaussee|twiete|straat|laan|gracht|steeg|gatan|gata|gaten|vejen|v[äa]gen|veien|vegen|str[æe]de|gr[äa]nd)$|\p{L}-(?:platz|damm|ufer|ring|steig|pfad|promenade|markt|wall|graben|kai|br[üu]cke|tor|h[öo]he)$", RegexOptions.IgnoreCase)]
    private static partial Regex StreetEndRegex();

    /// <summary>The end of a word that a street can have, and also a person, a village or a company.</summary>
    [GeneratedRegex(@"\p{L}{2,}[\-.]?(?:platz|damm|ufer|ring|steig|stieg|pfad|promenade|markt|wall|graben|zeile|kai|br[üu]cke|m[üu]hle|hof|park|berg|feld|siedlung|reihe|winkel|hang|rain|wiesen?|tor|h[öo]he|plein|kade|singel|dijk|dreef|gate|gade|vej|v[äa]g|veg|torget|torg|torv|torvet|plads|plass|all[ée])$", RegexOptions.IgnoreCase)]
    private static partial Regex WeakEndRegex();

    /// <summary>The word for a street as a word of its own: "Jenaer Straße", "Lüneburger Heerstraße".</summary>
    [GeneratedRegex(@"^(?:(?:heer|land|haupt)?stra(?:ß|ss)e|(?:heer|land|haupt)?str\.?|weg|allee|platz|gasse|chaussee|damm|ufer|ring|steig|pfad|promenade|markt|wall|graben|straat|laan|plein|gata|gatan|gate|gade|vej|v[äa]g|vei|veg|all[ée])$", RegexOptions.IgnoreCase)]
    private static partial Regex StreetWordRegex();

    /// <summary>"Straße der Einheit", "Weg am Kanal".</summary>
    [GeneratedRegex(@"^(?:de[rsmn]|die|am|an|zum|zur|vom|von|im|in|nach)$", RegexOptions.IgnoreCase)]
    private static partial Regex ToRegex();

    /// <summary>What can stand before the last word of a street.</summary>
    [GeneratedRegex(@"^(?:am|an|auf|im|in|zum|zur|unter|hinter|hinterm|vor|vorm|beim|bei|[üu]ber|neben|zwischen|de[rmns]|die|das|alte[rnsm]?|neue[rnsm]?|gro(?:ß|ss)e[rnsm]?|kleine[rnsm]?|obere[rnsm]?|untere[rnsm]?|hintere[rnsm]?|vordere[rnsm]?|innere[rnsm]?|[äa]u(?:ß|ss)ere[rnsm]?|lange[rnsm]?|kurze[rnsm]?|hohe[rnsm]?|breite[rnsm]?|schmale[rnsm]?|mittlere[rnsm]?|n[öo]rdliche|s[üu]dliche|westliche|[öo]stliche|sankt|st\.?|bad|\p{L}{1,5}\.|\p{L}+-)$", RegexOptions.IgnoreCase)]
    private static partial Regex LeadRegex();

    /// <summary>The place a street leads to, or whose name it has: "Jenaer", "Karl-Marx".</summary>
    [GeneratedRegex(@"^\p{Lu}[\p{L}]*(?:er|e|en|es|sche|-[\p{L}\-]+)$")]
    private static partial Regex AdjectiveRegex();

    [GeneratedRegex(@"^(?:am|an|auf|im|in|zum|zur|unter|hinter|hinterm|vor|vorm|beim|bei|[üu]ber|neben|zwischen|alte[rnsm]?|neue[rnsm]?|gro(?:ß|ss)e[rnsm]?|kleine[rnsm]?|obere[rnsm]?|untere[rnsm]?|hintere[rnsm]?|vordere[rnsm]?|innere[rnsm]?|[äa]u(?:ß|ss)ere[rnsm]?|lange[rnsm]?|kurze[rnsm]?|hohe[rnsm]?|breite[rnsm]?|sch[öo]ne)$", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceRegex();

    [GeneratedRegex(@"^(?:Am|An|Auf|Im|In|Unter|Hinter|Vor|Beim)$")]
    private static partial Regex PrepositionRegex();
}
