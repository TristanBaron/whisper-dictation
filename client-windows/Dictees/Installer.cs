using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Dictees
{
    /// <summary>Installation dans le profil de l'utilisateur, sans droits administrateur.</summary>
    internal static class Installer
    {
        private static readonly string Suffix = AppPaths.IsTest ? "-essai" : "";
        public static readonly string InstanceName = @"Local\Dictees" + Suffix;
        public static readonly string ShowEvent = @"Local\Dictees-afficher" + Suffix;
        public static readonly string QuitEvent = @"Local\Dictees-quitter" + Suffix;

        public static void Install()
        {
            Signal(QuitEvent);
            using (var instance = new Mutex(false, InstanceName))
            {
                if (!Acquire(instance, 15000))
                    throw new IOException("L'ancienne version est encore ouverte. Quittez-la, puis recommencez.");
                try
                {
                    Directory.CreateDirectory(AppPaths.Data);
                    CopyProgram(Application.ExecutablePath, AppPaths.InstalledExe);
                    CreateShortcut(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Dictées.lnk"));
                    Directory.CreateDirectory(AppPaths.Documents);
                }
                finally { instance.ReleaseMutex(); }
            }
            Log.Write("Programme installé, version " + Application.ProductVersion);
        }

        /// <summary>
        /// Copie le contenu seul : File.Copy garderait la marque « téléchargé d'internet », et Windows
        /// pourrait demander une confirmation à chaque démarrage.
        /// </summary>
        private static void CopyProgram(string source, string target)
        {
            var content = File.ReadAllBytes(source);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllBytes(target, content);
                    return;
                }
                catch (IOException)
                {
                    // Le fichier reste verrouillé un instant après la fermeture de l'ancienne version
                    if (attempt == 10) throw;
                    Thread.Sleep(500);
                }
            }
        }

        private static void CreateShortcut(string path)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = AppPaths.InstalledExe;
            shortcut.WorkingDirectory = AppPaths.Data;
            shortcut.Description = "Transforme les dictées en documents Word";
            shortcut.Save();
        }

        public static bool Acquire(Mutex mutex, int milliseconds)
        {
            try { return mutex.WaitOne(milliseconds); }
            catch (AbandonedMutexException) { return true; } // l'ancienne version s'est arrêtée brutalement
        }

        /// <summary>Prévient le programme déjà ouvert, s'il y en a un.</summary>
        public static void Signal(string name)
        {
            EventWaitHandle handle;
            if (!EventWaitHandle.TryOpenExisting(name, out handle)) return;
            using (handle) handle.Set();
        }
    }
}
