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
/// Lancée par « Admin-base.bat » (SLBot.exe --admin), depuis la racine du projet.
/// </summary>
public static class AdminBase
{
    private const int PortParDefaut = 8766;

    public static async Task<int> RunAsync(string racine, CancellationToken ct)
    {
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
        ecouteur.Start();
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

    private static int LirePort(string racine)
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
        catch (AdminException ex)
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
            : throw new AdminException("Aucun bot choisi. Vérifie que le dossier « bots » contient ton bot (par exemple Motoh), puis relance Admin-base.bat.");

    private static long Id(JsonNode? c, string k) =>
        c?[k] is JsonValue v && v.TryGetValue<long>(out var l) && l > 0 ? l : throw new AdminException("Identifiant manquant.");

    private static string Txt(JsonNode? c, string k) =>
        c?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static bool Vrai(JsonNode? c, string k) =>
        c?[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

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

    private static JsonNode Api(SqliteConnection db, string metode, string chemin, NameValueCollection q, JsonNode? c)
    {
        // ----- lectures
        if (metode == "GET" && chemin == "/api/bots") return Bots(db);
        if (metode == "GET" && chemin == "/api/personnes")
            return Personnes(db, EntierBot(q["bot"]), q["q"] ?? "", q["archives"] == "1");
        if (metode == "GET" && (chemin == "/api/personne" || chemin == "/api/personne/export"))
            return Personne(db, Entier(q["id"]));
        if (metode == "GET" && chemin == "/api/fiches") return Fiches(db, EntierBot(q["bot"]));
        if (metode == "GET" && chemin == "/api/roles") return Roles(db, EntierBot(q["bot"]));

        // ----- écritures
        if (metode != "POST") throw new AdminException("Action inconnue.");

        if (chemin == "/api/personne/resume")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            ResumeManuel(db, id, Txt(c, "texte"));
            return Ok();
        }
        if (chemin == "/api/personne/surnom")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            using var s = Cmd(db, "UPDATE personnes SET surnom = @s WHERE id = @p", ("@s", TextTools.CollapseSpaces(Txt(c, "surnom"))), ("@p", id));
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
                var texte = Nettoyer(Txt(c, "texte"));
                if (texte.Length == 0) throw new AdminException("La note ne peut pas être vide.");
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
            var id = CreerVersionRole(db, bot, nom.Length > 0 ? nom : "manuel", persona, activer, Txt(c, "noms"), Txt(c, "mots"));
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
                       ("@s", TextTools.CollapseSpaces(Txt(c, "surnom"))), ("@n", maintenant)))
                ins.ExecuteNonQuery();
            return new JsonObject { ["ok"] = true, ["id"] = Scalaire(db, "SELECT last_insert_rowid()") };
        }
        if (chemin == "/api/personne/modifier")
        {
            var id = Id(c, "id");
            Verifier(db, "personnes", id);
            using var m = Cmd(db, "UPDATE personnes SET nom_compte = @u, nom_affiche = @d, surnom = @s WHERE id = @p",
                ("@u", Txt(c, "compte").Trim()), ("@d", Txt(c, "affiche").Trim()), ("@s", TextTools.CollapseSpaces(Txt(c, "surnom"))), ("@p", id));
            m.ExecuteNonQuery();
            return Ok();
        }

        // ----- notes
        if (chemin == "/api/note/nouvelle")
        {
            var pid = Id(c, "personne");
            Verifier(db, "personnes", pid);
            var texte = Nettoyer(Txt(c, "texte"));
            if (texte.Length == 0) throw new AdminException("La note ne peut pas être vide.");
            AjouterNote(db, pid, texte, "proprietaire", null, DateTime.Now);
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
            using var m = Cmd(db, "UPDATE roles SET nom = @n, persona = @t, noms = @nm, mots_intimes = @mi WHERE id = @i",
                ("@n", TextTools.CollapseSpaces(Txt(c, "nom")) is var nm && nm.Length > 0 ? nm : "manuel"), ("@t", persona),
                ("@nm", Txt(c, "noms")), ("@mi", Txt(c, "mots")), ("@i", id));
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

    private static JsonNode Personnes(SqliteConnection db, long bot, string q, bool archives)
    {
        var a = new JsonArray();
        using var c = Cmd(db,
            "SELECT p.id, p.avatar_id, p.nom_compte, p.nom_affiche, p.surnom, p.derniere_vue, p.conversations, " +
            "(SELECT COUNT(*) FROM notes n WHERE n.personne_id = p.id AND n.archivee = 0) " +
            "FROM personnes p WHERE p.bot_id = @b AND p.archivee = @a AND (@q = '' " +
            "OR lower(p.nom_compte) LIKE '%' || lower(@q) || '%' OR lower(p.nom_affiche) LIKE '%' || lower(@q) || '%' " +
            "OR lower(p.surnom) LIKE '%' || lower(@q) || '%') ORDER BY p.derniere_vue DESC LIMIT 500",
            ("@b", bot), ("@a", archives ? 1 : 0), ("@q", q.Trim()));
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
        return a;
    }

    private static JsonObject Personne(SqliteConnection db, long id)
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
        using (var rs = Cmd(db, "SELECT texte, manuel FROM resumes WHERE personne_id = @p", ("@p", id)))
        using (var r = rs.ExecuteReader())
        {
            if (r.Read()) { o["resume"] = r.GetString(0); o["resume_manuel"] = r.GetInt64(1) == 1; }
            else { o["resume"] = ""; o["resume_manuel"] = false; }
        }
        var notes = new JsonArray();
        using (var c = Cmd(db, "SELECT id, texte, origine, archivee, cree_le FROM notes WHERE personne_id = @p ORDER BY id", ("@p", id)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                notes.Add(new JsonObject { ["id"] = r.GetInt64(0), ["texte"] = r.GetString(1), ["origine"] = r.GetString(2), ["archivee"] = r.GetInt64(3) == 1, ["cree_le"] = r.GetString(4) });
        o["notes"] = notes;

        var echanges = new JsonArray();
        using (var c = Cmd(db, "SELECT id, canal, texte_recu, texte_repondu, resume, cree_le FROM echanges WHERE personne_id = @p ORDER BY id DESC LIMIT 50", ("@p", id)))
        using (var r = c.ExecuteReader())
            while (r.Read())
                echanges.Add(new JsonObject { ["id"] = r.GetInt64(0), ["canal"] = r.GetString(1), ["recu"] = r.GetString(2), ["repondu"] = r.GetString(3), ["resume"] = r.GetString(4), ["cree_le"] = r.GetString(5) });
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

    private static JsonNode Roles(SqliteConnection db, long bot)
    {
        var a = new JsonArray();
        using var c = Cmd(db, "SELECT id, nom, version, actif, cree_le, persona, noms, mots_intimes FROM roles WHERE bot_id = @b ORDER BY version DESC", ("@b", bot));
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            a.Add(new JsonObject
            {
                ["id"] = r.GetInt64(0), ["nom"] = r.GetString(1), ["version"] = r.GetInt64(2),
                ["actif"] = r.GetInt64(3) == 1, ["cree_le"] = r.GetString(4), ["persona"] = r.GetString(5),
                ["noms"] = r.GetString(6), ["mots"] = r.GetString(7),
            });
        }
        return a;
    }
}
