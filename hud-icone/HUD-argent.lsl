// HUD SLBot IA — L$ du bot : solde et envoi au propriétaire.
// Reçoit de HUD-menus (llMessageLinked, num 48 ; texte = nom du bot, clé = bot), depuis le menu Plus.
// Menu : Solde (affiche le solde), Envoyer (demande le montant, puis confirme), Retour.
// Commandes au bot via 10 -> HUD-envoi : « !solde @canal », « !envoie montant @canal ».
// Réponses du bot sur canalBot (filtrées sur le bot) :
//   [argent] solde|X   [argent] envoye|N|X   [argent] pasassez|X   [argent] erreur|texte
// Au retour : répond 50 à HUD-menus (texte = nom du bot, clé = bot).

integer canal;       // menus et saisies (propriétaire)
integer ecoute;
integer canalBot;    // réponses du bot
integer ecouteBot;
string nomBot;
key cleBot;
string etat;         // "menu", "solde", "montant", "confirm", "envoi"
string suite;        // après le solde : "voir" ou "envoyer"
integer soldeActuel;
integer montant;

envoyer(string commande)
{
    llMessageLinked(LINK_THIS, 10, commande, cleBot);
}

fermer()
{
    llListenRemove(ecoute);
    llListenRemove(ecouteBot);
    llSetTimerEvent(0.0);
}

ouvrirMenu()
{
    etat = "menu";
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llDialog(llGetOwner(), "Bot : " + nomBot + "\nL$ du bot.", ["Solde", "Envoyer", "Retour"], canal);
    llSetTimerEvent(60.0);
}

demanderSolde(string apres)
{
    etat = "solde";
    suite = apres;
    llListenRemove(ecouteBot);
    ecouteBot = llListen(canalBot, "", cleBot, "");
    envoyer("!solde @" + (string)canalBot);
    llSetTimerEvent(10.0);
}

// Fenêtre de saisie : le solde exact restant sur le bot est affiché dans le texte.
demanderMontant()
{
    etat = "montant";
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llTextBox(llGetOwner(), "Solde du bot : " + (string)soldeActuel + " L$\nMontant à envoyer à toi (L$) :", canal);
    llSetTimerEvent(300.0);
}

gererReponse(string msg)
{
    if (llSubStringIndex(msg, "[argent]") != 0) return;
    list p = llParseString2List(msg, ["|"], []);
    string genre = llList2String(p, 0);

    if (genre == "[argent] solde")
    {
        soldeActuel = (integer)llList2String(p, 1);
        if (etat != "solde") return;
        if (suite == "envoyer") demanderMontant();
        else
        {
            llOwnerSay(nomBot + " : solde " + (string)soldeActuel + " L$.");
            ouvrirMenu();
        }
    }
    else if (genre == "[argent] envoye")
    {
        soldeActuel = (integer)llList2String(p, 2);
        llOwnerSay(nomBot + " : envoyé " + llList2String(p, 1) + " L$. Il reste " + (string)soldeActuel + " L$ sur le bot.");
        ouvrirMenu();
    }
    else if (genre == "[argent] pasassez")
    {
        soldeActuel = (integer)llList2String(p, 1);
        llOwnerSay("Pas assez de L$ : il reste " + (string)soldeActuel + " L$ sur le bot. Rien n'a été envoyé.");
        ouvrirMenu();
    }
    else if (genre == "[argent] erreur")
    {
        llOwnerSay(llList2String(p, 1));
        ouvrirMenu();
    }
}

default
{
    state_entry()
    {
        canal = -1 - (integer)llFrand(1000000000.0);
        canalBot = -1 - (integer)llFrand(1000000000.0);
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
        if (num != 48) return;
        nomBot = str;
        cleBot = id;
        ouvrirMenu();
    }

    listen(integer ch, string name, key k, string msg)
    {
        if (ch == canalBot) { gererReponse(msg); return; }

        string t = llStringTrim(msg, STRING_TRIM);

        // Saisie du montant (llTextBox) d'abord, pour qu'un texte tapé ne soit pas pris pour un bouton.
        if (etat == "montant")
        {
            integer n = (integer)t;
            if (t == "" || n <= 0 || (string)n != t)
            {
                llOwnerSay("Montant invalide : rien n'a été envoyé.");
                ouvrirMenu();
                return;
            }
            if (n > soldeActuel)
            {
                llOwnerSay("Pas assez de L$ : il reste " + (string)soldeActuel + " L$ sur le bot. Rien n'a été envoyé.");
                ouvrirMenu();
                return;
            }
            montant = n;
            etat = "confirm";
            llDialog(llGetOwner(), "Envoyer " + (string)n + " L$ à toi ?\nSolde actuel du bot : " + (string)soldeActuel + " L$.", ["Oui", "Non"], canal);
            return;
        }

        if (etat == "confirm")
        {
            if (t == "Oui")
            {
                etat = "envoi";
                envoyer("!envoie " + (string)montant + " @" + (string)canalBot);
                llSetTimerEvent(15.0);
            }
            else ouvrirMenu();
            return;
        }

        if (etat == "menu")
        {
            if (msg == "Retour") { fermer(); llMessageLinked(LINK_THIS, 50, nomBot, cleBot); return; }
            if (msg == "Solde") { demanderSolde("voir"); return; }
            if (msg == "Envoyer") { demanderSolde("envoyer"); return; }
        }
    }

    timer()
    {
        if (etat == "solde" || etat == "envoi")
        {
            llOwnerSay("Pas de réponse du bot. Vérifie qu'il est connecté.");
            ouvrirMenu();
            return;
        }
        fermer();
    }
}
