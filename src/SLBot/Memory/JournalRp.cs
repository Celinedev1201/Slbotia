using System.Globalization;
using System.Text;
using SLBot.Util;

namespace SLBot.Memory;

/// <summary>
/// Journal RP : tout ce que les personnages disent dans le chat local autour du bot, un fichier texte par jour
/// (bots\\NomDuBot\\journal-rp\\aaaa-mm-jj.txt). Fichiers locaux, jamais donnés à l'IA, jamais dans Git.
/// Les messages privés n'y sont pas.
/// </summary>
public static class JournalRp
{
    private static readonly object Verrou = new();

    public static string Dossier(string dossierBot) => Path.Combine(dossierBot, "journal-rp");

    /// <summary>Ajoute une ligne « [21:04] Nom : paroles » (ou « [21:04] Nom fait quelque chose » pour une émote /me).</summary>
    public static void Ecrire(string dossierBot, string nom, string texte, DateTime? quand = null)
    {
        var t = TextTools.CollapseSpaces(texte);
        if (t.Length == 0) return;
        var d = quand ?? DateTime.Now;
        var emote = t.StartsWith("/me ", StringComparison.OrdinalIgnoreCase) || t.StartsWith("/me'", StringComparison.OrdinalIgnoreCase);
        var ligne = $"[{d:HH:mm}] {nom}" + (emote ? t[3..] : " : " + t);
        try
        {
            lock (Verrou)
            {
                Directory.CreateDirectory(Dossier(dossierBot));
                File.AppendAllText(Fichier(dossierBot, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ligne + "\r\n", new UTF8Encoding(false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Journal RP : ligne non écrite ({ex.Message})");
        }
    }

    /// <summary>Jours enregistrés, du plus récent au plus ancien.</summary>
    public static List<string> Jours(string dossierBot) =>
        !Directory.Exists(Dossier(dossierBot)) ? new List<string>()
            : Directory.GetFiles(Dossier(dossierBot), "*.txt").Select(f => Path.GetFileNameWithoutExtension(f))
                .Where(JourValide).OrderByDescending(j => j, StringComparer.Ordinal).ToList();

    public static string[] Lignes(string dossierBot, string jour)
    {
        if (!JourValide(jour) || !File.Exists(Fichier(dossierBot, jour))) return Array.Empty<string>();
        // Le bot peut être en train d'écrire : lecture partagée.
        using var flux = new FileStream(Fichier(dossierBot, jour), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var lecteur = new StreamReader(flux, Encoding.UTF8);
        return lecteur.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
    }

    public static bool JourValide(string jour) =>
        DateTime.TryParseExact(jour, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static string Fichier(string dossierBot, string jour) => Path.Combine(Dossier(dossierBot), jour + ".txt");
}
