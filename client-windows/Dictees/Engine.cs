using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace Dictees
{
    internal class ImportResult
    {
        public int Copied { get; set; }
        public int Unreadable { get; set; }
        public bool Unplugged { get; set; }
        public bool DiskFull { get; set; }
    }

    /// <summary>Avancement affiché à l'écran.</summary>
    internal class Progress
    {
        public int Total { get; set; }
        public int Delivered { get; set; }
        public int Failed { get; set; }
        public bool Finished { get; set; }
        public string Problem { get; set; }
        /// <summary>Vrai si le problème vient de ce PC (dossier inaccessible, disque plein), et non du site.</summary>
        public bool LocalProblem { get; set; }
    }

    /// <summary>Copie depuis le dictaphone, puis envoi et réception des documents en arrière-plan.</summary>
    internal class Engine
    {
        public const string OtherComputerFolder = "Déjà sur l'autre PC";
        public const string AudioFolder = "Audio";

        private readonly StateStore store;
        private volatile string documentsDir;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly HashSet<string> declared = new HashSet<string>();
        private readonly List<Plug> shown; // branchements comptés dans l'avancement
        private volatile Settings settings;
        private volatile bool stopping;
        private string problem;
        private bool localProblem;
        private Thread thread;

        internal TimeSpan PollDelay = TimeSpan.FromSeconds(5);
        internal TimeSpan RetryDelay = TimeSpan.FromSeconds(15);
        internal static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

        /// <summary>Appelé depuis le fil d'arrière-plan à chaque avancée.</summary>
        public event Action<Progress> Changed;

        public Engine(Settings settings, StateStore store, string documentsDir)
        {
            this.settings = settings;
            this.store = store;
            this.documentsDir = documentsDir;
            shown = store.Data.Plugs.Where(p => !p.IsFinished()).ToList();
        }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "Envoi" };
            thread.Start();
        }

        public void Stop()
        {
            stopping = true;
            wake.Set();
            // Un envoi en cours est abandonné : l'état est sur le disque, il reprendra au prochain démarrage
            if (thread != null) thread.Join(2000);
        }

        public void UseSettings(Settings value)
        {
            settings = value;
            documentsDir = value.GetDocumentsDir();
            lock (store) declared.Clear();
            wake.Set();
        }

        public void TryNow() { wake.Set(); }

        // --- Copie depuis le dictaphone ---

        /// <summary>À l'installation : considère comme déjà traités les enregistrements présents.</summary>
        public static void Initialize(StateStore store, string root, bool processExisting)
        {
            lock (store)
            {
                if (store.Data.Initialized) return;
                if (!processExisting) store.Data.Seen.AddRange(Recorder.Scan(root).Select(f => f.Key));
                store.Data.Initialized = true;
                store.Save();
            }
        }

        public ImportResult Import(string root, Action<int, int> progress)
        {
            var result = new ImportResult();
            List<AudioFile> files;
            try { files = Recorder.Scan(root); }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                Log.Write("Lecture du dictaphone impossible : " + error.Message);
                result.Unplugged = !Directory.Exists(root);
                result.Unreadable = result.Unplugged ? 0 : 1;
                return result;
            }

            var plug = new Plug
            {
                Id = Guid.NewGuid().ToString(),
                Date = DateTime.Now.ToString("s"),
                Items = new List<Item>(),
            };
            lock (store)
            {
                if (!store.Data.Initialized)
                {
                    // État perdu : ni tout retranscrire, ni ignorer une dictée récente
                    var limit = DateTime.Now.AddDays(-7);
                    store.Data.Seen.AddRange(files.Where(f => f.Modified < limit).Select(f => f.Key));
                    store.Data.Initialized = true;
                    store.Save();
                    Log.Write("État absent : seuls les enregistrements des 7 derniers jours sont traités.");
                }
                files = files.Where(f => !f.IsIn(store.Data.Seen)).ToList();
            }

            using (KeepAwake())
            {
                for (var index = 0; index < files.Count && !stopping; index++)
                {
                    progress(index + 1, files.Count);
                    try
                    {
                        if (ImportFile(files[index], plug)) result.Copied++;
                    }
                    catch (Exception error)
                    {
                        if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                        Log.Write("Copie impossible (" + files[index].RelativePath + ") : " + error.Message);
                        result.Unplugged = !Directory.Exists(root);
                        result.DiskFull = (error.HResult & 0xFFFF) == 0x70;
                        if (result.Unplugged || result.DiskFull) break;
                        result.Unreadable++;
                    }
                }
            }

            lock (store)
            {
                plug.Ready = true;
                if (plug.Items.Count > 0) store.Save();
            }
            Log.Write(string.Format("Branchement : {0} copié(s), {1} illisible(s){2}{3}", result.Copied,
                result.Unreadable, result.Unplugged ? ", débranché trop tôt" : "", result.DiskFull ? ", disque plein" : ""));
            if (result.Copied > 0)
            {
                Notify();
                wake.Set();
            }
            return result;
        }

        private bool ImportFile(AudioFile file, Plug plug)
        {
            var partial = Path.Combine(store.AudioDir, Guid.NewGuid().ToString("N") + ".part");
            try
            {
                var digest = CopyWithDigest(file, partial);
                lock (store)
                {
                    var isNew = !store.Data.Digests.Contains(digest);
                    if (isNew)
                    {
                        var item = new Item
                        {
                            Digest = digest,
                            Date = file.Start.ToString("s"),
                            Audio = digest + Path.GetExtension(file.FullPath).ToLowerInvariant(),
                        };
                        File.Delete(store.AudioPath(item));
                        File.Move(partial, store.AudioPath(item));
                        if (plug.Items.Count == 0)
                        {
                            if (shown.All(p => p.IsFinished())) shown.Clear();
                            shown.Add(plug);
                            store.Data.Plugs.Add(plug);
                        }
                        plug.Items.Add(item);
                        store.Data.Digests.Add(digest);
                    }
                    store.Data.Seen.Add(file.Key);
                    store.Save();
                    return isNew;
                }
            }
            finally
            {
                if (File.Exists(partial)) StateStore.TryDelete(partial);
            }
        }

        private static string CopyWithDigest(AudioFile file, string target)
        {
            using (var sha256 = new SHA256CryptoServiceProvider())
            using (var source = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = new byte[256 * 1024];
                long total = 0;
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha256.TransformBlock(buffer, 0, read, null, 0);
                    copy.Write(buffer, 0, read);
                    total += read;
                }
                sha256.TransformFinalBlock(buffer, 0, 0);
                if (total != file.Length) throw new IOException("copie incomplète");
                copy.Flush(true);
                return BitConverter.ToString(sha256.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        // --- Envoi et réception ---

        private void Run()
        {
            var failures = 0;
            while (!stopping)
            {
                List<Plug> pending;
                lock (store) pending = store.Data.Plugs.Where(p => p.Ready && !p.IsFinished()).ToList();
                var progressed = false;
                string trouble = null;
                var local = false;

                foreach (var plug in pending)
                {
                    if (stopping) return;
                    try { progressed |= Advance(plug); }
                    catch (ServerException error)
                    {
                        trouble = error.Message;
                        local = false;
                    }
                    catch (Exception error)
                    {
                        // Disque plein, dossier inaccessible... : on réessaiera, rien n'est perdu
                        trouble = "Impossible d'enregistrer les documents : " + error.Message;
                        local = true;
                    }
                }

                if (trouble != null && trouble != problem) Log.Write("En attente : " + trouble);
                if (trouble != problem)
                {
                    problem = trouble;
                    localProblem = local;
                    Notify();
                }
                if (progressed || trouble == null) failures = 0;

                if (pending.Count == 0) wake.WaitOne();
                else if (trouble != null)
                {
                    var delay = TimeSpan.FromTicks(RetryDelay.Ticks << Math.Min(failures++, 8));
                    wake.WaitOne(delay < MaxRetryDelay ? delay : MaxRetryDelay);
                }
                else if (!progressed) wake.WaitOne(PollDelay);
            }
        }

        /// <summary>Fait avancer un branchement : documents prêts, puis un envoi. Vrai si quelque chose a bougé.</summary>
        private bool Advance(Plug plug)
        {
            var api = new ServerApi(settings.ServerUrl, settings.User, settings.GetPassword());
            var status = GetStatus(api, plug);
            var known = status.enregistrements.ToDictionary(r => r.empreinte);
            var items = plug.Items.Where(i => !i.Lost).OrderBy(i => i.Date).ToList();
            if (items.Any(i => !known.ContainsKey(i.Digest)))
            {
                Forget(plug);
                return false;
            }

            var progressed = false;
            foreach (var item in items.Where(i => !i.IsSettled()))
            {
                if (stopping) return progressed;
                var recording = known[item.Digest];
                if (recording.etat == "termine")
                {
                    var folder = recording.deja_sur_autre_pc
                        ? Path.Combine(documentsDir, OtherComputerFolder) : documentsDir;
                    var document = SaveDocument(folder, "Dictée " + FileDate(item.Date), api.GetDocument(item));
                    Update(() => item.Delivered = true);
                    // Même nom que le document, pour les retrouver ensemble
                    if (item.AudioKept) StateStore.TryDelete(store.AudioPath(item));
                    else KeepAudio(item, Path.GetFileNameWithoutExtension(document), File.Move);
                    progressed = true;
                }
                else if (recording.etat == "erreur" && !item.Retry)
                {
                    // Copié et non déplacé : il faut pouvoir le renvoyer au serveur
                    if (!item.AudioKept) KeepAudio(item, "Dictée " + FileDate(item.Date), File.Copy);
                    Update(() => item.Failed = true);
                    Log.Write("Transcription impossible, audio gardé : " + item.Audio);
                    progressed = true;
                }
            }

            var next = items.FirstOrDefault(i => !i.IsSettled()
                && (known[i.Digest].a_envoyer || (i.Retry && known[i.Digest].etat == "erreur")));
            if (next != null)
            {
                if (File.Exists(store.AudioPath(next)))
                {
                    using (KeepAwake()) api.Upload(plug, next, store.AudioPath(next));
                    Update(() => next.Retry = false);
                }
                else
                {
                    Log.Write("Audio disparu du PC avant l'envoi : " + next.Audio);
                    Update(() => next.Lost = true);
                    Forget(plug); // à annoncer de nouveau, sans lui
                }
                return true;
            }

            if (!plug.GroupDone && items.All(i => i.IsSettled()))
            {
                if (status.document_groupe == "pret")
                {
                    SaveDocument(documentsDir, "Dictées groupées " + FileDate(plug.Date), api.GetGroupedDocument(plug));
                    Update(() => plug.GroupDone = true);
                    progressed = true;
                }
                else if (status.document_groupe == "inutile"
                    // Texte effacé du serveur après notre téléchargement : le groupé ne viendra plus
                    || items.Any(i => i.Delivered && known[i.Digest].a_envoyer))
                {
                    Update(() => plug.GroupDone = true);
                    progressed = true;
                }
            }
            if (plug.IsFinished())
            {
                lock (store)
                {
                    // Les échecs restent dans l'état, pour pouvoir être relancés
                    if (!plug.Items.Any(i => i.Failed)) store.Data.Plugs.Remove(plug);
                    store.Save();
                }
                Log.Write("Branchement terminé.");
            }
            return progressed;
        }

        private PlugStatus GetStatus(ServerApi api, Plug plug)
        {
            bool isDeclared;
            lock (store) isDeclared = declared.Contains(plug.Id);
            if (isDeclared)
            {
                try { return api.GetPlug(plug); }
                catch (ServerException error)
                {
                    if (error.Code != 404) throw;
                }
            }
            var status = api.Declare(plug, settings.ComputerName);
            lock (store) declared.Add(plug.Id);
            return status;
        }

        private void Forget(Plug plug) { lock (store) declared.Remove(plug.Id); }

        private void Update(Action change)
        {
            lock (store)
            {
                change();
                store.Save();
            }
            Notify();
        }

        public int FailedCount()
        {
            lock (store) return store.Data.Plugs.Sum(p => p.Items.Count(i => i.Failed));
        }

        /// <summary>Renvoie au serveur les enregistrements en échec.</summary>
        public void RetryFailed()
        {
            lock (store)
            {
                foreach (var plug in store.Data.Plugs)
                {
                    foreach (var item in plug.Items.Where(i => i.Failed))
                    {
                        item.Failed = false;
                        item.Retry = true;
                    }
                    if (!plug.IsFinished() && !shown.Contains(plug)) shown.Add(plug);
                }
                store.Save();
            }
            Notify();
            wake.Set();
        }

        public Progress GetProgress()
        {
            lock (store)
            {
                var items = shown.SelectMany(p => p.Items).ToList();
                return new Progress
                {
                    Total = items.Count,
                    Delivered = items.Count(i => i.Delivered),
                    Failed = items.Count(i => i.Failed || i.Lost),
                    Finished = shown.All(p => p.IsFinished()),
                    Problem = problem,
                    LocalProblem = localProblem,
                };
            }
        }

        private void Notify()
        {
            var handler = Changed;
            if (handler != null) handler(GetProgress());
        }

        // --- Documents ---

        /// <summary>'2026-12-25T15:30:00' -> '2026-12-25 à 15h30'</summary>
        internal static string FileDate(string date)
        {
            return DateTime.ParseExact(date, "s", CultureInfo.InvariantCulture)
                .ToString("yyyy-MM-dd 'à' HH'h'mm", CultureInfo.InvariantCulture);
        }

        /// <summary>N'écrase jamais un document : il a peut-être été corrigé. Ajoute « (2) », « (3) »...</summary>
        internal static string SaveDocument(string folder, string name, byte[] content)
        {
            Directory.CreateDirectory(folder);
            for (var number = 1; ; number++)
            {
                var path = Path.Combine(folder, name + (number == 1 ? "" : " (" + number + ")") + ".docx");
                if (File.Exists(path) || Directory.Exists(path)) continue;
                FileStream file;
                try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write); }
                catch (IOException)
                {
                    if (File.Exists(path)) continue; // créé à l'instant par un autre programme
                    throw;
                }
                try
                {
                    using (file)
                    {
                        file.Write(content, 0, content.Length);
                        file.Flush(true);
                    }
                }
                catch (IOException)
                {
                    StateStore.TryDelete(path); // notre propre fichier, incomplet
                    throw;
                }
                return path;
            }
        }

        /// <summary>
        /// Range l'audio dans le dossier « Audio ». Un problème ici ne doit pas bloquer les documents :
        /// l'original est toujours sur le dictaphone.
        /// </summary>
        private void KeepAudio(Item item, string name, Action<string, string> transfer)
        {
            item.AudioKept = KeepAudio(store.AudioPath(item), documentsDir, name, transfer);
        }

        internal static bool KeepAudio(string source, string documentsDir, string name, Action<string, string> transfer)
        {
            try
            {
                var folder = Path.Combine(documentsDir, AudioFolder);
                Directory.CreateDirectory(folder);
                var extension = Path.GetExtension(source);
                var path = Path.Combine(folder, name + extension);
                for (var number = 2; File.Exists(path); number++)
                    path = Path.Combine(folder, name + " (" + number + ")" + extension);
                transfer(source, path); // échoue si le fichier existe : jamais d'écrasement
                return true;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                Log.Write("Audio non rangé dans le dossier Audio (" + Path.GetFileName(source) + ") : " + error.Message);
                return false;
            }
        }

        // --- Mise en veille ---

        /// <summary>Empêche la mise en veille du PC pendant une copie ou un envoi.</summary>
        private static IDisposable KeepAwake() { return new AwakeScope(); }

        private class AwakeScope : IDisposable
        {
            public AwakeScope() { SetThreadExecutionState(0x80000001); } // CONTINUOUS | SYSTEM_REQUIRED
            public void Dispose() { SetThreadExecutionState(0x80000000); }
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);
    }
}
