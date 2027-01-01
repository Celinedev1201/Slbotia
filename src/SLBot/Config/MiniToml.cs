using System.Globalization;
using System.Text;

namespace SLBot.Config;

/// <summary>
/// Lecteur TOML minimal, sans dépendance externe.
/// Gère : [sections], cle = "texte", cle = 'texte', cle = 123, cle = 1.5,
/// cle = true/false, cle = ["a", "b"], et les commentaires (#).
/// Les clés sont rangées sous la forme "section.cle".
/// </summary>
public static class MiniToml
{
    public static Dictionary<string, object> Parse(string text, string fileNameForErrors)
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        var lineNo = 0;

        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
                throw new FormatException($"{fileNameForErrors}, ligne {lineNo} : il manque « = ».");

            var key = line[..eq].Trim().Trim('"');
            var valueText = line[(eq + 1)..].Trim();
            var fullKey = section.Length > 0 ? $"{section}.{key}" : key;
            result[fullKey] = ParseValue(valueText, fileNameForErrors, lineNo);
        }

        return result;
    }

    private static string StripComment(string line)
    {
        var inDouble = false;
        var inSingle = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\' && inDouble) { i++; continue; }
            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '#' && !inDouble && !inSingle) return line[..i];
        }
        return line;
    }

    private static object ParseValue(string v, string file, int lineNo)
    {
        if (v.Length == 0)
            throw new FormatException($"{file}, ligne {lineNo} : valeur vide.");

        if (v.StartsWith('"'))
            return ParseDoubleQuoted(v, file, lineNo);

        if (v.StartsWith('\''))
        {
            if (v.Length < 2 || !v.EndsWith('\''))
                throw new FormatException($"{file}, ligne {lineNo} : guillemet ' non fermé.");
            return v[1..^1];
        }

        if (v.StartsWith('['))
        {
            if (!v.EndsWith(']'))
                throw new FormatException($"{file}, ligne {lineNo} : liste non fermée (il manque « ] »).");
            var inner = v[1..^1].Trim();
            var items = new List<string>();
            if (inner.Length == 0) return items;
            foreach (var part in SplitList(inner))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                items.Add(ParseValue(p, file, lineNo)?.ToString() ?? "");
            }
            return items;
        }

        if (v.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (v.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;

        if (long.TryParse(v.Replace("_", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            return l;
        if (double.TryParse(v.Replace("_", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return d;

        throw new FormatException(
            $"{file}, ligne {lineNo} : valeur « {v} » non reconnue. Mets le texte entre guillemets, par exemple \"{v}\".");
    }

    private static string ParseDoubleQuoted(string v, string file, int lineNo)
    {
        var sb = new StringBuilder();
        for (var i = 1; i < v.Length; i++)
        {
            var c = v[i];
            if (c == '\\' && i + 1 < v.Length)
            {
                var n = v[++i];
                // Accents écrits \u00E9 (les réglages de la base sont en JSON).
                if (n == 'u' && i + 4 < v.Length && ushort.TryParse(v.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                {
                    sb.Append((char)code);
                    i += 4;
                    continue;
                }
                sb.Append(n switch { 'n' => '\n', 't' => '\t', '"' => '"', '\\' => '\\', _ => n });
                continue;
            }
            if (c == '"')
            {
                if (v[(i + 1)..].Trim().Length > 0)
                    throw new FormatException($"{file}, ligne {lineNo} : texte inattendu après le guillemet fermant.");
                return sb.ToString();
            }
            sb.Append(c);
        }
        throw new FormatException($"{file}, ligne {lineNo} : guillemet \" non fermé.");
    }

    private static IEnumerable<string> SplitList(string inner)
    {
        var sb = new StringBuilder();
        var inDouble = false;
        var inSingle = false;
        foreach (var c in inner)
        {
            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;
            if (c == ',' && !inDouble && !inSingle)
            {
                yield return sb.ToString();
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}
