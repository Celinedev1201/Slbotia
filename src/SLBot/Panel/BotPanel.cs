using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SLBot.Config;
using SLBot.Memory;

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
        // Mot de passe maître : une fois au démarrage, puis transmis à chaque bot lancé pour la session.
        if (SLBot.Memory.ConfigSource.DemanderEtDeverrouiller(dossier, "Mot de passe maître (saisie masquée, 3 essais) : "))
        {
            var rapport = SLBot.Memory.ConfigSource.MigrerUneFois(dossier);
            if (rapport is null)
                Console.WriteLine("Configuration déjà rangée dans la base.");
            else
            {
                Console.WriteLine("Rangement dans la base (aucune valeur affichée) :");
                foreach (var (categorie, n) in rapport.Compte)
                    Console.WriteLine($"  {categorie} : {n} nouveau(x)");
            }
            try
            {
                var repris = SLBot.Memory.ConfigSource.ReprendreFichier(dossier);
                if (repris.Count > 0) Console.WriteLine("Lu dans bots.toml : " + string.Join(", ", repris) + ".");
            }
            catch (FormatException ex) { Console.WriteLine($"bots.toml illisible, rien n'a été repris : {ex.Message}"); }
        }
        else
            Console.WriteLine("Coffre non déverrouillé : les bots liront les fichiers .toml, et rien ne sera modifié dans la base.");
        var panneau = new BotPanel(dossier, port);
        try { return await panneau.ExecuterAsync(); }
        finally { panneau.ArreterAdmin(); }
    }

    private Process? _admin;

    /// <summary>Lance la page admin (même programme, mode --admin). Le mot de passe maître lui est transmis comme aux bots.</summary>
    private Process? DemarrerAdmin()
    {
        var racine = Path.GetDirectoryName(Path.GetFullPath(_dossierBots)) ?? _dossierBots;
        var exe = Environment.ProcessPath ?? "SLBot";
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            FileName = exe,
            WorkingDirectory = racine,
        };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "SLBot.dll"));
        psi.ArgumentList.Add("--admin");
        var p = Process.Start(psi);
        if (p is null) return null;
        if (SLBot.Memory.ConfigSource.MotDePasseSession is { } motDePasse)
        {
            p.StandardInput.WriteLine("motdepasse:" + motDePasse);
            p.StandardInput.Flush();
        }
        return p;
    }

    /// <summary>Attend que la page admin réponde, puis ouvre les deux pages. Message clair en cas d'échec.</summary>
    private async Task AttendreAdminEtOuvrir()
    {
        var urlAdmin = $"http://127.0.0.1:{SLBot.Web.AdminBase.LirePort(Path.GetDirectoryName(Path.GetFullPath(_dossierBots)) ?? _dossierBots)}/";
        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (var essai = 0; essai < 30; essai++)
        {
            if (_admin is null || _admin.HasExited)
            {
                Console.WriteLine("ERREUR : la page admin s'est arrêtée au démarrage. Regarde le message juste au-dessus.");
                return;
            }
            try
            {
                using var rep = await http.GetAsync(urlAdmin);
                Console.WriteLine($"Page admin prête : {urlAdmin}");
                OuvrirPage(urlAdmin);
                OuvrirPage($"http://127.0.0.1:{_port}/");
                return;
            }
            catch (Exception)
            {
                await Task.Delay(500);
            }
        }
        Console.WriteLine($"ERREUR : la page admin ne répond pas sur {urlAdmin} après 15 secondes. Vérifie que le port n'est pas déjà utilisé.");
    }

    private static void OuvrirPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Console.WriteLine($"Ouvre ce lien dans ton navigateur : {url} ({ex.Message})"); }
    }

    /// <summary>Arrête la page admin lancée par le panneau.</summary>
    public void ArreterAdmin()
    {
        try { if (_admin is not null && !_admin.HasExited) _admin.Kill(entireProcessTree: true); }
        catch (Exception) { /* déjà arrêtée */ }
    }

    private async Task<int> ExecuterAsync()
    {
        _admin = DemarrerAdmin();
        _ = Task.Run(() => SLBot.Memory.Sauvegarde.PlanifierAsync(Path.GetDirectoryName(Path.GetFullPath(_dossierBots)) ?? _dossierBots));
        if (_admin is null)
            Console.WriteLine("ERREUR : la page admin n'a pas pu être lancée.");
        else
            _ = AttendreAdminEtOuvrir();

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
                case ("POST", "/ao-on"):
                {
                    var f = await LireFormAsync(req);
                    Rediriger(ctx, DemanderAo(Valeur(f, "bot"), "attache"));
                    break;
                }
                case ("POST", "/ao-off"):
                {
                    var f = await LireFormAsync(req);
                    Rediriger(ctx, DemanderAo(Valeur(f, "bot"), "detache"));
                    break;
                }
                case ("POST", "/hud"):
                {
                    var f = await LireFormAsync(req);
                    Rediriger(ctx, EnregistrerHud(Valeur(f, "bot"), Valeur(f, "hud_uuid")));
                    break;
                }
                case ("POST", "/tenue-reglages"):
                {
                    var f = await LireFormAsync(req);
                    Rediriger(ctx, EnregistrerReglagesTenue(Valeur(f, "bot"), Valeur(f, "reset")));
                    break;
                }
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
            return "Compte SL : « prenom » ou « prenom.nom » (lettres sans accents, ex. monbot.resident).";
        if (motDePasse.Length == 0 || motDePasse.Length > 256 || motDePasse.IndexOfAny(['\r', '\n']) >= 0
            || motDePasse.Contains("REMPLACER", StringComparison.OrdinalIgnoreCase))
            return "Mot de passe vide ou invalide.";

        lock (_verrou)
        {
            if (Sections().Any(s => s.Equals(dossier, StringComparison.OrdinalIgnoreCase)))
            {
                // Même bot et même compte : on remplace seulement le mot de passe (correction d'une faute de frappe).
                if (!SLBot.Memory.ConfigSource.Active || !LireNomSl(dossier).Equals(nomSl, StringComparison.OrdinalIgnoreCase))
                    return $"Le bot « {dossier} » existe déjà.";
                SLBot.Memory.ConfigSource.EcrireCompte(dossier, nomSl, motDePasse);
                return $"Mot de passe de « {dossier} » remplacé. Déconnecte puis reconnecte le bot.";
            }

            if (!SLBot.Memory.ConfigSource.Active)
                return "Base non déverrouillée : redémarre le panneau et saisis le mot de passe maître.";
            SLBot.Memory.ConfigSource.EcrireCompte(dossier, nomSl, motDePasse);
            var dossierBot = Path.Combine(_dossierBots, dossier);
            Directory.CreateDirectory(dossierBot);
            // Installation neuve : ces deux fichiers doivent exister, même si les vraies valeurs sont dans la base.
            CreerSiAbsent(Path.Combine(_dossierBots, FichierBots), "# Les réglages et les comptes sont dans la base (base\\slbot.db). Garde ce fichier.\n");
            CreerSiAbsent(Path.Combine(dossierBot, "config.toml"), ModeleConfig(dossier));
            SLBot.Memory.ConfigSource.EcrireDefauts(dossier, MiniToml.Parse(ModeleConfig(dossier), "config.toml"));
        }
        return $"Bot « {dossier} » ajouté. Clique sur Connecter pour le lancer.";
    }

    private static void CreerSiAbsent(string fichier, string contenu)
    {
        if (!File.Exists(fichier)) File.WriteAllText(fichier, contenu, Utf8SansBom);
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
            // Le bot lit le mot de passe maître en première ligne de son entrée standard.
            if (SLBot.Memory.ConfigSource.MotDePasseSession is { } motDePasseSession)
            {
                p.StandardInput.WriteLine("motdepasse:" + motDePasseSession);
                p.StandardInput.Flush();
            }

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
        var texte = SLBot.Memory.ConfigSource.Texte(fichier);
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
            var d = MiniToml.Parse(SLBot.Memory.ConfigSource.Texte(fichier), FichierBots);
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
        ("gemma4", "E4B adulte (local, Ollama, non censuré)", "ollama", "http://localhost:11434", "huihui_ai/gemma-4-abliterated:e4b", ""),
        ("gemma-e4b", "E4B normal (local, Ollama)", "ollama", "http://localhost:11434", "gemma4:e4b-it-qat", ""),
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
            var d = MiniToml.Parse(SLBot.Memory.ConfigSource.Texte(Path.Combine(_dossierBots, nom, "config.toml")), "config.toml");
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
        var version = DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        lock (_verrou)
        {
            // Réglage dans la base (portée du bot). Le bot connecté le lit à chaud, sans déconnexion.
            var erreur = BotConfig.EcrireIaActive(Path.Combine(_dossierBots, nom), actif);
            if (erreur is not null) return erreur;
            SLBot.Memory.ConfigSource.EcrireReglage("commun", "ia.version", System.Text.Json.JsonSerializer.Serialize(version));
        }
        return AttendreApplication(actif ? "IA activée" : "IA coupée (le bot reste connecté, sans réponse IA)", version);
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

        var version = DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        lock (_verrou)
        {
            if (!SLBot.Memory.ConfigSource.Active)
                return "Base non déverrouillée : redémarre le panneau et saisis le mot de passe maître.";
            // Choix commun à tous les bots : la base (réglages communs et fournisseurs d'IA), source unique.
            SLBot.Memory.ConfigSource.EcrireReglage("commun", "ia.service", System.Text.Json.JsonSerializer.Serialize(ServiceDe(choix.Cle)));
            SLBot.Memory.ConfigSource.EcrireReglage("commun", "ia.modele", System.Text.Json.JsonSerializer.Serialize(choix.Modele));
            SLBot.Memory.ConfigSource.EcrireReglage("commun", "ia.desactiver_reflexion", "true");
            SLBot.Memory.ConfigSource.EcrireFournisseur(ServiceDe(choix.Cle), choix.Fournisseur, choix.Adresse, choix.CleEnv, choix.Modele);
            SLBot.Memory.ConfigSource.EcrireReglage("commun", "ia.version", System.Text.Json.JsonSerializer.Serialize(version));
        }
        return AttendreApplication(choix.Libelle, version);
    }

    /// <summary>
    /// Attend, jusqu'à 10 s, l'accusé de chaque bot connecté. « Appliqué » n'est écrit que si le bot a confirmé
    /// cette version. Sinon le message dit pourquoi. Un bot non connecté utilisera le choix à sa connexion.
    /// </summary>
    private string AttendreApplication(string libelle, string version)
    {
        var bots = Directory.GetDirectories(_dossierBots).Select(d => Path.GetFileName(d)).Where(n => n is not null && NomDossier.IsMatch(n)).Select(n => n!).ToList();
        var lignes = new List<string> { $"Choix enregistré dans la base : {libelle}." };
        var attente = bots.Where(EnMarche).ToHashSet();
        var fin = DateTime.UtcNow.AddSeconds(10);
        while (attente.Count > 0 && DateTime.UtcNow < fin)
        {
            foreach (var bot in attente.ToList())
            {
                SLBot.Memory.ApplicationIa.Accuse? accuse;
                try { accuse = SLBot.Memory.ApplicationIa.Lire(Path.Combine(_dossierBots, bot)); }
                catch (Exception ex) { accuse = new SLBot.Memory.ApplicationIa.Accuse(version, "", "", "", "lecture de l'accusé impossible : " + ex.Message); }
                if (accuse is null || accuse.Version != version) continue;
                attente.Remove(bot);
                lignes.Add(accuse.Erreur.Length > 0
                    ? $"{bot} : choix enregistré mais NON appliqué : {accuse.Erreur}"
                    : $"{bot} : appliqué à chaud ({accuse.Fournisseur}, {accuse.Modele}).");
            }
            if (attente.Count > 0) System.Threading.Thread.Sleep(500);
        }
        foreach (var bot in attente)
            lignes.Add($"{bot} : connecté, mais pas de confirmation après 10 s. Voir le journal de ce bot.");
        foreach (var bot in bots.Where(n => !EnMarche(n)))
            lignes.Add($"{bot} : non connecté, utilisera ce choix à sa prochaine connexion.");
        return string.Join("\n", lignes);
    }

    private static string ModeleConfig(string nom) => $"""
        # Réglages du bot « {nom} ». Nom et mot de passe sont dans bots/bots.toml.
        [bot]
        nom_affiche = "{nom}"
        proprietaire = ""          # ton nom d'utilisateur SL ou ton UUID (commandes du propriétaire)
        lieu_de_depart = "last"

        [ia]
        active = false             # se règle aussi sur la page de connexion

        """;

    // ---------- HTTP ----------

    /// <summary>Dernière commande AO envoyée (« attache » ou « detache »), ou vide.</summary>
    private string LireDerniereActionAo(string nom)
    {
        try { return BaseBots.DerniereActionHud(Path.Combine(_dossierBots, nom)); }
        catch (Exception) { return ""; }
    }

    /// <summary>Identifiant du HUD du bot (objets_bot, nom « HUD »), ou vide.</summary>
    /// <summary>
    /// Réglage de reset alpha d'un bot (facultatif) au format dossier/objet
    /// (nom du dossier, slash, nom exact de l'objet). Vide = pas de reset pour ce bot.
    /// </summary>
    private string EnregistrerReglagesTenue(string nom, string reset)
    {
        if (string.IsNullOrWhiteSpace(nom) || !Sections().Any(x => x.Equals(nom, StringComparison.OrdinalIgnoreCase)))
            return "Bot inconnu : réglages non enregistrés.";
        var texte = (reset ?? "").Trim();
        var dossierReset = "";
        var objetReset = "";
        if (texte.Length > 0)
        {
            var i = texte.IndexOf('/');
            if (i <= 0 || i == texte.Length - 1)
                return "Reset alpha : format attendu dossier/objet (nom du dossier, slash, nom exact de l'objet). Rien n'a été enregistré.";
            dossierReset = texte[..i].Trim();
            objetReset = texte[(i + 1)..].Trim();
            if (dossierReset.Length == 0 || objetReset.Length == 0)
                return "Reset alpha : format attendu dossier/objet. Rien n'a été enregistré.";
        }
        try
        {
            ResetMemoire.EnregistrerReglages(Path.Combine(_dossierBots, nom), new[]
            {
                ("reset.dossier", dossierReset),
                ("reset.objet", objetReset),
            });
            return $"Réglages de tenue enregistrés pour « {nom} ».";
        }
        catch (Exception ex) { return "Enregistrement impossible : " + ex.Message; }
    }

    /// <summary>Valeur d'un réglage de tenue, échappée pour la page ; vide si absente ou illisible.</summary>
    private string ReglageTenue(string nom, string cle)
    {
        try { return WebUtility.HtmlEncode(ResetMemoire.LireValeur(Path.Combine(_dossierBots, nom), cle) ?? ""); }
        catch (Exception) { return ""; }
    }

    private string EchecTenue(string nom)
    {
        try
        {
            var echec = ResetMemoire.LireEchec(Path.Combine(_dossierBots, nom));
            return echec is null ? "" : "Dernier changement de tenue en échec : « " + WebUtility.HtmlEncode(echec) + " ». Voir le journal.";
        }
        catch (Exception) { return ""; }
    }

    private string LireHud(string nom)
    {
        try { return BaseBots.LireHud(Path.Combine(_dossierBots, nom)); }
        catch (Exception) { return ""; }
    }

    /// <summary>
    /// Enregistre l'identifiant du HUD (UUID de l'élément d'inventaire) dans la base, pour ce bot.
    /// Modifiable à tout moment : la valeur remplace l'ancienne.
    /// </summary>
    private string EnregistrerHud(string nom, string uuid)
    {
        if (!NomDossier.IsMatch(nom) || !Sections().Any(s => s.Equals(nom, StringComparison.OrdinalIgnoreCase)))
            return "Bot inconnu.";
        uuid = uuid.Trim();
        if (uuid.Length == 0 || uuid.Length > 120)
            return "Chemin de HUD invalide : indique le dossier et le nom, par exemple AO/MonAO.";

        lock (_verrou)
        {
            try { BaseBots.EnregistrerHud(Path.Combine(_dossierBots, nom), uuid); }
            catch (Exception ex) { return "Enregistrement impossible : " + ex.Message; }
        }
        return $"HUD de « {nom} » enregistré.";
    }

    /// <summary>Envoie au bot la commande « attache » (AO on) ou « detache » (AO off) de son HUD.</summary>
    private string DemanderAo(string nom, string action)
    {
        if (!NomDossier.IsMatch(nom) || !Sections().Any(s => s.Equals(nom, StringComparison.OrdinalIgnoreCase)))
            return "Bot inconnu.";
        try
        {
            if (!BaseBots.DemanderHud(Path.Combine(_dossierBots, nom), action))
                return $"Aucun HUD enregistré pour « {nom} ». Enregistre son identifiant d'abord.";
        }
        catch (Exception ex) { return "Commande impossible : " + ex.Message; }
        return (action == "attache" ? "AO on" : "AO off") + $" envoyé à « {nom} ». Le bot l'exécute quand il est connecté.";
    }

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
            var hud = WebUtility.HtmlEncode(LireHud(nom));
            // Interrupteur unique : le bouton propose l'action inverse de la dernière demandée.
            var prochaineAo = LireDerniereActionAo(nom) == "attache" ? "detache" : "attache";
            var libelleAo = prochaineAo == "attache" ? "AO on" : "AO off";
            var routeAo = prochaineAo == "attache" ? "/ao-on" : "/ao-off";
            var rDossier = ReglageTenue(nom, "reset.dossier");
            var rObjet = ReglageTenue(nom, "reset.objet");
            var reset = rDossier.Length > 0 && rObjet.Length > 0 ? rDossier + "/" + rObjet : "";
            var echec = EchecTenue(nom);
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
                <tr class="principal">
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
                <tr class="hud-ligne">
                  <td colspan="5" class="actions">
                    <div class="ligne">
                      <span class="libelle-ao">AO</span>
                      <form method="post" action="/hud" class="hud">
                        <input type="hidden" name="bot" value="{n}">
                        <input name="hud_uuid" value="{hud}" placeholder="AO/MonAO (facultatif)" size="20" maxlength="120" title="Dossier/nom du HUD dans l'inventaire du bot">
                        <button>Enregistrer</button>
                      </form>
                      <form method="post" action="{routeAo}">
                        <input type="hidden" name="bot" value="{n}">
                        <button class="ao-toggle">{libelleAo}</button>
                      </form>
                    </div>
                  </td>
                </tr>
                <tr class="tenue-ligne">
                  <td colspan="5" class="tenue-cell">
                    <form method="post" action="/tenue-reglages" class="tenue-form">
                      <input type="hidden" name="bot" value="{n}">
                      <label>Reset alpha, dossier/objet (facultatif) : <input name="reset" value="{reset}" size="50" maxlength="300"></label>
                      <button>Enregistrer</button>
                    </form>
                    <div class="petit">{echec}</div>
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
              tbody tr.principal td { border-bottom: none; }
              tr.hud-ligne td { padding: .1rem .6rem .5rem; }
              tr.hud-ligne td { text-align: left; }
              .libelle-ao { flex: 0 0 auto; display: inline-block; min-width: 2.4rem; text-align: center; font-weight: 700; color: var(--violet); font-size: .9rem; line-height: 1.3; white-space: nowrap; }
              .actions .ligne { display: flex; flex-wrap: nowrap; align-items: center; justify-content: flex-start; gap: .3rem; margin: 0; }
              .actions .ligne form.hud { flex: 0 0 auto; flex-wrap: nowrap; min-width: 0; }
              .actions .ligne form { display: flex; align-items: center; gap: .4rem; margin: 0; }
              .actions .ligne button { width: auto; min-width: 0; padding: .15rem .7rem; font-size: .8rem; line-height: 1.3; }
              .hud input { font: inherit; font-size: .8rem; flex: 0 0 auto; width: 15rem; padding: .15rem .7rem; border: 2px solid #c4b5fd; border-radius: 999px; }
              tr.tenue-ligne td { padding: .1rem .6rem .7rem; text-align: left; }
              .tenue-form { display: flex; flex-wrap: wrap; align-items: center; gap: .45rem .8rem; margin: 0; }
              .tenue-form label { display: flex; flex-wrap: wrap; align-items: center; gap: .3rem; font-size: .8rem; min-width: 0; }
              .tenue-form input { font: inherit; font-size: .8rem; min-width: 0; max-width: 100%; padding: .15rem .7rem; border: 2px solid #c4b5fd; border-radius: 999px; }
              .tenue-form input[name="reset"] { width: 16rem; }
              .tenue-form button { width: auto; min-width: 0; padding: .15rem .9rem; font-size: .8rem; line-height: 1.3; }
              .tenue-cell .petit { margin-top: .3rem; }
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
