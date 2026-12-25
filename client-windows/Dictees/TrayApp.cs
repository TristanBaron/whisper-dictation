using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Dictees
{
    /// <summary>Icône près de l'horloge, détection du dictaphone et enchaînement des messages.</summary>
    internal class TrayApp : ApplicationContext
    {
        private const int DriveAttempts = 15; // un lecteur peut mettre un moment à être lisible

        private readonly StateStore store;
        private readonly Engine engine;
        private readonly StatusForm window = new StatusForm();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly System.Windows.Forms.Timer driveTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        private readonly HashSet<string> knownDrives = new HashSet<string>();
        private readonly Dictionary<string, int> newDrives = new Dictionary<string, int>();
        private readonly EventWaitHandle showEvent;
        private readonly EventWaitHandle quitEvent;
        private readonly List<RegisteredWaitHandle> waits = new List<RegisteredWaitHandle>();
        private Settings settings;
        private bool importing;
        private bool finishedAnnounced;
        // Problème de la dernière copie, affiché tant que le dictaphone n'est pas rebranché
        private string importTitle = "";
        private string importNote = "";

        public TrayApp(Settings settings, StateStore store)
        {
            this.settings = settings;
            this.store = store;
            engine = new Engine(settings, store, settings.GetDocumentsDir());
            finishedAnnounced = engine.GetProgress().Finished;
            engine.Changed += progress => OnWindowThread(() => ShowProgress(progress));

            window.OpenFolder += OpenDocuments;
            var ready = window.Handle; // crée la fenêtre sans l'afficher, pour recevoir les messages des autres fils

            tray.Icon = AppIcon.Create();
            tray.Text = "Dictées";
            tray.ContextMenuStrip = BuildMenu();
            tray.DoubleClick += (sender, e) => OpenDocuments();
            tray.BalloonTipClicked += (sender, e) => OpenDocuments();
            tray.Visible = true;

            showEvent = Listen(Installer.ShowEvent, OpenDocuments);
            quitEvent = Listen(Installer.QuitEvent, ExitThread);

            engine.Start();
            driveTimer.Tick += (sender, e) => CheckDrives();
            driveTimer.Start();
            CheckDrives(); // déjà branché au démarrage du PC
        }

        private EventWaitHandle Listen(string name, Action action)
        {
            var handle = new EventWaitHandle(false, EventResetMode.AutoReset, name);
            waits.Add(ThreadPool.RegisterWaitForSingleObject(
                handle, (state, timedOut) => OnWindowThread(action), null, Timeout.Infinite, false));
            return handle;
        }

        private void OnWindowThread(Action action)
        {
            try { window.BeginInvoke(action); }
            catch (InvalidOperationException) { } // fermeture en cours
        }

        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Ouvrir le dossier des dictées", null, (sender, e) => OpenDocuments());
            menu.Items.Add("Voir l'avancement", null, (sender, e) => ShowCurrent());
            var retry = menu.Items.Add("Réessayer les enregistrements en échec", null, (sender, e) => RetryFailed());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Réglages...", null, (sender, e) => EditSettings());
            menu.Items.Add("Journal", null, (sender, e) => OpenJournal());
            menu.Items.Add("Quitter", null, (sender, e) => Quit());
            menu.Opening += (sender, e) => retry.Visible = engine.FailedCount() > 0;
            return menu;
        }

        // --- Dictaphone ---

        private void CheckDrives()
        {
            if (importing) return;
            var present = Environment.GetLogicalDrives();
            knownDrives.RemoveWhere(drive => !present.Contains(drive));
            foreach (var gone in newDrives.Keys.Where(drive => !present.Contains(drive)).ToList()) newDrives.Remove(gone);
            foreach (var drive in present)
                if (knownDrives.Add(drive)) newDrives[drive] = DriveAttempts;

            foreach (var drive in newDrives.Keys.ToList())
            {
                var volume = Volume.Read(drive);
                if (volume == null && --newDrives[drive] > 0) continue;
                newDrives.Remove(drive);
                if (volume == null || !volume.Matches(settings)) continue;
                Import(drive);
                return;
            }
        }

        private async void Import(string root)
        {
            importing = true;
            importNote = "";
            try
            {
                var result = await Task.Run(() => engine.Import(
                    root, (index, count) => OnWindowThread(() => ShowCopy(index, count))));
                importing = false;
                ShowResult(result);
            }
            catch (Exception error)
            {
                Log.Write("Copie interrompue : " + error);
                window.Display(Mood.Warning, "Un problème est survenu", "Débranchez le dictaphone, puis rebranchez-le.");
            }
            finally { importing = false; }
        }

        private void ShowCopy(int index, int count)
        {
            if (!importing) return;
            window.Display(Mood.Wait, "Ne débranchez pas",
                count == 1 ? "Copie de l'enregistrement..." : "Copie de l'enregistrement " + index + " sur " + count + "...");
        }

        private void ShowResult(ImportResult result)
        {
            importTitle = "Copie incomplète";
            if (result.Unplugged)
            {
                importTitle = "Rebranchez le dictaphone";
                importNote = "Il a été débranché trop tôt : il reste des dictées à copier.";
            }
            else if (result.DiskFull)
                importNote = "Il n'y a plus assez de place sur ce PC : tous les enregistrements n'ont pas été copiés.";
            else if (result.Unreadable > 0)
                importNote = "Certains enregistrements n'ont pas pu être lus : débranchez le dictaphone, puis rebranchez-le.";

            if (result.Copied > 0)
            {
                finishedAnnounced = false;
                window.Open();
                ShowProgress(engine.GetProgress());
            }
            else if (importNote != "") window.Display(Mood.Warning, importTitle, importNote);
            else window.DisplayBriefly(Mood.Done, "Rien de nouveau,\nvous pouvez débrancher", "");
        }

        // --- Avancement ---

        private void ShowProgress(Progress progress)
        {
            if (importing) return; // « Ne débranchez pas » passe avant tout le reste
            string title, detail;
            Describe(progress, out title, out detail);
            window.Update(importNote == "" ? Mood.Done : Mood.Warning, title, detail);

            if (!progress.Finished) finishedAnnounced = false;
            else if (!finishedAnnounced)
            {
                finishedAnnounced = true;
                if (progress.Total > 0 && !window.Visible)
                    tray.ShowBalloonTip(10000, "Dictées", detail, progress.Failed > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
        }

        private void Describe(Progress progress, out string title, out string detail)
        {
            var remaining = progress.Total - progress.Delivered - progress.Failed;
            if (progress.Total == 0)
            {
                title = "Rien en cours";
                detail = "Branchez le dictaphone pour transcrire les nouvelles dictées.";
            }
            else if (progress.Finished)
            {
                title = "C'est terminé,\nvous pouvez débrancher";
                detail = Count(progress.Delivered, "document est prêt", "documents sont prêts")
                    + " dans le dossier " + settings.DescribeDocuments() + ".";
            }
            else
            {
                title = "Vous pouvez débrancher\nle dictaphone";
                // À ne pas affirmer si une partie de la copie a échoué
                detail = importNote == "" ? "Vos dictées sont bien copiées sur l'ordinateur.\n" : "";
                detail += progress.Problem != null && progress.LocalProblem
                    ? "Le dossier des dictées n'est pas accessible pour l'instant, mais les documents arriveront dès qu'il le sera."
                    : progress.Problem != null
                    ? "Le site ne répond pas pour l'instant, mais les documents arriveront tout seuls plus tard."
                    : remaining == 0 ? "Les documents sont prêts, encore un instant..."
                    : "Les documents arriveront tout seuls dans le dossier " + settings.DescribeDocuments() + " ("
                        + progress.Delivered + " sur " + progress.Total + ").";
            }
            if (progress.Failed > 0)
                detail += "\n" + Count(progress.Failed, "enregistrement n'a pas pu être transcrit",
                    "enregistrements n'ont pas pu être transcrits") + ", mais rien n'est effacé du dictaphone.";
            if (importNote != "")
            {
                title = importTitle;
                detail = importNote + "\n" + detail;
            }
        }

        private static string Count(int number, string one, string many)
        {
            return number + " " + (number < 2 ? one : many);
        }

        private void ShowCurrent()
        {
            window.Open();
            ShowProgress(engine.GetProgress());
        }

        // --- Menu ---

        private void OpenDocuments()
        {
            try
            {
                var folder = settings.GetDocumentsDir();
                Directory.CreateDirectory(folder);
                Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception error) { Log.Write("Ouverture du dossier impossible : " + error.Message); }
        }

        private static void OpenJournal()
        {
            if (File.Exists(AppPaths.Journal)) Process.Start("notepad.exe", "\"" + AppPaths.Journal + "\"");
        }

        private void RetryFailed()
        {
            finishedAnnounced = false;
            engine.RetryFailed();
            ShowCurrent();
        }

        private void EditSettings()
        {
            using (var form = new SettingsForm(settings, store))
            {
                if (form.ShowDialog() != DialogResult.OK) return;
                settings = Settings.Load();
                engine.UseSettings(settings);
                knownDrives.Clear(); // le dictaphone choisi a peut-être changé
            }
        }

        private void Quit()
        {
            var answer = MessageBox.Show(
                "Si vous quittez, les dictées ne seront plus transcrites jusqu'au prochain démarrage du PC.\n\nQuitter quand même ?",
                "Dictées", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes) ExitThread();
        }

        protected override void ExitThreadCore()
        {
            driveTimer.Stop();
            tray.Visible = false;
            foreach (var wait in waits) wait.Unregister(null);
            engine.Stop();
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                driveTimer.Dispose();
                tray.Dispose();
                window.Dispose();
                showEvent.Dispose();
                quitEvent.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class AppIcon
    {
        /// <summary>Un « D » blanc sur fond bleu, dessiné ici pour ne dépendre d'aucun fichier.</summary>
        public static Icon Create()
        {
            using (var image = new Bitmap(32, 32))
            using (var graphics = Graphics.FromImage(image))
            using (var font = new Font("Segoe UI", 20, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                graphics.FillEllipse(Brushes.RoyalBlue, 0, 0, 31, 31);
                graphics.DrawString("D", font, Brushes.White, new RectangleF(0, 0, 32, 32), center);
                return Icon.FromHandle(image.GetHicon());
            }
        }
    }
}
