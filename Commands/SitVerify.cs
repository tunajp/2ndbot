namespace SecondBot.Client {
    // 着席成否の関係判定 (純粋ロジック)。
    // 実地事例 (2026-12-28): 左の椅子に実際に座れているのに
    // sit-verify が not-seated となり失敗文が出た。座る対象として
    // 選んだプリムと、実際に座ったプリム (SittingOn / 自分のアバター
    // の親) が、同一リンクセットの親子・兄弟関係にあると、単純な
    // LocalID 一致では着席を検出できない。
    // 関係種別は診断ログ用で、UUID・名前・座標は含まない。
    internal static class SitVerify {
        internal const string None = "none";
        internal const string Same = "same";
        // 座ったプリムが対象の親 (祖先)。対象が子プリムで
        // ルートプリムに座った形。
        internal const string Parent = "parent";
        // 座ったプリムが対象の子 (子孫)。対象がルートで
        // 座席子プリムに座った形。
        internal const string Child = "child";
        // 同一リンクセットの別プリム。
        internal const string Linkset = "linkset";
        internal const string Unrelated = "unrelated";

        // parentByLocalId: プリム LocalID -> 親 LocalID (0=ルート)。
        // seatedLocalId: SittingOn か自分アバターの親 (0=座っていない)。
        internal static string Relation(uint targetLocalId,
                uint seatedLocalId,
                IReadOnlyDictionary<uint, uint> parentByLocalId) {
            if (seatedLocalId == 0) return None;
            if (targetLocalId == 0) return Unrelated;
            if (seatedLocalId == targetLocalId) return Same;
            if (IsAncestor(seatedLocalId, targetLocalId, parentByLocalId))
                return Parent;
            if (IsAncestor(targetLocalId, seatedLocalId, parentByLocalId))
                return Child;
            uint targetRoot = Root(targetLocalId, parentByLocalId);
            uint seatedRoot = Root(seatedLocalId, parentByLocalId);
            if (targetRoot != 0 && targetRoot == seatedRoot) return Linkset;
            return Unrelated;
        }

        // 対象のリンクセットに座れているか。同一・親子・同一
        // リンクセットは着席成功として扱う。
        internal static bool IsSeatedOnTarget(string relation) =>
            relation is Same or Parent or Child or Linkset;

        private static bool IsAncestor(uint ancestor, uint descendant,
                IReadOnlyDictionary<uint, uint> parentByLocalId) {
            var seen = new HashSet<uint>();
            uint current = descendant;
            while (parentByLocalId.TryGetValue(current, out uint parent)
                    && parent != 0 && seen.Add(current)) {
                if (parent == ancestor) return true;
                current = parent;
            }
            return false;
        }

        private static uint Root(uint localId,
                IReadOnlyDictionary<uint, uint> parentByLocalId) {
            var seen = new HashSet<uint>();
            uint current = localId;
            while (parentByLocalId.TryGetValue(current, out uint parent)
                    && parent != 0 && seen.Add(current)) {
                current = parent;
            }
            return current;
        }
    }
}
