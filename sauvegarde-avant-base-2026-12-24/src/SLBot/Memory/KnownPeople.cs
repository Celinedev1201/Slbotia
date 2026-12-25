using SLBot.Config;
using SLBot.Sl;
using SLBot.Util;

namespace SLBot.Memory;

/// <summary>
/// Lit connaissances.toml (les personnes que le bot connaît déjà, remplies par le propriétaire)
/// et les ajoute à la mémoire. Relu à chaque connexion si le fichier a changé.
///
///   [melodie.resident]
///   surnom = "Petite Flamme"
///   notes = ["c'est ma meilleure amie", "elle adore le métal"]
/// </summary>
public sealed class KnownPeople(BotConfig cfg, MemoryStore memory)
{
    private DateTime _lastImported = DateTime.MinValue;

    public string FilePath => Path.Combine(cfg.Folder, "connaissances.toml");

    public async Task ImportIfChangedAsync(SlSession session, CancellationToken ct)
    {
        if (!File.Exists(FilePath)) return;
        var stamp = File.GetLastWriteTimeUtc(FilePath);
        if (stamp <= _lastImported) return;

        Dictionary<string, object> data;
        try
        {
            data = MiniToml.Parse(await File.ReadAllTextAsync(FilePath, ct), "connaissances.toml");
        }
        catch (FormatException ex)
        {
            Log.Error($"connaissances.toml illisible : {ex.Message}");
            return;
        }

        // Regroupe les clés « nom.utilisateur.champ » par personne.
        var people = new Dictionary<string, (string? nick, List<string> notes)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in data)
        {
            var dot = key.LastIndexOf('.');
            if (dot <= 0) continue;
            var who = key[..dot];
            var field = key[(dot + 1)..].ToLowerInvariant();
            if (!people.TryGetValue(who, out var entry)) entry = (null, new List<string>());
            if (field == "surnom") entry.nick = value?.ToString();
            else if (field == "notes")
                entry.notes.AddRange(value is List<string> l ? l : new List<string> { value?.ToString() ?? "" });
            people[who] = entry;
        }

        int ok = 0, missing = 0;
        foreach (var (userName, entry) in people)
        {
            var id = await session.FindAvatarIdAsync(userName, ct);
            if (id == LibreMetaverse.UUID.Zero)
            {
                Log.Warn($"connaissances.toml : avatar « {userName} » introuvable (vérifie le nom d'utilisateur, ou mets son UUID).");
                missing++;
                continue;
            }
            memory.ImportKnown(id.ToString(), userName, entry.nick, entry.notes);
            ok++;
        }

        _lastImported = stamp;
        Log.Info($"connaissances.toml : {ok} personne(s) importée(s)" + (missing > 0 ? $", {missing} introuvable(s)." : "."));
    }
}
