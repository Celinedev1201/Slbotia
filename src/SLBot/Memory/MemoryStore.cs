using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SLBot.Util;

namespace SLBot.Memory;

/// <summary>Fiche d'un avatar rencontré par le bot.</summary>
public sealed class AvatarRecord
{
    public string Id { get; set; } = "";
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Nickname { get; set; } = "";
    public List<string> Notes { get; set; } = new();
    public List<string> OwnerNotes { get; set; } = new();
    public DateTime FirstSeen { get; set; } = DateTime.Now;
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public int Conversations { get; set; }
    /// <summary>Vrai si le bot a déjà parlé avec cette personne dans le chat local (pas seulement en IM).</summary>
    public bool MetInLocal { get; set; }

    [JsonIgnore]
    public string BestName => !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName
        : !string.IsNullOrWhiteSpace(UserName) ? UserName : Id;
}

/// <summary>
/// Mémoire durable du bot : un fichier JSON lisible (memoire/avatars.json),
/// une fiche par avatar, retrouvée par son UUID. Remplie automatiquement.
/// </summary>
public sealed class MemoryStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // garde les accents lisibles
    };

    private readonly string _file;
    private readonly int _maxNotes;
    private readonly object _sync = new();
    private Dictionary<string, AvatarRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _saveTimer;

    public MemoryStore(string file, int maxNotes)
    {
        _file = file;
        _maxNotes = maxNotes;
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var json = File.ReadAllText(_file);
            var list = JsonSerializer.Deserialize<List<AvatarRecord>>(json, JsonOpts) ?? new();
            _records = list.Where(r => r.Id.Length > 0)
                .ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
            Log.Info($"Mémoire chargée : {_records.Count} fiche(s).");
        }
        catch (Exception ex)
        {
            // On ne détruit jamais un fichier illisible : on le met de côté.
            var backup = _file + $".illisible-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Copy(_file, backup); } catch { /* ignoré */ }
            Log.Error($"Mémoire illisible, copie de secours : {backup}", ex);
            _records = new(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Retourne la fiche (créée si besoin) et met à jour noms et date de visite.</summary>
    public AvatarRecord Touch(string id, string? userName, string? displayName)
    {
        lock (_sync)
        {
            if (!_records.TryGetValue(id, out var r))
            {
                r = new AvatarRecord { Id = id, FirstSeen = DateTime.Now };
                _records[id] = r;
            }
            if (!string.IsNullOrWhiteSpace(userName)) r.UserName = userName!;
            if (!string.IsNullOrWhiteSpace(displayName)) r.DisplayName = displayName!;
            r.LastSeen = DateTime.Now;
            ScheduleSave();
            return Clone(r);
        }
    }

    public AvatarRecord? Get(string id)
    {
        lock (_sync) return _records.TryGetValue(id, out var r) ? Clone(r) : null;
    }

    public void CountConversation(string id, TimeSpan sinceLast)
    {
        lock (_sync)
        {
            if (_records.TryGetValue(id, out var r) && sinceLast > TimeSpan.FromMinutes(30))
            {
                r.Conversations++;
                ScheduleSave();
            }
        }
    }

    public void MarkMetInLocal(string id)
    {
        lock (_sync)
        {
            if (_records.TryGetValue(id, out var r) && !r.MetInLocal)
            {
                r.MetInLocal = true;
                ScheduleSave();
            }
        }
    }

    /// <summary>Personne « connue » : rencontrée dans le chat local ou présentée par le propriétaire.</summary>
    public bool IsKnown(string id)
    {
        lock (_sync)
            return _records.TryGetValue(id, out var r) && (r.MetInLocal || r.OwnerNotes.Count > 0);
    }

    public void SetNickname(string id, string nickname)
    {
        nickname = nickname.Trim();
        if (nickname.Length == 0 || nickname.Length > 60) return;
        lock (_sync)
        {
            if (!_records.TryGetValue(id, out var r)) return;
            if (r.Nickname == nickname) return;
            r.Nickname = nickname;
            Log.Info($"Mémoire : surnom de {r.BestName} → « {nickname} »");
            ScheduleSave();
        }
    }

    public void AddNote(string id, string note, bool fromOwner = false)
    {
        note = TextTools.CollapseSpaces(note);
        if (note.Length == 0) return;
        if (note.Length > 200) note = note[..200];
        lock (_sync)
        {
            if (!_records.TryGetValue(id, out var r)) return;
            var list = fromOwner ? r.OwnerNotes : r.Notes;
            if (list.Any(n => TextTools.Normalize(n) == TextTools.Normalize(note))) return;
            list.Add(note);
            Log.Info($"Mémoire : note pour {r.BestName} → « {note} »");
            ScheduleSave();
        }
    }

    /// <summary>
    /// Fiche fournie par le propriétaire (connaissances.toml) : créée si besoin,
    /// surnom imposé, notes ajoutées comme « infos du propriétaire ». La personne est considérée comme déjà connue.
    /// </summary>
    public void ImportKnown(string id, string userName, string? nickname, IEnumerable<string> notes)
    {
        lock (_sync)
        {
            if (!_records.TryGetValue(id, out var r))
            {
                r = new AvatarRecord { Id = id, FirstSeen = DateTime.Now, LastSeen = DateTime.Now };
                _records[id] = r;
            }
            if (r.UserName.Length == 0) r.UserName = userName;
            if (!string.IsNullOrWhiteSpace(nickname)) r.Nickname = nickname.Trim();
            foreach (var raw in notes)
            {
                var note = TextTools.CollapseSpaces(raw);
                if (note.Length == 0) continue;
                if (!r.OwnerNotes.Any(n => TextTools.Normalize(n) == TextTools.Normalize(note))) r.OwnerNotes.Add(note);
            }
            r.Conversations = Math.Max(r.Conversations, 1);
            ScheduleSave();
        }
    }

    public bool NeedsCompaction(string id)
    {
        lock (_sync) return _records.TryGetValue(id, out var r) && r.Notes.Count > _maxNotes;
    }

    public void ReplaceNotes(string id, List<string> notes)
    {
        lock (_sync)
        {
            if (!_records.TryGetValue(id, out var r)) return;
            r.Notes = notes.Select(TextTools.CollapseSpaces).Where(n => n.Length > 0).Take(_maxNotes).ToList();
            ScheduleSave();
        }
    }

    public bool Forget(string id)
    {
        lock (_sync)
        {
            var ok = _records.Remove(id);
            if (ok) ScheduleSave();
            return ok;
        }
    }

    /// <summary>Recherche par UUID, nom d'utilisateur, nom affiché ou surnom.</summary>
    public List<AvatarRecord> Find(string query)
    {
        var q = TextTools.Normalize(query.Trim());
        lock (_sync)
        {
            if (_records.TryGetValue(query.Trim(), out var exact)) return new() { Clone(exact) };
            return _records.Values
                .Where(r => TextTools.Normalize(r.UserName).Contains(q)
                            || TextTools.Normalize(r.DisplayName).Contains(q)
                            || (r.Nickname.Length > 0 && TextTools.Normalize(r.Nickname).Contains(q)))
                .Select(Clone).ToList();
        }
    }

    private void ScheduleSave()
    {
        // Regroupe les écritures : une sauvegarde au plus toutes les 3 secondes.
        _saveTimer ??= new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(3000, Timeout.Infinite);
    }

    public void SaveNow()
    {
        List<AvatarRecord> snapshot;
        lock (_sync) snapshot = _records.Values.Select(Clone).OrderBy(r => r.BestName).ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOpts));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Impossible d'enregistrer la mémoire", ex);
        }
    }

    private static AvatarRecord Clone(AvatarRecord r) => new()
    {
        Id = r.Id, UserName = r.UserName, DisplayName = r.DisplayName, Nickname = r.Nickname,
        Notes = new List<string>(r.Notes), OwnerNotes = new List<string>(r.OwnerNotes),
        FirstSeen = r.FirstSeen, LastSeen = r.LastSeen, Conversations = r.Conversations, MetInLocal = r.MetInLocal,
    };
}
