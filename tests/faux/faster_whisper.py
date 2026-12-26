"""Faux modèle : le contenu du fichier « audio » décide de ce qui se passe.

« Un. [3] Deux. » donne deux segments séparés par 3 secondes de silence.
"""

import os
import re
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
            if content.startswith("silence"):
                return
            time_now = 0.0
            for part in re.split(r"(\[\d+\])", content):
                if re.fullmatch(r"\[\d+\]", part):
                    time_now += int(part[1:-1])
                    continue
                words = []
                for word in part.split():
                    words.append(SimpleNamespace(start=time_now, end=time_now + 0.1, word=f" {word}"))
                    time_now += 0.1
                yield SimpleNamespace(
                    text=f" {part.strip()} ", end=time_now, words=words if kwargs.get("word_timestamps") else None
                )

        return segments(), SimpleNamespace(duration=1.0)
