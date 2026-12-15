using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using Moq;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 「バックアップ」と「取り消し」のテスト。何度実行しても結果が同じになる（冪等）ことと、元の状態に戻ることを確かめる。
    /// </summary>
    public class BackupRestoreTests : IDisposable
    {
        private const string Data = @"D:\BizAppData";                         // 業務データ
        private const string Root = @"D:\ReleaseBackup\v1.2.0";               // バックアップ先
        private static readonly string Snapshot = Path.Combine(Root, FileTransferEngine.SnapshotName(Data)); // Data のバックアップ

        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;
        private readonly MockFileSystem _fs;
        private readonly FileTransferEngine _engine;
        private readonly List<string> _log = new List<string>();
        private readonly Messages _msg;

        public BackupRestoreTests()
        {
            _config = _configFiles.LoadConfig();
            _fs = new MockFileSystem(new Dictionary<string, MockFileData>
            {
                { $@"{Data}\data.txt", new MockFileData("リリース前") },
                { $@"{Data}\sub\a.txt", new MockFileData("a") },
            });
            _engine = new FileTransferEngine(_log.Add, _config, _fs);
            _msg = _config.Msg;
        }

        public void Dispose() => _configFiles.Dispose();

        private void Backup() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = Data, Destination = Root, Mode = TransferMode.BackupCopy }, 1);
        private void Restore() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Restore, Source = Root, Destination = Data, Mode = TransferMode.RestoreReplace }, 1);
        private string Read(string path) => _fs.File.ReadAllText(path);

        #region バックアップ

        [Fact]
        public void 退避_まるごとコピーされ_元はそのまま残る()
        {
            Backup();

            Assert.Equal("リリース前", Read($@"{Snapshot}\data.txt"));
            Assert.Equal("a", Read($@"{Snapshot}\sub\a.txt"));
            Assert.Equal("リリース前", Read($@"{Data}\data.txt"));
        }

        [Fact]
        public void 退避_2回実行しても_最初のバックアップは上書きされない()
        {
            Backup();
            _fs.File.WriteAllText($@"{Data}\data.txt", "リリース後");

            Backup();

            Assert.Equal("リリース前", Read($@"{Snapshot}\data.txt"));
        }

        [Fact]
        public void 退避_コピーが途中で止まっていた場合_やり直して正しいバックアップになる()
        {
            _fs.AddFile($@"{Snapshot}.tmp\data.txt", new MockFileData("コピーしかけ"));

            Backup();

            Assert.False(_fs.Directory.Exists(Snapshot + ".tmp"));
            Assert.Equal("リリース前", Read($@"{Snapshot}\data.txt"));
        }

        [Fact]
        public void 退避_触らない場所はバックアップに入らない()
        {
            _configFiles.WriteForbiddenPaths($@"{Data}\sub");
            var engine = new FileTransferEngine(new Mock<Action<string>>().Object, _configFiles.LoadConfig(), _fs);

            engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = Data, Destination = Root, Mode = TransferMode.BackupCopy }, 1);

            Assert.Equal("リリース前", Read($@"{Snapshot}\data.txt"));
            Assert.False(_fs.Directory.Exists($@"{Snapshot}\sub"));
        }

        [Fact]
        public void 退避_バックアップ先がバックアップするフォルダの中にある場合_エラーになる()
        {
            Assert.Throws<TransferException>(() =>
                _engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = Data, Destination = $@"{Data}\backup", Mode = TransferMode.BackupCopy }, 1));
        }

        #endregion

        #region バックアップの名前とパスの長さ

        /// <summary>
        /// 事前チェックで使う、いちばん長くなるバックアップのフォルダ（取り消しのときに作る「〇〇.rolledback_日時_連番」）。
        /// </summary>
        private static readonly string LongestSnapshot = Snapshot + ".rolledback_yyyyMMddHHmmss_99";

        /// <summary>
        /// LongestSnapshot の下に置いたとき、パス全体がちょうど totalLength 文字になる相対パス（フォルダ1つ＋ファイル）。
        /// </summary>
        private static string RelativePathFor(int totalLength)
        {
            int nameLength = totalLength - (LongestSnapshot.Length + 1) - 101; // 101 ＝ フォルダ名100文字＋ \
            return new string('a', 100) + "\\" + new string('b', nameLength);
        }

        [Fact]
        public void バックアップの名前_同じパスなら同じ名前で_大文字小文字と末尾の円記号は区別しない()
        {
            string name = FileTransferEngine.SnapshotName(@"D:\BizAppData");

            Assert.Equal(name, FileTransferEngine.SnapshotName(@"d:\bizappdata\"));
            Assert.NotEqual(name, FileTransferEngine.SnapshotName(@"D:\BizAppData2"));
        }

        [Fact]
        public void バックアップの名前_元のパスが長くても12文字()
        {
            string longPath = @"D:\" + string.Join(@"\", Enumerable.Repeat("very_long_folder_name", 10));

            Assert.Equal(12, FileTransferEngine.SnapshotName(longPath).Length);
        }

        [Fact]
        public void 退避_どのフォルダの退避かがpathファイルに残る()
        {
            Backup();

            Assert.Equal(Data, Read(Snapshot + ".path"));
        }

        [Fact]
        public void 取り消し_pathは消えるが_利用者が決めたバックアップ先のフォルダは空でも残る()
        {
            Backup();
            Restore();

            Assert.False(_fs.File.Exists(Snapshot + ".path"));
            Assert.True(_fs.Directory.Exists(Root));                         // 親が BackupDir ではない＝利用者のフォルダ
            Assert.Empty(_fs.Directory.EnumerateFileSystemEntries(Root));
        }

        [Fact]
        public void 退避_名前が別のフォルダのバックアップとぶつかっている場合_エラーになり何もしない()
        {
            // 同じ名前のバックアップが、別のフォルダ（D:\Other）のものとして記録されている
            _fs.AddFile(Snapshot + ".path", new MockFileData(@"D:\Other"));

            var ex = Assert.Throws<TransferException>(() => Backup());

            Assert.Equal(Messages.Format(_config.Msg.Transfer.SnapshotNameConflict, Snapshot + ".path", @"D:\Other", Data), ex.Message);
            Assert.False(_fs.Directory.Exists(Snapshot));
        }

        [Fact]
        public void 退避_作るパスがちょうど上限の長さなら実行される()
        {
            string relative = RelativePathFor(259);
            _fs.AddFile(Path.Combine(Data, relative), new MockFileData("深いファイル"));

            Backup();

            Assert.Equal("深いファイル", Read(Path.Combine(Snapshot, relative)));
        }

        [Fact]
        public void 退避_作るパスが上限を超える場合_いちばん長いパスと超える文字数が出て_バックアップは作られない()
        {
            string relative = RelativePathFor(260);
            _fs.AddFile(Path.Combine(Data, relative), new MockFileData("深いファイル"));

            var ex = Assert.Throws<TransferException>(() => Backup());

            Assert.Equal(Messages.Format(_config.Msg.Transfer.PathTooLong, 259, 1, LongestSnapshot + "\\" + relative), ex.Message);
            Assert.False(_fs.Directory.Exists(Snapshot));
        }

        [Fact]
        public void 退避_作るフォルダのパスが上限を超える場合_エラーになる()
        {
            // フォルダの上限は 247 文字（ファイルより短い）
            string folder = new string('c', 248 - (LongestSnapshot.Length + 1));
            _fs.AddDirectory(Path.Combine(Data, folder));

            var ex = Assert.Throws<TransferException>(() => Backup());

            Assert.Equal(Messages.Format(_config.Msg.Transfer.PathTooLong, 247, 1, LongestSnapshot + "\\" + folder), ex.Message);
        }

        [Fact]
        public void 取り消し_戻す先に深いパスが増えていて上限を超える場合_エラーになり何も変えない()
        {
            Backup();
            // リリース後に、深いパスのファイルが増えた（戻す直前の状態としてバックアップできない）
            string relative = RelativePathFor(260);
            _fs.AddFile(Path.Combine(Data, relative), new MockFileData("リリース後に増えた"));
            _fs.File.WriteAllText($@"{Data}\data.txt", "リリース後");

            Assert.Throws<TransferException>(() => Restore());

            Assert.Equal("リリース後", Read($@"{Data}\data.txt"));
            Assert.Empty(_fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".rolledback_*"));
        }

        #endregion

        #region 取り消し

        [Fact]
        public void 取り消し_バックアップした状態に戻り_戻す前の状態も残る()
        {
            Backup();
            // リリース後にデータが変わった
            _fs.File.WriteAllText($@"{Data}\data.txt", "リリース後");
            _fs.AddFile($@"{Data}\new.txt", new MockFileData("リリース後に増えた"));

            Restore();

            Assert.Equal("リリース前", Read($@"{Data}\data.txt"));
            Assert.False(_fs.File.Exists($@"{Data}\new.txt"));
            // 本番から外れたファイル（リリース後に増えた・変わったもの）だけが、本番と同じ形で残っている
            string left = _fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".left_*").Single();
            Assert.Equal("リリース後に増えた", Read(Path.Combine(left, "new.txt")));
            Assert.Equal("リリース後", Read(Path.Combine(left, "data.txt")));
            Assert.False(_fs.File.Exists(Path.Combine(left, @"sub\a.txt")));                                  // 変わっていないものは置かない
            Assert.Empty(_fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".rolledback_*")); // 丸ごとのコピーは片付ける
            // 一覧（1行目は戻した本番のパス）を残し、ログで知らせる
            string[] list = _fs.File.ReadAllLines(left + LeftFiles.ListSuffix);
            Assert.Equal("#target\t" + Data, list[0]);
            Assert.Equal(new[] { "add\tnew.txt", "modify\tdata.txt" }, list.Skip(1).OrderBy(line => line).ToArray());
            Assert.Contains(_log, line => line.Contains(left));
            Assert.Contains(_log, line => line.Contains(@"D:\BizAppData\new.txt") && line.Contains(_msg.Transfer.LeftFileAdded));
            Assert.Contains(_log, line => line.Contains(@"D:\BizAppData\data.txt") && line.Contains(_msg.Transfer.LeftFileChanged));
        }

        [Fact]
        public void 取り消し_中身が同じファイルは_外れたファイルに数えない()
        {
            Backup();
            _fs.AddFile($@"{Data}\new.txt", new MockFileData("リリース後に増えた"));

            Restore();

            string left = _fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".left_*").Single();
            Assert.Equal(new[] { "add\tnew.txt" }, _fs.File.ReadAllLines(left + LeftFiles.ListSuffix).Skip(1));
        }

        [Fact]
        public void 取り消し_事前チェックを通る長さなら_外れたファイルの置き場所も長さで止まらない()
        {
            Backup();
            // 取り消しの事前チェック（〇〇.rolledback_日時_連番 の下に置く長さ）をちょうど通る名前
            string longName = new string('x', FileTransferEngine.MaxFilePathLength - (LongestSnapshot + "\\").Length - 4) + ".txt";
            _fs.AddFile(Path.Combine(Data, longName), new MockFileData("長い名前"));

            Restore();

            string left = _fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".left_*").Single();
            Assert.Equal("長い名前", Read(Path.Combine(left, longName)));
        }

        [Fact]
        public void 取り消し_同じ秒に2回取り消しても_置き場所はぶつからない()
        {
            Backup();
            _fs.AddFile($@"{Data}\one.txt", new MockFileData("1回目の後"));
            Restore();
            Backup();
            _fs.AddFile($@"{Data}\two.txt", new MockFileData("2回目の後"));
            Restore();

            Assert.Equal(2, _fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".left_*").Length);
        }

        [Fact]
        public void 取り消し_本番から外れたファイルがなければ_バックアップも取り消す直前の状態も残らない()
        {
            Backup();
            Restore();

            string snapshot = Path.Combine(Root, FileTransferEngine.SnapshotName(Data));
            Assert.False(_fs.Directory.Exists(snapshot));               // 役目を終えたバックアップはない
            Assert.Empty(_fs.Directory.GetDirectories(Root, "*.deleting")); // 片付けの途中のものも残らない
            // 取り消す直前の状態は本番と同じなので、要らない（利用者が知らなくてよい）
            Assert.Empty(_fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".rolledback_*"));
            Assert.Empty(_fs.Directory.GetFiles(Root, "*" + LeftFiles.ListSuffix));
            Assert.Contains(_log, line => line.Contains(Messages.Format(_msg.Transfer.RestoreNoLeftFiles, 1)));
        }

        [Fact]
        public void 取り消し_2回実行しても_2回目は何もしない()
        {
            Backup();
            Restore();
            _fs.AddFile($@"{Data}\after.txt", new MockFileData("取り消し後に作った"));

            Assert.False(_engine.ProcessRow(new TransferTask { Action = TransferAction.Restore, Source = Root, Destination = Data, Mode = TransferMode.RestoreReplace }, 1));

            Assert.True(_fs.File.Exists($@"{Data}\after.txt"));
            Assert.Empty(_fs.Directory.GetDirectories(Root, FileTransferEngine.SnapshotName(Data) + ".rolledback_*"));
        }

        [Fact]
        public void 取り消した後にもう一度バックアップすると_その時点の状態を取り直す()
        {
            Backup();
            Restore();
            // 取り消した後も、業務データは増えていく
            _fs.File.WriteAllText($@"{Data}\data.txt", "取り消した後の業務");

            Backup();
            _fs.File.WriteAllText($@"{Data}\data.txt", "2回目のリリース後");
            Restore();

            // 1回目のリリース前ではなく、2回目のリリースの直前に戻る（取り消した後の業務データは失われない）
            Assert.Equal("取り消した後の業務", Read($@"{Data}\data.txt"));
        }

        [Fact]
        public void 取り消し_バックアップを戻した後_片付ける前に落ちていても_もう一度実行すれば終わる()
        {
            Backup();
            _fs.File.WriteAllText($@"{Data}\data.txt", "リリース後");
            Restore();
            // 片付けの名前の変更の前に落ちた状態を作る（本番は戻っていて、バックアップがまだある）
            string snapshot = Path.Combine(Root, FileTransferEngine.SnapshotName(Data));
            _fs.AddFile($@"{snapshot}\data.txt", new MockFileData("リリース前"));
            _fs.AddFile($@"{snapshot}\sub\a.txt", new MockFileData("a"));

            Restore();

            Assert.Equal("リリース前", Read($@"{Data}\data.txt"));
            Assert.False(_fs.Directory.Exists(snapshot));
        }

        [Fact]
        public void 片付けの途中で落ちて残ったものは_次にバックアップや取り消しをするときに消える()
        {
            string snapshot = Path.Combine(Root, FileTransferEngine.SnapshotName(Data));
            _fs.AddFile($@"{snapshot}.deleting\data.txt", new MockFileData("片付けの途中"));

            Backup();

            Assert.False(_fs.Directory.Exists(snapshot + ".deleting"));
            Assert.Equal("リリース前", Read($@"{snapshot}\data.txt"));
        }

        [Fact]
        public void 取り消し_バックアップ先が戻す先の中にある場合_エラーになり何も変えない()
        {
            // 戻す先の中にバックアップ先があると、今の状態をバックアップするときにバックアップ先ごと動いてしまう
            _fs.AddDirectory($@"{Data}\backup");

            Assert.Throws<TransferException>(() =>
                _engine.ProcessRow(new TransferTask { Action = TransferAction.Restore, Source = $@"{Data}\backup", Destination = Data, Mode = TransferMode.RestoreReplace }, 1));

            Assert.Equal("リリース前", Read($@"{Data}\data.txt"));
        }

        [Fact]
        public void 取り消し_バックアップがない場合_取り消し済みとして何もしない()
        {
            Assert.False(_engine.ProcessRow(new TransferTask { Action = TransferAction.Restore, Source = Root, Destination = Data, Mode = TransferMode.RestoreReplace }, 1));

            Assert.Equal("リリース前", Read($@"{Data}\data.txt"));
        }

        [Fact]
        public void 配置の取り消し_取り消すと元に戻り_もう一度配置も取り消しもできる()
        {
            const string release = @"C:\Release\v1.2.0\App";
            const string target = @"D:\App";
            _fs.AddFile($@"{release}\App.exe", new MockFileData("new"));
            _fs.AddFile($@"{target}\App.exe", new MockFileData("old"));
            string deployRoot = FileTransferEngine.DeployBackupRoot(_config, "v1.2.0");
            void Deploy() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Deploy, Source = release, Destination = target, Mode = TransferMode.DeployReplace }, 1);
            void Undo() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Restore, Source = deployRoot, Destination = target, Mode = TransferMode.RestoreReplace }, 1);

            Deploy();
            Undo();
            Assert.Equal("old", Read($@"{target}\App.exe"));

            // 取り消しで「適用済み」の印とバックアップがなくなるので、もう一度配置できる（バックアップも取り直す）
            _fs.File.WriteAllText($@"{target}\App.exe", "old (取り消し後に手直し)");
            Deploy();
            Assert.Equal("new", Read($@"{target}\App.exe"));

            // 取り消すと、2回目の配置の直前の状態に戻る（1回目の前ではない）
            Undo();
            Assert.Equal("old (取り消し後に手直し)", Read($@"{target}\App.exe"));
        }

        #endregion
    }
}
