using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SLBot.Config;

namespace SLBot.Panel;

/// <summary>
/// Page de connexion locale, écoute sur 127.0.0.1 uniquement.
/// Liste les bots de bots/bots.toml, ajoute un bot, et lance ou arrête chaque bot
/// dans son propre processus SLBot : si un bot plante, les autres continuent.
/// </summary>
public sealed class BotPanel
{
    private const string FichierBots = "bots.toml";
    private static readonly UTF8Encoding Utf8SansBom = new(false);
    private static readonly Regex NomDossier = new(@"^[A-Za-z0-9_-]{1,32}$");
    private static readonly Regex NomSl = new(@"^[A-Za-z]+([ .][A-Za-z]+)?$");
    private static readonly Regex Section = new(@"^\s*\[([A-Za-z0-9_-]+)\]\s*$", RegexOptions.Multiline);

    private readonly string _dossierBots;
    private readonly int _port;
    private readonly Dictionary<string, Process> _processus = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _codesFin = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _verrou = new();

    private string Origine => $"http://127.0.0.1:{_port}";

    private BotPanel(string dossierBots, int port)
    {
        _dossierBots = dossierBots;
        _port = port;
    }

    /// <summary>Arguments : [--dossier-bots chemin] [--port 8765]</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var dossier = Path.GetFullPath("bots");
        var port = 8765;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dossier-bots" && i + 1 < args.Length)
                dossier = Path.GetFullPath(args[++i]);
            else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[++i], out var p))
                port = p;
        }
        if (port < 1024 || port > 65535)
        {
            Console.WriteLine("Port invalide (entre 1024 et 65535).");
            return 1;
        }
        Directory.CreateDirectory(dossier);
        return await new BotPanel(dossier, port).ExecuterAsync();
    }

    private async Task<int> ExecuterAsync()
    {
        using var ecouteur = new HttpListener();
        var prefixe = $"http://127.0.0.1:{_port}/";
        ecouteur.Prefixes.Add(prefixe);
        try
        {
            ecouteur.Start();
        }
        catch (HttpListenerException ex)
        {
            Console.WriteLine($"Impossible d'ouvrir {prefixe} : {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Page de connexion des bots : {prefixe}");
        Console.WriteLine("Ctrl+C ferme la page et déconnecte tous les bots.");

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await ecouteur.GetContextAsync().WaitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                _ = Task.Run(() => TraiterAsync(ctx));
            }
        }
        finally
        {
            ecouteur.Stop();
            ArreterTous();
        }
        return 0;
    }

    private async Task TraiterAsync(HttpListenerContext ctx)
    {
        try
        {
            var req = ctx.Request;
            var chemin = req.Url?.AbsolutePath ?? "/";

            // Protection contre une page étrangère qui enverrait un formulaire vers ce panneau.
            if (req.HttpMethod == "POST" && req.Headers["Origin"] is string origine && origine != Origine)
            {
                await Envoyer(ctx, 403, "text/plain; charset=utf-8", "Origine refusée.");
                return;
            }

            switch (req.HttpMethod, chemin)
            {
                case ("GET", "/"):
                    await Envoyer(ctx, 200, "text/html; charset=utf-8", Page(req.QueryString["msg"]));
                    break;
                case ("GET", "/img/fond-connexion.png"):
                case ("GET", "/img/icone-bot.png"):
                case ("GET", "/img/bienvenue.png"):
                    await EnvoyerImage(ctx, chemin);
                    break;
                case ("GET", "/etat"):
                    await Envoyer(ctx, 200, "application/json; charset=utf-8", Etat());
                    break;
                case ("POST", "/ajouter"):
                    Rediriger(ctx, Ajouter(await LireFormAsync(req)));
                    break;
                case ("POST", "/connecter"):
                    Rediriger(ctx, Connecter(Valeur(await LireFormAsync(req), "bot")));
                    break;
                case ("POST", "/deconnecter"):
                    Rediriger(ctx, Deconnecter(Valeur(await LireFormAsync(req), "bot")));
                    break;
                case ("POST", "/ia-actif"):
                {
                    var f = await LireFormAsync(req);
                    Rediriger(ctx, ChangerIaActive(Valeur(f, "bot"), Valeur(f, "actif") == "oui"));
                    break;
                }
                case ("POST", "/ia"):
                {
                    var f = await LireFormAsync(req);
                    Rediriger(ctx, ChangerIa(Valeur(f, "bot"), Valeur(f, "choix")));
                    break;
                }
                default:
                    await Envoyer(ctx, 404, "text/plain; charset=utf-8", "Introuvable.");
                    break;
            }
        }
        catch (Exception ex)
        {
            try
            {
                await Envoyer(ctx, 500, "text/plain; charset=utf-8", "Erreur du panneau : " + ex.Message);
            }
            catch
            {
                // la réponse était déjà partie
            }
        }
    }

    // ---------- Actions ----------

    private string Ajouter(Dictionary<string, string> f)
    {
        var dossier = Valeur(f, "dossier").Trim();
        var nomSl = Valeur(f, "nom_sl").Trim();
        var motDePasse = Valeur(f, "mot_de_passe");

        if (!NomDossier.IsMatch(dossier))
            return "Nom du bot : lettres sans accents, chiffres, tirets ou soulignés (32 caractères au plus).";
        if (!NomSl.IsMatch(nomSl))
            return "Compte SL : « prenom » ou « prenom.nom » (lettres sans accents, ex. azazel.resident).";
        if (motDePasse.Length == 0 || motDePasse.Length > 256 || motDePasse.IndexOfAny(['\r', '\n']) >= 0
            || motDePasse.Contains("REMPLACER", StringComparison.OrdinalIgnoreCase))
            return "Mot de passe vide ou invalide.";

        lock (_verrou)
        {
            if (Sections().Any(s => s.Equals(dossier, StringComparison.OrdinalIgnoreCase)))
                return $"Le bot « {dossier} » existe déjà.";

            Directory.CreateDirectory(_dossierBots);
            var fichier = Path.Combine(_dossierBots, FichierBots);
            var existant = File.Exists(fichier) ? File.ReadAllText(fichier) : "";

            var bloc = new StringBuilder();
            if (existant.Length == 0)
                bloc.AppendLine("# Identifiants de tous les bots. Géré par la page de connexion. Ne le partage pas.");
            bloc.AppendLine();
            bloc.AppendLine($"[{dossier}]");
            bloc.AppendLine($"nom = \"{Echapper(nomSl)}\"");
            bloc.AppendLine($"mot_de_passe = \"{Echapper(motDePasse)}\"");
            var prefixe = existant.Length > 0 && !existant.EndsWith('\n') ? "\n" : "";
            File.AppendAllText(fichier, prefixe + bloc, Utf8SansBom);

            var dossierBot = Path.Combine(_dossierBots, dossier);
            Directory.CreateDirectory(dossierBot);
            var config = Path.Combine(dossierBot, "config.toml");
            if (!File.Exists(config))
                File.WriteAllText(config, ModeleConfig(dossier), Utf8SansBom);
        }
        return $"Bot « {dossier} » ajouté. Clique sur Connecter pour le lancer.";
    }

    private string Connecter(string nom)
    {
        if (!NomDossier.IsMatch(nom))
            return "Bot inconnu.";

        lock (_verrou)
        {
            if (EnMarche(nom))
                return $"« {nom} » est déjà connecté.";
            if (!Sections().Any(s => s.Equals(nom, StringComparison.OrdinalIgnoreCase)))
                return $"« {nom} » n'est pas dans bots.toml.";

            var dossier = Path.Combine(_dossierBots, nom);
            if (!File.Exists(Path.Combine(dossier, "config.toml")))
                return $"config.toml manquant pour « {nom} ».";

            var exe = Environment.ProcessPath ?? "SLBot";
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                FileName = exe,
            };
            // Lancé avec « dotnet run » : il faut passer la DLL à dotnet.
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "SLBot.dll"));
            psi.ArgumentList.Add(dossier);

            var p = Process.Start(psi);
            if (p is null)
                return $"Impossible de lancer « {nom} ».";

            _processus[nom] = p;
            _codesFin.Remove(nom);
            return $"« {nom} » en cours de connexion. Son journal apparaît dans la fenêtre du panneau.";
        }
    }

    private string Deconnecter(string nom)
    {
        Process? p;
        lock (_verrou)
        {
            if (!_processus.TryGetValue(nom, out p) || p.HasExited)
            {
                _processus.Remove(nom);
                return $"« {nom} » n'est pas connecté.";
            }
        }
        ArreterProcessus(nom, p, 15000);
        return $"« {nom} » déconnecté.";
    }

    /// <summary>Demande l'arrêt propre (ligne « arret »), puis tue le processus si rien ne se passe.</summary>
    private void ArreterProcessus(string nom, Process p, int delaiMs)
    {
        try
        {
            if (!p.HasExited)
            {
                p.StandardInput.WriteLine("arret");
                p.StandardInput.Flush();
            }
            if (!p.WaitForExit(delaiMs))
                p.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* déjà terminé */ }
        }

        lock (_verrou)
        {
            if (_processus.TryGetValue(nom, out var actuel) && ReferenceEquals(actuel, p))
                _processus.Remove(nom);
            _codesFin[nom] = CodeSortie(p);
        }
    }

    private void ArreterTous()
    {
        List<(string Nom, Process P)> liste;
        lock (_verrou)
        {
            liste = _processus.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        foreach (var (nom, p) in liste)
            ArreterProcessus(nom, p, 10000);
    }

    // ---------- État ----------

    private bool EnMarche(string nom) =>
        _processus.TryGetValue(nom, out var p) && !p.HasExited;

    private string Etat()
    {
        var liste = new List<object>();
        lock (_verrou)
        {
            foreach (var nom in Sections())
            {
                var etat = "arrete";
                int? code = null;
                if (_processus.TryGetValue(nom, out var p))
                {
                    if (p.HasExited)
                    {
                        _codesFin[nom] = CodeSortie(p);
                        _processus.Remove(nom);
                    }
                    else
                    {
                        etat = "connecte";
                    }
                }
                if (etat == "arrete" && _codesFin.TryGetValue(nom, out var c))
                    code = c;
                liste.Add(new { nom, etat, code });
            }
        }
        return JsonSerializer.Serialize(liste);
    }

    private static int CodeSortie(Process p)
    {
        try { return p.HasExited ? p.ExitCode : -1; }
        catch { return -1; }
    }

    // ---------- bots.toml ----------

    /// <summary>Noms des sections [bot] de bots.toml, dans l'ordre du fichier.</summary>
    private List<string> Sections()
    {
        var fichier = Path.Combine(_dossierBots, FichierBots);
        if (!File.Exists(fichier)) return [];
        var texte = File.ReadAllText(fichier);
        Dictionary<string, object> valeurs;
        try { valeurs = MiniToml.Parse(texte, FichierBots); }
        catch (FormatException) { return []; }
        // Un bot a forcément un nom de compte : [cles] et les sections incomplètes sont ignorées.
        return Section.Matches(texte)
            .Select(m => m.Groups[1].Value)
            .Where(n => !n.Equals("cles", StringComparison.OrdinalIgnoreCase) && valeurs.ContainsKey($"{n}.nom"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Nom du compte SL d'un bot (jamais le mot de passe).</summary>
    private string LireNomSl(string nom)
    {
        try
        {
            var fichier = Path.Combine(_dossierBots, FichierBots);
            var d = MiniToml.Parse(File.ReadAllText(fichier), FichierBots);
            return d.TryGetValue($"{nom}.nom", out var v) ? Convert.ToString(v) ?? "" : "";
        }
        catch (Exception)
        {
            return "(bots.toml illisible)";
        }
    }

    private static string Echapper(string texte) =>
        texte.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Les IA au choix pour chaque bot. Gemini est le défaut (voir ModeleConfig).</summary>
    private static readonly (string Cle, string Libelle, string Fournisseur, string Adresse, string Modele, string CleEnv)[] Modeles =
    [
        ("openrouter-intellect", "OpenRouter : Prime Intellect 4 (gratuit, défaut)", "openai", "https://openrouter.ai/api/v1", "prime-intellect/intellect-4:free", "OPENROUTER_API_KEY"),
        ("gemini", "Gemini 3.5 Flash-Lite (rapide, défaut)", "openai", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-3.5-flash-lite", "GEMINI_API_KEY"),
        ("gemini-3.8", "Gemini 3.8 Flash", "openai", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-3.8-flash", "GEMINI_API_KEY"),
        ("gemma4", "Gemma 4 (local, Ollama)", "ollama", "http://localhost:11434", "huihui_ai/gemma-4-abliterated:e2b", ""),
        ("gemma-e4b", "Gemma e4b (local, Ollama)", "ollama", "http://localhost:11434", "gemma4:e4b-it-qat", ""),
        ("openrouter-venice", "OpenRouter : Venice Dolphin Mistral 24B (payant, en option)", "openai", "https://openrouter.ai/api/v1", "cognitivecomputations/dolphin-mistral-24b-venice-edition", "OPENROUTER_API_KEY"),
    ];

    /// <summary>Nom du service (bots/bots.toml, [services.nom]) utilisé par un choix d'IA.</summary>
    private static string ServiceDe(string cle) => cle switch
    {
        "gemini" or "gemini-3.8" => "gemini",
        "openrouter-venice" or "openrouter-intellect" => "openrouter",
        _ => "ollama",
    };

    /// <summary>Clé du choix d'IA actuel du bot, ou "" si la config ne correspond à aucun choix.</summary>
    private string LireChoixIa(string nom)
    {
        try
        {
            var (service, modele) = BotConfig.LireIaGlobale(Path.Combine(_dossierBots, nom));
            return Modeles.FirstOrDefault(x => ServiceDe(x.Cle) == service && x.Modele == modele).Cle ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>ia.active du bot. Absent = true, comme dans BotConfig.</summary>
    private bool LireIaActive(string nom)
    {
        try
        {
            var d = MiniToml.Parse(File.ReadAllText(Path.Combine(_dossierBots, nom, "config.toml")), "config.toml");
            return !d.TryGetValue("ia.active", out var v) || v is not bool b || b;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Change ia.active du bot. Le bot doit être déconnecté.</summary>
    private string ChangerIaActive(string nom, bool actif)
    {
        if (!NomDossier.IsMatch(nom))
            return "Bot inconnu.";
        lock (_verrou)
        {
            if (EnMarche(nom))
                return $"Déconnecte « {nom} » avant de changer son IA.";
            var erreur = BotConfig.EcrireIaActive(Path.Combine(_dossierBots, nom), actif);
            if (erreur is not null) return erreur;
        }
        return $"IA de « {nom} » : {(actif ? "activée" : "désactivée")}. Effet à la prochaine connexion.";
    }

    /// <summary>
    /// Remplace les réglages de [ia] dans config.toml du bot. Le bot n'a pas besoin d'être déconnecté :
    /// il relit sa configuration à chaud (BotRunner.ReloadAiIfChanged).
    /// </summary>
    private string ChangerIa(string nom, string cle)
    {
        if (!NomDossier.IsMatch(nom))
            return "Bot inconnu.";
        var choix = Modeles.FirstOrDefault(m => m.Cle == cle);
        if (choix.Cle is null)
            return "Choix d'IA inconnu.";

        lock (_verrou)
        {
            // Choix commun à tous les bots : bots/bots.toml. Le config du bot n'est pas modifié.
            EcrireSection(_dossierBots, "[ia]", new List<string>
            {
                $"service = \"{ServiceDe(choix.Cle)}\"",
                $"modele = \"{choix.Modele}\"",
            });
            EcrireService(_dossierBots, ServiceDe(choix.Cle), choix.Fournisseur, choix.Adresse, choix.CleEnv);
        }
        return $"IA commune à tous les bots : {choix.Libelle}. Effet tout de suite, sans déconnecter les bots."
            + (EnMarche(nom) ? "" : " (le bot n'est pas connecté : elle sera utilisée à la prochaine connexion.)");
    }

    /// <summary>
    /// Écrit [services.nom] dans bots/bots.toml (fournisseur, adresse, variable de clé), commun à tous les bots.
    /// Les autres sections, dont [cles], ne changent pas.
    /// </summary>
    /// <summary>Remplace le contenu de la section « entete » dans bots/bots.toml (la crée si besoin). Les autres sections ne bougent pas.</summary>
    private static void EcrireSection(string dossierBots, string entete, List<string> nouvelles)
    {
        var fichier = Path.Combine(dossierBots, "bots.toml");
        var lignes = File.Exists(fichier) ? File.ReadAllLines(fichier).ToList() : new List<string>();
        var debut = lignes.FindIndex(l => l.Trim() == entete);
        if (debut < 0)
        {
            if (lignes.Count > 0 && lignes[^1].Trim().Length > 0) lignes.Add("");
            lignes.Add(entete);
            lignes.AddRange(nouvelles);
        }
        else
        {
            var fin = lignes.FindIndex(debut + 1, l => l.TrimStart().StartsWith('['));
            if (fin < 0) fin = lignes.Count;
            lignes.RemoveRange(debut + 1, fin - debut - 1);
            lignes.InsertRange(debut + 1, nouvelles);
        }
        File.WriteAllText(fichier, string.Join("\n", lignes) + "\n", Utf8SansBom);
    }

    /// <summary>Écrit [services.nom] dans bots/bots.toml (fournisseur, adresse, variable de clé).</summary>
    private static void EcrireService(string dossierBots, string nom, string fournisseur, string adresse, string cleEnv)
    {
        var nouvelles = new List<string>
        {
            $"fournisseur = \"{fournisseur}\"",
            $"adresse = \"{adresse}\"",
        };
        if (cleEnv.Length > 0)
            nouvelles.Add($"cle_api_variable = \"{cleEnv}\"");
        EcrireSection(dossierBots, $"[services.{nom}]", nouvelles);
    }

    private static string ModeleConfig(string nom) => $"""
        # Réglages du bot « {nom} ». Nom et mot de passe sont dans bots/bots.toml.
        [bot]
        nom_affiche = "{nom}"
        proprietaire = ""          # ton nom d'utilisateur SL ou ton UUID (commandes du propriétaire)
        lieu_de_depart = "last"

        [ia]
        active = false             # passe à true quand persona.txt est rempli

        """;

    // ---------- HTTP ----------

    private static string Valeur(Dictionary<string, string> f, string cle) =>
        f.TryGetValue(cle, out var v) ? v : "";

    private static async Task<Dictionary<string, string>> LireFormAsync(HttpListenerRequest req)
    {
        using var lecteur = new StreamReader(req.InputStream, Encoding.UTF8);
        var brut = await lecteur.ReadToEndAsync();
        var f = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var paire in brut.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = paire.IndexOf('=');
            var cle = Decoder(i < 0 ? paire : paire[..i]);
            f[cle] = i < 0 ? "" : Decoder(paire[(i + 1)..]);
        }
        return f;
    }

    private static string Decoder(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));

    // Images de la page : seulement deux fichiers précis, lus dans le dossier page-connexion (lecture seule).
    private static async Task EnvoyerImage(HttpListenerContext ctx, string chemin)
    {
        var nom = Path.GetFileName(chemin);
        if (nom != "fond-connexion.png" && nom != "icone-bot.png" && nom != "bienvenue.png")
        {
            await Envoyer(ctx, 404, "text/plain; charset=utf-8", "Introuvable.");
            return;
        }
        var fichier = Path.Combine(Path.GetFullPath("page-connexion"), nom);
        if (!File.Exists(fichier))
        {
            await Envoyer(ctx, 404, "text/plain; charset=utf-8", "Introuvable.");
            return;
        }
        var octets = await File.ReadAllBytesAsync(fichier);
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "image/png";
        ctx.Response.AddHeader("Cache-Control", "max-age=3600");
        ctx.Response.ContentLength64 = octets.Length;
        await ctx.Response.OutputStream.WriteAsync(octets);
        ctx.Response.Close();
    }

    private static async Task Envoyer(HttpListenerContext ctx, int code, string type, string corps)
    {
        var octets = Encoding.UTF8.GetBytes(corps);
        ctx.Response.StatusCode = code;
        ctx.Response.ContentType = type;
        ctx.Response.AddHeader("Cache-Control", "no-store");
        ctx.Response.ContentLength64 = octets.Length;
        await ctx.Response.OutputStream.WriteAsync(octets);
        ctx.Response.Close();
    }

    private static void Rediriger(HttpListenerContext ctx, string message)
    {
        ctx.Response.StatusCode = 303;
        ctx.Response.AddHeader("Location", "/?msg=" + Uri.EscapeDataString(message));
        ctx.Response.Close();
    }

    private string Page(string? message)
    {
        var lignes = new StringBuilder();
        foreach (var nom in Sections())
        {
            var n = WebUtility.HtmlEncode(nom);
            var sl = WebUtility.HtmlEncode(LireNomSl(nom));
            var actuel = LireChoixIa(nom);
            var iaActive = LireIaActive(nom);
            var bascule = iaActive ? "non" : "oui";
            var libelleBascule = iaActive ? "IA : oui (désactiver)" : "IA : non (activer)";
            var options = new StringBuilder();
            if (actuel.Length == 0)
                options.Append("<option value=\"\" selected>Personnalisée</option>");
            foreach (var m in Modeles)
                options.Append($"<option value=\"{m.Cle}\"{(m.Cle == actuel ? " selected" : "")}>{m.Libelle}</option>");
            lignes.Append($"""
                <tr>
                  <td>{n}</td>
                  <td>{sl}</td>
                  <td><span class="etat" data-bot="{n}">…</span></td>
                  <td>
                    <form method="post" action="/ia">
                      <input type="hidden" name="bot" value="{n}">
                      <select name="choix">{options}</select>
                      <button>Changer</button>
                    </form>
                    <form method="post" action="/ia-actif">
                      <input type="hidden" name="bot" value="{n}">
                      <input type="hidden" name="actif" value="{bascule}">
                      <button>{libelleBascule}</button>
                    </form>
                  </td>
                  <td class="actions">
                    <form method="post" action="/connecter">
                      <input type="hidden" name="bot" value="{n}">
                      <button class="connecter" data-bot="{n}">Connecter</button>
                    </form>
                    <form method="post" action="/deconnecter">
                      <input type="hidden" name="bot" value="{n}">
                      <button class="deconnecter" data-bot="{n}">Déconnecter</button>
                    </form>
                  </td>
                </tr>

                """);
        }
        if (lignes.Length == 0)
            lignes.Append("<tr><td colspan=\"5\" class=\"vide\">Aucun bot. Ajoute-en un ci-dessous.</td></tr>");

        var msg = string.IsNullOrWhiteSpace(message) ? "" : $"<p class=\"message\">{WebUtility.HtmlEncode(message)}</p>";

        return $$"""
            <!DOCTYPE html>
            <html lang="fr">
            <head>
            <meta charset="utf-8">
            <title>Bots SL — connexion</title>
            <style>
              :root { --rose: #ff6fa5; --violet: #8b5cf6; --bleu: #38bdf8; --jaune: #facc15; --vert: #34d399; --texte: #2d1b3d; --gris: #6b5a7b; }
              * { box-sizing: border-box; }
              html { min-height: 100%; background: #e9e4fb url("/img/fond-connexion.png") center / cover fixed no-repeat; }
              body { font-family: "Trebuchet MS", system-ui, sans-serif; color: var(--texte); max-width: 60rem; margin: 2.5rem auto; padding: 2.2rem 2.4rem 2.8rem; background: rgba(255, 255, 255, .9); border: 2px solid rgba(255, 111, 165, .35); border-radius: 24px; box-shadow: 0 20px 60px rgba(95, 40, 140, .25); animation: apparition .6s ease both; }
              @keyframes apparition { from { opacity: 0; transform: translateY(12px); } to { opacity: 1; transform: none; } }
              @keyframes pulse { 0%, 100% { box-shadow: 0 0 0 0 rgba(56, 189, 248, .5); } 50% { box-shadow: 0 0 0 6px rgba(56, 189, 248, 0); } }
              h1 { font-size: 2.1rem; display: inline-block; margin: 0 0 .2rem; background: linear-gradient(90deg, var(--rose), var(--violet), var(--bleu)); -webkit-background-clip: text; background-clip: text; color: transparent; }
              h1::before { content: ""; display: inline-block; width: 2.2rem; height: 2.2rem; margin-right: .6rem; vertical-align: middle; background: url("/img/icone-bot.png") center / contain no-repeat; }
              h2 { color: var(--violet); font-size: 1.25rem; margin-top: 2.2rem; }
              h2::before { content: "\2726 "; color: var(--rose); }
              .aide { color: var(--gris); font-size: .95rem; }
              .message { background: linear-gradient(90deg, #e0f7ff, #ffe4f0); border-radius: 14px; padding: .6rem .9rem; animation: apparition .4s ease both; }
              table { border-collapse: separate; border-spacing: 0; width: 100%; margin-top: 1.2rem; }
              th { text-align: left; padding: .6rem .7rem; color: var(--violet); background: rgba(255, 111, 165, .14); white-space: nowrap; }
              th:first-child { border-radius: 12px 0 0 12px; }
              th:last-child { border-radius: 0 12px 12px 0; }
              td { text-align: left; vertical-align: middle; padding: .7rem .6rem; border-bottom: 1px dashed rgba(139, 92, 246, .3); }
              tbody tr { animation: apparition .4s ease both; transition: background .2s ease; }
              tbody tr:hover { background: rgba(56, 189, 248, .08); }
              .etat { display: inline-block; padding: .15rem .65rem; border-radius: 999px; background: #f0eefa; color: var(--gris); font-size: .88rem; white-space: nowrap; }
              .etat.connecte { background: #d7f5ff; color: #075985; font-weight: 700; animation: pulse 2s ease-in-out infinite; }
              .vide { text-align: center; color: var(--gris); padding: 1.5rem; }
              td form { display: flex; flex-wrap: wrap; align-items: center; gap: .4rem; margin: 0 0 .4rem; }
              td:nth-child(4) { min-width: 15rem; }
              .actions { white-space: nowrap; }
              .actions form { display: block; margin: 0 0 .4rem; }
              .actions button { width: 9.5rem; }
              td form button { min-width: 9rem; }
              select { font: inherit; width: 15rem; max-width: 100%; padding: .4rem .7rem; border: 2px solid #c4b5fd; border-radius: 999px; background: #fff; color: var(--texte); }
              button { font: inherit; font-weight: 700; padding: .45rem 1rem; border: 0; border-radius: 999px; color: #fff; background: linear-gradient(135deg, var(--rose), var(--violet)); box-shadow: 0 4px 0 rgba(88, 28, 135, .3); cursor: pointer; transition: transform .15s ease, box-shadow .15s ease, filter .15s ease; }
              button:hover { transform: translateY(-2px); filter: brightness(1.06); }
              button:active { transform: translateY(2px); box-shadow: 0 1px 0 rgba(88, 28, 135, .3); }
              button:focus-visible { outline: 3px solid var(--jaune); outline-offset: 2px; }
              button:disabled { background: #d4cfe0; color: #6b6078; box-shadow: none; transform: none; filter: none; cursor: default; }
              button.connecter { background: linear-gradient(135deg, var(--bleu), var(--violet)); }
              button.deconnecter { background: linear-gradient(135deg, #fb923c, var(--rose)); }
              form.ajout { margin-top: 0; background: #ffffff url("/img/bienvenue.png") right 1.2rem bottom 1rem / 8rem no-repeat; padding: 1rem 9.5rem 1.2rem 1.3rem; min-height: 11rem; border-radius: 18px; box-shadow: 0 8px 24px rgba(139, 92, 246, .15); }
              form.ajout label { display: block; margin: .6rem 0; font-weight: 600; color: var(--violet); }
              form.ajout input { display: block; margin-top: .3rem; width: 22rem; max-width: 100%; font: inherit; padding: .45rem .7rem; border: 2px solid #c4b5fd; border-radius: 12px; transition: border-color .2s ease, box-shadow .2s ease; }
              form.ajout input:focus { outline: none; border-color: var(--bleu); box-shadow: 0 0 0 4px rgba(56, 189, 248, .25); }
              form.ajout button { margin-top: .5rem; }
              @media (max-width: 760px) { body { padding: 1.2rem; } table { display: block; overflow-x: auto; } form.ajout { padding-right: 1.3rem; background-image: none; } }
              @media (prefers-reduced-motion: reduce) { *, *::before, *::after { animation: none !important; transition: none !important; } }
            </style>
            </head>
            <body>
            <h1>Bots SL</h1>
            <p class="aide">Page locale, écoute sur 127.0.0.1 seulement. Chaque bot tourne dans son propre processus.</p>
            {{msg}}
            <table>
              <thead><tr><th>Bot</th><th>Compte SL</th><th>État</th><th>IA</th><th></th></tr></thead>
              <tbody>
            {{lignes}}
              </tbody>
            </table>

            <h2>Ajouter un bot</h2>
            <form class="ajout" method="post" action="/ajouter">
              <label>Nom du bot (sert de nom de dossier)
                <input name="dossier" required maxlength="32" pattern="[A-Za-z0-9_\-]+"></label>
              <label>Compte SL (prenom ou prenom.nom)
                <input name="nom_sl" required></label>
              <label>Mot de passe
                <input name="mot_de_passe" type="password" required></label>
              <button>Ajouter</button>
            </form>

            <script>
            async function rafraichir() {
              try {
                const r = await fetch('/etat', { cache: 'no-store' });
                for (const b of await r.json()) {
                  const span = document.querySelector('.etat[data-bot="' + b.nom + '"]');
                  if (!span) continue;
                  const connecte = b.etat === 'connecte';
                  span.textContent = connecte ? 'en marche'
                    : (b.code !== null ? 'arrêté (code ' + b.code + ')' : 'arrêté');
                  span.className = 'etat ' + b.etat;
                  document.querySelector('.connecter[data-bot="' + b.nom + '"]').disabled = connecte;
                  document.querySelector('.deconnecter[data-bot="' + b.nom + '"]').disabled = !connecte;
                }
              } catch (e) { /* panneau fermé */ }
            }
            rafraichir();
            setInterval(rafraichir, 3000);
            </script>
            </body>
            </html>
            """;
    }
}
