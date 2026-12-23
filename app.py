import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import zipfile

import gradio as gr

# Temps d'inactivité avant déchargement (en secondes, ex: 600 = 10 min)
IDLE_TIMEOUT = int(os.getenv("MODEL_IDLE_TIMEOUT", "600"))
# Durée de conservation des fichiers audio et des documents générés
FILES_MAX_AGE = 24 * 3600
JOB_PREFIX = "dictee-"
WORKER_SCRIPT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "worker.py")

# Le modèle vit dans un processus séparé : l'arrêter rend toute sa mémoire au système.
worker = None
last_used = 0.0
# Tenu pendant toute une transcription : une seule à la fois, et jamais d'arrêt en cours de route.
worker_lock = threading.Lock()


def stop_worker():
    """Arrête le processus de transcription (worker_lock doit être tenu)."""
    global worker
    if worker is None:
        return
    worker.kill()
    worker.wait()
    for pipe in (worker.stdin, worker.stdout):
        try:
            pipe.close()
        except OSError:
            pass
    worker = None


def transcribe(audio_path):
    """Envoie un fichier au processus de transcription et relaie ses messages."""
    global worker
    if worker is not None and worker.poll() is not None:
        stop_worker()
    if worker is None:
        worker = subprocess.Popen(
            [sys.executable, WORKER_SCRIPT],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            text=True,
            encoding="utf-8",
        )

    worker.stdin.write(json.dumps({"path": audio_path}) + "\n")
    worker.stdin.flush()

    for line in worker.stdout:
        message = json.loads(line)
        if message["type"] == "done":
            return
        if message["type"] == "error":
            raise RuntimeError(message["message"])
        yield message

    raise RuntimeError("le processus de transcription s'est arrêté (mémoire insuffisante ?)")


def purge_old_jobs():
    limit = time.time() - FILES_MAX_AGE
    with os.scandir(tempfile.gettempdir()) as entries:
        for entry in entries:
            if entry.name.startswith(JOB_PREFIX) and entry.is_dir(follow_symlinks=False):
                if entry.stat().st_mtime < limit:
                    shutil.rmtree(entry.path, ignore_errors=True)


def background_watcher():
    while True:
        time.sleep(30)
        if worker_lock.acquire(blocking=False):
            try:
                if worker is not None and (time.time() - last_used) > IDLE_TIMEOUT:
                    stop_worker()
                    print("Modèle Whisper déchargé de la RAM (inactivité).", flush=True)
            finally:
                worker_lock.release()
        try:
            purge_old_jobs()
        except OSError as error:
            print(f"Nettoyage impossible : {error}", flush=True)


# Lance le surveillant en tâche de fond
threading.Thread(target=background_watcher, daemon=True).start()


def unique_name(name, used):
    """'audio' puis 'audio (2)', 'audio (3)'... si le nom est déjà pris."""
    candidate, n = name, 2
    while candidate.lower() in used:
        candidate = f"{name} ({n})"
        n += 1
    used.add(candidate.lower())
    return candidate


def natural_sort_key(path):
    """Trie 'audio2.mp3' avant 'audio10.mp3'."""
    name = os.path.basename(path)
    return [int(text) if text.isdigit() else text.lower() for text in re.split(r"(\d+)", name)]


def build_info_text(files, merge_into_one):
    """Génère une phrase claire selon le nombre de fichiers et la case cochée."""
    if not files:
        return ""
    if isinstance(files, str):
        files = [files]
    n = len(files)
    if n == 1:
        return "ℹ️ Votre fichier audio sera transcrit dans **un document Word (.docx)**."
    if merge_into_one:
        return (
            f"ℹ️ Vos **{n} fichiers** seront traités automatiquement dans l'ordre de leur nom "
            "et **rassemblés dans un seul document Word** (avec un saut de page entre chaque)."
        )
    return (
        f"ℹ️ Vos **{n} fichiers** seront traités automatiquement dans l'ordre de leur nom "
        "et enregistrés dans **autant de documents Word séparés** (regroupés dans un dossier `.zip` à télécharger)."
    )


def on_files_change(files, merge_into_one):
    has_files = bool(files)
    is_multi = isinstance(files, list) and len(files) > 1
    return (
        gr.DownloadButton(visible=False),
        gr.Button(visible=has_files),
        gr.Checkbox(visible=is_multi),
        build_info_text(files, merge_into_one),
        "",
    )


def on_merge_toggle(files, merge_into_one):
    return build_info_text(files, merge_into_one)


def transcribe_to_docx(audio_paths, merge_into_one, progress=gr.Progress()):
    if not audio_paths:
        return gr.DownloadButton(visible=False), gr.Button(visible=False), "Veuillez d'abord déposer au moins un fichier audio."

    if isinstance(audio_paths, str):
        audio_paths = [audio_paths]
    audio_paths = sorted(audio_paths, key=natural_sort_key)
    total_files = len(audio_paths)

    from docx import Document  # importé à la demande pour alléger le démarrage

    global last_used
    progress(0.02, desc="En attente...")

    with worker_lock:
        completed = False
        try:
            if worker is None or worker.poll() is not None:
                progress(0.02, desc="Chargement du modèle...")
            job_dir = tempfile.mkdtemp(prefix=JOB_PREFIX)
            full_text = []
            created_docx_paths = []
            used_names = set()
            merged_doc = Document() if (merge_into_one or total_files == 1) else None
            if merged_doc is not None:
                merged_doc.add_heading("Transcription", level=1)

            for idx, audio_path in enumerate(audio_paths, start=1):
                base_name = unique_name(os.path.splitext(os.path.basename(audio_path))[0], used_names)
                if merged_doc is not None:
                    current_doc = merged_doc
                    if total_files > 1:
                        current_doc.add_heading(base_name, level=2)
                        full_text.append(f"=== {base_name} ===")
                else:
                    current_doc = Document()
                    current_doc.add_heading(base_name, level=1)
                    full_text.append(f"=== {base_name} ===")

                total_duration = 1.0
                for message in transcribe(audio_path):
                    if message["type"] == "loaded":
                        progress(
                            max(0.02, (idx - 1) / total_files),
                            desc=f"Fichier {idx}/{total_files} ({base_name}) : analyse...",
                        )
                        continue
                    if message["type"] == "info":
                        total_duration = message["duration"] or 1.0
                        continue
                    text = message["text"]
                    if text:
                        current_doc.add_paragraph(text)
                        full_text.append(text)
                    file_pct = min(1.0, message["end"] / total_duration)
                    global_pct = min(0.98, ((idx - 1) + file_pct) / total_files)
                    progress(
                        global_pct,
                        desc=f"Fichier {idx}/{total_files} ({base_name})",
                    )

                if merged_doc is not None:
                    if total_files > 1 and idx < total_files:
                        merged_doc.add_page_break()
                else:
                    single_path = os.path.join(job_dir, f"{base_name}.docx")
                    current_doc.save(single_path)
                    created_docx_paths.append(single_path)

            # Génération du fichier final à télécharger
            if merged_doc is not None:
                if total_files == 1:
                    output_name = f"{os.path.splitext(os.path.basename(audio_paths[0]))[0]}.docx"
                else:
                    output_name = f"Transcription_{total_files}_fichiers.docx"
                output_path = os.path.join(job_dir, output_name)
                merged_doc.save(output_path)
                btn_label = f"📥 Télécharger « {output_name} »"
            else:
                output_name = f"Transcriptions_{total_files}_fichiers.zip"
                output_path = os.path.join(job_dir, output_name)
                with zipfile.ZipFile(output_path, "w", zipfile.ZIP_DEFLATED) as zf:
                    for p in created_docx_paths:
                        zf.write(p, arcname=os.path.basename(p))
                btn_label = f"📥 Télécharger tous les fichiers Word (« {output_name} »)"

            progress(1.0, desc="Terminé !")
            result = (
                gr.DownloadButton(
                    label=btn_label,
                    value=output_path,
                    visible=True,
                ),
                gr.Button(visible=True),
                "\n\n".join(full_text),
            )

            completed = True
            return result
        except Exception as error:
            print(f"Échec de la transcription : {error!r}", flush=True)
            raise gr.Error(f"La transcription a échoué : {error}") from error
        finally:
            # Interrompu en cours de route : on repart d'un processus neuf
            if not completed:
                stop_worker()
            last_used = time.time()


# Interface ultra-minimaliste, sans aucun réglage technique
# delete_cache : supprime chaque heure les fichiers Gradio de plus de 24 h
with gr.Blocks(title="Dictée -> Word", delete_cache=(3600, FILES_MAX_AGE)) as demo:
    gr.Markdown("# 🎙️ Transformer un audio en document Word")
    gr.Markdown(
        "1. Déposez un ou plusieurs fichiers audio ci-dessous.\n"
        "2. Cliquez sur **Lancer la transcription**.\n"
        "3. Patientez quelques instants puis téléchargez le résultat."
    )

    with gr.Row():
        audio_input = gr.File(
            label="Déposez un ou plusieurs fichiers audio ici (.mp3, .wav, .m4a...)",
            file_types=["audio"],
            file_count="multiple",
            type="filepath",
        )

    merge_checkbox = gr.Checkbox(
        label="Regrouper tous les fichiers dans un seul document Word",
        value=True,
        visible=False,
    )
    info_markdown = gr.Markdown("")

    with gr.Row():
        btn = gr.Button("Lancer la transcription", variant="primary", size="lg")
        clear_btn = gr.Button(
            "🔄 Choisir d'autres fichiers audio",
            variant="secondary",
            size="lg",
            visible=False,
        )

    docx_output = gr.DownloadButton(
        label="📥 Télécharger votre document Word (.docx)",
        variant="primary",
        size="lg",
        visible=False,
    )
    text_preview = gr.Textbox(label="Aperçu du texte", lines=10, interactive=False)

    btn.click(
        fn=transcribe_to_docx,
        inputs=[audio_input, merge_checkbox],
        outputs=[docx_output, clear_btn, text_preview],
    )

    # Vide les fichiers audio, cache les boutons et réinitialise le texte
    clear_btn.click(
        fn=lambda: (
            None,
            gr.DownloadButton(visible=False),
            gr.Button(visible=False),
            gr.Checkbox(visible=False),
            "",
            "",
        ),
        outputs=[audio_input, docx_output, clear_btn, merge_checkbox, info_markdown, text_preview],
    )

    # Met à jour l'interface quand des fichiers sont déposés ou retirés
    audio_input.change(
        fn=on_files_change,
        inputs=[audio_input, merge_checkbox],
        outputs=[docx_output, clear_btn, merge_checkbox, info_markdown, text_preview],
    )

    # Met à jour la phrase explicative quand la case est cochée/décochée
    merge_checkbox.change(
        fn=on_merge_toggle,
        inputs=[audio_input, merge_checkbox],
        outputs=info_markdown,
    )

auth_user = os.getenv("AUTH_USER")
auth_pass = os.getenv("AUTH_PASS")
auth = (auth_user, auth_pass) if (auth_user and auth_pass) else None

demo.launch(
    server_name="0.0.0.0",
    server_port=7860,
    theme=gr.themes.Soft(),
    auth=auth,
    auth_message="Connectez-vous pour accéder à la transcription audio.",
)