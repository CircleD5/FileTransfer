using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using FileTransfer2;

namespace UT
{
    public class RestorePlanTests : IDisposable
    {
        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;

        public RestorePlanTests()
        {
            _config = _configFiles.LoadConfig();
        }

        public void Dispose() => _configFiles.Dispose();

        private static TransferTask Task(TransferAction action, string src, string dest)
        {
            var modes = TransferTask.ModesFor(action);
            return new TransferTask { Action = action, Source = src, Destination = dest, Mode = modes[0] };
        }

        [Fact]
        public void バックアップと配置の計画から_逆の順番で取り消しの計画が作られる()
        {
            var plan = new List<TransferTask>
            {
                Task(TransferAction.Backup, @"D:\BizAppData", @"D:\ReleaseBackup\v1.2.0"),
                Task(TransferAction.Deploy, @"C:\Release\v1.2.0\App", @"D:\App"),
            };

            var restore = RestorePlan.Create(plan, _config);

            Assert.Equal(2, restore.Count);
            // 1行目：配置の取り消し（後の行から戻す）
            Assert.Equal(TransferAction.Restore, restore[0].Action);
            Assert.Equal(FileTransferEngine.DeployBackupRoot(_config, "v1.2.0"), restore[0].Source);
            Assert.Equal(@"D:\App", restore[0].Destination);
            // 2行目：バックアップの取り消し（転送元と転送先が入れ替わる）
            Assert.Equal(@"D:\ReleaseBackup\v1.2.0", restore[1].Source);
            Assert.Equal(@"D:\BizAppData", restore[1].Destination);
            // 作った計画は、そのまま実行できる正しい内容
            Assert.All(restore, task => Assert.Null(task.Validate(_config, PlanKind.Restore)));
        }

        [Fact]
        public void 戻せない処理が混ざっている場合_作らない()
        {
            var plan = new List<TransferTask>
            {
                Task(TransferAction.Backup, @"D:\BizAppData", @"D:\ReleaseBackup\v1.2.0"),
                Task(TransferAction.Copy, @"D:\a.txt", @"D:\out"),
            };

            Assert.Null(RestorePlan.Create(plan, _config));
        }

        [Fact]
        public void 入力エラーがある場合や行がない場合_作らない()
        {
            Assert.Null(RestorePlan.Create(new List<TransferTask> { Task(TransferAction.Backup, @"D:\BizAppData", "") }, _config));
            Assert.Null(RestorePlan.Create(new List<TransferTask> { Task(TransferAction.Deploy, @"C:\App", @"D:\App") }, _config)); // リリース番号がない
            Assert.Null(RestorePlan.Create(new List<TransferTask>(), _config));
        }

        [Fact]
        public void 実行する前に作る場合_今まだバックアップがない行だけが入り_入力エラーの行は入らない()
        {
            var tasks = new List<TransferTask>
            {
                Task(TransferAction.Backup, @"D:\BizAppData", @"D:\ReleaseBackup\v1.2.0"),  // 前の実行でバックアップ済み（前の計画が持ち主）
                Task(TransferAction.Deploy, @"C:\Release\v1.2.0\App", @"D:\App"),           // これからバックアップを作る
                Task(TransferAction.Deploy, @"C:\App", @"D:\App2"),                          // 入力エラー（リリース番号がない）：実行されない
            };
            string dataSnapshot = Path.Combine(@"D:\ReleaseBackup\v1.2.0", FileTransferEngine.SnapshotName(@"D:\BizAppData"));

            var restore = RestorePlan.CreateBeforeRun(tasks, _config, path => path == dataSnapshot);

            var only = Assert.Single(restore);
            Assert.Equal(@"D:\App", only.Destination);
        }

        [Fact]
        public void 実行する前に作る場合_新しくバックアップを作る行がなければ作らない()
        {
            var tasks = new List<TransferTask> { Task(TransferAction.Backup, @"D:\BizAppData", @"D:\ReleaseBackup\v1.2.0") };

            Assert.Null(RestorePlan.CreateBeforeRun(tasks, _config, path => true));   // もう一度実行しただけ
            Assert.Null(RestorePlan.CreateBeforeRun(new List<TransferTask> { Task(TransferAction.Copy, @"D:\a.txt", @"D:\out") }, _config, path => false));
        }

        [Fact]
        public void 取り消すものが残っているか_どれかの行のバックアップがあれば残っている()
        {
            var plan = RestorePlan.Create(new List<TransferTask>
            {
                Task(TransferAction.Backup, @"D:\BizAppData", @"D:\ReleaseBackup\v1.2.0"),
                Task(TransferAction.Deploy, @"C:\Release\v1.2.0\App", @"D:\App"),
            }, _config);
            string dataSnapshot = Path.Combine(@"D:\ReleaseBackup\v1.2.0", FileTransferEngine.SnapshotName(@"D:\BizAppData"));

            Assert.True(RestorePlan.HasAnythingToUndo(plan, _config, path => path == dataSnapshot)); // 途中で止まり、1行だけ残っている
            Assert.False(RestorePlan.HasAnythingToUndo(plan, _config, path => false));               // 全部取り消した
        }

        [Fact]
        public void 計画は_取り消し待ち_外れたファイルの扱い待ち_完了に分かれる()
        {
            string dir = _config.RestorePlansDir;
            string root = _configFiles.Dir;
            Directory.CreateDirectory(dir);
            // 取り消し待ち：バックアップがある
            Directory.CreateDirectory(Path.Combine(root, "BK1", FileTransferEngine.SnapshotName(@"D:\App1")));
            TaskFile.Save(Path.Combine(dir, "P_20261213000001.tsv"), new[] { Task(TransferAction.Restore, Path.Combine(root, "BK1"), @"D:\App1") });
            // 外れたファイルの扱い待ち：バックアップはないが、置き場所がある（答える前に落ちた）
            string left = Path.Combine(root, "BK2", FileTransferEngine.SnapshotName(@"D:\App2") + ".left_20261213000000");
            Directory.CreateDirectory(left);
            File.WriteAllText(Path.Combine(left, "a.log"), "ログ");
            TaskFile.Save(Path.Combine(dir, "P_20261213000002.tsv"), new[] { Task(TransferAction.Restore, Path.Combine(root, "BK2"), @"D:\App2") });
            // 完了：何も残っていない
            TaskFile.Save(Path.Combine(dir, "P_20261213000003.tsv"), new[] { Task(TransferAction.Restore, Path.Combine(root, "BK3"), @"D:\App3") });

            PlanSet plans = RestorePlan.Classify(dir, _config, new LeftFiles(_config, new System.IO.Abstractions.FileSystem()), Directory.Exists);

            Assert.Equal(new[] { "P_20261213000001" }, plans.Pending);
            Assert.Equal(@"D:\App1", plans.Tasks["P_20261213000001"].Single().Destination);
            Assert.Equal(@"D:\App2", plans.LeftTasks.Single().Destination);
            Assert.Equal(new[] { Path.Combine(dir, "P_20261213000003.tsv") }, plans.Completed);
            Assert.Empty(plans.Errors);
            Assert.True(File.Exists(Path.Combine(dir, "P_20261213000003.tsv"))); // 消すのは呼び出し元
        }

        [Theory]
        [InlineData("\0\0\0\0\0\0\0\0")]               // 電源が切れて中身が 0 で埋まった
        [InlineData("Restore\tC:\\a:b:c\tD:\\App\tRestoreReplace\tFalse")] // 中のパスが読めない
        public void 中身が壊れた計画があっても_止まらず_読み込めない計画として取り消し待ちに残る(string content)
        {
            string dir = _config.RestorePlansDir;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "P_20261213000001.tsv"), content);

            PlanSet plans = RestorePlan.Classify(dir, _config, new LeftFiles(_config, new System.IO.Abstractions.FileSystem()), Directory.Exists);

            Assert.Equal(new[] { "P_20261213000001" }, plans.Pending);         // 消さない（人が確かめる）
            Assert.Empty(plans.Tasks["P_20261213000001"]);                      // 取り消しには使わない
            Assert.StartsWith("P_20261213000001.tsv: ", Assert.Single(plans.Errors));
        }

        [Fact]
        public void 取り消し用の計画は_名前の日時で新しい順に並ぶ()
        {
            var names = new[] { "B_20261201090000", "A_20261210090000", "手で置いた", "C_20261205090000" };

            Assert.Equal(new[] { "A_20261210090000", "C_20261205090000", "B_20261201090000", "手で置いた" }, RestorePlan.NewestFirst(names));
        }

        [Theory]
        [InlineData(0L, "0.0 KB")]
        [InlineData(1536L, "1.5 KB")]
        [InlineData(1024L * 1024 - 1, "1024.0 KB")]          // MB の手前は KB のまま
        [InlineData(1024L * 1024, "1.0 MB")]
        [InlineData(1024L * 1024 * 1024, "1.0 GB")]
        [InlineData(5L * 1024 * 1024 * 1024 * 1024, "5120.0 GB")] // GB より大きい単位は使わない
        public void 大きさは_KB_MB_GBのいちばん大きい単位で_小数1桁で表す(long bytes, string expected)
        {
            Assert.Equal(expected, RestorePlan.FormatSize(bytes));
        }

        [Fact]
        public void 実行した内容から作る取り消し用の保存先_プロファイル名と日時が付く()
        {
            string path = RestorePlan.PathForNewPlan(@"C:\RestorePlans", "Release", new DateTime(2026, 10, 13, 15, 30, 0), new[] { "Old_20261001090000", "手で置いた" });

            Assert.Equal(@"C:\RestorePlans\Release_20261013153000.tsv", path);
        }

        [Theory]
        [InlineData("Release_20261013153000")] // 同じプロファイルが同じ秒に終わった
        [InlineData("Another_20261013153000")] // 別のプロファイルが同じ秒に終わった（並びがプロファイル名の順になってしまう）
        [InlineData("Release_20261013152959", "Another_20261013153000")]
        public void 取り消し用の保存先_今ある計画のいちばん新しいものと同じ秒なら_その1秒後にする(params string[] existing)
        {
            string path = RestorePlan.PathForNewPlan(@"C:\RestorePlans", "Release", new DateTime(2026, 10, 13, 15, 30, 0), existing);

            Assert.Equal(@"C:\RestorePlans\Release_20261013153001.tsv", path);
        }

        [Fact]
        public void 取り消し用の保存先_時計が戻っていても_いちばん新しいものより後になり_新しい順のいちばん上に来る()
        {
            var existing = new[] { "Another_20261013160000", "Release_20261013153000" };

            string path = RestorePlan.PathForNewPlan(@"C:\RestorePlans", "Release", new DateTime(2026, 10, 13, 15, 0, 0), existing); // 1時間戻った

            Assert.Equal(@"C:\RestorePlans\Release_20261013160001.tsv", path);
            string name = Path.GetFileNameWithoutExtension(path);
            Assert.Equal(name, RestorePlan.NewestFirst(existing.Concat(new[] { name })).First());
        }
    }
}
