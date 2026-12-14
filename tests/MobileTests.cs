using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BongoChat;
using BongoChat.Protocol;

public static class MobileTests
{
    private static int checks;
    private static readonly System.Collections.Generic.Dictionary<int, MobileServer> servers = new System.Collections.Generic.Dictionary<int, MobileServer>();
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private static void Check(bool value, string label) { if (!value) throw new Exception("FAIL: " + label); checks++; Console.WriteLine("PASS " + label); }
    private static object Get(object target, string field) { return target.GetType().GetField(field, Flags).GetValue(target); }
    private static void Set(object target, string field, object value) { target.GetType().GetField(field, Flags).SetValue(target, value); }
    private static object Call(object target, string name, params object[] args)
    { return target.GetType().GetMethods(Flags).First(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args); }
    private static string Key(MobileServer server) { return server.PairingUrl.Split(new[] { "#key=" }, StringSplitOptions.None)[1]; }
    private static string Wire(int port, string request)
    {
        using (var stream = new Duplex(Encoding.UTF8.GetBytes(request)))
        {
            Call(servers[port], "ProcessRequest", stream);
            return Encoding.UTF8.GetString(stream.Output.ToArray());
        }
    }
    private sealed class Duplex : Stream
    {
        private readonly MemoryStream input; public readonly MemoryStream Output = new MemoryStream();
        public Duplex(byte[] bytes) { input = new MemoryStream(bytes); }
        public override bool CanRead { get { return true; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return true; } }
        public override long Length { get { return input.Length; } } public override long Position { get { return input.Position; } set { throw new NotSupportedException(); } }
        public override void Flush() { } public override int Read(byte[] b, int o, int n) { return input.Read(b, o, n); }
        public override void Write(byte[] b, int o, int n) { Output.Write(b, o, n); }
        public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); } public override void SetLength(long n) { throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { if (disposing) { input.Dispose(); Output.Dispose(); } base.Dispose(disposing); }
    }
    private static string Http(MobileServer server, string method, string path, string key, string body = null, string extra = "", string host = null)
    {
        lock (servers) servers[server.Port] = server;
        return Wire(server.Port, method + " " + path + " HTTP/1.1\r\nHost: " + (host ?? "127.0.0.1:" + server.Port)
            + (key == null ? "" : "\r\nAuthorization: Bearer " + key)
            + (body == null ? "" : "\r\nContent-Type: application/json\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body))
            + "\r\n" + extra + "\r\n" + (body ?? ""));
    }
    private static bool Is(string response, int code) { return response.StartsWith("HTTP/1.1 " + code + " ", StringComparison.Ordinal); }
    private static string Json(object value) { return new JavaScriptSerializer().Serialize(value); }
    private static void ServerChecks()
    {
        int sends = 0; long generation = 0;
        using (var server = new MobileServer(r => { sends++; generation = r.AccessGeneration; return new MobileReply { http = 202, id = r.id, status = "pending" }; },
            id => id == 1 ? new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 } : null,
            "<!doctype html><script nonce=\"__NONCE__\">window.pageLoaded=true</script>", 0))
        {
            string key = Key(server);
            Check(key.Length == 43 && key != MobileServer.NewSecret(), "independent 256-bit pairing keys");
            Check(((IPEndPoint)((TcpListener)Get(server, "listener")).LocalEndpoint).Address.Equals(IPAddress.Loopback), "listener binds only the loopback address");
            server.Publish("{\"connected\":true,\"entries\":[{\"text\":\"한글\"}]}");
            string page = Http(server, "GET", "/", null);
            Check(Is(page, 200) && !page.Contains(key) && !page.Contains("__NONCE__"), "public shell contains no pairing key or private state");
            Check(page.Contains("Content-Security-Policy:") && !page.Contains("unsafe-inline") && page.Contains("Referrer-Policy: no-referrer") && page.Contains("Cache-Control: no-store"), "page has nonce CSP and no-store/no-referrer headers");
            Check(Is(Http(server, "GET", "/api/state", null), 401), "state cannot be read without a key");
            Check(Is(Http(server, "GET", "/api/state", MobileServer.NewSecret()), 401), "incorrect key is rejected");
            Check(Http(server, "GET", "/api/state", key).Contains("한글"), "authenticated UTF-8 state is readable");
            string response = Http(server, "GET", "/api/state", key);
            string tag = response.Split(new[] { "\r\n" }, StringSplitOptions.None).Single(l => l.StartsWith("ETag:")).Substring(6);
            Check(Is(Http(server, "GET", "/api/state", key, null, "If-None-Match: " + tag + "\r\n"), 304), "unchanged chat returns an empty conditional response");
            Check(Is(Http(server, "GET", "/api/state", null, null, "If-None-Match: " + tag + "\r\n"), 401), "conditional polling never bypasses authentication");
            server.Publish("{\"utc\":\"one\",\"connected\":true}", "same-visible-state");
            response = Http(server, "GET", "/api/state", key);
            tag = response.Split(new[] { "\r\n" }, StringSplitOptions.None).Single(l => l.StartsWith("ETag:")).Substring(6);
            server.Publish("{\"utc\":\"two\",\"connected\":true}", "same-visible-state");
            Check(Is(Http(server, "GET", "/api/state", key, null, "If-None-Match: " + tag + "\r\n"), 304), "fresh heartbeats do not retransmit unchanged messages");
            server.Publish("{\"connected\":false}");
            Check(Is(Http(server, "GET", "/api/state", key, null, "If-None-Match: " + tag + "\r\n"), 200), "room or connection changes send a fresh snapshot");
            Check(Is(Http(server, "GET", "/api/state", key, null, "Origin: https://evil.example\r\n"), 403), "foreign browser origins are rejected");
            Check(Is(Http(server, "GET", "/api/state", key, null, "", "evil.example"), 403), "DNS rebinding Host is rejected");
            Check(Is(Http(server, "GET", "/api/state", key, null, "Host: evil.example\r\n"), 400), "duplicate headers are rejected");
            Check(Is(Http(server, "GET", "/api/state", key, null, "Transfer-Encoding: chunked\r\n"), 400), "chunked/ambiguous request bodies are rejected");
            Check(Is(Http(server, "GET", "/api/state?key=" + key, null), 400), "credentials in query strings are not accepted");
            Check(Is(Http(server, "GET", "/../../appearance.txt", key), 404), "arbitrary file paths are unavailable");
            Check(Is(Http(server, "GET", "/api/emotes/1", key), 200), "emote image uses authenticated route");
            Check(Is(Http(server, "GET", "/api/emotes/1", null), 401), "emote image also requires authentication");
            Check(Is(Http(server, "GET", "/api/emotes/../1", key), 404), "emote path traversal is rejected");
            Check(Is(Http(server, "GET", "/api/emotes/-1", key), 404), "invalid emote IDs are rejected");
            var input = new MobileSendRequest { id = Guid.NewGuid().ToString("N"), room = "123", session = "fixture", text = "한글 전송", createdUtc = DateTime.UtcNow.ToString("o") };
            Check(Is(Http(server, "POST", "/api/send", null, Json(input)), 401) && sends == 0, "unauthenticated send never reaches game callback");
            Check(Is(Http(server, "POST", "/api/send", key, "{}"), 400) && sends == 0, "incomplete send is rejected before callback");
            Check(Is(Http(server, "POST", "/api/send", key, "null"), 400), "null JSON is rejected");
            Check(Is(Http(server, "POST", "/api/send", key, "{"), 400), "malformed JSON is rejected");
            Check(Is(Http(server, "POST", "/api/send", key, Json(input)), 202) && sends == 1 && generation == server.AccessGeneration, "valid POST reaches callback with server-owned access generation");
            Check(Is(Wire(server.Port, "POST /api/send HTTP/1.1\r\nHost: 127.0.0.1:" + server.Port + "\r\nAuthorization: Bearer " + key + "\r\nContent-Type: text/plain\r\nContent-Length: 2\r\n\r\n{}"), 415), "simple form content types are not accepted");
            Check(Is(Http(server, "GET", "/api/state", key, null, "Content-Length: 9000\r\n"), 400), "oversized request body is rejected");
            Check(Is(Wire(server.Port, "GET /api/state HTTP/1.1\r\nHost: 127.0.0.1:" + server.Port + "\r\nX-Test: " + new string('x', 17000) + "\r\n\r\n"), 400), "header size is bounded");
            server.SetPublicOrigin("https://home.test.ts.net/");
            Check(server.PublicOrigin == "https://home.test.ts.net" && server.PairingUrl.StartsWith(server.PublicOrigin + "/#key="), "private HTTPS pairing link uses configured Tailscale origin");
            Check(Is(Http(server, "GET", "/api/state", key, null, "Origin: https://home.test.ts.net\r\n", "home.test.ts.net"), 200), "configured Tailscale proxy Host and Origin are accepted");
            foreach (string bad in new[] { "http://home.test.ts.net", "https://evil.example", "https://home.test.ts.net/path", "https://user@home.test.ts.net", "https://home.test.ts.net:8443", "https://home.test.ts.net/?x=1", "https://home.test.ts.net/#key=x" })
            { bool rejected = false; try { MobileServer.NormalizePublicOrigin(bad); } catch (ArgumentException) { rejected = true; } Check(rejected, "invalid public origin rejected: " + bad); }
            long oldGeneration = server.AccessGeneration; server.RotateKey();
            Check(!server.IsGenerationCurrent(oldGeneration) && Is(Http(server, "GET", "/api/state", key), 401), "key rotation revokes old links and queued access generations");
            Check(Is(Http(server, "GET", "/api/state", Key(server)), 200), "new pairing key works");
            Set(server, "publishedTicks", DateTime.UtcNow.AddSeconds(-10).Ticks);
            Check(Is(Http(server, "GET", "/api/state", Key(server)), 503), "stale UI snapshot is not served as a live connection");
        }
    }
    private static BridgeState State() { return new BridgeState { protocol = 1, ready = true, canSend = true, version = "0.2.5", room = "123", session = "mobile-fixture", name = "모바일 연결 테스트방", count = 4, maxMessageLength = 50, utc = DateTime.UtcNow.ToString("o") }; }
    private static string Prepare(string root, BridgeState state)
    {
        string game = Path.Combine(root, "fixture-game"), folder = Path.Combine(game, "BepInEx", "BongoChat");
        Directory.CreateDirectory(Path.Combine(folder, "commands", "results")); Directory.CreateDirectory(Path.Combine(folder, "emotes"));
        File.WriteAllText(Path.Combine(game, "BongoCat.exe"), ""); File.WriteAllText(Path.Combine(folder, "state.json"), Json(state));
        return game;
    }
    private static MobileSendRequest Input(MobileServer server, string text = "휴대폰 한글 전송")
    { return new MobileSendRequest { id = Guid.NewGuid().ToString("N"), room = "123", session = "mobile-fixture", text = text, createdUtc = DateTime.UtcNow.ToString("o"), AccessGeneration = server.AccessGeneration }; }
    private static void Ack(ChatWindow w, string folder, bool accepted)
    {
        var request = (SendRequest)Get(w, "pendingRequest");
        File.WriteAllText(Path.Combine(folder, "commands", "results", request.id + ".json"), Json(new SendResult { id = request.id, room = request.room, session = request.session, accepted = accepted, error = accepted ? null : "게임의 채팅 필터가 전송을 허용하지 않았어요." })); w.Poll();
    }
    private static void Pump()
    { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { frame.Continue = false; })); Dispatcher.PushFrame(frame); }
    private static void WindowChecks(string root)
    {
        Directory.CreateDirectory(root); AppStorage.Root = root; var state = State(); string game = Prepare(root, state), folder = Path.Combine(game, "BepInEx", "BongoChat");
        var w = new ChatWindow(false, game, true, "ko"); var editor = (TextBox)Get(w, "composer");
        Check(Get(w, "mobileServer") == null && ((Grid)w.Content).FindName("MobileConnection") != null, "mobile connection is opt-in and its button exists");
        Call(w, "StartMobile", 0); var server = (MobileServer)Get(w, "mobileServer");
        Check(MobileServer.DefaultPort == 48276 && server != null, "mobile service can start without changing game bridge files");
        editor.Text = "PC에서 작성 중인 초안"; var input = Input(server); var first = (MobileReply)Call(w, "BeginMobileSend", input, server);
        Check(first.status == "pending" && ((SendRequest)Get(w, "pendingRequest")).id == input.id, "phone uses the existing game's send-request slot");
        Check(editor.Text == "PC에서 작성 중인 초안", "phone send preserves PC draft");
        var duplicate = (MobileReply)Call(w, "BeginMobileSend", input, server);
        Check(duplicate.status == "pending" && Directory.GetFiles(Path.Combine(folder, "commands"), "*.request.json").Length == 1, "duplicate pending POST cannot queue a second send");
        var other = (MobileReply)Call(w, "BeginMobileSend", Input(server, "다른 요청"), server);
        Check(other.status == "busy", "desktop and mobile share one bounded pending send");
        Ack(w, folder, true); duplicate = (MobileReply)Call(w, "BeginMobileSend", input, server);
        Check(duplicate.status == "accepted" && Get(w, "pendingRequest") == null && editor.Text == "PC에서 작성 중인 초안", "lost-response retry returns cached result and never resends");
        input.text = "변경된 본문"; Check(((MobileReply)Call(w, "BeginMobileSend", input, server)).status == "id_conflict", "reusing request ID for different text is rejected");
        Call(w, "PublishMobile"); string snapshot = Http(server, "GET", "/api/state", Key(server));
        Check(snapshot.Contains("accepted") && !snapshot.Contains("gamePath") && !snapshot.Contains("sender"), "phone state includes receipts without PC paths or Steam sender IDs");
        Call(w, "SendComposer"); Check(Get(w, "pendingRequest") != null, "PC can still send its draft after phone completion");
        Check(((MobileReply)Call(w, "BeginMobileSend", Input(server), server)).status == "busy", "phone cannot overwrite a PC send in progress");
        Ack(w, folder, true); Set(w, "lastMobileSend", DateTime.MinValue);
        var rejected = Input(server, "거절되는 메시지"); Call(w, "BeginMobileSend", rejected, server); editor.Text = "두 번째 PC 초안"; Ack(w, folder, false);
        Check(((MobileReply)Call(w, "BeginMobileSend", rejected, server)).status == "rejected" && editor.Text == "두 번째 PC 초안", "rejected phone message never restores into PC editor");
        var stale = Input(server); stale.room = "456"; Check(((MobileReply)Call(w, "BeginMobileSend", stale, server)).status == "stale", "old room cannot receive a phone send");
        stale = Input(server); stale.session = "old-session"; Check(((MobileReply)Call(w, "BeginMobileSend", stale, server)).status == "stale", "old game session cannot receive a phone send");
        Set(w, "lastMobileSend", DateTime.MinValue); var old = Input(server); old.createdUtc = DateTime.UtcNow.AddMinutes(-1).ToString("o");
        Check(((MobileReply)Call(w, "BeginMobileSend", old, server)).status == "invalid_message", "expired phone requests are rejected");
        Check(((MobileReply)Call(w, "BeginMobileSend", Input(server, new string('a', 51)), server)).status == "invalid_message", "phone obeys actual game character limit");
        Set(w, "imeComposing", true); Check(((MobileReply)Call(w, "BeginMobileSend", Input(server), server)).status == "busy", "phone does not interfere with active PC IME composition"); Set(w, "imeComposing", false);
        var uncertain = Input(server); Call(w, "BeginMobileSend", uncertain, server); Set(w, "pendingSince", DateTime.UtcNow.AddSeconds(-30)); Call(w, "PublishMobile");
        Check(((MobileReply)Call(w, "BeginMobileSend", uncertain, server)).status == "uncertain" && editor.Text == "두 번째 PC 초안", "timeout is recorded without replay or PC draft changes");
        var beforeRotate = Input(server); string oldKey = Key(server); Call(w, "RotateMobile");
        Check(Is(Http(server, "GET", "/api/state", oldKey), 401) && ((MobileReply)Call(w, "BeginMobileSend", beforeRotate, server)).http == 401, "rotating pairing link also rejects already queued old-key work");
        string body = Json(Input(server)); string blocked = Task.Run(() => Http(server, "POST", "/api/send", Key(server), body)).Result; Pump();
        Check(Is(blocked, 503) && Get(w, "pendingRequest") == null, "unresponsive UI cancels queued send before it can run later");
        Set(w, "lastMobileSend", DateTime.MinValue); Call(w, "BeginMobileSend", Input(server), server); Call(w, "StopMobile");
        Check(Get(w, "mobileServer") == null && Get(w, "pendingRequest") == null && editor.Text == "두 번째 PC 초안", "turning mobile off cancels its pending request and preserves PC draft");
        w.Close(); Pump();
    }
    private static void Fixture(string root)
    {
        Directory.CreateDirectory(root); AppStorage.Root = root; var state = State(); string game = Prepare(root, state), folder = Path.Combine(game, "BepInEx", "BongoChat");
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 96, 96)); dc.DrawText(new FormattedText("♥", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 74, Brushes.Gold), new Point(8, 0)); }
        var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using (var output = File.Create(Path.Combine(folder, "emotes", "1.png"))) png.Save(output);
        var rows = new[] {
            new ChatEntry { id="fixture1",kind="chat",room="123",session=state.session,name="치즈",text="안녕하세요! 폰에서도 대화가 보여요.",utc=DateTime.UtcNow.AddMinutes(-2).ToString("o") },
            new ChatEntry { id="fixture2",kind="chat",room="123",session=state.session,name="나",mine=true,text="집 PC와 연결해서 보내는 모바일 채팅 테스트",utc=DateTime.UtcNow.AddMinutes(-1).ToString("o") },
            new ChatEntry { id="fixture3",kind="emote",room="123",session=state.session,name="모모",text="하트",emoteId=1,utc=DateTime.UtcNow.ToString("o") },
            new ChatEntry { id="fixture4",kind="chat",room="123",session=state.session,name="치즈",text="<img src=x onerror=alert('xss')> 도 글자로 보여야 해요.",utc=DateTime.UtcNow.ToString("o") }
        };
        File.WriteAllText(Path.Combine(folder,"room_123.jsonl"),String.Join("\n",rows.Select(Json))+"\n");
        var w = new ChatWindow(false, game, true, "ko"); Call(w, "StartMobile", 0); var server = (MobileServer)Get(w, "mobileServer");
        File.WriteAllText(Path.Combine(root, "mobile-fixture-url.txt"), server.PairingUrl);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += delegate {
            if(File.Exists(Path.Combine(root,"stop"))){timer.Stop();w.Close();Application.Current.Shutdown();return;}
            state.utc=DateTime.UtcNow.ToString("o");File.WriteAllText(Path.Combine(folder,"state.json"),Json(state));
            var request=(SendRequest)Get(w,"pendingRequest");if(request!=null){
                File.AppendAllText(Path.Combine(folder,"room_123.jsonl"),Json(new ChatEntry{id=Guid.NewGuid().ToString("N"),kind="chat",room=request.room,session=request.session,name="나",mine=true,text=request.text,utc=DateTime.UtcNow.ToString("o")})+"\n");Ack(w,folder,true);
            }w.Poll();
        }; timer.Start(); Application.Current.Run();
    }
    [STAThread] public static int Main(string[] args)
    {
        try
        {
            TabletCompatibility.Configure(); new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (args[0] == "--serve") { Fixture(Path.GetFullPath(args[1])); return 0; }
            ServerChecks(); WindowChecks(Path.GetFullPath(args[0])); Application.Current.Shutdown();
            Console.WriteLine("All " + checks + " mobile connection checks passed."); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); if (Application.Current != null) Application.Current.Shutdown(); return 1; }
    }
}
