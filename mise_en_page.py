"""Mise en page du texte transcrit : des segments de Whisper aux paragraphes."""

import os

SENTENCE_ENDS = (".", "?", "!", "…")
CLOSING_MARKS = " \u00a0\u202f»”\"')]"


def _read_pause():
    text = os.getenv("PARAGRAPH_PAUSE") or "2"
    try:
        return float(text.replace(",", "."))
    except ValueError:
        print(f"PARAGRAPH_PAUSE invalide ({text}) : 2 secondes utilisées.", flush=True)
        return 2.0


# Silence, en secondes, à partir duquel on change de paragraphe
PARAGRAPH_PAUSE = _read_pause()


def _ends_sentence(text):
    return text.rstrip(CLOSING_MARKS).endswith(SENTENCE_ENDS)


def paragraphs(segments, pause=None):
    """Texte continu, avec un nouveau paragraphe après une longue pause en fin de phrase.

    Un segment : {"text": ..., "words": [[début, fin, mot], ...]}. Les mots contiennent leurs espaces.
    """
    pause = PARAGRAPH_PAUSE if pause is None else pause
    # Transcrit avant que l'heure des mots soit gardée : un paragraphe par segment, comme à l'époque
    if not any("words" in segment for segment in segments):
        return [segment["text"] for segment in segments if segment["text"]]

    result = []
    current = ""
    previous_end = None
    for segment in segments:
        # Sans heure, le texte est gardé mais ne peut pas ouvrir de paragraphe
        words = segment.get("words") or [[None, None, segment["text"]]]
        for index, (start, end, word) in enumerate(words):
            silence = 0 if start is None or previous_end is None else start - previous_end
            if silence >= pause and _ends_sentence(current):
                result.append(current.strip())
                current = ""
            if index == 0 and current and not current[-1].isspace() and not word[:1].isspace():
                current += " "
            current += word
            previous_end = end
    result.append(current.strip())
    return [paragraph for paragraph in result if paragraph]
