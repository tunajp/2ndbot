using LibreMetaverse;
using SecondBot.Client;
using _2ndbot.Commands;

// 再読み込み・壊れたファイル棚卸しの漏れ追加分 (issue #200)。
internal static class ConfigLeftovers2Tests {
    public static void Run() {
        TestLangSignatureAndUppercase();
        TestSettingsZeroAndNamespace();
        TestSocialEmergencyStopKept();
        TestGateSizeKey();
        TestBlacklistQuarantineRemainsAndNormalize();
        TestPersonalNormalizeAndExternalDelete();
        TestBirthdayMergeImPriority();
        TestChatMemoryGuards();
        TestStatsAndSocialDate();
        TestNotecardFallback();
        TestSetupValidation();
        TestLoggerRecovery();
        TestMigrationAtomicAndScope();
        TestLoginRetryEffective();
        TestGesturesAndDances();
        TestVoiceFallback();
        TestBlockedSnapshotKeptOnRestore();
    }

    static void Check(bool condition, string message) {
        if (!condition) throw new Exception(message);
    }

    static string NewDirectory() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-leftovers2-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void BumpMtime(string path, double seconds = 2) {
        File.SetLastWriteTimeUtc(path,
            File.GetLastWriteTimeUtc(path).AddSeconds(seconds));
    }

    static void TestLangSignatureAndUppercase() {
        string dir = NewDirectory();
        try {
            string langDir = Path.Combine(dir, "lang");
            Directory.CreateDirectory(langDir);
            // 大文字ファイル名でも読める
            string ja = Path.Combine(langDir, "JA.json");
            string en = Path.Combine(langDir, "en.json");
            File.WriteAllText(ja, "{\"test.only\":\"first\"}");
            File.WriteAllText(en, "{\"test.en\":\"english\"}");
            var lang = Lang.Load("ja", dir);
            Check(lang.Get("test.only") == "first",
                "uppercase JA.json was not loaded");
            // en の mtime が最大のまま ja だけ編集しても取りこぼさない
            File.SetLastWriteTimeUtc(en, DateTime.UtcNow.AddHours(1));
            lang.ReloadIfChanged(force: true);
            File.WriteAllText(ja, "{\"test.only\":\"second\"}");
            File.SetLastWriteTimeUtc(ja, DateTime.UtcNow.AddMinutes(-5));
            lang.ReloadIfChanged(force: true);
            Check(lang.Get("test.only") == "second",
                "edit of non-max-mtime lang file was missed");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestSettingsZeroAndNamespace() {
        bool Throws(string xml) {
            try { BotSettings.Parse(xml); return false; }
            catch { return true; }
        }
        string Bot(string ns = "") =>
            "<settings" + ns + "><bot><firstname>Alpha</firstname>"
            + "<lastname>Resident</lastname><password>pw</password>"
            + "<nickname>nick</nickname><owner>Owner Name</owner>"
            + "</bot></settings>";
        Check(Throws("<settings></settings>"), "zero bots should be invalid");
        Check(Throws("<settings><BOT><firstname>Alpha</firstname></BOT></settings>"),
            "uppercase BOT (zero parsed) should be invalid");
        Check(Throws("<settings><bot/></settings>"),
            "empty bot element should be invalid");
        var namespaced = BotSettings.Parse(Bot(" xmlns=\"urn:example\""));
        Check(namespaced.Count == 1 && namespaced[0].Firstname == "Alpha",
            "namespaced bot element was not picked up");
    }

    static void TestSocialEmergencyStopKept() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "social.json");
            File.WriteAllText(path, "{\"enabled\":false}");
            var store = new SocialSettingsStore(path);
            Check(!store.Current.EnabledValue, "emergency stop loaded");
            // enabled:null で解除されない
            File.WriteAllText(path, "{\"enabled\":null}");
            BumpMtime(path);
            Check(!store.Current.EnabledValue,
                "enabled:null lifted the emergency stop");
            // 削除でも解除されない
            File.Delete(path);
            Check(!store.Current.EnabledValue,
                "deleting social.json lifted the emergency stop");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestGateSizeKey() {
        var gate = new ConfigReloadGate();
        var mtime = new DateTime(2026, 12, 30, 1, 0, 0, DateTimeKind.Utc);
        gate.Succeeded(mtime, 100);
        Check(!gate.ShouldAttempt(mtime, 100, mtime),
            "same mtime and size should be skipped");
        Check(gate.ShouldAttempt(mtime, 101, mtime),
            "same mtime but different size should be attempted");
        // 署名文字列キー
        var sigGate = new ConfigReloadGate();
        sigGate.Succeeded("a|1\nb|2");
        Check(!sigGate.ShouldAttempt("a|1\nb|2", mtime),
            "same signature should be skipped");
        Check(sigGate.ShouldAttempt("a|9\nb|2", mtime),
            "changed signature should be attempted");
    }

    static void TestBlacklistQuarantineRemainsAndNormalize() {
        string dir = NewDirectory();
        try {
            string memory = Path.Combine(dir, "memory");
            Directory.CreateDirectory(memory);
            var a = new UUID("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
            var b = new UUID("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
            File.WriteAllText(Path.Combine(dir, "friends.json"),
                "[{\"Uuid\":\"" + a + "\",\"Name\":\"A\"},"
                + "{\"Uuid\":\"" + b + "\",\"Name\":\"B\"}]");
            // 退避ファイルだけ残っていて本体が無い → フェイルクローズ
            File.WriteAllText(Path.Combine(memory,
                "blacklists.json.corrupt-20260101-000000"), "{ broken");
            var shared = new SharedMemoryStore(dir);
            var friendB = shared.FriendEntryFor(b);
            Check(friendB != null, "friend B not loaded");
            Check(shared.AddMessage(a, "A", friendB!, "hello")
                    == BoardResult.Blocked,
                "missing blacklists with quarantine remaining should fail closed");
            // 正常なファイルを戻せば再開し、大文字キーは正規化・和集合になる
            File.WriteAllText(Path.Combine(memory, "blacklists.json"),
                "{\"Lists\":{\"" + a.ToString().ToUpperInvariant()
                + "\":[\"" + b.ToString().ToUpperInvariant() + "\"],\""
                + a + "\":[]}}");
            BumpMtime(Path.Combine(memory, "blacklists.json"));
            Check(shared.AddMessage(a, "A", friendB!, "hello")
                    == BoardResult.Blocked,
                "uppercase blacklist key/value was not normalized");
            Check(shared.BlacklistNames(a).Count == 1,
                "blacklist duplicate keys were not unioned");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestPersonalNormalizeAndExternalDelete() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            string upper = uuid.ToString().ToUpperInvariant();
            File.WriteAllText(Path.Combine(dir, "names.json"),
                "{\"Names\":{\"" + upper + "\":{\"DisplayName\":\"X\","
                + "\"Reading\":\"\",\"CallName\":\"えっくす\",\"Updated\":\"\"}}}");
            var names = new NameMemoryStore(dir);
            Check(names.Get(uuid)?.CallName == "えっくす",
                "uppercase name key was not normalized");
            // 通常時の外部削除はメモリも空へ戻す
            File.Delete(Path.Combine(dir, "names.json"));
            Check(names.Get(uuid) == null,
                "external deletion of names.json was not reflected");

            File.WriteAllText(Path.Combine(dir, "birthdays.json"),
                "{\"Birthdays\":{\"" + upper + "\":{\"DisplayName\":\"X\","
                + "\"Month\":1,\"Day\":2,\"Source\":\"im\","
                + "\"LastCelebratedYear\":0,\"RezMonth\":0,\"RezDay\":0,"
                + "\"RezLastCelebratedYear\":0,\"Updated\":\"\"}}}");
            var birthdays = new BirthdayMemoryStore(dir);
            Check(birthdays.Get(uuid)?.Month == 1,
                "uppercase birthday key was not normalized");
            File.Delete(Path.Combine(dir, "birthdays.json"));
            Check(birthdays.Get(uuid) == null,
                "external deletion of birthdays.json was not reflected");

            File.WriteAllText(Path.Combine(dir, "timezones.json"),
                "{\"Timezones\":{\"" + upper + "\":{\"DisplayName\":\"X\","
                + "\"OffsetMinutes\":540,\"Label\":\"UTC+9\",\"Updated\":\"\"}}}");
            var timezones = new TimezoneMemoryStore(dir);
            Check(timezones.Get(uuid)?.OffsetMinutes == 540,
                "uppercase timezone key was not normalized");
            File.Delete(Path.Combine(dir, "timezones.json"));
            Check(timezones.Get(uuid) == null,
                "external deletion of timezones.json was not reflected");

            string greetPath = Path.Combine(dir, "greet-history.json");
            var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
            File.WriteAllText(greetPath,
                "{\"" + upper + "\":\"" + now.ToString("o") + "\"}");
            var greet = new GreetHistory(greetPath);
            Check(greet.RecentlyGreeted(uuid, now.AddDays(1), 7),
                "uppercase greet key was not normalized");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestBirthdayMergeImPriority() {
        var memory = new BirthdayEntry { Month = 3, Day = 4, Source = "public" };
        var loaded = new BirthdayEntry { Month = 3, Day = 4, Source = "im" };
        var resolved = BirthdayMemoryStore.ResolveMerge(memory, loaded);
        Check(resolved.Source == "im",
            "merge should keep Source=im (fail-closed for privacy)");
        var merged = BirthdayMemoryStore.MergeEntries(
            new BirthdayEntry { Month = 1, Day = 1, Source = "public", RezMonth = 5, RezDay = 6 },
            new BirthdayEntry { Month = 1, Day = 1, Source = "im" });
        Check(merged.Source == "im" && merged.RezMonth == 5,
            "duplicate-key merge should prefer im and fill rez day");
    }

    static void TestChatMemoryGuards() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            string path = Path.Combine(dir, uuid + ".json");
            // {} は空記憶と誤認せず退避する
            File.WriteAllText(path, "{}");
            var store = new ChatMemoryStore(dir);
            Check(store.GetTurns(uuid).Count == 0, "empty object turns");
            Check(!File.Exists(path)
                    && Directory.GetFiles(dir, "*.corrupt-*").Length == 1,
                "{} chat memory was not quarantined");
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                string quarantined = Directory.GetFiles(dir, "*.corrupt-*")[0];
                var mode = File.GetUnixFileMode(quarantined);
                Check(mode == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
                    "quarantined chat memory is not 600: " + mode);
            }
            // 外部削除でキャッシュ破棄
            store.AddTurn(uuid, "X", "hello", "hi");
            Check(store.GetTurns(uuid).Count == 1, "turn added");
            File.Delete(path);
            Check(store.GetTurns(uuid).Count == 0,
                "external deletion of chat memory was not reflected");
            // Clear 後の要約完了で復活しない
            for (int i = 0; i < ChatMemoryStore.MaxTurnsBeforeCompaction + 1; i++)
                store.AddTurn(uuid, "X", "u" + i, "a" + i);
            var begin = store.BeginCompaction(uuid);
            Check(begin != null, "compaction should begin");
            store.Clear(uuid);
            store.CompleteCompaction(uuid, begin!.Value.Item3, "summary");
            Check(store.GetSummary(uuid).Length == 0
                    && store.GetTurns(uuid).Count == 0,
                "compaction after Clear resurrected memory");
            Check(!File.Exists(path),
                "compaction after Clear recreated the file");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestStatsAndSocialDate() {
        Check(ConnectionStats.AddClamped(int.MaxValue, 1) == int.MaxValue,
            "stats count overflowed");
        Check(ConnectionStats.AddClamped(5, 2) == 7, "stats add");
        Check(SocialStateStore.IsValidDateJst("2026-12-30"), "valid date");
        Check(SocialStateStore.IsValidDateJst(""), "empty date");
        Check(!SocialStateStore.IsValidDateJst("2026/12/30"), "bad date format");
        Check(!SocialStateStore.IsValidDateJst("not-a-date"), "bad date");
        Check(!SocialStateStore.IsValidDateJst(null), "null date");
        string dir = NewDirectory();
        try {
            // 日付形式が壊れた状態ファイルは退避される
            File.WriteAllText(Path.Combine(dir, "social-state.json"),
                "{\"LastDraftDateJst\":\"garbage\"}");
            var store = new SocialStateStore(dir);
            Check(store.LastDraftDateJst == "",
                "invalid draft date should be treated as corrupt");
            Check(Directory.GetFiles(dir, "*.corrupt-*").Length == 1,
                "invalid social state was not quarantined");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestNotecardFallback() {
        string dir = NewDirectory();
        try {
            string bot = Path.Combine(dir, "bot");
            string bundled = Path.Combine(dir, "samples");
            Directory.CreateDirectory(bot);
            Directory.CreateDirectory(bundled);
            File.WriteAllText(Path.Combine(bot, "notecard.txt"), "");
            File.WriteAllText(Path.Combine(bundled, "notecard_sample.txt"),
                "bundled manual");
            File.WriteAllText(Path.Combine(bundled, "notecard_sample.en.txt"),
                "bundled manual en");
            var resolved = NotecardLanguage.ResolvePath(
                "ja", bot, new[] { bundled });
            Check(resolved.Path != null && !resolved.FromBotFolder
                    && resolved.Language == "ja",
                "empty bot notecard did not fall back to bundled");
            // 同言語のみ: 英語の同梱しか無ければ日本語ガイドは無し
            File.Delete(Path.Combine(bundled, "notecard_sample.txt"));
            var same = NotecardLanguage.ResolveSameLanguage(
                "ja", bot, new[] { bundled });
            Check(same.Path == null,
                "same-language resolve fell back to another language");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestSetupValidation() {
        Check(SetupWizard.IsValidBotNamePart("Alpha"), "normal name");
        Check(!SetupWizard.IsValidBotNamePart("../evil"), "dotdot rejected");
        Check(!SetupWizard.IsValidBotNamePart("a/b"), "separator rejected");
        Check(!SetupWizard.IsValidBotNamePart("a\\b"), "backslash rejected");
        Check(!SetupWizard.IsValidBotNamePart(""), "empty rejected");
        string dir = NewDirectory();
        try {
            var problems = SetupWizard.Precheck("ja", dir,
                Path.Combine(dir, "bots", "Alpha_Resident"),
                Path.Combine(dir, ".settings.xml"));
            Check(problems.Count > 0,
                "precheck should report missing samples");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestLoggerRecovery() {
        string dir = NewDirectory();
        try {
            // ".." を含む名前でも終了せず、安全なフォルダ名になる
            var logger = new SecondBot.Client.Logger("../evil", dir);
            logger.Info("first");
            string[] dirs = Directory.GetDirectories(dir);
            Check(dirs.Length == 1
                    && !Path.GetFileName(dirs[0]).Contains(".."),
                "logger username was not sanitized");
            // フォルダ削除後は再作成して復旧する
            Directory.Delete(dirs[0], true);
            logger.Info("second");
            Check(File.Exists(Path.Combine(dirs[0], Constants.LOGFILE)),
                "logger did not recreate the deleted folder");
            Check(SecondBot.Client.Logger.SanitizeDirectoryName("..") == "__",
                "sanitize dotdot");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestMigrationAtomicAndScope() {
        string dir = NewDirectory();
        try {
            string baseDir = Path.Combine(dir, "legacy");
            string botDir = Path.Combine(dir, "bots", "Bot_Resident");
            void Write(string relative, string text) {
                string full = Path.Combine(baseDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
            }
            Write(Path.Combine("log", "Bot_Resident", "log.txt"), "log");
            Write(Path.Combine("log", "Bot_Resident", "chat.txt.1"), "rotated");
            Write(Path.Combine("log", "Bot_Resident", "unknown.bin"), "bin");
            Write(Path.Combine("log", "Bot_Resident", "nested", "chat.txt"), "nested");
            Write(Path.Combine("log", "diary", "2026-01-01.md"), "diary");
            Write(Path.Combine("log", "diary", "notes.md"), "notes");
            string outside = Path.Combine(dir, "outside.txt");
            File.WriteAllText(outside, "outside");
            bool symlinkMade = false;
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                try {
                    File.CreateSymbolicLink(
                        Path.Combine(baseDir, "log", "Bot_Resident", "link.txt"),
                        outside);
                    symlinkMade = true;
                } catch {
                    // リンクを作れない環境ではこの確認だけ飛ばす
                }
            }
            int copied = BotData.MigrateLegacyFiles(baseDir, "Bot_Resident", botDir);
            Check(copied >= 0, "migration ran");
            bool Exists(string relative) =>
                File.Exists(Path.Combine(botDir, relative));
            Check(Exists(Path.Combine("log", "Bot_Resident", "log.txt"))
                    && Exists(Path.Combine("log", "Bot_Resident", "chat.txt.1"))
                    && Exists(Path.Combine("log", "diary", "2026-01-01.md")),
                "known legacy log files were not copied");
            Check(!Exists(Path.Combine("log", "Bot_Resident", "unknown.bin"))
                    && !Exists(Path.Combine("log", "Bot_Resident", "nested", "chat.txt"))
                    && !Exists(Path.Combine("log", "diary", "notes.md")),
                "unknown legacy log files were copied");
            if (symlinkMade)
                Check(!Exists(Path.Combine("log", "Bot_Resident", "link.txt")),
                    "symlinked legacy log was copied");
            Check(Directory.GetFiles(botDir, "*.tmp-migrate",
                    SearchOption.AllDirectories).Length == 0,
                "migration tmp files remain");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestLoginRetryEffective() {
        Check(LoginRetry.EffectiveFailureCount(1, 5) == 5,
            "file count should be used");
        Check(LoginRetry.EffectiveFailureCount(5, 1) == 5,
            "memory count should be used when file is unwritable");
        Check(SecondLifeFeedCommand.FailureMessage.Length > 0
                && !SecondLifeFeedCommand.FailureMessage.Contains("Exception"),
            "feed failure message should be fixed text");
    }

    static void TestGesturesAndDances() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "gestures.json");
            var uuid = UUID.Random();
            File.WriteAllText(path,
                "{\"reactions\":[{\"keyword\":\"hi\",\"gesture\":\"" + uuid
                + "\"}],\"random\":[\"" + uuid
                + "\"],\"praiseGesture\":\"" + uuid + "\"}");
            var gestures = new Gestures(path);
            // TryReact は再生しないキーワードで読み込みだけ起こす
            Check(!gestures.TryReact(null!, "no match"),
                "unmatched keyword should not react");
            using var doc = System.Text.Json.JsonDocument.Parse(
                "{\"praisegesture\":\"" + uuid + "\"}");
            Check(Gestures.ParsePraiseGesture(doc.RootElement) == uuid,
                "lowercase praiseGesture key was not read");
            var dances = BotData.ParseDances(
                "{\"ok\":[\"a\",\"b\",\"1000\"],"
                + "\"toolong\":[\"a\",\"b\",\"99999999\"]}");
            Check(dances.Count == 1 && dances.ContainsKey("ok"),
                "overlong dance duration was not dropped");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestVoiceFallback() {
        string dir = NewDirectory();
        try {
            string bot = Path.Combine(dir, "bot");
            string defaults = Path.Combine(dir, "defaults");
            Directory.CreateDirectory(Path.Combine(bot, "voice"));
            Directory.CreateDirectory(Path.Combine(defaults, "voice"));
            byte[] wav = new byte[100];
            System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
            System.Text.Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
            string custom = Path.Combine(bot, "voice", "un.wav");
            string bundled = Path.Combine(defaults, "voice", "un.wav");
            File.WriteAllText(custom, "this is not a wav file at all........");
            File.WriteAllBytes(bundled, wav);
            Check(!VoiceBackchannel.IsPlausibleWav(custom), "broken wav detected");
            Check(VoiceBackchannel.IsPlausibleWav(bundled), "valid wav header");
            string? played = null;
            int classifyCalls = 0;
            var channel = new VoiceBackchannel(bot, defaults,
                (text, token) => { classifyCalls++; return Task.FromResult("un"); },
                () => true,
                (name, path, started, token) => {
                    played = path;
                    started();
                    return Task.CompletedTask;
                });
            channel.HandleAsync("hello", CancellationToken.None)
                .GetAwaiter().GetResult();
            Check(played == bundled,
                "broken custom wav did not fall back to bundled");
            // 再生失敗でもクールダウンが効く (分類を連打しない)
            var failing = new VoiceBackchannel(bot, defaults,
                (text, token) => { classifyCalls++; return Task.FromResult("un"); },
                () => true,
                (name, path, started, token) =>
                    Task.FromException(new InvalidDataException("broken")));
            int before = classifyCalls;
            failing.HandleAsync("hello", CancellationToken.None)
                .GetAwaiter().GetResult();
            failing.HandleAsync("hello", CancellationToken.None)
                .GetAwaiter().GetResult();
            Check(classifyCalls == before + 1,
                "failure cooldown did not prevent repeated classification");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    // 保存停止 (退避失敗) 中の変更が、壊れたファイル削除で停止を解いた
    // 後の復元でも消えないこと。root では読み取り専用でも rename できる
    // ため、その環境では自己スキップする。
    static void TestBlockedSnapshotKeptOnRestore() {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        if (Environment.UserName == "root") return;
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "names.json");
            File.WriteAllText(path, "{ broken");
            File.SetUnixFileMode(dir,
                UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var store = new NameMemoryStore(dir);
            var mine = UUID.Random();
            var external = UUID.Random();
            store.SetCallName(mine, "Mine Resident", "みーちゃん");
            File.SetUnixFileMode(dir, UnixFileMode.UserRead
                | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            // 壊れたファイルを消して停止を解く (メモリは即保存される)
            File.Delete(path);
            Check(store.Get(mine)?.CallName == "みーちゃん",
                "blocked change lost when corrupt file was deleted");
            // その後に外部ファイルが復元されても停止中の変更が合流する
            File.WriteAllText(path, "{\"Names\":{\"" + external
                + "\":{\"DisplayName\":\"Ext Resident\",\"Reading\":\"\","
                + "\"CallName\":\"えくす\",\"Updated\":\"\"}}}");
            BumpMtime(path);
            Check(store.Get(mine)?.CallName == "みーちゃん",
                "blocked change lost on restore after unblock");
            Check(store.Get(external)?.CallName == "えくす",
                "restored entry lost on merge");
        } finally {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead
                | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(dir, true);
        }
    }
}
