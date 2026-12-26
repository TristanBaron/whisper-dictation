# Programme Windows

Quand le dictaphone est branché, copie les nouveaux enregistrements sur le PC, les envoie au serveur, puis dépose les documents Word dans le dossier « Dictées » du Bureau. Une copie de chaque audio est gardée dans « Dictées\Audio », sous le même nom que son document. Il ne modifie ni n'efface jamais rien sur le dictaphone.

Conçu pour Windows 8, 10 et 11 (.NET Framework 4.5, déjà présent). Essayé sous Windows 11 seulement pour l'instant.

## Installation

Il faut que le serveur ait l'API (`/api/ping`) et que son adresse soit en HTTPS.

1. Copier `Dictees.exe` sur le PC et brancher le dictaphone.
2. Lancer `Dictees.exe`. Le programme n'est pas signé : si Windows affiche un avertissement, choisir « Informations complémentaires », puis « Exécuter quand même ».
3. Remplir l'adresse, les identifiants et le nom du PC (**différent sur chaque PC**), puis cliquer sur « Tester la connexion ».
4. Cocher « Traiter aussi les enregistrements déjà présents » si besoin. Sinon, seuls les suivants seront transcrits.
5. Choisir si besoin le **dossier des dictées** (par défaut « Dictées » sur le Bureau) et l'**emplacement du programme** (par défaut dans le profil de l'utilisateur). Aucun des deux ne peut être sur une clé USB ou sur le dictaphone.
6. Cliquer sur « Installer ». Aucun droit administrateur n'est nécessaire. Le programme démarre avec Windows et apparaît dans le menu Démarrer.

Le dossier des dictées peut être changé plus tard dans les réglages : les nouveaux documents iront dans le nouveau dossier, les anciens restent où ils sont. Pour déplacer le programme, il faut le désinstaller puis le réinstaller.

**Mise à jour** : lancer la nouvelle version de `Dictees.exe` et accepter le remplacement. Les réglages sont conservés.

## Désinstallation

Dans les paramètres de Windows, « Applications », puis « Dictées » et « Désinstaller » (Windows 8 : panneau de configuration, « Désinstaller un programme »).

Le programme, ses réglages et ses raccourcis sont supprimés. **Le dossier des dictées est toujours conservé**, et l'audio des dictées pas encore transcrites y est mis à l'abri.

## En cas de problème

Le clic droit sur l'icône donne accès aux réglages, au journal et, s'il y en a, à la relance des enregistrements en échec. Le journal ne contient jamais le texte des dictées.

Les données de travail sont dans `%LOCALAPPDATA%\Dictees`, même si le programme est installé ailleurs :

| Fichier | Contenu |
| :--- | :--- |
| `reglages.json` | Réglages. Le mot de passe est chiffré par Windows (DPAPI) |
| `etat.json` | Enregistrements déjà vus, envois en cours |
| `audio\` | Copies de travail, déplacées dans « Dictées\Audio » une fois le document reçu |
| `journal.txt` | Journal |

Si la connexion sécurisée échoue sur un ancien Windows, essayer d'ouvrir le site avec Internet Explorer, qui utilise le même HTTPS que ce programme.

## Développement

Il faut le SDK .NET, et Python avec `fastapi`, `uvicorn` et `python-docx` pour le serveur d'essai.

```powershell
dotnet build client-windows/Tests -c Release
client-windows/Tests/bin/Release/net45/Tests.exe (Get-Command python).Source $PWD
```

Le programme est créé dans `client-windows/Dictees/bin/Release/net45/Dictees.exe`. Il est aussi compilé par GitHub Actions, dans les « Artifacts » de chaque exécution.

Pour essayer l'installation sans toucher à celle du PC, définir `DICTEES_ESSAI` avec un dossier : programme, réglages, raccourcis et documents y sont rangés par défaut.

## Publier une version

Le numéro de version vient du tag, il n'y a rien à modifier dans le code :

```powershell
git tag -a v1.2.0 -m "Version 1.2.0"
git push origin v1.2.0
```

GitHub compile, lance les tests, puis publie `Dictees.exe` dans les [Releases](https://github.com/TristanBaron/whisper-dictation/releases). La dernière version est toujours à la même adresse : <https://github.com/TristanBaron/whisper-dictation/releases/latest/download/Dictees.exe>

Un tag comme `v1.2.0-beta.1` publie une version d'essai, qui ne remplace pas la dernière.
