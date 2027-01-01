using LibreMetaverse;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// Déplacement du bot jusqu'à un objet (commande !aller). Ne s'assoit pas : c'est !assis qui s'en charge.
/// Marche jusqu'à environ 1 m de l'objet, sur un point hors de l'eau, puis arrête le trajet.
/// API utilisée : Self.AutoPilotLocal(x, y, z), Self.AutoPilotCancel(), Self.Movement.TurnToward(cible), Self.SimRotation,
/// Network.CurrentSim.ObjectsPrimitives, WaterHeight.
/// Signatures non vérifiées par une compilation.
/// </summary>
public static class Deplacement
{
    /// <summary>Marche vers un objet (UUID). Renvoie une phrase prête pour le chat.</summary>
    public static async Task<string> AllerAsync(SlSession session, UUID objet, CancellationToken ct)
    {
        var self = session.Client.Self;
        if (!TrouverPosition(session, objet, out var cible))
            return "Je ne trouve pas cet objet dans cette région.";

        var sim = session.Client.Network.CurrentSim;
        var eau = sim is null ? 0f : sim.WaterHeight;
        if (cible.Z <= eau)
            return "Je ne peux pas approcher de cet objet, il est dans l'eau.";

        Vector3[] decalages = { new(-1f, 0f, 0f), new(0f, 1f, 0f), new(0f, -1f, 0f), new(1f, 0f, 0f) };
        Vector3? arret = null;
        foreach (var d in decalages)
        {
            var point = cible + d;
            if (point.X < 0f || point.Y < 0f || point.X > 256f || point.Y > 256f) continue;
            if (point.Z <= eau) continue;
            arret = point;
            break;
        }
        if (arret is null)
            return "Je ne peux pas approcher de cet objet, il est dans l'eau.";

        // Visée au sol : X et Y du point choisi, Z du bot (pas la hauteur de l'objet).
        var cap = new Vector3(arret.Value.X, arret.Value.Y, self.SimPosition.Z);
        // Déjà près : inutile de marcher, on ne lance pas le trajet.
        if (DistanceXY(self.SimPosition, cible) <= 1.5f)
            return "Arrivé près de l'objet.";
        // Orienter le corps vers la cible avant de marcher, sinon le bot avance dans une autre direction.
        self.Movement.TurnToward(cap);
        var finOrientation = DateTime.UtcNow.AddSeconds(OrientationMaxSecondes);
        while (DateTime.UtcNow < finOrientation && ErreurCap(self, cap) > ToleranceCap)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(250, ct);
        }
        Log.Info($"Déplacement : orientation vers le cap, écart restant {ErreurCap(self, cap):0.00} rad.");
        self.AutoPilotLocal((int)cap.X, (int)cap.Y, cap.Z);
        Log.Info($"Déplacement vers l'objet {objet} : cap sur {cap}.");

        var fin = DateTime.UtcNow.AddSeconds(40);
        while (DateTime.UtcNow < fin && DistanceXY(self.SimPosition, cible) > 1.5f)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(500, ct);
        }
        self.AutoPilotCancel();

        if (DistanceXY(self.SimPosition, cible) > 1.5f)
            return "Je n'ai pas pu m'approcher : le trajet est trop long ou bloqué.";
        return "Arrivé près de l'objet.";
    }

    /// <summary>Fait pivoter le bot sur place de 90° (gauche ou droite). Arrête d'abord un trajet en cours.</summary>
    public static async Task<string> TournerAsync(SlSession session, bool gauche, CancellationToken ct)
    {
        var self = session.Client.Self;
        self.AutoPilotCancel();

        var r = self.SimRotation;
        var actuel = Math.Atan2(2.0 * (r.W * r.Z + r.X * r.Y), 1.0 - 2.0 * (r.Y * r.Y + r.Z * r.Z));
        // Gauche = +90° (sens anti-horaire vu d'en haut), droite = -90°.
        var voulu = actuel + (gauche ? Math.PI / 2 : -Math.PI / 2);
        var p = self.SimPosition;
        var cap = new Vector3(p.X + (float)Math.Cos(voulu) * 2f, p.Y + (float)Math.Sin(voulu) * 2f, p.Z);

        self.Movement.TurnToward(cap);
        var fin = DateTime.UtcNow.AddSeconds(OrientationMaxSecondes * 2);
        while (DateTime.UtcNow < fin && ErreurCap(self, cap) > ToleranceCap)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(250, ct);
        }
        return ErreurCap(self, cap) <= ToleranceCap
            ? (gauche ? "Je me suis tourné à gauche." : "Je me suis tourné à droite.")
            : "Je n'ai pas réussi à tourner.";
    }

    // Tolérance d'alignement avant de marcher, en radians, et délai maximal d'attente (valeurs non vérifiées).
    private const double ToleranceCap = 0.2;
    private const double OrientationMaxSecondes = 3.0;

    /// <summary>Écart (rad, entre 0 et π) entre le cap du corps et la direction de la cible, en XY.</summary>
    private static double ErreurCap(AgentManager self, Vector3 cible)
    {
        var voulu = Math.Atan2(cible.Y - self.SimPosition.Y, cible.X - self.SimPosition.X);
        var r = self.SimRotation;
        var actuel = Math.Atan2(2.0 * (r.W * r.Z + r.X * r.Y), 1.0 - 2.0 * (r.Y * r.Y + r.Z * r.Z));
        return Math.Abs(Math.IEEERemainder(voulu - actuel, 2.0 * Math.PI));
    }

    /// <summary>Position (repère de la région) d'un objet connu du simulateur. Faux si l'objet est introuvable.</summary>
    public static bool TrouverPosition(SlSession session, UUID objet, out Vector3 position)
    {
        position = Vector3.Zero;
        var sim = session.Client.Network.CurrentSim;
        if (sim is null) return false;
        var prim = sim.ObjectsPrimitives.Values.FirstOrDefault(p => p.ID == objet);
        if (prim is null) return false;
        if (prim.ParentID == 0) { position = prim.Position; return true; }
        var racine = sim.ObjectsPrimitives.Values.FirstOrDefault(p => p.LocalID == prim.ParentID);
        position = racine is null
            ? prim.Position
            : racine.Position + Vector3.Transform(prim.Position, Matrix4.CreateFromQuaternion(racine.Rotation));
        return true;
    }

    /// <summary>Distance horizontale (X, Y) entre deux points, en ignorant la hauteur.</summary>
    public static float DistanceXY(Vector3 a, Vector3 b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}
