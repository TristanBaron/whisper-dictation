"""Faux modèle : le contenu du fichier « audio » décide de ce qui se passe."""

import os
import time
from types import SimpleNamespace


class WhisperModel:
    def __init__(self, *args, **kwargs):
        flag = os.getenv("FAUX_MODELE_ABSENT")
        if flag and os.path.exists(flag):
            raise OSError("modèle introuvable")

    def transcribe(self, path, **kwargs):
        with open(path, "rb") as file:
            raw = file.read(1000)
        # Un vrai fichier audio : pas de texte à en tirer
        content = "audio binaire" if b"\0" in raw else raw.decode("utf-8", "replace")
        if content.startswith("illisible"):
            raise ValueError("audio illisible")
        if content.startswith("plante"):
            os._exit(1)

        def segments():
            if content.startswith("lent"):
                time.sleep(1.5)
            if not content.startswith("silence"):
                yield SimpleNamespace(text=f" {content} ", end=1.0)

        return segments(), SimpleNamespace(duration=1.0)
