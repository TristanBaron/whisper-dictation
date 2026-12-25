"""Création des documents Word de l'API."""

import io
import json
from datetime import datetime

MONTHS = (
    "janvier", "février", "mars", "avril", "mai", "juin",
    "juillet", "août", "septembre", "octobre", "novembre", "décembre",
)  # fmt: skip


def title(date):
    """'2026-12-25T15:30:00' -> 'Dictée du 25 décembre 2026 à 15h30'"""
    d = datetime.fromisoformat(date)
    day = "1er" if d.day == 1 else d.day
    return f"Dictée du {day} {MONTHS[d.month - 1]} {d.year} à {d:%Hh%M}"


def _add_notice(doc, text):
    doc.add_paragraph().add_run(text).italic = True


def _add_text(doc, segments):
    texts = [segment["text"] for segment in json.loads(segments) if segment["text"]]
    for text in texts:
        doc.add_paragraph(text)
    if not texts:
        _add_notice(doc, "(Aucune parole n'a été entendue dans cet enregistrement.)")


def _to_bytes(doc):
    buffer = io.BytesIO()
    doc.save(buffer)
    return buffer.getvalue()


def single_document(date, segments):
    from docx import Document  # importé à la demande pour alléger le démarrage

    doc = Document()
    doc.add_heading(title(date), level=1)
    _add_text(doc, segments)
    return _to_bytes(doc)


def grouped_document(recordings):
    """Réunit des couples (date, segments). segments vaut None si la transcription a échoué."""
    from docx import Document

    doc = Document()
    doc.add_heading("Dictées regroupées", level=1)
    for index, (date, segments) in enumerate(recordings):
        if index:
            doc.add_page_break()
        doc.add_heading(title(date), level=2)
        if segments is None:
            _add_notice(doc, "(Cet enregistrement n'a pas pu être transcrit.)")
        else:
            _add_text(doc, segments)
    return _to_bytes(doc)
