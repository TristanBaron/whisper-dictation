FROM python:3.11-slim

WORKDIR /app

COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

COPY app.py api.py transcription.py registre.py documents.py mise_en_page.py worker.py ./

# Liste des enregistrements et audios en attente : à monter dans un volume
ENV DATA_DIR=/data

EXPOSE 7860
CMD ["python", "app.py"]