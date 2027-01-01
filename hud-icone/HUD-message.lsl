// HUD SLBot IA — message au bot (chat local ou IM).
// Reçoit de HUD-menus (llMessageLinked, num 60 ; texte = nom du bot, clé = bot).
// Menu : Local (envoie « !dis texte » : le bot parle dans le chat local), IM (demande l'UUID,
// puis le texte, envoie « !im UUID texte »), Retour.
// Saisie par llTextBox : la fenêtre reste ouverte 5 minutes.
// Au retour : répond 50 à HUD-menus (texte = nom du bot, clé = bot).
// Envoi des commandes : 10 -> HUD-envoi.

integer canal;
integer ecoute;
string etat;        // "choix", "local", "uuid", "im"
string cibleNom;
key cibleKey;
string cibleUuid;

envoyer(string commande)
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

// Boîte de saisie : la fenêtre reste ouverte 5 minutes.
demanderTexte(string question)
{
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llTextBox(llGetOwner(), question, canal);
    llSetTimerEvent(300.0);
}

menuChoix()
{
    etat = "choix";
    ouvrir("Message à " + cibleNom + "\nLocal : chat local. IM : une personne (UUID).", ["Local", "IM", "Retour"]);
}

retour()
{
    llListenRemove(ecoute);
    llSetTimerEvent(0.0);
    llMessageLinked(LINK_THIS, 50, cibleNom, cibleKey);
}

default
{
    state_entry()
    {
        canal = -1 - (integer)llFrand(1000000000.0);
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
        if (num != 60) return;
        cibleNom = str;
        cibleKey = id;
        menuChoix();
    }

    listen(integer ch, string name, key k, string msg)
    {
        string t = llStringTrim(msg, STRING_TRIM);

        // Saisies (llTextBox) d'abord, pour qu'un texte tapé (ex. « Retour ») ne soit pas pris pour un bouton.
        if (etat == "local")
        {
            if (t != "") envoyer("!dis " + t);
            menuChoix();
            return;
        }
        if (etat == "uuid")
        {
            if ((key)t == NULL_KEY) { llOwnerSay("UUID invalide : rien n'a été envoyé."); menuChoix(); return; }
            cibleUuid = t;
            etat = "im";
            demanderTexte("Message à envoyer en IM :");
            return;
        }
        if (etat == "im")
        {
            if (t != "") envoyer("!im " + cibleUuid + " " + t);
            menuChoix();
            return;
        }

        // Menu Local / IM / Retour
        if (msg == "Retour") { retour(); return; }
        if (msg == "Local") { etat = "local"; demanderTexte("Texte à dire dans le chat local :"); return; }
        if (msg == "IM") { etat = "uuid"; demanderTexte("UUID de la personne :"); return; }
    }

    timer()
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
    }
}
