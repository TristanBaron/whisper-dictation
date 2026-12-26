"""API complète, avec le vrai worker.py et un faux modèle."""

import asyncio
import hashlib
import io
import os
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

folder = tempfile.TemporaryDirectory()
MODEL_MISSING = os.path.join(folder.name, "modele-absent")
os.environ.update(
    PYTHONPATH=os.path.join(HERE, "faux"),
    AUTH_USER="mamie",
    AUTH_PASS="été:2026",
    DATA_DIR=os.path.join(folder.name, "data"),
    FAUX_MODELE_ABSENT=MODEL_MISSING,
)

from docx import Document
from fastapi import FastAPI
from fastapi.testclient import TestClient

import api
import transcription

AUTH = ("mamie".encode(), "été:2026".encode())
api.RETRY_DELAY = 0.2


def setUpModule():
    api.start()


def tearDownModule():
    with transcription.worker_lock:
        transcription.stop_worker()
    folder.cleanup()


def digest_of(audio):
    return hashlib.sha256(audio).hexdigest()


class ApiTest(unittest.TestCase):
    def setUp(self):
        self.client = TestClient(FastAPI(routes=api.router.routes))
        self.client.auth = AUTH
        # Contenus propres à chaque test : le registre est commun
        self.name = self.id().rsplit(".", 1)[-1].replace("_", "-")

    def audio(self, text):
        return f"{text} {self.name}".encode()

    def declare(self, plug_id, pc, audios):
        items = [
            {"empreinte": digest_of(audio), "date": f"2026-12-25T15:{minute:02}:00"}
            for minute, audio in enumerate(audios)
        ]
        return self.client.put(f"/api/branchements/{plug_id}", json={"pc": pc, "enregistrements": items})

    def upload(self, plug_id, audio, digest=None):
        url = f"/api/enregistrements/{digest or digest_of(audio)}"
        return self.client.put(url, params={"branchement": plug_id}, content=audio)

    def wait(self, plug_id, timeout=20):
        limit = time.time() + timeout
        while time.time() < limit:
            status = self.client.get(f"/api/branchements/{plug_id}").json()
            if all(r["etat"] in ("termine", "erreur") for r in status["enregistrements"]):
                return status
            time.sleep(0.05)
        self.fail(f"Trop long : {status}")

    def document(self, url):
        response = self.client.get(url)
        self.assertEqual(response.status_code, 200, response.text[:200])
        return [p.text.strip() for p in Document(io.BytesIO(response.content)).paragraphs if p.text.strip()]

    def test_access(self):
        for auth in (None, ("mamie", "faux"), ("autre".encode(), AUTH[1])):
            anonymous = TestClient(FastAPI(routes=api.router.routes))
            anonymous.auth = auth
            for method, url in (
                ("GET", "/api/ping"),
                ("PUT", "/api/branchements/12345678"),
                ("GET", "/api/branchements/12345678"),
                ("PUT", f"/api/enregistrements/{'a' * 64}?branchement=12345678"),
                ("GET", f"/api/enregistrements/{'a' * 64}/document"),
                ("GET", "/api/branchements/12345678/document"),
            ):
                self.assertEqual(anonymous.request(method, url).status_code, 401, url)
        for header in ("Basic", "Basic ???", "Bearer abc"):
            anonymous = TestClient(FastAPI(routes=api.router.routes))
            response = anonymous.get("/api/ping", headers={"Authorization": header})
            self.assertEqual(response.status_code, 401, header)
        self.assertEqual(self.client.get("/api/ping").json()["version_api"], 1)

    def test_disabled(self):
        with mock.patch.object(api, "registry", None):
            self.assertEqual(self.client.get("/api/ping").status_code, 503)
        with mock.patch.object(api, "AUTH_PASS", None), mock.patch.object(api, "registry", None):
            api.start()
            self.assertIsNone(api.registry)

    def test_full_plug_with_failures(self):
        # Du plus ancien au plus récent ; envoyés dans le désordre
        audios = [self.audio(t) for t in ("premier", "illisible", "plante", "silence", "dernier")]
        plug = "complet-0001"
        status = self.declare(plug, "PC 1", audios).json()
        self.assertTrue(all(r["a_envoyer"] for r in status["enregistrements"]))
        self.assertEqual(status["document_groupe"], "en_attente")
        self.assertEqual(self.client.get(f"/api/branchements/{plug}/document").status_code, 409)
        for audio in reversed(audios):
            self.assertEqual(self.upload(plug, audio).status_code, 200)
        status = self.wait(plug)
        self.assertEqual(
            [r["etat"] for r in status["enregistrements"]], ["termine", "erreur", "erreur", "termine", "termine"]
        )
        self.assertEqual(status["document_groupe"], "pret")
        failed = f"/api/enregistrements/{digest_of(audios[1])}/document"
        self.assertEqual(self.client.get(failed).status_code, 409)
        single = self.document(f"/api/enregistrements/{digest_of(audios[0])}/document")
        self.assertEqual(single, ["Dictée du 25 décembre 2026 à 15h00", audios[0].decode()])
        grouped = self.document(f"/api/branchements/{plug}/document")
        self.assertEqual(len(grouped), 11)
        self.assertLess(grouped.index(audios[0].decode()), grouped.index(audios[4].decode()))
        self.assertEqual(os.listdir(api.registry.audio_dir), [])

    def test_two_computers(self):
        shared, new_1, new_2 = (self.audio(t) for t in ("commun", "nouveau 1", "nouveau 2"))
        self.declare("deuxpc-0001", "PC 1", [shared])
        self.upload("deuxpc-0001", shared)
        self.assertEqual(self.wait("deuxpc-0001")["document_groupe"], "inutile")

        status = self.declare("deuxpc-0002", "PC 2", [shared, new_1, new_2]).json()
        self.assertEqual([r["a_envoyer"] for r in status["enregistrements"]], [False, True, True])
        self.upload("deuxpc-0002", new_1)
        self.upload("deuxpc-0002", new_2)
        status = self.wait("deuxpc-0002")
        self.assertEqual([r["deja_sur_autre_pc"] for r in status["enregistrements"]], [True, False, False])
        self.assertEqual(status["enregistrements"][0]["premier_pc"], "PC 1")
        grouped = self.document("/api/branchements/deuxpc-0002/document")
        self.assertNotIn(shared.decode(), grouped)
        self.assertIn(new_1.decode(), grouped)
        # L'autre PC obtient quand même le document individuel
        self.assertIn(shared.decode(), self.document(f"/api/enregistrements/{digest_of(shared)}/document"))

    def test_paragraphs(self):
        audio = self.audio("Un. [1] Deux. [3] Trois et [3] quatre. [3] Fin")
        self.declare("pauses-0001", "PC 1", [audio])
        self.upload("pauses-0001", audio)
        self.wait("pauses-0001")
        text = self.document(f"/api/enregistrements/{digest_of(audio)}/document")[1:]
        self.assertEqual(text, ["Un. Deux.", "Trois et quatre.", f"Fin {self.name}"])

    def test_voice_commands(self):
        audio = self.audio("Un, [1] commande, saut de ligne, [1] deux. [1] Commande, nouveau chapitre. [1] Fin")
        self.declare("commande-0001", "PC 1", [audio])
        self.upload("commande-0001", audio)
        self.wait("commande-0001")
        text = self.document(f"/api/enregistrements/{digest_of(audio)}/document")[1:]
        self.assertEqual(text, ["Un.", "Deux.", "Chapitre", f"Fin {self.name}"])

    def test_repeated_requests(self):
        audio = self.audio("bonjour")
        for _ in range(2):
            self.assertEqual(self.declare("repete-0001", "PC 1", [audio]).status_code, 200)
            self.assertEqual(self.upload("repete-0001", audio).status_code, 200)
        self.assertEqual(len(self.wait("repete-0001")["enregistrements"]), 1)
        self.assertEqual(self.declare("repete-0001", "PC 2", [audio]).status_code, 409)

    def test_damaged_upload(self):
        audio = self.audio("bonjour")
        self.declare("abime-0001", "PC 1", [audio])
        self.assertEqual(self.upload("abime-0001", audio[:-1], digest_of(audio)).status_code, 400)
        status = self.client.get("/api/branchements/abime-0001").json()
        self.assertTrue(status["enregistrements"][0]["a_envoyer"])
        self.assertIsNone(status["enregistrements"][0]["premier_pc"])

    def test_connection_lost_during_upload(self):
        audio = self.audio("coupure")
        self.declare("coupure-0001", "PC 1", [audio])
        messages = [
            {"type": "http.request", "body": audio[:5], "more_body": True},
            {"type": "http.disconnect"},
        ]

        async def receive():
            return messages.pop(0)

        request = api.Request({"type": "http", "method": "PUT", "headers": []}, receive)
        with self.assertRaises(api.HTTPException):
            asyncio.run(api.upload_audio(digest_of(audio), "coupure-0001", request))
        self.assertFalse([n for n in os.listdir(api.registry.audio_dir) if n.endswith(".part")])
        self.upload("coupure-0001", audio)
        self.assertEqual(self.wait("coupure-0001")["enregistrements"][0]["etat"], "termine")

    def test_model_unavailable_does_not_fail_the_recording(self):
        with transcription.worker_lock:
            transcription.stop_worker()
        open(MODEL_MISSING, "w").close()
        audio = self.audio("patience")
        self.declare("modele-0001", "PC 1", [audio])
        self.upload("modele-0001", audio)
        time.sleep(2)
        status = self.client.get("/api/branchements/modele-0001").json()
        self.assertIn(status["enregistrements"][0]["etat"], ("en_attente", "en_cours"))
        os.remove(MODEL_MISSING)
        self.assertEqual(self.wait("modele-0001")["enregistrements"][0]["etat"], "termine")

    def test_website_goes_between_two_recordings(self):
        audios = [self.audio("lent 1"), self.audio("lent 2")]
        self.declare("site-0001", "PC 1", audios)
        for audio in audios:
            self.upload("site-0001", audio)
        time.sleep(0.5)
        states = []

        def website():
            with transcription.session():
                found = self.client.get("/api/branchements/site-0001").json()
                states.extend(r["etat"] for r in found["enregistrements"])

        thread = threading.Thread(target=website)
        thread.start()
        thread.join(20)
        self.assertEqual(states, ["termine", "en_attente"])
        self.wait("site-0001")

    def test_invalid_requests(self):
        url = "/api/branchements/invalide-0001"
        good = {"empreinte": "a" * 64, "date": "2026-12-25T15:30:00"}
        for body in (
            {"pc": "PC 1", "enregistrements": []},
            {"pc": "", "enregistrements": [good]},
            {"pc": "PC 1", "enregistrements": [{**good, "empreinte": "../../etc"}]},
            {"pc": "PC 1", "enregistrements": [{**good, "date": "hier"}]},
            {"pc": "PC 1", "enregistrements": [{**good, "date": "2026-12-25T15:30:00Z"}]},
        ):
            self.assertEqual(self.client.put(url, json=body).status_code, 422, body)
        self.assertEqual(self.client.put(url, content=b" " * (api.MAX_JSON_SIZE + 1)).status_code, 413)
        self.assertEqual(self.client.get(url).status_code, 404)
        self.assertEqual(self.upload("invalide-0001", b"x").status_code, 404)
        self.assertEqual(self.upload("invalide-0001", b"x", "z" * 64).status_code, 422)


if __name__ == "__main__":
    unittest.main()
