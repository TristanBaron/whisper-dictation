using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Dictees
{
    /// <summary>Un enregistrement copié sur le PC.</summary>
    internal class Item
    {
        public string Digest { get; set; }
        public string Date { get; set; }
        public string Audio { get; set; }
        public bool Delivered { get; set; }
        /// <summary>Le serveur n'a pas réussi à le transcrire. L'audio est gardé sur le PC.</summary>
        public bool Failed { get; set; }
        public bool Retry { get; set; }
        /// <summary>L'audio est déjà dans le dossier « Audio » de l'utilisateur.</summary>
        public bool AudioKept { get; set; }
        /// <summary>L'audio a disparu du PC avant d'avoir été envoyé.</summary>
        public bool Lost { get; set; }

        public bool IsSettled() { return Delivered || Failed || Lost; }
    }

    /// <summary>Les nouveaux enregistrements d'un branchement.</summary>
    internal class Plug
    {
        public string Id { get; set; }
        public string Date { get; set; }
        /// <summary>Faux pendant la copie depuis le dictaphone.</summary>
        public bool Ready { get; set; }
        public bool GroupDone { get; set; }
        public List<Item> Items { get; set; }

        public bool IsFinished()
        {
            return Items.All(i => i.IsSettled()) && (GroupDone || Items.All(i => i.Lost));
        }
    }

    internal class State
    {
        /// <summary>Vrai une fois fait le tri entre anciens et nouveaux enregistrements.</summary>
        public bool Initialized { get; set; }
        /// <summary>Fichiers du dictaphone déjà vus (chemin, taille, date).</summary>
        public List<string> Seen { get; set; }
        /// <summary>Empreintes déjà prises en charge par ce PC.</summary>
        public List<string> Digests { get; set; }
        public List<Plug> Plugs { get; set; }

        public State()
        {
            Seen = new List<string>();
            Digests = new List<string>();
            Plugs = new List<Plug>();
        }
    }

    /// <summary>État sur disque. Toute lecture ou modification se fait sous « lock (store) ».</summary>
    internal class StateStore
    {
        private readonly string path;

        public State Data { get; private set; }
        public string AudioDir { get; private set; }

        public StateStore(string dataDir)
        {
            path = Path.Combine(dataDir, "etat.json");
            AudioDir = Path.Combine(dataDir, "audio");
            Directory.CreateDirectory(AudioDir);
            Data = JsonFile.Load<State>(path) ?? new State();

            // Arrêt pendant une copie : ce qui est complet peut être envoyé, le reste sera recopié
            foreach (var plug in Data.Plugs) plug.Ready = true;
            foreach (var partial in Directory.GetFiles(AudioDir, "*.part")) TryDelete(partial);
        }

        public void Save() { JsonFile.Save(path, Data); }

        public string AudioPath(Item item) { return Path.Combine(AudioDir, item.Audio); }

        public static void TryDelete(string file)
        {
            try { File.Delete(file); }
            catch (IOException error) { Log.Write("Suppression impossible : " + error.Message); }
            catch (UnauthorizedAccessException error) { Log.Write("Suppression impossible : " + error.Message); }
        }
    }
}
