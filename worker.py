"""Processus de transcription : charge le modèle, puis traite un fichier par ligne reçue."""

import json
import os
import sys

from faster_whisper import WhisperModel


def main():
    # La sortie standard est réservée aux messages : tout le reste part dans les logs.
    channel = os.fdopen(os.dup(1), "w", encoding="utf-8")
    os.dup2(2, 1)
    sys.stdin.reconfigure(encoding="utf-8")

    def send(**message):
        channel.write(json.dumps(message) + "\n")
        channel.flush()

    model = None
    for line in sys.stdin:
        try:
            if model is None:
                model = WhisperModel(
                    "large-v3-turbo",
                    device="cpu",
                    compute_type="int8",
                    cpu_threads=int(os.getenv("OMP_NUM_THREADS", "6")),
                )
            send(type="loaded")
            segments, info = model.transcribe(
                json.loads(line)["path"],
                language="fr",
                beam_size=5,
                word_timestamps=True,  # pour mesurer les pauses
                vad_filter=True,
                vad_parameters=dict(min_silence_duration_ms=500),
            )
            send(type="info", duration=info.duration)
            for segment in segments:
                words = [[word.start, word.end, word.word] for word in segment.words or []]
                send(type="segment", text=segment.text.strip(), end=segment.end, words=words)
            send(type="done")
        except Exception as error:
            send(type="error", message=str(error))


if __name__ == "__main__":
    main()
