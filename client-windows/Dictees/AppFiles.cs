using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Dictees
{
    /// <summary>Emplacements des fichiers du programme.</summary>
    internal static class AppPaths
    {
        // Pour les essais du développeur : tout ranger dans un dossier à part
        private static readonly string TestRoot = Environment.GetEnvironmentVariable("DICTEES_ESSAI");

        public static readonly string Data = string.IsNullOrEmpty(TestRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dictees")
            : Path.Combine(TestRoot, "donnees");

        /// <summary>Proposé à l'installation, modifiable ensuite dans les réglages.</summary>
        public static readonly string DefaultDocuments = string.IsNullOrEmpty(TestRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Dictées")
            : Path.Combine(TestRoot, "Dictées");

        /// <summary>Dossier des programmes lancés avec Windows.</summary>
        public static readonly string Startup = string.IsNullOrEmpty(TestRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Startup) : Path.Combine(TestRoot, "demarrage");

        public static readonly string StartMenu = string.IsNullOrEmpty(TestRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Programs) : Path.Combine(TestRoot, "menu");

        public static bool IsTest { get { return !string.IsNullOrEmpty(TestRoot); } }
        public static string State { get { return Path.Combine(Data, "etat.json"); } }
        public static string Audio { get { return Path.Combine(Data, "audio"); } }
        public static string Settings { get { return Path.Combine(Data, "reglages.json"); } }
        public static string Journal { get { return Path.Combine(Data, "journal.txt"); } }
    }

    /// <summary>Fichiers JSON résistants à une coupure de courant pendant l'écriture.</summary>
    internal static class JsonFile
    {
        private static JavaScriptSerializer NewSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        }

        public static string ToJson(object value) { return NewSerializer().Serialize(value); }

        public static T Parse<T>(string json) { return NewSerializer().Deserialize<T>(json); }

        public static void Save(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + ".tmp";
            var bytes = Encoding.UTF8.GetBytes(ToJson(value));
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write))
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak", true);
            else File.Move(temporary, path);
        }

        /// <summary>Lit le fichier, ou sa copie de secours s'il est abîmé. Renvoie null si aucun n'est lisible.</summary>
        public static T Load<T>(string path) where T : class
        {
            foreach (var candidate in new[] { path, path + ".bak" })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    var value = Parse<T>(File.ReadAllText(candidate, Encoding.UTF8));
                    if (value != null) return value;
                }
                catch (Exception error)
                {
                    if (error is IOException || error is UnauthorizedAccessException) throw;
                    Log.Write("Fichier illisible : " + Path.GetFileName(candidate) + " (" + error.Message + ")");
                }
            }
            return null;
        }
    }

    /// <summary>Journal pour le développeur. Ne jamais y écrire le texte des dictées.</summary>
    internal static class Log
    {
        private const long MaxSize = 1024 * 1024;
        private static readonly object Gate = new object();

        public static void Write(string message)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(AppPaths.Data);
                    var file = new FileInfo(AppPaths.Journal);
                    if (file.Exists && file.Length > MaxSize)
                    {
                        File.Delete(AppPaths.Journal + ".ancien");
                        File.Move(AppPaths.Journal, AppPaths.Journal + ".ancien");
                    }
                    File.AppendAllText(
                        AppPaths.Journal,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine,
                        Encoding.UTF8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
