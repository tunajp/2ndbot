# 2ndbot

Second Life の住人として暮らす BOT です。[LibreMetaverse](https://github.com/cinderblocks/libremetaverse) を使い、LLM（既定は Gemini）で周囲の人と会話します。

できることの概要:

- 公開チャット・IM での会話（相手ごとの会話記憶つき、再起動しても残ります）
- 自然な会話からの行動（「一緒に踊ろう」→ダンスパッドに座る、「踊って見せて」→一人で踊る、など）
- お気に入りの場所への時間帯ごとの定期巡回と、場所ごとの行動候補からの自律行動（うろうろ・座る・立つ・ぼーっとする）
- 仲いい人同士の伝言板・共有メモ・ブラックリスト（明示的に預けられたものだけが共有されます）
- 取扱説明書（ノートカード）の配布と、あやふやな頼み方への正しい言い方の案内
- 意図しない切断・ログイン失敗時の自動再起動（systemd 前提）、ログローテーション、メモリ見守り

## 動作環境

- .NET 11 SDK（ビルド時）／ .NET 11 ランタイム（実行時。自己完結型で発行すればランタイム不要）
- Linux（Ubuntu 24.04 で動作確認）／ Windows。macOS版バイナリもありますが未検証です（下記）。Second Life への UDP 接続ができるネットワークが必要です
  （クラウド VM で動かす場合は、送信 UDP が制限されていない環境を選んでください）

主な依存パッケージ: LibreMetaverse / Betalgo.Ranul.OpenAI / LibNMeCab.IpaDicBin / GalMoji

## インストール

ビルド済みバイナリ（Linux / Windows / macOS）が GitHub Releases にあります。ダウンロードして展開し、`./2ndbot --setup` から始めるのが一番簡単です。自分でビルドする場合は以下。

### macOS版について（未検証）

macOS版（Apple Silicon向け `osx-arm64` / Intel向け `osx-x64`）はビルドのみ確認済みで、実機での動作は未検証です。ボイスまわりのネイティブライブラリが動かない可能性があります。

また、署名・公証をしていないため、そのままではGatekeeperに止められます。使う場合は展開後にターミナルで次を実行してください。

```bash
chmod +x 2ndbot
xattr -dr com.apple.quarantine ./2ndbot
./2ndbot --setup
```

それでも止められたら「システム設定 → プライバシーとセキュリティ」で「このまま開く」を選んでください。


```bash
git clone https://github.com/tunajp/2ndbot.git
cd 2ndbot
cp settings_sample.xml .settings.xml
# .settings.xml を編集してアカウントとAPIキーを設定する（下記）
dotnet run
```

配布用に自己完結型で発行する場合（発行先に .NET ランタイムは不要です）:

```bash
dotnet publish -c Release -r linux-x64 --self-contained true -o publish
# publish/ の中身を実行先へ配置し、.settings.xml 等を同じ場所に置く
```

単一ファイル発行（PublishSingleFile）も使えます。

## まず動かす（最小構成）

1. Second Life のBOT用アカウントを用意します（普段のアカウントとは別がおすすめです）。
2. `./2ndbot --setup` を実行し、質問に答えます（`.settings.xml` が自動で作られます）。手で書く場合は `settings_sample.xml` をコピーして編集します。
3. 会話には Gemini API キーがあると簡単です（Google AI Studio で無料発行）。`.settings.xml` の `<gemini_apikey>` に入れます。無くても起動はしますが、雑談の返事はできません。
4. `./2ndbot`（Windowsは `2ndbot.exe`、ソースからなら `dotnet run`）で起動し、コンソールに `Login success` と出れば成功です。SL内でBOTに話しかけてみてください。
5. 巡回・友達リスト・ダンス等は任意です。--setup がBOTフォルダ（`bots/<firstname>_<lastname>/`）を作ってサンプル一式を置くので、使いたいものだけ中を編集してください。

## 設定

`.settings.xml` は実行ファイルと同じ場所に置きます。BOTごとのファイル（friends.json 等）はBOTフォルダに置きます（後述）。認証情報を含むファイルは権限 600 にし、Git へ入れないでください（`.gitignore` 済みです）。

### .settings.xml（必須）

`settings_sample.xml` をコピーして編集します。主な項目:

| 項目 | 説明 |
| --- | --- |
| `firstname` / `lastname` / `password` | Second Life のアカウント。最近作ったアカウントは lastname を選ぶ場面がなく `Resident` 扱いなので、名前に lastname が付いていない人は `Resident` のままにしてください |
| `start` | ログイン位置（`last` で前回の場所） |
| `nickname` | 呼びかけに反応する名前（複数可） |
| `home` | 帰宅先 `Sim名/X/Y/Z` |
| `bed` | 「休憩」で座るオブジェクトの UUID |
| `gemini_apikey` | 設定すると起動時から Gemini で会話します |
| `gemini_model` | Gemini のモデル名（任意。指定するとそのモデルを先に試します。未指定時は `gemini-3.5-flash-lite` → `gemini-3.1-flash-lite` → `gemini-flash-lite-latest` の順に試し、404・429・503 のときだけ次のモデルへ切り替えます） |
| `openai_apikey` | OpenAI / ChatGPT を使う場合 |
| `openai_model` | ChatGPT のモデル名（任意。指定するとそのモデルを先に試します。未指定時は `gpt-4o-mini` → `gpt-4o` の順に試し、枠切れ・モデルなし・サーバーエラーのときだけ次のモデルへ切り替えます） |
| `active_group` | ログイン時に自動でアクティブにするグループ名（未指定・空・`none` なら設定しません） |
| `owner` | オーナーの名前（`Firstname Lastname` 形式。終了・巡回停止などの強い操作はオーナーのみ） |
| `data_dir` | BOTデータフォルダ（既定 `bots/<firstname>_<lastname>/`） |
| `first_person` | 一人称（既定「ボク」） |

会話 API は、Gemini のキーがあれば Gemini、なければ ChatGPT を使います。

公開チャットで2往復以上話した相手との会話が5分以上途切れ、相手がまだ10m以内にいて周りも静かなときは、1回だけ軽い話題を振ります（定型の話題プールから選び、会話内容や記憶は引用しません）。IMやボイスでは振らず、混雑時・サンドボックス滞在中・ランダム発言OFFのときも振りません。相手の最後の発言が別れ際の挨拶だった場合も引き止めません。

同じ相手から直近で似た質問を繰り返されたときは、結論や条件は変えずに言い回しや説明の構成を変えて答えます（前回の文面をそのまま繰り返しません）。

名前を呼ばれた公開チャットやIMで褒め言葉（「すごい」「えらい」「かわいい」など）を受けると、返事に加えて喜ぶアニメーションで体でも喜びます。他の人同士の会話には反応せず、否定形（「すごくない」など）も対象外で、60秒に1回までです。座っている・踊っている・混雑しておとなしくしている間は出しません。

近くのボイスは約1秒の無音で区切り、短い断片をまとめて最大15秒ずつ送信します。200ms未満の発話はノイズとして捨てます。Gemini キーがある場合、文字起こしには `gemini-transcribe-1`、404・429・503 時は `gemini-3.5-transcribe` を使い、どちらも使えない場合はその発話を諦めます。日本語と BOT の表示名・ニックネームなどを認識のヒントに使います。キーがなければ従来どおり OpenAI を使います。音声はファイル保存しませんが、外部サービスへ送信され、利用枠・料金や各サービスのデータ取扱いが適用されます。キーがない場合は送信しません。ボイスの文字起こし本文や話者の識別情報はログに出しません。

文字起こしは「近くの声」として会話 API にも渡し、近くのテキストチャットで返答します。指名モードでは名前を呼ばれたときだけ、全レスモードでは名前を呼ばれていなくても相手宛てかを判断して返答を見送ることがあります。音声では人名として認識された似た表記・読みの呼びかけにも反応しますが、誤認識する場合があります。指名時は AI の skip 判定を使いません。連発防止のため、返答処理中と処理終了後20秒間は、指名時を含め新しい音声返答を行いません。

音声の会話は直近10往復をメモリ上だけに保持して次の返答に使い、再起動で消えます。話者を特定できないため、発言ごとの話者は同一とは限らず、話者別の記憶や名前付きチャット履歴は使いません。本人を必要とするコマンドや行動も実行しません。`voice: reply` のログで文字起こしの到着、返答不可の理由、API リクエストと応答、返答送信を確認できます。

相槌はマイク入力を停止したままボイスに流します。Gemini では `gemini-decision-1`（404・429・503 時は `gemini-decision-2`）への1リクエストで相槌・BOT 宛てか・返答要否を判定し、返答不要なら会話モデルを呼びません。判定に失敗した場合、相槌を出さず、返答は従来の呼びかけ判定に委ねます。OpenAI では従来どおり別途相槌を判定します。本返答は従来の会話モデルによるテキストチャットのままです。BOTフォルダの `voice/` に `un.wav`（うん）、`unun.wav`（うんうん）、`uun.wav`（うーん？）、`hee.wav`（へぇー！）、`ahaha.wav`（あはは！）、`naruhodo.wav`（なるほどー）を置くと、それぞれ差し替えられます。ファイルごとに、BOTフォルダにない場合は実行ファイル横の `voice/` の同名ファイルを使います。既定ファイルを同梱する場合はリポジトリの `voice/` に置いてビルドしてください。WAV が一つもなければ相槌は再生しません（Gemini では返答要否の判定は行います）。不正なファイルはエラーを出し、別のファイルには置き換えません。対応形式は WAV（PCM など、SoundFlow / MiniAudio がデコードできる形式）です。再生は10秒以上間隔を空け、同じ種類を連続して再生しません。

`voice: backchannel encoded frames=...` はエンコードされたフレーム数で、相手への到達や再生を保証するものではありません。
発話中に出る `voice: capture` は、解析器に届いたフレーム、信号のあるフレーム、発話判定フレーム、切り出し数、文字起こし API の実際の呼び出し回数（フォールバック含む）を順に示します。文字起こし・判定の `api_calls` はそれぞれの累計、返答の `api_attempt` はその返答での試行回数です。モデル名・HTTP 状態・フォールバックも記録します。`channels` は実際の入力チャンネル数、`input_peak` と `mono_peak` は前回ログ以降の入力・モノラル変換後の最大振幅、`rms_max` はモノラル変換後のフレーム単位の最大 RMS です（いずれも正規化値）。`voice: audio segment ready` と `voice: transcription API request` は切り出しと API 処理開始を示します。再生デバイスが停止した場合は、接続中に再初期化を試みます。ボイス有効中は受聴位置が BOT のアバターを追従するようカメラ位置を更新します。

### friends.json（仲いい人リスト）

ルートにある `friends_sample.json` を、BOTフォルダ（`bots/<firstname>_<lastname>/`）へ `friends.json` としてコピーして編集します。ファイルが無い場合は空リストです（伝言等は使えません）。編集は再起動なしで反映されます（壊れた JSON では前の設定を保持します）。

仲いい人だけが伝言・共有メモ・ブラックリストを使えます。リスト外の人には共有情報が一切渡りません。仲いい人には「さん」付けせず呼び捨てで話します。

各エントリに任意で `Reading`（名前の読み方）と `CallName`（呼び方）を書けます。本人が「私のことは○○って呼んで」「名前は○○って読むよ」と教えてくれた場合はそちらが優先され、BOTフォルダの `memory/names.json` にUUIDごとに保存されます（「呼び方を忘れて」で削除、「なんて呼んでる？」で確認）。

### patrol.json（定期巡回と自律行動）

ルートにある `patrol_sample.json` を、BOTフォルダへ `patrol.json` としてコピーして編集します。編集は再起動なしで反映されます。時刻は日本時間（JST）で判定します。

```json
{
  "Enabled": true,
  "JitterMinutes": 5,
  "DefaultPlace": "いつもの場所",
  "Places": [
    { "Name": "いつもの場所", "Sim": "Susukino", "X": 30, "Y": 227, "Z": 24,
      "From": "", "To": "", "Description": "いつもの休憩場所", "Kind": "home", "Actions": ["idle", "loiter", "sit_chair"] },
    { "Name": "ダンスフロア", "Sim": "TokyoMainLand", "X": 19, "Y": 94, "Z": 23,
      "From": "22:00", "To": "00:00",
      "Actions": ["sit_pad", "stand", "loiter", "idle"] }
  ]
}
```

- `From` / `To` は `"HH:mm"`。空なら時間帯なし（`DefaultPlace` として使う場所）。日付跨ぎ（例 `23:00`〜`01:00`）も可
- `JitterMinutes`: 開始時刻のゆらぎ（分）。行動を予測されにくくします
- `Actions`: その場所でできることの候補。会話中でないときに数分おきに気分で選びます
  - `loiter`: 周辺をうろうろする
  - `sit_pad`: 近くのダンスパッド（名前に Dance を含むオブジェクト）に座ってみんなと踊る
  - `sit_chair`: 近くの椅子（Chair / Stool / Bench / Sofa を名前に含むオブジェクト）に座る
  - `build`: サンドボックス（Kind が sandbox）で小さなオブジェクトを作る。区画の作成権限を確認してから、臨時属性・自己消滅スクリプト付きで作る
  - `stand`: 立つ
  - `idle`: ぼーっとする
- 会話中・ダンス中・追従中は行動を切り替えません。手動テレポートの後は 30 分間巡回を止めます
- 巡回先はチャットからは追加・変更できません（運用者がファイルを編集する形のみ）。「（nickname）巡回止めて」「（nickname）巡回再開」はオーナーのみ

## 会話と行動

- 相手ごとの会話は `bots/<firstname>_<lastname>/memory/<UUID>.json` に保存されます。24 往復を超えると古い分は Gemini で要約して畳み込み、直近 10 往復を残します。「関係を解消」でその相手の記憶は消えます
- 自然な会話からの行動: 公開チャットで誘われると、自分の意思で行動を選ぶことがあります（ダンスパッドに座る／一人で踊る／うろうろ／立つ／止まる／休む）。毎回即座に応じるわけではありません。IM では行動しません。テレポート・終了などの強い操作は自然文では実行されません
- 定型コマンド（「（nickname）マニュアル」で説明書ノートカードを配布。コマンドは nickname を前につけて呼びかけます）: うろうろ、踊る、休憩、立って、止まって、おいで、テレポ、帰って、グループ、ランダム発言 ON/OFF、巡回止めて／再開、終了（オーナーのみ）など
- あやふやな頼み方をされたら、実行したふりをせず正しい言い方を 1 つだけ優しく教えます

伝言・共有メモ・ブラックリスト（仲いい人のみ）:

- 伝言: 「○○に伝えて：本文」「○○によろしく言っといて」で預かり、宛先が次に話しかけたときに IM で渡します。本文は書いたまま渡し、言い換えはしません
- 共有メモ: 「みんなに教えておいて：本文」で登録。「共有メモを消して」で自分の分を消せます
- ブラックリスト: 「○○をブラックリストに入れて／から外して」「ブラックリスト見せて」。自分の伝言と共有メモは、自分のブラックリストの人にも、相手のブラックリストに自分が入っている場合にも届きません

保存先: BOTフォルダ内の `memory/shared.json`（共有メモ）/ `memory/messages.json`（伝言）/ `memory/blacklists.json`。運用者が外から直接編集して書き足すこともできます（共有メモは `AuthorUuid` を空文字にすると仲いい人全員に見える運用者メモになります）。個人の会話記憶は共有されません。

## ログと状態ファイル

BOTフォルダ内の `log/` の下に記録されます（デプロイ・バックアップの引き継ぎ対象）:

- `log/<firstname>_<lastname>/chat.txt`: 周囲チャット（時刻は UTC）
- `log/<firstname>_<lastname>/<相手>.txt`: IM の受信分（返信はジャーナル／コンソールに出ます）
- `log/stats.json`: ログイン・切断の回数と最終時刻
- `log/memory.json`: メモリ使用量の記録（500MB 超や急増で警告を出します）
- `log/disk.json`: ディスク使用量の記録（1時間ごとに総容量・空き容量と `log/`・`memory/` のサイズを記録し、空きが10%未満または1GB未満で警告を出します）
- ログファイルは 5MB を超えると 3 世代でローテーションします

## 常駐運用（systemd の例）

```ini
[Unit]
Description=2ndbot
After=network-online.target

[Service]
User=tachikawa
WorkingDirectory=/opt/2ndbot
ExecStart=/opt/2ndbot/2ndbot
Restart=on-failure
RestartSec=30
MemoryMax=700M

[Install]
WantedBy=multi-user.target
```

意図しない切断やログイン失敗では異常終了するので systemd が再起動します。「（nickname）終了」のときだけ正常終了します。ログイン失敗が短時間に繰り返される場合は再起動ループを止めます。

デプロイでフォルダを入れ替える場合は、`.settings.xml` と `bots/` フォルダを引き継いでください。

## バックアップ

BOTフォルダ（`bots/`）は実行先にしかないため、運用者側から定期的に取得します。`.settings.xml`（認証情報）は含めません（ホワイトリスト方式）。

```bash
BACKUP_DIR=~/tachikawa-backups bash scripts/backup-from-vm.sh
```

保存先は権限 700、ファイルは 600、直近 14 世代を保持します。取得後に sha256 で整合性を確認し、失敗した場合は異常終了して古い世代を消しません。

## 複数BOT運用とデータフォルダ

`.settings.xml` に `<bot>` を複数書くと、複数BOTを同時に運用できます
(`settings_sample.xml` 参照)。起動中に `.settings.xml` を書き換えると、
再起動なしで反映されます。`<bot>` を追加するとそのBOTだけログインし、
削除するとそのBOTだけログアウトして止まり（データフォルダは残ります）、
内容を変えるとそのBOTだけ再起動します。編集途中の壊れた内容や
必須項目の欠けた内容では、現状を維持してログに残します。BOTごとのデータは既定で
`bots/<firstname>_<lastname>/` に分離され、`<data_dir>` で変更できます。
フォルダ内には `friends.json` (仲いい人)、`patrol.json` (巡回)、
`dances.json` (ダンス一覧、`dances_sample.json` 参照)、`prompt.txt`
(システムプロンプト、`{name}` 置換可、`prompt_sample.txt` 参照)、
`notecard.txt` (取扱説明書)、`gestures.json` (キーワード反応・ランダムジェスチャー、`gestures_sample.json` 参照)、`memory/` (会話記憶・伝言板)、`log/` を置きます。
ファイルが無い項目は汎用の既定動作になります。
サンプル類（`*_sample.*`）はルートに置いてあります。手動セットアップでは、
使いたいものをBOTフォルダへコピーし、`_sample` を外した名前
（`prompt.txt` / `examples.txt` / `dances.json` / `friends.json` / `patrol.json`）
にして編集してください。ルートに置いたままでは読み込まれません。

旧配置 (実行ファイル直下にデータがある構成) から移行する場合、旧ログ
`log/<firstname>_<lastname>/` があるBOTだけ、起動時に旧データを新しい
フォルダへコピーします。元のデータは削除されません。

### 置換できる書き方

`prompt.txt` と `examples.txt` では、次の書き方が実際の値に置き換わります。

- `{name}`: BOTの呼び名 (nicknameの先頭)
- `{first_person}`: 一人称 (`.settings.xml` の `<first_person>`、未指定なら「ボク」)
- `{call_name}`: 話し相手の呼び方 (仲いい人は呼び捨て、それ以外は「さん」付け)。`examples.txt` のみ
- `{call_name_raw}`: 話し相手の名前そのまま。`examples.txt` のみ

`examples.txt` は会話の見本で、1行1発言、`user: ...` / `assistant: ...`
の形式です (`examples_sample.txt` 参照)。置かなければ汎用の見本が使われます。

## テスト

単体テストは `tests/` に分離してあります（xUnit v3、実行ファイルとして直接回します）。
PRを出す前に、単体テストが通ることを確認してください。PR時にもGitHub Actionsで同じテストが回ります。

```bash
dotnet run --project tests/2ndbot.Tests.csproj -c Release -- -trait- "Category=Integration"
```

環境依存の統合テスト（WebRTCループバック等）は `Category=Integration` として分離してあり、
上のコマンドでは実行されません。全部回す場合は `-trait-` を外してください。

テストはカバレッジ率ではなく、過去に壊れたところと壊れると困るところ
（伝言・ブラックリストの可否、巡回スケジュール、名前の整形、ボイス判定など）から固めます。
