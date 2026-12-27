namespace SecondBot.Client {
    // うろうろ (loiter) を回してよいかの判定。
    // 自律行動のloiterは会話中 (5分以内に話しかけられた) は
    // 姿勢を崩さないよう止めるが、相手に明示的に頼まれた
    // loiterは素通りさせる。頼んだ発言そのものが会話中判定を
    // 作るため、分けなければ最低5分座ったままになる
    // (2026-12-27実地事例)。
    internal static class LoiterGate {
        internal static bool ShouldRun(bool loiter, bool dancing,
                bool inConversation, bool explicitRequest) =>
            loiter && !dancing && (!inConversation || explicitRequest);

        internal static bool BlockedByConversation(bool loiter, bool dancing,
                bool inConversation, bool explicitRequest) =>
            loiter && !dancing && inConversation && !explicitRequest;
    }
}
