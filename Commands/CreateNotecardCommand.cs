using LibreMetaverse;
using LibreMetaverse.Assets;

namespace SecondBot.Client {
    public class CreateNotecardCommand : Command {

        private readonly BotData botData;
        private readonly string displayName;
        private readonly Lang? lang;

        public CreateNotecardCommand(MyClient mclient, BotData botData, string displayName, Lang? lang = null) {
            this.mclient = mclient;
            this.botData = botData;
            this.displayName = displayName;
            this.lang = lang;
        }

        // 相手へ言う文面。アイテムIDや例外メッセージ等の内部情報は
        // 絶対に含めない (issue #168)。言語ファイルにキーが無い・
        // lang 未指定のときは日英の固定文へ落とす。
        internal static string ManualReplyText(Lang? lang, string language,
                bool success, string displayName) {
            string key = success ? "reply.manual_give" : "reply.manual_failed";
            string fallback = language == "en"
                ? (success
                    ? "Here's " + displayName + "'s manual. It covers messages and shared notes too."
                    : "Sorry, I couldn't hand you the manual just now. Wait a little and ask me again, please.")
                : (success
                    ? displayName + "の取扱説明書を渡すね。伝言とか共有メモの使い方も載ってるよ。"
                    : "ごめん、説明書をうまく渡せなかったや。少し待ってもう一度言ってみてね。");
            if (lang == null) return fallback;
            string template = lang.GetFor(language, key);
            if (template == key) return fallback;
            try {
                return string.Format(template, displayName);
            } catch (FormatException) {
                return fallback;
            }
        }

        public override void Execute(UUID fromUUID, string fromName, string message, int type)
        {
            this.Execute(fromUUID, fromName, message, type, null);
        }

        // requestedLanguage があれば明示要求 (「日本語の説明書」等) として優先し、
        // 無ければ発言から言語判別する (日本語文字があれば日本語版、それ以外は英語版)。
        public async void Execute(UUID fromUUID, string fromName, string message, int type,
                string? requestedLanguage)
        {
            // async void の例外漏れでプロセスを落とさないよう全体を守る。
            try {
                await this.ExecuteAsync(fromUUID, fromName, message, type,
                    requestedLanguage);
            } catch (Exception ex) {
                Console.WriteLine("notecard: failed stage=unexpected error="
                    + ex.GetType().Name);
                try {
                    this.mclient.Say(fromUUID,
                        ManualReplyText(this.lang,
                            NotecardLanguage.Detect(message, this.displayName),
                            false, this.displayName), 0, type);
                } catch {
                    // 返答自体が失敗しても例外は外へ出さない
                }
            }
        }

        private async Task ExecuteAsync(UUID fromUUID, string fromName,
                string message, int type, string? requestedLanguage)
        {
            string? requested = requestedLanguage ?? (this.lang == null ? null
                : NotecardLanguage.Requested(message,
                    this.lang.Keywords("manualJaCommand"),
                    this.lang.Keywords("manualEnCommand")));
            string language = requested
                ?? NotecardLanguage.Detect(message, this.displayName);
            var (notecardPath, delivered, fromBotFolder) = NotecardLanguage.ResolvePath(
                language, this.botData.DirectoryPath,
                new[] { Path.Combine(AppContext.BaseDirectory, "samples"),
                    Path.Combine(Directory.GetCurrentDirectory(), "samples"),
                    AppContext.BaseDirectory, Directory.GetCurrentDirectory() });
            // 診断ログ: 相手の名前・UUIDは出さない。
            Console.WriteLine("notecard: language=" + delivered
                + " source=" + (requested != null ? "requested" : "detected")
                + " file=" + (fromBotFolder ? "bot" : "bundled")
                + (delivered != language ? " fallbackFrom=" + language : ""));
            if (notecardPath == null) {
                    // 詳細はログのみ。相手には生エラーを出さない。
                    Console.WriteLine("notecard: failed stage=missing language=" + delivered);
                    this.mclient.Say(fromUUID,
                        ManualReplyText(this.lang, delivered, false, this.displayName), 0, type);
                    return;
            }
            string fileData;
            try {
                fileData = File.ReadAllText(notecardPath)
                        .Replace("{name}", this.displayName)
                        .Replace("{version}", AppVersion.Version);
            } catch (Exception ex) {
                    Console.WriteLine("notecard: failed stage=read language=" + delivered
                        + " error=" + ex.GetType().Name);
                    this.mclient.Say(fromUUID,
                        ManualReplyText(this.lang, delivered, false, this.displayName), 0, type);
                    return;
            }
            AssetNotecard notecard = new AssetNotecard
            {
                BodyText = fileData
            };
            notecard.Encode();

            bool finalUploadSuccess = false;
            string notecard_message = "";
            UUID notecardItemID = UUID.Zero, notecardAssetID = UUID.Zero;
            try {
                using var cts = new System.Threading.CancellationTokenSource(Constants.NOTECARD_CREATE_TIMEOUT * 3);
                InventoryItem item = await this.mclient.Inventory.CreateItemAsync(
                    this.mclient.Inventory.FindFolderForType(AssetType.Notecard),
                    "2ndbotManual", "created by 2ndbot " + DateTime.Now, AssetType.Notecard,
                    UUID.Random(), InventoryType.Notecard, PermissionMask.All, cts.Token);
                if (item == null) {
                    notecard_message = "Notecard item creation failed";
                } else {
                    AssetNotecard empty = new AssetNotecard { BodyText = "\n" };
                    empty.Encode();
                    var first = await this.mclient.Inventory.RequestUploadNotecardAssetAsync(
                        empty.AssetData, item.UUID, cts.Token);
                    notecardItemID = first.Item3;
                    notecardAssetID = first.Item4;
                    notecard_message = first.Item2 ?? "Unknown error uploading notecard asset";
                    if (first.Item1) {
                        var second = await this.mclient.Inventory.RequestUploadNotecardAssetAsync(
                            notecard.AssetData, item.UUID, cts.Token);
                        notecardItemID = second.Item3;
                        notecardAssetID = second.Item4;
                        finalUploadSuccess = second.Item1;
                        notecard_message = second.Item2 ?? "Unknown error uploading notecard asset";
                    }
                }
            } catch (Exception ex) {
                notecard_message = ex.GetType().Name;
            }

            if (finalUploadSuccess) {
                // アイテムIDは言わない (issue #168)。渡した旨の定型文だけ。
                Console.WriteLine("notecard: delivered language=" + delivered);
                this.mclient.Say(fromUUID,
                    ManualReplyText(this.lang, delivered, true, this.displayName), 0, type);

                this.giveItem(notecardItemID, fromUUID, fromName);
                this.deleteItem(notecardItemID);
            } else {
                Console.WriteLine("notecard: failed stage=upload language=" + delivered
                    + " error=" + notecard_message);
                this.mclient.Say(fromUUID,
                    ManualReplyText(this.lang, delivered, false, this.displayName), 0, type);
                return;
            }
        }

        private void giveItem(UUID uuid, UUID fromUUID, string fromName) {
            InventoryManager Manager = this.mclient.Inventory;
            Manager.GiveItem(uuid, "manual", AssetType.Notecard, fromUUID, true);
        }

        private void deleteItem(UUID uuid) {
            // TODO:消えない・・・
            this.mclient.Inventory.MoveFolder(uuid, this.mclient.Inventory.FindFolderForType(FolderType.Trash));
        }
    }
}