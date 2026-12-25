using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Dictees
{
    /// <summary>Installation dans le profil de l'utilisateur, sans droits administrateur.</summary>
    internal static class Installer
    {
        private static readonly string Suffix = AppPaths.IsTest ? "-essai" : "";
        public static readonly string InstanceName = @"Local\Dictees" + Suffix;
        public static readonly string ShowEvent = @"Local\Dictees-afficher" + Suffix;
        public static readonly string QuitEvent = @"Local\Dictees-quitter" + Suffix;

        public const string UninstallArgument = "/desinstaller";
        // Liste des applications installées, dans les paramètres de Windows
        internal static readonly string RegistryKey =
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Dictees" + Suffix;

        private static string StartupShortcut { get { return Path.Combine(AppPaths.Startup, "Dictées.lnk"); } }
        private static string MenuShortcut { get { return Path.Combine(AppPaths.StartMenu, "Dictées.lnk"); } }

        /// <summary>Installe, ou met à jour en gardant les réglages.</summary>
        public static void Install(Settings settings)
        {
            Signal(QuitEvent);
            using (var instance = new Mutex(false, InstanceName))
            {
                if (!Acquire(instance, 15000))
                    throw new IOException("L'ancienne version est encore ouverte. Quittez-la, puis recommencez.");
                try
                {
                    Directory.CreateDirectory(settings.GetProgramDir());
                    CopyProgram(Application.ExecutablePath, settings.GetProgramExe());
                    CreateShortcut(StartupShortcut, settings);
                    CreateShortcut(MenuShortcut, settings);
                    Register(settings);
                    Directory.CreateDirectory(settings.GetDocumentsDir());
                }
                finally { instance.ReleaseMutex(); }
            }
            Log.Write("Programme installé, version " + Application.ProductVersion);
        }

        private static void Register(Settings settings)
        {
            var exe = settings.GetProgramExe();
            using (var key = Registry.CurrentUser.CreateSubKey(RegistryKey))
            {
                key.SetValue("DisplayName", "Dictées");
                key.SetValue("DisplayVersion", typeof(Installer).Assembly.GetName().Version.ToString(3));
                key.SetValue("Publisher", "whisper-dictation");
                key.SetValue("DisplayIcon", exe);
                key.SetValue("InstallLocation", settings.GetProgramDir());
                key.SetValue("UninstallString", "\"" + exe + "\" " + UninstallArgument);
                key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        /// <summary>Dictées copiées sur le PC, mais dont le document n'est pas arrivé.</summary>
        public static int PendingCount()
        {
            var state = JsonFile.Load<State>(AppPaths.State);
            return state == null ? 0 : state.Plugs.Sum(p => p.Items.Count(i => !i.Delivered && !i.Lost));
        }

        /// <summary>Retire tout sauf l'exécutable, encore ouvert. Le dossier des dictées n'est jamais supprimé.</summary>
        public static void Uninstall(Settings settings)
        {
            Signal(QuitEvent);
            using (var instance = new Mutex(false, InstanceName))
            {
                if (!Acquire(instance, 15000))
                    throw new IOException("Dictées est encore ouvert. Quittez-le, puis recommencez.");
                try
                {
                    // L'état et les audios en premier : en cas d'erreur, le programme reste utilisable
                    RescueAudio(settings.GetDocumentsDir());
                    if (Directory.Exists(AppPaths.Audio)) Directory.Delete(AppPaths.Audio, true);
                    foreach (var file in new[] { AppPaths.State, AppPaths.Settings })
                        foreach (var suffix in new[] { "", ".bak", ".tmp" }) File.Delete(file + suffix);
                    File.Delete(StartupShortcut);
                    File.Delete(MenuShortcut);
                    Registry.CurrentUser.DeleteSubKeyTree(RegistryKey, false);
                    File.Delete(AppPaths.Journal);
                    File.Delete(AppPaths.Journal + ".ancien");
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        /// <summary>Met à l'abri les audios dont le document n'est jamais arrivé.</summary>
        private static void RescueAudio(string documentsDir)
        {
            var state = JsonFile.Load<State>(AppPaths.State);
            if (state == null) return;
            foreach (var item in state.Plugs.SelectMany(p => p.Items).Where(i => !i.Delivered && !i.AudioKept))
            {
                var source = Path.Combine(AppPaths.Audio, item.Audio);
                if (!File.Exists(source)) continue;
                if (!Engine.KeepAudio(source, documentsDir, "Dictée " + Engine.FileDate(item.Date), File.Copy))
                    throw new IOException("Impossible de ranger un audio dans le dossier des dictées. Rien n'a été désinstallé.");
            }
        }

        /// <summary>Un programme ne peut pas s'effacer lui-même : une commande le fait juste après sa fermeture.</summary>
        public static void DeleteProgramAfterExit(Settings settings)
        {
            // « rmdir » sans /s : le dossier n'est supprimé que s'il est vide
            var command = string.Format(
                "/d /c for /l %i in (1,1,15) do @if exist \"{0}\" (del /f /q \"{0}\" & ping -n 2 127.0.0.1) & rmdir \"{1}\" & rmdir \"{2}\"",
                settings.GetProgramExe(), settings.GetProgramDir(), AppPaths.Data);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            });
        }

        /// <summary>
        /// Copie le contenu seul : File.Copy garderait la marque « téléchargé d'internet », et Windows
        /// pourrait demander une confirmation à chaque démarrage.
        /// </summary>
        private static void CopyProgram(string source, string target)
        {
            if (string.Equals(Path.GetFullPath(source), target, StringComparison.OrdinalIgnoreCase)) return;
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

        private static void CreateShortcut(string path, Settings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = settings.GetProgramExe();
            shortcut.WorkingDirectory = settings.GetProgramDir();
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
