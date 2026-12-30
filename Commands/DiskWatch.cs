using System;
using System.IO;
using System.Text.Json;

namespace SecondBot.Client {
    // ディスク使用量の見守り。
    // 1時間ごとに、アプリのあるドライブの総容量・空き容量と
    // log/・memory/ フォルダのサイズを測って log/disk.json に
    // 直近値を残し、空きが少なくなっていたら警告文を返す
    // （呼び出し側がジャーナルとログファイルに出す）。
    // 計測や記録に失敗してもBOTは止めない。
    class DiskWatch {
        // 計測間隔。1秒タイマーから呼ばれても内部で間引く。
        // ディスクはゆっくりしか変わらないので1時間おきで十分。
        static readonly TimeSpan SampleInterval = TimeSpan.FromHours(1);
        // 空きが総容量のこの割合を下回ったら警告する。
        const double FreeWarnRatio = 0.10;
        // 割合によらず、空きがこれを下回ったら警告する。
        const long FreeWarnBytes = 1024L * 1024 * 1024;
        // 同じ警告を繰り返す最短間隔。
        static readonly TimeSpan WarnInterval = TimeSpan.FromHours(6);

        readonly object gate = new object();
        readonly string filePath;
        readonly string baseDirectory;
        // (総容量, 空き容量) を返す。テスト用に差し替えられる。
        readonly Func<(long TotalBytes, long FreeBytes)> driveSampler;
        DateTime nextSampleUtc = DateTime.MinValue;
        DateTime lastWarnUtc = DateTime.MinValue;

        public DiskWatch() : this(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "log", "disk.json"),
            AppDomain.CurrentDomain.BaseDirectory,
            null) {
        }

        // テスト用に保存先と計測方法を差し替えられる。
        public DiskWatch(string filePath, string baseDirectory,
                Func<(long TotalBytes, long FreeBytes)>? driveSampler) {
            this.filePath = filePath;
            this.baseDirectory = baseDirectory;
            this.driveSampler = driveSampler ?? SampleDrive;
            // 起動直後の最初の呼び出しで計測する。デプロイ直後に
            // 実データ（総容量・空き・フォルダサイズ）がログと
            // log/disk.json に残り、正しく測れているか確認できる。
        }

        // 計測時刻でなければ何もせずnullを返す。計測したら
        // log/disk.json を更新し、警告条件に当たれば警告文を、
        // 当たらなければnullを返す。
        public string? Check(DateTime nowUtc) {
            lock (gate) {
                if (nowUtc < nextSampleUtc) return null;
                nextSampleUtc = nowUtc + SampleInterval;
                try {
                    var (totalBytes, freeBytes) = driveSampler();
                    long logBytes = DirectorySize(Path.Combine(baseDirectory, "log"));
                    long memoryBytes = DirectorySize(Path.Combine(baseDirectory, "memory"));
                    double freeRatio = totalBytes > 0
                        ? (double)freeBytes / totalBytes : 0;
                    Console.WriteLine("disk: total=" + ToMb(totalBytes)
                        + "MB free=" + ToMb(freeBytes) + "MB ("
                        + (freeRatio * 100).ToString("0.0") + "%) log="
                        + ToMb(logBytes) + "MB memory=" + ToMb(memoryBytes) + "MB");
                    string? warning = Evaluate(nowUtc, totalBytes, freeBytes, freeRatio);
                    Save(nowUtc, totalBytes, freeBytes, freeRatio,
                        logBytes, memoryBytes, warning);
                    return warning;
                } catch (Exception ex) {
                    Console.WriteLine("disk watch failed: " + ex.GetType().Name);
                    return null;
                }
            }
        }

        string? Evaluate(DateTime nowUtc, long totalBytes, long freeBytes,
                double freeRatio) {
            bool low = totalBytes > 0
                && (freeRatio < FreeWarnRatio || freeBytes < FreeWarnBytes);
            if (!low || nowUtc - lastWarnUtc < WarnInterval) return null;
            lastWarnUtc = nowUtc;
            return "disk free space is low: " + ToMb(freeBytes) + "MB free of "
                + ToMb(totalBytes) + "MB (" + (freeRatio * 100).ToString("0.0") + "%)";
        }

        (long TotalBytes, long FreeBytes) SampleDrive() {
            string root = Path.GetPathRoot(Path.GetFullPath(baseDirectory)) ?? "/";
            var drive = new DriveInfo(root);
            // AvailableFreeSpace はユーザーごとのクォータを反映した
            // 実際に書ける空き容量。
            return (drive.TotalSize, drive.AvailableFreeSpace);
        }

        static long DirectorySize(string path) {
            try {
                if (!Directory.Exists(path)) return 0;
                long total = 0;
                foreach (string file in Directory.EnumerateFiles(
                        path, "*", SearchOption.AllDirectories)) {
                    try {
                        total += new FileInfo(file).Length;
                    } catch {
                        // 計測中に消えたファイルは飛ばす。
                    }
                }
                return total;
            } catch (Exception ex) {
                Console.WriteLine("disk watch: size measurement failed"
                    + " failed: " + ex.GetType().Name);
                return 0;
            }
        }

        void Save(DateTime nowUtc, long totalBytes, long freeBytes,
                double freeRatio, long logBytes, long memoryBytes,
                string? warning) {
            try {
                var data = new {
                    SampledAtUtc = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    TotalMb = ToMb(totalBytes),
                    FreeMb = ToMb(freeBytes),
                    FreePercent = Math.Round(freeRatio * 100, 1),
                    LogMb = ToMb(logBytes),
                    MemoryMb = ToMb(memoryBytes),
                    Warning = warning ?? "",
                };
                Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? ".");
                var tmp = filePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(data,
                    new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, filePath, true);
            } catch (Exception ex) {
                Console.WriteLine("disk record failed: " + ex.GetType().Name);
            }
        }

        static long ToMb(long bytes) => bytes / (1024 * 1024);
    }
}
