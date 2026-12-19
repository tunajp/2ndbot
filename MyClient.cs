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
            if (type == 0) Self.Chat(message, 0, ChatType.Normal);
            else if (type == 1) Self.InstantMessage(fromUUID, message);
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
            if (groupName == "泪橋") groupName = "NAMIDABASHI";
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