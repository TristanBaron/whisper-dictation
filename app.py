import os
import tempfile
import gradio as gr
from faster_whisper import WhisperModel
from docx import Document

model = WhisperModel("large-v3-turbo", device="cpu", compute_type="int8", cpu_threads=6)

def transcribe_to_docx(audio_path, progress=gr.Progress()):
    if not audio_path:
        return gr.DownloadButton(visible=False), "Veuillez d'abord déposer un fichier audio."

    progress(0.05, desc="Analyse du fichier audio...")
    
    segments, info = model.transcribe(
        audio_path,
        language="fr",
        beam_size=5,
        vad_filter=True, # Ignore les longs silences
        vad_parameters=dict(min_silence_duration_ms=500),
    )

    total_duration = info.duration or 1.0
    doc = Document()
    doc.add_heading("Transcription", level=1)

    full_text = []
    for segment in segments:
        text = segment.text.strip()
        if text:
            doc.add_paragraph(text)
            full_text.append(text)
        # Mise à jour de la barre de progression en fonction du temps audio traité
        pct = min(0.95, max(0.05, segment.end / total_duration))
        progress(pct, desc=f"Transcription en cours... ({int(pct * 100)}%)")

    # Sauvegarde du fichier Word avec le même nom que l'audio
    base_name = os.path.splitext(os.path.basename(audio_path))[0]
    output_path = os.path.join(tempfile.gettempdir(), f"{base_name}.docx")
    doc.save(output_path)

    progress(1.0, desc="Terminé !")
    return gr.DownloadButton(
        label=f"📥 Télécharger « {base_name}.docx »",
        value=output_path, visible=True), "\n\n".join(full_text)

# Interface ultra-minimaliste, sans aucun réglage technique
with gr.Blocks(title="Dictée -> Word") as demo:
    gr.Markdown("# 🎙️ Transformer un audio en document Word")
    gr.Markdown("1. Déposez votre fichier audio ci-dessous.\n2. Cliquez sur **Lancer la transcription**.\n3. Patientez quelques instants puis téléchargez le fichier Word.")

    with gr.Row():
        audio_input = gr.File(
            label="Déposez le fichier audio ici (.mp3, .wav, .m4a...)",
            file_types=["audio"],
            type="filepath"
        )

    btn = gr.Button("Lancer la transcription", variant="primary", size="lg")

    docx_output = gr.DownloadButton(
        label="📥 Télécharger votre document Word (.docx)",
        variant="secondary",
        size="lg", visible=False)
    text_preview = gr.Textbox(label="Aperçu du texte", lines=10, interactive=False)

    btn.click(
        fn=transcribe_to_docx,
        inputs=audio_input,
        outputs=[docx_output, text_preview]
    )
    
    # Cache l'ancien bouton de téléchargement dès qu'un nouveau fichier est déposé
    audio_input.change(
        fn=lambda: (gr.DownloadButton(visible=False), ""),
        outputs=[docx_output, text_preview])

# Lancement (root_path si tu le mets derrière un sous-dossier, sinon laisse vide)
demo.launch(server_name="0.0.0.0", server_port=7860, theme=gr.themes.Soft())