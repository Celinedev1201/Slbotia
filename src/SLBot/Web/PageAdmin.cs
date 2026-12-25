namespace SLBot.Web;

/// <summary>Page d'administration de la base. Tout ce qui vient de la base est affiché avec textContent.</summary>
internal static class PageAdmin
{
    public const string Html = """
<!doctype html>
<html lang="fr">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Base des bots : administration locale</title>
<style>
  :root { --rose: #ff6fa5; --violet: #8b5cf6; --bleu: #38bdf8; --jaune: #facc15; --vert: #34d399; --texte: #2d1b3d; }
  * { box-sizing: border-box; }
  html { min-height: 100%; background: #f3e8ff url("/img/fond-connexion.png") center / cover fixed no-repeat; }
  body { font-family: "Trebuchet MS", system-ui, sans-serif; color: var(--texte); max-width: 74rem; margin: 2rem auto; padding: 1.8rem 2rem 2.2rem; background: rgba(255, 255, 255, .88); border-radius: 24px; box-shadow: 0 20px 60px rgba(95, 40, 140, .25); line-height: 1.5; }
  header { display: flex; gap: 1rem; align-items: center; flex-wrap: wrap; padding-bottom: 1rem; border-bottom: 1px solid rgba(139, 92, 246, .2); }
  h1 { font-size: 2rem; margin: 0; background: linear-gradient(90deg, var(--rose), var(--violet), var(--bleu)); -webkit-background-clip: text; background-clip: text; color: transparent; }
  h1::before { content: ""; display: inline-block; width: 2.2rem; height: 2.2rem; margin-right: .6rem; vertical-align: middle; background: url("/img/icone-bot.png") center / contain no-repeat; }
  h2 { color: var(--violet); font-size: 1.25rem; margin: 0 0 .6rem; }
  h2::before { content: "\2726 "; color: var(--rose); }
  h3 { font-size: 1rem; color: var(--violet); margin: 1.2rem 0 .3rem; padding-top: .9rem; border-top: 1px solid rgba(139, 92, 246, .2); }
  label { font-size: .92rem; font-weight: 600; color: var(--violet); }
  main { display: grid; grid-template-columns: minmax(260px, 360px) 1fr; gap: 1rem; margin-top: 1.2rem; }
  .col { background: #ffffff; border-radius: 18px; box-shadow: 0 8px 24px rgba(139, 92, 246, .15); padding: 1rem 1.2rem; overflow: auto; max-height: 78vh; }
  .ligne { padding: .6rem .7rem; border-radius: 12px; margin-bottom: .3rem; cursor: pointer; transition: background .2s ease; }
  .ligne:hover { background: rgba(255, 111, 165, .08); }
  .ligne.actif { background: linear-gradient(90deg, #e0f7ff, #f3e8ff); }
  .petit { color: #6b5a7b; font-size: .88rem; }
  input, textarea, select { font: inherit; width: 100%; padding: .45rem .7rem; margin: .25rem 0 .7rem; border: 2px solid #c4b5fd; border-radius: 12px; background: #fff; color: var(--texte); transition: border-color .2s ease, box-shadow .2s ease; }
  select { width: auto; border-radius: 999px; }
  textarea { min-height: 7rem; resize: vertical; }
  input:focus, textarea:focus, select:focus { outline: none; border-color: var(--bleu); box-shadow: 0 0 0 4px rgba(56, 189, 248, .25); }
  input[type=checkbox] { width: auto; margin-right: .3rem; }
  .note { display: flex; gap: .5rem; align-items: baseline; flex-wrap: wrap; padding: .6rem 0; border-bottom: 1px dashed rgba(139, 92, 246, .25); }
  .note .texte { flex: 1 1 100%; }
  .arch { color: #9b8fa8; text-decoration: line-through; }
  .ech { border-left: 4px solid var(--bleu); padding: .4rem .8rem; margin: .5rem 0; background: linear-gradient(90deg, #f3f9ff, #faf5ff); border-radius: 0 12px 12px 0; }
  .avert { background: linear-gradient(90deg, #e0f7ff, #f3e8ff); border-radius: 14px; padding: .55rem .9rem; }
  #etat { color: var(--violet); font-size: .95rem; min-height: 1.3rem; font-weight: 700; }
  button { font: inherit; font-weight: 700; font-size: .92rem; padding: .45rem 1rem; margin: .2rem .3rem .2rem 0; border: 0; border-radius: 999px; color: #fff; background: linear-gradient(135deg, var(--rose), var(--violet)); box-shadow: 0 4px 0 rgba(88, 28, 135, .35); cursor: pointer; transition: transform .15s ease, box-shadow .15s ease, filter .15s ease; }
  button:hover { transform: translateY(-2px) scale(1.03); filter: brightness(1.07); }
  button:active { transform: translateY(2px); box-shadow: 0 1px 0 rgba(88, 28, 135, .35); }
  button:focus-visible { outline: 3px solid var(--jaune); outline-offset: 2px; }
  button.danger { background: linear-gradient(135deg, #fb923c, #f43f5e); }
  nav button { background: #fff; color: var(--violet); box-shadow: 0 2px 0 rgba(139, 92, 246, .3); border: 2px solid #c4b5fd; }
  nav button:hover { background: linear-gradient(135deg, var(--bleu), var(--violet)); color: #fff; }
  a { color: var(--violet); font-weight: 700; }
  details.aide { background: #ffffff; border: 2px solid #e9d5ff; border-radius: 18px; padding: .7rem 1.2rem; margin-top: 1rem; }
  details.aide summary { font-weight: 700; cursor: pointer; color: var(--violet); }
  details.aide ol { margin: .6rem 0 .4rem 1.2rem; padding: 0; }
  details.aide li { margin-bottom: .3rem; }
  details.aide p { margin: .4rem 0 0; }
  @media (max-width: 800px) { main { grid-template-columns: 1fr; } body { margin: 1rem; padding: 1.2rem; } }
  @media (prefers-reduced-motion: reduce) { *, *::before, *::after { transition: none !important; } }
</style>
</head>
<body>
<header>
  <h1>Base des bots</h1>
  <label>Bot <select id="bot" style="width:auto"></select></label>
  <nav>
    <button data-onglet="personnes">Personnes</button>
    <button data-onglet="fiches">Fiches</button>
    <button data-onglet="roles">Rôles</button>
  </nav>
  <span id="etat"></span>
</header>
<details class="aide" open>
  <summary>Comment ça marche (étape par étape)</summary>
  <ol>
    <li>En haut, choisis le bot dont tu veux voir la mémoire (menu « Bot »).</li>
    <li>Onglet <b>Personnes</b> : clique sur quelqu’un à gauche pour voir ce que le bot sait de lui, ses notes et ses échanges.</li>
    <li>Onglet <b>Fiches</b> : clique sur une fiche pour la modifier, ou sur « + Nouvelle fiche ». Change le texte, puis clique sur « Enregistrer ».</li>
    <li>Onglet <b>Rôles</b> : clique sur une version, puis sur « Activer cette version » pour changer la personnalité du bot.</li>
  </ol>
  <p class="petit">Les changements comptent dès le prochain message du bot. Rien à redémarrer.</p>
</details>
<main>
  <section class="col" id="gauche"></section>
  <section class="col" id="droite"></section>
</main>
<script>
const H = { 'Content-Type': 'application/json', 'X-SLBot-Admin': '1' };
const $ = (id) => document.getElementById(id);
const etat = $('etat'), gauche = $('gauche'), droite = $('droite'), selBot = $('bot');
let onglet = 'personnes', personneId = null, ficheId = null, archives = false, filtre = '', canalFiltre = '';

function el(tag, texte, classe) {
  const e = document.createElement(tag);
  if (texte !== undefined && texte !== null) e.textContent = String(texte);
  if (classe) e.className = classe;
  return e;
}
function bouton(texte, quand, classe) {
  const b = el('button', texte);
  if (classe) b.className = classe;
  b.onclick = quand;
  return b;
}
async function api(methode, url, corps) {
  const r = methode === 'POST'
    ? await fetch(url, { method: 'POST', headers: H, body: JSON.stringify(corps || {}) })
    : await fetch(url);
  const d = await r.json().catch(() => ({ erreur: 'Réponse illisible.' }));
  if (!r.ok) throw new Error(d.erreur || ('Erreur ' + r.status));
  return d;
}
async function faire(fn, ok) {
  try { const r = await fn(); if (ok) etat.textContent = ok; return r; }
  catch (e) { etat.textContent = e.message; }
}
const bot = () => selBot.value;

async function demarrer() {
  try {
    const bots = await api('GET', '/api/bots');
    selBot.textContent = '';
    for (const b of bots) { const o = el('option', b.nom); o.value = b.id; selBot.appendChild(o); }
    if (!bots.length) { etat.textContent = 'Aucun bot trouvé. Mets ton bot dans le dossier « bots » (par exemple bots\\Motoh), puis relance Admin-base.bat.'; return; }
    afficher();
  } catch (e) { etat.textContent = e.message; }
}
selBot.onchange = () => { personneId = null; ficheId = null; afficher(); };
document.querySelectorAll('nav button').forEach((b) => {
  b.onclick = () => { onglet = b.dataset.onglet; personneId = null; ficheId = null; afficher(); };
});
function afficher() {
  droite.textContent = '';
  if (!bot()) { etat.textContent = 'Choisis un bot dans le menu « Bot » en haut.'; return; }
  if (onglet === 'personnes') listePersonnes();
  else if (onglet === 'fiches') listeFiches();
  else listeRoles();
}

// ------------------------------------------------------------ personnes

function listePersonnes() {
  gauche.textContent = '';
  gauche.appendChild(el('p', 'Une personne = quelqu’un qui parle au bot. Pour chacune, le bot garde des notes, un résumé de 10 lignes et le journal de ses échanges.', 'petit'));
  gauche.appendChild(bouton('+ Nouvelle personne', () => { personneId = null; formPersonneNouvelle(); }));
  for (const [libelle, canal] of [['Tous les dialogues', ''], ['Chat local', 'local'], ['IM', 'IM']]) {
    const lien = el('a', libelle + ' (.txt)');
    lien.href = `/api/dialogues.txt?bot=${bot()}` + (canal ? `&canal=${canal}` : '');
    lien.style.display = 'block'; lien.style.margin = '.3rem 0';
    gauche.appendChild(lien);
  }
  const q = el('input'); q.placeholder = 'Chercher (nom, surnom)…'; q.value = filtre;
  const lab = el('label'); const cb = el('input'); cb.type = 'checkbox'; cb.checked = archives; cb.style.width = 'auto';
  lab.append(cb, document.createTextNode(' Voir les archivées'));
  const liste = el('div');
  gauche.append(q, lab, liste);
  q.oninput = () => { filtre = q.value; remplir(); };
  cb.onchange = () => { archives = cb.checked; remplir(); };
  async function remplir() {
    liste.textContent = '';
    const ps = await faire(() => api('GET', `/api/personnes?bot=${bot()}&archives=${archives ? 1 : 0}&q=${encodeURIComponent(filtre)}`));
    if (!ps) return;
    if (!ps.length) liste.appendChild(el('p', 'Aucune personne.', 'petit'));
    for (const p of ps) {
      const d = el('div', null, 'ligne' + (p.id === personneId ? ' actif' : ''));
      d.appendChild(el('div', (p.affiche || p.compte || p.avatar) + (p.surnom ? ' « ' + p.surnom + ' »' : '')));
      d.appendChild(el('div', `${p.notes} note(s) · ${p.conversations} conv. · vu ${p.derniere_vue.slice(0, 10)}`, 'petit'));
      d.onclick = () => { personneId = p.id; remplir(); fichePersonne(); };
      liste.appendChild(d);
    }
  }
  remplir();
}

async function fichePersonne() {
  const p = await faire(() => api('GET', `/api/personne?id=${personneId}`));
  if (!p) return;
  droite.textContent = '';
  droite.appendChild(el('h2', p.affiche || p.compte || p.avatar));
  droite.appendChild(el('p', 'Tout ce que le bot sait de cette personne. Les notes et le résumé servent à ce que le bot lui réponde juste, la prochaine fois.', 'petit'));
  droite.appendChild(el('p', `Compte : ${p.compte || '—'} · Avatar : ${p.avatar} · Première vue : ${p.premiere_vue.slice(0, 10)} · Conversations : ${p.conversations}`, 'petit'));
  if (p.archivee) droite.appendChild(el('p', 'Cette personne est archivée : le bot ne s’en sert plus.', 'avert'));

  droite.appendChild(el('h3', 'Identité'));
  const cpt = el('input'); cpt.value = p.compte; cpt.placeholder = 'Nom d’utilisateur SL (ex. alice.resident)';
  const aff = el('input'); aff.value = p.affiche; aff.placeholder = 'Nom affiché';
  const sur = el('input'); sur.value = p.surnom; sur.placeholder = 'Surnom donné par le bot';
  droite.append(el('label', 'Nom d’utilisateur'), cpt, el('label', 'Nom affiché'), aff, el('label', 'Surnom'), sur);
  droite.appendChild(bouton('Enregistrer la personne', () => faire(() => api('POST', '/api/personne/modifier', { id: personneId, compte: cpt.value, affiche: aff.value, surnom: sur.value }), 'Personne enregistrée.').then(fichePersonne)));

  droite.appendChild(el('h3', 'Résumé (10 lignes au plus)'));
  const ta = el('textarea'); ta.value = p.resume;
  droite.appendChild(ta);
  droite.appendChild(el('p', p.resume_manuel ? 'Résumé modifié à la main : il n’est plus regénéré automatiquement.' : 'Résumé généré à partir des notes. Il se met à jour à chaque nouvelle note.', 'petit'));
  droite.appendChild(bouton('Enregistrer le résumé', () => faire(() => api('POST', '/api/personne/resume', { id: personneId, texte: ta.value }), 'Résumé enregistré.').then(fichePersonne)));

  droite.appendChild(el('h3', 'Notes'));
  droite.appendChild(el('p', 'Les notes sont ce que le bot retient de cette personne. Archiver cache une note, Supprimer l’efface pour de bon.', 'petit'));
  const nouvelle = el('input'); nouvelle.placeholder = 'Nouvelle note (ex. aime le thé vert)';
  droite.appendChild(nouvelle);
  droite.appendChild(bouton('Ajouter la note', () => faire(() => api('POST', '/api/note/nouvelle', { personne: personneId, texte: nouvelle.value }), 'Note ajoutée.').then(fichePersonne)));
  if (!p.notes.length) droite.appendChild(el('p', 'Aucune note.', 'petit'));
  for (const n of p.notes) {
    const row = el('div', null, 'note');
    row.appendChild(el('span', n.texte, 'texte' + (n.archivee ? ' arch' : '')));
    row.appendChild(el('span', (n.origine === 'ia' ? 'écrite par l’IA' : 'donnée par le propriétaire') + ' · ' + n.cree_le.slice(0, 10), 'petit'));
    row.appendChild(bouton('Modifier', () => {
      const t = prompt('Texte de la note :', n.texte);
      if (t !== null) faire(() => api('POST', '/api/note', { id: n.id, texte: t }), 'Note modifiée.').then(fichePersonne);
    }));
    row.appendChild(bouton(n.archivee ? 'Remettre' : 'Archiver', () =>
      faire(() => api('POST', '/api/note', { id: n.id, archivee: !n.archivee }), 'Note mise à jour.').then(fichePersonne)));
    row.appendChild(bouton('Supprimer', () => {
      if (!confirm('Supprimer cette note pour de bon ?')) return;
      faire(() => api('POST', '/api/note/effacer', { id: n.id }), 'Note supprimée.').then(fichePersonne);
    }, 'danger'));
    droite.appendChild(row);
  }

  droite.appendChild(el('h3', 'Derniers échanges (journal complet)'));
  if (!p.echanges.length) droite.appendChild(el('p', 'Aucun échange enregistré.', 'petit'));
  const filtreCanal = el('select');
  for (const [v, t] of [['', 'Tous les canaux'], ['local', 'Chat local seulement'], ['IM', 'IM seulement']]) {
    const o = el('option', t); o.value = v; if (v === canalFiltre) o.selected = true; filtreCanal.appendChild(o);
  }
  filtreCanal.onchange = () => { canalFiltre = filtreCanal.value; fichePersonne(); };
  droite.appendChild(el('label', 'Filtrer les échanges par canal'));
  droite.appendChild(filtreCanal);
  for (const e of p.echanges.filter((e) => !canalFiltre || e.canal === canalFiltre)) {
    const b = el('div', null, 'ech');
    b.appendChild(el('div', `${e.cree_le.slice(0, 16).replace('T', ' ')} · ${e.canal}`, 'petit'));
    b.appendChild(el('div', 'Reçu : ' + e.recu));
    b.appendChild(el('div', 'Répondu : ' + e.repondu));
    if (e.resume) b.appendChild(el('div', 'Résumé : ' + e.resume.replace(/\n/g, ' / '), 'petit'));
    b.appendChild(bouton('Supprimer cet échange', () => {
      if (!confirm('Supprimer cet échange du journal ?')) return;
      faire(() => api('POST', '/api/echange/effacer', { id: e.id }), 'Échange supprimé.').then(fichePersonne);
    }, 'danger'));
    droite.appendChild(b);
  }

  const bas = el('p');
  bas.appendChild(bouton(p.archivee ? 'Restaurer' : 'Archiver', () => {
    if (!p.archivee && !confirm('Archiver cette personne ? Ses notes et ses échanges restent dans la base.')) return;
    faire(() => api('POST', '/api/personne/archiver', { id: personneId, archivee: !p.archivee }), 'Fait.')
      .then(() => { listePersonnes(); fichePersonne(); });
  }));
  for (const [libelle, canal] of [['Dialogues (tout)', ''], ['Chat local', 'local'], ['IM', 'IM']]) {
    const lien = el('a', libelle + ' (.txt)');
    lien.href = `/api/dialogues.txt?personne=${personneId}` + (canal ? `&canal=${canal}` : '');
    lien.style.marginRight = '.8rem';
    bas.appendChild(lien);
  }
  const exp = el('a', 'Exporter (JSON)');
  exp.href = `/api/personne/export?id=${personneId}`; exp.style.marginLeft = '.6rem';
  bas.appendChild(exp);
  if (p.archivee) bas.appendChild(bouton('Effacer définitivement', () => {
    if (!confirm('Effacer définitivement cette personne, ses notes et ses échanges ? C’est impossible à annuler.')) return;
    faire(() => api('POST', '/api/personne/effacer', { id: personneId }), 'Personne effacée.')
      .then(() => { personneId = null; listePersonnes(); droite.textContent = ''; });
  }, 'danger'));
  droite.appendChild(bas);
}

// ------------------------------------------------------------ fiches

async function listeFiches() {
  gauche.textContent = '';
  gauche.appendChild(el('p', 'Une fiche = un texte qui décrit un personnage, un lieu ou un sujet dont le bot peut parler. Le bot la lit quand ce personnage est cité ou présent dans la conversation.', 'petit'));
  gauche.appendChild(bouton('+ Nouvelle fiche', () => { ficheId = null; formFiche({ titre: '', noms: '', texte: '' }); }));
  const fs = await faire(() => api('GET', `/api/fiches?bot=${bot()}`));
  if (!fs) return;
  if (!fs.length) gauche.appendChild(el('p', 'Aucune fiche pour ce bot.', 'petit'));
  for (const f of fs) {
    const d = el('div', null, 'ligne' + (f.id === ficheId ? ' actif' : ''));
    d.appendChild(el('div', f.titre));
    d.appendChild(el('div', f.noms || '(pas de noms)', 'petit'));
    d.onclick = () => { ficheId = f.id; formFiche(f); listeFiches(); };
    gauche.appendChild(d);
  }
}
function formFiche(f) {
  droite.textContent = '';
  droite.appendChild(el('h2', ficheId ? 'Modifier la fiche' : 'Nouvelle fiche'));
  droite.appendChild(el('p', 'Pour modifier une fiche : change les champs ci-dessous, puis clique sur « Enregistrer ». Pour en créer une, remplis les trois champs.', 'petit'));
  const t = el('input'); t.value = f.titre;
  const n = el('input'); n.value = f.noms;
  const x = el('textarea'); x.value = f.texte;
  droite.append(
    el('label', 'Titre : le nom du personnage ou du lieu (unique pour ce bot)'), t,
    el('label', 'Noms : autres noms pour le désigner, séparés par des virgules (nom d’utilisateur, surnom)'), n,
    el('label', 'Texte : ce que le bot doit savoir sur lui (ce qu’il est, ce qu’il aime, ce qu’il a vécu…)'), x);
  droite.appendChild(bouton('Enregistrer', () =>
    faire(() => api('POST', '/api/fiche', { bot: bot(), id: ficheId || 0, titre: t.value, noms: n.value, texte: x.value }), 'Fiche enregistrée.')
      .then(listeFiches)));
  if (ficheId) droite.appendChild(bouton('Supprimer', () => {
    if (!confirm('Supprimer cette fiche ?')) return;
    faire(() => api('POST', '/api/fiche/supprimer', { id: ficheId }), 'Fiche supprimée.')
      .then(() => { ficheId = null; droite.textContent = ''; listeFiches(); });
  }, 'danger'));
}

// ------------------------------------------------------------ rôles

function champsDeclencheurs(noms, mots) {
  const a = el('textarea'); a.value = noms || ''; a.rows = 3;
  const b = el('textarea'); b.value = mots || ''; b.rows = 3;
  return { a, b, noeuds: [
    el('p', 'Noms qui font répondre le bot, un par ligne. Vide = on garde les noms de base du bot (config.toml).', 'petit'),
    el('label', 'Noms et triggers d’appel'), a,
    el('p', 'Mots qui basculent le bot en mode intime, un par ligne. Vide = on garde ceux de bots.toml.', 'petit'),
    el('label', 'Mots du mode intime'), b] };
}
async function listeRoles() {
  gauche.textContent = '';
  const rs = await faire(() => api('GET', `/api/roles?bot=${bot()}`));
  if (!rs) return;
  gauche.appendChild(el('p', 'Un rôle = la personnalité du bot. Clique sur une version pour la lire. La version marquée « active » est celle que le bot joue.', 'petit'));
  if (!rs.length) gauche.appendChild(el('p', 'Aucun rôle pour ce bot. Il apparaît au démarrage du bot, à partir de persona.txt.', 'petit'));
  for (const r of rs) {
    const d = el('div', null, 'ligne' + (r.actif ? ' actif' : ''));
    d.appendChild(el('div', `Version ${r.version} · ${r.nom}${r.actif ? ' (active)' : ''}`));
    d.appendChild(el('div', r.cree_le.slice(0, 16).replace('T', ' '), 'petit'));
    d.onclick = () => detailRole(r);
    gauche.appendChild(d);
  }
  droite.textContent = '';
  droite.appendChild(el('h2', 'Nouvelle version du rôle'));
  droite.appendChild(el('p', 'Un rôle = la personnalité que joue le bot (par exemple musicien, Krampus ou Père Noël). Un seul rôle est actif à la fois : c’est celui que joue le bot. Pour créer un rôle, écris son texte ci-dessous et clique sur « Créer et activer ». Le nouveau remplace l’ancien, qui reste dans la liste à gauche.', 'petit'));
  const nom = el('input'); nom.placeholder = 'Nom de la version (ex. « été »)';
  const txt = el('textarea');
  const decNouveau = champsDeclencheurs('', '');
  droite.append(el('label', 'Nom'), nom, el('label', 'Persona (texte du personnage)'), txt, ...decNouveau.noeuds);
  droite.appendChild(bouton('Créer et activer', () =>
    faire(() => api('POST', '/api/role/nouveau', { bot: bot(), nom: nom.value, persona: txt.value, noms: decNouveau.a.value, mots: decNouveau.b.value }), 'Nouvelle version active.')
      .then(listeRoles)));
  droite.appendChild(bouton('Créer sans activer', () =>
    faire(() => api('POST', '/api/role/nouveau', { bot: bot(), nom: nom.value, persona: txt.value, activer: false, noms: decNouveau.a.value, mots: decNouveau.b.value }), 'Version créée, pas activée.')
      .then(listeRoles)));
  droite.appendChild(el('p', 'Une seule version est active à la fois. Les anciennes restent réactivables.', 'petit'));
}
function detailRole(r) {
  droite.textContent = '';
  droite.appendChild(el('h2', `Version ${r.version} : ${r.nom}`));
  droite.appendChild(el('p', r.actif ? 'Version active : c’est celle que le bot joue en ce moment.' : 'Version inactive : le bot ne la joue pas. Clique sur « Activer » pour la mettre en service.', 'petit'));
  const n = el('input'); n.value = r.nom;
  const x = el('textarea'); x.value = r.persona;
  const dec = champsDeclencheurs(r.noms, r.mots);
  droite.append(el('label', 'Nom de la version'), n, el('label', 'Persona (texte du personnage)'), x, ...dec.noeuds);
  droite.appendChild(bouton('Enregistrer les modifications', () =>
    faire(() => api('POST', '/api/role/modifier', { id: r.id, nom: n.value, persona: x.value, noms: dec.a.value, mots: dec.b.value }), 'Rôle enregistré.').then(listeRoles)));
  if (!r.actif) droite.appendChild(bouton('Activer cette version', () =>
    faire(() => api('POST', '/api/role/activer', { bot: bot(), id: r.id }), 'Version activée.').then(listeRoles)));
  if (r.actif) droite.appendChild(bouton('Désactiver ce rôle', () => {
    if (!confirm('Désactiver ce rôle ? Le bot jouera alors persona.txt tant qu’aucun autre rôle n’est activé.')) return;
    faire(() => api('POST', '/api/role/desactiver', { bot: bot(), id: r.id }), 'Rôle désactivé.').then(listeRoles);
  }, 'danger'));
  if (!r.actif) droite.appendChild(bouton('Supprimer cette version', () => {
    if (!confirm('Supprimer cette version du rôle ? Les notes et échanges qui s’y rattachent gardent leur texte.')) return;
    faire(() => api('POST', '/api/role/supprimer', { id: r.id }), 'Version supprimée.').then(listeRoles);
  }, 'danger'));
}

function formPersonneNouvelle() {
  droite.textContent = '';
  droite.appendChild(el('h2', 'Nouvelle personne'));
  droite.appendChild(el('p', 'Ajoute quelqu’un que le bot doit connaître. L’identifiant d’avatar (UUID) est obligatoire. Le nom d’utilisateur et le nom affiché sont facultatifs.', 'petit'));
  const av = el('input'); av.placeholder = 'Identifiant d’avatar (UUID)';
  const cpt = el('input'); cpt.placeholder = 'Nom d’utilisateur SL';
  const aff = el('input'); aff.placeholder = 'Nom affiché';
  const sur = el('input'); sur.placeholder = 'Surnom';
  droite.append(el('label', 'Identifiant d’avatar'), av, el('label', 'Nom d’utilisateur'), cpt, el('label', 'Nom affiché'), aff, el('label', 'Surnom'), sur);
  droite.appendChild(bouton('Créer la personne', () =>
    faire(() => api('POST', '/api/personne/nouvelle', { bot: bot(), avatar: av.value, compte: cpt.value, affiche: aff.value, surnom: sur.value }), 'Personne créée.')
      .then((r) => { if (r) { personneId = r.id; onglet = 'personnes'; listePersonnes(); fichePersonne(); } })));
}

demarrer();
</script>
</body>
</html>
""";
}
