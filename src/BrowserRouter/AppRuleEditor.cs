using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BrowserRouter;

/// <summary>
/// Modifie la règle d'une application directement dans le texte de config.json (--set-app) :
/// commentaires, mise en forme et autres règles restent intacts, ce que ConfigLoader.Serialize ne permet pas.
/// Règle gérée pour un exe : la première règle dont "process" correspond à cet exe (même logique que
/// RuleEngine) et qui n'a pas de "urlContains". Les règles process + urlContains ne sont jamais touchées.
/// Une règle existante est modifiée propriété par propriété : ses commentaires et sa mise en forme restent.
/// </summary>
internal static class AppRuleEditor
{
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Allow,
        AllowTrailingCommas = true,
    };

    /// <summary>Propriété d'un objet : nom, début du nom, valeur [ValueStart, End) en octets UTF-8.</summary>
    private sealed record Member(string Name, int Start, int ValueStart, int End);

    /// <summary>Élément de "rules" : octets [Start, End) ; Close = index du } (objet seulement, -1 sinon).</summary>
    private sealed record Element(int Start, int End, int Close, string? Process, bool HasUrlContains, List<Member> Members);

    /// <summary>Position des éléments utiles du texte (index en octets UTF-8).</summary>
    private sealed class Layout
    {
        public int RootEnd = -1;
        public int LastRootMemberStart = -1;
        public int LastRootMemberEnd = -1;
        public int RulesEnd = -1;
        public List<Element> Rules { get; } = [];
    }

    /// <param name="json">Texte de config.json (sans BOM).</param>
    /// <param name="exePath">Chemin complet de l'exe de l'application.</param>
    /// <param name="target">Nouvelle cible (Browser obligatoire), ou null pour supprimer la règle.</param>
    /// <returns>Le texte modifié, ou le texte d'origine s'il n'y a rien à changer.</returns>
    /// <exception cref="JsonException">JSON illisible.</exception>
    /// <exception cref="InvalidDataException">Structure inattendue (racine ou "rules" d'un autre type).</exception>
    public static string Apply(string json, string exePath, RouteTarget? target)
    {
        var app = new ProcessInfo(0, RuleEngine.ImageName(exePath), exePath);
        string newline = json.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        Layout layout = Scan(bytes);
        int index = FindManaged(layout, app);
        var edits = new List<(int Start, int End, string Text)>();
        string result;

        if (target is null)
        {
            if (index < 0)
                return json;
            RemoveItem(bytes, layout.Rules.Select(r => (r.Start, r.End)).ToList(), index, layout.RulesEnd, edits);
            result = ApplyEdits(bytes, edits);
        }
        else if (index >= 0)
        {
            // Propriété par propriété, en relisant le texte à chaque fois : le reste de l'objet ne bouge pas.
            result = SetProperty(json, app, "browser", Quote(target.Browser!.Trim()), newline);
            result = SetProperty(result, app, "profile", string.IsNullOrWhiteSpace(target.Profile) ? null : Quote(target.Profile), newline);
            result = SetProperty(result, app, "incognito", target.Incognito ? "true" : null, newline);
        }
        else
        {
            string rule = FormatRule(app.Name, target);
            if (layout.RulesEnd >= 0)
            {
                Element? last = layout.Rules.Count > 0 ? layout.Rules[^1] : null;
                InsertMember(bytes, layout.RulesEnd, last?.Start ?? -1, last?.End ?? -1, rule, newline, edits);
            }
            else
            {
                InsertMember(bytes, layout.RootEnd, layout.LastRootMemberStart, layout.LastRootMemberEnd,
                    $"\"rules\": [ {rule} ]", newline, edits);
            }
            result = ApplyEdits(bytes, edits);
        }

        if (result == json)
            return json;
        Verify(result, app, target);
        return result;
    }

    private static int FindManaged(Layout layout, ProcessInfo app) =>
        layout.Rules.FindIndex(r => IsManaged(r.Process, r.HasUrlContains, app));

    /// <summary>Même règle que RuleEngine : "process" renseigné et correspondant, sans "urlContains".</summary>
    private static bool IsManaged(string? process, bool hasUrlContains, ProcessInfo app) =>
        !hasUrlContains && !string.IsNullOrWhiteSpace(process) && RuleEngine.MatchesProcess(process, app);

    /// <summary>
    /// Dans la règle gérée : remplace la valeur de <paramref name="name"/> (toutes ses occurrences), l'ajoute
    /// à la fin de l'objet si elle manque, ou la supprime si <paramref name="value"/> est null.
    /// </summary>
    private static string SetProperty(string json, ProcessInfo app, string name, string? value, string newline)
    {
        while (true)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            Element rule = Scan(bytes).Rules.Find(r => IsManaged(r.Process, r.HasUrlContains, app))!;
            int index = rule.Members.FindIndex(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var edits = new List<(int Start, int End, string Text)>();

            if (value is null)
            {
                if (index < 0)
                    return json;
                // Une occurrence à la fois (puis relecture) : les doublons éventuels partent aussi.
                RemoveItem(bytes, rule.Members.Select(m => (m.Start, m.End)).ToList(), index, rule.Close, edits);
                json = ApplyEdits(bytes, edits);
                continue;
            }

            if (index >= 0)
            {
                foreach (Member member in rule.Members.Where(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (Encoding.UTF8.GetString(bytes, member.ValueStart, member.End - member.ValueStart) != value)
                        edits.Add((member.ValueStart, member.End, value));
                }
            }
            else
            {
                Member? last = rule.Members.Count > 0 ? rule.Members[^1] : null;
                InsertMember(bytes, rule.Close, last?.Start ?? -1, last?.End ?? -1, $"\"{name}\": {value}", newline, edits);
            }
            return edits.Count == 0 ? json : ApplyEdits(bytes, edits);
        }
    }

    /// <summary>Règle sur une ligne, dans le style du modèle : { "process": "X.exe", "browser": "edge", ... }.</summary>
    public static string FormatRule(string process, RouteTarget target)
    {
        var text = new StringBuilder("{ \"process\": ").Append(Quote(process))
            .Append(", \"browser\": ").Append(Quote(target.Browser!.Trim()));
        if (!string.IsNullOrWhiteSpace(target.Profile))
            text.Append(", \"profile\": ").Append(Quote(target.Profile));
        if (target.Incognito)
            text.Append(", \"incognito\": true");
        return text.Append(" }").ToString();
    }

    private static string Quote(string value) =>
        $"\"{JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";

    private static Layout Scan(byte[] bytes)
    {
        var reader = new Utf8JsonReader(bytes, ReaderOptions);
        var layout = new Layout();
        if (!Next(ref reader) || reader.TokenType != JsonTokenType.StartObject)
            throw new InvalidDataException("config.json doit contenir un objet JSON { ... }.");

        while (Next(ref reader))
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                layout.RootEnd = (int)reader.TokenStartIndex;
                return layout;
            }
            int memberStart = (int)reader.TokenStartIndex;
            bool isRules = string.Equals(reader.GetString(), "rules", StringComparison.OrdinalIgnoreCase);
            Next(ref reader);
            if (isRules && layout.RulesEnd < 0)
            {
                if (reader.TokenType != JsonTokenType.StartArray)
                    throw new InvalidDataException("« rules » doit être un tableau [ ... ].");
                ScanRules(ref reader, layout);
            }
            else
            {
                reader.Skip();
            }
            layout.LastRootMemberStart = memberStart;
            layout.LastRootMemberEnd = (int)reader.BytesConsumed;
        }
        throw new JsonException("Fin de config.json inattendue.");
    }

    private static void ScanRules(ref Utf8JsonReader reader, Layout layout)
    {
        while (Next(ref reader))
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                layout.RulesEnd = (int)reader.TokenStartIndex;
                return;
            }
            int start = (int)reader.TokenStartIndex;
            int close = -1;
            string? process = null;
            bool hasUrlContains = false;
            var members = new List<Member>();
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                while (Next(ref reader) && reader.TokenType != JsonTokenType.EndObject)
                {
                    int nameStart = (int)reader.TokenStartIndex;
                    string name = reader.GetString()!;
                    Next(ref reader);
                    int valueStart = (int)reader.TokenStartIndex;
                    // Noms de propriétés insensibles à la casse, comme ConfigLoader.
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        if (name.Equals("process", StringComparison.OrdinalIgnoreCase))
                            process = reader.GetString();
                        else if (name.Equals("urlContains", StringComparison.OrdinalIgnoreCase))
                            hasUrlContains = !string.IsNullOrWhiteSpace(reader.GetString());
                    }
                    else
                    {
                        reader.Skip();
                    }
                    members.Add(new Member(name, nameStart, valueStart, (int)reader.BytesConsumed));
                }
                close = (int)reader.TokenStartIndex;
            }
            else
            {
                reader.Skip();
            }
            layout.Rules.Add(new Element(start, (int)reader.BytesConsumed, close, process, hasUrlContains, members));
        }
        throw new JsonException("Fin de config.json inattendue.");
    }

    /// <summary>Token suivant, commentaires sautés.</summary>
    private static bool Next(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.Comment)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Ajoute un membre à la fin d'un tableau ou d'un objet (close = index du ] ou du }).
    /// Virgule ajoutée après le dernier membre si besoin. Si le ] est seul sur sa ligne, le membre
    /// est inséré sur une nouvelle ligne juste avant (après d'éventuels exemples commentés).
    /// </summary>
    private static void InsertMember(byte[] bytes, int close, int lastStart, int lastEnd, string member, string newline,
        List<(int, int, string)> edits)
    {
        if (lastEnd >= 0 && FindComma(bytes, lastEnd, close) < 0)
            edits.Add((lastEnd, lastEnd, ","));

        int lineStart = LineStart(bytes, close);
        if (IsBlank(bytes, lineStart, close))
        {
            string closeIndent = Encoding.UTF8.GetString(bytes, lineStart, close - lineStart);
            string indent = lastStart >= 0 && IsBlank(bytes, LineStart(bytes, lastStart), lastStart)
                ? Encoding.UTF8.GetString(bytes, LineStart(bytes, lastStart), lastStart - LineStart(bytes, lastStart))
                : closeIndent + (closeIndent.Contains('\t') ? "\t" : "  ");
            edits.Add((lineStart, lineStart, indent + member + newline));
        }
        else
        {
            bool spaceBefore = close > 0 && bytes[close - 1] is (byte)' ' or (byte)'\t';
            edits.Add((close, close, (spaceBefore ? "" : " ") + member + " "));
        }
    }

    /// <summary>
    /// Retire un membre d'un tableau ou d'un objet (close = index du ] ou du }) avec sa virgule,
    /// et sa ligne s'il y était seul.
    /// </summary>
    private static void RemoveItem(byte[] bytes, List<(int Start, int End)> items, int index, int close,
        List<(int, int, string)> edits)
    {
        (int start, int end) = items[index];
        int comma = FindComma(bytes, end, close);
        if (comma >= 0)
        {
            end = comma + 1;
        }
        else if (index > 0)
        {
            // Dernier membre : la virgule à retirer est celle qui suit le précédent.
            int previousComma = FindComma(bytes, items[index - 1].End, start);
            if (previousComma >= 0)
                edits.Add((previousComma, previousComma + 1, ""));
        }

        int lineStart = LineStart(bytes, start);
        int lineEnd = SkipSpaces(bytes, end);
        bool alone = IsBlank(bytes, lineStart, start);
        if (alone && bytes.AsSpan(lineEnd).StartsWith("//"u8))
        {
            // Commentaire en fin de ligne : il porte sur le membre supprimé.
            while (lineEnd < bytes.Length && bytes[lineEnd] is not ((byte)'\r' or (byte)'\n'))
                lineEnd++;
        }
        if (alone && (lineEnd >= bytes.Length || bytes[lineEnd] is (byte)'\r' or (byte)'\n'))
        {
            // Seul sur sa ligne : la ligne entière disparaît.
            if (lineEnd < bytes.Length && bytes[lineEnd] == '\r')
                lineEnd++;
            if (lineEnd < bytes.Length && bytes[lineEnd] == '\n')
                lineEnd++;
            edits.Add((lineStart, lineEnd, ""));
        }
        else if (comma >= 0)
        {
            edits.Add((start, SkipSpaces(bytes, end), ""));
        }
        else
        {
            int before = start;
            while (before > 0 && bytes[before - 1] is (byte)' ' or (byte)'\t')
                before--;
            edits.Add((before, end, ""));
        }
    }

    /// <summary>Index de la virgule qui suit <paramref name="from"/> (espaces et commentaires sautés), -1 sinon.</summary>
    private static int FindComma(byte[] bytes, int from, int limit)
    {
        int i = from;
        while (i < limit)
        {
            byte c = bytes[i];
            if (c == ',')
                return i;
            if (c is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                i++;
            }
            else if (c == '/' && i + 1 < limit && bytes[i + 1] == '/')
            {
                while (i < limit && bytes[i] != '\n')
                    i++;
            }
            else if (c == '/' && i + 1 < limit && bytes[i + 1] == '*')
            {
                int close = bytes.AsSpan(i + 2, limit - i - 2).IndexOf("*/"u8);
                if (close < 0)
                    return -1;
                i += close + 4;
            }
            else
            {
                return -1;
            }
        }
        return -1;
    }

    private static int LineStart(byte[] bytes, int index)
    {
        while (index > 0 && bytes[index - 1] != '\n')
            index--;
        return index;
    }

    private static bool IsBlank(byte[] bytes, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (bytes[i] is not ((byte)' ' or (byte)'\t'))
                return false;
        }
        return true;
    }

    private static int SkipSpaces(byte[] bytes, int index)
    {
        while (index < bytes.Length && bytes[index] is (byte)' ' or (byte)'\t')
            index++;
        return index;
    }

    private static string ApplyEdits(byte[] bytes, List<(int Start, int End, string Text)> edits)
    {
        var result = new List<byte>(bytes.Length + 256);
        int position = 0;
        foreach (var (start, end, text) in edits.OrderBy(e => e.Start).ThenBy(e => e.End))
        {
            result.AddRange(bytes.AsSpan(position, start - position).ToArray());
            result.AddRange(Encoding.UTF8.GetBytes(text));
            position = end;
        }
        result.AddRange(bytes.AsSpan(position).ToArray());
        return Encoding.UTF8.GetString(result.ToArray());
    }

    /// <summary>Garde-fou : le texte produit doit se charger et donner la cible demandée pour l'application.</summary>
    private static void Verify(string json, ProcessInfo app, RouteTarget? target)
    {
        RouterConfig config = ConfigLoader.Parse(json);
        Rule? rule = config.Rules.Find(r => IsManaged(r.Process, !string.IsNullOrWhiteSpace(r.UrlContains), app));
        bool ok = target is null
            || rule is not null
                && string.Equals(rule.Browser, target.Browser!.Trim(), StringComparison.Ordinal)
                && string.Equals(string.IsNullOrWhiteSpace(rule.Profile) ? null : rule.Profile,
                    string.IsNullOrWhiteSpace(target.Profile) ? null : target.Profile, StringComparison.Ordinal)
                && rule.Incognito == target.Incognito;
        if (!ok)
            throw new InvalidOperationException("Modification de config.json non vérifiée : fichier laissé intact.");
    }
}
