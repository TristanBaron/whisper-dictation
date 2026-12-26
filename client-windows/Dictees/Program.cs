using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Dictees
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (sender, e) => Log.Write("Erreur inattendue : " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (sender, e) => Log.Write("Arrêt inattendu : " + e.ExceptionObject);

            try
            {
                if (args.Contains(Installer.UninstallArgument)) Uninstall();
                else Run();
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                Log.Write("Démarrage impossible : " + error);
                MessageBox.Show(error.Message, "Dictées", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void Run()
        {
            var settings = Settings.Load();
            var installed = settings != null && string.Equals(
                Path.GetFullPath(Application.ExecutablePath), settings.GetProgramExe(), StringComparison.OrdinalIgnoreCase);

            if (!installed)
            {
                // Lancé depuis une clé USB ou un téléchargement : installation ou mise à jour
                if (settings != null)
                {
                    var answer = MessageBox.Show(
                        "Dictées est déjà installé sur ce PC.\n\nInstaller cette version à la place ? Les réglages sont conservés.",
                        "Dictées", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer != DialogResult.Yes) return;
                }
                else if (!FirstSetup()) return;
                settings = Settings.Load();
                Installer.Install(settings);
                MessageBox.Show(
                    "Dictées est installé et démarrera tout seul avec Windows.\n\n"
                    + "Il suffit maintenant de brancher le dictaphone : les documents arriveront dans le dossier "
                    + settings.DescribeDocuments() + ".",
                    "Dictées", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Process.Start(settings.GetProgramExe());
                return;
            }

            using (var instance = new Mutex(false, Installer.InstanceName))
            {
                if (!Installer.Acquire(instance, 0))
                {
                    Installer.Signal(Installer.ShowEvent);
                    return;
                }
                try
                {
                    using (var app = new TrayApp(settings, new StateStore(AppPaths.Data))) Application.Run(app);
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        private static void Uninstall()
        {
            var settings = Settings.Load() ?? new Settings();
            var pending = Installer.PendingCount();
            var answer = MessageBox.Show(
                "Désinstaller Dictées de ce PC ?\n\n"
                + "Vos documents et vos audios restent dans le dossier " + settings.DescribeDocuments() + ". Rien n'est effacé du dictaphone."
                + (pending == 0 ? "" : "\n\nAttention, dictées pas encore transcrites : " + pending
                    + ". Leur audio sera rangé avec les autres, dans « Audio »."),
                "Dictées", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            Installer.Uninstall(settings);
            MessageBox.Show("Dictées est désinstallé.", "Dictées", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Installer.DeleteProgramAfterExit(settings);
        }

        private static bool FirstSetup()
        {
            using (var form = new SettingsForm(null, new StateStore(AppPaths.Data)))
                return form.ShowDialog() == DialogResult.OK;
        }
    }
}
