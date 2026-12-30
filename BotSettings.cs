using System.Xml.Linq;
using LibreMetaverse;

namespace SecondBot.Client {
    // .settings.xml の <bot> 1件分。パスワード・APIキーを含むので
    // ログには出さないこと (名前だけ出す)。
    public record BotConfig(
        string Firstname,
        string Lastname,
        string Password,
        string Start,
        string Nicknames, // 小文字化してカンマ連結
        string? Home,
        string? Bed,
        string? OpenaiApikey,
        string? GeminiApikey,
        string? GeminiModel,
        string? OpenaiModel,
        string? Script,
        string? ActiveGroup,
        string Owner,
        string? DataDir,
        string? FirstPerson,
        string Language = "ja",
        string IntentMode = "tag",
        UUID? OwnerUuid = null) {
        // 同一BOTの判定キー。名前を変えたら「削除+追加」になる。
        public string Key => (this.Firstname + "_" + this.Lastname).ToLowerInvariant();
        public string DisplayName => this.Firstname + " " + this.Lastname;
        // 設定された呼び名に加え、firstname (アカウント名) と
        // フルネーム (lastnameがResidentでない場合) は常に呼び名として扱う。
        // オーナーが日本語の呼び名だけ設定していても、英語話者が
        // アカウント名で呼べば反応するため。先頭は設定の先頭のまま
        // (表示・説明書の {name} 等に使われる)。
        public List<string> NicknameList =>
            BuildNicknameList(this.Firstname, this.Lastname,
                this.Nicknames.Split(',', StringSplitOptions.RemoveEmptyEntries));

        internal static List<string> BuildNicknameList(
                string firstname, string lastname, IEnumerable<string> configured) {
            var result = new List<string>();
            void Add(string? name) {
                string n = (name ?? "").Trim().ToLowerInvariant();
                if (n.Length > 0 && !result.Contains(n)) result.Add(n);
            }
            foreach (string name in configured) Add(name);
            Add(firstname);
            if (!string.IsNullOrWhiteSpace(lastname)
                    && !lastname.Equals("Resident", StringComparison.OrdinalIgnoreCase)) {
                Add(firstname + " " + lastname);
            }
            return result;
        }
    }

    public record SettingsDiff(
        List<BotConfig> Added,
        List<BotConfig> Removed,
        List<BotConfig> Changed);

    public static class BotSettings {
        // XML文字列を解析する。壊れている・必須項目が欠けている・
        // 同じBOTが重複している場合は例外を投げ、呼び出し側は
        // 現状維持する (編集途中のファイルで全員落とさないため)。
        public static List<BotConfig> Parse(string xmlText) {
            XElement xml = XElement.Parse(xmlText);
            // 正は <settings> (SetupWizard と同梱サンプル)。
            // 既存の設定ファイルには <bots> ルートのものがあるため、
            // どちらも正当なルートとして受け付ける。
            if (!xml.Name.LocalName.Equals("settings", StringComparison.OrdinalIgnoreCase)
                    && !xml.Name.LocalName.Equals("bots", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Root element must be <settings> or <bots> in .settings.xml");
            var result = new List<BotConfig>();
            var seen = new HashSet<string>();
            // 名前空間付き <bot> も拾う (LocalName で見る)。大文字 <BOT> や
            // 空要素で0件になった場合は下で不正として弾く (全BOT停止防止)。
            XElement? Child(XElement parent, string name) =>
                parent.Elements().FirstOrDefault(
                    e => e.Name.LocalName == name);
            foreach (XElement bot in xml.Elements()
                    .Where(e => e.Name.LocalName == "bot")) {
                string? firstname = Child(bot, "firstname")?.Value.Trim();
                string? lastname = Child(bot, "lastname")?.Value.Trim();
                string? password = Child(bot, "password")?.Value;
                string? owner = Child(bot, "owner")?.Value.Trim();
                var nicknames = bot.Elements()
                    .Where(e => e.Name.LocalName == "nickname")
                    .Select(n => n.Value.Trim().ToLowerInvariant())
                    .Where(n => n.Length > 0)
                    .ToList();
                if (string.IsNullOrWhiteSpace(firstname) || string.IsNullOrWhiteSpace(lastname)
                    || string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(owner)
                    || nicknames.Count == 0) {
                    throw new InvalidDataException(
                        "Required fields are not set (firstname,lastname,password,nickname,owner in .settings.xml)");
                }
                string intentMode = (Child(bot, "intent_mode")?.Value ?? "").Trim().ToLowerInvariant();
                if (intentMode.Length == 0) intentMode = "tag";
                if (intentMode is not ("tag" or "auto" or "decision"))
                    throw new InvalidDataException("intent_mode must be tag, auto, or decision.");
                string? ownerUuidText = Child(bot, "owner_uuid")?.Value.Trim();
                UUID? ownerUuid = null;
                if (!string.IsNullOrEmpty(ownerUuidText)) {
                    if (UUID.TryParse(ownerUuidText, out UUID parsedOwner) && parsedOwner != UUID.Zero)
                        ownerUuid = parsedOwner;
                    else
                        Console.WriteLine("security: invalid owner_uuid for "
                            + firstname + " " + lastname
                            + "; falling back to owner name");
                }
                string? Optional(string name) {
                    string? v = Child(bot, name)?.Value.Trim();
                    return string.IsNullOrEmpty(v) ? null : v;
                }
                var config = new BotConfig(
                    firstname, lastname, password,
                    Optional("start") ?? "last",
                    string.Join(",", nicknames),
                    Optional("home"),
                    Optional("bed"),
                    Optional("openai_apikey"),
                    Optional("gemini_apikey"),
                    Optional("gemini_model"),
                    Optional("openai_model"),
                    Optional("script"),
                    Optional("active_group"),
                    owner,
                    Optional("data_dir"),
                    Optional("first_person"),
                    Lang.Normalize(Child(bot, "language")?.Value),
                    intentMode, ownerUuid);
                if (!seen.Add(config.Key)) {
                    throw new InvalidDataException(
                        "Duplicate bot in .settings.xml: " + config.DisplayName);
                }
                result.Add(config);
            }
            // <bot> が0件 (大文字・空要素・名前空間の付け間違い等) は
            // 「全BOT削除」ではなく不正として現状維持させる (issue #200)。
            if (result.Count == 0)
                throw new InvalidDataException(
                    "No <bot> element in .settings.xml");
            return result;
        }

        // 旧設定と新設定の差分。Changed は新設定側を返す。
        // record の等価比較で全項目 (パスワード含む) を比べるが、
        // どの項目が変わったかは外に出さない。
        public static SettingsDiff Diff(List<BotConfig> oldConfigs, List<BotConfig> newConfigs) {
            var oldByKey = oldConfigs.ToDictionary(c => c.Key);
            var newByKey = newConfigs.ToDictionary(c => c.Key);
            var added = newConfigs.Where(c => !oldByKey.ContainsKey(c.Key)).ToList();
            var removed = oldConfigs.Where(c => !newByKey.ContainsKey(c.Key)).ToList();
            var changed = newConfigs
                .Where(c => oldByKey.TryGetValue(c.Key, out var old) && old != c)
                .ToList();
            return new SettingsDiff(added, removed, changed);
        }
    }
}
