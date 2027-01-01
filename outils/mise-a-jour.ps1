# Mise a jour de SLBotIA. Lance par Mettre-a-jour.bat (et par Tout-lancer.bat avec -Verifier).
# Remplace seulement le programme. Ne modifie jamais base\, bots\bots.toml, les dossiers des bots ni les sauvegardes.
# Texte sans accents : Windows PowerShell 5.1 lit mal les accents d'un fichier sans marque d'encodage.
param(
    [Parameter(Mandatory = $true)][string]$Racine,
    [switch]$Verifier,
    [string]$UrlVersion = 'https://raw.githubusercontent.com/Celinedev1201/Slbotia/main/VERSION',
    [string]$UrlZip = 'https://github.com/Celinedev1201/Slbotia/archive/refs/heads/main.zip'
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$Racine = [IO.Path]::GetFullPath($Racine).TrimEnd('\', '/')
$fichierVersion = Join-Path $Racine 'VERSION'
$actuelle = 'inconnue'
if (Test-Path -LiteralPath $fichierVersion) { $actuelle = ([IO.File]::ReadAllText($fichierVersion)).Trim() }

function Lire-VersionEnLigne([int]$Delai) {
    $r = Invoke-WebRequest -Uri $UrlVersion -UseBasicParsing -TimeoutSec $Delai
    $t = $r.Content
    if ($t -is [byte[]]) { $t = [Text.Encoding]::UTF8.GetString($t) }
    $t = $t.Trim()
    if ($t -notmatch '^\d+(\.\d+){1,3}$') { throw 'numero de version en ligne illisible.' }
    return $t
}

# Vrai seulement si la version en ligne est plus recente que celle installee.
function Est-PlusRecente([string]$EnLigne) {
    if ($actuelle -notmatch '^\d+(\.\d+){1,3}$') { return $true }
    return ([version]$EnLigne -gt [version]$actuelle)
}

# Simple avis au lancement : jamais bloquant, jamais d'erreur affichee.
if ($Verifier) {
    try {
        $v = Lire-VersionEnLigne 5
        if (Est-PlusRecente $v) {
            Write-Host ''
            Write-Host "*** Une mise a jour existe : version $v (tu as la $actuelle). ***"
            Write-Host '*** Pour l installer : ferme cette fenetre, puis double-clique sur Mettre-a-jour.bat ***'
            Write-Host ''
        }
    }
    catch { }
    exit 0
}

function Arreter([string]$Message) {
    Write-Host ''
    Write-Host "MISE A JOUR NON FAITE : $Message"
    Write-Host 'Ta version actuelle n a pas change. Tu peux la lancer comme d habitude.'
}

$travail = Join-Path $Racine '.maj-en-cours'
$deplaces = @()   # elements deja remplaces : sert a tout remettre en place en cas de panne
$crees = @()
$sauvegarde = ''
$code = 1
try {
    if (-not (Test-Path -LiteralPath (Join-Path $Racine 'Tout-lancer.bat'))) { throw 'ce dossier n est pas celui de SLBotIA.' }
    if (Test-Path -LiteralPath (Join-Path $Racine '.git')) { throw 'ce dossier est un dossier de developpement (git). Mets-le a jour avec git.' }
    if (Get-Process -Name 'SLBot' -ErrorAction SilentlyContinue) { throw 'SLBotIA est ouvert. Clique dans la fenetre noire, fais Ctrl+C, attends la fin, puis recommence.' }

    Write-Host 'Recherche d une mise a jour...'
    $nouvelle = Lire-VersionEnLigne 30
    if (-not (Est-PlusRecente $nouvelle)) {
        Write-Host "Tu as deja la derniere version ($actuelle). Rien a faire."
        exit 0
    }
    Write-Host "Version installee : $actuelle. Nouvelle version : $nouvelle."

    # 1. Telechargement et compilation a part : rien n'est encore touche.
    if (Test-Path -LiteralPath $travail) { Remove-Item -LiteralPath $travail -Recurse -Force }
    New-Item -ItemType Directory -Path $travail | Out-Null
    $zip = Join-Path $travail 'n.zip'
    Write-Host 'Telechargement...'
    Invoke-WebRequest -Uri $UrlZip -UseBasicParsing -OutFile $zip -TimeoutSec 300
    $extrait = Join-Path $travail 'x'
    Expand-Archive -LiteralPath $zip -DestinationPath $extrait
    $paquet = @(Get-ChildItem -LiteralPath $extrait -Directory)
    if ($paquet.Count -ne 1) { throw 'le fichier telecharge n est pas celui attendu.' }
    $neuf = $paquet[0].FullName
    foreach ($f in 'VERSION', 'Tout-lancer.bat', 'Mettre-a-jour.bat', 'src\SLBot\SLBot.csproj') {
        if (-not (Test-Path -LiteralPath (Join-Path $neuf $f))) { throw "le fichier telecharge est incomplet ($f manque)." }
    }
    $nouvelle = ([IO.File]::ReadAllText((Join-Path $neuf 'VERSION'))).Trim()

    Write-Host 'Preparation de la nouvelle version...'
    $projet = Join-Path $neuf 'src\SLBot\SLBot.csproj'
    $app = Join-Path $neuf 'app'
    & dotnet publish $projet -c Release -o $app | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'la nouvelle version ne se prepare pas correctement (voir les lignes ci-dessus).' }
    foreach ($d in 'bin', 'obj') {
        $p = Join-Path (Join-Path $neuf 'src\SLBot') $d
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force }
    }

    # 2. Copie de securite : tes donnees sont copiees, l'ancien programme y sera range.
    if (Get-Process -Name 'SLBot' -ErrorAction SilentlyContinue) { throw 'SLBotIA a ete ouvert pendant la mise a jour. Ferme-le, puis recommence.' }
    $parent = Split-Path -Parent $Racine
    $sauvegarde = Join-Path (Join-Path $parent 'sauvegardes-slbot') ('avant-maj-' + (Get-Date -Format 'yyyy-MM-dd-HHmmss'))
    $donnees = Join-Path $sauvegarde 'donnees'
    $ancien = Join-Path $sauvegarde 'programme'
    New-Item -ItemType Directory -Path $donnees -Force | Out-Null
    New-Item -ItemType Directory -Path $ancien -Force | Out-Null
    foreach ($d in 'base', 'bots') {
        $p = Join-Path $Racine $d
        if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination $donnees -Recurse -Force }
    }
    Write-Host "Copie de securite : $sauvegarde"

    # Scripts du HUD qui ont change : a recoller dans Second Life.
    $hud = @()
    foreach ($s in Get-ChildItem -LiteralPath (Join-Path $neuf 'hud-icone') -Filter '*.lsl') {
        $vieux = Join-Path (Join-Path $Racine 'hud-icone') $s.Name
        if (-not (Test-Path -LiteralPath $vieux) -or ((Get-FileHash -LiteralPath $vieux).Hash -ne (Get-FileHash -LiteralPath $s.FullName).Hash)) { $hud += $s.Name }
    }

    # 3. Remplacement du programme. base et bots sont toujours laisses de cote.
    foreach ($e in Get-ChildItem -LiteralPath $neuf -Force) {
        if ('base', 'bots', 'logs', 'modeles-whisper' -contains $e.Name) { continue }
        $cible = Join-Path $Racine $e.Name
        if (Test-Path -LiteralPath $cible) {
            Move-Item -LiteralPath $cible -Destination (Join-Path $ancien $e.Name)
            $deplaces += $e.Name
        }
        else { $crees += $e.Name }
        Move-Item -LiteralPath $e.FullName -Destination $cible
    }
    $exemple = Join-Path $neuf 'bots\bots.exemple.toml'
    if (Test-Path -LiteralPath $exemple) { Copy-Item -LiteralPath $exemple -Destination (Join-Path $Racine 'bots\bots.exemple.toml') -Force }
    $code = 0

    Write-Host ''
    Write-Host "MISE A JOUR REUSSIE : version $nouvelle. Tu peux lancer Tout-lancer.bat."
    if ($hud.Count -gt 0) {
        Write-Host 'Si tu utilises le HUD, recolle dans Second Life ces scripts du dossier hud-icone :'
        Write-Host ('  ' + ($hud -join ', '))
    }
}
catch {
    $raison = $_.Exception.Message
    $ok = $true
    foreach ($n in $deplaces + $crees) {
        try {
            $cible = Join-Path $Racine $n
            if ($deplaces -contains $n) {
                $v = Join-Path $ancien $n
                if (Test-Path -LiteralPath $v) {
                    if (Test-Path -LiteralPath $cible) { Remove-Item -LiteralPath $cible -Recurse -Force }
                    Move-Item -LiteralPath $v -Destination $cible
                }
            }
            elseif (Test-Path -LiteralPath $cible) { Remove-Item -LiteralPath $cible -Recurse -Force }
        }
        catch { $ok = $false }
    }
    if ($ok) { Arreter $raison }
    else {
        Write-Host ''
        Write-Host "MISE A JOUR INTERROMPUE : $raison"
        Write-Host "L ancienne version n a pas pu etre remise en entier. Elle est ici : $ancien"
        Write-Host 'Tes donnees (base et bots) n ont pas ete modifiees.'
    }
}
finally {
    if (Test-Path -LiteralPath $travail) { Remove-Item -LiteralPath $travail -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $code
