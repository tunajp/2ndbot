namespace SecondBot.Client {
    // 説明書ノートカードの言語振り分け。
    // 相手の発言にひらがな・カタカナ・漢字があれば日本語版、
    // それ以外は英語版を渡す。明示要求 (「日本語の説明書」/
    // "manual in english" 等) があればそちらを優先する。
    public static class NotecardLanguage {
        // BOTの呼び名 (漢字を含むことがある) は判別の邪魔になるので
        // 取り除いてから見る。記号のみ・空は英語扱い。
        internal static string Detect(string? message, string? botName = null) {
            string text = message ?? "";
            if (!string.IsNullOrEmpty(botName)) {
                text = text.Replace(botName, "", StringComparison.OrdinalIgnoreCase);
            }
            foreach (char c in text) {
                if ((c >= '぀' && c <= 'ゟ')      // ひらがな
                    || (c >= '゠' && c <= 'ヿ')   // カタカナ
                    || (c >= '一' && c <= '鿿')   // 漢字
                    || (c >= 'ｦ' && c <= 'ﾝ')) { // 半角カタカナ
                    return "ja";
                }
            }
            return "en";
        }

        // 明示要求キーワードに当たればその言語、当たらなければ null。
        internal static string? Requested(string? message,
                IEnumerable<string> jaKeywords, IEnumerable<string> enKeywords) {
            string text = (message ?? "").ToLowerInvariant();
            foreach (string k in jaKeywords) {
                if (k.Length > 0 && text.Contains(k.ToLowerInvariant())) return "ja";
            }
            foreach (string k in enKeywords) {
                if (k.Length > 0 && text.Contains(k.ToLowerInvariant())) return "en";
            }
            return null;
        }

        // 候補が使えるか。空・読めない候補は飛ばして同梱版へ落とす
        // (issue #200)。中身は読まず、開けることと長さだけ見る。
        internal static bool IsUsable(string path) {
            try {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0) return false;
                using var stream = new FileStream(path, FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return stream.Length > 0;
            } catch {
                return false;
            }
        }

        // 渡すファイルの優先順位:
        //   日本語: BOTフォルダ notecard.txt → 同梱 samples/notecard_sample.txt
        //   英語:   BOTフォルダ notecard.en.txt → 同梱 samples/notecard_sample.en.txt
        // 空・読めない候補は飛ばす。希望言語がどちらにも無ければ
        // もう一方の言語で代替する。戻り値は (パス, 実際に渡す言語,
        // BOTフォルダのものか)。無ければパス null。
        internal static (string? Path, string Language, bool FromBotFolder) ResolvePath(
                string language, string botDir, IEnumerable<string> bundledDirs) {
            foreach (string lang in new[] { language, language == "ja" ? "en" : "ja" }) {
                var resolved = ResolveSameLanguage(lang, botDir, bundledDirs);
                if (resolved.Path != null) return resolved;
            }
            return (null, language, false);
        }

        // 同言語だけを探す (AIガイド用。別言語の説明書を根拠にしない)。
        internal static (string? Path, string Language, bool FromBotFolder)
                ResolveSameLanguage(string language, string botDir,
                    IEnumerable<string> bundledDirs) {
            string botPath = Path.Combine(botDir,
                language == "ja" ? "notecard.txt" : "notecard.en.txt");
            if (IsUsable(botPath)) return (botPath, language, true);
            string sample = language == "ja"
                ? "notecard_sample.txt" : "notecard_sample.en.txt";
            foreach (string dir in bundledDirs) {
                string bundledPath = Path.Combine(dir, sample);
                if (IsUsable(bundledPath)) return (bundledPath, language, false);
            }
            return (null, language, false);
        }
    }
}
