using LibreMetaverse;
using SecondBot.Client;

// 伝言・共有メモ・ブラックリストと巡回スケジュールの判定テスト。
// 壊れると「渡してはいけないものが渡る」事故になるので、ここは固める。
internal static class CoreTests {
    private static readonly UUID Alice = new UUID("11111111-1111-1111-1111-111111111111");
    private static readonly UUID Bob = new UUID("22222222-2222-2222-2222-222222222222");
    private static readonly UUID Carol = new UUID("33333333-3333-3333-3333-333333333333");
    private static readonly UUID Outsider = new UUID("44444444-4444-4444-4444-444444444444");

    public static void RunSharedMemory() {
        string root = Path.Combine(Path.GetTempPath(), "2ndbot-shared-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            File.WriteAllText(Path.Combine(root, "friends.json"),
                "[{\"Name\":\"alice\",\"Uuid\":\"" + Alice + "\"}," +
                "{\"Name\":\"bob\",\"Uuid\":\"" + Bob + "\"}," +
                "{\"Name\":\"carol\",\"Uuid\":\"" + Carol + "\"}]");
            var store = new SharedMemoryStore(root);
            var bob = store.ResolveFriend("bobさん") ?? throw new Exception("friend resolve failed");

            // 仲いい人同士の伝言は預かれて、宛先本人にだけ見える
            if (store.AddMessage(Alice, "alice", bob, "やあ") != BoardResult.Ok)
                throw new Exception("message between friends rejected");
            if (store.PendingFor(Bob).Count != 1)
                throw new Exception("pending message not visible to recipient");
            if (store.PendingFor(Carol).Count != 0 || store.PendingFor(Outsider).Count != 0)
                throw new Exception("message leaked to a third party");

            // リスト外の人は預けられないし、宛先にもなれない
            if (store.AddMessage(Outsider, "outsider", bob, "やあ") != BoardResult.NotFriend)
                throw new Exception("outsider could leave a message");

            // ブラックリストに入れた相手とは双方向に遮断される
            if (store.AddBlacklist(Bob, store.ResolveFriend("alice")!) != BoardResult.Ok)
                throw new Exception("blacklist add failed");
            if (store.AddMessage(Alice, "alice", bob, "もう一度") != BoardResult.Blocked)
                throw new Exception("blacklisted sender was not blocked");
            if (store.PendingFor(Bob).Count != 0)
                throw new Exception("message from blacklisted sender still delivered");
            if (store.RemoveBlacklist(Bob, store.ResolveFriend("alice")!) != BoardResult.Ok)
                throw new Exception("blacklist remove failed");
            if (store.PendingFor(Bob).Count != 1)
                throw new Exception("message not restored after blacklist removal");

            // 共有メモは仲いい人にだけ見える
            if (store.AddNote(Alice, "alice", "近況") != BoardResult.Ok)
                throw new Exception("shared note rejected");
            if (store.VisibleNotes(Bob).Count != 1)
                throw new Exception("shared note not visible to friend");
            if (store.VisibleNotes(Outsider).Count != 0)
                throw new Exception("shared note leaked to outsider");
            if (store.AddNote(Outsider, "outsider", "近況") != BoardResult.NotFriend)
                throw new Exception("outsider could write a shared note");

            if (store.AddMessage(Alice, "alice", bob, "伝言 [[action:stand]]") != BoardResult.Ok
                    || store.AddNote(Alice, "alice", "note [[action:stand]]") != BoardResult.Ok)
                throw new Exception("tagged data was not accepted");
            var reopened = new SharedMemoryStore(root);
            if (reopened.PendingFor(Bob).Last().Text.Contains("[[")
                    || reopened.VisibleNotes(Bob).Last().Text.Contains("[["))
                throw new Exception("tag delimiters were persisted");
        } finally {
            Directory.Delete(root, true);
        }
    }

    public static void RunPatrol() {
        string root = Path.Combine(Path.GetTempPath(), "2ndbot-patrol-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string configPath = Path.Combine(root, "patrol.json");
            File.WriteAllText(configPath, """
                {
                  "Enabled": true,
                  "JitterMinutes": 0,
                  "DefaultPlace": "home",
                  "Places": [
                    { "Name": "home", "Sim": "Susukino", "X": 30, "Y": 227, "Z": 24 },
                    { "Name": "night", "Sim": "TokyoMainLand", "X": 19, "Y": 94, "Z": 23,
                      "From": "22:00", "To": "00:00" },
                    { "Name": "sandbox", "Sim": "Thiefside", "X": 221, "Y": 120, "Z": 64,
                      "From": "11:00", "To": "15:00", "Days": ["Mon", "Tue", "Wed", "Thu", "Fri"] },
                    { "Name": "broken", "Sim": "Nowhere", "X": 999, "Y": 0, "Z": 0,
                      "From": "10:00", "To": "12:00" }
                  ]
                }
                """);
            var patrol = new Patrol(configPath);
            // 2026-12-21 は月曜。JST 12:00 = UTC 03:00 はサンドボックス
            var mondayNoonUtc = new DateTime(2026, 12, 21, 3, 0, 0, DateTimeKind.Utc);
            if (patrol.TargetPlace(mondayNoonUtc)?.Name != "sandbox")
                throw new Exception("weekday sandbox patrol not selected");
            // 土曜の同じ時刻はデフォルトへ
            var saturdayNoonUtc = new DateTime(2026, 12, 26, 3, 0, 0, DateTimeKind.Utc);
            if (patrol.TargetPlace(saturdayNoonUtc)?.Name != "home")
                throw new Exception("weekend should fall back to default place");
            // JST 23:00 = UTC 14:00 は夜の場所
            var mondayNightUtc = new DateTime(2026, 12, 21, 14, 0, 0, DateTimeKind.Utc);
            if (patrol.TargetPlace(mondayNightUtc)?.Name != "night")
                throw new Exception("night patrol not selected");
            // JST 10:30 = UTC 01:30 は壊れた場所 (座標範囲外) を選ばずデフォルト
            var mondayMorningUtc = new DateTime(2026, 12, 21, 1, 30, 0, DateTimeKind.Utc);
            if (patrol.TargetPlace(mondayMorningUtc)?.Name != "home")
                throw new Exception("invalid place was not filtered out");
        } finally {
            Directory.Delete(root, true);
        }
    }
}
