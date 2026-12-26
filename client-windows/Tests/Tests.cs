using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Dictees.Tests
{
    /// <summary>
    /// Essais avec un dossier à la place du dictaphone et le vrai serveur équipé du faux modèle.
    /// Usage : Tests.exe PYTHON RACINE_DU_DEPOT
    /// </summary>
    internal static class Tests
    {
        private static string python, repository, work, url;
        private static int port;
        private static Process server;

        private static int Main(string[] args)
        {
            python = args[0];
            repository = args[1];
            work = Path.Combine(Path.GetTempPath(), "dictees-essai-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            Environment.SetEnvironmentVariable("DICTEES_ESSAI", Path.Combine(work, "journal")); // avant tout usage de AppPaths
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            url = "http://127.0.0.1:" + port;

            var failed = 0;
            try
            {
                StartServer();
                var tests = typeof(Tests).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                    .Where(m => m.Name.StartsWith("Test")).OrderBy(m => m.MetadataToken);
                foreach (var test in tests)
                {
                    try
                    {
                        test.Invoke(null, null);
                        Console.WriteLine("ok      " + test.Name);
                    }
                    catch (TargetInvocationException error)
                    {
                        failed++;
                        Console.WriteLine("ÉCHEC   " + test.Name + "\n" + error.InnerException);
                    }
                }
            }
            finally
            {
                StopServer();
                Directory.Delete(work, true);
            }
            Console.WriteLine(failed == 0 ? "Tout passe." : failed + " échec(s).");
            return failed;
        }

        // --- Outils ---

        private static void StartServer()
        {
            var script = Path.Combine(repository, "tests", "serveur_essai.py");
            server = Process.Start(new ProcessStartInfo(
                python, "\"" + script + "\" " + port + " \"" + Path.Combine(work, "serveur") + "\"") { UseShellExecute = false });
            Until(() => { try { Api().Ping(); return true; } catch (ServerException) { return false; } });
        }

        private static void StopServer()
        {
            if (server == null || server.HasExited) return;
            // L'arborescence : le worker est un processus à part
            using (var kill = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + server.Id)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                kill.WaitForExit();
            server.WaitForExit();
        }

        private static ServerApi Api() { return new ServerApi(url, "essai", "été:2026"); }

        private static void Until(Func<bool> condition, int seconds = 25)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.Elapsed.TotalSeconds > seconds) throw new Exception("Trop long");
                Thread.Sleep(50);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void Same(IEnumerable<string> expected, IEnumerable<string> actual)
        {
            var left = string.Join(" ; ", expected);
            var right = string.Join(" ; ", actual);
            Check(left == right, "attendu : " + left + "\nobtenu  : " + right);
        }

        /// <summary>Un dossier qui joue le rôle du dictaphone.</summary>
        private class Device
        {
            public readonly string Root = Path.Combine(work, "dictaphone-" + Guid.NewGuid().ToString("N"));

            public Device() { Directory.CreateDirectory(Root); }

            public string Add(string path, string content, DateTime start)
            {
                var file = Path.Combine(Root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, content, new UTF8Encoding(false));
                Stamp(file, start);
                return file;
            }

            public static void Stamp(string file, DateTime start)
            {
                var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
                File.SetCreationTimeUtc(file, DateTime.SpecifyKind(start - offset, DateTimeKind.Utc));
                File.SetLastWriteTimeUtc(file, DateTime.SpecifyKind(start.AddMinutes(3) - offset, DateTimeKind.Utc));
            }

            public string Fingerprint()
            {
                return string.Join("\n", Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories)
                    .OrderBy(p => p, StringComparer.Ordinal).Select(p => p + File.GetLastWriteTimeUtc(p).Ticks
                        + (File.Exists(p) ? File.ReadAllText(p) + File.GetAttributes(p) : "")));
            }
        }

        private class Computer
        {
            private readonly string root = Path.Combine(work, "pc-" + Guid.NewGuid().ToString("N"));
            private readonly string name;
            public StateStore Store;
            public Engine Engine;

            public Computer(string name = "PC 1", bool initialized = true)
            {
                this.name = name;
                Open();
                Store.Data.Initialized = initialized;
            }

            public string Documents { get { return Path.Combine(root, "Dictées"); } }
            public string Data { get { return Path.Combine(root, "donnees"); } }

            public void Open()
            {
                var settings = new Settings { ServerUrl = url, User = "essai", ComputerName = name };
                settings.SetPassword("été:2026");
                Store = new StateStore(Data);
                Engine = new Engine(settings, Store, Documents)
                {
                    PollDelay = TimeSpan.FromMilliseconds(100), RetryDelay = TimeSpan.FromMilliseconds(100),
                };
                Engine.Start();
            }

            /// <summary>Comme un redémarrage du PC.</summary>
            public void Reboot()
            {
                Engine.Stop();
                Open();
            }

            public ImportResult Import(Device device, Action<int, int> progress = null)
            {
                return Engine.Import(device.Root, progress ?? ((index, count) => { }));
            }

            public void WaitFinished() { Until(() => Engine.GetProgress().Finished); }

            public string[] Files()
            {
                if (!Directory.Exists(Documents)) return new string[0];
                return Directory.GetFiles(Documents, "*", SearchOption.AllDirectories)
                    .Select(p => p.Substring(Documents.Length + 1)).Where(p => !p.StartsWith(@"Audio\"))
                    .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            }

            /// <summary>Contenu du dossier « Audio » : « nom = texte ».</summary>
            public string[] KeptAudio()
            {
                var folder = Path.Combine(Documents, "Audio");
                if (!Directory.Exists(folder)) return new string[0];
                return Directory.GetFiles(folder).OrderBy(p => p, StringComparer.Ordinal)
                    .Select(p => Path.GetFileName(p) + " = " + File.ReadAllText(p)).ToArray();
            }

            public string Read(string file)
            {
                using (var zip = new ZipArchive(File.OpenRead(Path.Combine(Documents, file))))
                using (var reader = new StreamReader(zip.GetEntry("word/document.xml").Open()))
                    return Regex.Replace(reader.ReadToEnd(), "<[^>]+>", " ");
            }

            public int AudioCount() { return Directory.GetFiles(Store.AudioDir).Length; }
        }

        private static readonly DateTime Christmas = new DateTime(2026, 12, 25, 15, 30, 0);

        private static string GroupName(string[] files) { return files.Single(f => f.StartsWith("Dictées groupées")); }

        // --- Essais ---

        private static void TestFullPlug()
        {
            var device = new Device();
            device.Add(@"B\20261225002.MP3", "complet deux", Christmas.AddMinutes(10));
            device.Add(@"A\20261225001.MP3", "complet un", Christmas);
            device.Add(@"A\sous dossier\note.wav", "complet trois", Christmas.AddHours(1));
            device.Add(@"MUSIC\chanson.mp3", "chanson", Christmas);
            device.Add("MUSIC.LIB", "systeme", Christmas);
            var before = device.Fingerprint();
            var pc = new Computer();
            Check(pc.Import(device).Copied == 3, "trois enregistrements attendus");
            pc.WaitFinished();

            var files = pc.Files();
            Same(new[] { "Dictée 2026-12-25 à 15h30.docx", "Dictée 2026-12-25 à 15h40.docx", "Dictée 2026-12-25 à 16h30.docx" },
                files.Where(f => !f.StartsWith("Dictées")));
            Check(pc.Read(files[0]).Contains("complet un"), "mauvais texte");
            var group = pc.Read(GroupName(files));
            Check(group.IndexOf("complet un") > 0 && group.IndexOf("complet un") < group.IndexOf("complet deux")
                && group.IndexOf("complet deux") < group.IndexOf("complet trois"), "document groupé dans le désordre");
            Check(before == device.Fingerprint(), "le dictaphone a été modifié");
            Check(pc.AudioCount() == 0, "les copies de travail doivent être supprimées");
            var audio = new[]
            {
                "Dictée 2026-12-25 à 15h30.mp3 = complet un", "Dictée 2026-12-25 à 15h40.mp3 = complet deux",
                "Dictée 2026-12-25 à 16h30.wav = complet trois",
            };
            Same(audio, pc.KeptAudio());

            pc.Reboot();
            Check(pc.Import(device).Copied == 0, "rien de nouveau attendu");
            Same(files, pc.Files());
            Same(audio, pc.KeptAudio());
        }

        private static void TestAudioFolderProblemDoesNotBlockDocuments()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "dossier audio", Christmas);
            var pc = new Computer();
            Directory.CreateDirectory(pc.Documents);
            File.WriteAllText(Path.Combine(pc.Documents, "Audio"), "un fichier à la place du dossier");
            pc.Import(device);
            pc.WaitFinished();
            Check(pc.Files().Contains("Dictée 2026-12-25 à 15h30.docx"), "le document doit arriver quand même");
        }

        private static void TestNeverOverwrites()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "ecrase un", Christmas);
            device.Add(@"A\2.mp3", "ecrase deux", Christmas.AddSeconds(20));
            var pc = new Computer();
            Directory.CreateDirectory(pc.Documents);
            var corrected = Path.Combine(pc.Documents, "Dictée 2026-12-25 à 15h30.docx");
            File.WriteAllText(corrected, "corrigé à la main");
            pc.Import(device);
            pc.WaitFinished();
            Check(File.ReadAllText(corrected) == "corrigé à la main", "document corrigé écrasé !");
            Check(pc.Read("Dictée 2026-12-25 à 15h30 (2).docx").Contains("ecrase un"), "(2) attendu");
            Check(pc.Read("Dictée 2026-12-25 à 15h30 (3).docx").Contains("ecrase deux"), "(3) attendu");
            Same(new[] { "Dictée 2026-12-25 à 15h30 (2).mp3 = ecrase un", "Dictée 2026-12-25 à 15h30 (3).mp3 = ecrase deux" },
                pc.KeptAudio());
        }

        private static void TestTwoComputers()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "partage un", Christmas);
            var first = new Computer("PC 1");
            var second = new Computer("PC 2");
            first.Import(device);
            first.WaitFinished();
            Same(new[] { "Dictée 2026-12-25 à 15h30.docx" }, first.Files());

            device.Add(@"A\2.mp3", "partage deux", Christmas.AddHours(1));
            second.Import(device);
            second.WaitFinished();
            Same(new[] { @"Dictée 2026-12-25 à 16h30.docx", @"Déjà sur l'autre PC\Dictée 2026-12-25 à 15h30.docx" }
                .OrderBy(f => f, StringComparer.Ordinal), second.Files());
        }

        private static void TestServerDownThenReboot()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "coupure un", Christmas);
            device.Add(@"A\2.mp3", "coupure deux", Christmas.AddHours(1));
            StopServer();
            var pc = new Computer();
            Check(pc.Import(device).Copied == 2, "la copie ne dépend pas du serveur");
            Until(() => pc.Engine.GetProgress().Problem != null);
            Directory.Delete(device.Root, true); // dictaphone débranché
            pc.Reboot();
            Until(() => pc.Engine.GetProgress().Problem != null);
            Check(pc.Files().Length == 0, "aucun document attendu");
            StartServer();
            pc.WaitFinished();
            Check(pc.Files().Length == 3, "deux documents et le groupé attendus");
            Check(pc.Engine.GetProgress().Problem == null, "le problème doit être levé");
        }

        private static void TestServerRestartDuringTranscription()
        {
            var device = new Device();
            for (var i = 0; i < 3; i++) device.Add(@"A\" + i + ".mp3", "lent redemarrage " + i, Christmas.AddHours(i));
            var pc = new Computer();
            pc.Import(device);
            Until(() => pc.Engine.GetProgress().Delivered == 1);
            StopServer();
            StartServer();
            pc.WaitFinished();
            Check(pc.Files().Length == 4, "trois documents et le groupé, sans doublon : " + string.Join(" ; ", pc.Files()));
        }

        private static void TestUnpluggedDuringCopy()
        {
            var device = new Device();
            for (var i = 0; i < 3; i++) device.Add(@"A\" + i + ".mp3", "debranche " + i, Christmas.AddHours(i));
            var pc = new Computer();
            var away = device.Root + "-parti";
            var result = pc.Import(device, (index, count) => { if (index == 2) Directory.Move(device.Root, away); });
            Check(result.Unplugged && result.Copied == 1, "débranchement non détecté");
            pc.WaitFinished();
            Same(new[] { "Dictée 2026-12-25 à 15h30.docx" }, pc.Files());
            Check(pc.AudioCount() == 0, "aucun fichier partiel attendu");

            Directory.Move(away, device.Root);
            Check(pc.Import(device).Copied == 2, "la suite doit être copiée");
            pc.WaitFinished();
            Check(pc.Files().Length == 4, "trois documents et un groupé attendus");
        }

        private static void TestLockedFileDoesNotBlockOthers()
        {
            var device = new Device();
            var locked = device.Add(@"A\1.mp3", "verrou un", Christmas);
            device.Add(@"A\2.mp3", "verrou deux", Christmas.AddHours(1));
            var pc = new Computer();
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = pc.Import(device);
                Check(result.Copied == 1 && result.Unreadable == 1 && !result.Unplugged, "un copié, un illisible attendus");
            }
            Check(pc.Import(device).Copied == 1, "le fichier illisible doit être repris au branchement suivant");
            pc.WaitFinished();
        }

        private static void TestFailureThenRetry()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "illisible essai", Christmas);
            device.Add(@"A\2.mp3", "echec bon un", Christmas.AddHours(1));
            var pc = new Computer();
            pc.Import(device);
            pc.WaitFinished();
            var files = pc.Files();
            Check(files.Length == 2, "le bon document et le groupé attendus");
            Check(pc.Read(GroupName(files)).Contains("pas pu"), "l'échec doit être signalé dans le groupé");
            Check(pc.Engine.GetProgress().Failed == 1 && pc.AudioCount() == 1, "l'audio en échec doit être gardé");
            var audio = new[] { "Dictée 2026-12-25 à 15h30.mp3 = illisible essai", "Dictée 2026-12-25 à 16h30.mp3 = echec bon un" };
            Same(audio, pc.KeptAudio());

            pc.Reboot();
            Check(pc.Engine.FailedCount() == 1, "l'échec doit survivre au redémarrage");
            pc.Engine.RetryFailed();
            Check(!pc.Engine.GetProgress().Finished, "un nouvel essai est attendu");
            pc.WaitFinished();
            Check(pc.Engine.FailedCount() == 1 && pc.Files().Length == 2, "même échec, sans nouveau document");
            Same(audio, pc.KeptAudio());
        }

        private static void TestFirstPlug()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "ancien", Christmas.AddDays(-30));
            var pc = new Computer(initialized: false);
            Engine.Initialize(pc.Store, device.Root, false);
            Check(pc.Import(device).Copied == 0, "les anciens enregistrements doivent être ignorés");
            device.Add(@"A\2.mp3", "premier nouveau", Christmas);
            Check(pc.Import(device).Copied == 1, "le nouveau doit être traité");
            pc.WaitFinished();

            var all = new Computer(initialized: false);
            Engine.Initialize(all.Store, device.Root, true);
            Check(all.Import(device).Copied == 2, "l'option doit tout traiter");
            all.WaitFinished();
        }

        private static void TestLostState()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "perdu ancien", DateTime.Now.AddDays(-30));
            device.Add(@"A\2.mp3", "perdu recent", DateTime.Now.AddDays(-1));
            var pc = new Computer(initialized: false);
            Check(pc.Import(device).Copied == 1, "seul l'enregistrement récent est attendu");
            pc.WaitFinished();

            // Fichier abîmé par une coupure de courant : la copie de secours prend le relais
            pc.Engine.Stop();
            File.WriteAllText(Path.Combine(pc.Data, "etat.json"), "\0\0\0");
            pc.Open();
            Check(pc.Store.Data.Initialized, "copie de secours non lue");
            Check(pc.Import(device).Copied == 0, "rien ne doit être retraité");
        }

        private static void TestTimeChange()
        {
            var device = new Device();
            var file = device.Add(@"A\1.mp3", "heure", Christmas);
            var pc = new Computer();
            pc.Import(device);
            pc.WaitFinished();
            Device.Stamp(file, Christmas.AddHours(1));
            Check(pc.Import(device).Copied == 0, "un changement d'heure ne doit rien relancer");
            Check(pc.Store.Data.Seen.Count == 1, "le fichier doit être reconnu sans être recopié");
            // Même nom réutilisé par le dictaphone pour une autre dictée
            device.Add(@"A\1.mp3", "heure, autre dictée", Christmas.AddHours(2));
            Check(pc.Import(device).Copied == 1, "une nouvelle dictée du même nom doit être traitée");
            pc.WaitFinished();
        }

        private static void TestBigUploadStaysOutOfMemory()
        {
            var device = new Device();
            var file = device.Add(@"A\1.mp3", "gros ", Christmas);
            using (var stream = new FileStream(file, FileMode.Append))
            {
                var block = Enumerable.Repeat((byte)'x', 1024 * 1024).ToArray();
                for (var i = 0; i < 300; i++) stream.Write(block, 0, block.Length);
            }
            Device.Stamp(file, Christmas);
            var pc = new Computer();
            pc.Import(device);
            long peak = 0;
            Until(() =>
            {
                using (var me = Process.GetCurrentProcess()) peak = Math.Max(peak, me.PrivateMemorySize64);
                return pc.Engine.GetProgress().Finished;
            }, 60);
            Check(peak < 200L * 1024 * 1024, "mémoire : " + peak / 1024 / 1024 + " Mo");
        }

        private static void TestConnectionMessages()
        {
            Action<Action, string> fails = (action, expected) =>
            {
                try { action(); }
                catch (ServerException error)
                {
                    Check(error.Message.Contains(expected), "message inattendu : " + error.Message);
                    return;
                }
                throw new Exception("erreur attendue : " + expected);
            };
            fails(() => new ServerApi(url, "essai", "faux").Ping(), "mot de passe incorrect");
            fails(() => new ServerApi(url + "/ailleurs", "essai", "faux").Ping(), "n'a pas l'API");
            fails(() => new ServerApi("http://127.0.0.1:1", "a", "b").Ping(), "ne répond pas");
            fails(() => new ServerApi("site-inexistant.invalid", "a", "b").Ping(), "Site introuvable");
            fails(() => new ServerApi("http://exemple.fr", "a", "b"), "https://");
            fails(() => new ServerApi("", "a", "b"), "valide");
        }

        private static void TestInstallThenUninstall()
        {
            // Dossiers d'essai : la vraie installation du PC n'est pas concernée
            Check(AppPaths.IsTest && Installer.InstanceName.EndsWith("-essai"), "essai non isolé");
            InstallThenUninstall(new Settings());
            InstallThenUninstall(new Settings
            {
                ProgramDir = Path.Combine(work, "programmes à moi & co", "Dictees"),
                DocumentsDir = Path.Combine(work, "mes textes"),
            });
            Check(Directory.Exists(Path.Combine(work, "programmes à moi & co")), "seul le dossier du programme doit partir");
        }

        private static void InstallThenUninstall(Settings settings)
        {
            Installer.Install(settings);
            Installer.Install(settings); // mise à jour
            Check(File.Exists(settings.GetProgramExe()), "programme absent");
            Same(new[] { "Dictées.lnk", "Dictées.lnk" }, Directory.GetFiles(AppPaths.Startup)
                .Concat(Directory.GetFiles(AppPaths.StartMenu)).Select(Path.GetFileName));
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Installer.RegistryKey))
                Check(((string)key.GetValue("UninstallString")).Contains(settings.GetProgramExe()), "désinstallation non déclarée");

            // Une dictée en attente et un document déjà reçu
            var store = new StateStore(AppPaths.Data);
            var item = new Item { Digest = "abc", Date = "2026-12-25T15:30:00", Audio = "abc.mp3" };
            File.WriteAllText(store.AudioPath(item), "en attente");
            store.Data.Plugs.Add(new Plug { Id = "x", Date = item.Date, Items = new List<Item> { item } });
            store.Save();
            store.Save(); // crée aussi la copie de secours
            settings.Save();
            var document = Path.Combine(settings.GetDocumentsDir(), "corrigé.docx");
            File.WriteAllText(document, "corrigé");
            Check(Installer.PendingCount() == 1, "une dictée en attente attendue");

            Installer.Uninstall(settings);
            Installer.DeleteProgramAfterExit(settings);
            Until(() => !Directory.Exists(AppPaths.Data) && !Directory.Exists(settings.GetProgramDir()));
            Check(Directory.GetFiles(AppPaths.Startup).Length + Directory.GetFiles(AppPaths.StartMenu).Length == 0,
                "raccourcis restants");
            Check(Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Installer.RegistryKey) == null, "clé restante");
            Check(File.ReadAllText(document) == "corrigé", "les documents doivent être conservés");
            Check(File.ReadAllText(Path.Combine(settings.GetDocumentsDir(), "Audio", "Dictée 2026-12-25 à 15h30.mp3")) == "en attente",
                "l'audio en attente doit être mis à l'abri");
        }

        private static void TestFolderChoice()
        {
            Action<Action, string> fails = (action, expected) =>
            {
                try { action(); }
                catch (ArgumentException error)
                {
                    Check(error.Message.Contains(expected), "message inattendu : " + error.Message);
                    return;
                }
                throw new Exception("refus attendu : " + expected);
            };
            var program = Path.Combine(work, "Dictees");
            Check(Folders.ForProgram(work + @"\") == program, "le programme doit avoir son propre dossier");
            Check(Folders.ForProgram(program) == program, "pas de dossier en double");
            Check(Folders.ForDocuments(work, program) == work, "dossier des dictées accepté");
            fails(() => Folders.ForDocuments(Path.Combine(program, "textes"), program), "en dehors");
            fails(() => Folders.ForDocuments(AppPaths.Data, program), "en dehors");
            fails(() => Folders.ForDocuments("", program), "pas valide");
            fails(() => Folders.ForDocuments("Dictées", program), "pas valide");
            fails(() => Folders.ForProgram("C:"), "pas valide");
            fails(() => Folders.ForProgram(@"C:\100%"), "%");

            // Interdiction explicite : elle vaut aussi pour un administrateur, comme sur GitHub Actions
            var forbidden = Directory.CreateDirectory(Path.Combine(work, "interdit"));
            var rule = new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User, FileSystemRights.CreateFiles, AccessControlType.Deny);
            var access = forbidden.GetAccessControl();
            access.AddAccessRule(rule);
            forbidden.SetAccessControl(access);
            fails(() => Folders.EnsureWritable(forbidden.FullName), "refuse");
            access.RemoveAccessRule(rule);
            forbidden.SetAccessControl(access);
            Folders.EnsureWritable(forbidden.FullName);
            Check(forbidden.GetFileSystemInfos().Length == 0, "le fichier de vérification doit disparaître");

            foreach (var volume in Volume.All())
                fails(() => Folders.ForDocuments(volume.Root + "textes", program), "dictaphone");

            Check(new Settings { DocumentsDir = @"C:\Textes" }.DescribeDocuments() == "« Textes »", "nom du dossier");
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            Check(new Settings { DocumentsDir = Path.Combine(desktop, "Dictées") }.DescribeDocuments()
                == "« Dictées » du Bureau", "nom du dossier sur le Bureau");
        }

        private static void TestDocumentsFolderUnavailable()
        {
            var device = new Device();
            device.Add(@"A\1.mp3", "dossier absent", Christmas);
            var pc = new Computer();
            Directory.CreateDirectory(Path.GetDirectoryName(pc.Documents));
            File.WriteAllText(pc.Documents, "un fichier à la place du dossier");
            pc.Import(device);
            Until(() => pc.Engine.GetProgress().Problem != null);
            Check(pc.Engine.GetProgress().LocalProblem, "le site n'est pas en cause");
            File.Delete(pc.Documents);
            pc.WaitFinished();
            Check(pc.Files().Length == 1, "le document doit arriver ensuite");
        }

        private static void TestRecognizesRecorder()
        {
            var settings = new Settings { VolumeSerial = "0000ABCD", VolumeLabel = "KODAKVRC350" };
            Check(new Volume { Serial = "0000ABCD", Label = "" }.Matches(settings), "même numéro");
            Check(new Volume { Serial = "1", Label = "KodakVRC350" }.Matches(settings), "formaté, même nom");
            Check(!new Volume { Serial = "1", Label = "VACANCES" }.Matches(settings), "autre clé USB");
            settings.VolumeLabel = "NO NAME";
            Check(!new Volume { Serial = "1", Label = "NO NAME" }.Matches(settings), "nom trop courant");
        }
    }
}
