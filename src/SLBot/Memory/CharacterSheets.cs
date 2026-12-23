using SLBot.Util;

namespace SLBot.Memory;

/// <summary>Une fiche de personnage écrite par le propriétaire (dossier fiches\).</summary>
public sealed record CharacterSheet(string Title, IReadOnlyList<string> Names, string Text);

/// <summary>
/// Fiches de personnages : un fichier texte par personnage dans le dossier « fiches » du bot.
///
///   fiches\Théoa.txt
///     noms : Théoa, Theo, Nériah, theoaphrodite.devin
///     (ligne vide)
///     Texte libre, sur autant de paragraphes que tu veux…
///
/// La première ligne « noms : … » est facultative : le nom du fichier compte toujours comme un nom.
/// Mets-y le nom d'utilisateur SL du personnage s'il a un avatar, et les surnoms par lesquels on l'appelle.
/// Une fiche est envoyée à l'IA quand le personnage parle, est présent dans la scène, ou est nommé.
/// Les fichiers sont relus automatiquement quand tu les modifies.
/// </summary>
public sealed class CharacterSheets
{
    private readonly string _folder;
    private readonly int _maxChars;
    private readonly object _sync = new();
    private List<CharacterSheet> _sheets = new();
    private DateTime _loadedStamp = DateTime.MinValue;
    private int _loadedCount = -1;

    public CharacterSheets(string botFolder, int maxChars)
    {
        _folder = Path.Combine(botFolder, "fiches");
        _maxChars = maxChars;
    }

    public int Count { get { ReloadIfChanged(); lock (_sync) return _sheets.Count; } }

    private void ReloadIfChanged()
    {
        if (!Directory.Exists(_folder)) return;
        var files = Directory.GetFiles(_folder, "*.txt");
        var stamp = files.Length == 0 ? DateTime.MinValue : files.Max(File.GetLastWriteTimeUtc);
        lock (_sync)
        {
            if (stamp == _loadedStamp && files.Length == _loadedCount) return;
            var list = new List<CharacterSheet>();
            foreach (var f in files.OrderBy(x => x))
            {
                try
                {
                    var lines = File.ReadAllLines(f).ToList();
                    var title = Path.GetFileNameWithoutExtension(f);
                    var names = new List<string> { title };
                    if (lines.Count > 0 && TextTools.Normalize(lines[0]).TrimStart().StartsWith("noms"))
                    {
                        var colon = lines[0].IndexOf(':');
                        if (colon >= 0)
                            names.AddRange(lines[0][(colon + 1)..].Split(',').Select(n => n.Trim()).Where(n => n.Length > 1));
                        lines.RemoveAt(0);
                    }
                    var text = string.Join("\n", lines).Trim();
                    if (text.Length == 0) continue;
                    list.Add(new CharacterSheet(title, names.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), text));
                }
                catch (Exception ex)
                {
                    Log.Warn($"Fiche illisible {Path.GetFileName(f)} : {ex.Message}");
                }
            }
            _sheets = list;
            _loadedStamp = stamp;
            _loadedCount = files.Length;
            Log.Info($"Fiches de personnages : {list.Count} chargée(s).");
        }
    }

    /// <summary>
    /// Choisit les fiches à envoyer, par ordre de priorité : la personne qui parle,
    /// les personnages nommés dans le message, puis ceux présents ou nommés dans la scène récente.
    /// S'arrête quand la limite de caractères est atteinte.
    /// </summary>
    public List<CharacterSheet> Select(IEnumerable<string> speakerNames, string message,
        IEnumerable<string> presentNames, IEnumerable<string> recentText)
    {
        ReloadIfChanged();
        List<CharacterSheet> sheets;
        lock (_sync) sheets = _sheets.ToList();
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
        ReloadIfChanged();
        List<CharacterSheet> sheets;
        lock (_sync) sheets = _sheets.ToList();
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
