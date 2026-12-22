# DB のバックアップと戻し方

本番の DB（PostgreSQL）のバックアップの取り方と、戻し方の手順です（製品化の P4。2026-12-21）。決まりは [docs/domain/system.md「DB のバックアップと、記録を残す期間」](../../docs/domain/system.md#db-のバックアップと記録を残す期間2026-12-21-に決定) にあります。

- **毎日のフル** と、そのあとの変更の記録（**WAL**）を残します。2つを合わせて、過去14日の **どの時点にも** 戻せます。
- FlowHub は関わりません。PostgreSQL の標準の道具と、このフォルダーのスクリプト、Windows のタスク スケジューラーで動かします。

| スクリプト | いつ使うか |
|---|---|
| `Backup-FlowHubDatabase.ps1` | 毎日。フルを取り、確かめ、古いものを消す |
| `Restore-FlowHubDatabase.ps1` | 戻すとき。データのフォルダーを、選んだフルに入れ替える（元のデータは残す） |
| `Complete-FlowHubRestore.ps1` | 戻すとき。PostgreSQL を起動したあと、FlowHub を起動する前に流す。外へ出す番号を進める（`step-numbers.sql`） |
| `Test-FlowHubRestore.ps1` | 試すとき。使い捨ての PostgreSQL で、取って戻すまでを通す。本番の DB には触らない |
| `Test-FlowHubBackupModule.ps1` | 部品のテスト（`scripts/check.ps1` が流す） |
| `FlowHubBackup.psm1` | 共通の部品 |

置き場所の形：

```text
D:\flowhub-backup\
  base\20261221-030000\   毎日のフル（確かめ終えたもの）
  wal\                    WAL（PostgreSQL が書く）
```

下の例の、フォルダーと PostgreSQL の版（16）、サービスの名前は、現場に合わせて読み替えてください。コマンドは、**管理者の** PowerShell で流します。

## 1. はじめの設定（1回だけ）

1. **置き場所を作る**。DB と **別のディスク** か NAS にします（同じディスクだと、壊れたときに一緒になくなります）。PostgreSQL のサービスの利用者（既定は `NETWORK SERVICE`）が、`wal` に書けるようにします。

   ```powershell
   New-Item -ItemType Directory -Force D:\flowhub-backup\base, D:\flowhub-backup\wal
   icacls D:\flowhub-backup\wal /grant 'NETWORK SERVICE:(OI)(CI)M'
   ```

2. **WAL を残す設定** を、`postgresql.conf` に書きます。`\` は2つ重ねます。

   ```ini
   wal_level = replica
   archive_mode = on
   archive_command = 'if exist "D:\\flowhub-backup\\wal\\%f" (exit 1) else (copy "%p" "D:\\flowhub-backup\\wal\\%f")'
   archive_timeout = 5min
   ```

   - `archive_timeout` は、ディスクが壊れたときに失う長さの目安です（5分）。短くすると失う分は減りますが、WAL は1つ 16MB なので、置き場所が多く要ります。5分なら、多くて1日に約 4.6GB、14日で約 65GB です。

3. **PostgreSQL を起動し直し**、WAL が届くことを確かめます。`last_archived_wal` に名前が出て、`failed_count` が増えなければ、できています。

   ```powershell
   Restart-Service postgresql-x64-16
   $pg = 'C:\Program Files\PostgreSQL\16\bin'
   & "$pg\psql.exe" -U postgres -c 'SELECT pg_switch_wal();'
   & "$pg\psql.exe" -U postgres -c 'SELECT last_archived_wal, last_failed_wal, failed_count FROM pg_stat_archiver;'
   ```

4. **パスワード** は、タスクを動かす利用者の `%APPDATA%\postgresql\pgpass.conf` に書きます（スクリプトやタスクには書かない）。つなぐ利用者には、`REPLICATION` の権限が要ります（`postgres` にはあります）。DB の欄は、取るときは `replication`、戻しの仕上げでは FlowHub の DB の名前です。

   ```text
   localhost:5432:replication:postgres:（パスワード）
   localhost:5432:flowhub:postgres:（パスワード）
   ```

5. **手で1回取って** みます。

   ```powershell
   .\Backup-FlowHubDatabase.ps1 -BackupRoot D:\flowhub-backup -PgBin 'C:\Program Files\PostgreSQL\16\bin'
   ```

6. **毎日動かすように登録** します（例：毎日 3:00）。利用者は、4 でパスワードを書いた、管理者の権限のある利用者にします。

   ```powershell
   $script = 'C:\FlowHub\scripts\backup\Backup-FlowHubDatabase.ps1'
   $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$script`" -BackupRoot D:\flowhub-backup -PgBin `"C:\Program Files\PostgreSQL\16\bin`""
   $account = Get-Credential   # バックアップを動かす利用者
   Register-ScheduledTask -TaskName 'FlowHub Backup' -RunLevel Highest `
       -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $arguments) `
       -Trigger (New-ScheduledTaskTrigger -Daily -At 3:00) `
       -Settings (New-ScheduledTaskSettingsSet -StartWhenAvailable) `
       -User $account.UserName -Password $account.GetNetworkCredential().Password
   Start-ScheduledTask -TaskName 'FlowHub Backup'   # 登録した形で動くか、すぐに確かめる
   ```

## 2. ふだんの確かめ

Windows のイベントログ（Application、発生元 `FlowHub Backup`）を、現場の監視の道具で見張ります。

| 見るもの | 意味 |
|---|---|
| ID 1（情報） | 取れた。**1日以上出ていなければ**、タスクが動いていない |
| ID 2（エラー） | 失敗した。わけは文にある。直してから、手で1回流す |

- **WAL が届いているか** も見ます（1 の 3 の `pg_stat_archiver`）。届かないあいだ、PostgreSQL は WAL を手元にため続けるので、DB のディスクがいっぱいになります。スクリプトは、これを知らせません。
- 置き場所の空きも見ます。

## 3. 戻し方

1. **FlowHub を止め、PostgreSQL を止めます**。

   ```powershell
   Stop-Service postgresql-x64-16
   ```

2. **戻す用意** をします。

   ```powershell
   # 決めた時点へ（誤って消した直前など）
   .\Restore-FlowHubDatabase.ps1 -BackupRoot D:\flowhub-backup -DataDirectory 'C:\Program Files\PostgreSQL\16\data' -TargetTime '2026-12-21 10:30:00+09'

   # できるだけ新しい時点へ（ディスクが壊れたときなど）
   .\Restore-FlowHubDatabase.ps1 -BackupRoot D:\flowhub-backup -DataDirectory 'C:\Program Files\PostgreSQL\16\data'
   ```

   - 元のデータは、`data.before-restore-<日時>` に名前を変えて残します。
   - できるだけ新しい時点へ戻すときに、元のデータが読めるなら、起動する前に、`data.before-restore-…\pg_wal` にあって `wal` にないファイル（名前が24文字のもの）を、`wal` に写します。まだ届いていなかった最後の数分も戻せます。

3. **PostgreSQL を起動し、戻しを仕上げます**。WAL を当て終わるのを待ち、外へ出す番号を大きく進めます。**FlowHub を起動する前に、必ず流します**（飛ばすと、戻したあとの報告を、上位が「もう受けた」として捨てます）。

   ```powershell
   Start-Service postgresql-x64-16
   .\Complete-FlowHubRestore.ps1 -Database flowhub -PgBin 'C:\Program Files\PostgreSQL\16\bin'
   ```

   - `-Database` は、FlowHub の接続文字列の `Database` と同じ名前です。パスワードは `pgpass.conf` から読みます（1 の 4。DB の欄が `flowhub` の行も要ります）。
   - 「ほかのつなぎがあります」で断られたら、FlowHub（と、開いている pgAdmin など）を止めて、もう一度流します。
   - 起動しないときは、PostgreSQL のログを見ます。`requested recovery stop point is before consistent recovery point` なら、戻す時刻がフルを取っている最中です。少しあとの時刻で、2 からやり直します。
   - 版の違う PostgreSQL（15 と 16 など）には戻せません。

4. **すぐにフルを1回取ります**（`Start-ScheduledTask -TaskName 'FlowHub Backup'`）。

5. **現物と合わせてから、運転を始めます**（次の節）。

6. 戻ったことを確かめ、要らなくなったら、`data.before-restore-…` を消します。

### 戻したあと、運転を始める前に

DB は過去に戻っても、**現場は戻りません**。戻した時点よりあとに動いたものは、記録と現物が食い違っています。

- FlowHub は停止の状態で始めます（`System:StartOnLaunch` は `false` のまま）。
- **AGV の位置と積んでいるもの**、**消耗品とワークの場所**、**装置とローダーの上** を、画面と現物で見比べて直します。直し終えるまで、スタートを押しません。
- **上位とつないでいるときは、上位の担当に知らせます。** 上位に届く報告の連番が大きく飛ぶので、上位は、問い合わせて今の様子と突き合わせます（[docs/host-protocol.md](../../docs/host-protocol.md)「連番と重なりの扱い」）。
- 「指示の番号を数え直した」という知らせが、AGV ごとに画面に出ることがあります。AGV が受け取った番号に合わせたもので、誤りではありません。渡したのに動いていない AGV は、位置リセットで整えます。

## 4. 戻す手順を試す

戻せるかは、戻してみないとわかりません。**はじめの設定のあと**、**PostgreSQL を入れ替えたとき**、**半年に1回**、現場のサーバーで流します。

```powershell
.\Test-FlowHubRestore.ps1 -PgBin 'C:\Program Files\PostgreSQL\16\bin'
```

一時フォルダーに使い捨ての PostgreSQL（ポート 54329）を作り、「時刻を決めて戻し、番号を進める」「戻した DB からもう一度取り、最後まで戻す」の2つを確かめます。終わったら片付けます。失敗したら終了コード 1 で、調べられるように一時フォルダーを残します。

- これが試すのは **手順とスクリプト** です。現場の本物のバックアップが読めるかは、別の PC の PostgreSQL に「3. 戻し方」で戻して確かめます。
- Linux では、root ではない利用者で流します（PostgreSQL が root を断るため）。

確かめた記録：

| 日 | 環境 | 結果 |
|---|---|---|
| 2026-12-21 | Linux、PostgreSQL 16、PowerShell 7.5 | 2つとも成功 |
| （まだ） | Windows、Windows PowerShell 5.1。イベントログ、フォルダーの権限、`archive_command` の書き方も、ここで初めて確かめる | |
