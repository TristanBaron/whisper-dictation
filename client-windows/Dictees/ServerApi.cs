using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Dictees
{
    /// <summary>Erreur de connexion ou du serveur, avec un message en français.</summary>
    internal class ServerException : Exception
    {
        /// <summary>Code HTTP, ou 0 si le serveur n'a pas répondu.</summary>
        public int Code { get; private set; }

        public ServerException(string message, int code = 0, Exception inner = null) : base(message, inner)
        {
            Code = code;
        }
    }

    // Noms imposés par l'API du serveur
    internal class PlugStatus
    {
        public List<RecordingStatus> enregistrements { get; set; }
        public string document_groupe { get; set; }
    }

    internal class RecordingStatus
    {
        public string empreinte { get; set; }
        public string etat { get; set; }
        public bool a_envoyer { get; set; }
        public bool deja_sur_autre_pc { get; set; }
    }

    internal class ServerApi
    {
        private readonly Uri baseUrl;
        private readonly string authorization;

        static ServerApi()
        {
            // Pas activé par défaut en .NET 4.5. La vérification du certificat reste toujours active.
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        }

        public ServerApi(string url, string user, string password)
        {
            baseUrl = ParseUrl(url);
            authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));
        }

        public static Uri ParseUrl(string text)
        {
            text = (text ?? "").Trim();
            if (text.IndexOf("://", StringComparison.Ordinal) < 0) text = "https://" + text;
            Uri url;
            if (!Uri.TryCreate(text.TrimEnd('/') + "/", UriKind.Absolute, out url)
                || (url.Scheme != "https" && url.Scheme != "http"))
                throw new ServerException("L'adresse du site n'est pas valide.");
            // En HTTP, le mot de passe circulerait en clair
            if (url.Scheme == "http" && !url.IsLoopback)
                throw new ServerException("L'adresse doit commencer par https://");
            return url;
        }

        public void Ping()
        {
            var answer = Encoding.UTF8.GetString(Send("GET", "api/ping"));
            if (answer.IndexOf("whisper-dictation", StringComparison.Ordinal) < 0)
                throw new ServerException("Un site répond à cette adresse, mais ce n'est pas celui des dictées.");
        }

        public PlugStatus Declare(Plug plug, string computer)
        {
            var body = JsonFile.ToJson(new
            {
                pc = computer,
                enregistrements = plug.Items.Where(i => !i.Lost)
                    .Select(i => new { empreinte = i.Digest, date = i.Date }).ToList(),
            });
            return Status(Send("PUT", "api/branchements/" + plug.Id, Encoding.UTF8.GetBytes(body)));
        }

        public PlugStatus GetPlug(Plug plug) { return Status(Send("GET", "api/branchements/" + plug.Id)); }

        public void Upload(Plug plug, Item item, string audioPath)
        {
            Send("PUT", "api/enregistrements/" + item.Digest + "?branchement=" + plug.Id, null, audioPath);
        }

        public byte[] GetDocument(Item item)
        {
            return Document(Send("GET", "api/enregistrements/" + item.Digest + "/document"));
        }

        public byte[] GetGroupedDocument(Plug plug)
        {
            return Document(Send("GET", "api/branchements/" + plug.Id + "/document"));
        }

        private static PlugStatus Status(byte[] answer)
        {
            try
            {
                var status = JsonFile.Parse<PlugStatus>(Encoding.UTF8.GetString(answer));
                if (status != null && status.enregistrements != null) return status;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw new ServerException("Réponse incompréhensible du serveur.");
        }

        private static byte[] Document(byte[] answer)
        {
            // Un .docx est une archive ZIP
            if (answer.Length > 4 && answer[0] == 'P' && answer[1] == 'K') return answer;
            throw new ServerException("Le document reçu est abîmé.");
        }

        private byte[] Send(string method, string path, byte[] body = null, string file = null)
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(baseUrl, path));
            request.Method = method;
            request.Headers[HttpRequestHeader.Authorization] = authorization;
            request.AllowAutoRedirect = false;
            request.UserAgent = "Dictees";
            request.Timeout = 60 * 1000;
            request.ReadWriteTimeout = 5 * 60 * 1000;
            try
            {
                if (body != null)
                {
                    request.ContentType = "application/json";
                    request.ContentLength = body.Length;
                    using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                }
                else if (file != null)
                {
                    using (var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        request.ContentType = "application/octet-stream";
                        request.ContentLength = source.Length;
                        // Sans cela, .NET garderait tout l'audio en mémoire
                        request.AllowWriteStreamBuffering = false;
                        // Nginx transmet l'audio au serveur seulement une fois reçu en entier
                        request.Timeout = 15 * 60 * 1000;
                        using (var stream = request.GetRequestStream()) source.CopyTo(stream, 256 * 1024);
                    }
                }
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                using (var content = new MemoryStream())
                {
                    var code = (int)response.StatusCode;
                    if (code >= 300)
                        throw new ServerException(
                            "Le site redirige vers une autre adresse : " + response.Headers["Location"], code);
                    stream.CopyTo(content);
                    if (response.ContentLength >= 0 && content.Length != response.ContentLength)
                        throw new ServerException("La réponse du serveur est incomplète.");
                    return content.ToArray();
                }
            }
            catch (WebException error)
            {
                request.Abort();
                throw Explain(error);
            }
            catch (IOException error)
            {
                request.Abort();
                throw new ServerException("La connexion a été coupée.", 0, error);
            }
        }

        private static ServerException Explain(WebException error)
        {
            using (var response = error.Response as HttpWebResponse)
            {
                if (response != null)
                {
                    var code = (int)response.StatusCode;
                    return new ServerException(ExplainCode(code, Detail(response)), code, error);
                }
            }
            return new ServerException(ExplainStatus(error), 0, error);
        }

        private static string ExplainCode(int code, string detail)
        {
            switch (code)
            {
                case 401: return "Identifiant ou mot de passe incorrect.";
                case 404:
                    return detail == null || detail == "Not Found"
                        ? "Le site répond, mais il n'a pas l'API des dictées. Il faut le mettre à jour." : detail;
                case 413: return "L'enregistrement est trop gros pour le serveur (limite de Nginx).";
                case 502:
                case 504: return "Le site répond, mais le programme de transcription est arrêté.";
                default: return (detail ?? "Erreur du serveur.") + " (code " + code + ")";
            }
        }

        private static string ExplainStatus(WebException error)
        {
            switch (error.Status)
            {
                case WebExceptionStatus.NameResolutionFailure:
                    return "Site introuvable : vérifiez l'adresse et la connexion internet.";
                case WebExceptionStatus.ConnectFailure:
                    return "Le serveur ne répond pas : il est peut-être éteint.";
                case WebExceptionStatus.Timeout:
                    return "Le serveur met trop de temps à répondre.";
                case WebExceptionStatus.TrustFailure:
                    return "Le certificat du site n'est pas reconnu par ce PC. Vérifiez aussi la date du PC.";
                case WebExceptionStatus.SecureChannelFailure:
                    return "Connexion sécurisée impossible : ce Windows et le site n'ont aucun réglage HTTPS en commun.";
                default:
                    var cause = error.InnerException == null ? "" : " / " + error.InnerException.Message;
                    return "La connexion a échoué (" + error.Status + " : " + error.Message + cause + ")";
            }
        }

        private class ErrorAnswer
        {
            public object detail { get; set; }
        }

        private static string Detail(HttpWebResponse response)
        {
            try
            {
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var answer = JsonFile.Parse<ErrorAnswer>(reader.ReadToEnd());
                    return answer == null ? null : answer.detail as string;
                }
            }
            catch (Exception) { return null; } // page HTML de Nginx, par exemple
        }
    }
}
