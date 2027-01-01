-- Base partagée des bots. Schéma seul, sans données.
-- Il est identique à BaseBots.Schema (src\SLBot\Memory\BaseBots.cs). Le bot et la page admin créent
-- aussi ces tables toutes seules (Structure) ; ce fichier sert seulement à créer la base à la main :
--   sqlite3 base\slbot.db < sql\creer-base.sql
-- Au démarrage, le bot (et la page admin) ajoutent aussi les colonnes récentes : lien, mode_impose, profil_intime,
-- noyau, profil_normal, profil_family, mode, verrouillee, jour (fonction Structure).

CREATE TABLE IF NOT EXISTS bots (
    id       INTEGER PRIMARY KEY,
    nom      TEXT NOT NULL UNIQUE,
    cree_le  TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS roles (
    id       INTEGER PRIMARY KEY,
    bot_id   INTEGER NOT NULL REFERENCES bots(id),
    nom      TEXT NOT NULL,
    version  INTEGER NOT NULL,
    persona  TEXT NOT NULL,
    actif    INTEGER NOT NULL DEFAULT 0,
    cree_le  TEXT NOT NULL,
    noms         TEXT NOT NULL DEFAULT '',
    mots_intimes TEXT NOT NULL DEFAULT ''
);
CREATE UNIQUE INDEX IF NOT EXISTS roles_un_actif ON roles(bot_id) WHERE actif = 1;
CREATE TABLE IF NOT EXISTS personnes (
    id                   INTEGER PRIMARY KEY,
    bot_id               INTEGER NOT NULL REFERENCES bots(id),
    avatar_id            TEXT NOT NULL,
    nom_compte           TEXT NOT NULL DEFAULT '',
    nom_affiche          TEXT NOT NULL DEFAULT '',
    surnom               TEXT NOT NULL DEFAULT '',
    premiere_vue         TEXT NOT NULL,
    derniere_vue         TEXT NOT NULL,
    conversations        INTEGER NOT NULL DEFAULT 0,
    rencontree_en_local  INTEGER NOT NULL DEFAULT 0,
    archivee             INTEGER NOT NULL DEFAULT 0,
    infos_fixes          TEXT NOT NULL DEFAULT '',
    resume_famille       TEXT NOT NULL DEFAULT '',
    resume_normal        TEXT NOT NULL DEFAULT ''
);
CREATE UNIQUE INDEX IF NOT EXISTS personnes_actives ON personnes(bot_id, avatar_id) WHERE archivee = 0;
CREATE TABLE IF NOT EXISTS notes (
    id           INTEGER PRIMARY KEY,
    personne_id  INTEGER NOT NULL REFERENCES personnes(id) ON DELETE CASCADE,
    texte        TEXT NOT NULL,
    origine      TEXT NOT NULL CHECK (origine IN ('ia', 'proprietaire')),
    role_id      INTEGER REFERENCES roles(id),
    cree_le      TEXT NOT NULL,
    archivee     INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS notes_personne ON notes(personne_id, archivee);
CREATE TABLE IF NOT EXISTS resumes (
    personne_id  INTEGER PRIMARY KEY REFERENCES personnes(id) ON DELETE CASCADE,
    texte        TEXT NOT NULL,
    manuel       INTEGER NOT NULL DEFAULT 0,
    modifie_le   TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS fiches (
    id      INTEGER PRIMARY KEY,
    bot_id  INTEGER NOT NULL REFERENCES bots(id),
    titre   TEXT NOT NULL,
    noms    TEXT NOT NULL DEFAULT '',
    texte   TEXT NOT NULL,
    UNIQUE (bot_id, titre)
);
CREATE TABLE IF NOT EXISTS echanges (
    id             INTEGER PRIMARY KEY,
    bot_id         INTEGER NOT NULL REFERENCES bots(id),
    role_id        INTEGER REFERENCES roles(id),
    personne_id    INTEGER REFERENCES personnes(id) ON DELETE CASCADE,
    canal          TEXT NOT NULL,
    texte_recu     TEXT NOT NULL,
    texte_repondu  TEXT NOT NULL,
    resume         TEXT NOT NULL DEFAULT '',
    cree_le        TEXT NOT NULL,
    mode           TEXT NOT NULL DEFAULT 'normal'
);
CREATE INDEX IF NOT EXISTS echanges_personne ON echanges(personne_id);
CREATE TABLE IF NOT EXISTS messages (
    id          INTEGER PRIMARY KEY,
    bot_id      INTEGER NOT NULL REFERENCES bots(id),
    avatar_id   TEXT NOT NULL,
    nom         TEXT NOT NULL,
    de_bot      INTEGER NOT NULL DEFAULT 0,
    canal       TEXT NOT NULL CHECK (canal IN ('local', 'IM')),
    texte       TEXT NOT NULL,
    cree_le     TEXT NOT NULL,
    mode        TEXT NOT NULL DEFAULT 'normal'
);
CREATE INDEX IF NOT EXISTS messages_avatar ON messages(bot_id, avatar_id, id);
CREATE TABLE IF NOT EXISTS objets_bot (
    id            INTEGER PRIMARY KEY,
    bot_id        INTEGER NOT NULL REFERENCES bots(id),
    nom           TEXT NOT NULL,
    role_id       INTEGER REFERENCES roles(id),
    item_uuid     TEXT NOT NULL,
    objet_uuid    TEXT,
    point_attache TEXT,
    lie_ao        INTEGER NOT NULL DEFAULT 0,
    cree_le       TEXT NOT NULL,
    maj_le        TEXT NOT NULL,
    UNIQUE (bot_id, nom)
);
CREATE TABLE IF NOT EXISTS commandes_hud (
    id        INTEGER PRIMARY KEY,
    bot_id    INTEGER NOT NULL REFERENCES bots(id),
    action    TEXT NOT NULL,
    item_uuid TEXT NOT NULL,
    cree_le   TEXT NOT NULL,
    fait_le   TEXT
);
CREATE TABLE IF NOT EXISTS etat_bot (
    bot_id  INTEGER PRIMARY KEY REFERENCES bots(id),
    mode    TEXT NOT NULL DEFAULT 'normal' CHECK (mode IN ('normal', 'family', 'intime')),
    maj     TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS sessions_bot (
    id                INTEGER PRIMARY KEY,
    bot_id            INTEGER NOT NULL REFERENCES bots(id),
    started_at        TEXT NOT NULL,
    stopped_at        TEXT,
    last_heartbeat_at TEXT NOT NULL,
    last_scene_summary TEXT NOT NULL DEFAULT '',
    pending_topics    TEXT NOT NULL DEFAULT ''
);
CREATE TABLE IF NOT EXISTS scenes_modes (
    bot_id  INTEGER NOT NULL REFERENCES bots(id),
    mode    TEXT NOT NULL CHECK (mode IN ('normal', 'family', 'intime')),
    resume  TEXT NOT NULL DEFAULT '',
    lignes  TEXT NOT NULL DEFAULT '[]',
    maj     TEXT NOT NULL,
    PRIMARY KEY (bot_id, mode)
);
CREATE TABLE IF NOT EXISTS resumes_modes (
    personne_id  INTEGER NOT NULL REFERENCES personnes(id) ON DELETE CASCADE,
    mode         TEXT NOT NULL CHECK (mode IN ('family', 'intime')),
    texte        TEXT NOT NULL DEFAULT '',
    verrouille   INTEGER NOT NULL DEFAULT 0,
    modifie_le   TEXT NOT NULL,
    PRIMARY KEY (personne_id, mode)
);
CREATE TABLE IF NOT EXISTS textes_bot (
    bot_id  INTEGER NOT NULL REFERENCES bots(id),
    cle     TEXT NOT NULL CHECK (cle IN ('contexte', 'exemples', 'rappel', 'rappel_calme')),
    texte   TEXT NOT NULL DEFAULT '',
    maj     TEXT NOT NULL,
    PRIMARY KEY (bot_id, cle)
);
CREATE TABLE IF NOT EXISTS migrations (
    cle      TEXT PRIMARY KEY,
    fait_le  TEXT NOT NULL
);
