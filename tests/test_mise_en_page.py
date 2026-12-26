"""Paragraphes et commandes vocales, sans modèle."""

import os
import re
import subprocess
import sys
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, ROOT)

from mise_en_page import CHAPTER, TEXT, layout


def segment(start, text):
    """Un mot par demi-seconde, sans silence entre eux."""
    words = [[start + i / 2, start + (i + 1) / 2, f" {word}"] for i, word in enumerate(text.split(" "))]
    return {"text": text, "end": words[-1][1], "words": words}


def spoken(text):
    """« Un. [1] Deux. » : deux segments séparés par une seconde de silence."""
    result, now = [], 0
    for part in re.split(r"\[([\d.]+)\]", text):
        if re.fullmatch(r"[\d.]+", part):
            now += float(part)
        elif part.strip():
            result.append(segment(now, part.strip()))
            now = result[-1]["end"]
    return result


class CommandsTest(unittest.TestCase):
    def check(self, text, *expected):
        """Un chapitre attendu s'écrit « # »."""
        blocks = layout(spoken(text), 2, 0.7)
        self.assertEqual(["#" if kind == CHAPTER else content for kind, content in blocks], list(expected))

    def test_new_paragraph(self):
        for command in ("Commande, à la ligne.", "commande, saut de ligne,", "COMMANDE A LA LIGNE", "Commande : à la ligne !"):
            self.check(f"Il part. [1] {command} [1] Elle reste.", "Il part.", "Elle reste.")

    def test_new_chapter(self):
        self.check("Il part. [1] Commande, nouveau chapitre. [1] Elle reste.", "Il part.", "#", "Elle reste.")

    def test_traps(self):
        for text in (
            "C'est un nouveau chapitre qui commence.",
            "Il passa commande, nouveau chapitre de sa vie.",
            "Il passa commande, à la ligne près.",
            "Il va à la ligne.",
            "Il passa commande.",
        ):
            self.check(text, text)

    def test_both_pauses_are_required(self):
        self.check("Il passa [0.5] commande, à la ligne. [1] Fin.", "Il passa commande, à la ligne. Fin.")
        self.check("Il passa [1] commande, à la ligne [0.5] suivante.", "Il passa commande, à la ligne suivante.")
        self.check("Nouveau chapitre. [1] Fin.", "Nouveau chapitre. Fin.")
        self.check("Il part. [1] Commandes, à la ligne. [1] Fin.", "Il part. Commandes, à la ligne. Fin.")

    def test_unknown_times_never_trigger(self):
        lost = {"text": "Il part.", "end": 1, "words": []}
        command = segment(5, "Commande, à la ligne.")
        self.assertEqual(layout([lost, command], 2, 0.7), [(TEXT, "Il part. Commande, à la ligne.")])

    def test_edges(self):
        self.check("Commande, nouveau chapitre. [1] Il part. [1] Commande, à la ligne.", "#", "Il part.")
        self.check("Commande, nouveau chapitre.", "#")

    def test_commands_in_a_row(self):
        self.check(
            "Un. [1] Commande, à la ligne. [1] Commande, nouveau chapitre. [1] Deux.", "Un.", "#", "Deux."
        )

    def test_interrupted_sentence(self):
        command = "[1] commande, saut de ligne, [1]"
        self.check(f"Il ouvrit la porte, {command} le jardin.", "Il ouvrit la porte.", "Le jardin.")
        self.check(f"Il ouvrit la porte {command} l'été.", "Il ouvrit la porte.", "L'été.")
        self.check(f"Quoi ? {command} « élan ».", "Quoi ?", "« Élan ».")
        self.check(f"Il dit : {command} viens.", "Il dit :", "Viens.")
        self.check(f"Il dit : {command} — viens.", "Il dit :", "— Viens.")
        self.check("Il dit : « Viens ! » [0.3] Puis - rien -", "Il dit : « Viens ! » Puis - rien -")

    def test_command_split_across_segments(self):
        self.check("Un. [1] Commande, [0.3] à la ligne. [1] Deux.", "Un.", "Deux.")


class ParagraphsTest(unittest.TestCase):
    def check(self, segments, expected, pause=2):
        self.assertEqual(layout(segments, pause), [(TEXT, text) for text in expected])

    def test_short_pause(self):
        self.check([segment(0, "Il part."), segment(2.9, "Elle reste.")], ["Il part. Elle reste."])

    def test_long_pause(self):
        self.check([segment(0, "Il part."), segment(3, "Elle reste.")], ["Il part.", "Elle reste."])

    def test_long_pause_inside_a_segment(self):
        joined = segment(0, "Il part.")
        joined["words"] += segment(5, "Elle reste.")["words"]
        self.check([joined], ["Il part.", "Elle reste."])

    def test_long_pause_in_the_middle_of_a_sentence(self):
        self.check([segment(0, "Il pensait à"), segment(9, "sa maison.")], ["Il pensait à sa maison."])
        self.check([segment(0, "Il pensait,"), segment(9, "seul.")], ["Il pensait, seul."])

    def test_sentence_ends(self):
        for end in ("Quoi ?", "Quoi !", "Quoi…", "Quoi...", "« Quoi. »", "« Quoi ?\u00a0»", "(Quoi.)", 'Quoi."'):
            self.check([segment(0, end), segment(20, "Suite.")], [end, "Suite."])

    def test_apostrophes_and_punctuation_are_kept(self):
        words = [[0, 1, " L'"], [1, 2, "homme"], [2, 3, " d'"], [3, 4, "ici"], [4, 5, "."]]
        self.check([{"text": "L'homme d'ici.", "words": words}], ["L'homme d'ici."])

    def test_missing_space_between_segments(self):
        first, second = segment(0, "Il part."), segment(1, "Elle reste.")
        second["words"][0][2] = "Elle"
        self.check([first, second], ["Il part. Elle reste."])

    def test_segment_without_times(self):
        lost = {"text": "Perdu.", "end": 9, "words": []}
        self.check([segment(0, "Avant."), lost, segment(20, "Après.")], ["Avant. Perdu. Après."])

    def test_old_transcription(self):
        old = [{"text": "Un.", "end": 1}, {"text": "", "end": 2}, {"text": "Deux.", "end": 3}]
        self.check(old, ["Un.", "Deux."])

    def test_silence(self):
        self.check([], [])
        self.check([{"text": "", "end": 1, "words": []}], [])

    def test_setting(self):
        for value, expected in (("", "2.0"), ("3.5", "3.5"), ("3,5", "3.5"), ("deux", "2.0")):
            output = subprocess.run(
                [sys.executable, "-c", "import mise_en_page; print(mise_en_page.PARAGRAPH_PAUSE)"],
                cwd=ROOT, env={**os.environ, "PARAGRAPH_PAUSE": value}, capture_output=True, text=True, check=True,
            )  # fmt: skip
            self.assertEqual(output.stdout.split()[-1], expected)


if __name__ == "__main__":
    unittest.main()
