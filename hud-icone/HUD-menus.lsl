// HUD SLBot IA — menu principal (choix du bot, actions de base, statut, s'asseoir).
// Les sous-menus sont dans leurs propres scripts, ouverts par link_message :
//   40 Musique -> HUD-musique    41 Tenues -> HUD-tenues    42 Poses objet -> HUD-poses    45 AO -> HUD-ao
//   46 Hauteur (Monter, Descendre, Reset) -> HUD-hauteur (menu principal)
//   47 Rotation (Gauche, Droite, Retour) -> HUD-rotation
//   48 L$ (Solde, Envoyer, Retour) -> HUD-argent, dans le menu Plus
//   45 AO -> HUD-ao (deuxième page)
//   Plus : deuxième page (Message, AO, Retour).
//   70 Par terre -> HUD-SitGround ; 71 Debout -> HUD-debout (texte = nom du bot, clé = bot).
//   60 Message -> HUD-message (Local ou IM, saisie par llTextBox).
//   12 = S'asseoir : boîte de saisie de l'UUID (texte = nom du bot, clé = bot) -> HUD-assis
//   13 = Se déplacer : boîte de saisie de l'UUID (texte = nom du bot, clé = bot) -> HUD-deplacer
//   44 = on vient de s'asseoir sur un objet (texte = nom du bot, clé = bot) -> HUD-poses charge les noms
//   Chaque sous-menu répond 50 (retour au menu principal) : texte = nom du bot, clé = bot.
// Envoyé : 10 = commande au bot (texte = commande, clé = bot)  -> HUD-envoi
//          11 = demande de statut (clé = bot)                   -> HUD-statut
// Reçu   : 20 = entrée de la liste des bots ("bot|nom|uuid")    <- HUD-decouverte
//          21 = la liste recommence (vider)                    <- HUD-decouverte
//          50 = retour d'un sous-menu (texte = nom du bot, clé = bot)
//
// Image : envoie icone-bot.png avec ton compte (environ 10 L$), puis colle son UUID dans ICONE.
// Tant que ICONE est vide, le HUD n'affiche pas d'image.

key ICONE = "";

integer canal;
integer ecoute;

list musNoms;     // noms affichés des bots
list musCles;     // UUID des avatars

string cibleNom;  // bot choisi
key cibleKey;
string etat;      // "bot", "action", "objet"

string coupe(string s)
{
    s = llStringTrim(s, STRING_TRIM);
    if (llStringLength(s) > 20) s = llGetSubString(s, 0, 19); // marge : un bouton accepte 24 octets
    if (s == "") s = "?";
    return s;
}

// Texte flottant : indique le bot contrôlé. Vide quand aucun bot n'est choisi.
marquer(string nom)
{
    if (nom == "") llSetText("", <1.0, 1.0, 1.0>, 0.0);
    else llSetText("Contrôle : " + nom, <1.0, 1.0, 1.0>, 1.0);
}

// Ordre envoyé à HUD-envoi, avec l'affichage dans le chat du propriétaire.
envoyerCommande(string commande)
{
    llMessageLinked(LINK_THIS, 10, commande, cibleKey);
    llOwnerSay(cibleNom + " ← " + commande);
}

ouvrir(string texte, list boutons)
{
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llDialog(llGetOwner(), texte, boutons, canal);
    llSetTimerEvent(60.0);
}

// Ouvre un sous-menu (script à part) : il reçoit le nom et la clé du bot, et répond 50 au retour.
ouvrirSousMenu(integer numero)
{
    etat = "sous";
    llListenRemove(ecoute);
    llSetTimerEvent(0.0);
    llMessageLinked(LINK_THIS, numero, cibleNom, cibleKey);
}

menuPlus()
{
    etat = "plus";
    ouvrir("Bot : " + cibleNom + "\nPlus d'actions ?", ["Message", "AO", "Musique", "L$", "Mode", "Retour"]);
}

menuBot()
{
    etat = "bot";
    list b = [];
    integer i;
    integer n = llGetListLength(musNoms);
    for (i = 0; i < n && i < 10; ++i) b += [coupe(llList2String(musNoms, i))];
    b += ["Fermer"];
    ouvrir("Quel bot ?", b);
}

menuAction()
{
    etat = "action";
    ouvrir("Bot : " + cibleNom + "\nQue faire ?",
        ["S'asseoir", "Se déplacer", "Par terre", "Debout", "Tenues", "Poses objet", "Statut", "Hauteur", "Rotation", "Plus", "Retour", "Fermer"]);
}

default
{
    state_entry()
    {
        canal = -1 - (integer)llFrand(1000000000.0);
        musNoms = []; musCles = [];
        if (ICONE != NULL_KEY) llSetTexture(ICONE, ALL_SIDES);
    }

    changed(integer c)
    {
        if (c & (CHANGED_INVENTORY | CHANGED_OWNER)) llResetScript();
    }

    attach(key id)
    {
        if (id != NULL_KEY) llResetScript();
    }

    link_message(integer sender, integer num, string str, key id)
    {
        if (num == 20)
        {
            // « genre|nom|valeur » : le premier | sépare le genre, le second le nom
            integer p1 = llSubStringIndex(str, "|");
            string genre = llGetSubString(str, 0, p1 - 1);
            string reste = llGetSubString(str, p1 + 1, -1);
            integer p2 = llSubStringIndex(reste, "|");
            string nom = llGetSubString(reste, 0, p2 - 1);
            string valeur = llGetSubString(reste, p2 + 1, -1);
            if (genre == "bot") { musNoms += [nom]; musCles += [(key)valeur]; }
        }
        else if (num == 21)
        {
            musNoms = []; musCles = [];
        }
        else if (num == 50)
        {
            // retour d'un sous-menu : on reprend le même bot
            cibleNom = str;
            cibleKey = id;
            marquer(cibleNom);
            menuAction();
        }
    }

    touch_start(integer n)
    {
        if (llDetectedKey(0) != llGetOwner()) return;
        if (llGetListLength(musNoms) == 0) { llOwnerSay("Aucun bot connecté pour le moment."); return; }
        if (llGetListLength(musNoms) == 1)
        {
            cibleKey = llList2Key(musCles, 0);
            cibleNom = llList2String(musNoms, 0);
            marquer(cibleNom);
            menuAction();
        }
        else menuBot();
    }

    listen(integer ch, string name, key id, string msg)
    {
        llSetTimerEvent(60.0);
        if (msg == "Fermer") { llListenRemove(ecoute); llSetTimerEvent(0.0); marquer(""); return; }

        if (etat == "bot")
        {
            integer i;
            integer n = llGetListLength(musNoms);
            for (i = 0; i < n; ++i)
                if (coupe(llList2String(musNoms, i)) == msg)
                {
                    cibleKey = llList2Key(musCles, i);
                    cibleNom = llList2String(musNoms, i);
                    marquer(cibleNom);
                    menuAction();
                    return;
                }
            return;
        }

        if (etat == "plus")
        {
            if (msg == "Retour") { menuAction(); return; }
            if (msg == "Message") { ouvrirSousMenu(60); return; }
            if (msg == "AO") { ouvrirSousMenu(45); return; }
            if (msg == "Musique") { ouvrirSousMenu(40); return; }
            if (msg == "L$") { ouvrirSousMenu(48); return; }
            if (msg == "Mode") { llMessageLinked(LINK_SET, 90, "mode", cibleKey); return; }
            return;
        }

        if (etat == "action")
        {
            if (msg == "Retour") { menuBot(); return; }
            if (msg == "Par terre") { llMessageLinked(LINK_THIS, 70, cibleNom, cibleKey); menuAction(); return; }
            if (msg == "Debout") { llMessageLinked(LINK_THIS, 71, cibleNom, cibleKey); menuAction(); return; }
            if (msg == "Statut") { llMessageLinked(LINK_THIS, 11, "", cibleKey); menuAction(); return; }
            if (msg == "Hauteur") { ouvrirSousMenu(46); return; }
            if (msg == "Rotation") { ouvrirSousMenu(47); return; }
            if (msg == "Plus") { menuPlus(); return; }
            if (msg == "Tenues") { ouvrirSousMenu(41); return; }
            if (msg == "Poses objet") { ouvrirSousMenu(42); return; }
            if (msg == "S'asseoir") { llMessageLinked(LINK_THIS, 12, cibleNom, cibleKey); return; }
            if (msg == "Se déplacer") { llMessageLinked(LINK_THIS, 13, cibleNom, cibleKey); return; }
            return;
        }
    }

    timer()
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
        marquer("");
    }
}
