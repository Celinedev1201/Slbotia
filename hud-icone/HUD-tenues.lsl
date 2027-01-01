// HUD SLBot IA — sous-menu Tenues : navigation par dossier dans My Outfits.
// Ouvert par HUD-menus (link_message 41, texte = nom du bot, clé = bot). Retour au menu principal : 50.
// Le bot répond sur canalTenues par « [dossier]|liens|Nom1|Nom2... » (liens = 1 si le dossier contient des tenues).
// Un clic sur un dossier ouvre son niveau. Dans un dossier qui contient des liens :
// « Mettre cette tenue » (remplace) et « Ajouter a la tenue » (ajoute), pour tous les liens du dossier.
// Retour remonte d'un niveau ; à la racine, « Fermer » revient au menu principal.

string DOSSIER_TENUES = "My Outfits";

integer canal;          // boîte de choix (dialogue)
integer ecoute;
integer canalTenues;    // canal de réponse du bot
integer ecouteTenues;
string chemin;          // dossier affiché, par exemple "My Outfits/classe"
list pile;              // dossiers précédents, pour Retour
list noms;              // sous-dossiers du dossier affiché
integer liens;          // 1 si ce dossier contient des tenues (liens)
integer debut;          // index du premier dossier de la page affichée
list affiches;          // libellés des dossiers sur la page affichée
string cibleNom;
key cibleKey;
integer page;
integer ouvert;         // TRUE quand le menu Tenues est affiché

string coupe(string s)
{
    s = llStringTrim(s, STRING_TRIM);
    if (llStringLength(s) > 18) s = llGetSubString(s, 0, 17);
    if (s == "") s = "?";
    return s;
}

ouvrir(string texte, list boutons)
{
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llDialog(llGetOwner(), texte, boutons, canal);
    llSetTimerEvent(60.0);
}

// Demande au bot le contenu du dossier affiché ; réponse sur canalTenues.
demander()
{
    llListenRemove(ecouteTenues);
    ecouteTenues = llListen(canalTenues, "", cibleKey, "");
    llMessageLinked(LINK_THIS, 10, "!tenues @" + (string)canalTenues + " " + chemin, cibleKey);
}

integer enRacine()
{
    return chemin == DOSSIER_TENUES;
}

// Affiché pendant la lecture du bot, pour ne pas montrer le contenu du dossier précédent.
chargement()
{
    ouvert = TRUE;   // sinon la réponse du bot ne rafraîchit pas le menu
    list b = ["Retour"];
    if (enRacine()) b = ["Fermer"];
    ouvrir("Je lis " + chemin + " ...", b);
}

// Taille de page : 8 dossiers ; 7 si le dossier contient des liens, car « Mettre » et « Ajouter » prennent 2 places
// (un dialogue Second Life a 12 boutons au maximum).
integer taille()
{
    if (liens) return 7;
    return 8;
}

// Une page de dossiers, puis les actions du dossier, puis les boutons de navigation.
montrer()
{
    ouvert = TRUE;
    integer n = llGetListLength(noms);
    debut = page * taille();
    if (debut >= n) { page = 0; debut = 0; }
    integer fin = debut + taille();
    if (fin > n) fin = n;

    list b = [];
    affiches = [];
    integer i;
    string lib;
    string texte = "Tenues : " + chemin + "\n";
    integer lisible = TRUE;
    for (i = debut; i < fin; ++i)
    {
        // Bouton : seulement le numéro (1, 2, 3...). Le nom est dans la fenêtre, avec le même numéro.
        lib = (string)(i + 1);
        affiches += [lib];
        b += [lib];
        // Fenêtre : numéro et nom complet de chaque tenue de la page. Arrêt vers 480 caractères (limite llDialog 512).
        string ligne = lib + ". " + llList2String(noms, i) + "\n";
        if (lisible && llStringLength(texte + ligne) <= 480) texte += ligne;
        else lisible = FALSE;
    }
    if (liens) b += ["Mettre cette tenue", "Ajouter a la tenue"];

    string retour = "Retour";
    if (enRacine()) retour = "Fermer";
    b += ["<<", retour, ">>"];

    if (n == 0 && !liens) texte += "(dossier vide)";
    ouvrir(texte, b);
}

default
{
    state_entry()
    {
        canal = -1 - (integer)llFrand(1000000000.0);
        canalTenues = -1 - (integer)llFrand(1000000000.0);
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
        if (num == 41)
        {
            cibleNom = str;
            cibleKey = id;
            chemin = DOSSIER_TENUES;
            pile = [];
            noms = [];
            liens = 0;
            page = 0;
            chargement();
            demander();
        }
    }

    listen(integer ch, string name, key who, string msg)
    {
        if (ch == canalTenues)
        {
            llListenRemove(ecouteTenues);
            list m = llParseString2List(msg, ["|"], []);
            if (llList2String(m, 0) != "[dossier]") return;

            if (llList2String(m, 1) == "err")
            {
                llOwnerSay("Dossier introuvable : " + chemin);
                if (llGetListLength(pile) > 0)
                {
                    chemin = llList2String(pile, -1);
                    pile = llDeleteSubList(pile, -1, -1);
                    page = 0;
                    chargement();
                    demander();
                    return;
                }
                noms = [];
                liens = 0;
            }
            else
            {
                liens = (llList2String(m, 1) == "1");
                if (llGetListLength(m) > 2) noms = llList2List(m, 2, -1);
                else noms = [];
            }
            if (ouvert) montrer();
            return;
        }

        llSetTimerEvent(60.0);
        if (msg == "Retour" || msg == "Fermer")
        {
            if (enRacine())
            {
                ouvert = FALSE;
                llListenRemove(ecoute);
                llSetTimerEvent(0.0);
                llMessageLinked(LINK_THIS, 50, cibleNom, cibleKey);
                return;
            }
            chemin = llList2String(pile, -1);
            pile = llDeleteSubList(pile, -1, -1);
            page = 0;
            chargement();
            demander();
            return;
        }
        if (msg == ">>") { ++page; montrer(); return; }
        if (msg == "<<") { if (page > 0) --page; montrer(); return; }
        if (msg == "Mettre cette tenue")
        {
            llMessageLinked(LINK_THIS, 10, "!tenue " + chemin, cibleKey);
            montrer();
            return;
        }
        if (msg == "Ajouter a la tenue")
        {
            llMessageLinked(LINK_THIS, 10, "!ajoute " + chemin, cibleKey);
            montrer();
            return;
        }

        integer j;
        integer na = llGetListLength(affiches);
        for (j = 0; j < na; ++j)
        {
            if (llList2String(affiches, j) == msg)
            {
                pile += [chemin];
                chemin = chemin + "/" + llList2String(noms, debut + j);
                page = 0;
                chargement();
                demander();
                return;
            }
        }
        montrer();
    }

    timer()
    {
        ouvert = FALSE;
        llListenRemove(ecoute);
        llListenRemove(ecouteTenues);
        llSetTimerEvent(0.0);
    }
}
