"""API utilisée par le programme Windows : envoi des audios, suivi, téléchargement des documents."""

import base64
import binascii
import hashlib
import os
import re
import secrets
import sqlite3
import threading
import time
from datetime import datetime

from fastapi import APIRouter, Depends, HTTPException, Request, Response
from pydantic import BaseModel, Field, ValidationError, field_validator
from starlette.concurrency import run_in_threadpool
from starlette.requests import ClientDisconnect

import documents
import registre
import transcription

DATA_DIR = os.getenv("DATA_DIR") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
AUTH_USER = os.getenv("AUTH_USER")
AUTH_PASS = os.getenv("AUTH_PASS")

MAX_ATTEMPTS = 2  # si le worker s'arrête brutalement pendant un enregistrement
RETRY_DELAY = 300  # si le modèle ne se charge pas, ou si le disque pose problème
MAX_JSON_SIZE = 1024 * 1024
WRITE_SIZE = 1024 * 1024
DOCX_TYPE = "application/vnd.openxmlformats-officedocument.wordprocessingml.document"

registry = None  # reste à None si l'API est désactivée
queue_wakeup = threading.Event()
current = {"digest": None, "progress": 0.0}


# --- File d'attente ---


def process_next():
    """Transcrit l'enregistrement en attente le plus ancien. Le worker est rendu à la fin."""
    digest = None
    try:
        with transcription.session():
            digest = registry.take_next()
            if digest is None:
                return
            current.update(digest=digest, progress=0.0)
            segments = []
            duration = 1.0
            try:
                for message in transcription.transcribe(registry.audio_path(digest)):
                    if message["type"] == "info":
                        duration = message["duration"] or 1.0
                    elif message["type"] == "segment":
                        segments.append({key: message[key] for key in ("text", "end", "words")})
                        current["progress"] = min(1.0, message["end"] / duration)
            except transcription.AudioError as error:
                # Le worker va bien : inutile de recharger le modèle pour le suivant
                print(f"Audio impossible à transcrire ({digest[:8]}) : {error}", flush=True)
                registry.fail(digest, "Cet enregistrement n'a pas pu être lu.")
                return
            registry.complete(digest, segments)
    except (transcription.ModelError, OSError, sqlite3.Error):
        # L'enregistrement n'est pas en cause : il garde sa place, on réessaiera plus tard
        if digest is not None:
            registry.requeue(digest)
        raise
    except RuntimeError as error:
        print(f"Transcription interrompue ({digest[:8]}) : {error}", flush=True)
        if registry.count_attempt(digest) < MAX_ATTEMPTS:
            registry.requeue(digest)
        else:
            registry.fail(digest, "La transcription s'est arrêtée de façon inattendue.")
    finally:
        current.update(digest=None, progress=0.0)


def queue_loop():
    while True:
        queue_wakeup.clear()
        try:
            # Au cas où une erreur du registre aurait laissé un enregistrement « en cours »
            registry.requeue_running()
            registry.expire_texts()
            while registry.has_queued():
                process_next()
                # Laisse passer une transcription du site qui attendrait le worker
                time.sleep(0.5)
        except Exception as error:
            print(f"File d'attente en pause, nouvel essai dans {RETRY_DELAY} s : {error!r}", flush=True)
            time.sleep(RETRY_DELAY)
            continue
        queue_wakeup.wait(timeout=3600)


def start():
    """Ouvre le registre et lance la file. Le site doit fonctionner même si cela échoue."""
    global registry
    if not (AUTH_USER and AUTH_PASS):
        print("API désactivée : AUTH_USER et AUTH_PASS ne sont pas définis.", flush=True)
        return
    try:
        registry = registre.Registry(DATA_DIR)
    except (OSError, sqlite3.Error) as error:
        print(f"API désactivée : dossier de données inutilisable ({error}).", flush=True)
        return
    threading.Thread(target=queue_loop, daemon=True).start()


# --- Vérifications ---


def check_access(request: Request):
    if registry is None:
        raise HTTPException(503, "L'API est désactivée sur le serveur (voir ses journaux).")
    scheme, _, encoded = request.headers.get("authorization", "").partition(" ")
    try:
        received = base64.b64decode(encoded, validate=True) if scheme.lower() == "basic" else b""
    except (binascii.Error, ValueError):
        received = b""
    if not secrets.compare_digest(received, f"{AUTH_USER}:{AUTH_PASS}".encode()):
        raise HTTPException(
            401,
            "Identifiant ou mot de passe incorrect.",
            headers={"WWW-Authenticate": 'Basic realm="whisper-dictation", charset="UTF-8"'},
        )


def check_plug_id(plug_id):
    if not re.fullmatch(r"[A-Za-z0-9-]{8,64}", plug_id):
        raise HTTPException(422, "Identifiant de branchement invalide.")
    return plug_id


def check_digest(digest):
    digest = digest.lower()
    if not re.fullmatch(r"[0-9a-f]{64}", digest):
        raise HTTPException(422, "Empreinte SHA-256 invalide.")
    return digest


class Recording(BaseModel):
    empreinte: str = Field(pattern=r"^[0-9a-fA-F]{64}$")
    date: datetime  # heure locale du dictaphone, sans fuseau

    @field_validator("date")
    @classmethod
    def local_time(cls, value):
        if value.tzinfo is not None:
            raise ValueError("la date doit être en heure locale, sans fuseau horaire")
        return value.replace(microsecond=0)


class Declaration(BaseModel):
    pc: str = Field(min_length=1, max_length=100)
    enregistrements: list[Recording] = Field(min_length=1, max_length=5000)


# --- Présentation d'un branchement ---


def group_members(pc, recordings):
    """Enregistrements du document groupé : seulement ceux dont ce PC est le premier."""
    return [r for r in recordings if r["premier_pc"] == pc]


def group_state(pc, recordings):
    members = group_members(pc, recordings)
    undecided = any(r["premier_pc"] is None for r in recordings)
    if undecided or any(r["etat"] not in (registre.DONE, registre.FAILED) for r in members):
        return "en_attente"
    if len(members) < 2 or all(r["etat"] == registre.FAILED for r in members):
        return "inutile"
    return "pret"


def describe(plug_id):
    found = registry.plug(plug_id)
    if found is None:
        raise HTTPException(404, "Branchement inconnu.")
    pc, recordings = found
    running, progress = current["digest"], current["progress"]
    return {
        "id": plug_id,
        "pc": pc,
        "enregistrements": [
            {
                "empreinte": r["empreinte"],
                "date": r["date"],
                "etat": r["etat"],
                "a_envoyer": r["etat"] in (registre.EXPECTED, registre.EXPIRED),
                "progression": progress if r["empreinte"] == running else float(r["etat"] == registre.DONE),
                "premier_pc": r["premier_pc"],
                "deja_sur_autre_pc": r["premier_pc"] not in (None, pc),
                "erreur": r["erreur"],
            }
            for r in recordings
        ],
        "document_groupe": group_state(pc, recordings),
    }


# --- Routes ---

router = APIRouter(prefix="/api", dependencies=[Depends(check_access)])


@router.get("/ping")
def ping():
    return {"service": "whisper-dictation", "version_api": 1}


@router.put("/branchements/{plug_id}")
async def declare_plug(plug_id: str, request: Request):
    check_plug_id(plug_id)
    # Lu ici, et non par FastAPI, pour ne rien charger en mémoire avant la vérification du mot de passe
    body = bytearray()
    async for chunk in request.stream():
        body += chunk
        if len(body) > MAX_JSON_SIZE:
            raise HTTPException(413, "Liste d'enregistrements trop longue.")
    try:
        declaration = Declaration.model_validate_json(bytes(body))
    except ValidationError as error:
        problem = error.errors()[0]
        where = ".".join(str(part) for part in problem["loc"])
        raise HTTPException(422, f"Demande invalide ({where}) : {problem['msg']}") from error

    recordings = sorted((r.date.isoformat(), r.empreinte.lower()) for r in declaration.enregistrements)

    def save():
        registry.declare(plug_id, declaration.pc, [(digest, date) for date, digest in recordings])
        return describe(plug_id)

    try:
        return await run_in_threadpool(save)
    except registre.OtherComputer as error:
        raise HTTPException(409, "Cet identifiant de branchement appartient à un autre PC.") from error


@router.get("/branchements/{plug_id}")
def get_plug(plug_id: str):
    return describe(check_plug_id(plug_id))


@router.put("/enregistrements/{digest}")
async def upload_audio(digest: str, branchement: str, request: Request):
    """Corps de la requête : le fichier audio brut, écrit au fil de l'eau sur le disque."""
    digest = check_digest(digest)
    check_plug_id(branchement)
    if not await run_in_threadpool(registry.is_declared, branchement, digest):
        raise HTTPException(404, "Cet enregistrement n'a pas été annoncé pour ce branchement.")

    path = None
    sha256 = hashlib.sha256()

    def write(file, data):
        sha256.update(data)
        file.write(data)

    try:
        with await run_in_threadpool(registry.new_upload) as file:
            path = file.name
            pending = bytearray()
            async for chunk in request.stream():
                pending += chunk
                if len(pending) >= WRITE_SIZE:
                    await run_in_threadpool(write, file, bytes(pending))
                    pending.clear()
            await run_in_threadpool(write, file, bytes(pending))
        if sha256.hexdigest() != digest:
            raise HTTPException(400, "Le fichier reçu est incomplet ou abîmé : il faut le renvoyer.")
        await run_in_threadpool(registry.receive, branchement, digest, path)
    except ClientDisconnect as error:
        raise HTTPException(400, "Envoi interrompu.") from error
    except OSError as error:
        print(f"Audio impossible à enregistrer : {error!r}", flush=True)
        raise HTTPException(507, "Le serveur n'a pas pu enregistrer l'audio (disque plein ?).") from error
    finally:
        if path is not None and os.path.exists(path):
            os.remove(path)

    queue_wakeup.set()
    recording = await run_in_threadpool(registry.get, digest)
    return {"empreinte": digest, "etat": recording["etat"], "premier_pc": recording["premier_pc"]}


@router.get("/enregistrements/{digest}/document")
def get_document(digest: str):
    recording = registry.get(check_digest(digest))
    if recording is None:
        raise HTTPException(404, "Enregistrement inconnu.")
    if recording["etat"] != registre.DONE:
        raise HTTPException(409, f"Document non disponible (état : {recording['etat']}).")
    return Response(documents.single_document(recording["date"], recording["segments"]), media_type=DOCX_TYPE)


@router.get("/branchements/{plug_id}/document")
def get_grouped_document(plug_id: str):
    found = registry.plug(check_plug_id(plug_id))
    if found is None:
        raise HTTPException(404, "Branchement inconnu.")
    state = group_state(*found)
    if state != "pret":
        raise HTTPException(409, f"Document groupé non disponible (état : {state}).")
    members = group_members(*found)
    content = [(r["date"], r["segments"] if r["etat"] == registre.DONE else None) for r in members]
    return Response(documents.grouped_document(content), media_type=DOCX_TYPE)
