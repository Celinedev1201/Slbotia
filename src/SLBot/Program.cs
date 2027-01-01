using System.Text;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using SLBot;
using SLBot.Config;
using SLBot.Util;

Console.OutputEncoding = Encoding.UTF8;

// Page de connexion locale (127.0.0.1) : lance un processus SLBot par bot.
if (args.Length >= 1 && args[0].Equals("--panneau", StringComparison.OrdinalIgnoreCase))
    return await SLBot.Panel.BotPanel.RunAsync(args[1..]);

// Page admin de la base partagée (127.0.0.1, sans mot de passe) : lancée par le panneau, ou seule avec --admin depuis la racine du projet.
if (args.Length >= 1 && args[0].Equals("--admin", StringComparison.OrdinalIgnoreCase))
{
    using var ctsAdmin = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; ctsAdmin.Cancel(); };
    // Mot de passe maître facultatif : sans lui, les tests de connexion avec clé ne sont pas possibles.
    // Lancée par le panneau : le mot de passe arrive en première ligne (une seule demande, faite par le panneau).
    // Lancée seule (--admin) : on le demande ici.
    var dossierBotsAdmin = Path.Combine(Directory.GetCurrentDirectory(), "bots");
    if (Console.IsInputRedirected)
    {
        var premiere = Console.In.ReadLine();
        if (premiere is not null) SLBot.Memory.ConfigSource.DeverrouillerAvecLigne(dossierBotsAdmin, premiere);
    }
    else
        SLBot.Memory.ConfigSource.DemanderEtDeverrouiller(dossierBotsAdmin,
            "Mot de passe maître pour les tests de connexion (vide = passer) : ");
    return await SLBot.Web.AdminBase.RunAsync(Directory.GetCurrentDirectory(), ctsAdmin.Token);
}

// Migration de bots.toml et des config.toml vers la base (une fois, idempotente). Ne lance aucun bot.
if (args.Length >= 1 && args[0].Equals("--migrer-config", StringComparison.OrdinalIgnoreCase))
    return SLBot.Memory.ConfigBase.LancerMigration(Directory.GetCurrentDirectory());

if (args.Length < 1)
{
    Console.WriteLine("Utilisation : SLBot <dossier du bot>");
    Console.WriteLine(@"Exemple    : SLBot bots\MonBot");
    return 1;
}

// Le panneau envoie de quoi ouvrir la base (mot de passe maître ou clé) en première ligne de l'entrée standard, avant tout le reste.
if (Console.IsInputRedirected)
{
    var premiere = Console.In.ReadLine();
    if (premiere is not null && !SLBot.Memory.ConfigSource.DeverrouillerAvecLigne(args[0], premiere) && premiere.Trim().Equals("arret", StringComparison.OrdinalIgnoreCase))
        return 0;
}

BotConfig cfg;
try
{
    cfg = BotConfig.Load(args[0]);
}
catch (Exception ex) when (ex is ConfigException or FormatException)
{
    Console.WriteLine($"Erreur de configuration : {ex.Message}");
    return 1;
}

var botName = Path.GetFileName(cfg.Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
Log.Init(cfg.LogFolder, botName);
Log.AddSecret(cfg.Password);
if (SLBot.Memory.ConfigSource.SecretSession is { } secretMaitre) Log.AddSecret(secretMaitre);
foreach (var remarque in SLBot.Memory.ConfigSource.Remarques) Log.Warn(remarque);
try { Console.Title = $"Bot SL — {botName}"; } catch { /* console sans titre */ }

// Les messages internes de la bibliothèque passent par notre journal filtré (avertissements et erreurs seulement).
ProcessSettings.LogLevel = LogLevel.Warning;
Logger.SetLoggerFactory(LoggerFactory.Create(b =>
{
    b.SetMinimumLevel(LogLevel.Warning);
    b.AddProvider(new RedactingLoggerProvider());
}), "LibreMetaverse");

Log.Info($"Démarrage du bot « {cfg.DisplayName} » (dossier {cfg.Folder}). Ctrl+C pour l'arrêter proprement.");
// Le personnage est lu dans la base (rôle actif), et relu à chaque réponse. Estimation grossière : ~3 caractères par jeton.
if (cfg.AiEnabled)
{
    var role = SLBot.Memory.BaseBots.RoleActif(cfg.Folder);
    var total = role.Noyau.Length + role.Persona.Length + role.Normal.Length + role.Family.Length;
    if (total == 0)
        Log.Warn("Personnage : AUCUN texte dans le rôle actif de la base. Le bot répondra sans personnalité : vérifie l'onglet Rôles de la page admin.");
    else
        Log.Info($"Personnage lu dans la base : {total} caractères (noyau {role.Noyau.Length}, histoire {role.Persona.Length}, " +
                 $"profil Normal {role.Normal.Length}, profil Family {role.Family.Length}), environ {total / 3} jetons sur {cfg.AiContextTokens}.");
    if (total / 3 > cfg.AiContextTokens * 0.6)
        Log.Warn($"Personnage très long pour une mémoire de travail de {cfg.AiContextTokens} jetons : il reste peu de place pour la scène. " +
                 "Augmente la taille du contexte (page admin, Base de données).");
}
if (cfg.MinorCharacter)
    Log.Info("Personnage mineur : garde-fou actif (aucun contenu sexuel ou romantique, quel que soit le modèle).");

using var cts = new CancellationTokenSource();
var ctrlCCount = 0;
Console.CancelKeyPress += (_, e) =>
{
    if (Interlocked.Increment(ref ctrlCCount) == 1)
    {
        e.Cancel = true; // on laisse le temps de se déconnecter proprement
        Log.Info("Arrêt demandé : déconnexion en cours… (Ctrl+C une seconde fois pour forcer)");
        cts.Cancel();
    }
};

// Lancé par la page de connexion : elle envoie « arret » sur l'entrée standard pour une déconnexion propre.
// Entrée fermée (le panneau s'est arrêté) = même chose.
if (Console.IsInputRedirected)
{
    _ = Task.Run(() =>
    {
        while (Console.In.ReadLine() is string ligne)
        {
            if (ligne.Trim().Equals("arret", StringComparison.OrdinalIgnoreCase)) break;
        }
        try { cts.Cancel(); } catch (ObjectDisposedException) { /* déjà arrêté */ }
    });
}

int code;
try
{
    code = await new BotRunner(cfg).RunAsync(cts.Token);
}
catch (Exception ex)
{
    Log.Error("Erreur inattendue, le bot s'arrête", ex);
    code = 10;
}

Log.Info($"Bot arrêté (code {code}).");
try { await Logger.ShutdownAsync(TimeSpan.FromSeconds(2)); } catch { /* ignoré */ }
return code;
