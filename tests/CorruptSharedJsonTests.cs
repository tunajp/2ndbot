using LibreMetaverse;
using SecondBot.Client;

// 壊れた伝言板・共有メモ・ブラックリストのファイルの退避と
// ブラックリスト起動時破損時のフェイルクローズ (issue #193)。
internal static class CorruptSharedJsonTests {
    private static readonly UUID Alice = new UUID("11111111-1111-1111-1111-111111111111");
    private static readonly UUID Bob = new UUID("22222222-2222-2222-2222-222222222222");

    public static void Run() {
        TestCorruptNotesAndMessagesQuarantinedAndNewEntriesSaved();
        TestCorruptBlacklistsFailClosedUntilRestored();
        TestMidRunCorruptionKeepsPreviousBlacklist();
        TestNormalFilesUntouched();
    }

    static string NewRoot() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-sharedjson-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "memory"));
        File.WriteAllText(Path.Combine(root, "friends.json"),
            "[{\"Name\":\"alice\",\"Uuid\":\"" + Alice + "\"}," +
            "{\"Name\":\"bob\",\"Uuid\":\"" + Bob + "\"}]");
        return root;
    }

    static void TestCorruptNotesAndMessagesQuarantinedAndNewEntriesSaved() {
        string root = NewRoot();
        try {
            string memory = Path.Combine(root, "memory");
            File.WriteAllText(Path.Combine(memory, "shared.json"), "{ broken");
            File.WriteAllText(Path.Combine(memory, "messages.json"), "");
            var store = new SharedMemoryStore(root);
            var bob = store.ResolveFriend("bob")!;
            if (store.AddNote(Alice, "alice", "近況") != BoardResult.Ok)
                throw new Exception("note after quarantine rejected");
            if (store.AddMessage(Alice, "alice", bob, "やあ") != BoardResult.Ok)
                throw new Exception("message after quarantine rejected");
            if (Directory.GetFiles(memory, "shared.json.corrupt-*").Length != 1)
                throw new Exception("corrupt shared notes file was not quarantined");
            if (Directory.GetFiles(memory, "messages.json.corrupt-*").Length != 1)
                throw new Exception("empty messages file was not quarantined");
            var reopened = new SharedMemoryStore(root);
            if (reopened.VisibleNotes(Bob).Count != 1)
                throw new Exception("new note was not saved after quarantine");
            if (reopened.PendingFor(Bob).Count != 1)
                throw new Exception("new message was not saved after quarantine");
        } finally {
            Directory.Delete(root, true);
        }
    }

    static void TestCorruptBlacklistsFailClosedUntilRestored() {
        string root = NewRoot();
        try {
            string memory = Path.Combine(root, "memory");
            string blacklistsPath = Path.Combine(memory, "blacklists.json");
            File.WriteAllText(blacklistsPath, "null");
            var store = new SharedMemoryStore(root);
            var bob = store.ResolveFriend("bob")!;
            // 前内容が無い間は共有を止め、ブラックリスト操作も受けない
            if (store.AddMessage(Alice, "alice", bob, "やあ") != BoardResult.Blocked)
                throw new Exception("sharing did not fail closed on corrupt blacklists");
            if (store.AddBlacklist(Bob, store.ResolveFriend("alice")!) != BoardResult.Blocked)
                throw new Exception("blacklist add was accepted while unavailable");
            if (Directory.GetFiles(memory, "blacklists.json.corrupt-*").Length != 1)
                throw new Exception("corrupt blacklists file was not quarantined");
            // 運用者が正常なファイルを戻せば共有が再開する
            File.WriteAllText(blacklistsPath, "{\"Lists\":{}}");
            if (store.AddMessage(Alice, "alice", bob, "やあ") != BoardResult.Ok)
                throw new Exception("sharing did not resume after blacklists restored");
            if (store.PendingFor(Bob).Count != 1)
                throw new Exception("message not delivered after blacklists restored");
        } finally {
            Directory.Delete(root, true);
        }
    }

    static void TestMidRunCorruptionKeepsPreviousBlacklist() {
        string root = NewRoot();
        try {
            string memory = Path.Combine(root, "memory");
            var store = new SharedMemoryStore(root);
            var bob = store.ResolveFriend("bob")!;
            if (store.AddBlacklist(Bob, store.ResolveFriend("alice")!) != BoardResult.Ok)
                throw new Exception("blacklist add failed");
            // 稼働中に外部編集で壊れても、メモリ上の前内容で遮断を保つ
            string blacklistsPath = Path.Combine(memory, "blacklists.json");
            File.WriteAllText(blacklistsPath, "{ broken");
            File.SetLastWriteTimeUtc(blacklistsPath, DateTime.UtcNow.AddMinutes(1));
            if (store.AddMessage(Alice, "alice", bob, "やあ") != BoardResult.Blocked)
                throw new Exception("previous blacklist was lost on mid-run corruption");
            if (Directory.GetFiles(memory, "blacklists.json.corrupt-*").Length != 1)
                throw new Exception("mid-run corrupt blacklists file was not quarantined");
            // 次の保存で前内容を書き戻して復旧する
            if (store.RemoveBlacklist(Bob, store.ResolveFriend("alice")!) != BoardResult.Ok)
                throw new Exception("blacklist remove after quarantine failed");
            var reopened = new SharedMemoryStore(root);
            if (reopened.AddMessage(Alice, "alice", bob, "やあ") != BoardResult.Ok)
                throw new Exception("blacklists file was not restored by save");
        } finally {
            Directory.Delete(root, true);
        }
    }

    static void TestNormalFilesUntouched() {
        string root = NewRoot();
        try {
            var store = new SharedMemoryStore(root);
            var bob = store.ResolveFriend("bob")!;
            if (store.AddNote(Alice, "alice", "近況") != BoardResult.Ok
                    || store.AddMessage(Alice, "alice", bob, "やあ") != BoardResult.Ok)
                throw new Exception("normal shared store rejected entries");
            var reopened = new SharedMemoryStore(root);
            if (reopened.VisibleNotes(Bob).Count != 1 || reopened.PendingFor(Bob).Count != 1)
                throw new Exception("normal shared files were not loaded");
            if (Directory.GetFiles(Path.Combine(root, "memory"), "*.corrupt-*").Length != 0)
                throw new Exception("normal shared files were quarantined");
        } finally {
            Directory.Delete(root, true);
        }
    }
}
