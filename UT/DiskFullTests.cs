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
    /// 配置・バックアップ・取り消しの途中で、ディスクの空き容量が足りなくなったときのテスト。
    /// どこで止まっても取り返しのつかない状態にならず、容量を空けて再実行するか、取り消しすれば元に戻せることを確かめる。
    /// </summary>
    public class DiskFullTests : IDisposable
    {
        private const string Release = @"C:\Release\v1.2.0\App";
        private const string Target = @"D:\App";
        private const string Data = @"D:\BizAppData";
        private const string DataBackupRoot = @"D:\ReleaseBackup\v1.2.0";

        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;
        private readonly MockFileSystem _mock;
        private readonly DiskFullFileSystem _fs;
        private readonly FileTransferEngine _engine;
        private readonly string _backup; // 配置のバックアップ

        public DiskFullTests()
        {
            _configFiles.WriteDeployKeep(Target + @"\settings.config", Target + @"\Logs");
            _config = _configFiles.LoadConfig();
            _mock = new MockFileSystem(new Dictionary<string, MockFileData>
            {
                { $@"{Release}\App.exe", new MockFileData("new exe") },
                { $@"{Release}\settings.config", new MockFileData("初期設定") },
                // 本番：入れ替えるもの2つと、残すもの2つ（バックアップではこの4つがコピーされる）
                { $@"{Target}\App.exe", new MockFileData("old exe") },
                { $@"{Target}\old.dll", new MockFileData("新版にはないファイル") },
                { $@"{Target}\settings.config", new MockFileData("本番の設定") },
                { $@"{Target}\Logs\a.log", new MockFileData("過去のログ") },
                { $@"{Data}\data.txt", new MockFileData("リリース前") },
                { $@"{Data}\sub\a.txt", new MockFileData("a") },
            });
            _fs = new DiskFullFileSystem(_mock);
            _engine = new FileTransferEngine(new Mock<Action<string>>().Object, _config, _fs);
            _backup = Path.Combine(_config.BackupDir, "v1.2.0", FileTransferEngine.SnapshotName(Target));
        }

        public void Dispose() => _configFiles.Dispose();

        private void Deploy() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Deploy, Source = Release, Destination = Target, Mode = TransferMode.DeployReplace }, 1);
        private bool Undo() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Restore, Source = FileTransferEngine.DeployBackupRoot(_config, "v1.2.0"), Destination = Target, Mode = TransferMode.RestoreReplace }, 1);
        private string Read(string path) => _mock.File.ReadAllText(path);

        /// <summary>本番が配置の前の状態（旧版）のままか</summary>
        private void AssertOldVersion()
        {
            Assert.Equal("old exe", Read($@"{Target}\App.exe"));
            Assert.Equal("新版にはないファイル", Read($@"{Target}\old.dll"));
            Assert.Equal("本番の設定", Read($@"{Target}\settings.config"));
            Assert.Equal("過去のログ", Read($@"{Target}\Logs\a.log"));
        }

        #region 配置

        [Fact]
        public void 配置_バックアップのコピー中に容量不足_本番は変わらず_空けて再実行すれば配置できる()
        {
            _fs.FailAfterCopies(2); // バックアップの4つのうち、2つ目まででいっぱいになる

            Assert.Throws<IOException>(() => Deploy());

            AssertOldVersion();                                   // 本番は変わっていない
            Assert.False(_mock.Directory.Exists(_backup));        // 正式なバックアップはできていない（.tmp だけ）
            Assert.False(_mock.File.Exists(_backup + ".done"));

            _fs.FreeUp();
            Deploy();

            Assert.Equal("new exe", Read($@"{Target}\App.exe"));
            Assert.False(_mock.Directory.Exists(_backup + ".tmp")); // 途中までのコピーは片付く
            Assert.Equal("old exe", Read($@"{_backup}\App.exe"));
        }

        [Fact]
        public void 配置_新しい版を置く途中で容量不足_バックアップはそろっていて_空けて再実行すれば配置できる()
        {
            _fs.FailAfterCopies(4); // バックアップ（4つ）は終わり、新しい版を置くところでいっぱいになる

            Assert.Throws<IOException>(() => Deploy());

            // 本番は入れ替えの途中（旧版は消え、新版はまだない）。ただしバックアップはそろっていて、残すものもその場にある
            Assert.False(_mock.File.Exists($@"{Target}\App.exe"));
            Assert.Equal("本番の設定", Read($@"{Target}\settings.config"));
            Assert.Equal("old exe", Read($@"{_backup}\App.exe"));
            Assert.Equal("新版にはないファイル", Read($@"{_backup}\old.dll"));
            Assert.False(_mock.File.Exists(_backup + ".done"));

            _fs.FreeUp();
            Deploy();

            Assert.Equal("new exe", Read($@"{Target}\App.exe"));
            Assert.False(_mock.File.Exists($@"{Target}\old.dll"));
            Assert.Equal("本番の設定", Read($@"{Target}\settings.config"));
        }

        [Fact]
        public void 配置_バックアップのコピー中に止まった後に取り消しても_何も変わらない()
        {
            _fs.FailAfterCopies(2);
            Assert.Throws<IOException>(() => Deploy());
            _fs.FreeUp();

            // 正式なバックアップはまだない（.tmp だけ）ので、中途半端なバックアップから戻すことはない（取り消し済みとして何もしない）
            Assert.False(Undo());

            AssertOldVersion();
        }

        [Fact]
        public void リリース用の計画がバックアップの途中で止まった後に_取り消し用の計画を実行しても_何も変わらない()
        {
            // リリース用：1. 業務データをバックアップ → 2. 配置。1行目のバックアップのコピー中に容量不足で止まる（2行目は実行されない）
            _fs.FailAfterCopies(1);
            Assert.Throws<IOException>(() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = Data, Destination = DataBackupRoot, Mode = TransferMode.BackupCopy }, 1));
            _fs.FreeUp();

            // 取り消し用（逆の順番）：1. 配置を戻す → 2. 業務データを戻す。どちらもバックアップがないので、何もしない
            Assert.False(Undo());
            Assert.False(_engine.ProcessRow(new TransferTask { Action = TransferAction.Restore, Source = DataBackupRoot, Destination = Data, Mode = TransferMode.RestoreReplace }, 2));

            AssertOldVersion();
            Assert.Equal("リリース前", Read($@"{Data}\data.txt"));
            Assert.Equal("a", Read($@"{Data}\sub\a.txt"));
        }

        [Fact]
        public void 配置_新しい版を置く途中で容量不足_取り消せば配置の前に戻る()
        {
            _fs.FailAfterCopies(4);
            Assert.Throws<IOException>(() => Deploy());

            _fs.FreeUp();
            Undo();

            AssertOldVersion();
        }

        [Fact]
        public void 配置し直しで適用済みの印を書く直前に落ちても_配置と取り消しの両方ができる()
        {
            // 配置 → 取り消し（バックアップは片付く）→ もう一度配置して、最後の「適用済み」の印を書くところで落ちる
            Deploy();
            Undo();
            _fs.FailWritesTo(".done");
            Assert.Throws<IOException>(() => Deploy());
            _fs.FreeUp();

            // バックアップは取り直してあり、適用済みの印はない（状態 B：バックアップだけ）
            Assert.Equal("old exe", Read($@"{_backup}\App.exe"));
            Assert.False(_mock.File.Exists(_backup + ".done"));
            // 配置の履歴は、印より先に書くので抜けない
            Assert.Equal(2, _mock.File.ReadAllLines(Path.Combine(_config.LogDir, FileTransferEngine.DeployHistoryFile)).Length);

            // そのため、取り消しも配置も「何もしない」で止まらずに実行できる
            Undo();
            AssertOldVersion();
            Deploy();
            Assert.Equal("new exe", Read($@"{Target}\App.exe"));
        }

        #endregion

        #region 取り消し

        [Fact]
        public void 取り消し_戻す直前の状態のコピー中に容量不足_本番は変わらず_空けて再実行すれば戻せる()
        {
            Deploy();
            _mock.AddFile($@"{Target}\Logs\after.log", new MockFileData("リリース後のログ"));
            _fs.FailAfterCopies(1); // 戻す直前の状態（.rolledback）のコピー中にいっぱいになる

            Assert.Throws<IOException>(() => Undo());

            Assert.Equal("new exe", Read($@"{Target}\App.exe")); // 本番は変わっていない
            Assert.Equal("リリース後のログ", Read($@"{Target}\Logs\after.log"));

            _fs.FreeUp();
            Undo();

            AssertOldVersion();
        }

        [Fact]
        public void 取り消し_戻す途中で容量不足_退避も戻す直前の状態も残っていて_空けて再実行すれば戻せる()
        {
            Deploy();
            _mock.AddFile($@"{Target}\Logs\after.log", new MockFileData("リリース後のログ"));
            _fs.FailAfterCopies(4); // .rolledback（今の4つ）は終わり、バックアップを戻すところでいっぱいになる

            Assert.Throws<IOException>(() => Undo());

            // 本番は戻す途中。ただし、バックアップ（配置の前の状態）も、戻す直前の状態（リリース後のログを含む）も残っている
            Assert.Equal("old exe", Read($@"{_backup}\App.exe"));
            string rolledBack = _mock.Directory.GetDirectories(Path.GetDirectoryName(_backup), Path.GetFileName(_backup) + ".rolledback_*").Single();
            Assert.Equal("リリース後のログ", Read($@"{rolledBack}\Logs\after.log"));

            _fs.FreeUp();
            Undo();

            AssertOldVersion();
        }

        #endregion

        #region バックアップ

        [Fact]
        public void 退避_コピー中に容量不足_元は変わらず_空けて再実行すればバックアップできる()
        {
            string snapshot = Path.Combine(DataBackupRoot, FileTransferEngine.SnapshotName(Data));
            _fs.FailAfterCopies(1);

            Assert.Throws<IOException>(() => _engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = Data, Destination = DataBackupRoot, Mode = TransferMode.BackupCopy }, 1));

            Assert.Equal("リリース前", Read($@"{Data}\data.txt"));
            Assert.False(_mock.Directory.Exists(snapshot)); // 「バックアップ済み」と誤解されない

            _fs.FreeUp();
            _engine.ProcessRow(new TransferTask { Action = TransferAction.Backup, Source = Data, Destination = DataBackupRoot, Mode = TransferMode.BackupCopy }, 1);

            Assert.Equal("リリース前", Read($@"{snapshot}\data.txt"));
            Assert.Equal("a", Read($@"{snapshot}\sub\a.txt"));
        }

        #endregion
    }
}
