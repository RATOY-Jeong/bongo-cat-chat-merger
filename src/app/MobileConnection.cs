using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BongoChat.Protocol;

namespace BongoChat
{
    public sealed class MobileTicket
    {
        public string id { get; set; }
        public string status { get; set; }
        public string message { get; set; }
        public string room { get; set; }
        public string session { get; set; }
        public string text { get; set; }
        public DateTime created { get; set; }
    }
    public sealed partial class ChatWindow
    {
        private MobileServer mobileServer;
        private DispatcherTimer mobileTimer;
        private Button mobileButton;
        private Window mobileDialog;
        private Action mobileDialogRefresh;
        private string pendingMobileId;
        private volatile string mobileImageRoot;
        private DateTime lastMobileSend;
        private readonly Dictionary<string, MobileTicket> mobileTickets = new Dictionary<string, MobileTicket>();
        private readonly string mobileOriginFile = AppStorage.PathFor("mobile-origin.txt");
        private string M(string ko, string en, string ja) { return language == "ko" ? ko : language == "ja" ? ja : en; }
        private void InitializeMobile(Grid root)
        {
            var bar = (Grid)((Button)root.FindName("Export")).Parent;
            mobileButton = new Button { FontSize = 11, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(7, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetColumn(mobileButton, 2); bar.Children.Add(mobileButton);
            root.RegisterName("MobileConnection", mobileButton);
            mobileButton.Click += delegate { ShowMobileDialog(); };
            Closed += delegate { StopMobile(); if (mobileDialog != null) mobileDialog.Close(); };
            RefreshMobileLabels();
        }
        private void RefreshMobileLabels()
        {
            if (mobileButton == null) return;
            mobileButton.Content = M("휴대폰 연결", "Mobile", "スマホ接続") + (mobileServer == null ? "" : " ●");
            mobileButton.ToolTip = M("휴대폰 브라우저에서 대화 보기·보내기", "Read and send chat from your phone", "スマホで会話を読み書き");
            if (mobileDialogRefresh != null) mobileDialogRefresh();
        }
        private string ReadMobileOrigin()
        {
            try { return File.Exists(mobileOriginFile) && new FileInfo(mobileOriginFile).Length < 2048 ? MobileServer.NormalizePublicOrigin(File.ReadAllText(mobileOriginFile)) : ""; }
            catch { return ""; }
        }
        private void StartMobile(int port = MobileServer.DefaultPort)
        {
            if (mobileServer != null) return;
            string html;
            using (var resource = typeof(ChatWindow).Assembly.GetManifestResourceStream("BongoChat.MobilePage"))
            using (var reader = new StreamReader(resource, Encoding.UTF8)) html = reader.ReadToEnd();
            MobileServer started = null;
            started = new MobileServer(r => DispatchMobileSend(r, started), ReadMobileEmote, html, port);
            try { started.SetPublicOrigin(ReadMobileOrigin()); }
            catch { started.Dispose(); throw; }
            mobileServer = started;
            mobileTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
            mobileTimer.Tick += delegate { PublishMobile(); };
            mobileTimer.Start(); PublishMobile(); RefreshMobileLabels();
        }
        private void StopMobile()
        {
            if (pendingMobileId != null) CancelPendingRequest("휴대폰 연결을 종료했어요.", false);
            if (mobileTimer != null) { mobileTimer.Stop(); mobileTimer = null; }
            MobileServer previous = mobileServer; mobileServer = null; mobileImageRoot = null;
            if (previous != null) previous.Dispose();
            mobileTickets.Clear(); RefreshMobileLabels();
        }
        private void RotateMobile()
        {
            if (mobileServer == null) return;
            if (pendingMobileId != null) CancelPendingRequest("휴대폰 연결 링크를 새로 만들었어요.", false);
            mobileServer.RotateKey(); mobileTickets.Clear(); PublishMobile(); RefreshMobileLabels();
        }
        private bool MobileConnected()
        {
            DateTime stamp;
            return !demo && !connectionPaused && !setupBusy && liveState != null && liveState.ready && !liveState.stopped && Journal.RoomIdValid(currentRoom)
                && currentRoom == liveState.room && !String.IsNullOrEmpty(liveState.session)
                && DateTime.TryParse(liveState.utc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out stamp)
                && Math.Abs((DateTime.UtcNow - stamp.ToUniversalTime()).TotalSeconds) < 6;
        }
        private void PublishMobile()
        {
            if (mobileServer == null) return;
            ExpirePendingRequest();
            bool connected = MobileConnected();
            mobileImageRoot = connected && !String.IsNullOrEmpty(gamePath) ? Path.Combine(BridgeFolder, "emotes") : null;
            // Publish only display fields; no Steam IDs, join codes, local paths or raw diagnostics.
            var view = new { utc = DateTime.UtcNow.ToString("o"), version = Program.DisplayVersion, connected = connected,
                canSend = connected && canSend, busy = pendingRequest != null, room = currentRoom ?? "", session = liveState == null ? "" : liveState.session,
                name = roomTitle.Text, count = liveState == null ? 0 : liveState.count, limit = composer.MaxLength,
                assetRevision = currentAssetRevision,
                entries = entries.Skip(Math.Max(0, entries.Count - 1000)).Select(e => new { e.id, e.kind, e.name, e.mine, e.text, e.utc, e.emoteId, e.meowCount, e.delivery,
                    meow = e.kind == "meow_group" || (e.kind == "chat" && MeowMessages.IsMeow(e.text)) }).ToArray(),
                outgoing = mobileTickets.Values.Where(r => r.room == currentRoom && liveState != null && r.session == liveState.session)
                    .OrderByDescending(r => r.created).Take(64).Select(r => new { r.id, r.status, r.message }).ToArray() };
            string json = new JavaScriptSerializer { MaxJsonLength = 4194304 }.Serialize(view);
            // The first field is the heartbeat timestamp. Keep it out of the change
            // identity so idle phones do not download 500 messages every second.
            mobileServer.Publish(json, json.Substring(json.IndexOf(',') + 1));
        }
        private byte[] ReadMobileEmote(int id)
        {
            string folder = mobileImageRoot; if (folder == null || id <= 0) return null;
            try
            {
                string file = Path.Combine(folder, id.ToString(CultureInfo.InvariantCulture) + ".png");
                using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (input.Length < 8 || input.Length > 2097152) return null;
                    byte[] png = new byte[(int)input.Length]; int offset = 0;
                    while (offset < png.Length) { int read = input.Read(png, offset, png.Length - offset); if (read == 0) return null; offset += read; }
                    byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
                    for (int i = 0; i < 8; i++) if (png[i] != signature[i]) return null;
                    return png;
                }
            }
            catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        }
        private MobileReply DispatchMobileSend(MobileSendRequest request, MobileServer expected)
        {
            if (Dispatcher.CheckAccess()) return BeginMobileSend(request, expected);
            int decision = 0;
            var result = new TaskCompletionSource<MobileReply>();
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return MobileReply.Error("unavailable", 503);
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (Interlocked.CompareExchange(ref decision, 1, 0) != 0) return;
                try { result.TrySetResult(BeginMobileSend(request, expected)); }
                catch { result.TrySetResult(MobileReply.Error("unavailable", 503)); }
            }));
            if (result.Task.Wait(2000)) return result.Task.Result;
            return Interlocked.CompareExchange(ref decision, 2, 0) == 0 ? MobileReply.Error("unavailable", 503)
                : new MobileReply { http = 202, id = request.id, status = "pending" };
        }
        private MobileReply BeginMobileSend(MobileSendRequest input, MobileServer expected)
        {
            if (input == null || expected == null || mobileServer != expected || !expected.IsGenerationCurrent(input.AccessGeneration)) return MobileReply.Error("unauthorized", 401);
            foreach (string id in mobileTickets.Where(p => p.Value.status != "pending" && DateTime.UtcNow - p.Value.created > TimeSpan.FromMinutes(10)).Select(p => p.Key).ToArray()) mobileTickets.Remove(id);
            MobileTicket previous;
            if (mobileTickets.TryGetValue(input.id, out previous))
            {
                if (previous.text != input.text || previous.room != input.room || previous.session != input.session) return MobileReply.Error("id_conflict");
                return new MobileReply { http = 200, id = previous.id, status = previous.status, message = previous.message };
            }
            if (!MobileConnected() || !canSend || input.room != currentRoom || input.session != liveState.session) return MobileReply.Error("stale");
            if (pendingRequest != null || imeComposing) return MobileReply.Error("busy");
            if ((DateTime.UtcNow - lastMobileSend).TotalSeconds < 1 || mobileTickets.Count >= 1024) return MobileReply.Error("rate_limited", 429);
            var request = new SendRequest { id = input.id, room = input.room, session = input.session, text = input.text, createdUtc = input.createdUtc, kind = "send_chat" };
            if (RequestPolicy.Validate(request, liveState.session, currentRoom, DateTime.UtcNow, composer.MaxLength) != null) return MobileReply.Error("invalid_message", 400);
            lastMobileSend = DateTime.UtcNow;
            mobileTickets.Add(input.id, new MobileTicket { id = input.id, room = input.room, session = input.session, text = input.text, created = DateTime.UtcNow, status = "pending" });
            pendingMobileId = input.id; pendingDraft = null; pendingRequest = request; pendingSince = DateTime.UtcNow;
            WriteSendRequest(request); RefreshComposer(); PublishMobile();
            return new MobileReply { http = 202, id = input.id, status = "pending" };
        }
        private void FinishMobileSend(string status, string message)
        {
            if (pendingMobileId == null) return;
            MobileTicket ticket;
            if (mobileTickets.TryGetValue(pendingMobileId, out ticket)) { ticket.status = status; ticket.message = message; }
            pendingMobileId = null;
        }
        private void ShowMobileDialog()
        {
            if (mobileDialog != null) { mobileDialog.Activate(); return; }
            var panel = new StackPanel { Margin = new Thickness(22) };
            var intro = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
            var enable = new CheckBox { Margin = new Thickness(0, 0, 0, 14), IsChecked = mobileServer != null };
            var urlLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 5) };
            var origin = new TextBox { Text = mobileServer == null ? ReadMobileOrigin() : mobileServer.PublicOrigin, MinHeight = 30, Padding = new Thickness(6) };
            var apply = new Button { Margin = new Thickness(0, 7, 0, 12), Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Left };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 8) };
            var link = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(7) };
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 14) };
            var copy = new Button { Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) };
            var rotate = new Button { Padding = new Thickness(10, 5, 10, 5) }; buttons.Children.Add(copy); buttons.Children.Add(rotate);
            var guide = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9) };
            var command = new TextBox { IsReadOnly = true, Text = "tailscale serve --bg http://127.0.0.1:" + MobileServer.DefaultPort, Padding = new Thickness(6), TextWrapping = TextWrapping.Wrap };
            var copyCommand = new Button { Margin = new Thickness(0, 7, 0, 10), Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Left };
            var local = new Button { Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Left };
            foreach (UIElement element in new UIElement[] { intro, enable, urlLabel, origin, apply, status, link, buttons, guide, command, copyCommand, local }) panel.Children.Add(element);
            mobileDialog = new Window { Owner = this, Width = 520, MaxHeight = Math.Max(500, SystemParameters.WorkArea.Height - 50), SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, FontFamily = FontFamily, FontSize = 13 };
            mobileDialogRefresh = delegate
            {
                if (mobileDialog == null) return;
                mobileDialog.Title = M("휴대폰 연결", "Mobile connection", "スマホ接続");
                intro.Text = M("집 PC의 봉고캣과 머지어를 켜 두고 휴대폰 브라우저로 대화를 읽고 보낼 수 있어요.", "Keep Bongo Cat and this app running on the home PC to read and send chat from your phone.", "自宅PCのBongo Catとこのアプリを起動したまま、スマホで会話を読み書きできます。");
                enable.Content = M("휴대폰 연결 켜기", "Enable mobile connection", "スマホ接続を有効にする");
                urlLabel.Text = M("Tailscale에서 발급한 HTTPS 주소", "HTTPS address from Tailscale Serve", "Tailscale ServeのHTTPSアドレス");
                origin.ToolTip = "https://your-pc.your-tailnet.ts.net";
                apply.Content = M("주소 적용", "Apply address", "アドレスを適用");
                link.Text = mobileServer == null ? "" : mobileServer.PublicOrigin.Length > 0 ? mobileServer.PairingUrl : M("Tailscale 주소를 적용하면 휴대폰 연결 링크가 표시돼요.", "Apply your Tailscale address to get the phone link.", "Tailscaleアドレスを適用するとスマホ用リンクを表示します。");
                copy.Content = M("휴대폰 연결 링크 복사", "Copy phone link", "スマホ用リンクをコピー");
                rotate.Content = M("새 링크 발급", "Replace pairing link", "リンクを再発行");
                rotate.IsEnabled = local.IsEnabled = mobileServer != null;
                copy.IsEnabled = mobileServer != null && mobileServer.PublicOrigin.Length > 0;
                guide.Text = M("처음 한 번: PC와 폰에 Tailscale을 설치하고 같은 계정으로 연결하세요. PC의 관리자 PowerShell에서 아래 명령을 실행한 뒤, 표시된 HTTPS 주소를 위에 넣어 주세요. 발급한 연결 링크를 폰에서 열면 됩니다.\n연결을 끄거나 앱을 닫으면 폰 연결도 종료됩니다.",
                    "One-time setup: install Tailscale on the PC and phone and connect both to the same account. Run the command below in an administrator PowerShell on the PC, then paste its HTTPS address above. Open the pairing link on your phone.\nTurning this off or closing the app disconnects the phone.",
                    "初回のみ: PCとスマホにTailscaleをインストールし、同じアカウントで接続します。PCの管理者PowerShellで下のコマンドを実行し、表示されたHTTPSアドレスを上に入力してください。発行したリンクをスマホで開きます。\nオフにするかアプリを閉じると接続を終了します。");
                copyCommand.Content = M("설정 명령 복사", "Copy setup command", "設定コマンドをコピー");
                local.Content = M("PC에서 화면 확인", "Preview on this PC", "PCで画面を確認");
            };
            Action update = delegate { mobileDialogRefresh(); };
            Action<string> error = value => { status.Text = value; };
            enable.Checked += delegate { try { StartMobile(); error(M("연결을 켰어요. 주소를 적용하고 폰으로 링크를 보내 주세요.", "Enabled. Apply the address and transfer the link to your phone.", "有効にしました。アドレスを適用しリンクをスマホに送ってください。")); } catch (Exception ex) { enable.IsChecked = false; error(M("연결을 열지 못했어요: ", "Could not start: ", "開始できません: ") + ex.Message); } update(); };
            enable.Unchecked += delegate { StopMobile(); error(M("휴대폰 연결을 껐어요.", "Mobile connection is off.", "スマホ接続をオフにしました。")); update(); };
            apply.Click += delegate { try { string normalized = MobileServer.NormalizePublicOrigin(origin.Text); File.WriteAllText(mobileOriginFile, normalized, new UTF8Encoding(false)); if (mobileServer != null) mobileServer.SetPublicOrigin(normalized); origin.Text = normalized; error(M("주소를 저장했어요.", "Address saved.", "アドレスを保存しました。")); update(); } catch { error(M("https://로 시작하는 Tailscale의 .ts.net 주소를 넣어 주세요.", "Enter the HTTPS .ts.net address from Tailscale.", "Tailscaleのhttps://で始まる.ts.netアドレスを入力してください。")); } };
            copy.Click += delegate { try { if (mobileServer != null) { Clipboard.SetText(mobileServer.PairingUrl); error(M("링크를 복사했어요. 내 휴대폰에서만 사용해 주세요.", "Link copied. Use it on your own phone.", "リンクをコピーしました。自分のスマホで使ってください。")); } } catch { error(M("복사하지 못했어요. 링크를 직접 선택해 주세요.", "Select and copy the link manually.", "リンクを選択してコピーしてください。")); } };
            rotate.Click += delegate { RotateMobile(); error(M("새 링크를 발급했어요. 이전 링크는 사용할 수 없어요.", "New link issued. Previous links no longer work.", "新しいリンクを発行しました。以前のリンクは無効です。")); update(); };
            copyCommand.Click += delegate { try { Clipboard.SetText(command.Text); } catch { } };
            local.Click += delegate { try { if (mobileServer != null) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(mobileServer.LocalUrl + "#key=" + mobileServer.PairingUrl.Split(new[] { "#key=" }, StringSplitOptions.None)[1]) { UseShellExecute = true }); } catch { } };
            mobileDialog.Closed += delegate { mobileDialogRefresh = null; mobileDialog = null; };
            update(); mobileDialog.Show();
        }
    }
}
