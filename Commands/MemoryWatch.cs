using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SecondBot.Client {
    // メモリ使用量の見守り。
    // 10分ごとにワーキングセット（RSS相当）とGCヒープを測って
    // log/memory.json に直近値を残し、増え続けていたり上限に
    // 近づいていたら警告文を返す（呼び出し側がジャーナルと
    // ログファイルに出す）。計測や記録に失敗してもBOTは止めない。
    class MemoryWatch {
        // 計測間隔。1秒タイマーから呼ばれても内部で間引く。
        static readonly TimeSpan SampleInterval = TimeSpan.FromMinutes(10);
        // 増加判定の比較対象として保持する期間。
        static readonly TimeSpan HistorySpan = TimeSpan.FromHours(24);
        // これより新しいサンプルとは増加を比べない（起動直後の
        // 一時的な増減で警告しないため）。
        static readonly TimeSpan GrowthMinAge = TimeSpan.FromHours(1);
        // systemdのMemoryMax（700MB）に近づいたら警告する絶対値。
        const long AbsoluteWarnBytes = 500L * 1024 * 1024;
        // 増加警告の条件: 比較対象から +100MB以上かつ +50%以上。
        const long GrowthWarnBytes = 100L * 1024 * 1024;
        const double GrowthWarnRatio = 1.5;
        // 同じ警告を繰り返す最短間隔。
        static readonly TimeSpan WarnInterval = TimeSpan.FromHours(1);

        readonly object gate = new object();
        readonly string filePath;
        readonly Func<long> workingSetSampler;
        readonly Func<long> gcHeapSampler;
        readonly List<(DateTime AtUtc, long WorkingSetBytes)> history =
            new List<(DateTime, long)>();
        DateTime nextSampleUtc;
        DateTime lastAbsoluteWarnUtc = DateTime.MinValue;
        DateTime lastGrowthWarnUtc = DateTime.MinValue;
        long peakWorkingSetBytes;

        public MemoryWatch() : this(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "log", "memory.json"),
            () => {
                using var process = Process.GetCurrentProcess();
                return process.WorkingSet64;
            },
            () => GC.GetTotalMemory(false)) {
        }

        // テスト用に保存先と計測方法を差し替えられる。
        public MemoryWatch(string filePath, Func<long> workingSetSampler,
                Func<long> gcHeapSampler) {
            this.filePath = filePath;
            this.workingSetSampler = workingSetSampler;
            this.gcHeapSampler = gcHeapSampler;
            // 起動直後はログイン処理でメモリが落ち着いていないので、
            // 最初の計測は10分後にして、それを基準にする。
            this.nextSampleUtc = DateTime.UtcNow + SampleInterval;
        }

        // 計測時刻でなければ何もせずnullを返す。計測したら
        // log/memory.json を更新し、警告条件に当たれば警告文を、
        // 当たらなければnullを返す。
        public string? Check(DateTime nowUtc) {
            lock (gate) {
                if (nowUtc < nextSampleUtc) return null;
                nextSampleUtc = nowUtc + SampleInterval;
                try {
                    long workingSet = workingSetSampler();
                    long gcHeap = gcHeapSampler();
                    history.Add((nowUtc, workingSet));
                    history.RemoveAll(s => nowUtc - s.AtUtc > HistorySpan);
                    if (workingSet > peakWorkingSetBytes) {
                        peakWorkingSetBytes = workingSet;
                    }
                    Console.WriteLine("memory: workingSet=" + ToMb(workingSet)
                        + "MB gcHeap=" + ToMb(gcHeap) + "MB");
                    string? warning = Evaluate(nowUtc, workingSet);
                    Save(nowUtc, workingSet, gcHeap, warning);
                    return warning;
                } catch (Exception ex) {
                    Console.WriteLine("memory watch failed: " + ex.GetType().Name);
                    return null;
                }
            }
        }

        string? Evaluate(DateTime nowUtc, long workingSet) {
            if (workingSet >= AbsoluteWarnBytes
                    && nowUtc - lastAbsoluteWarnUtc >= WarnInterval) {
                lastAbsoluteWarnUtc = nowUtc;
                return "working set " + ToMb(workingSet)
                    + "MB is approaching the 700MB limit";
            }
            // 1時間以上前の最古のサンプルと比べる。
            foreach (var sample in history) {
                if (nowUtc - sample.AtUtc < GrowthMinAge) break;
                long growth = workingSet - sample.WorkingSetBytes;
                if (growth >= GrowthWarnBytes
                        && workingSet >= sample.WorkingSetBytes * GrowthWarnRatio
                        && nowUtc - lastGrowthWarnUtc >= WarnInterval) {
                    lastGrowthWarnUtc = nowUtc;
                    return "working set grew from " + ToMb(sample.WorkingSetBytes)
                        + "MB to " + ToMb(workingSet) + "MB since "
                        + sample.AtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ");
                }
                break;
            }
            return null;
        }

        void Save(DateTime nowUtc, long workingSet, long gcHeap, string? warning) {
            try {
                var oldest = history.Count > 0 ? history[0] : (nowUtc, workingSet);
                var data = new {
                    SampledAtUtc = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    WorkingSetMb = ToMb(workingSet),
                    GcHeapMb = ToMb(gcHeap),
                    PeakWorkingSetMb = ToMb(peakWorkingSetBytes),
                    OldestSampleAtUtc = oldest.Item1.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    OldestWorkingSetMb = ToMb(oldest.Item2),
                    Warning = warning ?? "",
                };
                Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? ".");
                var tmp = filePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(data,
                    new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, filePath, true);
            } catch (Exception ex) {
                Console.WriteLine("memory record failed: " + ex.GetType().Name);
            }
        }

        static long ToMb(long bytes) => bytes / (1024 * 1024);
    }
}
