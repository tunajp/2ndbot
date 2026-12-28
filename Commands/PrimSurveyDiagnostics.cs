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

        // Qx/Qy/Qz/Qw はそのプリム自身の回転 (子プリムなら親相対)。
        // 既定は単位クォータニオンで、回転を持たない入力でも使える。
        public sealed record PrimNode(uint LocalId, uint ParentId,
            float X, float Y, float Z,
            float Qx = 0, float Qy = 0, float Qz = 0, float Qw = 1);

        public sealed record ResolvedPrim(uint LocalId, uint ParentId,
            float X, float Y, float Z, bool Attached, bool Resolved,
            float Qx = 0, float Qy = 0, float Qz = 0, float Qw = 1);

        // アバターのワールド位置・向きの解決結果。Source は
        // direct (親なし) / parent-chain (座席プリム経由で合成) /
        // unresolved (親が見つからない・循環・親がアバター) / missing。
        // 座標そのものは診断ログに出さない前提で、ここでは値だけ返す。
        public sealed record AvatarWorld(bool Resolved, bool Seated, string Source,
            float X, float Y, float Z,
            float Qx, float Qy, float Qz, float Qw);

        // 子プリムの Position / Rotation は親相対なので、親チェーンを
        // 辿って回転込みでワールド座標へ合成する。単純な位置の足し算
        // だと、回転したリンクセットや座席に座ったアバターで方向・
        // 距離が狂う (2026-12-28実地: 候補が全件front/behindに固まった)。
        // 親がアバターなら装着プリムとして Attached=true (座席候補からは
        // 外すべきもの)。親が見つからない・循環している場合は
        // Resolved=false で、距離判定には使えない。
        public static List<ResolvedPrim> ResolveWorldPositions(
                IReadOnlyCollection<PrimNode> prims,
                IReadOnlySet<uint> avatarLocalIds) {
            var byLocalId = new Dictionary<uint, PrimNode>();
            foreach (var prim in prims) byLocalId[prim.LocalId] = prim;
            var memo = new Dictionary<uint, ResolvedPrim>();
            var visiting = new HashSet<uint>();

            ResolvedPrim Resolve(PrimNode prim) {
                if (memo.TryGetValue(prim.LocalId, out var cached)) return cached;
                ResolvedPrim result;
                if (!visiting.Add(prim.LocalId)) {
                    return new ResolvedPrim(prim.LocalId, prim.ParentId,
                        prim.X, prim.Y, prim.Z, false, false,
                        prim.Qx, prim.Qy, prim.Qz, prim.Qw);
                }
                try {
                    if (prim.ParentId == 0) {
                        var q = Normalize(prim.Qx, prim.Qy, prim.Qz, prim.Qw);
                        result = new ResolvedPrim(prim.LocalId, prim.ParentId,
                            prim.X, prim.Y, prim.Z, false, true,
                            q.Qx, q.Qy, q.Qz, q.Qw);
                    } else if (avatarLocalIds.Contains(prim.ParentId)) {
                        result = new ResolvedPrim(prim.LocalId, prim.ParentId,
                            prim.X, prim.Y, prim.Z, true, true,
                            prim.Qx, prim.Qy, prim.Qz, prim.Qw);
                    } else if (!byLocalId.TryGetValue(prim.ParentId, out var parent)) {
                        result = new ResolvedPrim(prim.LocalId, prim.ParentId,
                            prim.X, prim.Y, prim.Z, false, false,
                            prim.Qx, prim.Qy, prim.Qz, prim.Qw);
                    } else {
                        var parentWorld = Resolve(parent);
                        if (!parentWorld.Resolved || parentWorld.Attached) {
                            result = new ResolvedPrim(prim.LocalId, prim.ParentId,
                                prim.X, prim.Y, prim.Z,
                                parentWorld.Attached, false,
                                prim.Qx, prim.Qy, prim.Qz, prim.Qw);
                        } else {
                            var offset = Rotate(
                                parentWorld.Qx, parentWorld.Qy,
                                parentWorld.Qz, parentWorld.Qw,
                                prim.X, prim.Y, prim.Z);
                            var q = Multiply(
                                parentWorld.Qx, parentWorld.Qy,
                                parentWorld.Qz, parentWorld.Qw,
                                prim.Qx, prim.Qy, prim.Qz, prim.Qw);
                            result = new ResolvedPrim(prim.LocalId, prim.ParentId,
                                parentWorld.X + offset.X,
                                parentWorld.Y + offset.Y,
                                parentWorld.Z + offset.Z,
                                false, true, q.Qx, q.Qy, q.Qz, q.Qw);
                        }
                    }
                } finally {
                    visiting.Remove(prim.LocalId);
                }
                memo[prim.LocalId] = result;
                return result;
            }

            return prims.Select(Resolve).ToList();
        }

        // アバターの位置・向きをワールド座標へ合成する。座っている
        // アバターは座席プリムの子で、Position / Rotation が親相対値に
        // なるため、そのまま使うと話者基準の方向・距離が狂う。親が
        // 解決できない場合は Resolved=false とし、呼び出し側は話者位置を
        // 信頼できないものとして扱う (推測で方向を決めない)。
        public static AvatarWorld ResolveAvatarWorldPosition(
                uint parentId, float x, float y, float z,
                float qx, float qy, float qz, float qw,
                IReadOnlyCollection<PrimNode> prims,
                IReadOnlySet<uint> avatarLocalIds) {
            if (parentId == 0) {
                var q = Normalize(qx, qy, qz, qw);
                return new AvatarWorld(true, false, "direct",
                    x, y, z, q.Qx, q.Qy, q.Qz, q.Qw);
            }
            if (avatarLocalIds.Contains(parentId)) {
                return new AvatarWorld(false, true, "unresolved",
                    x, y, z, qx, qy, qz, qw);
            }
            var parent = ResolveWorldPositions(prims, avatarLocalIds)
                .FirstOrDefault(r => r.LocalId == parentId);
            if (parent == null || !parent.Resolved || parent.Attached) {
                return new AvatarWorld(false, true, "unresolved",
                    x, y, z, qx, qy, qz, qw);
            }
            var offset = Rotate(parent.Qx, parent.Qy, parent.Qz, parent.Qw,
                x, y, z);
            var world = Multiply(parent.Qx, parent.Qy, parent.Qz, parent.Qw,
                qx, qy, qz, qw);
            return new AvatarWorld(true, true, "parent-chain",
                parent.X + offset.X, parent.Y + offset.Y, parent.Z + offset.Z,
                world.Qx, world.Qy, world.Qz, world.Qw);
        }

        static (float Qx, float Qy, float Qz, float Qw) Normalize(
                float qx, float qy, float qz, float qw) {
            double length = Math.Sqrt(
                (double)qx * qx + (double)qy * qy
                + (double)qz * qz + (double)qw * qw);
            if (length < 1e-6) return (0, 0, 0, 1);
            return ((float)(qx / length), (float)(qy / length),
                (float)(qz / length), (float)(qw / length));
        }

        // a * b (bを先に適用し、次にaを適用する合成)。
        static (float Qx, float Qy, float Qz, float Qw) Multiply(
                float ax, float ay, float az, float aw,
                float bx, float by, float bz, float bw) {
            var a = Normalize(ax, ay, az, aw);
            var b = Normalize(bx, by, bz, bw);
            return Normalize(
                a.Qw * b.Qx + a.Qx * b.Qw + a.Qy * b.Qz - a.Qz * b.Qy,
                a.Qw * b.Qy - a.Qx * b.Qz + a.Qy * b.Qw + a.Qz * b.Qx,
                a.Qw * b.Qz + a.Qx * b.Qy - a.Qy * b.Qx + a.Qz * b.Qw,
                a.Qw * b.Qw - a.Qx * b.Qx - a.Qy * b.Qy - a.Qz * b.Qz);
        }

        static (float X, float Y, float Z) Rotate(
                float qx, float qy, float qz, float qw,
                float x, float y, float z) {
            var q = Normalize(qx, qy, qz, qw);
            // v' = v + 2 * cross(q.xyz, cross(q.xyz, v) + q.w * v)
            float cx = q.Qy * z - q.Qz * y + q.Qw * x;
            float cy = q.Qz * x - q.Qx * z + q.Qw * y;
            float cz = q.Qx * y - q.Qy * x + q.Qw * z;
            return (x + 2 * (q.Qy * cz - q.Qz * cy),
                y + 2 * (q.Qz * cx - q.Qx * cz),
                z + 2 * (q.Qx * cy - q.Qy * cx));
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
