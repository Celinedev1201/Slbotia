using System.Text;
using System.Text.RegularExpressions;

namespace SLBot.Util;

public static partial class TextTools
{
    /// <summary>Limite du protocole pour un message de chat ou d'IM (en octets UTF-8).</summary>
    public const int MaxProtocolBytes = 1000; // la bibliothèque indique 1023 ; on garde une marge

    /// <summary>
    /// Raccourcit proprement un texte à maxChars caractères :
    /// coupe de préférence après une fin de phrase, sinon après un mot, et ajoute « … ».
    /// </summary>
    public static string Shorten(string text, int maxChars)
    {
        text = CollapseSpaces(text);
        if (text.Length <= maxChars) return text;

        var window = text[..maxChars];
        var lastSentence = Math.Max(window.LastIndexOf(". ", StringComparison.Ordinal),
                            Math.Max(window.LastIndexOf("! ", StringComparison.Ordinal),
                            Math.Max(window.LastIndexOf("? ", StringComparison.Ordinal),
                                     window.LastIndexOf("… ", StringComparison.Ordinal))));
        if (lastSentence >= maxChars / 2)
            return window[..(lastSentence + 1)].TrimEnd();

        var lastSpace = window.LastIndexOf(' ');
        var cut = lastSpace >= maxChars / 2 ? window[..lastSpace] : window[..(maxChars - 1)];
        return cut.TrimEnd(' ', ',', ';', ':') + "…";
    }

    /// <summary>
    /// Découpe un texte en morceaux qui tiennent chacun dans maxBytes octets UTF-8,
    /// en coupant entre les mots quand c'est possible.
    /// </summary>
    public static List<string> SplitForProtocol(string text, int maxBytes = MaxProtocolBytes)
    {
        var parts = new List<string>();
        var remaining = text.Trim();
        while (remaining.Length > 0)
        {
            if (Encoding.UTF8.GetByteCount(remaining) <= maxBytes)
            {
                parts.Add(remaining);
                break;
            }

            // Plus grand préfixe qui tient dans maxBytes
            var len = 0;
            var bytes = 0;
            while (len < remaining.Length)
            {
                var step = char.IsHighSurrogate(remaining[len]) && len + 1 < remaining.Length ? 2 : 1;
                var b = Encoding.UTF8.GetByteCount(remaining.AsSpan(len, step));
                if (bytes + b > maxBytes) break;
                bytes += b;
                len += step;
            }

            var cut = remaining.LastIndexOf(' ', Math.Max(0, len - 1), len);
            if (cut < len / 2) cut = len;
            parts.Add(remaining[..cut].TrimEnd());
            remaining = remaining[cut..].TrimStart();
        }
        return parts;
    }

    public static string CollapseSpaces(string s) => SpacesRegex().Replace(s.Replace('\r', ' ').Replace('\n', ' '), " ").Trim();

    /// <summary>Retire les guillemets et préfixes que les modèles ajoutent parfois (« Azazel : ... »).</summary>
    public static string CleanModelReply(string reply, string botName)
    {
        var r = reply.Trim();
        foreach (var prefix in new[] { botName + " :", botName + ":", botName + " dit :", "Réponse :" })
            if (r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                r = r[prefix.Length..].TrimStart();
        if (r.Length >= 2 && ((r[0] == '"' && r[^1] == '"') || (r[0] == '«' && r[^1] == '»')))
            r = r[1..^1].Trim();
        return r;
    }

    public static string Normalize(string s)
    {
        var formD = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var c in formD)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Vrai si le message contient le nom comme mot entier (insensible aux accents et à la casse).</summary>
    public static bool MentionsName(string message, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var msg = Normalize(message);
        var n = Normalize(name.Trim());
        var idx = 0;
        while ((idx = msg.IndexOf(n, idx, StringComparison.Ordinal)) >= 0)
        {
            var before = idx == 0 || !char.IsLetterOrDigit(msg[idx - 1]);
            var afterPos = idx + n.Length;
            var after = afterPos >= msg.Length || !char.IsLetterOrDigit(msg[afterPos]);
            if (before && after) return true;
            idx = afterPos;
        }
        return false;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();
}
