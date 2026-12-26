"""Serveur d'essai pour le programme Windows : la vraie API, avec le faux modèle.

Usage : python tests/serveur_essai.py PORT DOSSIER_DE_DONNEES   (identifiants : essai / été:2026)
"""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
os.environ.update(
    PYTHONPATH=os.path.join(HERE, "faux"), AUTH_USER="essai", AUTH_PASS="été:2026", DATA_DIR=sys.argv[2]
)

import uvicorn
from fastapi import FastAPI

import api

api.start()
uvicorn.run(FastAPI(routes=api.router.routes), host="127.0.0.1", port=int(sys.argv[1]), log_level="warning")
