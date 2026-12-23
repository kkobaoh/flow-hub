# Windows サービスとして動かす

FlowHub を現場のサーバーに置き、Windows サービスとして動かす手順です（製品化の P6。2026-12-22）。新しい現場に入れる全体の流れは [docs/installation.md](installation.md)、毎日の使い方と困ったときは [docs/operation.md](operation.md) です。決まりは [docs/domain/system.md「Windows サービスと、設定の置き場所」](domain/system.md#windows-サービスと設定の置き場所2026-12-22-に決定) にあります。

> **まだ Windows で流していません**（作ったのは Linux の開発環境）。はじめて入れるときは、下の「6. はじめて入れたときに確かめること」を、1つずつ確かめてください。

## 1. 現場に置く形を作る（開発の PC で）

```powershell
./scripts/publish.ps1 -Output C:\work\FlowHub
```

プログラム、画面、.NET、運用のスクリプトが、1つのフォルダーにそろいます。現場のサーバーに、.NET や Node を入れる必要はありません。できたフォルダーを、サーバーの `C:\FlowHub` に写します。

## 2. サービスを登録する

**管理者の** PowerShell で流します。

```powershell
cd C:\FlowHub\scripts\service
.\Install-FlowHubService.ps1 -ProgramDirectory C:\FlowHub -DependsOn postgresql-x64-16
```

- **設定のフォルダーは、現場に合わせて変えられます。** 省けば `C:\ProgramData\FlowHub` です。

  ```powershell
  .\Install-FlowHubService.ps1 -ProgramDirectory C:\FlowHub -SettingsDirectory D:\flowhub\config -DependsOn postgresql-x64-16
  ```

- `-DependsOn` は、DB が同じサーバーにあるときだけ書きます（DB のあとに始めるため）。別のサーバーにあるなら省きます。FlowHub が先に始まっても、DB につながるまで、1分おきに起動し直します。
- 何度流してもかまいません。フォルダーを変えたいときも、同じスクリプトを流し直します（**前のフォルダーの中身は写しません**。2つのファイルを、手で写してください）。

## 3. 設定を書く

設定のフォルダーに、2つのファイルのひな型ができています。

| ファイル | 書くもの |
|---|---|
| `appsettings.json` | 現場ごとの設定：待ち受ける場所（`Kestrel:Endpoints`）、ログのフォルダー、上位との連携のモードと URL など |
| `secrets.json` | 秘密：DB の接続文字列（パスワード）、初期設定のパスワード、上位とのキー |

- **`C:\FlowHub\appsettings.json` は直しません**（版を入れ替えると消えるため）。変えたい項目だけを、設定のフォルダーのほうに書きます。
- 書ける項目は [src/FlowHub.Api/README.md「設定」](../src/FlowHub.Api/README.md#設定appsettings-の項目) の表にあります。`Database:Provider` のような `:` は、入れ子にします。
- 強いほうから、起動の引数、環境変数、`secrets.json`、設定のフォルダーの `appsettings.json`、プログラムの `appsettings.json` です。
- 書き方の例：

  ```json
  {
    "Kestrel": {
      "Endpoints": {
        "Http": { "Url": "http://0.0.0.0:5020" },
        "Https": {
          "Url": "https://0.0.0.0:5443",
          "Certificate": { "Subject": "flowhub.example.local", "Store": "My", "Location": "LocalMachine" }
        }
      }
    },
    "Logging": { "File": { "Directory": "C:\\ProgramData\\FlowHub\\logs" } },
    "HostLink": { "WorkMode": "Integrated", "WorkHost": "Linked", "HostUrl": "http://mes.example.local/flowhub" }
  }
  ```

  ```json
  {
    "Database": { "ConnectionString": "Host=localhost;Database=flowhub;Username=flowhub;Password=（パスワード）" },
    "Identity": { "SetupPassword": "（初期設定のパスワード）" },
    "HostLink": { "ApiKey": "（上位とのキー）" }
  }
  ```

- **秘密は暗号化していません。** 読めるのは、管理者と、サービスの利用者（`NT SERVICE\FlowHub`）だけにしてあります。このフォルダーを、ほかの場所へ写したまま残さないでください。
- 初期設定のパスワードは、最初の管理者を作り終えたら消してかまいません。

### 画面には HTTPS が要る

**画面のログインは、HTTPS でしか使えません**（本番では、ログインの Cookie を暗号化した通信でだけ送るため。HTTP では断られます）。ひな型には HTTP しか書いていないので、**証明書を用意して、上の例の `Https` を足します**。AGV と上位システムは、HTTP（5020）のままつなげます。

1. 社内の認証局で、サーバーの名前（例：`flowhub.example.local`）の証明書を作り、サーバーの「ローカル コンピューター」の「個人」に入れます。
2. `certlm.msc` でその証明書を右クリックし、「すべてのタスク」→「秘密キーの管理」で、`NT SERVICE\FlowHub` に読み取りを許します。
3. 設定の `Subject` に、証明書の名前を書きます。

**証明書を更新するとき** は、FlowHub を止めずに済みます。

1. 期限の30日前から、管理者の画面に1日に1回「証明書の期限が、あと○日で切れます」と出ます。
2. **同じ名前（Subject）の** 新しい証明書を、同じ場所に入れます。
3. 新しい証明書にも、上の 2 と同じく、`NT SERVICE\FlowHub` に秘密キーの読み取りを許します（**忘れやすい所です**。許さないと切り替わりません）。
4. 1時間のうちに切り替わり、ログに「証明書を切り替えました」と出ます。ブラウザーの鍵の印から、期限が新しくなったことを確かめます。
5. 古い証明書は、切り替わってから消します。

### 上位とのキーを入れ替える

上位システムとの通信を断らずに、入れ替えられます。設定は起動のときに読むので、FlowHub の起動し直しが2回要ります（走っている搬送は取りやめになるので、運転を止めて行います）。

1. `secrets.json` に、新しいキーを `ApiKey`、今までのキーを `PreviousApiKey` として書き、FlowHub を起動し直します。

   ```json
   "HostLink": { "ApiKey": "（新しいキー）", "PreviousApiKey": "（今までのキー）" }
   ```

2. 上位システムの担当に、新しいキーへ替えてもらいます。それまでは、今までのキーも受け付け、管理者の画面に1日に1回「上位システムが、入れ替える前のキーを使っています」と出ます。
3. この知らせが **丸1日出なくなったら**、次に運転を止めるときに、`PreviousApiKey` を消して起動し直します。

キーが漏れたおそれがあるときは、`PreviousApiKey` を書かずに、すぐに入れ替えます（上位が替えるまで、頼みは断ります）。新しいキーは、次のように作れます。

```powershell
$bytes = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
[Convert]::ToBase64String($bytes)
```

### ファイアウォール

**AGV との通信には、認証がありません。** AGV の名前を知っていれば、だれでも、その AGV になりすまして指示を取れてしまいます。次のように、つなげる機械を絞って守ります。

- **AGV 用のネットワーク（VLAN など）を、事務所のネットワークと分けます。** AGV 用の無線は、AGV だけがつなげるようにします。
- ファイアウォールで、**HTTP（5020）は AGV のネットワークと上位システムだけ**、HTTPS（5443）は画面を使う PC のネットワークだけに開けます。

```powershell
# 例：AGV のネットワーク 192.168.10.0/24、上位システム 192.168.1.20、画面を使う PC 192.168.1.0/24
New-NetFirewallRule -DisplayName 'FlowHub（AGV と上位）' -Direction Inbound -Protocol TCP -LocalPort 5020 -RemoteAddress 192.168.10.0/24, 192.168.1.20 -Action Allow
New-NetFirewallRule -DisplayName 'FlowHub（画面）' -Direction Inbound -Protocol TCP -LocalPort 5443 -RemoteAddress 192.168.1.0/24 -Action Allow
```

- 画面を使う PC から `http://（サーバー）:5020/health/live` を開いて、**つながらない** ことを確かめます。
- AGV と上位システムとの HTTP の通信は、暗号化していません。上位とのキーもそのまま流れるので、外とつながらないネットワークで使ってください。

## 4. DB を作り、始める

> **マップがまだない、新しい現場** では、`Start-Service` の前に、最初のマップを用意します（[docs/installation.md「3. 最初のマップを作る」](installation.md#3-最初のマップを作る)）。

**新しく開いた** 管理者の PowerShell で流します（2 で書いた、設定の場所の環境変数を読むため）。

```powershell
cd C:\FlowHub
.\FlowHub.Api.exe --migrate
Start-Service FlowHub
```

- はじめに `現場ごとの設定のフォルダー：…` と出ます。**思ったとおりの場所か、必ず確かめます**（別の DB を作り替えないため）。
- 場所をその場で決めるなら、`.\FlowHub.Api.exe --settings D:\flowhub\config --migrate` とします。
- ブラウザーで `https://（サーバーの名前）:5443/setup` を開き、最初の管理者を作ります。

## 5. 時計を合わせる

報告の時刻、期限の判断、ログの時刻は、サーバーの時計で決まります。**FlowHub のサーバー、DB のサーバー、上位システムを、同じ時刻のもと（工場の NTP サーバー）に合わせます。**

```powershell
w32tm /config /manualpeerlist:"ntp.example.local" /syncfromflags:manual /update
Set-Service w32time -StartupType Automatic
Restart-Service w32time
w32tm /query /status
```

- ドメインに入っているサーバーは、ふつうドメインから時刻をもらうので、`w32tm /query /source` で、もとを確かめるだけにします。
- **大きくずれているとき（1分より大きい）は、FlowHub を止めてから直します。** 動いたまま時計が飛ぶと、期限が一度に過ぎたとみなされたり、いつまでも過ぎなかったりします。

## 6. はじめて入れたときに確かめること

| 確かめること | どうなればよいか |
|---|---|
| `Get-Service FlowHub` | `Running`。設定の誤りで起動できないときは、1分おきに起動し直す。わけは、イベントログとログのファイルに出る |
| イベントログ（Application、発生元 `FlowHub`） | エラーが出たときに、この発生元で書かれる |
| ログのフォルダー | `flowhub-（日付）.log` ができている |
| 普通の利用者で `secrets.json` を開く | 断られる |
| サーバーを再起動する | 人が何もしなくても、画面が開く。**運転は停止のまま** |
| タスク マネージャーで `FlowHub.Api.exe` を終わらせる | 1分ほどで、また動き始める。**運転は停止のまま** |
| `Stop-Service FlowHub` | 止まったまま（起動し直されない）。もう一度始めても、ログインが切れない |

## 落ちて、自動で起動し直したあと

- **運転は、いつも停止から始まります。** 人が現場を見てから、画面でスタートを押します（docs/domain/system.md「再起動の決まり（まとめ）」）。
- 運んでいる途中だったものは「所在不明」になり、画面に出ます。現物を確かめて直します。
- くり返し落ちるときは、ログのファイルと、イベントログ（発生元 `FlowHub` と `.NET Runtime`）を見ます。

## 外すとき

```powershell
Stop-Service FlowHub
sc.exe delete FlowHub
```

設定のフォルダーと DB は残ります。
