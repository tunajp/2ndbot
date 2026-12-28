using LibreMetaverse;

namespace SecondBot.Client {
    public class MyClient : GridClient {

        public Dictionary<UUID, Group>? GroupsCache = null;
        private readonly ManualResetEvent GroupsEvent = new ManualResetEvent(false);

        private GalMoji.Encoder enc;
        public bool galMojiMode;
        public MyClient() {
            this.enc = new GalMoji.Encoder();
            this.galMojiMode = false;
        }

        public void Say(UUID fromUUID, string message, int channel, int type, bool filter = true) {
            if (filter && this.galMojiMode) message = this.GetGalMoji(message);
            // 長い文は上限で切れて後半が届かない可能性があるため、
            // 文の切れ目で分割して順番に送る (issue #180)。
            // 分割したときは内容を出さず文字数と分割数だけ残し、
            // 実環境で長さの前提を確認できるようにする。
            var chunks = ChatMessageSplitter.Split(message);
            if (chunks.Count > 1)
                Console.WriteLine("chat split: type=" + type
                    + " chars=" + message.Length + " chunks=" + chunks.Count);
            foreach (string chunk in chunks) {
                if (type == 0) Self.Chat(chunk, 0, ChatType.Normal);
                else if (type == 1) Self.InstantMessage(fromUUID, chunk);
            }
        }
        public string GetGalMoji(string message) {
            return this.enc.Encode(message, true);
        }

        public void ReloadGroupsCache() {
            Groups.CurrentGroups += Groups_CurrentGroups;
            Groups.RequestCurrentGroups();
            GroupsEvent.WaitOne(10000, false);
            Groups.CurrentGroups -= Groups_CurrentGroups;
            GroupsEvent.Reset();
        }

        void Groups_CurrentGroups(object? sender, CurrentGroupsEventArgs e) {
            if (null == GroupsCache)
                GroupsCache = e.Groups;
            else
                lock (GroupsCache) { GroupsCache = e.Groups; }
            GroupsEvent.Set();
        }
        public UUID GroupName2UUID(String groupName) {
            // 通称で呼ばれているグループの正式名称への読み替え
            UUID tryUUID;
            if (UUID.TryParse(groupName,out tryUUID))
                    return tryUUID;
            if (null == GroupsCache || GroupsCache.Count == 0) {
                    ReloadGroupsCache();
                if (null == GroupsCache)
                    return UUID.Zero;
            }
            lock(GroupsCache) {
                foreach (Group currentGroup in GroupsCache.Values)
                    if (String.Equals(currentGroup.Name, groupName, StringComparison.CurrentCultureIgnoreCase))
                        return currentGroup.ID;
                // 完全一致しなければ、名前を含むグループが1つだけのときにそれを使う
                // (正式名称に前後が付いている場合の救済)
                UUID partial = UUID.Zero;
                bool ambiguous = false;
                foreach (Group currentGroup in GroupsCache.Values) {
                    if (currentGroup.Name != null && currentGroup.Name.Contains(groupName)) {
                        if (partial != UUID.Zero) { ambiguous = true; break; }
                        partial = currentGroup.ID;
                    }
                }
                if (!ambiguous && partial != UUID.Zero) return partial;
                // 見つからないときは、所属グループ一覧をログに残して原因を追えるようにする
                Console.WriteLine("groups cache (" + GroupsCache.Count + "): "
                    + String.Join(", ", GroupsCache.Values.Select(g => g.Name + " [" + g.ID + "]")));
            }
            return UUID.Zero;
        }
    }
}