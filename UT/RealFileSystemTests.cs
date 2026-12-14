using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 本物のファイルシステムでしか確かめられない動きのテスト（偽物の MockFileSystem では再現できないもの）。
    /// ・ジャンクション（フォルダのリンク）：.NET Framework はリンクの先までたどるので、本物で確かめる
    /// ・使用中の印（.lock）：ほかから開けない形で開く、閉じると消える、は本物の Windows の動き
    /// すべて一時フォルダの中で行い、終わったら消す。
    /// </summary>
    public class RealFileSystemTests : IDisposable
    {
        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly List<string> _links = new List<string>();
        private readonly List<string> _logs = new List<string>();
        private readonly AppConfig _config;
        private readonly FileTransferEngine _engine;

        public RealFileSystemTests()
        {
            _config = _configFiles.LoadConfig();
            _engine = new FileTransferEngine(_logs.Add, _config, new FileSystem());
        }

        /// <summary>
        /// 作ったジャンクションを先に外してから（リンク自体だけを消す）、一時フォルダごと消す。
        /// </summary>
        public void Dispose()
        {
            foreach (string link in _links)
            {
                if (Directory.Exists(link)) Directory.Delete(link, false);
            }
            _configFiles.Dispose();
        }

        private string WorkPath(string relative) => Path.Combine(_configFiles.Dir, "Work", relative);

        /// <summary>
        /// 一時フォルダの中にファイルを作り、そのパスを返す。
        /// </summary>
        private string CreateFile(string relative, string content)
        {
            string path = WorkPath(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }

        /// <summary>
        /// link に、target を指すジャンクションを作る（管理者の権限は要らない）。
        /// </summary>
        private void CreateJunction(string link, string target)
        {
            var info = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false };
            using (Process process = Process.Start(info))
            {
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }
            _links.Add(link);
        }

        [Fact]
        public void 本物のジャンクション_削除してもリンク先のファイルは消えない()
        {
            string outside = CreateFile(@"Outside\outside.txt", "リンク先のファイル");
            CreateFile(@"Target\a.txt", "a");
            CreateJunction(WorkPath(@"Target\link"), Path.GetDirectoryName(outside));

            _engine.ProcessRow(new TransferTask { Action = TransferAction.Delete, Source = WorkPath("Target"), Destination = "", Mode = TransferMode.DeleteAll }, 1);

            Assert.True(File.Exists(outside));                     // リンク先は消えていない
            Assert.False(File.Exists(WorkPath(@"Target\a.txt")));  // ほかは消えている
            Assert.True(Directory.Exists(WorkPath(@"Target\link"))); // リンク自体も触らない
        }

        [Fact]
        public void 本物のジャンクション_配置先の中にあっても_リンク先は退避も削除もされない()
        {
            string release = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "new"));
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));
            string outside = CreateFile(@"Shared\data.txt", "共有のデータ");
            CreateJunction(Path.Combine(target, "Shared"), Path.GetDirectoryName(outside));

            _engine.ProcessRow(new TransferTask { Action = TransferAction.Deploy, Source = release, Destination = target, Mode = TransferMode.DeployReplace }, 1);

            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "App.exe")));
            Assert.Equal("共有のデータ", File.ReadAllText(outside));
            string backup = Path.Combine(FileTransferEngine.DeployBackupRoot(_config, "v1.0.0"), FileTransferEngine.SnapshotName(target));
            Assert.False(Directory.Exists(Path.Combine(backup, "Shared"))); // バックアップにも入らない
        }

        [Fact]
        public void 本物のジャンクション_それを通ったパスを書くと_何も消さずに止まる()
        {
            string outside = CreateFile(@"Outside\outside.txt", "リンク先のファイル");
            string link = WorkPath("link");
            CreateJunction(link, Path.GetDirectoryName(outside));

            Assert.Throws<TransferException>(() =>
                _engine.ProcessRow(new TransferTask { Action = TransferAction.Delete, Source = Path.Combine(link, "outside.txt"), Destination = "", Mode = TransferMode.DeleteAll }, 1));

            Assert.True(File.Exists(outside));
        }

        [Fact]
        public void 使用中の印_ほかの実行が使っていると止まり_終われば実行でき_印は残らない()
        {
            string data = Path.GetDirectoryName(CreateFile(@"Data\data.txt", "データ"));
            string root = WorkPath("Backup");
            Directory.CreateDirectory(root);
            string snapshot = Path.Combine(root, FileTransferEngine.SnapshotName(data));

            // ほかの実行が使用中（ほかから開けない形で開いている）
            using (new FileStream(snapshot + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = Assert.Throws<TransferException>(() =>
                    _engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = data, Destination = root, Mode = TransferMode.BackupCopy }, 1));
                Assert.Equal(Messages.Format(_config.Msg.Transfer.SnapshotInUse, snapshot), ex.Message);
            }
            File.Delete(snapshot + ".lock"); // テストで作った印を片付ける（アプリが作った印は、閉じると自動で消える）

            _engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = data, Destination = root, Mode = TransferMode.BackupCopy }, 1);

            Assert.Equal("データ", File.ReadAllText(Path.Combine(snapshot, "data.txt")));
            Assert.False(File.Exists(snapshot + ".lock")); // 使い終わった印は残らない
        }

        [Fact]
        public void 計画の保存_新しく作るときも上書きするときも_書きかけのtmpは残らない()
        {
            string dir = WorkPath("Profiles");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "plan.tsv");
            var first = new TransferTask { Action = TransferAction.Copy, Source = @"C:\a", Destination = @"C:\b", Mode = TransferMode.FolderAsIs };
            var second = new TransferTask { Action = TransferAction.Move, Source = @"C:\c", Destination = @"C:\d", Mode = TransferMode.FolderAsIs };

            TaskFile.Save(path, new[] { first });
            TaskFile.Save(path, new[] { second, first }); // 上書き（File.Replace は本物でしか確かめられない）

            Assert.Equal(new[] { second.ToTsvLine(), first.ToTsvLine() }, TaskFile.Load(path).Select(task => task.ToTsvLine()));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));
        }

        [Fact]
        public void 計画の保存_前に落ちて残ったtmpがあっても_上書きして保存できる()
        {
            string dir = WorkPath("Profiles");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "plan.tsv");
            File.WriteAllText(path + TaskFile.TempSuffix, "書きかけ");
            var task = new TransferTask { Action = TransferAction.Copy, Source = @"C:\a", Destination = @"C:\b", Mode = TransferMode.FolderAsIs };

            TaskFile.Save(path, new[] { task });

            Assert.Equal(task.ToTsvLine(), TaskFile.Load(path).Single().ToTsvLine());
            Assert.False(File.Exists(path + TaskFile.TempSuffix));
        }
    }
}
