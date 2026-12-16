# 2ndbot

Second Life Bot System.

using libremetaverse

Chat API

https://mebo.work/

https://openai.com/

https://aistudio.google.com/ (Gemini API)

.settings.xml に gemini_apikey を設定すると、起動時からGeminiで会話します。
gemini_model でモデルを変更できます。(既定値 gemini-3-flash-preview)

ログインすると、.settings.xml の active_group で指定したグループを自動でアクティブにします。(未指定ならNAMIDABASHI（泪橋）、空か none で無効)
起動直後にグループ表示が文字化けしたままになる問題への対処です。

会話の記憶

相手ごとの会話は memory/<UUID>.json に保存され、再起動しても引き継がれます。
直近の会話が24往復を超えると、古い分はGeminiで要約して記憶に畳み込み、直近10往復だけをそのまま残します。
チャットAPIを切り替えても同じ記憶を使います。
「関係を解消」と話しかけると、その相手の記憶は消えます。
memory フォルダはGit管理外です。デプロイで入れ替える場合は引き継いでください。

伝言板・共有メモ・ブラックリスト

仲いい人リストは friends.json（実行ファイルと同じ場所、Git管理外）で管理します。
形式は friends_sample.json を参照してください。ファイルが無い場合は従来の組み込みリストを使います。
編集は再起動なしで反映されます。デプロイで入れ替える場合は引き継いでください。

仲いい人だけが以下を使えます。リスト外の人には共有情報が一切渡りません。

- 伝言: 「○○に伝えて：本文」や「○○によろしく言っといて」と話しかけると預かり、宛先が次に話しかけたときにIMで渡します。配達したら差出人にもIMで知らせます。本文は書いたままの文で、言い換えはしません
- 共有メモ: 「みんなに教えておいて：本文」で登録し、仲いい人が聞いたときに答えます。「共有メモを消して」で自分の分を消せます
- ブラックリスト: 「○○をブラックリストに入れて」「○○をブラックリストから外して」「ブラックリスト見せて」で各自が管理します。自分の伝言と共有メモは、自分のブラックリストの人には届きません。相手のブラックリストに自分が入っている場合も届きません

共有メモは memory/shared.json に保存されます。運用者が外から直接編集して書き足すこともできます。
その場合 AuthorUuid を空文字にすると、仲いい人全員に見える運用者メモになります。
伝言は memory/messages.json、ブラックリストは memory/blacklists.json に保存されます。
個人の会話記憶は共有されません。共有されるのは、明示的に預けられた伝言と共有メモだけです。

```
$ wget https://packages.microsoft.com/config/ubuntu/21.04/packages-microsoft-prod.deb -O packages-microsoft-prod.deb
$ sudo dpkg -i packages-microsoft-prod.deb
$ rm packages-microsoft-prod.deb

$ sudo apt-get update; \
  sudo apt-get install -y apt-transport-https && \
  sudo apt-get update && \
  sudo apt-get install -y dotnet-sdk-6.0

$ dotnet new console -o 2ndbot
$ cd 2ndbot
$ dotnet add package LibreMetaverse

$ copy .setting_sample.xml .settings.xml
$ vim .setting.xml
$ dotnet run

$ dotnet publish
```

## バックアップ

会話記憶（`memory/`）・`friends.json`・`patrol.json`・`log/` はVM上にしかないため、
運用者側から定期的に取得します。`.settings.xml`（認証情報）は含めません（ホワイトリスト方式）。

```
$ BACKUP_DIR=~/tachikawa-backups bash scripts/backup-from-vm.sh
```

保存先は権限700、ファイルは600、直近14世代を保持します。
取得後にsha256で整合性を確認し、失敗した場合は異常終了して古い世代を消しません。
