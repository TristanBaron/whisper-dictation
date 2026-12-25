using System;
using System.IO;

namespace Dictees
{
    /// <summary>Vérification des dossiers choisis à l'installation.</summary>
    internal static class Folders
    {
        private const string ProgramFolder = "Dictees";

        /// <summary>Range toujours le programme dans son propre dossier, pour pouvoir le supprimer sans risque.</summary>
        public static string ForProgram(string text)
        {
            var folder = Check(text, "Le dossier d'installation");
            // La commande de désinstallation interpréterait ce caractère
            if (folder.Contains("%")) throw new ArgumentException("Le dossier d'installation ne peut pas contenir « % ».");
            return string.Equals(Path.GetFileName(folder), ProgramFolder, StringComparison.OrdinalIgnoreCase)
                ? folder : Path.Combine(folder, ProgramFolder);
        }

        public static string ForDocuments(string text, string programDir)
        {
            var folder = Check(text, "Le dossier des dictées");
            if (IsInside(folder, programDir) || IsInside(folder, AppPaths.Data))
                throw new ArgumentException("Le dossier des dictées doit être en dehors du dossier du programme.");
            return folder;
        }

        private static string Check(string text, string name)
        {
            text = (text ?? "").Trim().Trim('"');
            string folder;
            try
            {
                if (!Path.IsPathRooted(text) || Path.GetPathRoot(text).Length < 3) throw new ArgumentException();
                folder = Path.GetFullPath(text);
            }
            catch (Exception) { throw new ArgumentException(name + " n'est pas valide."); }
            if (folder.Length > Path.GetPathRoot(folder).Length) folder = folder.TrimEnd('\\');
            // Jamais rien écrire sur le dictaphone
            if (Volume.IsRemovable(Path.GetPathRoot(folder)))
                throw new ArgumentException(name + " ne peut pas être sur le dictaphone ou une clé USB.");
            return folder;
        }

        /// <summary>Crée le dossier et vérifie qu'on peut y écrire sans droits administrateur.</summary>
        public static void EnsureWritable(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, "essai-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            }
            catch (UnauthorizedAccessException)
            {
                throw new ArgumentException("Windows refuse d'écrire dans ce dossier, choisissez-en un autre : " + folder);
            }
            catch (IOException error)
            {
                throw new ArgumentException("Dossier inutilisable (" + folder + ") : " + error.Message);
            }
        }

        private static bool IsInside(string folder, string parent)
        {
            return (folder + "\\").StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }
}
