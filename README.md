# SLBotIA

Par **Théoa**. Tous droits réservés : installation et usage personnel seulement ([licence](#licence)).

Des bots pour Second Life, avec une page pour les connecter, une page de réglages et un HUD.
Un bot peut discuter avec une IA (facultatif), changer de tenue, s'asseoir, se déplacer et écouter la musique.

Tout tourne sur ton PC Windows. Aucun bot, aucune personnalité et aucune clé ne sont fournis : tu mets les tiens.

**Choisis ton chemin :**

- [Je me fais aider par un agent IA gratuit](#chemin-rapide--un-agent-ia-gratuit-installe-pour-toi)
- [Je le fais moi-même, pas à pas](#installer-soi-même-de-a-à-z)

**Combien de temps ?** Si .NET et le compte du bot sont déjà prêts, quelques minutes suffisent.
En partant de zéro, compte plus long : il faut créer les comptes et télécharger .NET.
L'IA locale (facultative) ajoute un téléchargement de 6 Go ou plus.

---

## Chemin rapide : un agent IA gratuit installe pour toi

Agent conseillé : **Google Antigravity**. C'est une application Windows qui peut télécharger, installer et lancer des commandes à ta place.

- **Prix** : formule à 0 $ avec un compte Google personnel ([tarifs officiels](https://antigravity.google/pricing)).
- **Limite** : un quota par semaine, sans nombre garanti. S'il est épuisé, attends ou continue avec le pas à pas.
- **Carte bancaire** : la page des tarifs n'en demande pas pour la formule gratuite. Si on t'en demande une, arrête-toi là.
- Informations vérifiées le 1er janvier 2027. Elles peuvent changer.

1. Télécharge Antigravity pour Windows (x64) : <https://antigravity.google/download>. Installe-le et connecte-toi avec ton compte Google.
2. Dans Documents, crée un dossier vide nommé `SLBotIA`.
3. Dans Antigravity, clique sur l'icône de dossier avec un **+** (nouveau projet), puis **Add Folder**. Choisis ce dossier vide, puis **Create**.
4. Copie ce texte dans la conversation et envoie-le :

   ```text
   Installe SLBotIA sur mon PC Windows, dans le dossier de ce projet.
   Dépôt : https://github.com/Celinedev1201/Slbotia
   Lis son README et suis la partie « Consignes pour l'agent IA ».
   Je ne sais pas coder : explique-moi chaque étape simplement, en français.
   Ne me demande jamais un mot de passe ni une clé dans cette conversation.
   ```

5. L'agent te demande l'autorisation avant certaines actions. Lis, puis accepte si cela correspond aux étapes de ce guide.
6. Quand il a fini, reprends toi-même à l'[étape 5](#étape-5--premier-lancement).

**Ne tape jamais un mot de passe ou une clé dans la conversation avec l'agent.**
Une fois l'installation finie, n'ouvre plus ce dossier avec un agent en ligne : il pourrait lire les conversations de tes bots.

### Consignes pour l'agent IA

1. Vérifie le SDK : `dotnet --list-sdks`. S'il n'y a pas de ligne commençant par `10.`, lance `winget install Microsoft.DotNet.SDK.10`, puis ouvre un nouveau terminal.
2. Télécharge <https://github.com/Celinedev1201/Slbotia/archive/refs/heads/main.zip> et extrais-le. `Tout-lancer.bat` doit se trouver dans le dossier choisi.
3. Dans ce dossier, compile : `dotnet publish src\SLBot\SLBot.csproj -c Release -o app`. Résultat attendu : aucune erreur. Des avertissements sont normaux.
4. Seulement si la personne veut une IA locale : installe Ollama depuis <https://ollama.com/download/windows>, puis `ollama pull huihui_ai/gemma-4-abliterated:e4b`. Préviens que le modèle pèse environ 10 Go et qu'il est non censuré.
5. Arrête-toi là. Demande à la personne de double-cliquer sur `Tout-lancer.bat` et de suivre l'étape 5. Ce programme attend des saisies au clavier : ne le lance pas toi-même.

Interdits : demander, lire ou afficher un mot de passe ou une clé ; ouvrir `bots\bots.toml` ou le dossier `base\` une fois remplis ; modifier le code ; envoyer un fichier en ligne ; désactiver l'antivirus.

---

## Installer soi-même, de A à Z

### Étape 1 : vérifier ce qu'il te faut

- Un PC sous **Windows 10 ou 11**, 64 bits, avec une connexion internet.
- Un compte Second Life pour toi et un viewer, par exemple [celui de Second Life](https://secondlife.com/downloads).

### Étape 2 : créer le compte du bot

Le bot a besoin de son propre compte, différent du tien.

1. Crée-le sur <https://join.secondlife.com/>.
2. Connecte-toi **une fois** avec ce compte dans un viewer, pour accepter les conditions. Puis déconnecte-le.
3. Déclare-le comme bot, c'est obligatoire : connecte-toi au site avec le compte **du bot**, ouvre <https://secondlife.com/my/account/sisa.php> (« Scripted Agent Status »), choisis l'option qui le déclare comme bot et enregistre.
4. Lis les [règles des bots](https://wiki.secondlife.com/wiki/Linden_Lab_Official:Bot_policy) et celles des [comptes supplémentaires](https://wiki.secondlife.com/wiki/Linden_Lab_Official:Alt_Account_FAQ). En bref : pas plus de 5 000 messages par jour pour tous tes bots réunis, pas de bot pour gonfler le trafic d'un lieu, et respect de la vie privée.

### Étape 3 : installer .NET 10

1. Ouvre <https://dotnet.microsoft.com/download/dotnet/10.0>.
2. Dans la partie **SDK** (pas « Runtime »), ligne Windows, clique sur **x64**.
3. Lance le fichier téléchargé et suis les écrans.

### Étape 4 : télécharger SLBotIA

1. En haut de cette page, clique sur **Code**, puis **Download ZIP**.
2. Clic droit sur le fichier téléchargé, **Extraire tout**, et choisis Documents.
3. Ouvre le dossier extrait jusqu'à voir `Tout-lancer.bat`.

Tu veux une IA ? Prépare-la maintenant avec l'[étape 7](#étape-7--choisir-une-ia-facultatif). Sinon, continue : tu pourras l'ajouter plus tard.

### Étape 5 : premier lancement

1. Double-clique sur **`Tout-lancer.bat`**. Si Windows affiche un avertissement : « Informations complémentaires », puis « Exécuter quand même ».
2. Le Bloc-notes s'ouvre avec ce fichier. Écris entre les guillemets :

   ```toml
   proprietaire = ""

   [cles]
   gemini = ""
   OPENROUTER_API_KEY = ""
   ```

   - `proprietaire` : **ton** nom d'utilisateur Second Life, pas celui du bot. Exemple : `"alice.resident"`.
   - Les clés : seulement si tu utilises une IA en ligne. Sinon, laisse vide.

   Enregistre avec Ctrl+S, puis ferme le Bloc-notes.
3. La fenêtre noire prépare le programme. La première fois, elle télécharge ses bibliothèques.
4. Elle demande le **mot de passe maître**. Invente-le maintenant : **12 caractères au moins**. Rien ne s'affiche quand tu tapes, c'est normal. Valide avec Entrée.

   **Note ce mot de passe.** Il ne peut pas être récupéré. Il est demandé à chaque lancement, sauf si tu choisis « Ne plus demander sur ce PC » (voir plus bas).
5. Deux pages s'ouvrent dans ton navigateur : **Bots SL** (<http://127.0.0.1:8765/>) et **Base des bots** (<http://127.0.0.1:8766/>).

![Page Bots SL au premier lancement, sans aucun bot](docs/1-page-vide.png)

Laisse la fenêtre noire ouverte tant que tu utilises tes bots. Pour tout arrêter : clique dedans et fais Ctrl+C.
La prochaine fois, double-clique simplement sur `Tout-lancer.bat` et donne ton mot de passe maître.

**Facultatif, ne plus le taper à chaque fois :** page Base des bots, bouton **Base de données**, coche **Ne plus demander sur ce PC**. C'est protégé par ton compte Windows, seulement sur ce PC, pendant 30 jours ; ensuite il est redemandé une fois. À ne pas faire sur un PC partagé. Le bouton **Verrouiller et oublier ce PC** annule tout. Sur un autre PC, et pour exporter ou importer des clés, le mot de passe maître est toujours demandé.

### Étape 6 : ajouter et connecter ton bot

Sur la page **Bots SL**, partie **Ajouter un bot** :

1. **Nom du bot** : un nom simple, sans espace ni accent. Exemple : `MonBot`.
2. **Compte SL** : le nom d'utilisateur du bot, par exemple `monbot.resident`.
3. **Mot de passe** : celui du compte du bot. Clique sur **Ajouter**.
4. Dans le tableau, clique sur **Connecter**. L'état passe à « en marche ».
5. Regarde la fenêtre noire : « Propriétaire reconnu » doit apparaître avec ton nom.

![Page Bots SL avec un bot d'exemple](docs/2-bot-ajoute.png)

« En marche » veut dire que le programme du bot tourne. La fenêtre noire dit s'il est vraiment entré dans Second Life.

### Étape 7 : choisir une IA (facultatif)

Choisis **une seule** option.

**Option A : Gemini, en ligne.** La plus simple pour commencer. Google propose un niveau gratuit, mais il utilise alors les messages pour améliorer ses produits ([conditions et tarifs](https://ai.google.dev/gemini-api/docs/pricing)).
Crée une clé sur <https://aistudio.google.com/apikey> avec **Create API key**. Mets-la sur la ligne `gemini`.

**Option B : OpenRouter, en ligne.** Crée une clé sur <https://openrouter.ai/settings/keys>. Mets-la sur la ligne `OPENROUTER_API_KEY`. Les modèles gratuits ont une [limite par jour](https://openrouter.ai/docs/api/reference/limits) ; d'autres sont payants.

**Option C : Ollama, sur ton PC.** Aucune clé, et les messages ne partent pas vers une IA en ligne. Il faut un PC puissant.

1. Installe Ollama : <https://ollama.com/download/windows>.
2. Ouvre le menu Démarrer, tape `cmd`, valide, puis colle : `ollama pull huihui_ai/gemma-4-abliterated:e4b` (environ 10 Go, modèle non censuré).

**Mettre ou changer une clé plus tard :** ferme la fenêtre noire, ouvre `bots\bots.toml` avec le Bloc-notes, écris la clé, enregistre, puis relance `Tout-lancer.bat`.
La clé est alors rangée, chiffrée, dans la base. Tu peux ensuite l'effacer de `bots.toml`, mais garde ce fichier.

**Activer l'IA :**

1. Connecte le bot au moins une fois (étape 6). Page **Base des bots** : recharge-la avec F5, choisis ton bot dans le menu **Bot** en haut, puis l'onglet **Rôles**.
2. Remplis **Nom**, puis tout en bas **Persona** (obligatoire) : qui est le bot et comment il parle, en quelques phrases. Les autres cases sont facultatives. Clique sur **Créer et activer**.
3. Page **Bots SL**, colonne **IA** : choisis ton IA dans le menu et clique sur **Changer**. Pour l'option C, prends « E4B adulte (local, Ollama, non censuré) ».
4. Clique sur **IA : non (activer)**. Le bouton affiche ensuite « IA : oui (désactiver) ».
5. Déconnecte puis reconnecte le bot. Envoie-lui un message privé : il répond.

![Onglet Rôles, pour écrire la personnalité du bot](docs/3-roles.png)

Onglet **Journal RP** : ce qui s'est dit dans le chat local autour du bot, un fichier par jour, à relire ou à télécharger en `.txt`. Les messages privés n'y sont pas, et le bot ne s'en sert jamais pour répondre. Garde-le pour toi.

Le choix de l'IA vaut pour tous tes bots. Dans le chat local, le bot répond quand on dit son nom. En privé, il répond à toi et aux personnes qu'il connaît déjà, si elles disent son nom.

### Étape 8 : installer le HUD (facultatif)

Le HUD permet de commander tes bots dans Second Life. Il te faut un endroit où tu peux créer des objets.

1. Avec **ton** avatar, crée un cube. Nomme-le `HUD bots`.
2. Dans l'onglet **Contenu** du cube, crée un script pour chaque fichier `.lsl` du dossier `hud-icone`. Il y en a **17**.
3. Ouvre chaque fichier avec le Bloc-notes, copie tout, colle dans le script à la place du texte déjà là, puis enregistre. Donne au script le nom du fichier.
4. Prends le cube dans ton inventaire, puis porte-le sur un point d'attache HUD.
5. Reste à moins de 20 mètres du bot, attends 30 secondes, puis clique sur le cube. Le menu s'ouvre.

Pour l'image : envoie `hud-icone/images/hud-icone-robot-256.png` dans Second Life (cela peut coûter des L$), copie son UUID et colle-le entre les guillemets de `key ICONE = "";` dans le script `HUD-menus`.

### Étape 9 : les tenues

1. Connecte-toi avec un viewer sur le compte du bot, habille-le et enregistre ses tenues. Elles vont dans **My Outfits** (Tenues).
2. Déconnecte le viewer, puis connecte le bot.
3. Avec le HUD : **Tenues**, choisis le numéro du dossier, puis **Mettre cette tenue** (remplace) ou **Ajouter a la tenue**.

Sans HUD, envoie au bot en privé : `!tenue My Outfits/Soiree`.

Une tenue doit être complète, avec le corps, la peau et les cheveux : ce qui n'est pas dedans est retiré, sauf les HUD.
Si tu utilises un AO, écris son chemin dans l'inventaire sur la page **Bots SL**, ligne **AO** (exemple : `AO/MonAO`), puis **Enregistrer**. **AO on** et **AO off** le portent ou le retirent.

### Étape 10 : reset alpha (facultatif)

À remplir seulement si des parties du corps restent invisibles après un changement de tenue, et si tu as un objet qui remet le corps visible puis se détache tout seul.

1. Mets cet objet dans un dossier à la racine de l'inventaire du bot.
2. Page **Bots SL**, ligne **Reset alpha, dossier/objet (facultatif)** : écris le dossier, un `/`, puis le nom exact de l'objet. Exemple : `Reset/Mon objet reset`.
3. Clique sur **Enregistrer**. Il sera porté à chaque changement de tenue. Pour l'enlever, vide la case et enregistre.

### Étape 11 : sauvegarder

Page **Base des bots**, onglet **Base de données** :

1. **Sauvegarder maintenant** fait une copie. Son emplacement s'affiche. Par défaut, c'est le dossier `sauvegardes-slbot`, à côté de celui de SLBotIA.
2. **Tester la dernière sauvegarde** vérifie que la copie est lisible.
3. Coche **Activer la sauvegarde automatique quotidienne**, puis **Enregistrer les réglages de sauvegarde**. Elle se fait seulement si la fenêtre noire est ouverte à l'heure choisie.

### Étape 12 : recevoir les mises à jour

Pas besoin de compte GitHub, de VS Code ni de savoir coder.

**Savoir qu'il y en a une.** À chaque lancement, la fenêtre noire compare ta version à celle de ce dépôt. S'il y a du nouveau, elle écrit « Une mise a jour existe ». Rien ne s'installe sans toi.

**L'installer :**

1. Dans la fenêtre noire, fais Ctrl+C pour arrêter les bots et tout fermer.
2. Double-clique sur **`Mettre-a-jour.bat`** et attends. Ne ferme pas la fenêtre.
3. Quand tu lis « MISE A JOUR REUSSIE », lance `Tout-lancer.bat` comme d'habitude.

Si tu es déjà à jour, il te le dit et s'arrête.

- Tes bots, tes réglages et ta base ne sont **pas modifiés** par la mise à jour. Ils sont aussi copiés avant, avec l'ancien programme, dans `sauvegardes-slbot`, sous-dossier `avant-maj-…`. Cette copie contient tes conversations : ne la partage pas.
- Si le téléchargement ou la préparation échoue, tu gardes ta version actuelle.
- Si des scripts du HUD ont changé, leurs noms s'affichent : recolle-les dans Second Life (étape 8). Pour `HUD-menus`, remets ton UUID dans `ICONE`.

**Être prévenue par e-mail (facultatif, avec un compte GitHub) :** en haut de cette page, clique sur **Watch**, puis **Custom**, coche **Releases** et valide. Vérifie que l'e-mail est activé dans tes [réglages de notifications](https://github.com/settings/notifications), partie Watching.

**En secours, à la main :** sauvegarde (étape 11), ferme tout, télécharge et extrais le ZIP dans un nouveau dossier, puis copies-y tes dossiers `base` et `bots`.

**Revenir à la version d'avant :** ferme tout. Dans `sauvegardes-slbot\avant-maj-…`, copie le contenu de `programme` dans ton dossier SLBotIA en remplaçant les fichiers. Si la base pose problème, fais pareil avec `donnees` : tu perds alors ce qui a été enregistré depuis.

---

## Erreurs fréquentes

| Ce que tu vois | Ce qu'il faut faire |
|---|---|
| « Le SDK .NET 10 n'est pas installe » | Refais l'étape 3 en prenant le **SDK**, puis relance. |
| « La compilation a echoue » | Vérifie ta connexion internet et que le ZIP est bien **extrait**, puis relance. |
| « Mot de passe incorrect, ou base illisible » | Mot de passe maître faux, ou de moins de 12 caractères. |
| Faute de frappe dans le tout premier mot de passe maître | Si tu n'as encore rien créé : ferme tout, supprime le dossier `base`, relance. **Cela efface tout ce qu'il contient.** |
| « Base non déverrouillée » | Ferme la fenêtre noire, relance et donne ton mot de passe maître. |
| « MISE A JOUR NON FAITE » | La raison est écrite juste après. Ta version actuelle marche toujours ; réessaie plus tard. |
| Le menu **Bot** est vide sur la page Base des bots | Connecte le bot une fois, puis recharge la page avec F5. |
| La page ne s'ouvre pas | La fenêtre noire doit rester ouverte. Essaie <http://127.0.0.1:8765/>. |
| « Connexion refusée : nom ou mot de passe incorrect » | Ajoute le bot à nouveau avec le **même nom**, le même compte et le bon mot de passe : il est remplacé. |
| « Second Life demande la vérification en deux étapes » | Connecte-toi une fois au compte du bot avec un viewer, ou désactive cette vérification pour ce compte. |
| « Le serveur demande une action de ta part » | Connecte-toi une fois au compte du bot avec un viewer et accepte le message. |
| « Ce compte semble déjà connecté ailleurs » | Ferme le viewer ouvert sur le compte du bot. |
| « Propriétaire … introuvable », ou le bot n'obéit pas | Corrige `proprietaire` dans `bots\bots.toml` (ton UUID marche aussi), puis relance. |
| « Aucune clé pour… » | Ajoute ta clé (étape 7), puis relance. |
| Le bot est en ligne mais ne répond pas | Vérifie que l'IA est sur « oui », qu'un rôle est actif, et dis son nom. |
| Le HUD dit « Aucun bot connecté pour le moment » | Approche-toi à moins de 20 mètres, attends 30 secondes et vérifie `proprietaire`. |
| Un changement de tenue échoue | La raison est écrite dans la fenêtre noire. Vérifie que la tenue est complète. |

## Commandes utiles

À envoyer au bot en message privé. Lui seul les reçoit, et seul le propriétaire est obéi. **La réponse s'affiche dans la fenêtre noire**, pas dans Second Life.

| Commande | Effet |
|---|---|
| `!aide` | Liste des commandes |
| `!statut` | Lieu et état du bot |
| `!assis` / `!debout` | S'asseoir par terre / se lever |
| `!assis <uuid>` | S'asseoir sur un objet |
| `!tenue <dossier>` / `!ajoute <dossier>` | Mettre / ajouter une tenue |
| `!dis <texte>` | Parler dans le chat local |
| `!silence` / `!parle` | Couper / remettre les réponses de l'IA |
| `!musique flux` / `!musique off` | Écouter la radio du lieu / arrêter. La première fois, un modèle de 75 à 470 Mo est téléchargé. |
| `!pause` | Déconnecter le bot. Pour le relancer, supprime d'abord le fichier `PAUSE` dans `bots\MonBot`. |

## Sécurité

**Ne partage jamais, ni avec une amie, ni avec une IA, ni en ligne :**

- le dossier `base` : il contient les conversations et les souvenirs de tes bots, **non chiffrés** ;
- le dossier `bots`, avec `bots.toml` et les journaux ;
- le **journal RP** (`bots\MonBot\journal-rp`, et les fichiers `.txt` téléchargés) : il contient les paroles d'autres personnes, qui n'ont pas dit oui à une diffusion ;
- tes sauvegardes, tes clés, tes mots de passe et ton mot de passe maître ;
- une capture d'écran de la fenêtre noire ou de la page Base des bots sans la relire.

Les mots de passe et les clés sont chiffrés dans la base avec ton mot de passe maître.
Une clé a fuité ? Supprime-la sur le site de l'IA et crée-en une autre. Un mot de passe ? Change-le.

Les deux pages ne sont accessibles que depuis ton PC. Au lancement, le programme contacte GitHub seulement pour lire le numéro de la dernière version. Avec une IA en ligne, **y compris en mode intime**, les messages adressés au bot et ce qu'il retient des personnes sont envoyés à ce service.
Le bot enregistre les messages qu'il voit : préviens les personnes qui lui parlent.

## Licence

© 2026-2027 Théoa. Tous droits réservés. Le texte complet est dans [LICENSE](LICENSE).

- **Autorisé** : installation et usage personnel, gratuitement, pour les copines et copains de Théoa.
- **Interdit sans l'accord écrit de Théoa** : modification, redistribution et usage commercial.
- **Obligatoire** : garder la mention « SLBotIA, par Théoa ».

Les bibliothèques utilisées gardent leur propre licence, indiquée dans LICENSE.
Les images du robot ont été générées par IA.
Second Life est une marque de Linden Lab ; ce projet n'est pas lié à Linden Lab.
