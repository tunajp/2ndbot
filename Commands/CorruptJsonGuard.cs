using System.Text.Json;

namespace SecondBot.Client {

    // 個人ごとの小さなJSONファイル (呼び名・誕生日・タイムゾーン) が
    // 壊れていたときに、次の保存で元ファイルを上書きして全員分を
    // 復旧不能にしないための共通処理 (issue #191)。
    // 会話記憶ファイルの issue #182 と同じ考え方。
    //
    // - 外部編集の保存途中 (一時的に空・途中まで) を壊れたと誤判定
    //   しないよう、読み込みは短い間隔で数回試す
    // - それでも読めなければ日時付きの名前へ退避し、最大3世代残す
    // - 退避ファイルは所有者だけ読み書きできる権限にそろえる
    // - ログには中身・パス・相手の識別子を出さず、ファイルの種類と
    //   例外の種類だけ残す
    internal static class CorruptJsonGuard {
        internal const int MaxGenerations = 3;
        private const int LoadAttempts = 3;
        private const int RetryDelayMilliseconds = 50;

        // 読んで検証まで通れば値を返す。空・null・検証NG・JSON破損は
        // 壊れたファイルとして例外を投げる (呼び出し側が退避する)。
        internal static T LoadWithRetry<T>(string path, Func<T, bool> isValid)
                where T : class {
            Exception? lastError = null;
            for (int attempt = 0; attempt < LoadAttempts; attempt++) {
                if (attempt > 0) Thread.Sleep(RetryDelayMilliseconds);
                try {
                    string json = File.ReadAllText(path);
                    var loaded = JsonSerializer.Deserialize<T>(json);
                    if (loaded == null || !isValid(loaded))
                        throw new InvalidDataException("json file is empty or invalid");
                    return loaded;
                } catch (Exception e) when (e is JsonException
                        or InvalidDataException or IOException
                        or UnauthorizedAccessException) {
                    lastError = e;
                }
            }
            throw lastError!;
        }

        // 壊れたファイルを日時付きの名前へ移動する。成功したら true。
        // 失敗したら false (呼び出し側は保存を止めて上書きを避ける)。
        internal static bool TryQuarantine(string path, string label, string reasonType) {
            try {
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string quarantinePath = path + ".corrupt-" + stamp;
                for (int suffix = 2; File.Exists(quarantinePath); suffix++)
                    quarantinePath = path + ".corrupt-" + stamp + "-" + suffix;
                File.Move(path, quarantinePath);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                    try {
                        File.SetUnixFileMode(quarantinePath,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    } catch {
                        // 権限をそろえられなくても退避自体は成立させる
                    }
                }
                string pattern = Path.GetFileName(path) + ".corrupt-*";
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) {
                    var generations = Directory.GetFiles(directory, pattern)
                        .OrderByDescending(file => file, StringComparer.Ordinal)
                        .ToList();
                    foreach (string old in generations.Skip(MaxGenerations)) {
                        try {
                            File.Delete(old);
                        } catch (Exception e) {
                            Console.WriteLine(label
                                + " corrupt cleanup error: " + e.GetType().Name);
                        }
                    }
                }
                Console.WriteLine(label
                    + " load error: quarantined corrupt file reason=" + reasonType);
                return true;
            } catch (Exception e) {
                Console.WriteLine(label
                    + " load error: quarantine failed reason=" + e.GetType().Name
                    + " (saving disabled until the file is fixed or removed)");
                return false;
            }
        }
    }
}
