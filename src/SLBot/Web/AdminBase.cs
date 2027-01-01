using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SLBot.Config;
using SLBot.Memory;
using SLBot.Util;
using static SLBot.Memory.BaseBots;

namespace SLBot.Web;

/// <summary>Erreur à montrer telle quelle dans la page (400).</summary>
public sealed class AdminException(string message) : Exception(message);

/// <summary>
/// Page d'administration de la base des bots. Écoute seulement sur 127.0.0.1, sans mot de passe.
/// Les écritures demandent un en-tête « X-SLBot-Admin » : un navigateur ne peut pas l'envoyer depuis un autre site.
/// Lancée par le panneau (SLBot.exe --admin), depuis la racine du projet.
/// </summary>
public static class AdminBase
{
    private const int PortParDefaut = 8766;

    public static async Task<int> RunAsync(string racine, CancellationToken ct)
    {
        _racine = racine;
        Log.Init(Path.Combine(racine, "logs", "base"), "base");
        var fichier = Path.Combine(racine, "base", "slbot.db");
        using (var db = Ouvrir(fichier))
        {
            Structure(db);
        }
        // Les bots présents dans le dossier « bots » sont préparés tout de suite, même s'ils n'ont pas encore été lancés :
        // inscription, import de leur mémoire et de leurs fiches, rôle issu de persona.txt. Même opération que le démarrage du bot.
        var dossierBots = Path.Combine(racine, "bots");
        if (Directory.Exists(dossierBots))
            foreach (var d in Directory.GetDirectories(dossierBots))
                Preparer(d);

        var port = LirePort(racine);
        var ecouteur = new HttpListener();
        ecouteur.Prefixes.Add($"http://127.0.0.1:{port}/");
        try
        {
            ecouteur.Start();
        }
        catch (HttpListenerException ex)
        {
            Console.WriteLine($"ERREUR : la page admin ne peut pas démarrer sur http://127.0.0.1:{port}/ ({ex.Message}). Le port est peut-être déjà utilisé.");
            return 1;
        }
        Console.WriteLine($"Page admin prête : http://127.0.0.1:{port}/");
        Log.Info($"Page admin de la base : http://127.0.0.1:{port}/ (ecoute seulement sur cet ordinateur).");

        using var arret = ct.Register(() => { try { ecouteur.Stop(); } catch (Exception) { /* deja arrete */ } });
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await ecouteur.GetContextAsync(); }
            catch (Exception) { break; } // arrêt demandé
            _ = Task.Run(() => Traiter(ctx, fichier));
        }
        Log.Info("Page admin arrêtée.");
        return 0;
    }

    public static int LirePort(string racine)
    {
        var f = Path.Combine(racine, "base", "admin.toml");
        if (!File.Exists(f)) return PortParDefaut;
        try
        {
            var d = MiniToml.Parse(File.ReadAllText(f), "admin.toml");
            if (d.TryGetValue("admin.port", out var v) && int.TryParse(v?.ToString(), out var p) && p is >= 1024 and <= 65535)
                return p;
        }
        catch (FormatException ex)
        {
            Log.Warn($"admin.toml illisible : {ex.Message}");
        }
        return PortParDefaut;
    }

    private static async Task Traiter(HttpListenerContext ctx, string fichier)
    {
        var rep = ctx.Response;
        try
        {
            var req = ctx.Request;
            var chemin = req.Url!.AbsolutePath;
            if (req.HttpMethod == "GET" && chemin == "/")
            {
                await Envoyer(rep, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PageAdmin.Html));
                return;
            }
            if (req.HttpMethod == "GET" && chemin.StartsWith("/img/", StringComparison.Ordinal))
            {
                // Mêmes images que la page de connexion : trois fichiers précis, lus dans page-connexion (lecture seule).
                var nom = Path.GetFileName(chemin);
                var racine = Path.GetDirectoryName(Path.GetDirectoryName(fichier))!;
                var f = Path.Combine(racine, "page-connexion", nom);
                if (nom is not ("fond-connexion.png" or "icone-bot.png" or "bienvenue.png") || !File.Exists(f))
                {
                    await Envoyer(rep, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Introuvable."));
                    return;
                }
                rep.AddHeader("Cache-Control", "max-age=3600");
                await Envoyer(rep, 200, "image/png", await File.ReadAllBytesAsync(f));
                return;
            }
            if (!chemin.StartsWith("/api/", StringComparison.Ordinal))
            {
                await Envoyer(rep, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Introuvable."));
                return;
            }
            if (req.HttpMethod == "POST" && req.Headers["X-SLBot-Admin"] != "1")
            {
                await EnvoyerJson(rep, 403, new JsonObject { ["erreur"] = "Requête refusée." });
                return;
            }

            JsonNode? corps = null;
            if (req.HttpMethod == "POST")
            {
                try { corps = await JsonNode.ParseAsync(req.InputStream); }
                catch (Exception) { throw new AdminException("Données illisibles."); }
            }

            using var db = Ouvrir(fichier);
            Structure(db); // tables manquantes (base plus ancienne) : créées avant chaque demande
            if (req.HttpMethod == "GET" && chemin == "/api/journal-rp.txt")
            {
                // Journal RP d'un jour, tel quel : le fichier texte du jour choisi.
                var jour = JourDemande(req.QueryString["jour"]);
                var (dossier, nomBot) = DossierDuBot(db, EntierBot(req.QueryString["bot"]));
                var lignes = JournalRp.Lignes(dossier, jour);
                if (lignes.Length == 0) throw new AdminException("Aucune ligne ce jour-là.");
                rep.AddHeader("Content-Disposition", $"attachment; filename=\"journal-rp-{new string(nomBot.Where(char.IsAsciiLetterOrDigit).ToArray())}-{jour}.txt\"");
                await Envoyer(rep, 200, "text/plain; charset=utf-8", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(string.Join("\r\n", lignes) + "\r\n")).ToArray());
                return;
            }
            if (req.HttpMethod == "GET" && chemin == "/api/dialogues.txt")
            {
                // Dialogues en texte brut : une ligne par message. Une personne (?personne=) ou tout un bot (?bot=).
                var texte = Dialogues(db, req.QueryString);
                var canalNom = req.QueryString["canal"] is "local" or "IM" ? "-" + req.QueryString["canal"] : "";
                rep.AddHeader("Content-Disposition", $"attachment; filename=\"dialogues{canalNom}-slbot.txt\"");
                await Envoyer(rep, 200, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(texte));
                return;
            }
            var resultat = Api(db, req.HttpMethod, chemin, req.QueryString, corps);
            if (chemin == "/api/personne/export")
                rep.AddHeader("Content-Disposition", "attachment; filename=\"personne-slbot.json\"");
            await EnvoyerJson(rep, 200, resultat);
        }
        catch (Exception ex) when (ex is AdminException or ArgumentException)
        {
            await EnvoyerJson(rep, 400, new JsonObject { ["erreur"] = ex.Message });
        }
        catch (Exception ex)
        {
            // La cause exacte part dans le journal (logs\base) et dans la réponse, pour la voir sans chercher.
            Log.Error($"Page admin : {ctx.Request.Url?.AbsolutePath} a échoué : {ex.GetType().Name} — {ex.Message}", ex);
            await EnvoyerJson(rep, 500, new JsonObject { ["erreur"] = $"Erreur interne : {ex.Message}. Détail dans logs\\base." });
        }
        finally
        {
            try { rep.Close(); } catch (Exception) { /* déjà fermée */ }
        }
    }

    private static async Task Envoyer(HttpListenerResponse rep, int statut, string type, byte[] octets)
    {
        rep.StatusCode = statut;
        rep.ContentType = type;
        rep.ContentLength64 = octets.Length;
        await rep.OutputStream.WriteAsync(octets);
    }

    private static Task EnvoyerJson(HttpListenerResponse rep, int statut, JsonNode n) =>
        Envoyer(rep, statut, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(n.ToJsonString()));

    // ------------------------------------------------------------ entrées

    private static long Entier(string? s) =>
        long.TryParse(s, out var l) && l > 0 ? l : throw new AdminException("Identifiant manquant ou invalide.");

    /// <summary>Identifiant du bot choisi dans la page. Sans bot, le message dit quoi faire.</summary>
    private static long EntierBot(string? s) =>
        long.TryParse(s, out var l) && l > 0 ? l
            : throw new AdminException("Aucun bot choisi. Vérifie que le dossier « bots » contient ton bot (par exemple MonBot), puis relance Tout-lancer.bat.");

    private static long Id(JsonNode? c, string k) =>
        c?[k] is JsonValue v && (v.TryGetValue<long>(out var l) || (v.TryGetValue<string>(out var txt) && long.TryParse(txt, out l))) && l > 0
            ? l : throw new AdminException("Identifiant manquant.");

    private static string Txt(JsonNode? c, string k) =>
        c?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static bool Vrai(JsonNode? c, string k) =>
        c?[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Texte d'un champ du corps JSON (vide si absent).</summary>
    private static string Texte(JsonNode? c, string cle)
    {
        var n = c?[cle];
        if (n is null) return "";
        return n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : n.ToString().Trim();
    }

    private static JsonObject Ok() => new() { ["ok"] = true };

    private static void Verifier(SqliteConnection db, string table, long id)
    {
        using var c = Cmd(db, $"SELECT COUNT(*) FROM {table} WHERE id = @i", ("@i", id));
        if ((long)c.ExecuteScalar()! == 0) throw new AdminException("Élément introuvable.");
    }

    private static long Scalaire(SqliteConnection db, string sql, params (string, object?)[] p)
    {
        using var c = Cmd(db, sql, p);
        return c.ExecuteScalar() is long l ? l : 0;
    }

    // ------------------------------------------------------------ journal RP (fichiers locaux, un par jour)

    private const int JoursParPage = 15, LignesParPage = 100;

    private static string JourDemande(string? s) =>
        s is not null && JournalRp.JourValide(s) ? s : throw new AdminException("Jour invalide.");

    /// <summary>Dossier du bot choisi : bots\Nom, à côté du dossier « base ».</summary>
    private static (string Dossier, string Nom) DossierDuBot(SqliteConnection db, long bot)
    {
        using var c = Cmd(db, "SELECT nom FROM bots WHERE id = @b", ("@b", bot));
        var nom = Path.GetFileName(c.ExecuteScalar() as string ?? "");
        if (nom.Length == 0) throw new AdminException("Bot introuvable.");
        var racine = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(db.DataSource)))!;
        return (Path.Combine(racine, "bots", nom), nom);
    }

    private static (int Page, int Pages) Pagine(string? demandee, int total, int taille)
    {
        var pages = Math.Max(1, (total + taille - 1) / taille);
        return (Math.Clamp(int.TryParse(demandee, out var p) ? p : 1, 1, pages), pages);
    }

    private static JsonObject JoursRp(SqliteConnection db, long bot, string? demandee)
    {
        var (dossier, _) = DossierDuBot(db, bot);
        var jours = JournalRp.Jours(dossier);
        var (page, pages) = Pagine(demandee, jours.Count, JoursParPage);
        var liste = new JsonArray();
        foreach (var j in jours.Skip((page - 1) * JoursParPage).Take(JoursParPage))
            liste.Add(new JsonObject { ["jour"] = j, ["lignes"] = JournalRp.Lignes(dossier, j).Length });
        return new JsonObject { ["jours"] = liste, ["total"] = jours.Count, ["page"] = page, ["pages"] = pages };
    }

    private static JsonObject PageRp(SqliteConnection db, long bot, string jour, string? demandee)
    {
        var lignes = JournalRp.Lignes(DossierDuBot(db, bot).Dossier, JourDemande(jour));
        var (page, pages) = Pagine(demandee, lignes.Length, LignesParPage);
        var liste = new JsonArray();
        foreach (var l in lignes.Skip((page - 1) * LignesParPage).Take(LignesParPage)) liste.Add(l);
        return new JsonObject { ["jour"] = jour, ["lignes"] = liste, ["total"] = lignes.Length, ["page"] = page, ["pages"] = pages };
    }

    // ------------------------------------------------------------ fiche d'une personne : résumés, notes, échanges, archives

    private const int EchangesParPage = 20, ArchivesParPage = 10, NotesParPage = 10, SauvegardesParPage = 10;

    private static bool EstProprietaire(SqliteConnection db, long personne) =>
        Scalaire(db, "SELECT COUNT(*) FROM personnes WHERE id = @p AND lien = 'proprietaire'", ("@p", personne)) > 0;

    private static void ExigerProprietaire(SqliteConnection db, long personne)
    {
        if (!EstProprietaire(db, personne)) throw new AdminException("L'intime est réservé à la fiche du propriétaire.");
    }

    private static JsonObject UnResume(string texte, string jour, bool auto) =>
        new() { ["texte"] = texte, ["jour"] = jour, ["auto"] = auto };

    private static void EcrireResume(SqliteConnection db, long personne, string mode, string texte, string motif)
    {
        Verifier(db, "personnes", personne);
        var lignes = texte.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (mode == BaseBots.ModeNormal && lignes.Count > 10) throw new AdminException($"Le résumé fait {lignes.Count} lignes, 10 au plus. Rien n'est enregistré.");
        if (mode == BaseBots.ModeNormal) { BaseBots.SetResumeManuel(db, personne, texte, motif); return; }
        if (mode != BaseBots.ModeIntime) throw new AdminException("Mode inconnu.");
        ExigerProprietaire(db, personne);
        var propre = string.Join("\n", lignes);
        BaseBots.EcrireResumeMode(db, personne, mode, propre, false, motif);
    }

    /// <summary>Une page de lignes et le total, pour une requête filtrée. Toujours du plus récent au plus ancien.</summary>
    private static JsonObject UnePage(SqliteConnection db, string colonnes, string table, string filtre, List<(string, object?)> p,
        string? demandee, int taille, string nom, Func<SqliteDataReader, JsonObject> ligne)
    {
        var total = (int)Scalaire(db, $"SELECT COUNT(*) FROM {table} WHERE {filtre}", p.ToArray());
        var (page, pages) = Pagine(demandee, total, taille);
        var liste = new JsonArray();
        using (var c = Cmd(db, $"SELECT {colonnes} FROM {table} WHERE {filtre} ORDER BY id DESC LIMIT {taille} OFFSET {(page - 1) * taille}", p.ToArray()))
        using (var r = c.ExecuteReader())
            while (r.Read()) liste.Add(ligne(r));
        return new JsonObject { [nom] = liste, ["total"] = total, ["page"] = page, ["pages"] = pages };
    }

    // Filtres communs aux échanges et aux archives : mode, et dates « du » / « au » comprises.
    private static string FiltreModeDate(NameValueCollection q, List<(string, object?)> p)
    {
        var f = "";
        if (q["mode"] is { Length: > 0 } mode)
        {
            if (mode is not (BaseBots.ModeNormal or BaseBots.ModeFamily or BaseBots.ModeIntime)) throw new AdminException("Mode inconnu.");
            f += " AND mode = @mode"; p.Add(("@mode", mode));
        }
        foreach (var (cle, signe) in new[] { ("du", ">="), ("au", "<=") })
            if (q[cle] is { Length: > 0 } jour)
            {
                if (!DateOnly.TryParseExact(jour, "yyyy-MM-dd", out _)) throw new AdminException("Date invalide.");
                f += $" AND substr(cree_le, 1, 10) {signe} @{cle}"; p.Add(("@" + cle, jour));
            }
        return f;
    }

    private static JsonObject Echanges(SqliteConnection db, long personne, NameValueCollection q)
    {
        var p = new List<(string, object?)> { ("@p", personne) };
        var f = "personne_id = @p" + FiltreModeDate(q, p);
        if (q["canal"] is { Length: > 0 } canal)
        {
            if (canal is not ("local" or "IM")) throw new AdminException("Canal inconnu.");
            f += " AND canal = @canal"; p.Add(("@canal", canal));
        }
        var texte = TextTools.Normalize((q["q"] ?? "").Trim());
        if (texte.Length > 0)
        {
            // Recherche sans tenir compte des majuscules ni des accents.
            db.CreateFunction("contient", (string? t, string cherche) => t is not null && TextTools.Normalize(t).Contains(cherche, StringComparison.Ordinal), isDeterministic: true);
            f += " AND (contient(texte_recu, @q) OR contient(texte_repondu, @q) OR contient(resume, @q))"; p.Add(("@q", texte));
        }
        return UnePage(db, "id, canal, texte_recu, texte_repondu, resume, cree_le, mode", "echanges", f, p, q["page"], EchangesParPage, "echanges", UnEchange);
    }

    private static JsonObject UnEchange(SqliteDataReader r) => new()
    {
        ["id"] = r.GetInt64(0), ["canal"] = r.GetString(1), ["recu"] = r.GetString(2), ["repondu"] = r.GetString(3),
        ["resume"] = r.GetString(4), ["cree_le"] = r.GetString(5), ["mode"] = r.GetString(6),
    };

    private static JsonObject ArchivesResumes(SqliteConnection db, long personne, NameValueCollection q)
    {
        var p = new List<(string, object?)> { ("@p", personne) };
        var f = "personne_id = @p" + FiltreModeDate(q, p);
        return UnePage(db, "id, texte, motif, cree_le, mode", "resumes_archive", f, p, q["page"], ArchivesParPage, "archives", r => new JsonObject
        {
            ["id"] = r.GetInt64(0), ["texte"] = r.GetString(1), ["motif"] = r.GetString(2), ["cree_le"] = r.GetString(3), ["mode"] = r.GetString(4),
        });
    }

    /// <summary>Une page de notes actives d'un seul mode : « partage » (Normal et Family) ou « intime » (fiche du propriétaire). Jamais les deux ensemble.</summary>
    private static JsonObject Notes(SqliteConnection db, long personne, string mode, string? page)
    {
        if (mode is not (BaseBots.ModePartage or BaseBots.ModeIntime)) throw new AdminException("Mode inconnu.");
        if (mode == BaseBots.ModeIntime) ExigerProprietaire(db, personne);
        return PageNotes(db, "personne_id = @p AND mode = @m AND archivee = 0", new() { ("@p", personne), ("@m", mode) }, page);
    }

    /// <summary>Une page de notes archivées, chacune avec son mode. Les intimes : seulement sur la fiche du propriétaire.</summary>
    private static JsonObject NotesArchivees(SqliteConnection db, long personne, string? page)
    {
        var p = new List<(string, object?)> { ("@p", personne), ("@m", BaseBots.ModeIntime) };
        return PageNotes(db, "personne_id = @p AND archivee = 1" + (EstProprietaire(db, personne) ? "" : " AND mode <> @m"), p, page);
    }

    private static JsonObject PageNotes(SqliteConnection db, string filtre, List<(string, object?)> p, string? page) =>
        UnePage(db, "id, texte, origine, archivee, verrouillee, cree_le, mode", "notes", filtre, p, page, NotesParPage, "notes", r => new JsonObject
        {
            ["id"] = r.GetInt64(0), ["texte"] = r.GetString(1), ["origine"] = r.GetString(2),
            ["archivee"] = r.GetInt64(3) == 1, ["verrouillee"] = r.GetInt64(4) == 1, ["cree_le"] = r.GetString(5), ["mode"] = r.GetString(6),
        });

    private static JsonNode Api(SqliteConnection db, string metode, string chemin, NameValueCollection q, JsonNode? c)
    {
        // ----- lectures
        if (metode == "GET" && chemin == "/api/bots") return Bots(db);
        if (metode == "GET" && chemin == "/api/fournisseurs-ia") return FournisseursIa(db);
        if (metode == "GET" && chemin == "/api/comptes-bots") return ComptesBots(db);
        if (metode == "GET" && chemin == "/api/reglages") return ReglagesBase(db);
        if (metode == "GET" && chemin == "/api/personnes")
            return Personnes(db, EntierBot(q["bot"]), q["q"] ?? "", q["archives"] == "1", q["tri"] ?? "", q["page"], q["taille"]);
        if (metode == "GET" && (chemin == "/api/personne" || chemin == "/api/personne/export"))
            return Personne(db, Entier(q["id"]), complet: chemin == "/api/personne/export");
        if (metode == "GET" && chemin == "/api/fiches") return Fiches(db, EntierBot(q["bot"]));
        if (metode == "GET" && chemin == "/api/roles") return Roles(db, EntierBot(q["bot"]));

        if (metode == "GET" && chemin == "/api/personne/resumes-modes")
        {
            // Résumé commun à Normal et Family (le résumé général de la base), et résumé Intime (fiche du propriétaire seulement).
            var pid = Entier(q["id"]);
            var g = BaseBots.ResumeComplet(db, pid);
            var o = new JsonObject { [BaseBots.ModeNormal] = UnResume(g.Texte, g.Jour, g.Auto) };
            if (EstProprietaire(db, pid))
            {
                var (texte, auto) = BaseBots.ResumeModeComplet(db, pid, BaseBots.ModeIntime);
                o[BaseBots.ModeIntime] = UnResume(texte, BaseBots.ResumeModeJour(db, pid, BaseBots.ModeIntime), auto);
            }
            return o;
        }
        if (metode == "GET" && chemin == "/api/deverrouillage") return DeverrouillageLocal();
        if (metode == "GET" && chemin == "/api/sauvegardes") return Sauvegardes(db, q["page"]);
        if (metode == "GET" && chemin == "/api/personne/archives") return ArchivesResumes(db, Entier(q["id"]), q);
        if (metode == "GET" && chemin == "/api/personne/echanges") return Echanges(db, Entier(q["id"]), q);
        if (metode == "GET" && chemin == "/api/personne/notes") return Notes(db, Entier(q["id"]), q["mode"] ?? "", q["page"]);
        if (metode == "GET" && chemin == "/api/personne/notes-archivees") return NotesArchivees(db, Entier(q["id"]), q["page"]);
        if (metode == "GET" && chemin == "/api/journal-rp") return JoursRp(db, EntierBot(q["bot"]), q["page"]);
        if (metode == "GET" && chemin == "/api/journal-rp/jour") return PageRp(db, EntierBot(q["bot"]), q["jour"] ?? "", q["page"]);

        // ----- écritures (toute lecture doit être au-dessus de cette ligne)
        if (metode != "POST") throw new AdminException("Action inconnue.");

        if (chemin == "/api/personne/lien")
        {
            var lien = Txt(c, "lien");
            var impose = Txt(c, "mode_impose");
            if (lien is not ("autre" or "famille" or "proprietaire")) throw new AdminException("Lien inconnu.");
            if (impose is not ("" or "family")) throw new AdminException("Mode imposé inconnu.");
            if (lien == "proprietaire") impose = ""; // le propriétaire est libre de son mode
            using var u = Cmd(db, "UPDATE personnes SET lien = @l, mode_impose = @m WHERE id = @i",
                ("@l", lien), ("@m", impose), ("@i", Id(c, "id")));
            if (u.ExecuteNonQuery() == 0) throw new AdminException("Personne introuvable.");
            return Ok();
        }
        if (chemin == "/api/personne/resume-mode")
        {
            EcrireResume(db, Id(c, "id"), Txt(c, "mode"), Txt(c, "texte"), "correction");
            return Ok();
        }
        if (chemin == "/api/personne/resume-effacer")
        {
            // Le texte part dans les archives : une suppression faite par erreur se rattrape.
            EcrireResume(db, Id(c, "id"), Txt(c, "mode"), "", "supprime");
            return Ok();
        }
        if (chemin == "/api/archive-resume/effacer")
        {
            using var d = Cmd(db, "DELETE FROM resumes_archive WHERE id = @i", ("@i", Id(c, "id")));
            if (d.ExecuteNonQuery() == 0) throw new AdminException("Archive introuvable.");
            return Ok();
        }
        if (chemin == "/api/fournisseur/enregistrer")
        {
            var nom = Texte(c, "nom");
            if (nom.Length == 0) throw new AdminException("Le nom du fournisseur est obligatoire.");
            var type = Texte(c, "type") == "local" ? "local" : "distant";
            if (!double.TryParse(Texte(c, "temperature"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var temperature))
                throw new AdminException("La température doit être un nombre.");
            if (!long.TryParse(Texte(c, "longueur_max"), out var longueur) || longueur < 50 || longueur > 3000)
                throw new AdminException("La longueur maximale doit être entre 50 et 3000.");
            using var up = Cmd(db,
                "INSERT INTO fournisseurs_ia (nom, type, adresse, modele, variable_cle, temperature, longueur_max, reflexion_desactivee, maj) " +
                "VALUES (@n, @t, @a, @m, @v, @te, @lo, @r, @maj) " +
                "ON CONFLICT(nom) DO UPDATE SET type = excluded.type, adresse = excluded.adresse, modele = excluded.modele, " +
                "variable_cle = excluded.variable_cle, temperature = excluded.temperature, longueur_max = excluded.longueur_max, " +
                "reflexion_desactivee = excluded.reflexion_desactivee, maj = excluded.maj",
                ("@n", nom), ("@t", type), ("@a", Texte(c, "adresse")), ("@m", Texte(c, "modele")),
                ("@v", Texte(c, "variable_cle")), ("@te", temperature), ("@lo", longueur),
                ("@r", Texte(c, "reflexion_desactivee") == "true" ? 1 : 0), ("@maj", Maintenant()));
            up.ExecuteNonQuery();
            return Ok();
        }
        if (chemin == "/api/fournisseur/supprimer")
        {
            // Retire seulement le fournisseur. Les clés, les historiques et les dialogues restent en place.
            var nom = Texte(c, "nom");
            using var del = Cmd(db, "DELETE FROM fournisseurs_ia WHERE nom = @n", ("@n", nom));
            if (del.ExecuteNonQuery() == 0) throw new AdminException("Fournisseur introuvable.");
            return Ok();
        }
        if (chemin == "/api/reglage/enregistrer")
        {
            var portee = Texte(c, "portee");
            var cle = Texte(c, "cle");
            if (portee.Length == 0 || cle.Length == 0) throw new AdminException("La portée et la clé sont obligatoires.");
            var brut = Texte(c, "valeur");
            string json;
            try { JsonNode.Parse(brut); json = brut; }                       // déjà du JSON (nombre, true, "texte")
            catch (System.Text.Json.JsonException) { json = JsonValue.Create(brut)!.ToJsonString(); }
            using var up = Cmd(db,
                "INSERT INTO reglages (portee, cle, valeur) VALUES (@p, @c, @v) ON CONFLICT(portee, cle) DO UPDATE SET valeur = excluded.valeur",
                ("@p", portee), ("@c", cle), ("@v", json));
            up.ExecuteNonQuery();
            return Ok();
        }
        if (chemin == "/api/sauvegarde/creer") return CreerSauvegarde(db);
        if (chemin == "/api/fusion/verifier") return new JsonObject { ["ok"] = true, ["message"] = SLBot.Memory.FusionBase.Verifier(Texte(c, "chemin")) };
        if (chemin == "/api/fusion/fusionner") return FusionnerBase(db, Texte(c, "chemin"));
        if (chemin == "/api/deverrouillage/garder")
        {
            if (!SLBot.Memory.ConfigSource.GarderSurCePC())
                throw new AdminException("Relance Slbotia et tape ton mot de passe maître, puis coche l'option.");
            return DeverrouillageLocal();
        }
        if (chemin == "/api/deverrouillage/oublier")
        {
            SLBot.Memory.ConfigSource.OublierCePC(db);
            return DeverrouillageLocal();
        }
        if (chemin == "/api/cles/exporter") return ExporterCles(db, Texte(c, "motDePasse"));
        if (chemin == "/api/cles/importer") return ImporterCles(db, Texte(c, "chemin"), Texte(c, "motDePasse"));
        if (chemin == "/api/fournisseur/tester") return TesterFournisseur(db, Texte(c, "nom"));
        if (chemin == "/api/sauvegarde/tester") return new JsonObject { ["ok"] = true, ["message"] = SLBot.Memory.Sauvegarde.TesterDerniere(db) };
        if (chemin == "/api/personne/note-mode")
        {
            var mode = Txt(c, "mode");
            if (mode is not ("partage" or "normal" or "family" or "intime")) throw new AdminException("Mode inconnu.");
            // Normal et Famille partagent les notes (« partage ») ; seule l'intime reste à part.
            var pour = Id(c, "id");
            Verifier(db, "personnes", pour);
            if (mode == "intime") ExigerProprietaire(db, pour);
            BaseBots.AjouterNoteManuelle(db, pour, Txt(c, "texte"), mode == "intime" ? "intime" : "partage");
            return Ok();
        }
        if (chemin == "/api/note/archiver")
        {
            BaseBots.SetNoteArchivee(db, Id(c, "id"), c?["archivee"] is JsonValue ar && ar.TryGetValue<bool>(out var arb) && arb);
            return Ok();
        }
        if (chemin == "/api/note/verrou")
        {
            BaseBots.SetNoteVerrou(db, Id(c, "id"), c?["verrouillee"] is JsonValue vr && vr.TryGetValue<bool>(out var vrb) && vrb);
            return Ok();
        }
        if (chemin == "/api/personne/resume-auto")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            bool auto = true;
            if (c?["auto"] is JsonValue av && av.TryGetValue<bool>(out var avb)) auto = avb;
            var modeRes = c?["mode"] is JsonValue mv && mv.TryGetValue<string>(out var mvs) ? mvs : "";
            if (modeRes == BaseBots.ModeNormal) modeRes = "";
            if (modeRes is not ("" or "intime")) throw new AdminException("Mode inconnu.");
            if (modeRes == "intime") ExigerProprietaire(db, id);
            BaseBots.SetResumeAuto(db, id, auto, modeRes);
            return Ok();
        }
        if (chemin == "/api/personne/profil-intime")
        {
            // Réservé au propriétaire : refusé pour toute autre fiche.
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            using (var lq = Cmd(db, "SELECT lien FROM personnes WHERE id = @p", ("@p", id)))
                if ((lq.ExecuteScalar() as string) != "proprietaire") throw new AdminException("Ce profil est réservé au propriétaire.");
            BaseBots.EcrireProfilIntime(db, id, Txt(c, "texte"));
            return Ok();
        }
        if (chemin == "/api/personne/resume-famille" || chemin == "/api/personne/resume-normal")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            SetHistoire(db, id, chemin.EndsWith("famille") ? "resume_famille" : "resume_normal", Txt(c, "texte"));
            return Ok();
        }
        if (chemin == "/api/personne/infos")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            SetInfosFixes(db, id, Txt(c, "texte"));
            return Ok();
        }
        if (chemin == "/api/personne/surnom")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            using var s = Cmd(db, "UPDATE personnes SET surnom = @s WHERE id = @p", ("@s", MemoryStore.JoindreSurnoms(Txt(c, "surnom"))), ("@p", id));
            s.ExecuteNonQuery();
            return Ok();
        }
        if (chemin == "/api/personne/archiver")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            var archivee = Vrai(c, "archivee");
            if (!archivee)
            {
                var bot = Scalaire(db, "SELECT bot_id FROM personnes WHERE id = @p", ("@p", id));
                var avatar = Cmd(db, "SELECT avatar_id FROM personnes WHERE id = @p", ("@p", id));
                var av = (string)avatar.ExecuteScalar()!;
                avatar.Dispose();
                if (Scalaire(db, "SELECT COUNT(*) FROM personnes WHERE bot_id = @b AND avatar_id = @a AND archivee = 0", ("@b", bot), ("@a", av)) > 0)
                    throw new AdminException("Une fiche active existe déjà pour cet avatar : rien n'a été restauré.");
            }
            using var u = Cmd(db, "UPDATE personnes SET archivee = @a WHERE id = @p", ("@a", archivee ? 1 : 0), ("@p", id));
            u.ExecuteNonQuery();
            return Ok();
        }
        if (chemin == "/api/personne/effacer")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            if (Scalaire(db, "SELECT archivee FROM personnes WHERE id = @p", ("@p", id)) == 0)
                throw new AdminException("Archive la personne avant de l'effacer définitivement.");
            // L'archive de ses messages part avec elle.
            using (var m = Cmd(db, "DELETE FROM messages WHERE bot_id = (SELECT bot_id FROM personnes WHERE id = @p) " +
                                   "AND avatar_id = (SELECT avatar_id FROM personnes WHERE id = @p)", ("@p", id)))
                m.ExecuteNonQuery();
            using var d = Cmd(db, "DELETE FROM personnes WHERE id = @p", ("@p", id)); // notes, résumé et échanges partent avec elle
            d.ExecuteNonQuery();
            return Ok();
        }
        if (chemin == "/api/note")
        {
            var id = Id(c, "id");
            var pid = Scalaire(db, "SELECT personne_id FROM notes WHERE id = @n", ("@n", id));
            if (pid == 0) throw new AdminException("Note introuvable.");
            if (c?["texte"] is not null)
            {
                var texte = NoteMain(Txt(c, "texte"));
                using var t = Cmd(db, "UPDATE notes SET texte = @t WHERE id = @n", ("@t", texte), ("@n", id));
                t.ExecuteNonQuery();
            }
            if (c?["archivee"] is not null)
            {
                using var a = Cmd(db, "UPDATE notes SET archivee = @a WHERE id = @n", ("@a", Vrai(c, "archivee") ? 1 : 0), ("@n", id));
                a.ExecuteNonQuery();
            }
            Regenerer(db, pid);
            return Ok();
        }
        if (chemin == "/api/fiche")
        {
            var bot = Id(c, "bot");
            var titre = Txt(c, "titre").Trim();
            var texte = Txt(c, "texte").Trim();
            var noms = TextTools.CollapseSpaces(Txt(c, "noms"));
            if (titre.Length == 0 || texte.Length == 0) throw new AdminException("Il faut un titre et un texte.");
            var fid = c?["id"] is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0;
            try
            {
                if (fid > 0)
                {
                    using var u = Cmd(db, "UPDATE fiches SET titre = @t, noms = @n, texte = @x WHERE id = @i AND bot_id = @b",
                        ("@t", titre), ("@n", noms), ("@x", texte), ("@i", fid), ("@b", bot));
                    u.ExecuteNonQuery();
                }
                else
                {
                    using var i = Cmd(db, "INSERT INTO fiches(bot_id, titre, noms, texte) VALUES(@b, @t, @n, @x)",
                        ("@b", bot), ("@t", titre), ("@n", noms), ("@x", texte));
                    i.ExecuteNonQuery();
                }
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new AdminException("Une fiche porte déjà ce titre pour ce bot.");
            }
            return Ok();
        }
        if (chemin == "/api/fiche/supprimer")
        {
            using var d = Cmd(db, "DELETE FROM fiches WHERE id = @i", ("@i", Id(c, "id")));
            d.ExecuteNonQuery();
            return Ok();
        }
        if (chemin == "/api/role/nouveau")
        {
            var bot = Id(c, "bot");
            var persona = Txt(c, "persona").Trim();
            if (persona.Length == 0) throw new AdminException("Le persona ne peut pas être vide.");
            var nom = TextTools.CollapseSpaces(Txt(c, "nom"));
            var activer = !(c?["activer"] is JsonValue av && av.TryGetValue<bool>(out var ab) && !ab);
            var id = CreerVersionRole(db, bot, nom.Length > 0 ? nom : "manuel", persona, activer, Txt(c, "noms"),
                Txt(c, "noyau").Trim(), Txt(c, "profil_normal").Trim(), Txt(c, "profil_family").Trim());
            return new JsonObject { ["ok"] = true, ["id"] = id };
        }
        if (chemin == "/api/role/desactiver")
        {
            DesactiverRole(db, Id(c, "bot"), Id(c, "id"));
            return Ok();
        }
        if (chemin == "/api/role/activer")
        {
            if (!ActiverRole(db, Id(c, "bot"), Id(c, "id"))) throw new AdminException("Version introuvable pour ce bot.");
            return Ok();
        }
        // ----- personnes
        if (chemin == "/api/personne/nouvelle")
        {
            var bot = Id(c, "bot");
            var avatar = Txt(c, "avatar").Trim();
            if (avatar.Length == 0) throw new AdminException("Il faut l'identifiant de l'avatar (UUID).");
            if (Scalaire(db, "SELECT COUNT(*) FROM personnes WHERE bot_id = @b AND avatar_id = @a AND archivee = 0", ("@b", bot), ("@a", avatar)) > 0)
                throw new AdminException("Cette personne existe déjà pour ce bot.");
            var maintenant = Maintenant();
            using (var ins = Cmd(db,
                       "INSERT INTO personnes(bot_id, avatar_id, nom_compte, nom_affiche, surnom, premiere_vue, derniere_vue) VALUES(@b, @a, @u, @d, @s, @n, @n)",
                       ("@b", bot), ("@a", avatar), ("@u", Txt(c, "compte").Trim()), ("@d", Txt(c, "affiche").Trim()),
                       ("@s", MemoryStore.JoindreSurnoms(Txt(c, "surnom"))), ("@n", maintenant)))
                ins.ExecuteNonQuery();
            return new JsonObject { ["ok"] = true, ["id"] = Scalaire(db, "SELECT last_insert_rowid()") };
        }
        if (chemin == "/api/personne/modifier")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            using var m = Cmd(db, "UPDATE personnes SET nom_compte = @u, nom_affiche = @d, surnom = @s WHERE id = @p",
                ("@u", Txt(c, "compte").Trim()), ("@d", Txt(c, "affiche").Trim()), ("@s", MemoryStore.JoindreSurnoms(Txt(c, "surnom"))), ("@p", id));
            m.ExecuteNonQuery();
            return Ok();
        }

        // ----- notes
        if (chemin == "/api/note/nouvelle")
        {
            var pid = Id(c, "personne");
            Verifier(db, "personnes", pid);
            AjouterNoteManuelle(db, pid, Txt(c, "texte"), ModePartage);
            return Ok();
        }
        if (chemin == "/api/note/effacer")
        {
            var id = Id(c, "id");
            var pid = Scalaire(db, "SELECT personne_id FROM notes WHERE id = @n", ("@n", id));
            if (pid == 0) throw new AdminException("Note introuvable.");
            using (var d = Cmd(db, "DELETE FROM notes WHERE id = @n", ("@n", id))) d.ExecuteNonQuery();
            Regenerer(db, pid);
            return Ok();
        }

        // ----- échanges
        if (chemin == "/api/echange/effacer")
        {
            using var d = Cmd(db, "DELETE FROM echanges WHERE id = @e", ("@e", Id(c, "id")));
            d.ExecuteNonQuery();
            return Ok();
        }

        // ----- rôles
        if (chemin == "/api/role/modifier")
        {
            var id = Id(c, "id");
            var persona = Txt(c, "persona").Trim();
            if (persona.Length == 0) throw new AdminException("Le persona ne peut pas être vide.");
            using var m = Cmd(db, "UPDATE roles SET nom = @n, persona = @t, noms = @nm, noyau = @ny, profil_normal = @pn, profil_family = @pf WHERE id = @i",
                ("@n", TextTools.CollapseSpaces(Txt(c, "nom")) is var nm && nm.Length > 0 ? nm : "manuel"), ("@t", persona),
                ("@nm", Txt(c, "noms")), ("@ny", Txt(c, "noyau").Trim()), ("@pn", Txt(c, "profil_normal").Trim()),
                ("@pf", Txt(c, "profil_family").Trim()), ("@i", id));
            if (m.ExecuteNonQuery() == 0) throw new AdminException("Version introuvable.");
            return Ok();
        }
        if (chemin == "/api/role/supprimer")
        {
            var id = Id(c, "id");
            if (Scalaire(db, "SELECT actif FROM roles WHERE id = @i", ("@i", id)) == 1)
                throw new AdminException("Ce rôle est le rôle actif. Active une autre version avant de le supprimer.");
            using (var n = Cmd(db, "UPDATE notes SET role_id = NULL WHERE role_id = @i", ("@i", id))) n.ExecuteNonQuery();
            using (var e = Cmd(db, "UPDATE echanges SET role_id = NULL WHERE role_id = @i", ("@i", id))) e.ExecuteNonQuery();
            using var d = Cmd(db, "DELETE FROM roles WHERE id = @i", ("@i", id));
            d.ExecuteNonQuery();
            return Ok();
        }
        throw new AdminException("Action inconnue.");
    }

    // ------------------------------------------------------------ lectures

    /// <summary>
    /// Archive brute au format du chat SL : « [aaaa/mm/jj hh:mm] Nom: message », un message par ligne.
    /// Une personne (?personne=) ou tout un bot (?bot=). Locaux et IM, reçus et réponses du bot.
    /// </summary>
    private static string Dialogues(SqliteConnection db, NameValueCollection q)
    {
        // Filtre facultatif par canal : « local » ou « IM ». Sans filtre : les deux.
        var canal = q["canal"] is "local" or "IM" ? q["canal"]! : "";
        var clause = canal.Length > 0 ? " AND m.canal = @c" : "";
        string sql;
        (string, object?) filtre;
        if (!string.IsNullOrEmpty(q["personne"]))
        {
            sql = "SELECT m.cree_le, m.nom, m.texte FROM messages m WHERE m.bot_id = (SELECT bot_id FROM personnes WHERE id = @f) " +
                  "AND m.avatar_id = (SELECT avatar_id FROM personnes WHERE id = @f)" + clause + " ORDER BY m.id";
            filtre = ("@f", Entier(q["personne"]));
        }
        else
        {
            sql = "SELECT m.cree_le, m.nom, m.texte FROM messages m WHERE m.bot_id = @f" + clause + " ORDER BY m.id";
            filtre = ("@f", EntierBot(q["bot"]));
        }
        var sb = new StringBuilder();
        using var c = canal.Length > 0 ? Cmd(db, sql, filtre, ("@c", canal)) : Cmd(db, sql, filtre);
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            var quand = DateTime.TryParse(r.GetString(0), System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var d)
                ? d.ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : r.GetString(0);
            sb.Append('[').Append(quand).Append("] ").Append(r.GetString(1)).Append(": ").Append(Une(r.GetString(2))).Append('\n');
        }
        return sb.Length == 0 ? "Aucun message enregistré.\n" : sb.ToString();
    }

    /// <summary>Un message sur une seule ligne.</summary>
    private static string Une(string texte) => texte.Replace("\r\n", " / ").Replace('\n', ' ').Replace('\r', ' ');

    private static JsonNode Bots(SqliteConnection db)
    {
        var a = new JsonArray();
        using var c = Cmd(db, "SELECT id, nom FROM bots ORDER BY nom");
        using var r = c.ExecuteReader();
        while (r.Read()) a.Add(new JsonObject { ["id"] = r.GetInt64(0), ["nom"] = r.GetString(1) });
        return a;
    }

    /// <summary>Liste paginée des personnes : tri alphabétique (défaut) ou par dernière conversation, recherche, 25 par page.</summary>
    private static JsonNode Personnes(SqliteConnection db, long bot, string q, bool archives, string tri, string? pageTxt, string? tailleTxt)
    {
        long page = long.TryParse(pageTxt, out var p0) && p0 > 0 ? p0 : 1;
        long taille = long.TryParse(tailleTxt, out var t0) && t0 > 0 ? Math.Min(t0, 100) : 25;
        const string filtres = "p.bot_id = @b AND p.archivee = @a AND (@q = '' " +
            "OR lower(p.nom_compte) LIKE '%' || lower(@q) || '%' OR lower(p.nom_affiche) LIKE '%' || lower(@q) || '%' " +
            "OR lower(p.surnom) LIKE '%' || lower(@q) || '%')";
        var parametres = new (string nom, object? valeur)[] { ("@b", bot), ("@a", archives ? 1 : 0), ("@q", q.Trim()) };

        long total;
        using (var n = Cmd(db, "SELECT COUNT(*) FROM personnes p WHERE " + filtres, parametres))
            total = Convert.ToInt64(n.ExecuteScalar());
        long pages = Math.Max(1, (total + taille - 1) / taille);
        if (page > pages) page = pages;

        string ordre = tri == "recent"
            ? "p.derniere_vue DESC, p.id DESC"
            : "COALESCE(NULLIF(p.nom_affiche, ''), p.nom_compte) COLLATE NOCASE, p.id";
        var a = new JsonArray();
        using var c = Cmd(db,
            "SELECT p.id, p.avatar_id, p.nom_compte, p.nom_affiche, p.surnom, p.derniere_vue, p.conversations, " +
            "(SELECT COUNT(*) FROM notes n WHERE n.personne_id = p.id AND n.archivee = 0) " +
            "FROM personnes p WHERE " + filtres + " ORDER BY " + ordre + " LIMIT @l OFFSET @o",
            parametres.Concat(new (string nom, object? valeur)[] { ("@l", taille), ("@o", (page - 1) * taille) }).ToArray());
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            a.Add(new JsonObject
            {
                ["id"] = r.GetInt64(0),
                ["avatar"] = r.GetString(1),
                ["compte"] = r.GetString(2),
                ["affiche"] = r.GetString(3),
                ["surnom"] = r.GetString(4),
                ["derniere_vue"] = r.GetString(5),
                ["conversations"] = r.GetInt64(6),
                ["notes"] = r.GetInt64(7),
            });
        }
        return new JsonObject { ["total"] = total, ["page"] = page, ["pages"] = pages, ["personnes"] = a };
    }

    /// <summary>Fiche d'une personne. complet : avec ses notes et ses derniers échanges (export) ; la page les lit par pages, à part.</summary>
    private static JsonObject Personne(SqliteConnection db, long id, bool complet)
    {
        JsonObject o;
        using (var c = Cmd(db, "SELECT avatar_id, nom_compte, nom_affiche, surnom, conversations, premiere_vue, derniere_vue, archivee " +
                               "FROM personnes WHERE id = @p", ("@p", id)))
        using (var r = c.ExecuteReader())
        {
            if (!r.Read()) throw new AdminException("Personne introuvable.");
            o = new JsonObject
            {
                ["id"] = id,
                ["avatar"] = r.GetString(0),
                ["compte"] = r.GetString(1),
                ["affiche"] = r.GetString(2),
                ["surnom"] = r.GetString(3),
                ["conversations"] = r.GetInt64(4),
                ["premiere_vue"] = r.GetString(5),
                ["derniere_vue"] = r.GetString(6),
                ["archivee"] = r.GetInt64(7) == 1,
            };
        }
        using (var rs = Cmd(db, "SELECT texte FROM resumes WHERE personne_id = @p", ("@p", id)))
            o["resume"] = rs.ExecuteScalar() as string ?? "";
        using (var fx = Cmd(db, "SELECT infos_fixes FROM personnes WHERE id = @p", ("@p", id)))
            o["infos_fixes"] = fx.ExecuteScalar() as string ?? "";
        using (var hf = Cmd(db, "SELECT resume_famille FROM personnes WHERE id = @p", ("@p", id)))
            o["resume_famille"] = hf.ExecuteScalar() as string ?? "";
        using (var hn = Cmd(db, "SELECT resume_normal FROM personnes WHERE id = @p", ("@p", id)))
            o["resume_normal"] = hn.ExecuteScalar() as string ?? "";
        // Lien et mode imposé : sans eux la fiche revient toujours à « Autre » et « Normal », même après enregistrement.
        using (var ln = Cmd(db, "SELECT lien FROM personnes WHERE id = @p", ("@p", id)))
            o["lien"] = ln.ExecuteScalar() as string ?? "autre";
        using (var mi = Cmd(db, "SELECT mode_impose FROM personnes WHERE id = @p", ("@p", id)))
            o["mode_impose"] = mi.ExecuteScalar() as string ?? "";
        o["resume_auto"] = BaseBots.ResumeComplet(db, id).Auto;
        using (var lq = Cmd(db, "SELECT lien FROM personnes WHERE id = @p", ("@p", id)))
            o["profil_intime"] = (lq.ExecuteScalar() as string) == "proprietaire" ? BaseBots.ProfilIntime(db, id) : "";
        if (!complet) return o;
        var notes = new JsonArray();
        bool estProprietaire;
        using (var lp = Cmd(db, "SELECT lien FROM personnes WHERE id = @p", ("@p", id)))
            estProprietaire = (lp.ExecuteScalar() as string) == "proprietaire";
        using (var c = Cmd(db, "SELECT id, texte, origine, archivee, cree_le, mode FROM notes WHERE personne_id = @p ORDER BY id", ("@p", id)))
        using (var r = c.ExecuteReader())
            while (r.Read())
            {
                if (r.GetString(5) == "intime" && !estProprietaire) continue; // notes intime : fiche du propriétaire seulement
                notes.Add(new JsonObject { ["id"] = r.GetInt64(0), ["texte"] = r.GetString(1), ["origine"] = r.GetString(2), ["archivee"] = r.GetInt64(3) == 1, ["cree_le"] = r.GetString(4), ["mode"] = r.GetString(5) });
            }
        o["notes"] = notes;

        var echanges = new JsonArray();
        using (var c = Cmd(db, "SELECT id, canal, texte_recu, texte_repondu, resume, cree_le, mode FROM echanges WHERE personne_id = @p ORDER BY id DESC LIMIT 50", ("@p", id)))
        using (var r = c.ExecuteReader())
            while (r.Read()) echanges.Add(UnEchange(r));
        o["echanges"] = echanges;
        return o;
    }

    private static JsonNode Fiches(SqliteConnection db, long bot)
    {
        var a = new JsonArray();
        using var c = Cmd(db, "SELECT id, titre, noms, texte FROM fiches WHERE bot_id = @b ORDER BY titre", ("@b", bot));
        using var r = c.ExecuteReader();
        while (r.Read()) a.Add(new JsonObject { ["id"] = r.GetInt64(0), ["titre"] = r.GetString(1), ["noms"] = r.GetString(2), ["texte"] = r.GetString(3) });
        return a;
    }

    /// <summary>Fournisseurs d'IA, lecture seule. Aucune clé n'est renvoyée : seulement si une clé est enregistrée.</summary>
    private static JsonNode FournisseursIa(SqliteConnection db)
    {
        SLBot.Memory.ConfigBase.Structure(db);
        var a = new JsonArray();
        using var c = Cmd(db, """
            SELECT f.nom, f.type, f.adresse, f.modele, f.temperature, f.longueur_max, f.reflexion_desactivee,
                   EXISTS(SELECT 1 FROM secrets s
                          WHERE s.nom = 'cle:' || CASE WHEN upper(f.variable_cle) LIKE 'GEMINI%' THEN 'gemini' ELSE f.variable_cle END) AS cle_ok
            FROM fournisseurs_ia f ORDER BY f.nom
            """);
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            a.Add(new JsonObject
            {
                ["nom"] = r.GetString(0),
                ["type"] = r.GetString(1),
                ["adresse"] = r.GetString(2),
                ["modele"] = r.GetString(3),
                ["temperature"] = r.GetDouble(4),
                ["longueur_max"] = r.GetInt64(5),
                ["reflexion_desactivee"] = r.GetInt64(6) == 1,
                ["cle_enregistree"] = r.GetInt64(7) == 1,
            });
        }
        return a;
    }

    /// <summary>Réglages stockés dans la base (communs, intime, par bot), lecture seule. Aucun secret ici.</summary>
    private static JsonNode ReglagesBase(SqliteConnection db)
    {
        SLBot.Memory.ConfigBase.Structure(db);
        var a = new JsonArray();
        using var c = Cmd(db, "SELECT portee, cle, valeur FROM reglages ORDER BY portee, cle");
        using var r = c.ExecuteReader();
        while (r.Read())
            a.Add(new JsonObject { ["portee"] = r.GetString(0), ["cle"] = r.GetString(1), ["valeur"] = r.GetString(2) });
        return a;
    }

    /// <summary>Comptes Second Life des bots, lecture seule. Le mot de passe n'est jamais renvoyé : seulement s'il est enregistré.</summary>
    private static JsonNode ComptesBots(SqliteConnection db)
    {
        SLBot.Memory.ConfigBase.Structure(db);
        var a = new JsonArray();
        using var c = Cmd(db, """
            SELECT cb.bot, cb.compte,
                   EXISTS(SELECT 1 FROM secrets s WHERE s.nom = 'mdp:' || cb.bot) AS mdp_ok
            FROM comptes_bots cb ORDER BY cb.bot
            """);
        using var r = c.ExecuteReader();
        while (r.Read())
            a.Add(new JsonObject { ["bot"] = r.GetString(0), ["compte"] = r.GetString(1), ["mot_de_passe_enregistre"] = r.GetInt64(2) == 1 });
        return a;
    }

    /// <summary>Dossier racine du projet (défini au démarrage de la page admin).</summary>
    private static string _racine = "";

    /// <summary>Journal des sauvegardes, page par page, de la plus récente à la plus ancienne.</summary>
    private static JsonObject Sauvegardes(SqliteConnection db, string? page)
    {
        SLBot.Memory.ConfigBase.Structure(db);
        return UnePage(db, "fait_le, taille, resume, reussie, type", "sauvegardes", "supprimee = 0", new(), page, SauvegardesParPage, "sauvegardes", r => new JsonObject
        {
            ["fait_le"] = r.GetString(0), ["taille"] = r.GetInt64(1), ["resume"] = r.GetString(2), ["reussie"] = r.GetInt64(3) == 1, ["type"] = r.GetString(4),
        });
    }

    /// <summary>Sauvegarde manuelle : même module que la sauvegarde automatique.</summary>
    private static JsonNode CreerSauvegarde(SqliteConnection db)
    {
        try
        {
            var resultat = SLBot.Memory.Sauvegarde.Creer(db, SLBot.Memory.Sauvegarde.DossierChoisi(db, _racine), "manuelle");
            if (resultat.Ok)
            {
                try { SLBot.Memory.Sauvegarde.Conserver(db); }
                catch (Exception ex) { Log.Error("Conservation des sauvegardes : " + ex.Message, ex); }
            }
            return new JsonObject { ["ok"] = resultat.Ok, ["message"] = resultat.Message };
        }
        catch (Exception ex)
        {
            Log.Error("Sauvegarde manuelle : " + ex.Message, ex);
            return new JsonObject { ["ok"] = false, ["message"] = "Échec de la sauvegarde : " + ex.GetType().Name + " : " + ex.Message + " (détail dans logs\\base)" };
        }
    }

    /// <summary>Fusion d'une sauvegarde complète : sauvegarde préalable, doublons ignorés, conflits signalés.</summary>
    private static JsonNode FusionnerBase(SqliteConnection db, string chemin)
    {
        try
        {
            var r = SLBot.Memory.FusionBase.Fusionner(db, chemin, SLBot.Memory.Sauvegarde.DossierChoisi(db, _racine));
            return new JsonObject { ["ok"] = r.Ok, ["message"] = r.Message };
        }
        catch (Exception ex)
        {
            Log.Error("Fusion : " + ex.Message, ex);
            return new JsonObject { ["ok"] = false, ["message"] = "Échec de la fusion : " + ex.GetType().Name + " : " + ex.Message + " (détail dans logs\\base)." };
        }
    }

    /// <summary>« Ne plus demander sur ce PC » : état seulement, jamais de clé.</summary>
    private static JsonObject DeverrouillageLocal()
    {
        var (actif, expire, activable) = SLBot.Memory.ConfigSource.EtatPC();
        return new JsonObject
        {
            ["disponible"] = SLBot.Memory.DeverrouillagePC.Disponible, ["actif"] = actif, ["activable"] = activable,
            ["expire"] = expire?.ToLocalTime().ToString("dd/MM/yyyy"), ["jours"] = SLBot.Memory.DeverrouillagePC.Jours,
        };
    }

    /// <summary>Export chiffré des clés : le mot de passe maître est redemandé ; rien n'est renvoyé en clair.</summary>
    private static JsonNode ExporterCles(SqliteConnection db, string motDePasse)
    {
        try
        {
            var r = SLBot.Memory.ExportCles.Exporter(db, motDePasse, SLBot.Memory.Sauvegarde.DossierChoisi(db, _racine));
            return new JsonObject { ["ok"] = r.Ok, ["message"] = r.Message };
        }
        catch (Exception ex)
        {
            Log.Error("Export des clés : " + ex.GetType().Name, ex);
            return new JsonObject { ["ok"] = false, ["message"] = "Échec de l'export : " + ex.GetType().Name + " : " + ex.Message };
        }
    }

    /// <summary>Import d'un export chiffré : sauvegarde préalable, aucune clé existante remplacée.</summary>
    private static JsonNode ImporterCles(SqliteConnection db, string chemin, string motDePasse)
    {
        try
        {
            var r = SLBot.Memory.ExportCles.Importer(db, chemin, motDePasse, SLBot.Memory.Sauvegarde.DossierChoisi(db, _racine));
            return new JsonObject { ["ok"] = r.Ok, ["message"] = r.Message };
        }
        catch (Exception ex)
        {
            Log.Error("Import des clés : " + ex.GetType().Name, ex);
            return new JsonObject { ["ok"] = false, ["message"] = "Échec de l'import : " + ex.GetType().Name + " : " + ex.Message + ". Rien n'a été remplacé." };
        }
    }

    /// <summary>Test de connexion : seulement une lecture de la liste des modèles. Aucun historique ni donnée personnelle n'est envoyé.</summary>
    private static JsonNode TesterFournisseur(SqliteConnection db, string nom)
    {
        SLBot.Memory.ConfigBase.Structure(db);
        string type, adresse, variable;
        using (var c = Cmd(db, "SELECT type, adresse, variable_cle FROM fournisseurs_ia WHERE nom = @n", ("@n", nom)))
        using (var r = c.ExecuteReader())
        {
            if (!r.Read()) throw new AdminException("Fournisseur introuvable.");
            type = r.GetString(0);
            adresse = r.GetString(1).Trim();
            variable = r.GetString(2);
        }
        if (adresse.Length == 0)
            return new JsonObject { ["ok"] = false, ["message"] = "Adresse vide : renseigne l'adresse puis enregistre." };

        var url = adresse.TrimEnd('/');
        var locale = type == "local";
        using var requete = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, locale ? url + "/api/tags" : url + "/models");
        if (!locale)
        {
            var cle = SLBot.Memory.ConfigSource.LireSecret(SLBot.Memory.ConfigBase.NomSecretCle(variable));
            if (string.IsNullOrEmpty(cle))
                return new JsonObject { ["ok"] = false, ["message"] = "Aucune clé enregistrée pour ce fournisseur, ou le mot de passe maître n'a pas été donné au démarrage de cette page." };
            requete.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cle);
        }
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var rep = http.Send(requete);
            var code = (int)rep.StatusCode;
            return rep.IsSuccessStatusCode
                ? new JsonObject { ["ok"] = true, ["message"] = $"Connexion réussie (réponse {code})." }
                : new JsonObject { ["ok"] = false, ["message"] = $"Le serveur répond l'erreur {code} ({rep.ReasonPhrase})." };
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            return new JsonObject { ["ok"] = false, ["message"] = "Connexion impossible : " + ex.Message };
        }
    }

    private static JsonNode Roles(SqliteConnection db, long bot)
    {
        var a = new JsonArray();
        using var c = Cmd(db, "SELECT id, nom, version, actif, cree_le, persona, noms, noyau, profil_normal, profil_family FROM roles WHERE bot_id = @b ORDER BY version DESC", ("@b", bot));
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            a.Add(new JsonObject
            {
                ["id"] = r.GetInt64(0), ["nom"] = r.GetString(1), ["version"] = r.GetInt64(2),
                ["actif"] = r.GetInt64(3) == 1, ["cree_le"] = r.GetString(4), ["persona"] = r.GetString(5),
                ["noms"] = r.GetString(6), ["noyau"] = r.GetString(7), ["profil_normal"] = r.GetString(8), ["profil_family"] = r.GetString(9),
            });
        }
        return a;
    }
}
