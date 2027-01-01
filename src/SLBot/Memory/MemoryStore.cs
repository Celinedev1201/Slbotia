using System.Globalization;
using Microsoft.Data.Sqlite;
using SLBot.Util;
using static SLBot.Memory.BaseBots;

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
    /// <summary>Notes du mode intime : jamais dans les notes partagées, seulement dans le prompt intime.</summary>
    public List<string> NotesIntime { get; set; } = new();
    /// <summary>Notes intimes écrites par l'IA et non verrouillées : elle peut les corriger ou les archiver (numéro, texte).</summary>
    public List<(long Id, string Texte)> NotesIntimeIa { get; set; } = new();
    public DateTime FirstSeen { get; set; } = DateTime.Now;
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public int Conversations { get; set; }
    /// <summary>Vrai si le bot a déjà parlé avec cette personne dans le chat local (pas seulement en IM).</summary>
    public bool MetInLocal { get; set; }
    /// <summary>Résumé de la personne (10 lignes au plus, séparées par des retours à la ligne). Vide si pas encore de note.</summary>
    public string Resume { get; set; } = "";
    /// <summary>Infos fixes saisies à la main sur la personne : toujours dans le prompt, jamais régénérées.</summary>
    public string InfosFixes { get; set; } = "";
    /// <summary>Résumés des derniers échanges (3 à 4 lignes chacun), du plus ancien au plus récent.</summary>
    public List<string> Echanges { get; set; } = new();

    /// <summary>Vue envoyée au prompt selon le mode. En Intime : seulement les notes intime (rien du partagé). Sinon : la fiche sans ses notes intimes.</summary>
    public AvatarRecord ForMode(bool intime)
    {
        if (!intime)
        {
            // Hors Intime, les notes intimes ne quittent pas la fiche.
            var vue = (AvatarRecord)MemberwiseClone();
            vue.NotesIntime = new();
            vue.NotesIntimeIa = new();
            return vue;
        }
        return new AvatarRecord
        {
            Id = Id, UserName = UserName, DisplayName = DisplayName, Nickname = Nickname,
            FirstSeen = FirstSeen, LastSeen = LastSeen, Conversations = Conversations, MetInLocal = MetInLocal,
            Notes = NotesIntime, NotesIntimeIa = NotesIntimeIa, OwnerNotes = new(), Resume = "", InfosFixes = InfosFixes, Echanges = new(),
        };
    }

    public string BestName => !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName
        : !string.IsNullOrWhiteSpace(UserName) ? UserName : Id;
}

/// <summary>
/// Mémoire durable du bot, dans la base partagée (base\slbot.db, voir BaseBots).
/// Une personne = une ligne de « personnes » pour ce bot. Effacer une personne l'archive (ligne gardée, « archivee = 1 »).
/// Chaque écriture part tout de suite dans la base : il n'y a plus de sauvegarde différée.
/// </summary>
public sealed class MemoryStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly long _bot;
    private readonly int _maxNotes;
    private readonly object _sync = new();

    public MemoryStore(string dossierBot, int maxNotes)
    {
        _maxNotes = maxNotes;
        _db = Ouvrir(Chemin(dossierBot));
        _bot = IdBot(_db, NomBot(dossierBot));
    }

    public void Dispose()
    {
        lock (_sync) _db.Dispose();
    }

    private static string T(string? s) => (s ?? "").Trim();

    private static DateTime Date(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.Now;

    /// <summary>Identifiant interne de la personne active (non archivée) pour cet avatar.</summary>
    private long? IdPersonne(string avatarId)
    {
        using var c = Cmd(_db, "SELECT id FROM personnes WHERE bot_id = @b AND avatar_id = @a AND archivee = 0",
            ("@b", _bot), ("@a", avatarId));
        return c.ExecuteScalar() is long l ? l : null;
    }

    /// <summary>Rôle actif du bot (les notes écrites par l'IA y sont rattachées), ou null s'il n'y en a pas.</summary>
    private long? RoleActif()
    {
        using var c = Cmd(_db, "SELECT id FROM roles WHERE bot_id = @b AND actif = 1", ("@b", _bot));
        return c.ExecuteScalar() is long l ? l : null;
    }

    private AvatarRecord? Charger(long pid)
    {
        AvatarRecord rec;
        using (var c = Cmd(_db,
                   "SELECT avatar_id, nom_compte, nom_affiche, surnom, premiere_vue, derniere_vue, conversations, rencontree_en_local " +
                   "FROM personnes WHERE id = @p", ("@p", pid)))
        using (var r = c.ExecuteReader())
        {
            if (!r.Read()) return null;
            rec = new AvatarRecord
            {
                Id = r.GetString(0),
                UserName = r.GetString(1),
                DisplayName = r.GetString(2),
                Nickname = r.GetString(3),
                FirstSeen = Date(r.GetString(4)),
                LastSeen = Date(r.GetString(5)),
                Conversations = r.GetInt32(6),
                MetInLocal = r.GetInt64(7) == 1,
            };
        }
        using (var n = Cmd(_db, "SELECT texte, origine, mode, id, verrouillee FROM notes WHERE personne_id = @p AND archivee = 0 ORDER BY id", ("@p", pid)))
        using (var r = n.ExecuteReader())
        {
            while (r.Read())
            {
                if (r.GetString(2) == ModeIntime)
                {
                    if (r.GetString(1) == "ia" && r.GetInt64(4) == 0) rec.NotesIntimeIa.Add((r.GetInt64(3), r.GetString(0)));
                    else rec.NotesIntime.Add(r.GetString(0));
                    continue;
                }
                if (r.GetString(1) == "proprietaire") rec.OwnerNotes.Add(r.GetString(0));
                else rec.Notes.Add(r.GetString(0));
            }
        }
        using (var fx = Cmd(_db, "SELECT infos_fixes FROM personnes WHERE id = @p", ("@p", pid)))
            rec.InfosFixes = fx.ExecuteScalar() as string ?? "";
        using (var rs = Cmd(_db, "SELECT texte FROM resumes WHERE personne_id = @p", ("@p", pid)))
            rec.Resume = rs.ExecuteScalar() as string ?? "";
        using (var e = Cmd(_db, "SELECT resume FROM (SELECT id, resume FROM echanges WHERE personne_id = @p AND resume <> '' ORDER BY id DESC LIMIT 3) ORDER BY id",
                   ("@p", pid)))
        using (var r = e.ExecuteReader())
            while (r.Read()) rec.Echanges.Add(r.GetString(0));
        return rec;
    }

    private List<string> Textes(long pid, string origine, string mode = ModePartage)
    {
        var liste = new List<string>();
        using var c = Cmd(_db, "SELECT texte FROM notes WHERE personne_id = @p AND origine = @o AND archivee = 0 AND mode = @m",
            ("@p", pid), ("@o", origine), ("@m", mode));
        using var r = c.ExecuteReader();
        while (r.Read()) liste.Add(r.GetString(0));
        return liste;
    }

    /// <summary>Retourne la fiche (créée si besoin) et met à jour noms et date de visite.</summary>
    public AvatarRecord Touch(string id, string? userName, string? displayName)
    {
        lock (_sync)
        {
            var now = Maintenant();
            var pid = IdPersonne(id);
            if (pid is null)
            {
                using var ins = Cmd(_db,
                    "INSERT INTO personnes(bot_id, avatar_id, nom_compte, nom_affiche, premiere_vue, derniere_vue) VALUES(@b, @a, @u, @d, @n, @n)",
                    ("@b", _bot), ("@a", id), ("@u", T(userName)), ("@d", T(displayName)), ("@n", now));
                ins.ExecuteNonQuery();
                pid = IdPersonne(id);
            }
            else
            {
                using var upd = Cmd(_db,
                    "UPDATE personnes SET nom_compte = CASE WHEN @u = '' THEN nom_compte ELSE @u END, " +
                    "nom_affiche = CASE WHEN @d = '' THEN nom_affiche ELSE @d END, derniere_vue = @n WHERE id = @p",
                    ("@u", T(userName)), ("@d", T(displayName)), ("@n", now), ("@p", pid.Value));
                upd.ExecuteNonQuery();
            }
            return Charger(pid!.Value)!;
        }
    }

    public AvatarRecord? Get(string id)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            return pid is null ? null : Charger(pid.Value);
        }
    }

    public void CountConversation(string id, TimeSpan sinceLast)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null || sinceLast <= TimeSpan.FromMinutes(30)) return;
            using var c = Cmd(_db, "UPDATE personnes SET conversations = conversations + 1 WHERE id = @p", ("@p", pid.Value));
            c.ExecuteNonQuery();
        }
    }

    public void MarkMetInLocal(string id)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            using var c = Cmd(_db, "UPDATE personnes SET rencontree_en_local = 1 WHERE id = @p AND rencontree_en_local = 0", ("@p", pid.Value));
            c.ExecuteNonQuery();
        }
    }

    /// <summary>Personne « connue » : rencontrée dans le chat local ou présentée par le propriétaire.</summary>
    public bool IsKnown(string id)
    {
        lock (_sync)
        {
            using var c = Cmd(_db,
                "SELECT COUNT(*) FROM personnes p WHERE p.bot_id = @b AND p.avatar_id = @a AND p.archivee = 0 AND (" +
                "p.rencontree_en_local = 1 OR EXISTS (SELECT 1 FROM notes n WHERE n.personne_id = p.id " +
                "AND n.origine = 'proprietaire' AND n.archivee = 0))",
                ("@b", _bot), ("@a", id));
            return (long)c.ExecuteScalar()! > 0;
        }
    }

    /// <summary>
    /// Liste de surnoms propre : séparés par des virgules, dans l'ordre donné, sans vide ni doublon.
    /// Le deuxième texte s'ajoute à la suite du premier : il ne remplace jamais rien.
    /// </summary>
    public static string JoindreSurnoms(string actuels, string nouveaux = "")
    {
        var liste = new List<string>();
        foreach (var s in (actuels + "," + nouveaux).Split(new[] { ',', ';', '\n' }))
        {
            var propre = TextTools.CollapseSpaces(s);
            if (propre.Length > 0 && !liste.Contains(propre, StringComparer.CurrentCultureIgnoreCase)) liste.Add(propre);
        }
        return string.Join(", ", liste);
    }

    /// <summary>Ajoute un ou plusieurs surnoms. Ceux qui existent déjà restent tous : on n'en retire que sur la page admin.</summary>
    public void AddNickname(string id, string nickname)
    {
        nickname = TextTools.CollapseSpaces(nickname);
        if (nickname.Length == 0 || nickname.Length > 120) return;
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            var tous = JoindreSurnoms(Charger(pid.Value)!.Nickname, nickname);
            using var c = Cmd(_db, "UPDATE personnes SET surnom = @s WHERE id = @p AND surnom <> @s", ("@s", tous), ("@p", pid.Value));
            if (c.ExecuteNonQuery() > 0) Log.Info($"Mémoire : surnoms de {Charger(pid.Value)?.BestName} → « {tous} »");
        }
    }

    public void AddNote(string id, string note, bool fromOwner = false, string mode = ModePartage)
    {
        note = Nettoyer(note);
        if (note.Length == 0) return;
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            var origine = fromOwner ? "proprietaire" : "ia";
            if (Textes(pid.Value, origine, mode).Any(n => TextTools.Normalize(n) == TextTools.Normalize(note))) return;
            AjouterNote(_db, pid.Value, note, origine, origine == "ia" ? RoleActif() : null, DateTime.Now, mode);
            if (origine == "ia") ArchiverAuDela(pid.Value, mode);
            // Le texte d'une note intime ne va pas dans le journal.
            Log.Info(mode == ModeIntime
                ? $"Mémoire : note intime ajoutée pour {Charger(pid.Value)?.BestName}"
                : $"Mémoire : note pour {Charger(pid.Value)?.BestName} → « {note} »");
        }
    }

    /// <summary>
    /// L'IA corrige (texte) ou archive (texte null) une de ses notes intimes. Jamais une note du propriétaire,
    /// une note verrouillée, une note d'une autre personne ou d'un autre mode.
    /// </summary>
    public bool ChangerNoteIntimeIa(string id, long note, string? texte)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return false;
            const string filtre = " WHERE id = @i AND personne_id = @p AND mode = 'intime' AND origine = 'ia' AND verrouillee = 0 AND archivee = 0";
            var propre = texte is null ? "" : Nettoyer(texte);
            if (texte is not null && propre.Length == 0) return false;
            using var c = texte is null
                ? Cmd(_db, "UPDATE notes SET archivee = 1" + filtre, ("@i", note), ("@p", pid.Value))
                : Cmd(_db, "UPDATE notes SET texte = @t" + filtre, ("@t", propre), ("@i", note), ("@p", pid.Value));
            var fait = c.ExecuteNonQuery() > 0;
            if (fait) Log.Info($"Mémoire : note intime {(texte is null ? "archivée" : "corrigée")} par l'IA");
            return fait;
        }
    }

    /// <summary>
    /// Fiche fournie par le propriétaire (connaissances.toml) : créée si besoin,
    /// surnoms ajoutés à ceux qui existent, notes ajoutées comme « infos du propriétaire ». La personne est considérée comme déjà connue.
    /// </summary>
    public void ImportKnown(string id, string userName, string? nickname, IEnumerable<string> notes)
    {
        lock (_sync)
        {
            var now = Maintenant();
            var pid = IdPersonne(id);
            if (pid is null)
            {
                using var ins = Cmd(_db,
                    "INSERT INTO personnes(bot_id, avatar_id, nom_compte, premiere_vue, derniere_vue) VALUES(@b, @a, @u, @n, @n)",
                    ("@b", _bot), ("@a", id), ("@u", T(userName)), ("@n", now));
                ins.ExecuteNonQuery();
                pid = IdPersonne(id);
            }
            var p = pid!.Value;
            using (var u = Cmd(_db, "UPDATE personnes SET nom_compte = CASE WHEN nom_compte = '' THEN @u ELSE nom_compte END WHERE id = @p",
                       ("@u", T(userName)), ("@p", p)))
                u.ExecuteNonQuery();
            if (!string.IsNullOrWhiteSpace(nickname))
                using (var s = Cmd(_db, "UPDATE personnes SET surnom = @s WHERE id = @p", ("@s", JoindreSurnoms(Charger(p)!.Nickname, nickname)), ("@p", p)))
                    s.ExecuteNonQuery();

            var existantes = Textes(p, "proprietaire").Select(TextTools.Normalize).ToHashSet();
            foreach (var raw in notes)
            {
                var note = Nettoyer(raw);
                if (note.Length == 0 || !existantes.Add(TextTools.Normalize(note))) continue;
                AjouterNote(_db, p, note, "proprietaire", null, DateTime.Now);
            }
            using var conv = Cmd(_db, "UPDATE personnes SET conversations = MAX(conversations, 1) WHERE id = @p", ("@p", p));
            conv.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Notes IA d'un mode (partagées, ou intimes) : 15 actives au maximum (la limite du config). Quand une 16e arrive, la plus ancienne
    /// non verrouillée est archivée, une seule à la fois. Les notes verrouillées comptent mais ne sortent jamais.
    /// </summary>
    private void ArchiverAuDela(long pid, string mode)
    {
        long total;
        using (var t = Cmd(_db, "SELECT COUNT(*) FROM notes WHERE personne_id = @p AND origine = 'ia' AND archivee = 0 AND mode = @m", ("@p", pid), ("@m", mode)))
            total = (long)t.ExecuteScalar()!;
        if (total <= _maxNotes) return;
        using var plus = Cmd(_db, "SELECT id FROM notes WHERE personne_id = @p AND origine = 'ia' AND archivee = 0 AND verrouillee = 0 AND mode = @m ORDER BY id LIMIT 1", ("@p", pid), ("@m", mode));
        if (plus.ExecuteScalar() is not long ancienne) return;
        using var arch = Cmd(_db, "UPDATE notes SET archivee = 1 WHERE id = @i", ("@i", ancienne));
        arch.ExecuteNonQuery();
    }

    public bool NeedsCompaction(string id)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return false;
            using var tous = Cmd(_db, "SELECT COUNT(*) FROM notes WHERE personne_id = @p AND origine = 'ia' AND archivee = 0 AND mode = 'partage'", ("@p", pid.Value));
            using var libres = Cmd(_db, "SELECT COUNT(*) FROM notes WHERE personne_id = @p AND origine = 'ia' AND archivee = 0 AND verrouillee = 0 AND mode = 'partage'", ("@p", pid.Value));
            return (long)tous.ExecuteScalar()! > _maxNotes && (long)libres.ExecuteScalar()! > 0;
        }
    }

    /// <summary>Remplace les notes de l'IA par leur version résumée. Les anciennes restent en archive.</summary>
    public void ReplaceNotes(string id, List<string> notes)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            // Les notes verrouillées ne sont ni archivées ni réécrites : elles comptent dans la limite et ne sont jamais doublées.
            var verrouillees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var v = Cmd(_db, "SELECT texte FROM notes WHERE personne_id = @p AND origine = 'ia' AND archivee = 0 AND verrouillee = 1 AND mode = 'partage'", ("@p", pid.Value)))
            using (var rv = v.ExecuteReader())
                while (rv.Read()) verrouillees.Add(rv.GetString(0));
            using (var arch = Cmd(_db, "UPDATE notes SET archivee = 1 WHERE personne_id = @p AND origine = 'ia' AND archivee = 0 AND verrouillee = 0 AND mode = 'partage'", ("@p", pid.Value)))
                arch.ExecuteNonQuery();
            var role = RoleActif();
            foreach (var n in notes.Select(TextTools.CollapseSpaces).Where(n => n.Length > 0 && !verrouillees.Contains(n)).Take(_maxNotes - verrouillees.Count))
                AjouterNote(_db, pid.Value, n, "ia", role, DateTime.Now);
        }
    }

    /// <summary>Remplace le résumé de la personne, commun à Normal et Family (écrit par l'IA après un échange).</summary>
    public void SetResume(string id, string texte)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            // L'ancienne version part en archive avant d'être remplacée (rien n'est perdu).
            var (ancien, _, auto) = BaseBots.ResumeComplet(_db, pid.Value);
            if (!auto) return; // interrupteur arrêté : résumé figé
            if (ancien.Length > 0 && ancien != texte) BaseBots.ArchiverResume(_db, pid.Value, ancien, "remplace");
            BaseBots.SetResume(_db, pid.Value, texte);
        }
    }

    /// <summary>Met un bloc de résumé en archive (ex. les 11 lignes avant la note de synthèse).</summary>
    public void ArchiverBloc(string id, string texte, string motif)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            BaseBots.ArchiverResume(_db, pid.Value, texte, motif);
        }
    }

    /// <summary>Efface une personne : elle est archivée (ses notes et ses échanges restent dans la base).</summary>
    public bool Forget(string id)
    {
        lock (_sync)
        {
            using var c = Cmd(_db, "UPDATE personnes SET archivee = 1 WHERE bot_id = @b AND avatar_id = @a AND archivee = 0",
                ("@b", _bot), ("@a", id));
            return c.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Recherche par UUID, nom d'utilisateur, nom affiché ou surnom (personnes actives seulement).</summary>
    public List<AvatarRecord> Find(string query)
    {
        var q = TextTools.Normalize(query.Trim());
        lock (_sync)
        {
            var exact = IdPersonne(query.Trim());
            if (exact is not null) return new() { Charger(exact.Value)! };

            var candidats = new List<long>();
            var noms = new List<(string compte, string affiche, string surnom)>();
            using (var c = Cmd(_db, "SELECT id, nom_compte, nom_affiche, surnom FROM personnes WHERE bot_id = @b AND archivee = 0", ("@b", _bot)))
            using (var r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    var compte = TextTools.Normalize(r.GetString(1));
                    var affiche = TextTools.Normalize(r.GetString(2));
                    var surnom = TextTools.Normalize(r.GetString(3));
                    if (compte.Contains(q) || affiche.Contains(q) || (surnom.Length > 0 && surnom.Contains(q)))
                        candidats.Add(r.GetInt64(0));
                }
            }
            return candidats.Select(Charger).Where(x => x is not null).Select(x => x!).ToList();
        }
    }

    /// <summary>
    /// Journalise un échange complet (texte reçu et réponse) pour une personne connue. Renvoie l'identifiant de l'échange,
    /// ou null si la personne n'existe pas. Le résumé court est ajouté ensuite (SetResumeEchange).
    /// </summary>
    public long? JournaliserEchange(string avatarId, string canal, string recu, string repondu, string mode = "normal")
    {
        lock (_sync)
        {
            var pid = IdPersonne(avatarId);
            if (pid is null) return null;
            return BaseBots.JournaliserEchange(_db, _bot, RoleActif(), pid.Value, canal, recu, repondu, mode);
        }
    }

    public void SetResumeEchange(long echange, string resume)
    {
        lock (_sync)
        {
            using var c = Cmd(_db, "UPDATE echanges SET resume = @r WHERE id = @e", ("@r", resume.Trim()), ("@e", echange));
            c.ExecuteNonQuery();
        }
    }

    /// <summary>Archive d'un message (local ou IM), reçu ou envoyé par le bot. Ne crée aucune personne.</summary>
    public void JournaliserMessage(string avatarId, string nom, bool deBot, string canal, string texte, string mode = "normal")
    {
        lock (_sync) BaseBots.JournaliserMessage(_db, _bot, avatarId, nom, deBot, canal, texte, DateTime.Now, mode);
    }

    /// <summary>Sans effet : chaque écriture est déjà dans la base. Gardé pour les appels existants.</summary>
    public void SaveNow()
    {
    }
}
