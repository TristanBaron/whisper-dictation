# Dictée Whisper (Audio → Word)

Interface web ultra-minimaliste basée sur **Gradio**, **faster-whisper** et **python-docx**. Elle permet de déposer un fichier audio (`.mp3`, `.wav`, `.m4a`, etc.), de suivre la progression de la transcription en temps réel, et de télécharger directement un document **Word (`.docx`)** propre.

Pensée pour être auto-hébergée et utilisable sans aucune configuration technique par l'utilisateur final.

## Fonctionnalités

- **Interface épurée** : un glisser-déposer, un bouton de lancement, une barre de progression et un bouton de téléchargement.
- **Modèle optimisé CPU** : utilise `large-v3-turbo` quantifié en `int8` pour un excellent compromis vitesse/précision en français (avec filtre VAD pour ignorer les longs silences).
- **Export `.docx` natif** : génère un vrai fichier Word avec le même nom que l'audio d'origine, plus un aperçu texte dans la page.
- **Build automatisé** : image Docker compilée et publiée sur GitHub Container Registry (`ghcr.io`) via GitHub Actions.

## Déploiement (Docker Compose / TrueNAS SCALE)

```yaml
services:
  dictee-whisper:
    image: ghcr.io/tristanbaron/whisper-dictation:latest
    container_name: whisper-dictation
    restart: unless-stopped
    ports:
      - "7860:7860"
    volumes:
      - /mnt/tank/configs/whisper-dictation/cache:/root/.cache/huggingface
    environment:
      - OMP_NUM_THREADS=6
      - GRADIO_SERVER_NAME=0.0.0.0