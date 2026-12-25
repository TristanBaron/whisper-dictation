using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Dictees
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (sender, e) => Log.Write("Erreur inattendue : " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (sender, e) => Log.Write("Arrêt inattendu : " + e.ExceptionObject);

            try { Run(); }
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
            var installed = AppPaths.IsTest || string.Equals(
                Path.GetFullPath(Application.ExecutablePath), AppPaths.InstalledExe, StringComparison.OrdinalIgnoreCase);

            if (!installed)
            {
                // Lancé depuis une clé USB ou un téléchargement : installation ou mise à jour
                if (settings != null)
                {
                    var answer = MessageBox.Show(
                        "Le programme est déjà installé sur ce PC.\n\nLe remplacer par cette version ? Les réglages sont conservés.",
                        "Dictées", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer != DialogResult.Yes) return;
                }
                else if (!FirstSetup()) return;
                Installer.Install();
                Process.Start(AppPaths.InstalledExe);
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
                    if (settings == null)
                    {
                        if (!FirstSetup()) return;
                        settings = Settings.Load();
                    }
                    using (var app = new TrayApp(settings, new StateStore(AppPaths.Data))) Application.Run(app);
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        private static bool FirstSetup()
        {
            using (var form = new SettingsForm(null, new StateStore(AppPaths.Data)))
                return form.ShowDialog() == DialogResult.OK;
        }
    }
}
