"""Liste persistante des enregistrements reçus par l'API, et fichiers audio en attente."""

import json
import os
import re
import sqlite3
import tempfile
import time
from contextlib import contextmanager

# Durée de conservation du texte. L'empreinte et le premier PC sont gardés sans limite.
TEXT_MAX_AGE = 90 * 24 * 3600

# États d'un enregistrement
EXPECTED = "attendu"  # annoncé par un PC, audio pas encore reçu
QUEUED = "en_attente"
RUNNING = "en_cours"
DONE = "termine"
FAILED = "erreur"
EXPIRED = "expire"  # déjà transcrit, mais le texte n'est plus conservé
# États dans lesquels un audio reçu doit être (re)transcrit
NEEDS_AUDIO = (EXPECTED, FAILED, EXPIRED)

SCHEMA = """
CREATE TABLE IF NOT EXISTS enregistrements (
    empreinte TEXT PRIMARY KEY,
    date TEXT NOT NULL,
    etat TEXT NOT NULL,
    premier_pc TEXT,
    essais INTEGER NOT NULL DEFAULT 0,
    transcrit_le REAL,
    segments TEXT,
    erreur TEXT
);
CREATE TABLE IF NOT EXISTS branchements (
    id TEXT PRIMARY KEY,
    pc TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS contenus (
    branchement TEXT NOT NULL REFERENCES branchements(id),
    empreinte TEXT NOT NULL REFERENCES enregistrements(empreinte),
    date TEXT NOT NULL,
    PRIMARY KEY (branchement, empreinte)
);
"""


class OtherComputer(Exception):
    """Cet identifiant de branchement appartient à un autre PC."""


class Registry:
    def __init__(self, data_dir):
        self.audio_dir = os.path.join(data_dir, "audio")
        self.db_path = os.path.join(data_dir, "registre.db")
        os.makedirs(self.audio_dir, exist_ok=True)
        with self._db() as db:
            db.executescript(SCHEMA)
        self._recover()

    @contextmanager
    def _db(self):
        """Une connexion par opération : tout est enregistré à la sortie, ou rien."""
        db = sqlite3.connect(self.db_path, timeout=30, isolation_level=None)
        try:
            db.row_factory = sqlite3.Row
            db.execute("BEGIN IMMEDIATE")
            yield db
            if db.in_transaction:
                db.execute("COMMIT")
        finally:
            # Sans COMMIT, la fermeture annule tout
            db.close()

    def _recover(self):
        """Au démarrage : reprend la file et supprime les fichiers devenus inutiles."""
        with self._db() as db:
            db.execute("UPDATE enregistrements SET etat = ? WHERE etat = ?", (QUEUED, RUNNING))
            queued = {
                row["empreinte"]
                for row in db.execute("SELECT empreinte FROM enregistrements WHERE etat = ?", (QUEUED,))
            }
            # Uniquement les fichiers créés ici, au cas où le dossier contiendrait autre chose
            files = {n for n in os.listdir(self.audio_dir) if re.fullmatch(r"[0-9a-f]{64}|tmp\w+\.part", n)}
            for name in files - queued:
                os.remove(os.path.join(self.audio_dir, name))
            # Audio disparu : il faudra que le PC le renvoie
            for digest in queued - files:
                db.execute("UPDATE enregistrements SET etat = ? WHERE empreinte = ?", (EXPECTED, digest))

    # --- Fichiers audio ---

    def audio_path(self, digest):
        return os.path.join(self.audio_dir, digest)

    def new_upload(self):
        """Fichier temporaire, sur le même disque que les audios pour être déplacé d'un coup."""
        return tempfile.NamedTemporaryFile(dir=self.audio_dir, suffix=".part", delete=False)

    def remove_audio(self, digest):
        try:
            os.remove(self.audio_path(digest))
        except FileNotFoundError:
            pass
        except OSError as error:
            # Sans gravité : le fichier sera supprimé au prochain démarrage
            print(f"Audio impossible à supprimer : {error!r}", flush=True)

    # --- Branchements ---

    def declare(self, plug_id, pc, recordings):
        """Enregistre la liste d'un branchement. La renvoyer remplace la précédente."""
        with self._db() as db:
            row = db.execute("SELECT pc FROM branchements WHERE id = ?", (plug_id,)).fetchone()
            if row is None:
                db.execute("INSERT INTO branchements (id, pc) VALUES (?, ?)", (plug_id, pc))
            elif row["pc"] != pc:
                raise OtherComputer
            db.execute("DELETE FROM contenus WHERE branchement = ?", (plug_id,))
            for digest, date in recordings:
                db.execute(
                    "INSERT OR IGNORE INTO enregistrements (empreinte, date, etat) VALUES (?, ?, ?)",
                    (digest, date, EXPECTED),
                )
                db.execute("INSERT OR IGNORE INTO contenus VALUES (?, ?, ?)", (plug_id, digest, date))

    def plug(self, plug_id):
        """Renvoie (nom du PC, enregistrements du plus ancien au plus récent), ou None."""
        with self._db() as db:
            row = db.execute("SELECT pc FROM branchements WHERE id = ?", (plug_id,)).fetchone()
            if row is None:
                return None
            recordings = db.execute(
                "SELECT e.empreinte, c.date, e.etat, e.premier_pc, e.segments, e.erreur"
                " FROM contenus c JOIN enregistrements e USING (empreinte)"
                " WHERE c.branchement = ? ORDER BY c.date, c.rowid",
                (plug_id,),
            ).fetchall()
            return row["pc"], recordings

    # --- Enregistrements ---

    def get(self, digest):
        with self._db() as db:
            return db.execute("SELECT * FROM enregistrements WHERE empreinte = ?", (digest,)).fetchone()

    def is_declared(self, plug_id, digest):
        with self._db() as db:
            query = "SELECT 1 FROM contenus WHERE branchement = ? AND empreinte = ?"
            return db.execute(query, (plug_id, digest)).fetchone() is not None

    def receive(self, plug_id, digest, upload_path):
        """Met un audio complet dans la file. Sans effet s'il y est déjà ou s'il est déjà transcrit."""
        with self._db() as db:
            source = db.execute(
                "SELECT b.pc, c.date FROM branchements b JOIN contenus c ON c.branchement = b.id"
                " WHERE b.id = ? AND c.empreinte = ?",
                (plug_id, digest),
            ).fetchone()
            row = db.execute("SELECT etat FROM enregistrements WHERE empreinte = ?", (digest,)).fetchone()
            if source is None or row["etat"] not in NEEDS_AUDIO:
                return
            os.replace(upload_path, self.audio_path(digest))
            # Le premier PC est celui qui a réellement envoyé l'audio, et il ne change plus
            db.execute(
                "UPDATE enregistrements SET etat = ?, essais = 0, erreur = NULL, date = ?,"
                " premier_pc = COALESCE(premier_pc, ?) WHERE empreinte = ?",
                (QUEUED, source["date"], source["pc"], digest),
            )

    def has_queued(self):
        with self._db() as db:
            query = "SELECT 1 FROM enregistrements WHERE etat = ? LIMIT 1"
            return db.execute(query, (QUEUED,)).fetchone() is not None

    def take_next(self):
        """Réserve l'enregistrement en attente le plus ancien, ou renvoie None."""
        with self._db() as db:
            row = db.execute(
                "SELECT empreinte FROM enregistrements WHERE etat = ? ORDER BY date, rowid LIMIT 1", (QUEUED,)
            ).fetchone()
            if row is None:
                return None
            db.execute("UPDATE enregistrements SET etat = ? WHERE empreinte = ?", (RUNNING, row["empreinte"]))
            return row["empreinte"]

    def requeue(self, digest):
        """Remet dans la file sans compter d'essai."""
        with self._db() as db:
            db.execute("UPDATE enregistrements SET etat = ? WHERE empreinte = ?", (QUEUED, digest))

    def requeue_running(self):
        with self._db() as db:
            db.execute("UPDATE enregistrements SET etat = ? WHERE etat = ?", (QUEUED, RUNNING))

    def count_attempt(self, digest):
        """Compte un essai raté et renvoie le total."""
        with self._db() as db:
            db.execute("UPDATE enregistrements SET essais = essais + 1 WHERE empreinte = ?", (digest,))
            query = "SELECT essais FROM enregistrements WHERE empreinte = ?"
            return db.execute(query, (digest,)).fetchone()["essais"]

    def complete(self, digest, segments):
        with self._db() as db:
            db.execute(
                "UPDATE enregistrements SET etat = ?, transcrit_le = ?, segments = ? WHERE empreinte = ?",
                (DONE, time.time(), json.dumps(segments, ensure_ascii=False), digest),
            )
        # Seulement une fois le texte enregistré
        self.remove_audio(digest)

    def fail(self, digest, error):
        # L'audio d'abord : un nouvel envoi est accepté dès que l'état passe à « erreur »
        self.remove_audio(digest)
        with self._db() as db:
            db.execute(
                "UPDATE enregistrements SET etat = ?, erreur = ? WHERE empreinte = ?", (FAILED, error, digest)
            )

    def expire_texts(self):
        with self._db() as db:
            db.execute(
                "UPDATE enregistrements SET etat = ?, segments = NULL WHERE etat = ? AND transcrit_le < ?",
                (EXPIRED, DONE, time.time() - TEXT_MAX_AGE),
            )
