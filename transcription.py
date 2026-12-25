"""Pilotage du processus de transcription, partagé par le site et l'API."""

import json
import os
import subprocess
import sys
import threading
import time
from contextlib import contextmanager

# Temps d'inactivité avant déchargement (en secondes, ex: 600 = 10 min)
IDLE_TIMEOUT = int(os.getenv("MODEL_IDLE_TIMEOUT", "600"))
WORKER_SCRIPT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "worker.py")

# Le modèle vit dans un processus séparé : l'arrêter rend toute sa mémoire au système.
worker = None
last_used = 0.0
# Tenu pendant toute une transcription : une seule à la fois, et jamais d'arrêt en cours de route.
worker_lock = threading.Lock()


class AudioError(RuntimeError):
    """Le worker fonctionne, mais n'a pas pu traiter ce fichier."""


class ModelError(RuntimeError):
    """Le modèle n'a pas pu être chargé : le fichier audio n'est pas en cause."""


def worker_running():
    return worker is not None and worker.poll() is None


def stop_worker():
    """Arrête le processus de transcription (worker_lock doit être tenu)."""
    global worker
    if worker is None:
        return
    worker.kill()
    worker.wait()
    for pipe in (worker.stdin, worker.stdout):
        try:
            pipe.close()
        except OSError:
            pass
    worker = None


@contextmanager
def session():
    """Réserve le worker. S'il est interrompu en cours de route, on repartira d'un processus neuf."""
    global last_used
    with worker_lock:
        completed = False
        try:
            yield
            completed = True
        finally:
            if not completed:
                stop_worker()
            last_used = time.time()


def transcribe(audio_path):
    """Envoie un fichier au processus de transcription et relaie ses messages (dans une session)."""
    global worker
    if not worker_running():
        stop_worker()
        worker = subprocess.Popen(
            [sys.executable, WORKER_SCRIPT],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            text=True,
            encoding="utf-8",
        )

    worker.stdin.write(json.dumps({"path": audio_path}) + "\n")
    worker.stdin.flush()

    loaded = False
    for line in worker.stdout:
        message = json.loads(line)
        if message["type"] == "done":
            return
        if message["type"] == "error":
            raise (AudioError if loaded else ModelError)(message["message"])
        if message["type"] == "loaded":
            loaded = True
        yield message

    error = "le processus de transcription s'est arrêté (mémoire insuffisante ?)"
    raise RuntimeError(error) if loaded else ModelError(error)


def unload_if_idle():
    if worker_lock.acquire(blocking=False):
        try:
            if worker is not None and (time.time() - last_used) > IDLE_TIMEOUT:
                stop_worker()
                print("Modèle Whisper déchargé de la RAM (inactivité).", flush=True)
        finally:
            worker_lock.release()
