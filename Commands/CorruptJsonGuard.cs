using System.Security.Cryptography;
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
        internal static T LoadWithRetry<T>(string path, Func<T, bool> isValid,
                string? requiredProperty = null)
                where T : class {
            Exception? lastError = null;
            for (int attempt = 0; attempt < LoadAttempts; attempt++) {
                if (attempt > 0) Thread.Sleep(RetryDelayMilliseconds);
                try {
                    string json = File.ReadAllText(path);
                    // キー名の大小文字違いや {} を「空の正常ファイル」と
                    // 誤認して次回保存で上書き消去しない (issue #195)。
                    // 大小文字は無視して読み、必須キーが無いものは壊れた扱い。
                    if (requiredProperty != null) {
                        using var doc = JsonDocument.Parse(json);
                        bool found = doc.RootElement.ValueKind == JsonValueKind.Object
                            && doc.RootElement.EnumerateObject().Any(p =>
                                p.Name.Equals(requiredProperty,
                                    StringComparison.OrdinalIgnoreCase));
                        if (!found)
                            throw new InvalidDataException(
                                "json file is missing required property");
                    }
                    var loaded = JsonSerializer.Deserialize<T>(json,
                        new JsonSerializerOptions {
                            PropertyNameCaseInsensitive = true });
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

        // 保存停止に入った時点の辞書の複製 (issue #200)。停止中の変更を
        // 修復後の読み直しで消さないよう、差分判定の基準に使う。
        internal static Dictionary<string, T> CloneDictionary<T>(
                Dictionary<string, T> source) {
            string json = JsonSerializer.Serialize(source);
            return JsonSerializer.Deserialize<Dictionary<string, T>>(json)
                ?? new Dictionary<string, T>();
        }

        // 保存停止中の変更 (snapshot との差分) だけを修復後ファイルの
        // 内容へ適用する (issue #200)。削除は snapshot にあったキーが
        // current に無いことで判定するので、外部編集で追加された
        // キーを誤って消さない。同一キーが両方で変わっていた場合は
        // メモリ側 (停止中の変更) を優先する。適用した件数を返す。
        internal static int MergePendingChanges<T>(
                Dictionary<string, T> snapshot,
                Dictionary<string, T> current,
                Dictionary<string, T> loaded,
                Func<T, T, T>? resolveConflict = null) {
            int applied = 0;
            foreach (var kv in current) {
                bool changed = !snapshot.TryGetValue(kv.Key, out var before)
                    || JsonSerializer.Serialize(before)
                        != JsonSerializer.Serialize(kv.Value);
                if (changed) {
                    loaded[kv.Key] = resolveConflict != null
                            && loaded.TryGetValue(kv.Key, out var existing)
                        ? resolveConflict(kv.Value, existing)
                        : kv.Value;
                    applied++;
                }
            }
            foreach (string key in snapshot.Keys) {
                if (!current.ContainsKey(key) && loaded.Remove(key)) applied++;
            }
            return applied;
        }

        // 辞書キー (UUID) を小文字へ正規化する (issue #200)。大文字キーで
        // 書かれた外部編集が別人の記録として残ったり、照合に当たらなく
        // なったりしないようにする。重複したら merge で1つにする。
        internal static Dictionary<string, T> NormalizeKeys<T>(
                Dictionary<string, T> source,
                Func<T, T, T>? merge = null) {
            var result = new Dictionary<string, T>();
            foreach (var kv in source) {
                string key = kv.Key.ToLowerInvariant();
                if (result.TryGetValue(key, out var existing) && merge != null)
                    result[key] = merge(existing, kv.Value);
                else if (!result.ContainsKey(key))
                    result[key] = kv.Value;
                else
                    result[key] = kv.Value;
            }
            return result;
        }

        // 保存停止中のファイルが「同じmtime・同じ内容のまま」か判定する
        // ための内容ハッシュ。mtime一致でも中身が直っていれば読み直せる
        // ようにする (issue #200)。読めなければ null。
        internal static string? FileHash(string path) {
            try {
                using var stream = File.OpenRead(path);
                return Convert.ToHexString(SHA256.HashData(stream));
            } catch {
                return null;
            }
        }

        // 退避ファイル (.corrupt-*) が残っているか。
        internal static bool HasQuarantineFiles(string path) {
            try {
                string? directory = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(directory)
                        || !Directory.Exists(directory)) return false;
                return Directory.GetFiles(directory,
                    Path.GetFileName(path) + ".corrupt-*").Length > 0;
            } catch {
                return false;
            }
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
                // 世代掃除の失敗で退避自体を失敗扱いにしない
                try {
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
                } catch (Exception e) {
                    Console.WriteLine(label
                        + " corrupt cleanup error: " + e.GetType().Name);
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
