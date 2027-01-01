using LibreMetaverse;
using SLBot.Util;

namespace SLBot.Hud;

/// <summary>Un prim du HUD, avec sa position et sa face « avant » calculées.</summary>
public sealed record HudPrimDto(
    string Id,
    string Nom,
    float X,
    float Y,
    float Z,
    float Sx,
    float Sy,
    float Sz,
    int Face,
    string? Texture,
    string Couleur);

/// <summary>Un HUD attaché (racine + enfants) sur un point d'écran.</summary>
public sealed record HudRacineDto(string Point, string Id, string Nom, IReadOnlyList<HudPrimDto> Prims);

/// <summary>
/// Lecture des HUD portés par le bot : scan des points d'écran, linkset, positions, faces, textures,
/// et clic sur un prim choisi dans la page.
///
/// API vérifiée dans LibreMetaverse 3.5.1 (XML + réflexion, compilation sur une copie) :
///   Client.Network.CurrentSim.ObjectsPrimitives            → prims suivis par le simulateur (LocalID → Primitive)
///   Client.Self.LocalID                                    → LocalID de l'avatar du bot
///   Primitive.PrimData.AttachmentPoint, ParentID, Position, Rotation, Scale, Textures.FaceTextures
///   Client.Objects.ClickObjectAsync(sim, localID, uv, st, face, pos, normale, binormale, ct)
///
/// Hypothèses à vérifier en jeu (marquées dans le code) :
///   - le spectateur regarde dans le sens -X du HUD ;
///   - l'ordre des faces d'un cube SL (face 0 = +X, etc.) ;
///   - les coordonnées de clic UV de ClickObjectAsync sont bien prises en compte par le simulateur.
/// </summary>
public static class HudService
{
    /// <summary>Les points d'écran d'AttachmentPoint (il n'existe pas de « Left » ni « Right » seuls).</summary>
    public static readonly AttachmentPoint[] PointsHud =
    {
        AttachmentPoint.HUDCenter, AttachmentPoint.HUDCenter2,
        AttachmentPoint.HUDTop, AttachmentPoint.HUDTopLeft, AttachmentPoint.HUDTopRight,
        AttachmentPoint.HUDBottom, AttachmentPoint.HUDBottomLeft, AttachmentPoint.HUDBottomRight,
    };

    /// <summary>Direction, dans le repère du HUD, vers le spectateur. Hypothèse : -X. À vérifier en jeu.</summary>
    public static readonly Vector3 DirectionSpectateur = new(-1f, 0f, 0f);

    /// <summary>Normales des 6 faces d'un cube, dans l'ordre supposé des faces SL. À vérifier en jeu.</summary>
    private static readonly Vector3[] NormalesCube =
    {
        new(1f, 0f, 0f), new(0f, 1f, 0f), new(-1f, 0f, 0f),
        new(0f, -1f, 0f), new(0f, 0f, 1f), new(0f, 0f, -1f),
    };

    private sealed record PrimHud(Primitive Prim, Vector3 Position, Quaternion Rotation, int Face);

    private sealed record RacineHud(AttachmentPoint Point, Primitive Racine, IReadOnlyList<PrimHud> Prims);

    /// <summary>Liste les HUD portés, avec les prims de chacun. Liste vide si le bot n'est pas connecté.</summary>
    public static IReadOnlyList<HudRacineDto> Exporter(GridClient client)
    {
        return Scanner(client)
            .Select(r => new HudRacineDto(
                r.Point.ToString(),
                r.Racine.ID.ToString(),
                NomOu(r.Racine),
                r.Prims
                    .Select(Dto)
                    // Ordre de dessin : d'abord le plus lointain (X le plus grand), puis le plus proche.
                    .OrderByDescending(d => d.X)
                    .ToList()))
            .ToList();
    }

    /// <summary>Clic sur un prim : coordonnées (u, v) dans [0, 1] sur la face avant du prim.</summary>
    public static async Task<string> CliquerAsync(GridClient client, string idPrim, float u, float v, CancellationToken ct)
    {
        var sim = client.Network.CurrentSim;
        if (sim is null || !client.Network.Connected)
            return "Le bot n'est pas connecté pour le moment.";

        var cible = Scanner(client).SelectMany(r => r.Prims)
            .FirstOrDefault(p => p.Prim.ID.ToString().Equals(idPrim, StringComparison.OrdinalIgnoreCase));
        if (cible is null)
            return "Prim introuvable : le HUD a peut-être changé. Recharge la page.";

        var uv = new Vector3(Math.Clamp(u, 0f, 1f), Math.Clamp(v, 0f, 1f), 0f);
        await client.Objects.ClickObjectAsync(sim, cible.Prim.LocalID, uv, uv, cible.Face,
            Vector3.Zero, Vector3.Zero, Vector3.Zero, ct);
        Log.Info($"HUD : clic sur « {NomOu(cible.Prim)} » (face {cible.Face}, u={uv.X:0.00} v={uv.Y:0.00}).");
        return $"Clic envoyé sur « {NomOu(cible.Prim)} » (face {cible.Face}).";
    }

    // ------------------------------------------------------------------ scan

    private static List<RacineHud> Scanner(GridClient client)
    {
        var resultat = new List<RacineHud>();
        var sim = client.Network.CurrentSim;
        if (sim is null || !client.Network.Connected) return resultat;

        var moi = client.Self.LocalID;
        var tous = sim.ObjectsPrimitives.Values.ToList();

        foreach (var racine in tous.Where(p => p.ParentID == moi && PointsHud.Contains(p.PrimData.AttachmentPoint)))
        {
            var liste = new List<PrimHud> { Preparer(racine, racine.Position, racine.Rotation) };
            foreach (var enfant in tous.Where(p => p.ParentID == racine.LocalID))
            {
                // Les positions des enfants sont exprimées dans le repère de la racine.
                var position = racine.Position + Vector3.Transform(enfant.Position, Matrix4.CreateFromQuaternion(racine.Rotation));
                var rotation = racine.Rotation * enfant.Rotation;
                liste.Add(Preparer(enfant, position, rotation));
            }
            resultat.Add(new RacineHud(racine.PrimData.AttachmentPoint, racine, liste));
        }
        return resultat;
    }

    /// <summary>Choisit la face tournée vers le spectateur. Un prim non cubique garde la face 0.</summary>
    private static PrimHud Preparer(Primitive prim, Vector3 position, Quaternion rotation)
    {
        var face = 0;
        var faces = prim.Textures?.FaceTextures;
        if (prim.Type == PrimType.Box && faces is not null)
        {
            var meilleur = float.MinValue;
            for (var i = 0; i < Math.Min(faces.Length, NormalesCube.Length); i++)
            {
                var normale = Vector3.Transform(NormalesCube[i], Matrix4.CreateFromQuaternion(rotation));
                var score = Vector3.Dot(normale, DirectionSpectateur);
                if (score > meilleur)
                {
                    meilleur = score;
                    face = i;
                }
            }
        }
        return new PrimHud(prim, position, rotation, face);
    }

    private static HudPrimDto Dto(PrimHud h)
    {
        var p = h.Prim;
        var face = p.Textures?.FaceTextures is { } faces && h.Face < faces.Length ? faces[h.Face] : null;
        var texture = face is not null && face.TextureID != UUID.Zero ? face.TextureID.ToString() : null;
        var couleur = face is null ? "#ffffff" : Couleur(face.RGBA);
        return new HudPrimDto(
            p.ID.ToString(),
            NomOu(p),
            h.Position.X, h.Position.Y, h.Position.Z,
            p.Scale.X, p.Scale.Y, p.Scale.Z,
            h.Face,
            texture,
            couleur);
    }

    private static string NomOu(Primitive p)
    {
        var nom = p.Properties?.Name;
        return string.IsNullOrWhiteSpace(nom) ? "(sans nom)" : nom;
    }

    private static string Couleur(Color4 c)
    {
        static int Octet(float x) => Math.Clamp((int)Math.Round(x * 255f), 0, 255);
        return $"#{Octet(c.R):x2}{Octet(c.G):x2}{Octet(c.B):x2}{Octet(c.A):x2}";
    }
}
