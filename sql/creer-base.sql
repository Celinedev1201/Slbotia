-- Base partagée des bots (SLBotIA-nouveau). Schéma seul, sans données.
-- Création manuelle (optionnel : le bot crée la base tout seul au démarrage) :
--   sqlite3 base\slbot.db < sql\creer-base.sql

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
    cree_le  TEXT NOT NULL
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
    archivee             INTEGER NOT NULL DEFAULT 0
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
    cree_le        TEXT NOT NULL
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
    cree_le     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS messages_avatar ON messages(bot_id, avatar_id, id);
CREATE TABLE IF NOT EXISTS migrations (
    cle      TEXT PRIMARY KEY,
    fait_le  TEXT NOT NULL
);
