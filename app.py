import ctypes
import gc
import os
import re
import tempfile
import threading
import time
import zipfile

import gradio as gr
from docx import Document
from faster_whisper import WhisperModel

# Temps d'inactivité avant déchargement (en secondes, ex: 600 = 10 min)
IDLE_TIMEOUT = int(os.getenv("MODEL_IDLE_TIMEOUT", "600"))

model = None
last_used = 0.0
active_jobs = 0
model_lock = threading.Lock()


def natural_sort_key(path):
    """Trie 'audio2.mp3' avant 'audio10.mp3'."""
    name = os.path.basename(path)
    return [int(text) if text.isdigit() else text.lower() for text in re.split(r"(\d+)", name)]


def get_model():
    global model, last_used, active_jobs
    with model_lock:
        if model is None:
            model = WhisperModel(
                "large-v3-turbo",
                device="cpu",
                compute_type="int8",
                cpu_threads=int(os.getenv("OMP_NUM_THREADS", "6")),
            )
        active_jobs += 1
        last_used = time.time()
        return model


def release_model():
    global last_used, active_jobs
    with model_lock:
        active_jobs = max(0, active_jobs - 1)
        last_used = time.time()


def unload_watcher():
    global model
    while True:
        time.sleep(30)
        with model_lock:
            if (
                model is not None
                and active_jobs == 0
                and (time.time() - last_used) > IDLE_TIMEOUT
            ):
                del model
                model = None
                gc.collect()
                try:
                    ctypes.CDLL("libc.so.6").malloc_trim(0)
                except Exception:
                    pass
                print("Modèle Whisper déchargé de la RAM (inactivité).", flush=True)


# Lance le surveillant en tâche de fond
threading.Thread(target=unload_watcher, daemon=True).start()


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

    progress(0.02, desc="Chargement du modèle...")
    m = get_model()

    try:
        full_text = []
        created_docx_paths = []
        merged_doc = Document() if (merge_into_one or total_files == 1) else None
        if merged_doc is not None:
            merged_doc.add_heading("Transcription", level=1)

        for idx, audio_path in enumerate(audio_paths, start=1):
            base_name = os.path.splitext(os.path.basename(audio_path))[0]
            progress(
                (idx - 1) / total_files,
                desc=f"Fichier {idx}/{total_files} ({base_name}) : analyse...",
            )

            segments, info = m.transcribe(
                audio_path,
                language="fr",
                beam_size=5,
                vad_filter=True,
                vad_parameters=dict(min_silence_duration_ms=500),
            )

            total_duration = info.duration or 1.0

            if merged_doc is not None:
                current_doc = merged_doc
                if total_files > 1:
                    current_doc.add_heading(base_name, level=2)
                    full_text.append(f"=== {base_name} ===")
            else:
                current_doc = Document()
                current_doc.add_heading(base_name, level=1)
                full_text.append(f"=== {base_name} ===")

            for segment in segments:
                text = segment.text.strip()
                if text:
                    current_doc.add_paragraph(text)
                    full_text.append(text)
                file_pct = min(1.0, segment.end / total_duration)
                global_pct = min(0.98, ((idx - 1) + file_pct) / total_files)
                progress(
                    global_pct,
                    desc=f"Fichier {idx}/{total_files} ({base_name})",
                )

            if merged_doc is not None:
                if total_files > 1 and idx < total_files:
                    merged_doc.add_page_break()
            else:
                single_path = os.path.join(tempfile.gettempdir(), f"{base_name}.docx")
                current_doc.save(single_path)
                created_docx_paths.append(single_path)

        # Génération du fichier final à télécharger
        if merged_doc is not None:
            if total_files == 1:
                output_name = f"{os.path.splitext(os.path.basename(audio_paths[0]))[0]}.docx"
            else:
                output_name = f"Transcription_{total_files}_fichiers.docx"
            output_path = os.path.join(tempfile.gettempdir(), output_name)
            merged_doc.save(output_path)
            btn_label = f"📥 Télécharger « {output_name} »"
        else:
            output_name = f"Transcriptions_{total_files}_fichiers.zip"
            output_path = os.path.join(tempfile.gettempdir(), output_name)
            with zipfile.ZipFile(output_path, "w", zipfile.ZIP_DEFLATED) as zf:
                for p in created_docx_paths:
                    zf.write(p, arcname=os.path.basename(p))
            btn_label = f"📥 Télécharger tous les fichiers Word (« {output_name} »)"

        progress(1.0, desc="Terminé !")
        return (
            gr.DownloadButton(
                label=btn_label,
                value=output_path,
                visible=True,
            ),
            gr.Button(visible=True),
            "\n\n".join(full_text),
        )

    finally:
        release_model()


# Interface ultra-minimaliste, sans aucun réglage technique
with gr.Blocks(title="Dictée -> Word") as demo:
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