# Tuto pour débutants : installer et lancer SLBotIA-nouveau

Ce tuto explique, pas à pas, comment installer et lancer les bots.
Il est écrit pour quelqu'un qui découvre le sujet. Le fichier `LISEZ-MOI.md` est plus technique.

---

## 1. Ce qu'il faut installer

**Obligatoire**

- **Le SDK .NET 10** : c'est le kit qui permet de compiler le programme.
  Télécharge-le sur https://dotnet.microsoft.com/download (choisis .NET 10, le SDK, pas seulement le « runtime »).

**Seulement si tu en as besoin**

- **VB-CABLE** : un câble audio virtuel. Il sert si tu veux que le bot écoute la musique que tu joues dans Firestorm (`!musique cable`).
  Après l'installation, redémarre le PC.
- **Firestorm** : le viewer Second Life. Il sert à jouer la musique et à porter les AO (les animations).

Tu n'as pas besoin de Firestorm pour simplement lancer les bots.

---

## 2. Les étapes

1. **Ouvre le dossier** `SLBotIA-nouveau`.
2. **Double-clique sur `Compiler.bat`.** Il prépare le programme.
   La première fois, il télécharge les bibliothèques tout seul. Il faut donc une connexion internet.
   Attends le message « Compilation terminée ». Si tu vois « La compilation a échoué », copie les lignes d'erreur pour demander de l'aide.
3. **Double-clique sur `Lancer.bat`.** Une fenêtre noire s'ouvre : c'est normal. C'est le panneau des bots.
4. **Ouvre la page de connexion** : http://127.0.0.1:8765/
   Elle s'ouvre toute seule après quelques secondes. Sinon, copie l'adresse dans ton navigateur.
5. **Connecte les bots.** Sur la page, clique sur **Connecter** à côté du bot.
   Son état doit passer à « en marche ». Le journal du bot apparaît dans la fenêtre noire.

Pour arrêter un bot, clique sur **Déconnecter**. Pour tout arrêter, ferme la fenêtre noire avec Ctrl+C.

---

## 3. Créer un bot

Un bot a trois choses : un nom de dossier, un compte Second Life, et un mot de passe.

**Méthode simple : la page.**
Sur la page, clique sur **Ajouter un bot**. Indique :
- le nom du dossier (par exemple `Azazel`) ;
- le compte SL (`prenom` ou `prenom.nom`) ;
- le mot de passe.

La page crée ce qu'il faut tout seul.

**Ce qui est créé :**
- `bots/bots.toml` : les identifiants de tous les bots. Une section par bot.
- `bots/<Nom>/config.toml` : les réglages propres à ce bot.

**Règle importante : pas de mot de passe dans le dépôt.**
Le fichier `bots/bots.toml` contient des mots de passe. Il est exclu de git, c'est voulu.
Ne le mets jamais sur internet et ne l'envoie à personne.

**Le propriétaire.** Pour que le bot t'obéisse, il doit connaître ton nom.
Mets ton nom d'utilisateur Second Life (ou ton UUID) dans `bots/bots.toml`, à la ligne `proprietaire = "..."`.
Tu peux aussi le mettre dans `config.toml` du bot, sous `[bot]`.

---

## 4. Les commandes de base

Tu envoies ces commandes au bot par messagerie privée (IM) dans Second Life. Seul le propriétaire peut les donner.

- **!aide** : affiche la liste des commandes.
- **!statut** : dit si le bot est en ligne, où il est, et quel mode d'IA il utilise.
- **!musique** : sans rien ajouter, dit si le bot écoute la musique.
  - **!musique flux** : écoute le flux radio.
  - **!musique cable** : écoute ce que tu joues dans Firestorm (passe par VB-CABLE).
  - **!musique sortie** : écoute la sortie son du PC (sans VB-CABLE).
  - **!musique off** : arrête l'écoute.
- **!assis** : le bot s'assoit par terre. Avec une clé d'objet, il s'assoit sur l'objet : `!assis <uuid de l'objet>`.
- **!debout** : le bot se lève.
- **!animauto** : gère les animations automatiques (AO) du dossier `#AO`.
  - **!animauto on** : les active.
  - **!animauto off** : les arrête.
  - **!animauto etat** : dit où on en est.
- **!inv** : affiche le contenu de l'inventaire du bot. `!inv chercher <texte>` cherche un objet.
- **!attache** : porte un objet ou un dossier de tenue. Exemple : `!attache Tenues/Soiree`.
- **!detache** : enlève un objet porté. Exemple : `!detache Tenues/Soiree`.

Certaines commandes ne marchent pas pour tous les bots. Le bot répond alors « indisponible ». C'est normal : c'est une règle de sécurité, pas une panne.

---

## 5. Les problèmes fréquents

- **« Oreille éteinte »** : la musique n'est pas lancée. Envoie `!musique flux`, `!musique cable` ou `!musique sortie` pour l'allumer.
- **La première musique prend du temps** : au premier lancement de l'écoute, le programme télécharge le modèle Whisper (de 75 à 470 Mo selon le modèle). Il ne le fait qu'une fois. Laisse-le finir.
- **Des lignes « ALERTE » au démarrage** : par exemple « AO : lecture de l'inventaire impossible ». Si tu n'utilises pas les AO, tu peux les ignorer. Sinon, vérifie que le dossier `#AO` existe dans l'inventaire du bot.
- **« Ce compte semble déjà connecté ailleurs »** : le même compte est ouvert dans un autre viewer. Ferme-le, puis reconnecte le bot.
- **Mauvais mot de passe** : le bot s'arrête avec un message clair. Corrige le mot de passe dans la page, puis reconnecte.
- **`Compiler.bat` échoue** : vérifie que le SDK .NET 10 est bien installé, puis relance-le.
- **La page ne s'ouvre pas** : vérifie que `Lancer.bat` tourne toujours. L'adresse doit être exactement http://127.0.0.1:8765/
