namespace SLBot.Web;

/// <summary>
/// Page locale du HUD porté : on choisit un point d'écran, la page dessine chaque prim à sa place
/// (projection de face, Y horizontal, Z vertical) avec sa texture, et un clic envoie le prim et la
/// position (u, v) dans la face. Tout ce qui vient du serveur est affiché avec textContent.
/// Même garde-fous que PageInventaire : jeton dans l'URL, écoute sur 127.0.0.1.
/// </summary>
internal static class PageHud
{
    public static string Contenu(string nomBot) => Modele.Replace("{{NOM}}", System.Net.WebUtility.HtmlEncode(nomBot));

    private const string Modele = """
<!doctype html>
<html lang="fr">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>HUD de {{NOM}}</title>
<style>
  body { font-family: system-ui, sans-serif; margin: 1.2rem; background: #fafafa; color: #222; }
  h1 { font-size: 1.2rem; margin: 0 0 .4rem; }
  #aide { color: #777; font-size: .85rem; margin: 0 0 .6rem; max-width: 48rem; }
  nav button { font: inherit; margin: 0 .35rem .35rem 0; padding: .3rem .6rem; border: 1px solid #bbb; background: #fff; border-radius: 4px; cursor: pointer; }
  nav button.actif { background: #1456a3; border-color: #1456a3; color: #fff; }
  #scene { position: relative; width: min(900px, 95vw); height: 520px; margin-top: .5rem; background: #1b1f27; border-radius: 6px; overflow: hidden; }
  .prim { position: absolute; background-size: 100% 100%; background-repeat: no-repeat; box-sizing: border-box; cursor: pointer; outline: 1px dashed rgba(255,255,255,.12); }
  .prim:hover { outline: 2px solid #ffd54a; }
  #etat { min-height: 1.3rem; color: #555; margin-top: .6rem; }
</style>
</head>
<body>
<h1>HUD de {{NOM}}</h1>
<p id="aide">Choisis un point d'écran, puis clique sur la zone à toucher. Les images viennent des textures du HUD. Le sens des faces et le clic sur la texture sont à vérifier en jeu.</p>
<nav id="points"></nav>
<div id="scene"></div>
<div id="etat"></div>
<script>
(function () {
  'use strict';
  var jeton = new URLSearchParams(location.search).get('t') || '';
  var PX = 380;   // pixels par mètre dans la page
  var points = document.getElementById('points');
  var scene = document.getElementById('scene');
  var etat = document.getElementById('etat');

  function url(chemin) {
    return chemin + (chemin.indexOf('?') >= 0 ? '&' : '?') + 't=' + encodeURIComponent(jeton);
  }
  function dire(msg) { etat.textContent = msg; }

  function afficher(hud) {
    scene.textContent = '';
    var W = scene.clientWidth, H = scene.clientHeight;
    hud.prims.forEach(function (p) {
      var d = document.createElement('div');
      d.className = 'prim';
      var w = p.sy * PX, h = p.sz * PX;
      // Vue de face : +Y est à gauche, +Z est en haut.
      var cx = W / 2 - p.y * PX, cy = H / 2 - p.z * PX;
      d.style.left = (cx - w / 2) + 'px';
      d.style.top = (cy - h / 2) + 'px';
      d.style.width = w + 'px';
      d.style.height = h + 'px';
      d.style.background = p.couleur;
      d.title = p.nom;
      if (p.texture) {
        var im = new Image();
        im.onload = function () { d.style.backgroundImage = "url('" + url('/hud/tex/' + p.texture + '.png') + "')"; };
        im.src = url('/hud/tex/' + p.texture + '.png');
      }
      d.addEventListener('click', function (ev) { ev.stopPropagation(); cliquer(p, d, ev); });
      scene.appendChild(d);
    });
  }

  async function cliquer(p, d, ev) {
    var r = d.getBoundingClientRect();
    var u = (ev.clientX - r.left) / r.width;
    var v = 1 - (ev.clientY - r.top) / r.height;   // v vers le haut de la texture
    dire('Clic en cours sur « ' + p.nom + ' »…');
    try {
      var rep = await fetch(url('/api/hud/clic'), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ prim: p.id, u: u, v: v })
      });
      var data = await rep.json().catch(function () { return { message: 'Réponse illisible.' }; });
      dire(data.message || 'Terminé.');
    } catch (e) {
      dire('Connexion impossible.');
    }
  }

  async function charger() {
    dire('Chargement…');
    var data;
    try {
      var rep = await fetch(url('/api/hud'));
      data = await rep.json();
    } catch (e) {
      dire('Connexion impossible.');
      return;
    }
    if (data.erreur) { dire(data.erreur); return; }
    if (!data.huds || data.huds.length === 0) { dire('Aucun HUD porté pour le moment.'); return; }

    points.textContent = '';
    var boutons = [];
    data.huds.forEach(function (hud, i) {
      var b = document.createElement('button');
      b.textContent = hud.point + ' · ' + hud.nom + ' (' + hud.prims.length + ')';
      b.addEventListener('click', function () {
        boutons.forEach(function (x) { x.classList.remove('actif'); });
        b.classList.add('actif');
        afficher(hud);
        dire('');
      });
      boutons.push(b);
      points.appendChild(b);
      if (i === 0) b.click();
    });
  }

  charger();
})();
</script>
</body>
</html>
""";
}
