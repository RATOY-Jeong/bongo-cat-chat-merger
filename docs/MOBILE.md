# 휴대폰 연결 — 0.6.0

집 PC에서 켜 둔 봉고캣의 대화를 폰 브라우저로 보고 보낼 수 있는 기능입니다. 연결 플러그인은 기존 0.2.5를 사용합니다.

## PC에서 먼저 실행하기

1. 기존 **머지어만 종료**하고 `BongoCatChatMerger-0.6.0.exe`를 실행합니다. 봉고캣은 켜 둬도 됩니다.
2. 하단 **휴대폰 연결**을 누르고 **휴대폰 연결 켜기**를 선택합니다.
3. **PC에서 화면 확인**으로 모바일 채팅 화면을 먼저 열어 볼 수 있습니다. 이 화면은 현재 PC의 실제 대화에 연결됩니다.

휴대폰 연결은 앱을 실행할 때마다 기본 꺼짐으로 시작합니다. 앱을 닫거나 연결을 끄면 접속도 종료됩니다.

## 집 밖에서 접속하기: 처음 한 번 설정

PC와 폰에 [Tailscale](https://tailscale.com/download)을 설치하고 같은 개인 계정으로 연결합니다. 폰은 안드로이드와 아이폰 모두 사용할 수 있습니다.

PC의 관리자 PowerShell에서 다음 명령을 실행합니다. 앱의 **설정 명령 복사**로 복사할 수 있습니다.

```powershell
tailscale serve --bg http://127.0.0.1:48276
```

처음 설정할 때 Tailscale에서 HTTPS 설정을 안내하면 해당 절차를 마칩니다. 명령 실행 후 표시된 `https://내-PC.내-네트워크.ts.net/` 주소를 머지어의 **Tailscale에서 발급한 HTTPS 주소**에 넣고 **주소 적용**을 누릅니다. 주소는 다음 실행에도 저장됩니다.

**휴대폰 연결 링크 복사**를 눌러 본인 폰으로 옮긴 뒤, 폰에서 Tailscale을 켜고 그 링크를 브라우저로 엽니다. Wi-Fi 밖에서도 같은 링크로 연결할 수 있습니다. PC 앱을 계속 켜 두는 동안에는 발급받은 링크로 다시 접속할 수 있습니다.

Tailscale Serve는 개인망 안에서 로컬 서비스를 연결합니다. [공식 설정 설명](https://tailscale.com/docs/use-cases/application-testing/share-local-dev-server-with-team) · [Windows 명령 사용법](https://tailscale.com/docs/reference/tailscale-cli/serve)

이미 Tailscale Serve로 다른 서비스를 운영한다면 기존 `tailscale serve status` 설정을 먼저 확인하세요. 위 명령은 기본 HTTPS 주소의 루트 경로를 머지어에 연결합니다.

## 폰에서 사용하는 기능

- 현재 방의 대화와 게임 이모티콘 그림
- 직접 메시지 전송, Enter 전송·Shift+Enter 줄바꿈, 한글 조합 중 전송 대기
- 다크모드, 이모티콘 표시, 야옹 숨김, 대화 검색
- 한국어·영어·일본어 화면
- 전송 결과가 불분명하거나 거절되면 이전 전송문 복원

대화 내용이 바뀌지 않았을 때는 전체 기록을 다시 내려받지 않고 연결 상태만 확인합니다. PC와 폰은 한 번에 하나의 전송을 처리합니다. 폰에서 보낸 글 때문에 PC의 입력창 초안이 지워지지 않습니다. 방이나 게임이 바뀌면 이전 방으로 만든 요청은 취소합니다. 응답이 끊겨도 자동으로 재전송하지 않습니다.

상자 열기·방 이동·게임 재시작 같은 조작은 PC에서 합니다. 모바일 화면은 대화 읽기와 전송용입니다.

## 연결 링크와 저장 위치

**새 링크 발급**을 누르면 이전 링크가 종료됩니다. PC 앱을 다시 실행하거나 휴대폰 연결을 껐다 켜도 새 링크가 필요합니다. 폰의 **이 폰 연결 해제**는 그 브라우저의 연결 정보를 지웁니다.

PC에는 `mobile-origin.txt`로 Tailscale 주소만 저장합니다. 연결 키는 실행 중 메모리에 두며 폰 브라우저에는 해당 탭의 세션 저장소로 보관합니다. 전송 결과 대기 중인 글도 같은 탭에 임시 보관합니다. 대화 원본과 전송 결과는 기존 머지어의 로컬 기록을 사용합니다.

자체 웹 서버는 `127.0.0.1:48276`에서만 대기합니다. 폰 연결에는 Tailscale 개인망과 앱의 연결 키를 함께 사용합니다. 연결 키는 URL의 `#key=` 부분으로 전달하고 API 요청의 인증 헤더에 사용합니다. 게임의 기존 채팅 필터와 글자 수 제한을 그대로 따릅니다.

## 검사 기록

0.6.0은 전체 격리 검사 566개를 사용하며, 모바일 HTTP·입력·전송 62개와 모바일 JavaScript 14개를 포함합니다. 인증·호스트·Origin, 중복 전송, 한글 조합, 초안 보존과 화면 배치를 검사합니다.

PC에서 Tailscale HTTPS 페이지 응답, 인증 없는 요청의 차단, 인증 후 방 연결·전송 준비 상태를 확인했습니다. 폰에서는 Tailscale 연결을 켜고 현재 발급된 링크를 사용합니다.

## English

Close the previous companion, run **0.6.0**, and open **Mobile → Enable mobile connection**. **Preview on this PC** opens the real local chat view. Install Tailscale on the PC and phone using the same personal account. Run the command above in an administrator PowerShell, then paste the resulting HTTPS `.ts.net` address into the app. Copy the pairing link and open it on the phone while Tailscale is connected. The home PC, game, room and companion must stay running.

The mobile view supports reading, sending, emotes, display options, search and three UI languages. PC drafts remain separate. Duplicate requests return the original result, and ambiguous sends are not automatically replayed. Closing the app, disabling mobile or issuing a new link revokes previous links.

## 日本語

旧アプリを終了し、**0.6.0 → スマホ接続 → 有効にする**を選びます。PCとスマホにTailscaleを入れ、同じ個人アカウントで接続してください。PCの管理者PowerShellで上のコマンドを実行し、表示されたHTTPSの`.ts.net`アドレスをアプリに入力します。発行したリンクをTailscale接続中のスマホで開きます。自宅PC・ゲーム・部屋・アプリは起動したままにします。

会話の閲覧・送信、絵文字、表示設定、検索、3言語の画面に対応しています。PCの下書きは別に保持し、不明な送信を自動で再送しません。接続をオフにする、アプリを終了する、リンクを再発行すると以前のリンクは使えなくなります。
