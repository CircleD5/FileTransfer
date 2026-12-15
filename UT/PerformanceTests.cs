using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Security.Cryptography;
using Xunit;
using Xunit.Abstractions;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 性能テスト：本物のディスク（一時フォルダ）で、複数のプロファイル・複数のステップ・複数の場所・いろいろな大きさのファイルを、
    /// 2回リリースしてから新しい順に取り消し、全部が元に戻ることと、かかった時間を確かめる。
    /// </summary>
    /// <remarks>
    /// <para>数百 MB を書くので、ふだんのテストでは流さない（Category=Performance。流すときは -trait "Category=Performance"）。</para>
    /// <para>時間は環境で変わるので、合否には使わず、出力に書くだけ。合否は「元に戻るか」「何もなくならないか」で決める。</para>
    /// <para>書き切る（DurableFile.Flush）分の上乗せが分かるよう、同じファイルを書き切らずにコピーしただけの時間も測る。</para>
    /// </remarks>
    [Trait("Category", "Performance")]
    public class PerformanceTests : IDisposable
    {
        private const int SmallFiles = 3000;              // 本番 A：小さいファイル（1〜8 KB）
        private const int MediumFiles = 100;              // 本番 B：1 MB のファイル
        private const int LargeFiles = 2;                 // 業務データ：256 MB のファイル
        private const int LargeSize = 256 * 1024 * 1024;

        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;
        private readonly ITestOutputHelper _output;
        private readonly IFileSystem _fs = new FileSystem();
        private readonly Random _random = new Random(1);

        private string Work(string relative) => Path.Combine(_configFiles.Dir, relative);
        private string AppA => Work(@"Prod\AppA");
        private string AppB => Work(@"Prod\AppB");
        private string Data => Work(@"Prod\Data");

        public PerformanceTests(ITestOutputHelper output)
        {
            _output = output;
            _config = _configFiles.LoadConfig();
        }

        public void Dispose() => _configFiles.Dispose();

        [Fact]
        public void 複数のプロファイルで2回リリースしてから新しい順に取り消すと_全部が元に戻り_増えたデータはなくならない()
        {
            Prepare();

            // 比べるための基準：書き切らずにコピーしただけの時間
            var watch = Stopwatch.StartNew();
            PlainCopy(AppA, Work(@"Plain\AppA"));
            PlainCopy(AppB, Work(@"Plain\AppB"));
            PlainCopy(Data, Work(@"Plain\Data"));
            Report("基準：書き切らずに3か所をコピーしただけ", watch);
            Directory.Delete(Work("Plain"), true);

            RunCycle(1, report: true);
            VerifyAll(1);
        }

        [Fact]
        public void リリースと取り消しを3分間繰り返しても_最後に全部が元に戻っていて_どの回の増えたデータもなくならない()
        {
            Prepare();

            var total = Stopwatch.StartNew();
            int cycle = 0;
            while (total.Elapsed < TimeSpan.FromMinutes(3))
            {
                cycle++;
                var watch = Stopwatch.StartNew();
                RunCycle(cycle, report: false);
                Report($"{cycle} 回目（リリース2回 → 取り消し2回）", watch);
            }
            Report($"合計 {cycle} 回", total);
            VerifyAll(cycle);
            Assert.True(cycle >= 2, "1回しか回らなかった（繰り返しを確かめられていない）");
        }

        /// <summary>本番3か所と、新しい版2つを作り、元の中身を覚えておく</summary>
        private void Prepare()
        {
            var watch = Stopwatch.StartNew();
            MakeTree(AppA, SmallFiles, () => _random.Next(1024, 8 * 1024), "old");
            MakeTree(AppB, MediumFiles, () => 1024 * 1024, "old");
            MakeTree(Data, LargeFiles, () => LargeSize, "data");
            MakeTree(Work(@"Release\v1.1\AppA"), SmallFiles, () => _random.Next(1024, 8 * 1024), "v1.1");
            MakeTree(Work(@"Release\v1.1\AppB"), MediumFiles, () => 1024 * 1024, "v1.1");
            MakeTree(Work(@"Release\v1.2\AppA"), SmallFiles, () => _random.Next(1024, 8 * 1024), "v1.2");
            MakeTree(Work(@"Release\v1.2\AppB"), MediumFiles, () => 1024 * 1024, "v1.2");
            Report("準備（テスト用のファイルを作る）", watch);
            _originalA = Hashes(AppA);
            _originalB = Hashes(AppB);
            _originalData = Hashes(Data);
        }

        private Dictionary<string, string> _originalA;
        private Dictionary<string, string> _originalB;
        private Dictionary<string, string> _originalData;

        /// <summary>
        /// 1回分：2回リリースしてから、新しい順に取り消す。確かめるのは VerifyAll（途中は確かめない）。
        /// </summary>
        private void RunCycle(int cycle, bool report)
        {
            // 1回目のリリース（プロファイル Release1）：業務データのバックアップ → 本番 A・B に v1.1 を配置
            RunRelease("Release1", Release1(), report);

            // リリースの後に業務データが増えた（回ごとに違う名前と中身）
            File.WriteAllText(Path.Combine(Data, AddedName(cycle)), AddedContent(cycle));

            // 2回目のリリース（プロファイル Release2）：本番 A・B に v1.2 を配置
            var release2 = new List<TransferTask>
            {
                Task(TransferAction.Deploy, Work(@"Release\v1.2\AppA"), AppA, TransferMode.DeployReplace),
                Task(TransferAction.Deploy, Work(@"Release\v1.2\AppB"), AppB, TransferMode.DeployReplace),
            };
            RunRelease("Release2", release2, report);

            // 新しい順に取り消す（画面の「いちばん新しいリリースを取り消す」を2回押すのと同じ）
            UndoNewest("取り消し 1回目（Release2）", report);
            UndoNewest("取り消し 2回目（Release1）", report);
        }

        /// <summary>1回目のリリースの計画</summary>
        private List<TransferTask> Release1() => new List<TransferTask>
        {
            Task(TransferAction.Backup, Data, Work(@"DataBackup\v1.1"), TransferMode.BackupCopy),
            Task(TransferAction.Deploy, Work(@"Release\v1.1\AppA"), AppA, TransferMode.DeployReplace),
            Task(TransferAction.Deploy, Work(@"Release\v1.1\AppB"), AppB, TransferMode.DeployReplace),
        };

        private static string AddedName(int cycle) => $"after_release1_{cycle}.csv";
        private static string AddedContent(int cycle) => $"{cycle} 回目のリリースの後のデータ";

        /// <summary>
        /// 最後に1回だけ確かめる：本番3か所が全部元に戻り、どの回で増えた業務データもなくならず、バックアップ先には何も残らない。
        /// その後、外れたファイルを片付けると、取り消し用の計画も含めて何も残らない。
        /// </summary>
        private void VerifyAll(int cycles)
        {
            var watch = Stopwatch.StartNew();
            Assert.Equal(_originalA, Hashes(AppA));
            Assert.Equal(_originalB, Hashes(AppB));
            Assert.Equal(_originalData, Hashes(Data));

            // どの回の増えたデータも、外れたファイルの置き場所に、そのままある
            var leftFiles = new LeftFiles(_config, _fs);
            List<LeftFolder> left = leftFiles.Find(Release1().Select(task => RestorePlan.Create(new[] { task }, _config).Single()));
            for (int cycle = 1; cycle <= cycles; cycle++)
            {
                int n = cycle;
                Assert.True(left.Any(folder =>
                {
                    string file = Path.Combine(folder.Folder, AddedName(n));
                    return File.Exists(file) && File.ReadAllText(file) == AddedContent(n);
                }), $"{n} 回目に増えたデータがなくなった");
            }
            // 配置のバックアップ先には、何も残らない
            Assert.Empty(Directory.GetFileSystemEntries(Path.GetFullPath(_config.BackupDir)));

            // 外れたファイルを片付けると、取り消し用の計画も使い終わり、何も残らない
            leftFiles.Delete(left);
            foreach (string completed in RestorePlan.Classify(_config.RestorePlansDir, _config, leftFiles, Directory.Exists).Completed) File.Delete(completed);
            Assert.Empty(Directory.GetFiles(_config.RestorePlansDir, "*.tsv"));
            Assert.Empty(Directory.GetFileSystemEntries(Work(@"DataBackup\v1.1")));
            Report("最後の確認（全部のファイルのハッシュを比べる）", watch);
        }

        /// <summary>
        /// 画面の「すべて実行」と同じ順で、リリースを1つ実行する（先に取り消し用の計画を作ってから、1行ずつ実行する）。
        /// </summary>
        private void RunRelease(string profile, List<TransferTask> tasks, bool report)
        {
            Directory.CreateDirectory(_config.RestorePlansDir);
            List<TransferTask> plan = RestorePlan.CreateBeforeRun(tasks, _config, Directory.Exists);
            IEnumerable<string> existing = Directory.GetFiles(_config.RestorePlansDir, "*.tsv").Select(Path.GetFileNameWithoutExtension);
            TaskFile.Save(RestorePlan.PathForNewPlan(_config.RestorePlansDir, profile, DateTime.Now, existing), plan);

            var engine = new FileTransferEngine(_ => { }, _config, _fs);
            for (int i = 0; i < tasks.Count; i++)
            {
                var watch = Stopwatch.StartNew();
                Assert.True(engine.ProcessRow(tasks[i], i + 1));
                if (report) Report($"{profile} {i + 1}行目 {tasks[i].Action}: {Path.GetFileName(tasks[i].Destination)}", watch);
            }
        }

        /// <summary>
        /// いちばん新しい取り消し用の計画を実行し、使い終わった計画を消す（画面の「いちばん新しいリリースを取り消す」と同じ）。
        /// </summary>
        private void UndoNewest(string label, bool report)
        {
            PlanSet plans = RestorePlan.Classify(_config.RestorePlansDir, _config, new LeftFiles(_config, _fs), Directory.Exists);
            Assert.Empty(plans.Errors);
            string newest = plans.Pending.First();
            var engine = new FileTransferEngine(_ => { }, _config, _fs);
            var watch = Stopwatch.StartNew();
            int lineNo = 1;
            foreach (TransferTask task in plans.Tasks[newest]) engine.ProcessRow(task, lineNo++);
            if (report) Report($"{label}（{plans.Tasks[newest].Count} 行）", watch);
            foreach (string completed in RestorePlan.Classify(_config.RestorePlansDir, _config, new LeftFiles(_config, _fs), Directory.Exists).Completed) File.Delete(completed);
        }

        private static TransferTask Task(TransferAction action, string source, string destination, TransferMode mode) =>
            new TransferTask { Action = action, Source = source, Destination = destination, Mode = mode };

        /// <summary>count 個のファイルを、10 個ずつのフォルダに分けて作る（中身は乱数。先頭に tag を書いて版を見分ける）</summary>
        private void MakeTree(string root, int count, Func<int> size, string tag)
        {
            var buffer = new byte[1024 * 1024];
            for (int i = 0; i < count; i++)
            {
                string path = Path.Combine(root, $"dir{i / 10:D4}", $"file{i:D5}.bin");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                {
                    byte[] head = System.Text.Encoding.UTF8.GetBytes(tag);
                    stream.Write(head, 0, head.Length);
                    for (int left = size(); left > 0; left -= buffer.Length)
                    {
                        _random.NextBytes(buffer);
                        stream.Write(buffer, 0, Math.Min(left, buffer.Length));
                    }
                }
            }
        }

        /// <summary>書き切らずに、ただコピーする（基準の時間を測る用）</summary>
        private static void PlainCopy(string from, string to)
        {
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string dest = Path.Combine(to, file.Substring(from.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(file, dest);
            }
        }

        /// <summary>フォルダの中のファイル（相対パス → SHA-256）</summary>
        private static Dictionary<string, string> Hashes(string folder)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
                    file => file.Substring(folder.Length + 1),
                    file =>
                    {
                        using (var stream = File.OpenRead(file)) return BitConverter.ToString(sha.ComputeHash(stream));
                    },
                    StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>かかった時間を出力に書く</summary>
        private void Report(string label, Stopwatch watch)
        {
            _output.WriteLine($"{watch.Elapsed.TotalSeconds,8:0.00} 秒  {label}");
        }
    }
}
