namespace SLBot.Web;

/// <summary>Page HTML de l'inventaire. Tout ce qui vient du serveur est affiché avec textContent.</summary>
internal static class PageHtml
{
    public static string Contenu(string nomBot) => Modele.Replace("{{NOM}}", System.Net.WebUtility.HtmlEncode(nomBot));

    private const string Modele = """
<!doctype html>
<html lang="fr">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Inventaire de {{NOM}}</title>
<style>
  body { font-family: system-ui, sans-serif; margin: 1.5rem; background: #fafafa; color: #222; }
  h1 { font-size: 1.3rem; margin: 0 0 .5rem; }
  nav { margin: .5rem 0 1rem; }
  nav button, li button { font: inherit; background: none; border: none; color: #1456a3; cursor: pointer; padding: 0; }
  nav button:hover, li button:hover { text-decoration: underline; }
  ul { list-style: none; padding: 0; margin: 0; max-width: 42rem; }
  li { display: flex; gap: .75rem; align-items: baseline; padding: .35rem .5rem; border-bottom: 1px solid #e5e5e5; }
  .type { color: #777; font-size: .85rem; margin-left: auto; }
  .porte { background: #e6f4ea; color: #1e6b34; font-size: .8rem; padding: 0 .4rem; border-radius: 3px; }
  #etat { color: #777; min-height: 1.2rem; }
  #menu { position: absolute; display: none; background: #fff; border: 1px solid #bbb; border-radius: 4px; box-shadow: 0 2px 8px rgba(0,0,0,.15); padding: .25rem 0; min-width: 14rem; }
  #menu button { display: block; width: 100%; text-align: left; padding: .35rem .75rem; color: #222; }
  #menu button:hover { background: #eef4fb; text-decoration: none; }
  #menu button:disabled { color: #aaa; cursor: default; background: none; }
  #menu hr { border: none; border-top: 1px solid #e5e5e5; margin: .25rem 0; }
</style>
</head>
<body>
<h1>Inventaire de {{NOM}}</h1>
<nav><button id="debout">Stand Up</button></nav>
<nav id="fil"></nav>
<p id="etat"></p>
<ul id="liste"></ul>
<div id="menu"></div>
<script>
  const jeton = new URLSearchParams(location.search).get('t') || '';
  const etat = document.getElementById('etat');
  const fil = document.getElementById('fil');
  const liste = document.getElementById('liste');
  const menu = document.getElementById('menu');
  let courant = '';
  let tenueEnCours = false;   // vrai pendant un changement de tenue : les deux boutons de tenue sont bloqués

  document.getElementById('debout').onclick = () => envoyer('debout', '', false, 'Stand Up');
  document.addEventListener('click', () => { menu.style.display = 'none'; });
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') menu.style.display = 'none'; });

  function ouvrirMenu(ev, el) {
    ev.preventDefault();
    menu.textContent = '';
    const ajouter = (libelle, action, confirmer) => {
      const b = document.createElement('button');
      b.textContent = libelle;
      if (confirmer && tenueEnCours) { b.disabled = true; b.textContent = libelle + ' (changement en cours)'; }
      b.onclick = (e) => { e.stopPropagation(); menu.style.display = 'none'; envoyer(action, el.chemin, confirmer, libelle, el); };
      menu.appendChild(b);
    };
    if (el.dossier) {
      ajouter('Porter le dossier (objets)', 'porter');
      ajouter('Attacher le dossier au HUD', 'hud');
      menu.appendChild(document.createElement('hr'));
      ajouter('Mettre cette tenue (remplace)…', 'tenue', true);
      ajouter('Ajouter à la tenue…', 'ajouter', true);
    } else {
      ajouter('Porter', 'porter');
      ajouter('Attacher au HUD', 'hud');
    }
    menu.style.left = ev.pageX + 'px';
    menu.style.top = ev.pageY + 'px';
    menu.style.display = 'block';
  }

  async function envoyer(action, chemin, avecConfirmation, libelle, el) {
    if (avecConfirmation) {
      const texte = action === 'tenue'
        ? 'Remplacer toute la tenue par le contenu de « ' + (el ? el.nom : chemin) + ' » ? Les vêtements actuels seront retirés.'
        : 'Ajouter les vêtements de « ' + (el ? el.nom : chemin) + ' » à la tenue actuelle ?';
      if (!confirm(texte)) { etat.textContent = 'Annulé.'; return; }
    }
    if (avecConfirmation) return changerTenue(action, chemin);
    etat.textContent = 'Envoi…';
    let reponse;
    try {
      reponse = await fetch('/api/action?t=' + encodeURIComponent(jeton), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ action: action, chemin: chemin, confirme: !!avecConfirmation })
      });
    } catch (e) {
      etat.textContent = 'Le bot ne répond pas.';
      return;
    }
    const donnees = await reponse.json().catch(() => ({ ok: false, message: 'Réponse illisible.' }));
    etat.textContent = donnees.message || ('Erreur ' + reponse.status);
    if (action !== 'debout') charger(courant);
  }

  // Changement de tenue : retour immédiat, boutons bloqués jusqu'à la fin, puis résultat réel du bot.
  async function changerTenue(action, chemin) {
    if (tenueEnCours) { etat.textContent = 'Un changement de tenue est déjà en cours.'; return; }
    tenueEnCours = true;
    etat.textContent = 'Commande reçue, changement de tenue en cours…';
    let message = 'Le bot ne répond pas.';
    try {
      const reponse = await fetch('/api/action?t=' + encodeURIComponent(jeton), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ action: action, chemin: chemin, confirme: true })
      });
      const donnees = await reponse.json();
      message = donnees.message || ('Erreur ' + reponse.status);
      for (;;) {   // la réponse peut arriver avant la fin : attendre la vraie fin
        const suivi = await (await fetch('/api/tenue?t=' + encodeURIComponent(jeton))).json();
        if (!suivi.enCours) { if (message.includes('encore en cours')) message = suivi.dernier; break; }
        await new Promise((r) => setTimeout(r, 2000));
      }
    } catch (e) { /* bot arrêté ou déconnecté : le dernier message reste */ }
    tenueEnCours = false;
    await charger(courant);
    etat.textContent = message;
  }

  async function charger(chemin) {
    courant = chemin;
    etat.textContent = 'Chargement…';
    liste.textContent = '';
    let reponse;
    try {
      reponse = await fetch('/api/dossier?chemin=' + encodeURIComponent(chemin) + '&t=' + encodeURIComponent(jeton));
    } catch (e) {
      etat.textContent = 'Le bot ne répond pas.';
      return;
    }
    const donnees = await reponse.json().catch(() => ({ erreur: 'Réponse illisible.' }));
    if (!reponse.ok || donnees.erreur) {
      etat.textContent = donnees.erreur || ('Erreur ' + reponse.status + ' : ' + (await reponse.text().catch(() => '')));
      return;
    }
    afficher(donnees);
  }

  function afficher(d) {
    fil.textContent = '';
    const racine = document.createElement('button');
    racine.textContent = 'Racine';
    racine.onclick = () => charger('');
    fil.appendChild(racine);
    let cumul = '';
    for (const morceau of (d.chemin ? d.chemin.split('/') : [])) {
      cumul = cumul ? cumul + '/' + morceau : morceau;
      fil.appendChild(document.createTextNode(' / '));
      const b = document.createElement('button');
      b.textContent = morceau;
      const cible = cumul;
      b.onclick = () => charger(cible);
      fil.appendChild(b);
    }

    liste.textContent = '';
    for (const el of d.elements) {
      const li = document.createElement('li');
      li.oncontextmenu = (ev) => ouvrirMenu(ev, el);
      if (el.dossier) {
        const b = document.createElement('button');
        b.textContent = el.nom + '/';
        const cible = el.chemin;
        b.onclick = () => charger(cible);
        li.appendChild(b);
      } else {
        const span = document.createElement('span');
        span.textContent = el.nom;
        li.appendChild(span);
      }
      if (el.porte) {
        const p = document.createElement('span');
        p.className = 'porte';
        p.textContent = 'porté';
        li.appendChild(p);
      }
      const t = document.createElement('span');
      t.className = 'type';
      t.textContent = el.dossier ? 'dossier' : el.type;
      li.appendChild(t);
      liste.appendChild(li);
    }
    etat.textContent = d.elements.length + ' élément(s)';
  }

  charger('');
</script>
</body>
</html>
""";
}
