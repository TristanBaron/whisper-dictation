"""Registre et documents, sans serveur ni modèle."""

import io
import json
import os
import re
import sys
import tempfile
import time
import unittest
import zipfile
from unittest import mock

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

import documents
import registre

A, B = "a" * 64, "b" * 64
DATE_1, DATE_2 = "2026-12-24T09:05:00", "2026-12-25T15:30:00"


class RegistryTest(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = folder.name
        self.registry = registre.Registry(self.folder)

    def send(self, plug_id, digest):
        with self.registry.new_upload() as file:
            file.write(b"audio")
        self.registry.receive(plug_id, digest, file.name)
        if os.path.exists(file.name):
            os.remove(file.name)

    def state(self, digest):
        return self.registry.get(digest)["etat"]

    def test_oldest_first(self):
        self.registry.declare("p1", "PC 1", [(B, DATE_2), (A, DATE_1)])
        self.send("p1", B)
        self.send("p1", A)
        self.assertEqual([self.registry.take_next() for _ in range(3)], [A, B, None])

    def test_first_computer_is_the_one_that_sends(self):
        self.registry.declare("p1", "PC 1", [(A, DATE_1)])
        self.registry.declare("p2", "PC 2", [(A, DATE_1)])
        self.assertIsNone(self.registry.get(A)["premier_pc"])
        self.send("p2", A)
        self.send("p1", A)
        self.assertEqual(self.registry.get(A)["premier_pc"], "PC 2")

    def test_same_audio_twice_is_queued_once(self):
        self.registry.declare("p1", "PC 1", [(A, DATE_1), (A, DATE_2)])
        self.send("p1", A)
        self.send("p1", A)
        self.assertEqual(self.registry.take_next(), A)
        self.send("p1", A)
        self.assertIsNone(self.registry.take_next())

    def test_plug_belongs_to_one_computer(self):
        self.registry.declare("p1", "PC 1", [(A, DATE_1)])
        with self.assertRaises(registre.OtherComputer):
            self.registry.declare("p1", "PC 2", [(B, DATE_1)])
        self.assertEqual([r["empreinte"] for r in self.registry.plug("p1")[1]], [A])

    def test_restart_resumes_queue(self):
        self.registry.declare("p1", "PC 1", [(A, DATE_1), (B, DATE_2)])
        self.send("p1", A)
        self.send("p1", B)
        self.registry.take_next()
        os.remove(self.registry.audio_path(B))
        self.registry.new_upload().close()
        stranger = os.path.join(self.registry.audio_dir, "souvenir.mp3")
        open(stranger, "w").close()

        self.registry = registre.Registry(self.folder)
        self.assertEqual(self.registry.take_next(), A)
        self.assertEqual(self.state(B), registre.EXPECTED)
        # L'envoi interrompu est supprimé, un fichier inconnu ne l'est jamais
        self.assertEqual(sorted(os.listdir(self.registry.audio_dir)), [A, "souvenir.mp3"])

    def test_text_expires_but_first_computer_is_kept(self):
        self.registry.declare("p1", "PC 1", [(A, DATE_1)])
        self.registry.declare("p2", "PC 2", [(A, DATE_1)])
        self.send("p1", A)
        self.registry.complete(self.registry.take_next(), [{"text": "Bonjour", "end": 1}])
        self.assertFalse(os.path.exists(self.registry.audio_path(A)))
        self.registry.expire_texts()
        self.assertEqual(self.state(A), registre.DONE)
        with mock.patch("time.time", return_value=time.time() + registre.TEXT_MAX_AGE + 60):
            self.registry.expire_texts()
        self.assertEqual(self.state(A), registre.EXPIRED)
        self.assertIsNone(self.registry.get(A)["segments"])
        self.send("p2", A)
        self.assertEqual(self.state(A), registre.QUEUED)
        self.assertEqual(self.registry.get(A)["premier_pc"], "PC 1")


class DocumentsTest(unittest.TestCase):
    def texts(self, content):
        from docx import Document

        return [p.text.strip() for p in Document(io.BytesIO(content)).paragraphs if p.text.strip()]

    def test_title(self):
        self.assertEqual(documents.title(DATE_2), "Dictée du 25 décembre 2026 à 15h30")
        self.assertEqual(documents.title("2026-08-01T09:05:00"), "Dictée du 1er août 2026 à 09h05")

    def test_french(self):
        """Sans cela, Word et LibreOffice soulignent tout le texte."""
        for content in (documents.single_document(DATE_1, "[]"), documents.grouped_document([(DATE_1, "[]")])):
            with zipfile.ZipFile(io.BytesIO(content)) as archive:
                xml = "".join(archive.read(n).decode() for n in archive.namelist() if n.endswith(".xml"))
            self.assertEqual(set(re.findall(r'<w:lang [^>]*?w:val="([^"]+)"', xml)), {"fr-FR"})

    def test_chapters_use_heading_styles(self):
        from docx import Document

        words = [[0, 1, " Commande,"], [1, 2, " nouveau"], [2, 3, " chapitre."], [5, 6, " Texte."]]
        segments = json.dumps([{"text": "", "end": 6, "words": words}])
        for content, style in (
            (documents.single_document(DATE_1, segments), "Heading 2"),
            (documents.grouped_document([(DATE_1, segments)]), "Heading 3"),
        ):
            found = [(p.style.name, p.text) for p in Document(io.BytesIO(content)).paragraphs]
            self.assertEqual(found[-2:], [(style, "Chapitre"), ("Normal", "Texte.")])

    def test_grouped(self):
        content = documents.grouped_document(
            [(DATE_1, json.dumps([{"text": "Été", "end": 1}])), (DATE_2, None), (DATE_2, "[]")]
        )
        self.assertEqual(
            self.texts(content),
            [
                "Dictées regroupées",
                "Dictée du 24 décembre 2026 à 09h05",
                "Été",
                "Dictée du 25 décembre 2026 à 15h30",
                "(Cet enregistrement n'a pas pu être transcrit.)",
                "Dictée du 25 décembre 2026 à 15h30",
                "(Aucune parole n'a été entendue dans cet enregistrement.)",
            ],
        )


if __name__ == "__main__":
    unittest.main()
