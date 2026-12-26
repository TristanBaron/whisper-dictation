"""Mise en page du texte transcrit : des segments de Whisper aux paragraphes et aux chapitres."""

import os
import re
import unicodedata

TEXT = "texte"
CHAPTER = "chapitre"
CHAPTER_TITLE = "Chapitre"

# Après « commande », sans majuscule, accent ni ponctuation. None : simple changement de paragraphe.
KEYWORD = "commande"
COMMANDS = {
    ("a", "la", "ligne"): None,
    ("saut", "de", "ligne"): None,
    ("nouveau", "chapitre"): CHAPTER,
}

SENTENCE_ENDS = (".", "?", "!", "…")
OPENING_MARKS = ("«", "“", "(", "[", "—", "–", "-")
CLOSING_MARKS = " \u00a0\u202f»”\"')]"


def _read_seconds(name, default):
    text = os.getenv(name) or str(default)
    try:
        return float(text.replace(",", "."))
    except ValueError:
        print(f"{name} invalide ({text}) : {default} s utilisées.", flush=True)
        return default


# Silences, en secondes : pour changer de paragraphe, et de chaque côté d'une commande
PARAGRAPH_PAUSE = _read_seconds("PARAGRAPH_PAUSE", 2.0)
# Whisper raccourcit les pauses courtes : 0,5 s mesurée correspond à environ 0,8 s après une commande
COMMAND_PAUSE = _read_seconds("COMMAND_PAUSE", 0.5)


def _ends_sentence(text):
    return text.rstrip(CLOSING_MARKS).endswith(SENTENCE_ENDS)


def _plain(word):
    """' À' -> 'a', ' Commande,' -> 'commande'"""
    decomposed = unicodedata.normalize("NFD", word.lower())
    return "".join(char for char in decomposed if char.isalnum())


def _flatten(segments):
    """Tous les mots à la suite : [début, fin, mot avec ses espaces]."""
    result = []
    opening = ""  # guillemet ou tiret isolé, à rattacher au mot suivant
    for segment in segments:
        # Sans heure, le texte est gardé mais ne déclenche rien
        for index, (start, end, word) in enumerate(segment.get("words") or [[None, None, segment["text"]]]):
            if index == 0 and result and not result[-1][2][-1:].isspace() and not word[:1].isspace():
                word = " " + word
            if _plain(word):
                result.append([start, end, opening + word])
                opening = ""
            elif word.strip().startswith(OPENING_MARKS):
                opening += word
            elif result:
                result[-1][2] += word  # ponctuation isolée
    if opening and result:
        result[-1][2] += opening
    return result


def _silence(words, index):
    """Silence avant le mot : infini au bord de l'enregistrement, None si on ne sait pas."""
    if index in (0, len(words)):
        return float("inf")
    end, start = words[index - 1][1], words[index][0]
    return None if end is None or start is None else round(start - end, 2)


def _command_at(words, index, pause):
    """Renvoie (effet, nombre de mots) si une commande commence ici, sinon None. Au moindre doute : None."""
    if _plain(words[index][2]) != KEYWORD:
        return None
    for expression, effect in COMMANDS.items():
        stop = index + 1 + len(expression)
        if tuple(_plain(word[2]) for word in words[index + 1 : stop]) != expression:
            continue
        silences = (_silence(words, index), _silence(words, stop))
        if all(silence is not None and silence >= pause for silence in silences):
            return effect, stop - index
    return None


def _finish_sentence(text):
    """Termine la phrase coupée par une commande."""
    text = text.strip().rstrip(",").rstrip()
    # « : » et « ; » peuvent précéder un retour à la ligne : dialogue, liste
    return text if not text or _ends_sentence(text) or text.endswith((":", ";")) else text + "."


def _capitalize(word):
    return re.sub(r"[^\W\d_]", lambda match: match[0].upper(), word, count=1)


def layout(segments, paragraph_pause=None, command_pause=None):
    """Renvoie des couples (TEXT ou CHAPTER, texte).

    Un nouveau paragraphe vient après une longue pause en fin de phrase, ou une commande vocale.
    Un segment : {"text": ..., "words": [[début, fin, mot], ...]}. Les mots contiennent leurs espaces.
    """
    paragraph_pause = PARAGRAPH_PAUSE if paragraph_pause is None else paragraph_pause
    command_pause = COMMAND_PAUSE if command_pause is None else command_pause
    # Transcrit avant que l'heure des mots soit gardée : un paragraphe par segment, comme à l'époque
    if not any("words" in segment for segment in segments):
        return [(TEXT, segment["text"]) for segment in segments if segment["text"]]

    words = _flatten(segments)
    result = []
    current = ""
    after_command = False
    index = 0
    while index < len(words):
        command = _command_at(words, index, command_pause)
        if command:
            effect, length = command
            result.append((TEXT, _finish_sentence(current)))
            if effect == CHAPTER:
                result.append((CHAPTER, CHAPTER_TITLE))
            current = ""
            after_command = True
            index += length
            continue
        silence = _silence(words, index)
        if current and silence is not None and silence >= paragraph_pause and _ends_sentence(current):
            result.append((TEXT, current.strip()))
            current = ""
        word = words[index][2]
        current += _capitalize(word) if after_command else word
        after_command = False
        index += 1
    result.append((TEXT, current.strip()))
    return [(kind, text) for kind, text in result if text]
