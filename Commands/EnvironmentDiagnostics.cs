using System.Globalization;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;

namespace SecondBot.Client {

    // SLの環境情報 (EEP) が取得できるかの診断 (issue #153)。
    //
    // 地球の天気ではなく、BOTが今いるリージョン／パーセルの空・雲・
    // 太陽・day cycle を材料にできるかを確かめるための第一歩で、
    // ここでは会話には組み込まず、診断ログ用の要約だけを作る。
    //
    // 環境データの生OSDは巨大になり得るし、名前やUUIDらしい文字列が
    // 混ざる可能性もあるので、ログにはキー名・型・件数と、雲・太陽・
    // 月・高度らしい数値の要約だけを出す。文字列の値は出さない
    // (環境名らしき短い名前だけ、UUID形式でなければ出す)。
    public static class EnvironmentDiagnostics {

        // 取得結果 (ExtEnvironmentMessage) の1行要約。
        public static string Summarize(string scope, string regionName,
                ExtEnvironmentMessage? message) {
            if (message == null)
                return "environment: scope=" + scope + " region=" + SafeName(regionName)
                    + " result=null";
            var env = message.Environment;
            string head = "environment: scope=" + scope + " region=" + SafeName(regionName)
                + " success=" + message.Success
                + " version=" + message.Version
                + " parcelId=" + message.ParcelId;
            if (!string.IsNullOrEmpty(message.Message))
                head += " message=" + SafeName(message.Message);
            if (env == null) return head + " environment=null";
            return head
                + " isDefault=" + env.IsDefault
                + " dayLength=" + env.DayLength
                + " dayOffset=" + env.DayOffset
                + " flags=" + env.Flags
                + " dayCycle=" + SummarizeOsd(env.DayCycle);
        }

        // レガシー (Windlight) 環境の要約。設定OSDの形だけを見る。
        public static string SummarizeLegacy(string regionName, OSD? settings) {
            return "environment: scope=legacy region=" + SafeName(regionName)
                + " settings=" + SummarizeOsd(settings);
        }

        // OSDの形の要約。トップレベルのキー、tracks の構成、全キー名の
        // 出現回数 (上限つき)、雲・太陽・月・高度らしい数値を拾う。
        public static string SummarizeOsd(OSD? osd) {
            if (osd == null) return "null";
            var keys = new Dictionary<string, int>();
            var numbers = new List<string>();
            string? envName = null;
            Walk(osd, null, 0, keys, numbers, ref envName);
            var parts = new List<string> { "type=" + osd.Type };
            if (osd is OSDMap map) {
                parts.Add("keys=[" + string.Join(",", map.Keys.Take(24)) + "]");
                if (map.TryGetValue("tracks", out OSD tracks) && tracks is OSDArray trackArray) {
                    var frames = trackArray.Select(t =>
                        t is OSDArray framesArray ? framesArray.Count.ToString(CultureInfo.InvariantCulture)
                        : t.Type.ToString());
                    parts.Add("tracks=" + trackArray.Count
                        + " frames=[" + string.Join(",", frames) + "]");
                }
            } else if (osd is OSDArray array) {
                parts.Add("count=" + array.Count);
            }
            if (envName != null) parts.Add("name=" + envName);
            if (keys.Count > 0) {
                parts.Add("allKeys=[" + string.Join(",",
                    keys.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key)
                        .Take(32).Select(kv => kv.Key + "x" + kv.Value)) + "]");
            }
            if (numbers.Count > 0)
                parts.Add("values=[" + string.Join(",", numbers.Take(24)) + "]");
            return string.Join(" ", parts);
        }

        static void Walk(OSD osd, string? key, int depth,
                Dictionary<string, int> keys, List<string> numbers, ref string? envName) {
            if (depth > 8) return;
            if (key != null) {
                keys[key] = keys.TryGetValue(key, out int count) ? count + 1 : 1;
                if (envName == null && key == "name" && osd.Type == OSDType.String) {
                    string candidate = SafeName(osd.AsString());
                    if (candidate.Length > 0 && candidate != "(hidden)") envName = candidate;
                }
                if (IsInterestingNumberKey(key)
                        && (osd.Type == OSDType.Real || osd.Type == OSDType.Integer)) {
                    numbers.Add(key + "=" + osd.AsReal().ToString("0.###", CultureInfo.InvariantCulture));
                }
            }
            if (osd is OSDMap map) {
                foreach (string mapKey in map.Keys)
                    Walk(map[mapKey], mapKey, depth + 1, keys, numbers, ref envName);
            } else if (osd is OSDArray array) {
                foreach (var item in array) Walk(item, null, depth + 1, keys, numbers, ref envName);
            }
        }

        static bool IsInterestingNumberKey(string key) {
            string k = key.ToLowerInvariant();
            return k.Contains("cloud") || k.Contains("sun") || k.Contains("moon")
                || k.Contains("coverage") || k.Contains("density")
                || k.Contains("altitude") || k.Contains("haze")
                || k.Contains("gamma") || k.Contains("glow");
        }

        // ログに出してよい名前だけを通す。改行・空白を潰し、長すぎる
        // ものとUUID形式のものは伏せる。
        internal static string SafeName(string? name) {
            if (string.IsNullOrWhiteSpace(name)) return "(empty)";
            string trimmed = name.Trim();
            if (Guid.TryParse(trimmed, out _)) return "(hidden)";
            // 改行・タブ等の空白に加え、ESC等の制御文字も潰す
            // (外部文字列によるログ注入・表示崩れ防止)。
            var chars = trimmed.Select(c =>
                char.IsWhiteSpace(c) || char.IsControl(c) || c == '=' ? '_' : c).ToArray();
            string safe = new string(chars);
            return safe.Length > 64 ? safe.Substring(0, 64) + "..." : safe;
        }
    }
}
