# Dictée Whisper (Audio → Word)

Interface web ultra-minimaliste basée sur **Gradio**, **faster-whisper** et **python-docx**. Elle permet de déposer un fichier audio (`.mp3`, `.wav`, `.m4a`, etc.), de suivre la progression de la transcription en temps réel, et de télécharger directement un document **Word (`.docx`)** propre.

Pensée pour être auto-hébergée et utilisable sans aucune configuration technique par l'utilisateur final.

## Fonctionnalités

- **Interface épurée** : un glisser-déposer, un bouton de lancement, une barre de progression et un bouton de téléchargement.
- **Modèle optimisé CPU** : utilise `large-v3-turbo` quantifié en `int8` pour un excellent compromis vitesse/précision en français (avec filtre VAD pour ignorer les longs silences).
- **Export `.docx` natif** : génère un vrai fichier Word avec le même nom que l'audio d'origine, plus un aperçu texte dans la page.
- **Build automatisé** : image Docker compilée et publiée sur GitHub Container Registry (`ghcr.io`) via GitHub Actions.

## Mémoire et fichiers temporaires

Le modèle tourne dans un processus séparé, arrêté après `MODEL_IDLE_TIMEOUT` secondes d'inactivité : toute sa mémoire est alors rendue au système. Les fichiers audio et les documents générés sont supprimés après 24 h environ.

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

(Si AUTH_USER & AUTH_PASS ne sont pas définis, désactive la page de connexion)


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
├── worker.py                           # Transcription Whisper (processus séparé)
├── Dockerfile                          # Image Python 3.11-slim
├── requirements.txt                    # Dépendances Python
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