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

// Page admin de la base partagée (127.0.0.1, sans mot de passe) : lancée par Admin-base.bat depuis la racine du projet.
if (args.Length >= 1 && args[0].Equals("--admin", StringComparison.OrdinalIgnoreCase))
{
    using var ctsAdmin = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; ctsAdmin.Cancel(); };
    return await SLBot.Web.AdminBase.RunAsync(Directory.GetCurrentDirectory(), ctsAdmin.Token);
}

if (args.Length < 1)
{
    Console.WriteLine("Utilisation : SLBot <dossier du bot>");
    Console.WriteLine(@"Exemple    : SLBot bots\Azazel");
    return 1;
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
try { Console.Title = $"Bot SL — {botName}"; } catch { /* console sans titre */ }

// Les messages internes de la bibliothèque passent par notre journal filtré (avertissements et erreurs seulement).
ProcessSettings.LogLevel = LogLevel.Warning;
Logger.SetLoggerFactory(LoggerFactory.Create(b =>
{
    b.SetMinimumLevel(LogLevel.Warning);
    b.AddProvider(new RedactingLoggerProvider());
}), "LibreMetaverse");

Log.Info($"Démarrage du bot « {cfg.DisplayName} » (dossier {cfg.Folder}). Ctrl+C pour l'arrêter proprement.");
// Estimation grossière : ~3,5 caractères par jeton en français.
var characterChars = cfg.Persona.Length + cfg.Lore.Length;
if (cfg.AiEnabled)
    Log.Info($"Personnage : {cfg.Persona.Length} caractères" + (cfg.Lore.Length > 0 ? $" + contexte.txt : {cfg.Lore.Length} caractères" : "") +
             $" (environ {characterChars / 3} jetons sur {cfg.AiContextTokens}).");
if (cfg.AiEnabled && characterChars / 3 > cfg.AiContextTokens * 0.6)
    Log.Warn($"Personnage très long pour une mémoire de travail de {cfg.AiContextTokens} jetons : il reste peu de place pour la scène. " +
             "Mets « taille_contexte = 24576 » (ou plus) dans la section [ia] de config.toml.");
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
