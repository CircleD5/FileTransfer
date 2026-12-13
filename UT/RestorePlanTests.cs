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
        public void 実行した行から作る場合_戻す元のバックアップがある行だけになる()
        {
            var executed = new List<TransferTask>
            {
                Task(TransferAction.Backup, @"D:\BizAppData", @"D:\ReleaseBackup\v1.2.0"),
                Task(TransferAction.Deploy, @"C:\Release\v1.2.0\App", @"D:\App"), // バックアップのコピーの途中で止まった（バックアップがない）
            };
            string dataSnapshot = Path.Combine(@"D:\ReleaseBackup\v1.2.0", FileTransferEngine.SnapshotName(@"D:\BizAppData"));

            var restore = RestorePlan.CreateFromExecuted(executed, _config, path => path == dataSnapshot);

            // 配置の行は入らない（本番は変わっていないので、取り消すものがない）
            var only = Assert.Single(restore);
            Assert.Equal(@"D:\BizAppData", only.Destination);
        }

        [Fact]
        public void 実行した行から作る場合_戻すものがなければ作らない()
        {
            var executed = new List<TransferTask> { Task(TransferAction.Backup, @"D:\BizAppData", @"D:\ReleaseBackup\v1.2.0") };

            Assert.Null(RestorePlan.CreateFromExecuted(executed, _config, path => false));
            Assert.Null(RestorePlan.CreateFromExecuted(new List<TransferTask> { Task(TransferAction.Copy, @"D:\a.txt", @"D:\out") }, _config, path => true));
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

        /// <summary>
        /// 本番から外れたファイルの置き場所を、一時フォルダの中に作る（中は元のパスの形：D\App\…）。
        /// </summary>
        private LeftFolder MakeLeftFolder(string target, params string[] relativeFiles)
        {
            string folder = Path.Combine(_configFiles.Dir, "BK", "abc.left_20261213000000");
            foreach (string relative in relativeFiles)
            {
                string path = Path.Combine(folder, FileTransferEngine.OriginalPathFolder(target), relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, relative);
            }
            File.WriteAllText(folder + FileTransferEngine.LeftFilesSuffix, "#base\t" + FileTransferEngine.OriginalPathFolder(target));
            return new LeftFolder { Folder = folder, Target = target, Task = Task(TransferAction.Restore, Path.Combine(_configFiles.Dir, "BK"), target) };
        }

        [Fact]
        public void 本番から外れたファイルを残すと_選んだフォルダに元のパスの形で移り_置き場所は消える()
        {
            LeftFolder left = MakeLeftFolder(@"D:\App", @"Logs\a.log", "order.csv");
            string destination = Path.Combine(_configFiles.Dir, "Kept");

            Assert.Equal(2, RestorePlan.MoveLeftFiles(new[] { left }, destination, _config.Msg));

            Assert.Equal(@"Logs\a.log", File.ReadAllText(Path.Combine(destination, @"D\App\Logs\a.log")));
            Assert.Equal("order.csv", File.ReadAllText(Path.Combine(destination, @"D\App\order.csv")));
            Assert.False(Directory.Exists(left.Folder));
            Assert.False(File.Exists(left.Folder + FileTransferEngine.LeftFilesSuffix));
        }

        [Fact]
        public void 本番から外れたファイルを残す先は_取り消した日時の新しいフォルダ()
        {
            var now = new DateTime(2026, 12, 13, 9, 30, 0);
            string first = RestorePlan.NewLeftFilesDestination(_config, now);
            Assert.Equal(Path.Combine(_config.LeftFilesDir, "20261213_093000"), first);

            // 同じ秒にもう一度残すと、連番を付けた別のフォルダ
            Directory.CreateDirectory(first);
            Assert.Equal(Path.Combine(_config.LeftFilesDir, "20261213_093000_2"), RestorePlan.NewLeftFilesDestination(_config, now));
        }

        /// <summary>
        /// 元のパスの形になっていない置き場所（中が本番と同じ形）を作る。target が長くても置けるように。
        /// </summary>
        private LeftFolder MakePlainLeftFolder(string target, string relativeFile)
        {
            string folder = Path.Combine(_configFiles.Dir, "BK", "abc.left_20261213000000");
            string path = Path.Combine(folder, relativeFile);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "中身");
            return new LeftFolder { Folder = folder, Target = target, Task = Task(TransferAction.Restore, Path.Combine(_configFiles.Dir, "BK"), target) };
        }

        [Fact]
        public void 残すとき元のパスの形では長すぎる本番の分は_英数字のフォルダに置き_元の場所を一覧に書く()
        {
            string target = @"\\server\share\" + new string('x', 150);
            LeftFolder left = MakePlainLeftFolder(target, "order.csv");
            string destination = Path.Combine(_configFiles.Dir, "Kept");
            Assert.True(Path.Combine(destination, FileTransferEngine.OriginalPathFolder(target), "order.csv").Length > FileTransferEngine.MaxFilePathLength); // 前提

            Assert.Equal(1, RestorePlan.MoveLeftFiles(new[] { left }, destination, _config.Msg));

            string id = FileTransferEngine.SnapshotName(target);
            Assert.Equal("中身", File.ReadAllText(Path.Combine(destination, id, "order.csv")));
            string[] note = File.ReadAllLines(Path.Combine(destination, id + ".txt"));
            Assert.Equal(_config.Msg.Profile.LeftFilesNoteHeader, note[0]);
            Assert.Equal(Path.Combine(id, "order.csv") + "\t" + Path.Combine(target, "order.csv"), note[1]);
            Assert.False(Directory.Exists(left.Folder));
        }

        [Fact]
        public void 残すとき英数字のフォルダでも長すぎるファイルは_連番の名前で置き_元の場所を一覧に書く()
        {
            string relative = new string('y', 130) + ".csv";
            LeftFolder left = MakePlainLeftFolder(@"D:\App", relative);
            string destination = Path.Combine(_configFiles.Dir, new string('k', 40));

            Assert.Equal(1, RestorePlan.MoveLeftFiles(new[] { left }, destination, _config.Msg));

            string id = FileTransferEngine.SnapshotName(@"D:\App");
            Assert.Equal("中身", File.ReadAllText(Path.Combine(destination, id, "1.csv")));
            Assert.Equal(Path.Combine(id, "1.csv") + "\t" + Path.Combine(@"D:\App", relative), File.ReadAllLines(Path.Combine(destination, id + ".txt"))[1]);
        }

        [Fact]
        public void 残す先そのものが長すぎるときは_何も移さずに止める()
        {
            LeftFolder left = MakeLeftFolder(@"D:\App", "order.csv");
            string destination = Path.Combine(_configFiles.Dir, new string('z', 150));

            Assert.Throws<PathTooLongException>(() => RestorePlan.MoveLeftFiles(new[] { left }, destination, _config.Msg));

            Assert.True(File.Exists(Path.Combine(left.Folder, @"D\App\order.csv"))); // 置き場所にそのまま残る（次に起動したときに、また聞く）
            Assert.False(Directory.Exists(destination));
        }

        [Fact]
        public void 元のパスの形になっていない置き場所でも_残すときは元のパスの形にする()
        {
            // 長すぎて元のパスを付けなかった・取り消しの途中で落ちて残った（中が本番と同じ形）
            string folder = Path.Combine(_configFiles.Dir, "BK", "abc.rolledback_20261213000000");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "order.csv"), "注文");
            var left = new LeftFolder { Folder = folder, Target = @"\\server\share\App", Task = Task(TransferAction.Restore, Path.Combine(_configFiles.Dir, "BK"), @"\\server\share\App") };

            Assert.Equal(@"server\share\App\order.csv", RestorePlan.LeftFilesIn(left).Single().Item2);
        }

        [Fact]
        public void 本番から外れたファイルを消すと_置き場所も一覧も消える()
        {
            LeftFolder left = MakeLeftFolder(@"D:\App", "order.csv", @"Logs\a.log");
            File.SetAttributes(Path.Combine(left.Folder, @"D\App\order.csv"), FileAttributes.ReadOnly); // 読み取り専用でも消せる

            Assert.Equal(2, RestorePlan.DeleteLeftFiles(new[] { left }));

            Assert.False(Directory.Exists(left.Folder));
            Assert.False(File.Exists(left.Folder + FileTransferEngine.LeftFilesSuffix));
        }

        [Fact]
        public void 取り消し用の計画は_名前の日時で新しい順に並ぶ()
        {
            var names = new[] { "B_20261201090000", "A_20261210090000", "手で置いた", "C_20261205090000" };

            Assert.Equal(new[] { "A_20261210090000", "C_20261205090000", "B_20261201090000", "手で置いた" }, RestorePlan.NewestFirst(names));
        }

        [Fact]
        public void 実行した内容から作る取り消し用の保存先_プロファイル名と日時が付く()
        {
            string path = RestorePlan.PathForExecuted(@"C:\RestorePlans", "Release", new DateTime(2026, 10, 13, 15, 30, 0));

            Assert.Equal(@"C:\RestorePlans\Release_20261013153000.tsv", path);
        }
    }
}
