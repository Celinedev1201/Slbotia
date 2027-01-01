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
    <button data-onglet="textes">Textes</button>
    <button data-onglet="base">Base de données</button>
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
let triListe = 'alpha', pagePersonnes = 1;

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
    if (!bots.length) { etat.textContent = 'Aucun bot trouvé. Mets ton bot dans le dossier « bots » (par exemple bots\\MonBot), puis relance Tout-lancer.bat.'; return; }
    afficher();
  } catch (e) { etat.textContent = e.message; }
}
selBot.onchange = () => { personneId = null; ficheId = null; afficher(); };
document.querySelectorAll('nav button').forEach((b) => {
  b.onclick = () => { onglet = b.dataset.onglet; personneId = null; ficheId = null; afficher(); };
});
function afficher() {
  droite.textContent = '';
  if (onglet !== 'base' && !bot()) { etat.textContent = 'Choisis un bot dans le menu « Bot » en haut.'; return; }
  if (onglet === 'personnes') listePersonnes();
  else if (onglet === 'fiches') listeFiches();
  else if (onglet === 'textes') listeTextes();
  else if (onglet === 'base') listeBase();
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
  const tri = el('select'); tri.style.width = 'auto';
  for (const [valeur, texte] of [['alpha', 'Ordre alphabétique'], ['recent', 'Dernière conversation']]) {
    const o = el('option', texte); o.value = valeur; if (valeur === triListe) o.selected = true; tri.appendChild(o);
  }
  const compte = el('p', null, 'petit');
  const liste = el('div');
  const pages = el('div');
  gauche.append(q, lab, tri, compte, liste, pages);
  q.oninput = () => { filtre = q.value; pagePersonnes = 1; remplir(); };
  cb.onchange = () => { archives = cb.checked; pagePersonnes = 1; remplir(); };
  tri.onchange = () => { triListe = tri.value; pagePersonnes = 1; remplir(); };
  async function remplir() {
    liste.textContent = '';
    pages.textContent = '';
    const r = await faire(() => api('GET', `/api/personnes?bot=${bot()}&archives=${archives ? 1 : 0}&q=${encodeURIComponent(filtre)}&tri=${triListe}&page=${pagePersonnes}&taille=25`));
    if (!r) return;
    pagePersonnes = r.page;
    compte.textContent = `${r.total} personne(s) · page ${r.page} sur ${r.pages}`;
    if (!r.personnes.length) liste.appendChild(el('p', 'Aucune personne.', 'petit'));
    for (const p of r.personnes) {
      const d = el('div', null, 'ligne' + (p.id === personneId ? ' actif' : ''));
      d.appendChild(el('div', (p.affiche || p.compte || p.avatar) + (p.surnom ? ' « ' + p.surnom + ' »' : '')));
      d.appendChild(el('div', `${p.notes} note(s) · ${p.conversations} conv. · vu ${p.derniere_vue.slice(0, 10)}`, 'petit'));
      d.onclick = () => { personneId = p.id; remplir(); fichePersonne(); };
      liste.appendChild(d);
    }
    pages.appendChild(pagination(r));
  }
  function pagination(r) {
    const nav = el('div', null, 'pages');
    nav.style.display = 'flex'; nav.style.flexWrap = 'wrap'; nav.style.gap = '.3rem'; nav.style.alignItems = 'center';
    if (r.pages <= 1) return nav;
    const aller = (n) => { pagePersonnes = n; remplir(); };
    if (r.page > 1) nav.appendChild(bouton('‹ Préc.', () => aller(r.page - 1)));
    let precedente = 0;
    for (let n = 1; n <= r.pages; n++) {
      if (n !== 1 && n !== r.pages && Math.abs(n - r.page) > 1) continue;
      if (n - precedente > 1) nav.appendChild(el('span', '…'));
      const b = bouton(String(n), () => aller(n));
      if (n === r.page) b.disabled = true;
      nav.appendChild(b);
      precedente = n;
    }
    if (r.page < r.pages) nav.appendChild(bouton('Suiv. ›', () => aller(r.page + 1)));
    return nav;
  }
  remplir();
}

let resumeTimer = null;
function demarrerRafraichissement() {
  if (!resumeTimer) resumeTimer = setInterval(rafraichirResumes, 30000);
}
// Relit les résumés affichés toutes les 30 s, sans jamais écraser une saisie en cours.
async function rafraichirResumes() {
  if (!personneId || !droite.querySelector('textarea[data-mode]')) return;
  const rm = await api('GET', `/api/personne/resumes-modes?id=${personneId}`).catch(() => null);
  if (!rm) return;
  for (const t of droite.querySelectorAll('textarea[data-mode]')) {
    const mode = t.dataset.mode;
    if (!rm[mode]) continue;
    if (document.activeElement === t || t.value !== t.dataset.charge) continue;
    t.value = rm[mode].texte || '';
    t.dataset.charge = t.value;
  }
}

async function fichePersonne() {
  const p = await faire(() => api('GET', `/api/personne?id=${personneId}`));
  if (!p) return;
  droite.textContent = '';
  demarrerRafraichissement();
  droite.appendChild(el('h2', p.affiche || p.compte || p.avatar));
  droite.appendChild(el('p', 'Tout ce que le bot sait de cette personne. Les notes et le résumé servent à ce que le bot lui réponde juste, la prochaine fois.', 'petit'));
  droite.appendChild(el('p', `Compte : ${p.compte || '—'} · Avatar : ${p.avatar} · Première vue : ${p.premiere_vue.slice(0, 10)} · Conversations : ${p.conversations}`, 'petit'));
  if (p.archivee) droite.appendChild(el('p', 'Cette personne est archivée : le bot ne s’en sert plus.', 'avert'));

  droite.appendChild(el('h3', 'Identité'));
  const cpt = el('input'); cpt.value = p.compte; cpt.placeholder = 'Nom d’utilisateur SL (ex. alice.resident)';
  const aff = el('input'); aff.value = p.affiche; aff.placeholder = 'Nom affiché';
  const sur = el('input'); sur.value = p.surnom; sur.placeholder = 'Surnoms donnés par le bot, ex. Ali, Lili';
  droite.append(el('label', 'Nom d’utilisateur'), cpt, el('label', 'Nom affiché'), aff, el('label', 'Surnoms (séparés par des virgules)'), sur);
  droite.appendChild(el('h3', 'Lien : ' + ({ autre: 'Autre', famille: 'Famille', proprietaire: 'Propriétaire (toi)' }[p.lien] || p.lien)));
  const lienSel = el('select');
  for (const [v, l] of [['autre', 'Autre'], ['famille', 'Famille'], ['proprietaire', 'Propriétaire (toi)']]) { const o = el('option', l); o.value = v; if (p.lien === v) o.selected = true; lienSel.appendChild(o); }
  const imposSel = el('select');
  for (const [v, l] of [['', 'Normal (par défaut)'], ['family', 'Family imposé']]) { const o = el('option', l); o.value = v; if ((p.mode_impose || '') === v) o.selected = true; imposSel.appendChild(o); }
  droite.append(el('label', 'Lien avec le personnage'), lienSel, el('label', 'Mode de cette personne'), imposSel);
  droite.appendChild(bouton('Enregistrer le lien', () =>
    faire(() => api('POST', '/api/personne/lien', { id: personneId, lien: lienSel.value, mode_impose: imposSel.value }), 'Lien enregistré.').then(fichePersonne)));
  const rm = await faire(() => api('GET', `/api/personne/resumes-modes?id=${personneId}`));
  if (rm) {
    const blocs = [];
    if (p.lien === 'proprietaire') blocs.push(['intime', 'Résumé Intime']);
    for (const [mode, libelle] of blocs) {
      const t = el('textarea'); t.value = rm[mode].texte || ''; t.rows = 6;
      t.dataset.mode = mode; t.dataset.charge = t.value;
      droite.append(el('h3', libelle + (rm[mode].auto === false ? ' (mise à jour arrêtée)' : '')), t);
      droite.appendChild(bouton('Enregistrer le ' + libelle.toLowerCase(), () =>
        faire(() => api('POST', '/api/personne/resume-mode', { id: personneId, mode, texte: t.value }), 'Résumé enregistré.').then(fichePersonne)));
      droite.appendChild(bouton(rm[mode].auto === false ? 'Remettre en automatique' : 'Arrêter la mise à jour automatique', () => faire(() => api('POST', '/api/personne/resume-auto', { id: personneId, mode, auto: rm[mode].auto === false }), 'Interrupteur enregistré.').then(fichePersonne)));
    }
  }
  if (p.lien === 'proprietaire') {
    droite.appendChild(el('h3', 'Profil Intime (onglet Intime, réservé à toi)'));
    droite.appendChild(el('p', 'Ce profil ne sert qu’en mode Intime, et seulement quand c’est toi qui parles. Aucune autre personne ne le voit ni ne le déclenche.', 'petit'));
    const pi = el('textarea'); pi.rows = 8; pi.value = p.profil_intime || '';
    droite.appendChild(pi);
    droite.appendChild(bouton('Enregistrer le profil Intime', () => faire(() => api('POST', '/api/personne/profil-intime', { id: personneId, texte: pi.value }), 'Profil Intime enregistré.').then(fichePersonne)));
  }
  const notesMod = await faire(() => api('GET', `/api/personne/notes-modes?id=${personneId}`));
  if (notesMod) {
    const modes = [['partage', 'Normal et Famille (partagées)']];
    if (p.lien === 'proprietaire') modes.push(['intime', 'Intime']);
    for (const [mode, libelle] of modes) {
      droite.appendChild(el('h3', 'Notes ' + libelle));
      for (const n of notesMod.filter((x) => x.mode === mode)) {
        droite.appendChild(el('div', `${n.texte}${n.archivee ? ' [archivée]' : ''}${n.verrouillee ? ' [verrouillée]' : ''} · ${n.origine} · ${n.cree_le.slice(0, 10)}`, n.archivee ? 'petit' : ''));
        droite.appendChild(bouton(n.archivee ? 'Désarchiver' : 'Archiver', () =>
          faire(() => api('POST', '/api/note/archiver', { id: n.id, archivee: !n.archivee }), 'Fait.').then(fichePersonne)));
        droite.appendChild(bouton(n.verrouillee ? 'Déverrouiller' : 'Verrouiller', () =>
          faire(() => api('POST', '/api/note/verrou', { id: n.id, verrouillee: !n.verrouillee }), 'Fait.').then(fichePersonne)));
      }
      const champ = el('textarea'); champ.rows = 2;
      droite.append(champ);
      droite.appendChild(bouton('Ajouter une note ' + libelle, () =>
        faire(() => api('POST', '/api/personne/note-mode', { id: personneId, mode, texte: champ.value }), 'Note ajoutée.').then(fichePersonne)));
    }
  }
  droite.appendChild(bouton('Enregistrer la personne', () => faire(() => api('POST', '/api/personne/modifier', { id: personneId, compte: cpt.value, affiche: aff.value, surnom: sur.value }), 'Personne enregistrée.').then(fichePersonne)));

  droite.appendChild(el('h3', 'Histoire, passé, background (infos fixes)'));
  droite.appendChild(el('p', 'Le passé et le fixe de cette personne : qui elle est pour le bot, ce qu’elle a vécu avec lui. Texte libre. Le résumé automatique ne touche jamais à ce champ.', 'petit'));
  const fx = el('textarea'); fx.value = p.infos_fixes;
  droite.appendChild(fx);
  droite.appendChild(bouton('Enregistrer l’histoire', () => faire(() => api('POST', '/api/personne/infos', { id: personneId, texte: fx.value }), 'Infos fixes enregistrées.').then(fichePersonne)));
  droite.appendChild(el('h3', 'Histoire famille (si le lien est Famille)'));
  droite.appendChild(el('p', 'Texte à la main : qui sont ses proches, son histoire familiale. Donné au bot seulement quand le lien de cette personne est Famille.', 'petit'));
  const hf = el('textarea'); hf.rows = 6; hf.value = p.resume_famille || '';
  droite.appendChild(hf);
  droite.appendChild(bouton('Enregistrer l’histoire famille', () => faire(() => api('POST', '/api/personne/resume-famille', { id: personneId, texte: hf.value }), 'Histoire famille enregistrée.').then(fichePersonne)));
  const archive = await faire(() => api('GET', `/api/personne/archive-resume?id=${personneId}`));
  droite.appendChild(el('h3', 'Archive du résumé (rien n’est effacé)'));
  if (archive && archive.length) for (const a of archive) droite.appendChild(el('div', `${a.cree_le.slice(0, 16).replace('T', ' ')} · ${a.motif} : ${a.texte.replace(/\n/g, ' / ')}`, 'petit'));
  else droite.appendChild(el('p', 'Aucune version archivée.', 'petit'));
  droite.appendChild(el('h3', 'Histoire normal (mode Normal)'));
  droite.appendChild(el('p', 'Texte à la main, donné au bot seulement quand cette personne est en mode Normal.', 'petit'));
  const hn = el('textarea'); hn.rows = 6; hn.value = p.resume_normal || '';
  droite.appendChild(hn);
  droite.appendChild(bouton('Enregistrer l’histoire normal', () => faire(() => api('POST', '/api/personne/resume-normal', { id: personneId, texte: hn.value }), 'Histoire normal enregistrée.').then(fichePersonne)));
  droite.appendChild(el('h3', 'Résumé (automatique, 10 lignes au plus)' + (p.resume_auto === false ? ' (mise à jour arrêtée)' : '')));
  droite.appendChild(el('p', 'Écrit par l’IA après chaque échange avec cette personne : elle y garde les infos importantes (dates, RP en cours, projets). Les notes ci-dessous restent des ajouts à la main.', 'petit'));
  const ta = el('textarea'); ta.value = p.resume; ta.dataset.mode = 'general'; ta.dataset.charge = ta.value;
  droite.appendChild(ta);
  droite.appendChild(bouton('Enregistrer le résumé', () => faire(() => api('POST', '/api/personne/resume', { id: personneId, texte: ta.value }), 'Résumé enregistré.').then(fichePersonne)));
  droite.appendChild(bouton(p.resume_auto === false ? 'Remettre en automatique' : 'Arrêter la mise à jour automatique', () => faire(() => api('POST', '/api/personne/resume-auto', { id: personneId, auto: p.resume_auto === false }), 'Interrupteur enregistré.').then(fichePersonne)));
  droite.appendChild(bouton('Enregistrer en note', () => {
    const texte = ta.value.trim();
    if (!texte) return;
    faire(() => api('POST', '/api/note/nouvelle', { personne: personneId, texte }), 'Résumé enregistré en note.').then(fichePersonne);
  }));
  droite.appendChild(el('h3', 'Notes'));
  droite.appendChild(el('p', 'Les notes sont ce que le bot retient de cette personne. Archiver cache une note, Supprimer l’efface pour de bon.', 'petit'));
  const nouvelle = el('input'); nouvelle.placeholder = 'Nouvelle note (ex. aime le thé vert)';
  droite.appendChild(nouvelle);
  droite.appendChild(bouton('Ajouter une note', () => faire(() => api('POST', '/api/note/nouvelle', { personne: personneId, texte: nouvelle.value }), 'Note ajoutée.').then(fichePersonne)));
  if (!p.notes.length) droite.appendChild(el('p', 'Aucune note.', 'petit'));
  for (const n of p.notes.filter((x) => x.mode !== 'intime')) {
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
  for (const [v, t] of [['', 'Tous les canaux'], ['local', 'Chat local seulement'], ['IM', 'IM seulement'], ['mode:normal', 'Mode Normal seulement'], ['mode:family', 'Mode Famille seulement'], ['mode:intime', 'Mode Intime seulement']]) {
    const o = el('option', t); o.value = v; if (v === canalFiltre) o.selected = true; filtreCanal.appendChild(o);
  }
  filtreCanal.onchange = () => { canalFiltre = filtreCanal.value; fichePersonne(); };
  droite.appendChild(el('label', 'Filtrer les échanges par canal'));
  droite.appendChild(filtreCanal);
  for (const e of p.echanges.filter((e) => !canalFiltre || (canalFiltre.startsWith('mode:') ? e.mode === canalFiltre.slice(5) : e.canal === canalFiltre))) {
    const b = el('div', null, 'ech');
    b.appendChild(el('div', `${e.cree_le.slice(0, 16).replace('T', ' ')} · ${e.canal} · mode ${e.mode || 'normal'}`, 'petit'));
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

function champsDeclencheurs(noms) {
  const a = el('textarea'); a.value = noms || ''; a.rows = 3;
  return { a, noeuds: [
    el('p', 'Noms qui font répondre le bot, un par ligne. Vide = on garde les noms de base du bot (config.toml).', 'petit'),
    el('label', 'Noms et triggers d’appel'), a,
  ] };
}
const LIBELLES = {
  'proprietaire': 'Identifiant propriétaire (non modifiable ici)',
  'proprietaire_nom_affiche': 'Ton nom, tel que les bots doivent l’écrire',
  'proprietaire_nom_a_eviter': 'Déformations de ton nom à éviter (séparées par des virgules)',
  'ia.service': 'Fournisseur d’IA choisi',
  'ia.modele': 'Modèle choisi',
  'ia.temperature': 'Température',
  'ia.delai_max_secondes': 'Délai maximum de réponse (secondes)',
  'ia.desactiver_reflexion': 'Réflexion désactivée',
  'ia.taille_contexte': 'Taille du contexte (jetons)',
  'ia.active': 'IA active',
  'chat.longueur_max_im': 'Longueur maximale des messages IM',
  'chat.longueur_max_local': 'Longueur maximale des messages locaux',
  'chat.historique_max_echanges': 'Échanges gardés en mémoire de travail',
  'bot.nom_affiche': 'Nom affiché',
  'bot.proprietaire': 'Propriétaire de ce bot',
  'bot.lieu_de_depart': 'Lieu de départ',
  'intime.desactiver_reflexion': 'Réflexion désactivée (intime)',
  'intime.taille_contexte': 'Taille du contexte (intime, jetons)',
  'intime.delai_max_secondes': 'Délai maximum (intime, secondes)',
  'intime.modele': 'Modèle (intime)',
};
function libelle(cle) {
  return LIBELLES[cle] || cle.replace(/\./g, ' · ').replace(/_/g, ' ');
}
function champReglage(r, noms) {
  let valeur;
  try { valeur = JSON.parse(r.valeur); } catch (e) { valeur = r.valeur; }
  const ligne = el('div', '', 'champ');
  const nomCle = r.portee === 'intime' ? 'intime.' + r.cle : r.cle;
  ligne.appendChild(el('label', libelle(nomCle)));
  let saisie, lire;
  if (typeof valeur === 'boolean') {
    saisie = el('input'); saisie.type = 'checkbox'; saisie.checked = valeur;
    lire = () => saisie.checked;
  } else if (typeof valeur === 'number') {
    saisie = el('input'); saisie.type = 'number'; saisie.step = 'any'; saisie.value = String(valeur);
    lire = () => Number(saisie.value);
  } else if (r.cle === 'ia.service' && noms) {
    saisie = el('select');
    for (const n of noms) { const o = el('option', n); o.value = n; if (n === valeur) o.selected = true; saisie.appendChild(o); }
    lire = () => saisie.value;
  } else {
    saisie = el('input'); saisie.value = String(valeur);
    lire = () => saisie.value;
  }
  if (r.cle === 'proprietaire') saisie.disabled = true;
  ligne.appendChild(saisie);
  return { cle: r.cle, portee: r.portee, lire, ligne, proprietaire: r.cle === 'proprietaire' };
}
function sectionReglages(titre, aide, reglages, noms) {
  const bloc = el('div', '', 'bloc');
  bloc.appendChild(el('h3', titre));
  if (aide) bloc.appendChild(el('p', aide, 'petit'));
  const champs = reglages.map((r) => champReglage(r, noms));
  for (const ch of champs) bloc.appendChild(ch.ligne);
  const message = el('div', '', 'petit');
  if (champs.length) bloc.appendChild(bouton('Enregistrer', async () => {
    let n = 0;
    for (const ch of champs) {
      if (ch.proprietaire) continue;
      const v = ch.lire();
      if (typeof v === 'number' && Number.isNaN(v)) { message.textContent = 'Valeur numérique vide ou invalide : rien enregistré pour ce champ.'; continue; }
      const r = await faire(() => api('POST', '/api/reglage/enregistrer', { portee: ch.portee, cle: ch.cle, valeur: JSON.stringify(v) }));
      if (r) n++;
    }
    message.textContent = 'Enregistré : ' + n + ' réglage(s). Prise en compte à la prochaine connexion du bot.';
  }));
  bloc.appendChild(message);
  return bloc;
}
function carteFournisseur(f, communs) {
  const bloc = el('div', '', 'bloc petit');
  const choisi = communs.get('ia.service') === f.nom;
  bloc.appendChild(el('b', f.nom + ' · ' + (f.type === 'local' ? 'IA locale (sur ce PC)' : 'API distante')));
  bloc.appendChild(el('div', 'Adresse : ' + (f.adresse || 'non renseignée')));
  const modele = choisi && communs.get('ia.modele') ? communs.get('ia.modele') : f.modele;
  bloc.appendChild(el('div', 'Modèle : ' + (modele || 'à choisir')));
  if (choisi) {
    bloc.appendChild(el('div', 'Choix commun : utilisé par tous les bots.'));
    bloc.appendChild(el('div', 'Réflexion : ' + (communs.get('ia.desactiver_reflexion') ? 'désactivée' : 'activée')));
    const longueur = communs.get('chat.longueur_max_im');
    bloc.appendChild(el('div', 'Longueur maximale des messages IM : ' + (longueur !== undefined ? longueur + ' caractères' : 'non renseignée')));
  }
  bloc.appendChild(el('div', f.type === 'local' ? 'Clé : aucune nécessaire' : 'Clé : ' + (f.cle_enregistree ? 'enregistrée (masquée)' : 'aucune enregistrée')));
  const resultat = el('div', '', 'petit');
  bloc.appendChild(resultat);
  bloc.appendChild(bouton('Modifier', () => formulaireFournisseur(f)));
  bloc.appendChild(bouton('Tester la connexion', async () => {
    resultat.textContent = 'Test en cours…';
    const r = await faire(() => api('POST', '/api/fournisseur/tester', { nom: f.nom }));
    if (r) resultat.textContent = (r.ok ? 'Succès : ' : 'Échec : ') + r.message;
  }));
  bloc.appendChild(bouton('Supprimer', () => supprimerFournisseur(f)));
  return bloc;
}
function supprimerFournisseur(f) {
  if (!confirm('Supprimer « ' + f.nom + ' » de la base ? Les historiques et les dialogues ne sont pas touchés. Si un bot l’utilise, il faudra en choisir un autre.')) return;
  return faire(() => api('POST', '/api/fournisseur/supprimer', { nom: f.nom }), 'Fournisseur supprimé.').then(listeBase);
}
function sectionSauvegarde(liste, communs) {
  const bloc = el('div', '', 'bloc');
  bloc.appendChild(el('h3', 'Sauvegarde de la base'));
  bloc.appendChild(el('p', 'Copie complète et cohérente de la base, datée, rangée hors du projet. Les clés chiffrées y figurent, jamais en clair.', 'petit'));
  const message = el('div', '', 'petit');
  message.style.whiteSpace = 'pre-line';
  const journal = el('div', '');
  bloc.appendChild(bouton('Sauvegarder maintenant', async () => {
    message.style.color = '';
    message.textContent = 'Sauvegarde en cours…';
    try {
      const r = await api('POST', '/api/sauvegarde/creer', {});
      message.textContent = r.message;
      message.style.color = r.ok ? '#1f6b3a' : '#a11d1d';
      // Seul le journal est rafraîchi : la page ne se reconstruit pas, le message reste affiché.
      const liste = await faire(() => api('GET', '/api/sauvegardes'));
      if (liste) journal.replaceChildren(lignesJournal(liste));
    } catch (e) {
      message.style.color = '#a11d1d';
      message.textContent = 'Échec de la sauvegarde : ' + e.message;
    }
  }));
  bloc.appendChild(bouton('Tester la dernière sauvegarde', async () => {
    message.textContent = 'Test en cours…';
    const r = await faire(() => api('POST', '/api/sauvegarde/tester', {}));
    if (r) { message.textContent = r.message; message.style.color = r.message.startsWith('Test réussi') ? '#1f6b3a' : '#a11d1d'; }
  }));
  bloc.appendChild(message);

  bloc.appendChild(el('h4', 'Sauvegarde automatique'));
  bloc.appendChild(el('p', 'Une copie par jour, à l’heure choisie, pendant que le panneau tourne. Les bots ne sont pas interrompus. Conservation : 7 quotidiennes, 4 hebdomadaires, 3 mensuelles.', 'petit'));
  const auto = document.createElement('input');
  auto.type = 'checkbox';
  auto.checked = communs.get('sauvegarde.auto') === true;
  const labelAuto = el('label', ' Activer la sauvegarde automatique quotidienne');
  const lAuto = el('div', '');
  lAuto.appendChild(auto); lAuto.appendChild(labelAuto);
  bloc.appendChild(lAuto);
  const heure = document.createElement('input');
  heure.type = 'time';
  heure.value = typeof communs.get('sauvegarde.heure') === 'string' ? communs.get('sauvegarde.heure') : '03:00';
  const lHeure = el('div', 'Heure de la sauvegarde automatique : ');
  lHeure.appendChild(heure);
  bloc.appendChild(lHeure);
  const dossier = document.createElement('input');
  dossier.type = 'text';
  dossier.size = 60;
  dossier.value = typeof communs.get('sauvegarde.dossier') === 'string' ? communs.get('sauvegarde.dossier') : '';
  dossier.placeholder = 'Vide = dossier par défaut (sauvegardes-slbot, à côté du projet)';
  const lDossier = el('div', 'Dossier des sauvegardes : ');
  lDossier.appendChild(dossier);
  bloc.appendChild(lDossier);
  const etatAuto = el('div', '', 'petit');
  bloc.appendChild(bouton('Enregistrer les réglages de sauvegarde', async () => {
    const enregistrements = [
      ['sauvegarde.auto', auto.checked],
      ['sauvegarde.heure', heure.value || '03:00'],
      ['sauvegarde.dossier', dossier.value.trim()],
    ];
    let n = 0;
    for (const [cle, valeur] of enregistrements) {
      const r = await faire(() => api('POST', '/api/reglage/enregistrer', { portee: 'commun', cle, valeur: JSON.stringify(valeur) }));
      if (r) n++;
    }
    etatAuto.textContent = 'Réglages de sauvegarde enregistrés : ' + n + ' sur ' + enregistrements.length + '. Prise en compte dans la minute.';
  }));
  bloc.appendChild(etatAuto);

  bloc.appendChild(el('h4', 'Journal des sauvegardes'));
  journal.appendChild(lignesJournal(liste));
  bloc.appendChild(journal);
  return bloc;
}
function lignesJournal(liste) {
  const zone = el('div', '');
  if (!liste.length) zone.appendChild(el('div', 'Aucune sauvegarde pour l’instant.', 'petit'));
  for (const s of liste) {
    const ligne = el('div', (s.reussie ? 'Réussie' : 'ÉCHEC') + ' · ' + s.fait_le + ' · ' + (s.type === 'auto' ? 'automatique' : 'manuelle') +
      ' · ' + Math.round((s.taille || 0) / 1024) + ' Ko · ' + s.resume, 'petit');
    ligne.style.color = s.reussie ? '' : '#a11d1d';
    zone.appendChild(ligne);
  }
  return zone;
}
function sectionCles() {
  const bloc = el('div', '', 'bloc');
  bloc.appendChild(el('h3', 'Clés IA et mots de passe : export et import chiffrés'));
  bloc.appendChild(el('p', 'Le fichier d’export est chiffré avec ton mot de passe maître. Il ne contient rien en clair et n’est jamais inclus dans la sauvegarde automatique. Utile pour un nouveau PC : importer la sauvegarde, puis ce fichier.', 'petit'));
  const message = el('div', '', 'petit');
  message.style.whiteSpace = 'pre-line';

  const mdpExport = document.createElement('input');
  mdpExport.type = 'password';
  mdpExport.autocomplete = 'off';
  const lExport = el('div', 'Mot de passe maître : ');
  lExport.appendChild(mdpExport);
  bloc.appendChild(lExport);
  bloc.appendChild(bouton('Exporter les clés (fichier chiffré)', async () => {
    message.style.color = '';
    message.textContent = 'Export en cours…';
    const mdp = mdpExport.value;
    mdpExport.value = '';
    try {
      const r = await api('POST', '/api/cles/exporter', { motDePasse: mdp });
      message.style.color = r.ok ? '#1f6b3a' : '#a11d1d';
      message.textContent = r.message;
    } catch (e) {
      message.style.color = '#a11d1d';
      message.textContent = 'Échec de l’export : ' + e.message;
    }
  }));

  bloc.appendChild(el('h4', 'Importer un export'));
  bloc.appendChild(el('p', 'Une sauvegarde de la base est faite avant. Une clé déjà présente avec une autre valeur n’est jamais remplacée : son nom est signalé.', 'petit'));
  const chemin = document.createElement('input');
  chemin.type = 'text';
  chemin.size = 60;
  chemin.placeholder = 'Chemin complet du fichier .slbot-cles';
  const lChemin = el('div', 'Fichier : ');
  lChemin.appendChild(chemin);
  bloc.appendChild(lChemin);
  const mdpImport = document.createElement('input');
  mdpImport.type = 'password';
  mdpImport.autocomplete = 'off';
  const lMdp = el('div', 'Mot de passe maître : ');
  lMdp.appendChild(mdpImport);
  bloc.appendChild(lMdp);
  bloc.appendChild(bouton('Importer les clés', async () => {
    if (!confirm('Importer ce fichier de clés ? Une sauvegarde de la base sera faite avant.')) return;
    message.style.color = '';
    message.textContent = 'Import en cours…';
    const mdp = mdpImport.value;
    mdpImport.value = '';
    try {
      const r = await api('POST', '/api/cles/importer', { chemin: chemin.value.trim(), motDePasse: mdp });
      message.style.color = r.ok ? '#1f6b3a' : '#a11d1d';
      message.textContent = r.message;
    } catch (e) {
      message.style.color = '#a11d1d';
      message.textContent = 'Échec de l’import : ' + e.message;
    }
  }));
  bloc.appendChild(message);
  return bloc;
}
function sectionFusion() {
  const bloc = el('div', '', 'bloc');
  bloc.appendChild(el('h3', 'Importer une sauvegarde complète (fusion)'));
  bloc.appendChild(el('p', 'La sauvegarde est fusionnée dans cette base. Rien n’est effacé. Un doublon (même bot, personne, mode, date, heure et texte exact) n’est jamais ajouté deux fois. Un conflit n’est jamais tranché : la valeur de cette base est gardée et le conflit est signalé. Une sauvegarde de cette base est faite avant. Les clés ne passent pas ici : utilise l’import des clés.', 'petit'));
  const message = el('div', '', 'petit');
  message.style.whiteSpace = 'pre-line';
  const chemin = document.createElement('input');
  chemin.type = 'text';
  chemin.size = 60;
  chemin.placeholder = 'Chemin complet du fichier slbot-….db';
  const ligne = el('div', 'Fichier : ');
  ligne.appendChild(chemin);
  bloc.appendChild(ligne);
  let verifie = null;
  bloc.appendChild(bouton('Vérifier le fichier', async () => {
    const c = chemin.value.trim();
    verifie = null;
    message.style.color = '';
    message.textContent = 'Vérification en cours…';
    try {
      const r = await api('POST', '/api/fusion/verifier', { chemin: c });
      message.textContent = r.message;
      if (r.message.startsWith('Fichier valide')) { verifie = c; message.style.color = '#1f6b3a'; }
      else message.style.color = '#a11d1d';
    } catch (e) { message.style.color = '#a11d1d'; message.textContent = 'Échec de la vérification : ' + e.message; }
  }));
  bloc.appendChild(bouton('Fusionner dans cette base', async () => {
    const c = chemin.value.trim();
    if (!verifie || verifie !== c) {
      message.style.color = '#a11d1d';
      message.textContent = 'Vérifie d’abord ce fichier : son contenu doit être affiché avant la fusion.';
      return;
    }
    if (!confirm('Fusionner ce fichier dans la base ? Une sauvegarde de la base sera faite avant.')) return;
    message.style.color = '';
    message.textContent = 'Fusion en cours…';
    try {
      const r = await api('POST', '/api/fusion/fusionner', { chemin: c });
      message.style.color = r.ok ? '#1f6b3a' : '#a11d1d';
      message.textContent = r.message;
      if (r.ok) verifie = null;
    } catch (e) { message.style.color = '#a11d1d'; message.textContent = 'Échec de la fusion : ' + e.message; }
  }));
  bloc.appendChild(message);
  return bloc;
}
function valeurJson(texte) {
  try { return JSON.parse(texte); } catch (e) { return texte; }
}
async function listeBase() {
  gauche.textContent = '';
  droite.textContent = '';
  gauche.appendChild(el('h3', 'Fournisseurs d’IA'));
  gauche.appendChild(el('p', 'La configuration est dans la base. Le bot la lit à sa connexion : une modification faite ici est prise en compte à la prochaine connexion. Le mot de passe maître est demandé au démarrage du panneau.', 'petit'));
  const fournisseurs = await faire(() => api('GET', '/api/fournisseurs-ia'));
  const reglages = await faire(() => api('GET', '/api/reglages'));
  const comptes = await faire(() => api('GET', '/api/comptes-bots'));
  const sauvegardes = await faire(() => api('GET', '/api/sauvegardes'));
  const communs = new Map((reglages || []).filter((r) => r.portee === 'commun').map((r) => [r.cle, valeurJson(r.valeur)]));
  gauche.appendChild(bouton('+ Ajouter un fournisseur', () => formulaireFournisseur(null)));
  if (!fournisseurs) gauche.appendChild(el('p', 'Fournisseurs : chargement impossible (voir le message en haut).', 'petit'));
  for (const f of fournisseurs || []) gauche.appendChild(carteFournisseur(f, communs));

  const sure = (titre, fn) => {
    try { droite.appendChild(fn()); }
    catch (e) { droite.appendChild(el('p', titre + ' : affichage impossible (' + e.message + ')', 'petit')); }
  };
  sure('Comptes des bots', () => {
    const bloc = el('div', '', 'bloc');
    bloc.appendChild(el('h3', 'Comptes des bots'));
    if (!comptes) { bloc.appendChild(el('p', 'Chargement impossible (voir le message en haut).', 'petit')); return bloc; }
    for (const c of comptes) bloc.appendChild(el('div', c.bot + ' · compte ' + c.compte + ' · mot de passe ' + (c.mot_de_passe_enregistre ? 'enregistré' : 'absent'), 'petit'));
    return bloc;
  });
  if (!reglages) {
    droite.appendChild(el('p', 'Réglages : chargement impossible (voir le message en haut).', 'petit'));
  } else {
    const noms = (fournisseurs || []).map((f) => f.nom);
    const commun = reglages.filter((r) => r.portee === 'commun');
    sure('Général', () => sectionReglages('Général', '', commun.filter((r) => !r.cle.includes('.')), null));
    sure('IA commune', () => sectionReglages('IA commune (tous les bots)', 'Le choix du fournisseur et du modèle vaut pour tous les bots.', commun.filter((r) => r.cle.startsWith('ia.')), noms));
    sure('Chat', () => sectionReglages('Chat (tous les bots)', '', commun.filter((r) => r.cle.startsWith('chat.')), null));
    sure('Intime', () => sectionReglages('Réglages intime', 'Réservés au mode intime. Le mode ne choisit jamais l’IA.', reglages.filter((r) => r.portee === 'intime'), null));
    const bots = [...new Set(reglages.filter((r) => r.portee !== 'commun' && r.portee !== 'intime').map((r) => r.portee))];
    for (const bot of bots) sure(bot, () => sectionReglages('Bot : ' + bot, '', reglages.filter((r) => r.portee === bot), null));
  }
  sure('Sauvegarde', () => sectionSauvegarde(sauvegardes || [], communs));
  sure('Clés', () => sectionCles());
  sure('Fusion', () => sectionFusion());
}

function formulaireFournisseur(f) {
  const v = f || { nom: '', type: 'distant', adresse: '', modele: '', variable_cle: '', temperature: 0.8, longueur_max: 600, reflexion_desactivee: false };
  droite.textContent = '';
  droite.appendChild(el('h3', f ? 'Modifier ' + f.nom : 'Nouveau fournisseur'));
  const champ = (libellé, valeur) => {
    const i = el('input'); i.value = valeur;
    const l = el('label', libellé); l.appendChild(i); droite.appendChild(l);
    return i;
  };
  const nom = champ('Nom (ex. mistral, gemini, ollama-local)', v.nom); if (f) nom.disabled = true;
  const typeSel = el('select');
  for (const [val, txt] of [['distant', 'API distante'], ['local', 'IA locale (sur ce PC)']]) {
    const o = el('option', txt); o.value = val; if (val === v.type) o.selected = true; typeSel.appendChild(o);
  }
  const lt = el('label', 'Type'); lt.appendChild(typeSel); droite.appendChild(lt);
  const adresse = champ('Adresse (API ou serveur local)', v.adresse);
  const modele = champ('Modèle (ex. gemini-3.5-flash-lite)', v.modele);
  const variable = champ('Nom de la variable de clé (vide pour une IA locale)', v.variable_cle);
  droite.appendChild(el('p', 'Les clés ne se saisissent pas encore dans cette page : celles qui existent restent chiffrées dans la base.', 'petit'));
  droite.appendChild(bouton('Enregistrer le fournisseur', () => {
    const corps = {
      nom: nom.value.trim(), type: typeSel.value, adresse: adresse.value.trim(), modele: modele.value.trim(),
      variable_cle: variable.value.trim(), temperature: v.temperature, longueur_max: v.longueur_max,
      reflexion_desactivee: v.reflexion_desactivee,
    };
    return faire(() => api('POST', '/api/fournisseur/enregistrer', corps), 'Fournisseur enregistré. Prise en compte à la prochaine connexion du bot.').then(listeBase);
  }));
}

async function listeTextes() {
  gauche.textContent = '';
  droite.textContent = '';
  gauche.appendChild(el('p', 'Textes du bot, stockés dans la base. Contexte = connaissances et histoire du RP. Exemples = façon de parler. Rappel = consignes ajoutées au mode normal. Rappel calme = consignes ajoutées au mode calme.', 'petit'));
  const tx = await faire(() => api('GET', `/api/textes?bot=${bot()}`));
  if (!tx) return;
  for (const [cle, libelle] of [['contexte', 'Contexte'], ['exemples', 'Exemples de style'], ['rappel', 'Rappel'], ['rappel_calme', 'Rappel calme']]) {
    const t = el('textarea'); t.value = tx[cle] || ''; t.rows = 8;
    droite.append(el('h3', libelle), t);
    droite.appendChild(bouton('Enregistrer ' + libelle.toLowerCase(), () =>
      faire(() => api('POST', '/api/textes', { bot: bot(), cle, texte: t.value }), 'Texte enregistré. Il sera pris au prochain démarrage du bot.')));
  }
}
async function listeRoles() {
  gauche.textContent = '';
  const rs = await faire(() => api('GET', `/api/roles?bot=${bot()}`));
  if (!rs) return;
  gauche.appendChild(el('p', 'Un rôle = la personnalité du bot. Clique sur une version pour la lire. La version marquée « active » est celle que le bot joue.', 'petit'));
  if (!rs.length) gauche.appendChild(el('p', 'Aucun rôle pour ce bot. Crée-en un ici, ou active une version.', 'petit'));
  for (const r of rs) {
    const d = el('div', null, 'ligne' + (r.actif ? ' actif' : ''));
    d.appendChild(el('div', `Version ${r.version} · ${r.nom}${r.actif ? ' (active)' : ''}`));
    d.appendChild(el('div', r.cree_le.slice(0, 16).replace('T', ' '), 'petit'));
    d.onclick = () => detailRole(r);
    gauche.appendChild(d);
  }
  droite.textContent = '';
  droite.appendChild(el('h2', 'Nouvelle version du rôle'));
  droite.appendChild(el('p', 'Un rôle = la personnalité que joue le bot (par exemple musicien, barman ou pirate). Un seul rôle est actif à la fois : c’est celui que joue le bot. Pour créer un rôle, écris son texte ci-dessous et clique sur « Créer et activer ». Le nouveau remplace l’ancien, qui reste dans la liste à gauche.', 'petit'));
  const nom = el('input'); nom.placeholder = 'Nom de la version (ex. « été »)';
  const txt = el('textarea');
  const noyau = el('textarea'); noyau.rows = 3;
  const pNorm = el('textarea'); pNorm.rows = 6;
  const pFam = el('textarea'); pFam.rows = 6;
  const decNouveau = champsDeclencheurs('');
  droite.append(el('label', 'Nom'), nom, el('label', 'Noyau (court, toujours envoyé au bot)'), noyau,
    el('label', 'Profil Normal'), pNorm, el('label', 'Profil Family (jamais de contenu sexuel ni amoureux)'), pFam,
    el('label', 'Persona (histoire complète, envoyée quand c’est utile)'), txt, ...decNouveau.noeuds);
  droite.appendChild(bouton('Créer et activer', () =>
    faire(() => api('POST', '/api/role/nouveau', { bot: bot(), nom: nom.value, persona: txt.value, noyau: noyau.value, profil_normal: pNorm.value, profil_family: pFam.value, noms: decNouveau.a.value }), 'Nouvelle version active.')
      .then(listeRoles)));
  droite.appendChild(bouton('Créer sans activer', () =>
    faire(() => api('POST', '/api/role/nouveau', { bot: bot(), nom: nom.value, persona: txt.value, noyau: noyau.value, profil_normal: pNorm.value, profil_family: pFam.value, activer: false, noms: decNouveau.a.value }), 'Version créée, pas activée.')
      .then(listeRoles)));
  droite.appendChild(el('p', 'Une seule version est active à la fois. Les anciennes restent réactivables.', 'petit'));
}
function detailRole(r) {
  droite.textContent = '';
  droite.appendChild(el('h2', `Version ${r.version} : ${r.nom}`));
  droite.appendChild(el('p', r.actif ? 'Version active : c’est celle que le bot joue en ce moment.' : 'Version inactive : le bot ne la joue pas. Clique sur « Activer » pour la mettre en service.', 'petit'));
  const n = el('input'); n.value = r.nom;
  const x = el('textarea'); x.value = r.persona;
  const nk = el('textarea'); nk.rows = 3; nk.value = r.noyau || '';
  const pn = el('textarea'); pn.rows = 6; pn.value = r.profil_normal || '';
  const pf = el('textarea'); pf.rows = 6; pf.value = r.profil_family || '';
  const dec = champsDeclencheurs(r.noms);
  droite.append(el('label', 'Nom de la version'), n, el('label', 'Noyau (court, toujours envoyé au bot)'), nk,
    el('label', 'Profil Normal'), pn, el('label', 'Profil Family (jamais de contenu sexuel ni amoureux)'), pf,
    el('label', 'Persona (histoire complète, envoyée quand c’est utile)'), x, ...dec.noeuds);
  droite.appendChild(bouton('Enregistrer les modifications', () =>
    faire(() => api('POST', '/api/role/modifier', { id: r.id, nom: n.value, persona: x.value, noyau: nk.value, profil_normal: pn.value, profil_family: pf.value, noms: dec.a.value }), 'Rôle enregistré.').then(listeRoles)));
  if (!r.actif) droite.appendChild(bouton('Activer cette version', () =>
    faire(() => api('POST', '/api/role/activer', { bot: bot(), id: r.id }), 'Version activée.').then(listeRoles)));
  if (r.actif) droite.appendChild(bouton('Désactiver ce rôle', () => {
    if (!confirm('Désactiver ce rôle ? Le bot n’aura plus de personnalité tant qu’aucun autre rôle n’est activé.')) return;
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
  const sur = el('input'); sur.placeholder = 'Surnoms, ex. Ali, Lili';
  droite.append(el('label', 'Identifiant d’avatar'), av, el('label', 'Nom d’utilisateur'), cpt, el('label', 'Nom affiché'), aff, el('label', 'Surnoms (séparés par des virgules)'), sur);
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
