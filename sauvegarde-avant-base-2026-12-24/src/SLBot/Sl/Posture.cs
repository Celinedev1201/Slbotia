using System.Text.RegularExpressions;
using LibreMetaverse;
using SLBot.Config;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// S'asseoir, se lever et lancer une animation (poses d'objet, !anim).
/// Ouvert à tous les bots, sauf les personnages enfants et les noms interdits (sans IA).
/// Jamais pour un personnage enfant : ces commandes sont refusées pour tout autre bot.
///
/// API vérifiée dans LibreMetaverse 3.5.1 (bibliothèque décompilée) :
///   Self.RequestSit(objet, décalage)  → paquet AgentRequestSit
///   événement Self.AvatarSitResponse  → le serveur accepte (AvatarSitResponse)
///   Self.Sit()                        → paquet AgentSit (on s'assoit vraiment)
///   Self.SitOnGround(), Self.Stand(), Self.AnimationStart/AnimationStop(uuid, fiable)
///   événement Self.AlertMessage       → messages d'erreur du serveur (ex. « pas de place »)
/// </summary>
public static class Posture
{
    private static readonly string[] ForbiddenNames = { "child", "Kid" };

    /// <summary>
    /// Vrai pour tout bot, sauf un personnage enfant
    /// ni un bot dont le nom évoque Ulrich ou Yulrick.
    /// </summary>
    public static bool IsAllowed(BotConfig cfg)
    {
        if (cfg.MinorCharacter) return false;
        var folder = Path.GetFileName(Path.GetFullPath(cfg.Folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var names = $"{folder} {cfg.DisplayName} {cfg.LoginFirstName} {cfg.LoginLastName}".ToLowerInvariant();
        return !ForbiddenNames.Any(names.Contains);
    }

    // Animations lancées (poses d'objet, !anim), pour pouvoir les arrêter (!debout, !poseobjet stop).
    private static readonly HashSet<UUID> Playing = new();
    private static readonly object PlayingLock = new();

    /// <summary>S'asseoir sur un objet (UUID) : AgentRequestSit → AvatarSitResponse → AgentSit.</summary>
    public static async Task<string> SitOnObjectAsync(SlSession session, UUID target, CancellationToken ct)
    {
        var self = session.Client.Self;
        var accepted = new TaskCompletionSource<AvatarSitResponseEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? alert = null;

        void OnResponse(object? s, AvatarSitResponseEventArgs e)
        {
            if (e.ObjectID == target) accepted.TrySetResult(e);
        }
        void OnAlert(object? s, AlertMessageEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(e.Message)) alert = e.Message.Trim();
        }

        self.AvatarSitResponse += OnResponse;
        self.AlertMessage += OnAlert;
        try
        {
            if (self.SittingOn != 0) self.Stand();
            self.RequestSit(target, Vector3.Zero);
            var done = await Task.WhenAny(accepted.Task, Task.Delay(TimeSpan.FromSeconds(8), ct));
            if (done != accepted.Task)
            {
                ct.ThrowIfCancellationRequested();
                var why = alert is not null
                    ? $"le serveur répond : « {alert} »"
                    : "pas de réponse du serveur (objet introuvable dans cette région, trop loin, ou siège non autorisé)";
                Log.Warn($"S'asseoir sur {target} impossible : {why}.");
                return $"Je n'ai pas pu m'asseoir : {why}.";
            }

            self.Sit();
            Log.Info($"Assis sur l'objet {target}.");
            return "Je suis assis(e).";
        }
        finally
        {
            self.AvatarSitResponse -= OnResponse;
            self.AlertMessage -= OnAlert;
        }
    }

    public static string SitOnGround(SlSession session)
    {
        var self = session.Client.Self;
        if (self.SittingOn != 0) self.Stand();
        self.SitOnGround();
        Log.Info("Assis par terre.");
        return "Je suis assis(e) par terre.";
    }

    public static string Stand(SlSession session)
    {
        StopPoses(session);
        if (!session.Client.Self.Stand())
            return "Je n'ai pas pu me lever (mises à jour de l'avatar désactivées).";
        Log.Info("Debout.");
        return "Je suis debout.";
    }

    /// <summary>Lance une animation (UUID) et la mémorise pour pouvoir l'arrêter. Une seule à la fois.</summary>
    public static string StartAnimation(SlSession session, UUID anim, string label)
    {
        StopPoses(session); // une seule pose à la fois
        session.Client.Self.AnimationStart(anim, true);
        lock (PlayingLock) Playing.Add(anim);
        Log.Info($"Pose lancée : {label}.");
        return $"Animation « {label} » lancée. « !debout » ou « !poseobjet stop » pour arrêter.";
    }

    public static string StopPoses(SlSession session)
    {
        UUID[] list;
        lock (PlayingLock) { list = Playing.ToArray(); Playing.Clear(); }
        foreach (var a in list) session.Client.Self.AnimationStop(a, true);
        return list.Length == 0 ? "Aucune pose en cours." : "Pose arrêtée.";
    }
}
