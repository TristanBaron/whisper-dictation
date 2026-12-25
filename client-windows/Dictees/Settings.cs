using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Dictees
{
    internal class Settings
    {
        public string ServerUrl { get; set; }
        public string User { get; set; }
        /// <summary>Protégé par DPAPI : lisible seulement par ce compte Windows, sur ce PC.</summary>
        public string ProtectedPassword { get; set; }
        public string ComputerName { get; set; }
        public string VolumeSerial { get; set; }
        public string VolumeLabel { get; set; }
        /// <summary>Dossier de Dictees.exe. Vide : à côté des données, l'emplacement par défaut.</summary>
        public string ProgramDir { get; set; }
        /// <summary>Dossier où arrivent les documents. Vide : « Dictées » sur le Bureau.</summary>
        public string DocumentsDir { get; set; }

        public string GetProgramDir() { return string.IsNullOrEmpty(ProgramDir) ? AppPaths.Data : ProgramDir; }

        public string GetProgramExe() { return Path.Combine(GetProgramDir(), "Dictees.exe"); }

        public string GetDocumentsDir()
        {
            return string.IsNullOrEmpty(DocumentsDir) ? AppPaths.DefaultDocuments : DocumentsDir;
        }

        /// <summary>« Dictées » du Bureau, ou seulement le nom du dossier s'il est ailleurs.</summary>
        public string DescribeDocuments()
        {
            var folder = new DirectoryInfo(GetDocumentsDir());
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var onDesktop = folder.Parent != null
                && string.Equals(folder.Parent.FullName, desktop, StringComparison.OrdinalIgnoreCase);
            return "« " + folder.Name + " »" + (onDesktop ? " du Bureau" : "");
        }

        public static Settings Load() { return JsonFile.Load<Settings>(AppPaths.Settings); }

        public void Save() { JsonFile.Save(AppPaths.Settings, this); }

        public void SetPassword(string password)
        {
            var bytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser);
            ProtectedPassword = Convert.ToBase64String(bytes);
        }

        public string GetPassword()
        {
            if (string.IsNullOrEmpty(ProtectedPassword)) return "";
            try
            {
                var bytes = ProtectedData.Unprotect(
                    Convert.FromBase64String(ProtectedPassword), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (CryptographicException)
            {
                Log.Write("Mot de passe illisible : il faut le saisir de nouveau dans les réglages.");
                return "";
            }
        }
    }
}
