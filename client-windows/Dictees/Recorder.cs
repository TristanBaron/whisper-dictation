using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Dictees
{
    internal class Volume
    {
        public string Root { get; set; }
        public string Label { get; set; }
        public string Serial { get; set; }

        // Noms trop courants pour reconnaître un appareil
        private static readonly string[] CommonLabels = { "", "NO NAME", "USB", "USB DISK", "USB DRIVE" };

        public bool Matches(Settings settings)
        {
            if (Serial == settings.VolumeSerial) return true;
            // Un formatage change le numéro de série, mais pas forcément le nom
            return !CommonLabels.Contains((Label ?? "").Trim().ToUpperInvariant())
                && string.Equals(Label, settings.VolumeLabel, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsRemovable(string root) { return GetDriveType(root) == DriveRemovable; }

        /// <summary>Renvoie null si le lecteur n'est pas un support amovible prêt à être lu.</summary>
        public static Volume Read(string root)
        {
            if (!IsRemovable(root)) return null;
            var label = new StringBuilder(261);
            uint serial, length, flags;
            if (!GetVolumeInformation(root, label, label.Capacity, out serial, out length, out flags, null, 0))
                return null;
            return new Volume { Root = root, Label = label.ToString(), Serial = serial.ToString("X8") };
        }

        public static List<Volume> All()
        {
            return Environment.GetLogicalDrives().Select(Read).Where(v => v != null).ToList();
        }

        private const uint DriveRemovable = 2;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetDriveType(string root);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumeInformation(
            string root, StringBuilder label, int labelSize, out uint serial, out uint maxComponentLength,
            out uint flags, StringBuilder fileSystem, int fileSystemSize);
    }

    /// <summary>Un fichier audio du dictaphone.</summary>
    internal class AudioFile
    {
        public string FullPath { get; set; }
        public string RelativePath { get; set; }
        public long Length { get; set; }
        /// <summary>Début de la dictée, à l'heure du dictaphone.</summary>
        public DateTime Start { get; set; }
        public DateTime Modified { get; set; }

        public string Key { get { return KeyAt(Modified); } }

        private string KeyAt(DateTime modified)
        {
            return RelativePath.ToUpperInvariant() + "|" + Length + "|" + modified.ToString("s");
        }

        /// <summary>Tolère une heure d'écart : un changement d'heure ne doit pas tout faire retranscrire.</summary>
        public bool IsIn(ICollection<string> seen)
        {
            return seen.Contains(Key)
                || seen.Contains(KeyAt(Modified.AddHours(1)))
                || seen.Contains(KeyAt(Modified.AddHours(-1)));
        }
    }

    /// <summary>Lecture du dictaphone. Rien n'y est jamais écrit.</summary>
    internal static class Recorder
    {
        private static readonly string[] Extensions = { ".mp3", ".wav" };
        // Nom donné par le dictaphone : date puis numéro du jour (20261225001)
        private static readonly Regex RecordingName = new Regex(@"^\d{11}$");

        /// <summary>Tous les enregistrements, du plus ancien au plus récent.</summary>
        public static List<AudioFile> Scan(string root)
        {
            var found = new List<AudioFile>();
            Scan(new DirectoryInfo(root), "", found);
            return found.OrderBy(f => f.Start).ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void Scan(DirectoryInfo folder, string prefix, List<AudioFile> found)
        {
            foreach (var file in folder.GetFiles())
            {
                if (!Extensions.Contains(file.Extension.ToLowerInvariant()) || file.Length == 0) continue;
                var relative = prefix + file.Name;
                // Le dossier MUSIC sert à écouter de la musique
                if (relative.StartsWith(@"MUSIC\", StringComparison.OrdinalIgnoreCase)
                    && !RecordingName.IsMatch(Path.GetFileNameWithoutExtension(file.Name))) continue;

                var created = DeviceTime(file.CreationTimeUtc);
                var modified = DeviceTime(file.LastWriteTimeUtc);
                found.Add(new AudioFile
                {
                    FullPath = file.FullName,
                    RelativePath = relative,
                    Length = file.Length,
                    Modified = modified,
                    // Création = début de la dictée, modification = fin
                    Start = created.Year >= 2000 && created <= modified ? created : modified,
                });
            }
            foreach (var child in folder.GetDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (child.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) continue;
                if (child.Name.StartsWith("$")) continue;
                Scan(child, prefix + child.Name + @"\", found);
            }
        }

        /// <summary>
        /// Heure affichée par le dictaphone. En FAT32, Windows convertit avec le décalage horaire du jour,
        /// été comme hiver : ToLocalTime() donnerait une heure de trop pour une dictée faite avant le
        /// changement d'heure.
        /// </summary>
        internal static DateTime DeviceTime(DateTime utc)
        {
            var time = utc + TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
            return new DateTime(time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second);
        }
    }
}
