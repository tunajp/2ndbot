using System.Xml.Linq;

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
        string Language = "ja") {
        // 同一BOTの判定キー。名前を変えたら「削除+追加」になる。
        public string Key => (this.Firstname + "_" + this.Lastname).ToLowerInvariant();
        public string DisplayName => this.Firstname + " " + this.Lastname;
        public List<string> NicknameList =>
            this.Nicknames.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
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
            var result = new List<BotConfig>();
            var seen = new HashSet<string>();
            foreach (XElement bot in xml.Elements("bot")) {
                string? firstname = bot.Element("firstname")?.Value;
                string? lastname = bot.Element("lastname")?.Value;
                string? password = bot.Element("password")?.Value;
                string? owner = bot.Element("owner")?.Value;
                var nicknames = bot.Elements("nickname")
                    .Select(n => n.Value.ToLowerInvariant())
                    .Where(n => n.Length > 0)
                    .ToList();
                if (string.IsNullOrEmpty(firstname) || string.IsNullOrEmpty(lastname)
                    || string.IsNullOrEmpty(password) || string.IsNullOrEmpty(owner)
                    || nicknames.Count == 0) {
                    throw new InvalidDataException(
                        "Required fields are not set (firstname,lastname,password,nickname,owner in .settings.xml)");
                }
                var config = new BotConfig(
                    firstname, lastname, password,
                    bot.Element("start")?.Value ?? "last",
                    string.Join(",", nicknames),
                    bot.Element("home")?.Value,
                    bot.Element("bed")?.Value,
                    bot.Element("openai_apikey")?.Value,
                    bot.Element("gemini_apikey")?.Value,
                    bot.Element("gemini_model")?.Value,
                    bot.Element("openai_model")?.Value,
                    bot.Element("script")?.Value,
                    bot.Element("active_group")?.Value,
                    owner,
                    bot.Element("data_dir")?.Value,
                    bot.Element("first_person")?.Value,
                    Lang.Normalize(bot.Element("language")?.Value));
                if (!seen.Add(config.Key)) {
                    throw new InvalidDataException(
                        "Duplicate bot in .settings.xml: " + config.DisplayName);
                }
                result.Add(config);
            }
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
