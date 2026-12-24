# SLBotIA-nouveau : page de connexion des bots

## Ce qu'il y a
- `src/SLBot/` : le cœur repris de l'archive (connexion SL, chat, commandes). Les modules
  IA, mémoire, musique et HUD sont recopiés tels quels, pas encore touchés.
- `bots/bots.toml` : **un seul fichier** pour les identifiants de tous les bots.
  Une section par bot : `[Nom]`, `nom = "prenom.nom"`, `mot_de_passe = "..."`.
  Ce fichier contient des mots de passe : il est exclu de git.
- `bots/<Nom>/config.toml` : réglages propres à chaque bot (créé à l'ajout).
- `src/SLBot/Panel/BotPanel.cs` : la page locale. `Program.cs` la lance avec `--panneau`.

## Lancer la page
Depuis le dossier SLBotIA-nouveau :

    cd src\SLBot
    dotnet run -- --panneau

Puis ouvre http://127.0.0.1:8765/ dans ton navigateur.
Options : `--port 8765` et `--dossier-bots chemin` (par défaut `bots`, dans le dossier courant).

Sur la page :
- **Ajouter un bot** : nom du dossier, compte SL, mot de passe. Écrit dans `bots/bots.toml`
  et crée `bots/<Nom>/config.toml`.
- **Connecter** : lance un processus SLBot pour ce bot. Chaque bot a son propre processus :
  si l'un plante, les autres continuent. Son état passe à « arrêté (code N) ».
- **Déconnecter** : envoie `arret` au processus (déconnexion propre), puis le tue après 15 s.
- Ctrl+C dans la fenêtre du panneau ferme la page et déconnecte tous les bots.

Le journal de chaque bot part dans la fenêtre du panneau (les processus partagent la console)
et dans `bots/<Nom>/logs/`.

## Pas encore fait (volontairement)
SQLite, mémoire des personnages, personnalité, textes : plan séparé, à valider avant le code.

## À tester en jeu
1. Ajouter un bot de test, le connecter : il doit apparaître « en marche » et se connecter à SL.
2. Déconnecter : le statut repasse à « arrêté », code 0, et le bot se déconnecte bien de SL.
3. Mauvais mot de passe : le processus doit s'arrêter avec un message clair, sans bloquer les autres.
4. Deux bots connectés en même temps, puis tuer un processus à la main : l'autre doit continuer.
5. Vérifier que la page ne répond pas depuis une autre machine (écoute sur 127.0.0.1 seulement).
6. Renseigner `proprietaire` dans `bots/<Nom>/config.toml` avant de tester les commandes du propriétaire.
7. Les anciens dossiers `bots/<Nom>/identifiants.toml` continuent de marcher (ancien mode).

## Points ouverts
- Le mot de passe est stocké en clair dans bots.toml, comme avant dans identifiants.toml.
- La page ne lit pas le contenu des bots : « en marche » veut dire processus lancé, pas
  forcément connecté à SL. Le journal dit la vraie raison.
- Le fichier `bots/_modele` et les personas de l'archive ne sont pas copiés : c'est le contenu,
  pas le cœur.

## Choisir l'IA de chaque bot
Sur la page, colonne « IA » : menu déroulant, puis « Changer ». Choix :
- **OpenRouter : Prime Intellect 4 (gratuit, défaut)** : `prime-intellect/intellect-4:free`, clé dans `OPENROUTER_API_KEY`.
- **Gemini 3.5 Flash-Lite (rapide)** : `gemini-3.5-flash-lite`, clé dans `GEMINI_API_KEY`.
- **Gemini 3.8 Flash** : `gemini-3.8-flash`, clé dans `GEMINI_API_KEY`.
- **Gemma 4 (local, Ollama)** : `huihui_ai/gemma-4-abliterated:e2b`, local et non censuré.
- **Gemma e4b (local, Ollama)** : `gemma4:e4b-it-qat`.
- **OpenRouter : Venice Dolphin Mistral 24B (payant, en option)** : `cognitivecomputations/dolphin-mistral-24b-venice-edition`, clé dans `OPENROUTER_API_KEY`.

Le choix écrit `service` et `modele` dans la section `[ia]` de `bots/<Nom>/config.toml`. L'adresse du service
et la variable de clé sont communes à tous les bots : elles sont dans `bots/bots.toml`, sections `[services.<nom>]`. Il faut déconnecter le bot avant de changer.
Les modèles locaux demandent Ollama lancé sur ce PC (localhost:11434) avec le modèle téléchargé.

## Clé Gemini
Elle se met dans `bots/bots.toml`, dans la section `[cles]` :

    [cles]
    gemini = "ta_cle_gemini"

Le fichier est exclu de git. Le bot la lit au lancement. Si la variable d'environnement
`GEMINI_API_KEY` est définie, elle passe avant. Ne partage pas bots.toml.
