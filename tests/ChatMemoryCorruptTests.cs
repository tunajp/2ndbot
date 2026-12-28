using LibreMetaverse;
using SecondBot.Client;

// 壊れた会話記憶ファイルの退避 (issue #182)。
internal static class ChatMemoryCorruptTests {
    public static void Run() {
        TestCorruptFileQuarantinedAndNewMemorySaved();
        TestEmptyAndNullFilesQuarantined();
        TestNormalFileUntouched();
        TestGenerationsCapped();
        TestClearDeletesQuarantinedFiles();
    }

    static string NewDirectory() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-chatmemory-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void TestCorruptFileQuarantinedAndNewMemorySaved() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            string path = Path.Combine(dir, uuid.ToString() + ".json");
            File.WriteAllText(path, "{ this is not json");
            var store = new ChatMemoryStore(dir);
            store.AddTurn(uuid, "Someone", "hello", "hi");
            string[] quarantined = Directory.GetFiles(dir,
                uuid.ToString() + ".json.corrupt-*");
            if (quarantined.Length != 1)
                throw new Exception("corrupt file was not quarantined");
            if (File.ReadAllText(quarantined[0]) != "{ this is not json")
                throw new Exception("quarantined file content changed");
            var reopened = new ChatMemoryStore(dir);
            if (reopened.GetTurns(uuid).Count != 1)
                throw new Exception("new memory was not saved after quarantine");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestEmptyAndNullFilesQuarantined() {
        foreach (string content in new[] { "", "null" }) {
            string dir = NewDirectory();
            try {
                var uuid = UUID.Random();
                File.WriteAllText(Path.Combine(dir, uuid.ToString() + ".json"), content);
                var store = new ChatMemoryStore(dir);
                store.AddTurn(uuid, "Someone", "hello", "hi");
                if (Directory.GetFiles(dir, uuid.ToString() + ".json.corrupt-*").Length != 1)
                    throw new Exception("empty/null memory file was not quarantined");
            } finally {
                Directory.Delete(dir, true);
            }
        }
    }

    static void TestNormalFileUntouched() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            var store = new ChatMemoryStore(dir);
            store.AddTurn(uuid, "Someone", "hello", "hi");
            var reopened = new ChatMemoryStore(dir);
            if (reopened.GetTurns(uuid).Count != 1)
                throw new Exception("normal memory file was not loaded");
            if (Directory.GetFiles(dir, "*.corrupt-*").Length != 0)
                throw new Exception("normal memory file was quarantined");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestGenerationsCapped() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            for (int i = 1; i <= ChatMemoryStore.MaxCorruptGenerations + 2; i++)
                File.WriteAllText(Path.Combine(dir,
                    uuid.ToString() + ".json.corrupt-20260101-00000" + i), "old " + i);
            File.WriteAllText(Path.Combine(dir, uuid.ToString() + ".json"), "{broken");
            var store = new ChatMemoryStore(dir);
            store.AddTurn(uuid, "Someone", "hello", "hi");
            int kept = Directory.GetFiles(dir,
                uuid.ToString() + ".json.corrupt-*").Length;
            if (kept != ChatMemoryStore.MaxCorruptGenerations)
                throw new Exception("corrupt generations not capped: kept=" + kept);
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestClearDeletesQuarantinedFiles() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            File.WriteAllText(Path.Combine(dir, uuid.ToString() + ".json"), "{broken");
            var store = new ChatMemoryStore(dir);
            store.AddTurn(uuid, "Someone", "hello", "hi");
            store.Clear(uuid);
            if (Directory.GetFiles(dir).Length != 0)
                throw new Exception("Clear left memory files behind");
        } finally {
            Directory.Delete(dir, true);
        }
    }
}
