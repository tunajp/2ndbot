# 2ndbot

Second Life Bot System.

using libremetaverse

Chat API

https://mebo.work/

https://openai.com/

https://aistudio.google.com/ (Gemini API)

.settings.xml に gemini_apikey を設定すると、起動時からGeminiで会話します。
gemini_model でモデルを変更できます。(既定値 gemini-3-flash-preview)

会話の記憶

相手ごとの会話は memory/<UUID>.json に保存され、再起動しても引き継がれます。
直近の会話が24往復を超えると、古い分はGeminiで要約して記憶に畳み込み、直近10往復だけをそのまま残します。
チャットAPIを切り替えても同じ記憶を使います。
「関係を解消」と話しかけると、その相手の記憶は消えます。
memory フォルダはGit管理外です。デプロイで入れ替える場合は引き継いでください。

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
