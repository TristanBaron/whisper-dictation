# Dictée Whisper (Audio → Word)

Interface web ultra-minimaliste basée sur **Gradio**, **faster-whisper** et **python-docx**. Elle permet de déposer un fichier audio (`.mp3`, `.wav`, `.m4a`, etc.), de suivre la progression de la transcription en temps réel, et de télécharger directement un document **Word (`.docx`)** propre.

Pensée pour être auto-hébergée et utilisable sans aucune configuration technique par l'utilisateur final.

## Fonctionnalités

- **Interface épurée** : un glisser-déposer, un bouton de lancement, une barre de progression et un bouton de téléchargement.
- **Modèle optimisé CPU** : utilise `large-v3-turbo` quantifié en `int8` pour un excellent compromis vitesse/précision en français (avec filtre VAD pour ignorer les longs silences).
- **Texte continu** : un nouveau paragraphe seulement après une longue pause en fin de phrase.
- **Export `.docx` natif** : génère un vrai fichier Word avec le même nom que l'audio d'origine, plus un aperçu texte dans la page.
- **Build automatisé** : image Docker compilée et publiée sur GitHub Container Registry (`ghcr.io`) via GitHub Actions.

## Commandes vocales

Faire une pause d'environ une seconde, dire la commande, puis refaire une pause :

| Dicté | Résultat |
| :--- | :--- |
| « Commande, à la ligne » ou « Commande, saut de ligne » | Nouveau paragraphe |
| « Commande, nouveau chapitre » | Titre « Chapitre », à compléter |

Sans le mot « commande » ou sans les deux pauses, les mots restent dans le texte. Si la phrase interrompue n'est pas terminée, un point est ajouté.

## Mémoire et fichiers temporaires

Le modèle tourne dans un processus séparé, arrêté après `MODEL_IDLE_TIMEOUT` secondes d'inactivité : toute sa mémoire est alors rendue au système. Les fichiers audio et les documents générés par le site sont supprimés après 24 h environ.

Pour l'API, le dossier `/data` garde l'audio jusqu'à sa transcription, le texte pendant 90 jours, et sans limite l'empreinte de chaque enregistrement avec le nom du premier PC qui l'a envoyé.

## Déploiement (Docker Compose / TrueNAS SCALE)

```yaml
services:
  whisper-dictation:
    image: ghcr.io/tristanbaron/whisper-dictation:latest
    container_name: whisper-dictation
    restart: unless-stopped
    ports:
      - "7860:7860"
    volumes:
      # Persiste le modèle Hugging Face (~1.6 Go) pour éviter de le retélécharger
      - /mnt/tank/configs/whisper-dictation/cache:/root/.cache/huggingface
      # Liste des enregistrements reçus par l'API (à sauvegarder)
      - /mnt/tank/configs/whisper-dictation/data:/data
    environment:
      - OMP_NUM_THREADS=6
      - MODEL_IDLE_TIMEOUT=600 # 10 minutes
      - AUTH_USER=user
      - AUTH_PASS=CHANGE_ME # à remplacer par ton mot de passe
```

> **Note :** Au premier lancement, le conteneur télécharge automatiquement le modèle `large-v3-turbo` dans le volume monté.

## Variables d'environnement

| Variable | Description | Défaut |
| :--- | :--- | :--- |
| `OMP_NUM_THREADS` | Nombre de threads CPU alloués à Whisper | `6` |
| `MODEL_IDLE_TIMEOUT` | Temps d'inactivité (en secondes) avant le déchargement du modèle | `600` |
| `AUTH_USER` | Nom d'utilisateur pour la connexion | aucun |
| `AUTH_PASS` | Mot de passe pour la connexion | aucun |
| `PARAGRAPH_PAUSE` | Silence (en secondes) à partir duquel on change de paragraphe, si la phrase est terminée | `2` |
| `COMMAND_PAUSE` | Silence mesuré (en secondes) exigé avant et après une commande vocale | `0.5` |
| `DATA_DIR` | Dossier des données de l'API | `/data` dans l'image, `./data` sinon |

(Si AUTH_USER & AUTH_PASS ne sont pas définis, désactive la page de connexion **et l'API**)

## API

Destinée au [programme Windows](client-windows/README.md), qui transcrit tout seul les dictées quand on branche le dictaphone. Toutes les routes demandent `AUTH_USER` et `AUTH_PASS` en HTTP Basic (UTF-8). Les erreurs sont de la forme `{"detail": "message"}`.

| Route | Rôle |
| :--- | :--- |
| `GET /api/ping` | Teste la connexion |
| `PUT /api/branchements/{id}` | Annonce les enregistrements d'un branchement |
| `GET /api/branchements/{id}` | État de chaque enregistrement et du document groupé |
| `PUT /api/enregistrements/{empreinte}?branchement={id}` | Envoie un audio (corps de la requête : le fichier brut) |
| `GET /api/enregistrements/{empreinte}/document` | Télécharge le document d'un enregistrement |
| `GET /api/branchements/{id}/document` | Télécharge le document groupé |

1. Le PC choisit un identifiant unique (un GUID) et annonce sa liste, avec les dates en heure locale :

   ```json
   {"pc": "PC du bureau", "enregistrements": [{"empreinte": "<SHA-256>", "date": "2026-12-25T15:30:00"}]}
   ```

2. Il envoie les audios marqués `a_envoyer` dans la réponse.
3. Il consulte l'état de temps en temps et télécharge chaque document `termine`, puis le document groupé quand `document_groupe` vaut `pret`.

- `etat` : `attendu`, `en_attente`, `en_cours`, `termine`, `erreur` (raison dans `erreur`) ou `expire` (texte supprimé, audio à renvoyer).
- `document_groupe` : `en_attente`, `pret` ou `inutile` (moins de deux nouveaux enregistrements, ou aucun transcrit).
- `deja_sur_autre_pc` : `true` si un autre PC a envoyé cet audio en premier. Il n'est alors pas dans le document groupé.
- Chaque requête peut être répétée sans créer de doublon. Renvoyer un audio en `erreur` relance sa transcription.


## Configuration Reverse Proxy (Nginx)

Gradio utilise le SSE (Server-Sent Events) pour la barre de progression en temps réel. Pensez à ajouter ces directives dans le bloc `server` Nginx (ainsi qu'une limite d'upload adaptée aux gros fichiers `.wav`) :

```nginx
client_max_body_size 500M;
proxy_http_version 1.1;
proxy_buffering off;
proxy_set_header Upgrade $http_upgrade;
proxy_set_header Connection "upgrade";
proxy_read_timeout 3600s;
```

## Structure du projet

```text
dictee-whisper/
├── app.py                              # Interface Gradio + export .docx
├── api.py                              # API du programme Windows + file d'attente
├── registre.py                         # Liste persistante des enregistrements (SQLite)
├── documents.py                        # Documents Word, commun au site et à l'API
├── mise_en_page.py                     # Paragraphes et commandes vocales
├── transcription.py                    # Pilotage du worker, commun au site et à l'API
├── worker.py                           # Transcription Whisper (processus séparé)
├── Dockerfile                          # Image Python 3.11-slim
├── requirements.txt                    # Dépendances Python
├── client-windows/                     # Programme Windows (voir son README)
├── tests/                              # Tests avec un faux modèle
└── .github/
    └── workflows/
        └── docker.yml          # Build & push automatique vers GHCR
```

## Développement local

```bash
pip install -r requirements.txt
python app.py
```

L'interface est ensuite accessible sur `http://localhost:7860`.

Tests, sans télécharger le modèle :

```bash
pip install httpx
python tests/test_mise_en_page.py
python tests/test_registre.py
python tests/test_api.py
```