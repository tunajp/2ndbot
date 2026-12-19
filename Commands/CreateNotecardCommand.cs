using LibreMetaverse;
using LibreMetaverse.Assets;

namespace SecondBot.Client {
    public class CreateNotecardCommand : Command {

        private readonly BotData botData;
        private readonly string displayName;

        public CreateNotecardCommand(MyClient mclient, BotData botData, string displayName) {
            this.mclient = mclient;
            this.botData = botData;
            this.displayName = displayName;
        }

        public override async void Execute(UUID fromUUID, string fromName, string message, int type)
        {
            string notecardPath = File.Exists(this.botData.NotecardPath) ? this.botData.NotecardPath : "notecard_sample.txt";
            if (!File.Exists(notecardPath)) {
                    string mes = "Notecardのファイルが見つかりません。";
                    this.mclient.Say(fromUUID, mes, 0, type);
                    return;
            }
            string fileData;
            try {
                fileData = File.ReadAllText(notecardPath).Replace("{name}", this.displayName);
            } catch (Exception ex) {
                    string mes = "Notecardのファイル読み込みに失敗しました。" + ex.Message;
                    this.mclient.Say(fromUUID, mes, 0, type);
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
                notecard_message = ex.Message;
            }

            if (finalUploadSuccess) {
                string mes = notecardItemID.ToString();
                this.mclient.Say(fromUUID, mes, 0, type);

                this.giveItem(notecardItemID, fromUUID, fromName);
                this.deleteItem(notecardItemID);
            } else {
                string mes = notecard_message;
                this.mclient.Say(fromUUID, mes, 0, type);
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