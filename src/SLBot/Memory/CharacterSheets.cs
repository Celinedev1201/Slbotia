using Microsoft.Data.Sqlite;
using SLBot.Util;
using static SLBot.Memory.BaseBots;

namespace SLBot.Memory;

/// <summary>Une fiche de personnage (table « fiches » de la base partagée).</summary>
public sealed record CharacterSheet(string Title, IReadOnlyList<string> Names, string Text);

/// <summary>
/// Fiches de personnages du bot, lues dans la base partagée (table « fiches », une ligne par personnage).
/// Les fiches se gèrent dans la page admin. Les anciens fichiers fiches\*.txt sont importés une seule fois
/// (voir BaseBots). La liste est relue à chaque demande : une modification est prise en compte au message suivant.
///
/// Champ « noms » : noms d'utilisateur SL, prénoms et surnoms séparés par des virgules.
/// Le titre compte toujours comme un nom.
/// </summary>
public sealed class CharacterSheets : IDisposable
{
    private readonly int _maxChars;
    private readonly object _sync = new();
    private readonly SqliteConnection _db;
    private readonly long _bot;

    public CharacterSheets(string dossierBot, int maxChars)
    {
        _maxChars = maxChars;
        _db = Ouvrir(Chemin(dossierBot));
        _bot = IdBot(_db, NomBot(dossierBot));
    }

    public void Dispose()
    {
        lock (_sync) _db.Dispose();
    }

    public int Count => Charger().Count;

    /// <summary>Lit toutes les fiches du bot. En cas d'erreur, renvoie une liste vide et le journal le signale.</summary>
    private List<CharacterSheet> Charger()
    {
        var list = new List<CharacterSheet>();
        lock (_sync)
        {
            try
            {
                using var c = Cmd(_db, "SELECT titre, noms, texte FROM fiches WHERE bot_id = @b AND texte <> '' ORDER BY titre", ("@b", _bot));
                using var r = c.ExecuteReader();
                while (r.Read())
                {
                    var titre = r.GetString(0);
                    var names = new List<string> { titre };
                    names.AddRange(r.GetString(1).Split(',').Select(n => n.Trim()).Where(n => n.Length > 1));
                    list.Add(new CharacterSheet(titre, names.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), r.GetString(2).Trim()));
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Fiches de personnages illisibles dans la base : {ex.Message}");
            }
        }
        return list;
    }

    /// <summary>
    /// Choisit les fiches à envoyer, par ordre de priorité : la personne qui parle,
    /// les personnages nommés dans le message, puis ceux présents ou nommés dans la scène récente.
    /// S'arrête quand la limite de caractères est atteinte.
    /// </summary>
    public List<CharacterSheet> Select(IEnumerable<string> speakerNames, string message,
        IEnumerable<string> presentNames, IEnumerable<string> recentText)
    {
        var sheets = Charger();
        if (sheets.Count == 0) return new();

        var chosen = new List<CharacterSheet>();
        var total = 0;
        void Take(IEnumerable<CharacterSheet> candidates)
        {
            foreach (var s in candidates)
            {
                if (chosen.Contains(s)) continue;
                if (total + s.Text.Length > _maxChars && chosen.Count > 0) continue;
                chosen.Add(s);
                total += s.Text.Length;
            }
        }

        var speakers = speakerNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        Take(sheets.Where(s => speakers.Any(sp => Matches(s, sp))));
        Take(sheets.Where(s => s.Names.Any(n => TextTools.MentionsName(message, n))));
        var present = presentNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        Take(sheets.Where(s => present.Any(p => Matches(s, p))));
        var recent = string.Join("\n", recentText);
        Take(sheets.Where(s => s.Names.Any(n => TextTools.MentionsName(recent, n))));
        return chosen;
    }

    public bool HasSheetFor(IEnumerable<string> avatarNames)
    {
        var sheets = Charger();
        var names = avatarNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        return sheets.Any(s => names.Any(n => Matches(s, n)));
    }

    /// <summary>Vrai si un nom d'avatar (compte, nom affiché ou nom complet) désigne ce personnage.</summary>
    private static bool Matches(CharacterSheet s, string avatarName)
    {
        var a = Simplify(avatarName);
        if (a.Length == 0) return false;
        foreach (var n in s.Names)
        {
            var b = Simplify(n);
            if (b.Length == 0) continue;
            if (a == b || TextTools.MentionsName(avatarName, n)) return true;
        }
        return false;
    }

    private static string Simplify(string s)
    {
        var n = TextTools.Normalize(s.Trim()).Replace('.', ' ');
        return n.EndsWith(" resident", StringComparison.Ordinal) ? n[..^" resident".Length] : n;
    }
}
