using LibreMetaverse;
using SLBot.Config;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// AO : animations automatiques. Optionnel : sans dossier #AO (avec au moins un set) dans l'inventaire,
/// rien ne s'active et ce n'est pas une erreur.
///   Assis  → une animation dont le nom contient « sit » (jouée une fois).
///   Debout → les animations dont le nom contient « stand », qui tournent toutes les 60 secondes.
/// Commande : !animauto on | off | etat.
/// Les animations viennent du premier set (ordre alphabétique) de #AO. Les liens (Link) ne sont pas suivis :
/// seules les vraies animations sont prises.
/// Marche : détectée par l'animation de marche par défaut de Second Life (UUID à vérifier en jeu).
/// Quand le bot marche, on joue la première animation du sous-dossier « Walking » du set, s'il existe ;
/// sinon on ne fait rien. Quand il s'arrête, on reprend la pose debout ou assise.
/// Mêmes garde-fous que Posture : jamais pour un personnage enfant.
/// API utilisée (vérifiée dans la doc XML de LibreMetaverse 3.5.1) : Client.Objects.AvatarSitChanged,
/// Client.Avatars.AvatarAnimation (e.AvatarID, e.Animations, animation.AnimationID), Client.Self.SittingOn,
/// Posture.StartAnimation / StopPoses (qui appellent Self.AnimationStart / AnimationStop).
/// Non vérifié en jeu.
/// </summary>
public sealed class AoBot : IDisposable
{
    public static readonly TimeSpan IntervalleDebout = TimeSpan.FromSeconds(60);
    private static readonly string[] DossiersPossibles = { "#AO", "AO" };
    private const int TentativesChargement = 6;
    private static readonly TimeSpan DelaiChargement = TimeSpan.FromSeconds(10);
    // Animation de marche par défaut de Second Life. UUID NON VÉRIFIÉ : à confirmer en jeu.
    private static readonly UUID MarcheParDefaut = UUID.Parse("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0");

    private readonly SlSession _session;
    private readonly bool _permis;
    private readonly object _verrou = new();
    private readonly System.Threading.Timer _minuteur;
    private List<InventoryItem> _assis = new();
    private List<InventoryItem> _debout = new();
    private List<InventoryItem> _marche = new();
    private bool _enMarche;
    private bool _assisConnu;
    private string _nomSet = "";
    private bool _charge;
    private bool _actif = true;
    private int _suivant;
    private bool _jouePose;
    private bool _demarre;

    public AoBot(SlSession session, BotConfig cfg)
    {
        _session = session;
        _permis = Posture.IsAllowed(cfg);
        _minuteur = new System.Threading.Timer(_ => Tic(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Lit l'inventaire en arrière-plan puis applique l'état courant (assis ou debout).</summary>
    public void Start(CancellationToken ct)
    {
        if (!_permis || _demarre) return;
        _demarre = true;
        _session.Client.Objects.AvatarSitChanged += OnSitChanged;
        _session.Client.Avatars.AvatarAnimation += OnAvatarAnimation;
        _ = ChargerAsync(ct);
    }

    /// <summary>Commande !animauto : on, off, etat. Renvoie la réponse au propriétaire.</summary>
    public string Commande(string arg)
    {
        if (!_permis) return "AO indisponible pour ce bot.";
        var a = arg.Trim().ToLowerInvariant();
        lock (_verrou)
        {
            switch (a)
            {
                case "on":
                    if (!_charge) return AucunAo();
                    _actif = true;
                    Rafraichir();
                    return "AO activé. " + Resume();
                case "off":
                    _actif = false;
                    _enMarche = false;
                    ArreterMinuteur();
                    ArreterPose();
                    return "AO désactivé. Les poses se font à la main (!assis, !debout, !anim).";
                case "":
                case "etat":
                    return _charge ? $"AO {(_actif ? "activé" : "désactivé")}. {Resume()}" : AucunAo();
                default:
                    return "Utilisation : !animauto on, !animauto off, !animauto etat.";
            }
        }
    }

    private async Task ChargerAsync(CancellationToken ct)
    {
        try
        {
            for (var essai = 1; ; essai++)
            {
                try
                {
                    await LireInventaireAsync(ct);
                    return;
                }
                catch (InvalidOperationException) when (essai < TentativesChargement)
                {
                    // Inventaire pas encore chargé : on réessaie.
                    await Task.Delay(DelaiChargement, ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Déconnexion : rien à faire.
        }
        catch (Exception ex)
        {
            Log.Warn($"AO : lecture de l'inventaire impossible : {ex.Message}");
        }
    }

    private async Task LireInventaireAsync(CancellationToken ct)
    {
        var client = _session.Client;
        InventoryBase? racine = null;
        // Au moment de la connexion, la lecture de l'inventaire peut échouer une fois : on réessaie (3 essais au total).
        for (var essai = 1; essai <= 3 && racine is not InventoryFolder; essai++)
        {
            if (essai > 1)
            {
                Log.Info($"AO : nouvel essai de lecture de #AO ({essai}/3).");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            foreach (var nom in DossiersPossibles)
            {
                racine = await Inventaire.ResoudreAsync(client, nom, ct);
                if (racine is InventoryFolder) break;
            }
        }
        if (racine is not InventoryFolder dossierAo)
        {
            Log.Info("AO : pas de dossier #AO dans l'inventaire, rien à activer.");
            return;
        }

        var sets = (await Inventaire.ListerDossierAsync(client, dossierAo.UUID, ct))
            .OfType<InventoryFolder>()
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (sets.Count == 0)
        {
            Log.Info("AO : le dossier #AO ne contient aucun set (sous-dossier), rien à activer.");
            return;
        }

        var set = sets[0];
        var animations = (await Inventaire.ListerDossierAsync(client, set.UUID, ct))
            .OfType<InventoryItem>()
            .Where(i => i.AssetType == AssetType.Animation)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var assis = animations.Where(i => i.Name.Contains("sit", StringComparison.OrdinalIgnoreCase)).ToList();
        var debout = animations.Where(i => i.Name.Contains("stand", StringComparison.OrdinalIgnoreCase)).ToList();
        var dossierMarche = (await Inventaire.ListerDossierAsync(client, set.UUID, ct))
            .OfType<InventoryFolder>()
            .FirstOrDefault(d => d.Name.Equals("Walking", StringComparison.OrdinalIgnoreCase));
        var marche = dossierMarche is null ? new List<InventoryItem>() : (await Inventaire.ListerDossierAsync(client, dossierMarche.UUID, ct))
            .OfType<InventoryItem>()
            .Where(i => i.AssetType == AssetType.Animation)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (_verrou)
        {
            _assis = assis;
            _debout = debout;
            _marche = marche;
            _nomSet = set.Name;
            _suivant = 0;
            _charge = true;
        }
        Log.Info($"AO chargé : set « {set.Name} », {debout.Count} debout, {assis.Count} assis.");
        RafraichirSecurise();
    }

    // L'événement vient de tous les avatars : on n'agit que si NOTRE état assis/debout a changé.
    private void OnSitChanged(object? sender, AvatarSitChangedEventArgs e)
    {
        if ((_session.Client.Self.SittingOn != 0) == _assisConnu) return;
        RafraichirSecurise();
    }

    // Marche : si l'animation de marche par défaut apparaît sur notre avatar, on joue la marche ;
    // quand elle disparaît, on reprend la pose debout ou assise.
    private void OnAvatarAnimation(object? sender, AvatarAnimationEventArgs e)
    {
        try
        {
            lock (_verrou)
            {
                if (!_charge || !_actif || e.AvatarID != _session.Client.Self.AgentID) return;
                var marche = e.Animations.Any(a => a.AnimationID == MarcheParDefaut);
                if (marche && !_enMarche)
                {
                    if (_marche.Count == 0) return; // pas de dossier Walking : on ne fait rien
                    _enMarche = true;
                    ArreterMinuteur();
                    Jouer(_marche[0]);
                }
                else if (!marche && _enMarche)
                {
                    _enMarche = false;
                    Rafraichir();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"AO : {ex.Message}");
        }
    }

    private void RafraichirSecurise()
    {
        try { Rafraichir(); }
        catch (Exception ex) { Log.Warn($"AO : {ex.Message}"); }
    }

    // Applique l'état courant : assis → pose assise ; debout → rotation des poses debout.
    private void Rafraichir()
    {
        lock (_verrou)
        {
            if (!_charge || !_actif) return;
            _assisConnu = _session.Client.Self.SittingOn != 0;

            if (_assisConnu)
            {
                ArreterMinuteur();
                if (_assis.Count > 0) Jouer(_assis[0]);
                else ArreterPose();
                return;
            }

            if (_enMarche) return; // la marche a sa propre animation

            if (_debout.Count == 0)
            {
                ArreterMinuteur();
                ArreterPose();
                return;
            }

            PasserDebout();
            _minuteur.Change(IntervalleDebout, IntervalleDebout);
        }
    }

    // Déclenché par le minuteur : pose debout suivante, seulement si l'on est debout.
    private void Tic()
    {
        try
        {
            lock (_verrou)
            {
                if (!_charge || !_actif || _enMarche || _debout.Count == 0) return;
                if (_session.Client.Self.SittingOn != 0) return;
                PasserDebout();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"AO : {ex.Message}");
        }
    }

    private void PasserDebout()
    {
        var anim = _debout[_suivant % _debout.Count];
        _suivant++;
        Jouer(anim);
    }

    private void Jouer(InventoryItem anim)
    {
        Posture.StartAnimation(_session, anim.AssetUUID, anim.Name);
        _jouePose = true;
    }

    private void ArreterPose()
    {
        if (!_jouePose) return;
        Posture.StopPoses(_session);
        _jouePose = false;
    }

    private void ArreterMinuteur() => _minuteur.Change(Timeout.Infinite, Timeout.Infinite);

    private string Resume() =>
        $"Set « {_nomSet} » : {_debout.Count} pose(s) debout, {_assis.Count} pose(s) assise(s), {_marche.Count} pose(s) de marche.";

    private static string AucunAo() =>
        "Pas d'AO trouvé dans mon inventaire (il faut un dossier #AO avec au moins un set). Rien à activer.";

    public void Dispose()
    {
        if (_demarre)
        {
            _session.Client.Objects.AvatarSitChanged -= OnSitChanged;
            _session.Client.Avatars.AvatarAnimation -= OnAvatarAnimation;
        }
        _demarre = false;
        _minuteur.Dispose();
    }
}
