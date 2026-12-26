"""Paragraphes selon les pauses, sans modèle."""

import os
import subprocess
import sys
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, ROOT)

from mise_en_page import paragraphs


def segment(start, text):
    """Un mot par demi-seconde, sans silence entre eux."""
    words = [[start + i / 2, start + (i + 1) / 2, f" {word}"] for i, word in enumerate(text.split(" "))]
    return {"text": text, "end": words[-1][1], "words": words}


class ParagraphsTest(unittest.TestCase):
    def check(self, segments, expected, pause=2):
        self.assertEqual(paragraphs(segments, pause), expected)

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
