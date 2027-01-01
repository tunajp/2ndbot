using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LibreMetaverse;

namespace SecondBot.Client {
    // プロフィール管理 (profile.json、2027-01-01 つな発案)。
    //
    // BOTフォルダの profile.json で、自分のSecond Lifeプロフィール
    // (自己紹介文・プロフィールURL・FirstLife文・言語/スキル/
    // やりたいこと) を管理する。greet.json / event-crowd.json と
    // 同じ作法: 再起動なしで読み直し、壊れたJSONでは適用しない
    // (サーバー側の現行プロフィールを保持する)。
    //
    // profile.json がなければ何もしない (公開版既定オフ)。
    // 管理項目は全て任意で、書かれていない項目は現行値を保持する。
    // 空文字列を書けばその項目を空にできる (「書かない=保持」と
    // 区別する)。更新は必ず先に自分の現行プロフィールを取得し、
    // 指定された項目だけ差し替えて送る。空の構造体を送って
    // 指定外の項目 (画像・パートナー等) を潰すことはしない。
    // プロフィール画像は対象外 (新規アップロードにはJ2K
    // エンコードが別途必要)。
    class ProfileConfig {
        public string? AboutText;
        public string? ProfileUrl;
        public string? FirstLifeText;
        public string? LanguagesText;
        public string? SkillsText;
        public string? WantToText;
        public uint? SkillsMask;
        public uint? WantToMask;

        public bool HasPropertiesChange =>
            this.AboutText != null || this.ProfileUrl != null || this.FirstLifeText != null;
        public bool HasInterestsChange =>
            this.LanguagesText != null || this.SkillsText != null || this.WantToText != null
            || this.SkillsMask != null || this.WantToMask != null;

        internal static ProfileConfig FromJson(string json) {
            var config = new ProfileConfig();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("profile.json root is not an object");
            foreach (var prop in doc.RootElement.EnumerateObject()) {
                if (prop.Name.StartsWith("_")) continue;
                switch (prop.Name) {
                    case "aboutText" when prop.Value.ValueKind == JsonValueKind.String:
                        config.AboutText = prop.Value.GetString() ?? "";
                        break;
                    case "profileUrl" when prop.Value.ValueKind == JsonValueKind.String:
                        config.ProfileUrl = prop.Value.GetString() ?? "";
                        break;
                    case "firstLifeText" when prop.Value.ValueKind == JsonValueKind.String:
                        config.FirstLifeText = prop.Value.GetString() ?? "";
                        break;
                    case "languagesText" when prop.Value.ValueKind == JsonValueKind.String:
                        config.LanguagesText = prop.Value.GetString() ?? "";
                        break;
                    case "skillsText" when prop.Value.ValueKind == JsonValueKind.String:
                        config.SkillsText = prop.Value.GetString() ?? "";
                        break;
                    case "wantToText" when prop.Value.ValueKind == JsonValueKind.String:
                        config.WantToText = prop.Value.GetString() ?? "";
                        break;
                    case "skillsMask" when prop.Value.ValueKind == JsonValueKind.Number
                            && prop.Value.TryGetUInt32(out uint skills):
                        config.SkillsMask = skills;
                        break;
                    case "wantToMask" when prop.Value.ValueKind == JsonValueKind.Number
                            && prop.Value.TryGetUInt32(out uint want):
                        config.WantToMask = want;
                        break;
                }
            }
            return config;
        }

        internal static string ContentHash(string text) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // 現行プロフィールへ設定を差し替える純粋ロジック。
    // 送信すべき差分があるかどうかもここで判定する。
    static class ProfileMerge {
        // プロフィール側。merged は現行値のコピーに指定項目だけ
        // 上書きしたもの。changed には実際に値が変わる項目名が入る。
        internal static (Avatar.AvatarProperties Merged, List<string> Changed)
                MergeProperties(Avatar.AvatarProperties current, ProfileConfig config) {
            var merged = current;
            var changed = new List<string>();
            if (config.AboutText != null
                    && !string.Equals(merged.AboutText ?? "", config.AboutText, StringComparison.Ordinal)) {
                merged.AboutText = config.AboutText;
                changed.Add("aboutText");
            }
            if (config.ProfileUrl != null
                    && !string.Equals(merged.ProfileURL ?? "", config.ProfileUrl, StringComparison.Ordinal)) {
                merged.ProfileURL = config.ProfileUrl;
                changed.Add("profileUrl");
            }
            if (config.FirstLifeText != null
                    && !string.Equals(merged.FirstLifeText ?? "", config.FirstLifeText, StringComparison.Ordinal)) {
                merged.FirstLifeText = config.FirstLifeText;
                changed.Add("firstLifeText");
            }
            return (merged, changed);
        }

        internal static (Avatar.Interests Merged, List<string> Changed)
                MergeInterests(Avatar.Interests current, ProfileConfig config) {
            var merged = current;
            var changed = new List<string>();
            if (config.LanguagesText != null
                    && !string.Equals(merged.LanguagesText ?? "", config.LanguagesText, StringComparison.Ordinal)) {
                merged.LanguagesText = config.LanguagesText;
                changed.Add("languagesText");
            }
            if (config.SkillsText != null
                    && !string.Equals(merged.SkillsText ?? "", config.SkillsText, StringComparison.Ordinal)) {
                merged.SkillsText = config.SkillsText;
                changed.Add("skillsText");
            }
            if (config.WantToText != null
                    && !string.Equals(merged.WantToText ?? "", config.WantToText, StringComparison.Ordinal)) {
                merged.WantToText = config.WantToText;
                changed.Add("wantToText");
            }
            if (config.SkillsMask != null && merged.SkillsMask != config.SkillsMask.Value) {
                merged.SkillsMask = config.SkillsMask.Value;
                changed.Add("skillsMask");
            }
            if (config.WantToMask != null && merged.WantToMask != config.WantToMask.Value) {
                merged.WantToMask = config.WantToMask.Value;
                changed.Add("wantToMask");
            }
            return (merged, changed);
        }
    }

    class ProfileConfigStore {
        readonly string path;
        ProfileConfig? current;
        string currentHash = "";
        readonly ConfigReloadGate reloadGate = new ConfigReloadGate();

        public ProfileConfigStore(string path) { this.path = path; }

        // ファイルが無い・壊れている場合は null (適用しない)。
        // 正常に読めた場合だけ CurrentHash が内容ハッシュになる。
        public string CurrentHash => this.current == null ? "" : this.currentHash;

        public ProfileConfig? Current {
            get {
                DateTime currentMtime = DateTime.MinValue;
                long size = -1;
                try {
                    var stat = ConfigReloadGate.Stat(this.path);
                    if (stat == null) {
                        this.current = null;
                        this.currentHash = "";
                        this.reloadGate.Reset();
                        return null;
                    }
                    (currentMtime, size) = stat.Value;
                    if (this.reloadGate.ShouldAttempt(currentMtime, size, DateTime.UtcNow)) {
                        string text = File.ReadAllText(this.path);
                        this.current = ProfileConfig.FromJson(text);
                        this.currentHash = ProfileConfig.ContentHash(text);
                        this.reloadGate.Succeeded(currentMtime, size);
                        Console.WriteLine("profile: config loaded"
                            + " about=" + (this.current.AboutText != null ? "set" : "keep")
                            + " url=" + (this.current.ProfileUrl != null ? "set" : "keep")
                            + " firstLife=" + (this.current.FirstLifeText != null ? "set" : "keep")
                            + " interests=" + (this.current.HasInterestsChange ? "set" : "keep"));
                    }
                } catch (Exception ex) {
                    // 壊れた設定では適用しない (現行プロフィールを保持)。
                    this.current = null;
                    this.currentHash = "";
                    if (this.reloadGate.Failed(currentMtime, size, DateTime.UtcNow))
                        Console.WriteLine("profile: config load failed, not applying: " + ex.GetType().Name);
                }
                return this.current;
            }
        }
    }
}
