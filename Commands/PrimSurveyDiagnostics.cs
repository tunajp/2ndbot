using System.Globalization;

namespace SecondBot.Client {

    // 周囲プリムの実データ診断 (issue #163 第0段階)。
    //
    // 「あれに座って」のような自然な指示を実在オブジェクトへ解決する
    // 前に、前提を実データで確定させるための診断。ここでは候補選択や
    // 実行はせず、件数・比率・名前取得の成否と所要時間・座席らしい
    // 名前の分布・占有判定の可否だけを intent: ログへ要約する。
    //
    // オブジェクト名は他者が自由に付けられる外部文字列で、個人名等が
    // 混ざる可能性もあるため、名前そのもの・UUID・所有者はログに出さず
    // 分類件数だけを出す。
    public static class PrimSurveyDiagnostics {

        public sealed record PrimNode(uint LocalId, uint ParentId,
            float X, float Y, float Z);

        public sealed record ResolvedPrim(uint LocalId, uint ParentId,
            float X, float Y, float Z, bool Attached, bool Resolved);

        // 子プリムの Position は親相対なので、親チェーンを辿って
        // ワールド座標へ合成する。親がアバターなら装着プリムとして
        // Attached=true (座席候補からは外すべきもの)。親が見つからない・
        // 循環している場合は Resolved=false で、距離判定には使えない。
        public static List<ResolvedPrim> ResolveWorldPositions(
                IReadOnlyCollection<PrimNode> prims,
                IReadOnlySet<uint> avatarLocalIds) {
            var byLocalId = new Dictionary<uint, PrimNode>();
            foreach (var prim in prims) byLocalId[prim.LocalId] = prim;
            var result = new List<ResolvedPrim>(prims.Count);
            foreach (var prim in prims) {
                float x = prim.X, y = prim.Y, z = prim.Z;
                bool attached = false, resolved = true;
                var seen = new HashSet<uint> { prim.LocalId };
                uint parentId = prim.ParentId;
                while (parentId != 0) {
                    if (avatarLocalIds.Contains(parentId)) { attached = true; break; }
                    if (!seen.Add(parentId)
                            || !byLocalId.TryGetValue(parentId, out var parent)) {
                        resolved = false;
                        break;
                    }
                    x += parent.X; y += parent.Y; z += parent.Z;
                    parentId = parent.ParentId;
                }
                result.Add(new ResolvedPrim(prim.LocalId, prim.ParentId,
                    x, y, z, attached, resolved));
            }
            return result;
        }

        // 座席らしい名前の分類。名前そのものは返さず分類名だけを返す。
        // 日本語の家具名も拾う。複数当たる場合は座席系を優先する。
        public static string ClassifyName(string? name) {
            if (string.IsNullOrWhiteSpace(name)) return "empty";
            string lower = name.ToLowerInvariant();
            if (ContainsAny(lower, "dance", "ダンス")) return "dance";
            if (ContainsAny(lower, "chair", "stool", "bench", "sofa", "couch",
                    "seat", "椅子", "いす", "イス", "ベンチ", "ソファ")) return "seat";
            if (ContainsAny(lower, "sit", "座")) return "sit";
            if (ContainsAny(lower, "bed", "ベッド", "布団")) return "bed";
            if (ContainsAny(lower, "table", "desk", "テーブル", "机")) return "table";
            return "other";
        }

        static bool ContainsAny(string text, params string[] needles) {
            foreach (string needle in needles)
                if (text.Contains(needle)) return true;
            return false;
        }

        public sealed record Survey(
            string Trigger, string Region,
            int Total, int Root, int Child, int Attached, int Unresolved,
            int Nearby, int NearbyRoot, int NearbyChild, int NearbyAttached,
            int Avatars, int AvatarsParented, int AvatarParentResolved,
            int SampleRequested, int SampleReceived, long NameElapsedMs,
            IReadOnlyCollection<string?> SampleNames);

        public static string Summarize(Survey s) {
            var buckets = new Dictionary<string, int>();
            foreach (string? name in s.SampleNames) {
                string bucket = ClassifyName(name);
                buckets[bucket] = buckets.TryGetValue(bucket, out int n) ? n + 1 : 1;
            }
            string[] order = { "seat", "sit", "dance", "bed", "table", "other", "empty" };
            string distribution = string.Join(",",
                order.Select(b => b + ":" + (buckets.TryGetValue(b, out int n) ? n : 0)));
            return "intent: prim-survey trigger=" + s.Trigger
                + " region=" + EnvironmentDiagnostics.SafeName(s.Region)
                + " total=" + s.Total
                + " root=" + s.Root
                + " child=" + s.Child
                + " childRatio=" + Ratio(s.Child, s.Total)
                + " attached=" + s.Attached
                + " unresolved=" + s.Unresolved
                + " nearby20m=" + s.Nearby
                + " nearbyRoot=" + s.NearbyRoot
                + " nearbyChild=" + s.NearbyChild
                + " nearbyChildRatio=" + Ratio(s.NearbyChild, s.Nearby)
                + " nearbyAttached=" + s.NearbyAttached
                + " avatars=" + s.Avatars
                + " avatarsParented=" + s.AvatarsParented
                + " avatarParentResolved=" + s.AvatarParentResolved
                + " nameSample=" + s.SampleReceived + "/" + s.SampleRequested
                + " nameSuccessRatio=" + Ratio(s.SampleReceived, s.SampleRequested)
                + " nameElapsedMs=" + s.NameElapsedMs
                + " nameBuckets=[" + distribution + "]";
        }

        static string Ratio(int numerator, int denominator) {
            if (denominator <= 0) return "n/a";
            return ((double)numerator / denominator)
                .ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
