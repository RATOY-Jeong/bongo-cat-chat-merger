using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BongoChat
{
    public sealed class MobileSendRequest
    {
        public string id { get; set; }
        public string room { get; set; }
        public string session { get; set; }
        public string text { get; set; }
        public string createdUtc { get; set; }
        [ScriptIgnore] public long AccessGeneration { get; set; }
    }
    public sealed class MobileReply
    {
        public int http { get; set; }
        public string id { get; set; }
        public string status { get; set; }
        public string message { get; set; }
        public static MobileReply Error(string status, int http = 409)
        { return new MobileReply { status = status, http = http }; }
    }

    // Private upstream for Tailscale Serve. Never binds a LAN/public address.
    // One bounded HTTP/1.1 request per connection; no cookies, CORS or forwarding headers.
    public sealed class MobileServer : IDisposable
    {
        public const int DefaultPort = 48276;
        private readonly object gate = new object();
        private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        private readonly Func<MobileSendRequest, MobileReply> send;
        private readonly Func<int, byte[]> image;
        private readonly string page;
        private TcpListener listener;
        private string token, publicOrigin = "";
        private long generation = 1;
        private volatile string snapshot = "{\"connected\":false}";
        private long publishedTicks = DateTime.UtcNow.Ticks;
        private string snapshotMaterial, snapshotTag = "\"0\"";
        private long snapshotRevision;
        private volatile bool stopped;
        public int Port { get; private set; }
        public string LocalUrl { get { return "http://127.0.0.1:" + Port + "/"; } }
        public string PairingUrl { get { lock (gate) return (publicOrigin.Length == 0 ? LocalUrl : publicOrigin + "/") + "#key=" + token; } }
        public string PublicOrigin { get { lock (gate) return publicOrigin; } }
        public MobileServer(Func<MobileSendRequest, MobileReply> send, Func<int, byte[]> image, string page, int port = DefaultPort)
        {
            if (send == null || page == null) throw new ArgumentNullException();
            this.send = send; this.image = image; this.page = page;
            token = NewSecret();
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start(16);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task.Run((Func<Task>)AcceptLoop);
        }
        public static string NewSecret()
        {
            byte[] data = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        public static string NormalizePublicOrigin(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "";
            Uri uri;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) || uri.Scheme != "https" || !uri.IsDefaultPort
                || !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment)
                || uri.AbsolutePath != "/" || !uri.DnsSafeHost.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)
                || uri.DnsSafeHost.Length > 253 || uri.HostNameType != UriHostNameType.Dns)
                throw new ArgumentException("Use the HTTPS .ts.net address shown by Tailscale Serve.");
            return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        }
        public void SetPublicOrigin(string value) { string normalized = NormalizePublicOrigin(value); lock (gate) publicOrigin = normalized; }
        public long AccessGeneration { get { lock (gate) return generation; } }
        public bool IsGenerationCurrent(long value) { lock (gate) return !stopped && generation == value; }
        public void RotateKey() { lock (gate) { token = NewSecret(); generation++; } }
        public void Publish(string json, string material = null)
        {
            if (json == null || json.Length > 4194304) return;
            lock (gate)
            {
                material = material ?? json;
                if (snapshotMaterial != material) { snapshotMaterial = material; snapshotTag = "\"" + (++snapshotRevision).ToString("x", CultureInfo.InvariantCulture) + "\""; }
                snapshot = json; Interlocked.Exchange(ref publishedTicks, DateTime.UtcNow.Ticks);
            }
        }
        private async Task AcceptLoop()
        {
            try
            {
                while (!stopped)
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    lock (gate)
                    {
                        if (stopped || clients.Count >= 8) { client.Close(); continue; }
                        clients.Add(client);
                    }
                    ThreadPool.QueueUserWorkItem(delegate { Handle(client); });
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }
        private sealed class Request
        {
            public string Method, Path, Body;
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        private static Request ReadRequest(Stream stream)
        {
            var header = new MemoryStream();
            int tail = 0;
            while (header.Length < 16384)
            {
                int value = stream.ReadByte(); if (value < 0) throw new InvalidDataException();
                if (value > 127 || value == 0) throw new InvalidDataException();
                header.WriteByte((byte)value); tail = (tail << 8) | value;
                if (tail == 0x0d0a0d0a) break;
            }
            if (tail != 0x0d0a0d0a) throw new InvalidDataException();
            string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length != 3 || first[2] != "HTTP/1.1" || (first[0] != "GET" && first[0] != "POST")
                || !first[1].StartsWith("/", StringComparison.Ordinal) || first[1].StartsWith("//", StringComparison.Ordinal)
                || first[1].IndexOfAny(new[] { '#', '?', '\\' }) >= 0) throw new InvalidDataException();
            var request = new Request { Method = first[0], Path = first[1] };
            foreach (string line in lines)
            {
                if (line == lines[0] || line.Length == 0) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0 || Char.IsWhiteSpace(line[0])) throw new InvalidDataException();
                string name = line.Substring(0, colon);
                foreach (char c in name) if (!(Char.IsLetterOrDigit(c) || c == '-')) throw new InvalidDataException();
                if (request.Headers.ContainsKey(name)) throw new InvalidDataException();
                string value = line.Substring(colon + 1).Trim();
                foreach (char c in value) if (Char.IsControl(c)) throw new InvalidDataException();
                request.Headers.Add(name, value);
            }
            if (!request.Headers.ContainsKey("Host") || request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Expect")) throw new InvalidDataException();
            int length = 0; string lengthText;
            if (request.Headers.TryGetValue("Content-Length", out lengthText)
                && (!Int32.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out length) || length > 8192)) throw new InvalidDataException();
            if (request.Method == "GET" && length != 0) throw new InvalidDataException();
            byte[] body = new byte[length]; int offset = 0;
            while (offset < length) { int count = stream.Read(body, offset, length - offset); if (count == 0) throw new InvalidDataException(); offset += count; }
            request.Body = new UTF8Encoding(false, true).GetString(body);
            return request;
        }
        private bool HostAllowed(string host, string origin)
        {
            return host.Equals("127.0.0.1:" + Port, StringComparison.OrdinalIgnoreCase)
                || host.Equals("localhost:" + Port, StringComparison.OrdinalIgnoreCase)
                || (origin.Length > 0 && host.Equals(new Uri(origin).Authority, StringComparison.OrdinalIgnoreCase));
        }
        private bool OriginAllowed(Request request, string origin)
        {
            string value;
            if (!request.Headers.TryGetValue("Origin", out value)) return true; // non-browser bearer clients
            return value == LocalUrl.TrimEnd('/') || value == "http://localhost:" + Port || (origin.Length > 0 && value == origin);
        }
        private static bool EqualSecret(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int difference = 0; for (int i = 0; i < a.Length; i++) difference |= a[i] ^ b[i]; return difference == 0;
        }
        private void Handle(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 5000; client.SendTimeout = 5000;
                using (var deadline = new System.Threading.Timer(delegate { try { client.Close(); } catch { } }, null, 7000, Timeout.Infinite))
                using (NetworkStream stream = client.GetStream()) ProcessRequest(stream);
            }
            catch (IOException) { } catch (SocketException) { } catch (ObjectDisposedException) { }
            catch (Exception) { /* No request text, credentials or internal errors are logged. */ }
            finally { lock (gate) clients.Remove(client); client.Close(); }
        }
        private void ProcessRequest(Stream stream)
        {
                    Request request;
                    try { request = ReadRequest(stream); }
                    catch (InvalidDataException) { Reply(stream, 400, "application/json", "{\"status\":\"bad_request\"}"); return; }
                    catch (DecoderFallbackException) { Reply(stream, 400, "application/json", "{}"); return; }
                    string origin, currentKey; long accessGeneration;
                    lock (gate) { origin = publicOrigin; currentKey = token; accessGeneration = generation; }
                    if (!HostAllowed(request.Headers["Host"], origin) || !OriginAllowed(request, origin)) { Reply(stream, 403, "application/json", "{\"status\":\"forbidden\"}"); return; }
                    if (request.Method == "GET" && request.Path == "/")
                    {
                        string nonce = NewSecret();
                        Reply(stream, 200, "text/html; charset=utf-8", page.Replace("__NONCE__", nonce), nonce); return;
                    }
                    string authorization;
                    if (!request.Headers.TryGetValue("Authorization", out authorization) || !EqualSecret(authorization, "Bearer " + currentKey))
                    { Reply(stream, 401, "application/json", "{\"status\":\"unauthorized\"}"); return; }
                    if (request.Method == "GET" && request.Path == "/api/state")
                    {
                        string view, tag, requestedTag; long published;
                        lock (gate) { view = snapshot; tag = snapshotTag; published = publishedTicks; }
                        if (DateTime.UtcNow.Ticks - published > TimeSpan.FromSeconds(8).Ticks)
                            Reply(stream, 503, "application/json", "{\"status\":\"unavailable\"}");
                        else if (request.Headers.TryGetValue("If-None-Match", out requestedTag) && requestedTag == tag)
                            Reply(stream, 304, "application/json", "", null, tag);
                        else Reply(stream, 200, "application/json; charset=utf-8", view, null, tag);
                        return;
                    }
                    if (request.Method == "POST" && request.Path == "/api/send")
                    {
                        string contentType;
                        if (!request.Headers.TryGetValue("Content-Type", out contentType) || !contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase))
                        { Reply(stream, 415, "application/json", "{}"); return; }
                        MobileSendRequest input;
                        try { input = new JavaScriptSerializer { MaxJsonLength = 8192, RecursionLimit = 8 }.Deserialize<MobileSendRequest>(request.Body); }
                        catch (ArgumentException) { Reply(stream, 400, "application/json", "{}"); return; }
                        catch (InvalidOperationException) { Reply(stream, 400, "application/json", "{}"); return; }
                        Guid id;
                        if (input == null || !Guid.TryParseExact(input.id, "N", out id) || String.IsNullOrWhiteSpace(input.text) || input.text.Length > 300
                            || input.room == null || input.room.Length > 24 || input.session == null || input.session.Length > 128 || input.createdUtc == null || input.createdUtc.Length > 64)
                        { Reply(stream, 400, "application/json", "{\"status\":\"invalid_message\"}"); return; }
                        MobileReply result;
                        lock (gate) { if (stopped || !EqualSecret(token, currentKey)) { Reply(stream, 401, "application/json", "{}"); return; } }
                        input.AccessGeneration = accessGeneration;
                        result = send(input) ?? MobileReply.Error("unavailable", 503);
                        Reply(stream, result.http == 0 ? 202 : result.http, "application/json; charset=utf-8", new JavaScriptSerializer().Serialize(result)); return;
                    }
                    if (request.Method == "GET" && request.Path.StartsWith("/api/emotes/", StringComparison.Ordinal))
                    {
                        int id; string value = request.Path.Substring(12);
                        if (!Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0) { Reply(stream, 404, "application/json", "{}"); return; }
                        byte[] png = image == null ? null : image(id);
                        if (png == null || png.Length > 2097152) { Reply(stream, 404, "application/json", "{}"); return; }
                        Reply(stream, 200, "image/png", png, null); return;
                    }
                    Reply(stream, 404, "application/json", "{}");
        }
        private static void Reply(Stream stream, int code, string type, string text, string nonce = null, string etag = null)
        { Reply(stream, code, type, Encoding.UTF8.GetBytes(text), nonce, etag); }
        private static void Reply(Stream stream, int code, string type, byte[] body, string nonce, string etag = null)
        {
            string csp = "default-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'; connect-src 'self'; img-src 'self' blob:; "
                + (nonce == null ? "script-src 'none'; style-src 'none'" : "script-src 'nonce-" + nonce + "'; style-src 'nonce-" + nonce + "'");
            string header = "HTTP/1.1 " + code + " Response\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length
                + "\r\nDate: " + DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture) + (etag == null ? "" : "\r\nETag: " + etag)
                + "\r\nConnection: close\r\nCache-Control: no-store\r\nPragma: no-cache\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nContent-Security-Policy: " + csp
                + "\r\nPermissions-Policy: camera=(), microphone=(), geolocation=()\r\n\r\n";
            byte[] bytes = Encoding.ASCII.GetBytes(header); stream.Write(bytes, 0, bytes.Length); stream.Write(body, 0, body.Length);
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (stopped) return; stopped = true; token = NewSecret(); generation++;
                listener.Stop(); foreach (TcpClient client in clients) client.Close(); clients.Clear();
            }
        }
    }
}
