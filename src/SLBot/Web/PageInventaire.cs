using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LibreMetaverse;
using SLBot.Hud;
using SLBot.Sl;
using SLBot.Util;

namespace SLBot.Web;

/// <summary>
/// Page locale de l'inventaire du bot, servie sur 127.0.0.1 uniquement.
/// Liste les dossiers et objets (avec ce qui est porté) et envoie des actions : porter, attacher au HUD,
/// debout, mettre la tenue, ajouter à la tenue (ces deux dernières avec confirmation).
///
/// Sécurité :
///   - écoute sur 127.0.0.1, jamais sur le réseau ;
///   - l'en-tête Host doit être 127.0.0.1 ou localhost (contre le « DNS rebinding ») ;
///   - chaque requête doit porter le jeton tiré au hasard au démarrage (?t=…), donné au propriétaire
///     par « !page » ; sans lui, rien ne répond ;
///   - pas de CORS : une autre page du navigateur ne peut pas lire la réponse, ni envoyer du JSON ;
///   - les actions exigent Content-Type application/json, une taille limitée, et « confirme » pour la tenue ;
///   - les personnages mineurs sont refusés (le drapeau vient de Inventaire.IsAllowed).
/// Le contenu de la page est écrit avec textContent (pas de HTML venu de l'inventaire).
/// </summary>
public sealed class PageInventaire
{
    private readonly string _nomBot;
    private readonly bool _autorise;
    private readonly SemaphoreSlim _verrou = new(1, 1);
    private HttpListener? _ecoute;
    private CancellationTokenSource? _arret;
    private string _jeton = "";
    private readonly TextureCache _textures;

    public int Port { get; }

    /// <summary>Session courante : mise à jour à chaque « !page », car une reconnexion crée une nouvelle session.</summary>
    public SlSession? Session { get; set; }

    /// <summary>Lien complet à donner au propriétaire. Vaut seulement une fois la page démarrée.</summary>
    public string Lien => $"http://127.0.0.1:{Port}/?t={_jeton}";

    /// <summary>Lien de la page du HUD (mêmes jeton et port que la page d'inventaire).</summary>
    public string LienHud => $"http://127.0.0.1:{Port}/hud?t={_jeton}";

    public PageInventaire(int port, string nomBot, bool autorise, string? dossierCache = null)
    {
        Port = port;
        _nomBot = nomBot;
        _autorise = autorise;
        _textures = new TextureCache(dossierCache ?? Path.Combine(Path.GetTempPath(), "slbotia-hud"));
    }

    /// <summary>Démarre l'écoute si ce n'est pas déjà fait. Lève une exception si le port est refusé.</summary>
    public void Demarrer()
    {
        if (_ecoute is not null) return;

        _jeton = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var ecoute = new HttpListener();
        ecoute.Prefixes.Add($"http://127.0.0.1:{Port}/");
        ecoute.Start();
        _ecoute = ecoute;
        _arret = new CancellationTokenSource();
        var ct = _arret.Token;
        _ = Task.Run(() => BoucleAsync(ecoute, ct));
        Log.Info($"Page d'inventaire démarrée sur 127.0.0.1:{Port}");
    }

    private async Task BoucleAsync(HttpListener ecoute, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await ecoute.GetContextAsync();
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => TraiterAsync(ctx, ct), ct);
        }
    }

    private async Task TraiterAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var rep = ctx.Response;
        try
        {
            var hote = ctx.Request.Headers["Host"] ?? "";
            if (!hote.Equals($"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase)
                && !hote.Equals($"localhost:{Port}", StringComparison.OrdinalIgnoreCase))
            {
                await EnvoyerAsync(rep, 403, "text/plain", "Accès refusé.");
                return;
            }

            var jetonRecu = ctx.Request.QueryString["t"] ?? "";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(jetonRecu), Encoding.UTF8.GetBytes(_jeton)))
            {
                await EnvoyerAsync(rep, 403, "text/plain",
                    "Lien invalide. Demande le lien au bot avec « !page » (depuis le HUD ou en IM).");
                return;
            }

            var route = ctx.Request.Url?.AbsolutePath ?? "/";
            if (ctx.Request.HttpMethod == "POST" && route == "/api/action")
            {
                await ActionAsync(ctx, rep, ct);
                return;
            }
            if (ctx.Request.HttpMethod == "POST" && route == "/api/hud/clic")
            {
                await ClicHudAsync(ctx, rep, ct);
                return;
            }
            if (ctx.Request.HttpMethod != "GET")
            {
                await EnvoyerAsync(rep, 405, "text/plain", "Méthode non permise.");
                return;
            }
            if (route.StartsWith("/hud/tex/", StringComparison.Ordinal) && route.EndsWith(".png", StringComparison.Ordinal))
            {
                await TextureHudAsync(route, rep, ct);
                return;
            }

            switch (route)
            {
                case "/":
                    await EnvoyerAsync(rep, 200, "text/html", PageHtml.Contenu(_nomBot));
                    break;
                case "/hud":
                    await EnvoyerAsync(rep, 200, "text/html", PageHud.Contenu(_nomBot));
                    break;
                case "/api/hud":
                    await EnvoyerAsync(rep, 200, "application/json", HudJson());
                    break;
                case "/api/tenue":
                    // Changement de tenue en cours (vide si aucun) et résultat du dernier.
                    await EnvoyerJsonAsync(rep, 200, new { enCours = Inventaire.EnCours, dernier = Inventaire.DernierResultat });
                    break;
                case "/api/dossier":
                    var corps = await ListerAsync(ctx.Request.QueryString["chemin"] ?? "", ct);
                    await EnvoyerAsync(rep, 200, "application/json", corps);
                    break;
                default:
                    await EnvoyerAsync(rep, 404, "text/plain", "Introuvable.");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Page d'inventaire : {ex.Message}");
            try { await EnvoyerAsync(rep, 500, "text/plain", "Erreur côté bot. Voir la fenêtre du bot."); } catch { }
        }
    }

    // POST /api/action : JSON { "action": "porter|hud|debout|tenue|ajouter", "chemin": "...", "confirme": true|false }
    private async Task ActionAsync(HttpListenerContext ctx, HttpListenerResponse rep, CancellationToken ct)
    {
        if (!_autorise)
        {
            await EnvoyerJsonAsync(rep, 403, new { ok = false, message = "Commande indisponible pour un personnage mineur." });
            return;
        }
        if (!(ctx.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            await EnvoyerJsonAsync(rep, 415, new { ok = false, message = "Type attendu : application/json." });
            return;
        }

        string corps;
        using (var lecteur = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
            corps = await lecteur.ReadToEndAsync(ct);
        if (corps.Length > 4096)
        {
            await EnvoyerJsonAsync(rep, 413, new { ok = false, message = "Requête trop longue." });
            return;
        }

        string action;
        string chemin;
        bool confirme;
        try
        {
            using var doc = JsonDocument.Parse(corps);
            var r = doc.RootElement;
            action = r.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
            chemin = r.TryGetProperty("chemin", out var c) ? c.GetString() ?? "" : "";
            confirme = r.TryGetProperty("confirme", out var f) && f.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            await EnvoyerJsonAsync(rep, 400, new { ok = false, message = "JSON invalide." });
            return;
        }

        var session = Session;
        if (session is null || !session.Client.Network.Connected)
        {
            await EnvoyerJsonAsync(rep, 200, new { ok = false, message = "Le bot n'est pas connecté pour le moment." });
            return;
        }

        await _verrou.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(40));
            var message = await Inventaire.ActionAsync(session, action, chemin, confirme, cts.Token);
            Log.Info($"Page : action « {action} » sur « {chemin} » → {message}");
            await EnvoyerJsonAsync(rep, 200, new { ok = true, message });
        }
        finally
        {
            _verrou.Release();
        }
    }

    // GET /api/hud : les HUD portés, avec leurs prims (position, taille, face, texture, couleur de repli).
    private string HudJson()
    {
        if (!_autorise)
            return JsonSerializer.Serialize(new { erreur = "Commande indisponible pour un personnage mineur." });
        var session = Session;
        if (session is null || !session.Client.Network.Connected)
            return JsonSerializer.Serialize(new { erreur = "Le bot n'est pas connecté pour le moment." });

        var huds = HudService.Exporter(session.Client);
        if (huds.Count == 0)
            return JsonSerializer.Serialize(new { huds, erreur = "Aucun HUD porté par le bot." });
        return JsonSerializer.Serialize(new { huds });
    }

    // GET /hud/tex/{uuid}.png : texture d'un prim du HUD, téléchargée et décodée à la demande.
    private async Task TextureHudAsync(string route, HttpListenerResponse rep, CancellationToken ct)
    {
        var brut = route["/hud/tex/".Length..^".png".Length];
        var session = Session;
        if (!UUID.TryParse(brut, out var id) || session is null || !session.Client.Network.Connected || !_autorise)
        {
            await EnvoyerAsync(rep, 404, "text/plain", "Introuvable.");
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        var chemin = await _textures.ObtenirAsync(session.Client, id, cts.Token);
        if (chemin is null)
        {
            await EnvoyerAsync(rep, 404, "text/plain", "Texture indisponible.");
            return;
        }

        var octets = await File.ReadAllBytesAsync(chemin, ct);
        rep.StatusCode = 200;
        rep.ContentType = "image/png";
        rep.Headers["Cache-Control"] = "private, max-age=3600";
        rep.ContentLength64 = octets.Length;
        await rep.OutputStream.WriteAsync(octets, ct);
        rep.OutputStream.Close();
    }

    // POST /api/hud/clic : JSON { "prim": "uuid", "u": 0..1, "v": 0..1 }
    private async Task ClicHudAsync(HttpListenerContext ctx, HttpListenerResponse rep, CancellationToken ct)
    {
        if (!_autorise)
        {
            await EnvoyerJsonAsync(rep, 403, new { ok = false, message = "Commande indisponible pour un personnage mineur." });
            return;
        }
        if (!(ctx.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            await EnvoyerJsonAsync(rep, 415, new { ok = false, message = "Type attendu : application/json." });
            return;
        }

        string corps;
        using (var lecteur = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
            corps = await lecteur.ReadToEndAsync(ct);
        if (corps.Length > 1024)
        {
            await EnvoyerJsonAsync(rep, 413, new { ok = false, message = "Requête trop longue." });
            return;
        }

        string prim;
        double u;
        double v;
        try
        {
            using var doc = JsonDocument.Parse(corps);
            var r = doc.RootElement;
            prim = r.TryGetProperty("prim", out var p) ? p.GetString() ?? "" : "";
            u = r.TryGetProperty("u", out var pu) && pu.ValueKind == JsonValueKind.Number ? pu.GetDouble() : 0.5;
            v = r.TryGetProperty("v", out var pv) && pv.ValueKind == JsonValueKind.Number ? pv.GetDouble() : 0.5;
        }
        catch (JsonException)
        {
            await EnvoyerJsonAsync(rep, 400, new { ok = false, message = "JSON invalide." });
            return;
        }

        var session = Session;
        if (session is null || !session.Client.Network.Connected)
        {
            await EnvoyerJsonAsync(rep, 200, new { ok = false, message = "Le bot n'est pas connecté pour le moment." });
            return;
        }

        await _verrou.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var message = await HudService.CliquerAsync(session.Client, prim, (float)u, (float)v, cts.Token);
            await EnvoyerJsonAsync(rep, 200, new { ok = true, message });
        }
        catch (Exception ex)
        {
            Log.Warn($"HUD : clic impossible : {ex.Message}");
            await EnvoyerJsonAsync(rep, 500, new { ok = false, message = "Clic impossible. Voir la fenêtre du bot." });
        }
        finally
        {
            _verrou.Release();
        }
    }

    private static Task EnvoyerJsonAsync(HttpListenerResponse rep, int code, object corps) =>
        EnvoyerAsync(rep, code, "application/json", JsonSerializer.Serialize(corps));

    private async Task<string> ListerAsync(string chemin, CancellationToken ct)
    {
        var session = Session;
        if (session is null || !session.Client.Network.Connected)
            return JsonSerializer.Serialize(new { erreur = "Le bot n'est pas connecté pour le moment." });

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var client = session.Client;

        var cible = await Inventaire.ResoudreAsync(client, chemin, cts.Token);
        if (cible is not InventoryFolder dossier)
            return JsonSerializer.Serialize(new { erreur = $"Dossier introuvable : « {chemin} »." });

        var contenu = await Inventaire.ListerDossierAsync(client, dossier.UUID, cts.Token);
        var portes = client.Appearance.GetAttachments().Select(p => p.UUID).ToHashSet();
        var prefixe = chemin.Length == 0 ? "" : chemin + "/";

        var elements = contenu
            .OrderBy(x => x is InventoryFolder ? 0 : 1)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new
            {
                nom = x.Name,
                dossier = x is InventoryFolder,
                type = x is InventoryItem it ? it.AssetType.ToString() : "dossier",
                chemin = prefixe + x.Name,
                porte = x is InventoryItem i && portes.Contains(i.UUID),
            })
            .ToList();

        return JsonSerializer.Serialize(new { chemin, nom = dossier.Name, elements });
    }

    private static async Task EnvoyerAsync(HttpListenerResponse rep, int code, string type, string corps)
    {
        var octets = Encoding.UTF8.GetBytes(corps);
        rep.StatusCode = code;
        rep.ContentType = $"{type}; charset=utf-8";
        rep.Headers["Cache-Control"] = "no-store";
        rep.Headers["X-Content-Type-Options"] = "nosniff";
        rep.Headers["Content-Security-Policy"] = "default-src 'self' 'unsafe-inline'";
        rep.ContentLength64 = octets.Length;
        await rep.OutputStream.WriteAsync(octets);
        rep.OutputStream.Close();
    }
}
