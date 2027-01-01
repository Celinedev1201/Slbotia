using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using LibreMetaverse;
using SLBot.Config;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// Hauteur de survol (hover) de l'avatar du bot, en mètres, de -2.0 à 2.0 (0 = réglage d'origine).
///   - à la connexion : appliquée depuis config.toml, [avatar] hauteur_survol_m (défaut 0) ;
///   - « !hover <mètres> » : change tout de suite, relit la valeur, et écrit la nouvelle valeur dans config.toml.
///
/// API LibreMetaverse 3.5.1 (vérifiée à la compilation) :
///   Client.Self.SetHoverHeightAsync(double, ct)     → envoie le réglage (capacité AgentPreferences)
///   Client.Self.GetAgentPreferencesAsync(ct)         → relit les préférences
///   Client.Self.HoverHeight                          → valeur relue après la lecture
/// Non vérifié en jeu : le serveur doit accepter le réglage (simulateur « AvatarHoverHeightEnabled »).
/// </summary>
public static class HauteurVol
{
    private const double Min = -2.0;
    private const double Max = 2.0;

    // Valeur courante de chaque bot (clé : dossier du bot), pour les réglages relatifs « !hover +0.5 ».
    private static readonly ConcurrentDictionary<string, double> Courante = new();
    // Un réglage à la fois : deux clics rapides se cumulent sans perdre l'un des deux.
    private static readonly SemaphoreSlim Tour = new(1, 1);

    /// <summary>Applique la hauteur de la configuration. N'échoue jamais : un refus est seulement journalisé.</summary>
    public static async Task AppliquerAsync(SlSession session, BotConfig cfg, CancellationToken ct)
    {
        var hauteur = Math.Clamp(cfg.HauteurSurvolMetres, Min, Max);
        Courante[cfg.Folder] = hauteur;
        try
        {
            await session.Client.Self.SetHoverHeightAsync(hauteur, ct);
            var origine = hauteur == 0 ? " (réglage d'origine)" : "";
            Log.Info($"Hauteur de survol appliquée à la connexion : demandée {hauteur.ToString("0.00", CultureInfo.InvariantCulture)} m{origine}.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"Hauteur de survol à la connexion : demandée {hauteur:0.00} m, pas de réponse du serveur.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Hauteur de survol à la connexion : demandée {hauteur:0.00} m, échec {ex.GetType().Name} — {ex.Message}");
        }
    }

    public static async Task<string> CommandeAsync(SlSession session, BotConfig cfg, string arg, CancellationToken ct)
    {
        await Tour.WaitAsync(ct);
        try
        {
            return await ReglerAsync(session, cfg, arg, ct);
        }
        finally
        {
            Tour.Release();
        }
    }

    private static async Task<string> ReglerAsync(SlSession session, BotConfig cfg, string arg, CancellationToken ct)
    {
        var texte = arg.Trim().Replace(',', '.');
        if (!double.TryParse(texte, NumberStyles.Float, CultureInfo.InvariantCulture, out var valeur))
            return "Utilisation : !hover <mètres de -2,0 à 2,0>, par exemple !hover -0,25 ; ou !hover +0,1 / !hover -0,1 pour ajouter ou retirer depuis la valeur courante. Pour revenir au réglage d'origine : !hover 0.";

        // « +0.1 » ou « -0.1 » : relatif à la valeur courante du bot. Sans signe : valeur absolue.
        var relatif = texte.StartsWith('+') || texte.StartsWith('-');
        var demande = relatif ? Courante.GetValueOrDefault(cfg.Folder, cfg.HauteurSurvolMetres) + valeur : valeur;
        var hauteur = Math.Clamp(demande, Min, Max);
        try
        {
            await session.Client.Self.SetHoverHeightAsync(hauteur, ct);
            await session.Client.Self.GetAgentPreferencesAsync(ct);
            var relue = session.Client.Self.HoverHeight;
            Courante[cfg.Folder] = hauteur;
            Log.Info($"Hauteur de survol : demandée {hauteur:0.00} m, relue {relue:0.00} m.");

            var borne = hauteur != demande ? $" (limitée à {hauteur:0.0} m)" : "";
            string sauvegarde;
            try
            {
                EcrireHauteur(cfg.Folder, hauteur);
                sauvegarde = " Enregistrée dans config.toml.";
            }
            catch (Exception ex)
            {
                Log.Warn($"Hauteur de survol : écriture de config.toml impossible — {ex.Message}");
                sauvegarde = " Écriture de config.toml impossible : voir la fenêtre du bot.";
            }
            return $"Hauteur de survol réglée : {hauteur:0.00} m{borne}. Valeur relue : {relue:0.00} m.{sauvegarde}";
        }
        catch (OperationCanceledException)
        {
            return "Délai dépassé : le serveur n'a pas répondu au réglage de la hauteur de survol.";
        }
        catch (Exception ex)
        {
            Log.Warn($"Hauteur de survol : {ex.GetType().Name} — {ex.Message}");
            return "Le réglage de la hauteur de survol a échoué. Voir la fenêtre du bot.";
        }
    }

    /// <summary>
    /// Écrit « hauteur_survol_m » dans la section [avatar] de config.toml : remplace la ligne si elle existe,
    /// ajoute la ligne dans la section sinon, crée la section en fin de fichier si besoin. Le reste du fichier ne change pas.
    /// </summary>
    internal static void EcrireHauteur(string dossier, double metres)
    {
        var chemin = Path.Combine(dossier, "config.toml");
        var texte = File.ReadAllText(chemin, Encoding.UTF8);
        var fin = texte.Contains("\r\n") ? "\r\n" : "\n";
        var lignes = texte.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var ligne = "hauteur_survol_m = " + metres.ToString("0.00", CultureInfo.InvariantCulture);

        var debut = lignes.FindIndex(l => l.Trim() == "[avatar]");
        if (debut < 0)
        {
            while (lignes.Count > 0 && lignes[^1].Trim().Length == 0) lignes.RemoveAt(lignes.Count - 1);
            lignes.Add("");
            lignes.Add("[avatar]");
            lignes.Add(ligne);
        }
        else
        {
            var suite = debut + 1;
            while (suite < lignes.Count && !lignes[suite].TrimStart().StartsWith('[')) suite++;

            var cle = -1;
            for (var i = debut + 1; i < suite; i++)
                if (lignes[i].TrimStart().StartsWith("hauteur_survol_m", StringComparison.Ordinal)) { cle = i; break; }

            if (cle >= 0) lignes[cle] = ligne;
            else lignes.Insert(debut + 1, ligne);
        }

        File.WriteAllText(chemin, string.Join(fin, lignes), new UTF8Encoding(false));
    }
}
