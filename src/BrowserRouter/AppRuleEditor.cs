using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BrowserRouter;

/// <summary>
/// Modifie la règle d'une application directement dans le texte de config.json (--set-app) :
/// commentaires, mise en forme et autres règles restent intacts, ce que ConfigLoader.Serialize ne permet pas.
/// Règle gérée pour un exe : la première règle dont "process" correspond à cet exe (même logique que
/// RuleEngine) et qui n'a pas de "urlContains". Les règles process + urlContains ne sont jamais touchées.
/// </summary>
internal static class AppRuleEditor
{
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Allow,
        AllowTrailingCommas = true,
    };

    /// <summary>Élément de "rules" : octets [Start, End) dans le texte UTF-8.</summary>
    private sealed record Element(int Start, int End, string? Process, bool HasUrlContains);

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
        var app = new ProcessInfo(0, Path.GetFileName(exePath), exePath);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        Layout layout = Scan(bytes);
        string newline = json.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        int index = layout.Rules.FindIndex(r => IsManaged(r.Process, r.HasUrlContains, app));
        var edits = new List<(int Start, int End, string Text)>();
        if (target is null)
        {
            if (index < 0)
                return json;
            RemoveElement(bytes, layout, index, edits);
        }
        else if (index >= 0)
        {
            Element rule = layout.Rules[index];
            edits.Add((rule.Start, rule.End, FormatRule(rule.Process!, target)));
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
        }

        string result = ApplyEdits(bytes, edits);
        Verify(result, app, target);
        return result;
    }

    /// <summary>Même règle que RuleEngine : "process" renseigné et correspondant, sans "urlContains".</summary>
    private static bool IsManaged(string? process, bool hasUrlContains, ProcessInfo app) =>
        !hasUrlContains && !string.IsNullOrWhiteSpace(process) && RuleEngine.MatchesProcess(process, app);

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
            string? process = null;
            bool hasUrlContains = false;
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                while (Next(ref reader) && reader.TokenType != JsonTokenType.EndObject)
                {
                    string name = reader.GetString()!;
                    Next(ref reader);
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        // Noms de propriétés insensibles à la casse, comme ConfigLoader.
                        if (name.Equals("process", StringComparison.OrdinalIgnoreCase))
                            process = reader.GetString();
                        else if (name.Equals("urlContains", StringComparison.OrdinalIgnoreCase))
                            hasUrlContains = !string.IsNullOrWhiteSpace(reader.GetString());
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
            }
            else
            {
                reader.Skip();
            }
            layout.Rules.Add(new Element(start, (int)reader.BytesConsumed, process, hasUrlContains));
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

    /// <summary>Retire un élément de "rules" avec sa virgule, et sa ligne s'il y était seul.</summary>
    private static void RemoveElement(byte[] bytes, Layout layout, int index, List<(int, int, string)> edits)
    {
        Element element = layout.Rules[index];
        int start = element.Start;
        int end = element.End;
        int comma = FindComma(bytes, end, layout.RulesEnd);
        if (comma >= 0)
        {
            end = comma + 1;
        }
        else if (index > 0)
        {
            // Dernier élément : la virgule à retirer est celle qui suit le précédent.
            Element previous = layout.Rules[index - 1];
            int previousComma = FindComma(bytes, previous.End, start);
            if (previousComma >= 0)
                edits.Add((previousComma, previousComma + 1, ""));
        }

        int lineStart = LineStart(bytes, start);
        int lineEnd = SkipSpaces(bytes, end);
        if (IsBlank(bytes, lineStart, start) && (lineEnd >= bytes.Length || bytes[lineEnd] is (byte)'\r' or (byte)'\n'))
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
