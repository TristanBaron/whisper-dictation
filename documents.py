"""Création des documents Word."""

import io
import json
from datetime import datetime

from mise_en_page import CHAPTER, layout

MONTHS = (
    "janvier", "février", "mars", "avril", "mai", "juin",
    "juillet", "août", "septembre", "octobre", "novembre", "décembre",
)  # fmt: skip


def new_document():
    """Document vide en français : le modèle de python-docx est en anglais, et tout serait souligné."""
    from docx import Document  # importé à la demande pour alléger le démarrage
    from docx.oxml.ns import qn

    doc = Document()
    for lang in doc.styles.element.iter(qn("w:lang")):
        lang.set(qn("w:val"), "fr-FR")
    # Copie des styles pour Word 2010, elle aussi en anglais : sans elle, il utilise les styles normaux
    for rel_id, rel in list(doc.part.rels.items()):
        if rel.reltype.endswith("/stylesWithEffects"):
            del doc.part.rels[rel_id]
    doc.core_properties.language = "fr-FR"
    return doc


def title(date):
    """'2026-12-25T15:30:00' -> 'Dictée du 25 décembre 2026 à 15h30'"""
    d = datetime.fromisoformat(date)
    day = "1er" if d.day == 1 else d.day
    return f"Dictée du {day} {MONTHS[d.month - 1]} {d.year} à {d:%Hh%M}"


def _add_notice(doc, text):
    doc.add_paragraph().add_run(text).italic = True


def add_layout(doc, blocks, chapter_level):
    for kind, text in blocks:
        if kind == CHAPTER:
            doc.add_heading(text, level=chapter_level)
        else:
            doc.add_paragraph(text)


def _add_text(doc, segments, chapter_level):
    blocks = layout(json.loads(segments))
    add_layout(doc, blocks, chapter_level)
    if not blocks:
        _add_notice(doc, "(Aucune parole n'a été entendue dans cet enregistrement.)")


def _to_bytes(doc):
    buffer = io.BytesIO()
    doc.save(buffer)
    return buffer.getvalue()


def single_document(date, segments):
    doc = new_document()
    doc.add_heading(title(date), level=1)
    _add_text(doc, segments, chapter_level=2)
    return _to_bytes(doc)


def grouped_document(recordings):
    """Réunit des couples (date, segments). segments vaut None si la transcription a échoué."""
    doc = new_document()
    doc.add_heading("Dictées regroupées", level=1)
    for index, (date, segments) in enumerate(recordings):
        if index:
            doc.add_page_break()
        doc.add_heading(title(date), level=2)
        if segments is None:
            _add_notice(doc, "(Cet enregistrement n'a pas pu être transcrit.)")
        else:
            _add_text(doc, segments, chapter_level=3)
    return _to_bytes(doc)
