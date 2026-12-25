using System;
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
