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
    /// Vrai pour tout bot, sauf un personnage enfant (réglage ou nom qui l'indique).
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

    /// <summary>
    /// Lever avec remise en place. Cause probable : Self.Stand() retire seulement l'état « assis » ;
    /// l'avatar reste à l'endroit du siège. Recette : attendre la confirmation du lever,
    /// puis faire un pas d'environ 1 m dans le sens où le bot regarde, et arrêter le trajet.
    /// Non compilé ni testé : API déjà utilisée ailleurs (AutoPilotLocal, AutoPilotCancel, SimRotation).
    /// </summary>
    public static async Task<string> StandAsync(SlSession session, CancellationToken ct)
    {
        var self = session.Client.Self;
        var etaitAssis = self.SittingOn != 0;
        Log.Info($"Lever demandé : SittingOn={self.SittingOn}, position {self.SimPosition}.");
        StopPoses(session);
        // Arrêter aussi toute animation signalée par le bot (pose couchée, pose du siège…),
        // pas seulement celles lancées par !anim ou !poseobjet. Nom d'API à vérifier à la compilation.
        foreach (var anim in self.SignaledAnimations.Keys.ToArray())
            self.AnimationStop(anim, true);
        if (!self.Stand())
            return "Je n'ai pas pu me lever (mises à jour de l'avatar désactivées).";
        if (!etaitAssis)
            return "Je suis debout.";

        // 1. Attendre que le serveur confirme le lever.
        var finLever = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < finLever && self.SittingOn != 0)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(200, ct);
        }
        if (self.SittingOn != 0)
            Log.Warn("Lever : le serveur n'a pas confirmé le lever.");

        // 2. Sortir de l'emplacement du siège : un point à 1 m, dans le sens où le bot regarde.
        var depart = self.SimPosition;
        var r = self.SimRotation;
        var cap = Math.Atan2(2.0 * (r.W * r.Z + r.X * r.Y), 1.0 - 2.0 * (r.Y * r.Y + r.Z * r.Z));
        var cible = new Vector3(depart.X + (float)Math.Cos(cap) * 1.0f, depart.Y + (float)Math.Sin(cap) * 1.0f, depart.Z);
        self.AutoPilotLocal((int)cible.X, (int)cible.Y, cible.Z);

        var finPas = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < finPas)
        {
            ct.ThrowIfCancellationRequested();
            var dx = self.SimPosition.X - depart.X;
            var dy = self.SimPosition.Y - depart.Y;
            if (Math.Sqrt(dx * dx + dy * dy) >= 0.8) break;
            await Task.Delay(250, ct);
        }
        self.AutoPilotCancel();

        // 3. Rebake de l'apparence, le plus proche de « remettre en forme » dans le viewer.
        // Hypothèse à tester : nom d'API à vérifier à la compilation (RequestSetAppearance).
        session.Client.Appearance.RequestSetAppearance(true);
        await Task.Delay(1000, ct);

        // 3 bis. Relancer l'animation de base « debout », comme le viewer après « remettre en forme ».
        // UUID de l'animation Stand, à vérifier à la compilation.
        self.AnimationStart(UUID.Parse("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f"), true);

        // 4. Contrôle final, avec log : encore assis ? où est l'avatar ?
        var apres = self.SimPosition;
        Log.Info($"Lever : SittingOn={self.SittingOn}, départ {depart}, après {apres}, après rebake.");
        if (self.SittingOn != 0)
            return "Je suis encore assis(e) : le lever n'a pas été confirmé.";
        Log.Info("Debout, remis en place après le siège.");
        return "Je suis debout.";
    }

    /// <summary>Lance une animation (UUID) et la mémorise pour pouvoir l'arrêter. Une seule à la fois.</summary>
    public static string StartAnimation(SlSession session, UUID anim, string label,
        [System.Runtime.CompilerServices.CallerMemberName] string origine = "")
    {
        StopPoses(session); // une seule pose à la fois
        session.Client.Self.AnimationStart(anim, true);
        lock (PlayingLock) Playing.Add(anim);
        Log.Info($"Pose lancée ({origine}) : {label}.");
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
