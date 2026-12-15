using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 自動処理（AutoRunner）のテスト。画面を使わず、偽物のファイルシステムで、計画ファイルの実行と Done・Error への移し方を確かめる。
    /// タイマーとチェックの入り切りは画面の受け持ちなので、E2ETests・StopTests で確かめる。
    /// </summary>
    public class AutoRunnerTests : IDisposable
    {
        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;
        private readonly MockFileSystem _fs = new MockFileSystem();
        private readonly List<string> _logs = new List<string>();
        private readonly AutoRunner _autoRunner;
        private readonly string _planDir;
        private readonly string _doneDir;
        private readonly string _errorDir;

        public AutoRunnerTests()
        {
            _config = _configFiles.LoadConfig();
            var runner = new PlanRunner(_config, new FileTransferEngine(_logs.Add, _config, _fs), _logs.Add);
            _autoRunner = new AutoRunner(_config, runner, _fs, _logs.Add);
            _planDir = _config.GetFullPath(_config.AutoRunPlanDir);
            _doneDir = _config.GetFullPath(_config.AutoRunDoneDir);
            _errorDir = _config.GetFullPath(_config.AutoRunErrorDir);
            _fs.Directory.CreateDirectory(_planDir);
            _fs.Directory.CreateDirectory(_doneDir);
            _fs.Directory.CreateDirectory(_errorDir);
            _fs.AddFile(@"C:\in\a.txt", new MockFileData("a"));
        }

        public void Dispose() => _configFiles.Dispose();

        /// <summary>Plan フォルダに計画ファイルを置く</summary>
        private void AddPlan(string fileName, params TransferTask[] tasks)
        {
            _fs.File.WriteAllLines(Path.Combine(_planDir, fileName), tasks.Select(task => task.ToTsvLine()));
        }

        private static TransferTask Copy(string src) =>
            new TransferTask { Action = TransferAction.Copy, Source = src, Destination = @"C:\out\", Mode = TransferMode.FolderAsIs };

        [Fact]
        public async Task 成功した計画はDoneへ_失敗した計画はErrorへ移り_自動処理を止めるよう返す()
        {
            AddPlan("01_ok.tsv", Copy(@"C:\in\a.txt"));
            AddPlan("02_ng.tsv", Copy(@"C:\in\none.txt"));

            Assert.False(await _autoRunner.RunPendingAsync(() => true));

            Assert.True(_fs.File.Exists(@"C:\out\a.txt"));
            Assert.True(_fs.File.Exists(Path.Combine(_doneDir, "01_ok.tsv")));
            Assert.True(_fs.File.Exists(Path.Combine(_errorDir, "02_ng.tsv")));
            Assert.Empty(_fs.Directory.GetFiles(_planDir));
        }

        [Fact]
        public async Task 失敗したら_後の計画は実行せずPlanに残す()
        {
            AddPlan("01_ng.tsv", Copy(@"C:\in\none.txt"));
            AddPlan("02_ok.tsv", Copy(@"C:\in\a.txt"));

            Assert.False(await _autoRunner.RunPendingAsync(() => true));

            Assert.True(_fs.File.Exists(Path.Combine(_errorDir, "01_ng.tsv")));
            Assert.True(_fs.File.Exists(Path.Combine(_planDir, "02_ok.tsv")));   // 入れ直したときに実行される
            Assert.False(_fs.File.Exists(@"C:\out\a.txt"));
        }

        [Fact]
        public async Task リリースの行は自動では実行せず_Errorへ移る()
        {
            _fs.AddDirectory(@"C:\Release\v1.0.0\App");
            AddPlan("release.tsv", new TransferTask { Action = TransferAction.Deploy, Source = @"C:\Release\v1.0.0\App", Destination = @"C:\App", Mode = TransferMode.DeployReplace });

            Assert.False(await _autoRunner.RunPendingAsync(() => true));

            Assert.False(_fs.Directory.Exists(@"C:\App"));
            Assert.True(_fs.File.Exists(Path.Combine(_errorDir, "release.tsv")));
        }

        [Fact]
        public async Task 移す先に同じ名前があれば_日時を付ける()
        {
            _fs.AddFile(Path.Combine(_doneDir, "ok.tsv"), new MockFileData("前の分"));
            AddPlan("ok.tsv", Copy(@"C:\in\a.txt"));

            await _autoRunner.RunPendingAsync(() => true);

            Assert.Equal("前の分", _fs.File.ReadAllText(Path.Combine(_doneDir, "ok.tsv")));
            Assert.Single(_fs.Directory.GetFiles(_doneDir, "ok_??????????????.tsv"));
        }

        [Fact]
        public async Task どこへも移せなければ_計画は実行中の印を付けたままPlanに残り_自動処理を止めるよう返す()
        {
            _fs.Directory.Delete(_doneDir);
            _fs.Directory.Delete(_errorDir);
            AddPlan("ok.tsv", Copy(@"C:\in\a.txt"));

            Assert.False(await _autoRunner.RunPendingAsync(() => true));

            // .tsv に戻すと、次にチェックを入れたときにまた実行してしまうので、印は付けたまま
            Assert.True(_fs.File.Exists(Path.Combine(_planDir, "ok.tsv" + AutoRunner.RunningSuffix)));
            Assert.Contains(Messages.Format(_config.Msg.AutoRun.Stopped, "ok.tsv"), _logs);
        }

        [Fact]
        public async Task 前に途中で止まった計画が残っていたら_実行せずに自動処理を止めるよう返す()
        {
            // 実行中に落ちると、名前が 〇〇.tsv.running のまま残る
            _fs.AddFile(Path.Combine(_planDir, "ok.tsv" + AutoRunner.RunningSuffix), new MockFileData("前の分"));
            AddPlan("ok.tsv", Copy(@"C:\in\a.txt"));

            Assert.False(await _autoRunner.RunPendingAsync(() => true));

            Assert.False(_fs.File.Exists(@"C:\out\a.txt"));
            Assert.True(_fs.File.Exists(Path.Combine(_planDir, "ok.tsv")));
            Assert.Contains(Messages.Format(_config.Msg.AutoRun.LeftRunning, "ok.tsv" + AutoRunner.RunningSuffix), _logs);
        }

        [Fact]
        public async Task 途中で止まった計画の名前は_tsvではないので_拾わない()
        {
            _fs.AddFile(Path.Combine(_planDir, "old.tsv" + AutoRunner.RunningSuffix), new MockFileData(Copy(@"C:\in\a.txt").ToTsvLine()));

            Assert.True(await _autoRunner.RunPendingAsync(() => true));

            Assert.False(_fs.File.Exists(@"C:\out\a.txt"));
            Assert.True(_fs.File.Exists(Path.Combine(_planDir, "old.tsv" + AutoRunner.RunningSuffix)));
        }

        [Fact]
        public async Task 計画は名前順に実行する()
        {
            // 同じファイルを、後の計画で別の名前に移す。名前順でないと、2つ目の計画が失敗する
            AddPlan("02_move.tsv", new TransferTask { Action = TransferAction.Move, Source = @"C:\out\a.txt", Destination = @"C:\moved\", Mode = TransferMode.FolderAsIs });
            AddPlan("01_copy.tsv", Copy(@"C:\in\a.txt"));

            Assert.True(await _autoRunner.RunPendingAsync(() => true));

            Assert.True(_fs.File.Exists(@"C:\moved\a.txt"));
            Assert.Equal(2, _fs.Directory.GetFiles(_doneDir).Length);
        }

        [Fact]
        public async Task 続けないと言われたら_計画を始めない()
        {
            AddPlan("ok.tsv", Copy(@"C:\in\a.txt"));

            Assert.True(await _autoRunner.RunPendingAsync(() => false));

            Assert.True(_fs.File.Exists(Path.Combine(_planDir, "ok.tsv")));
            Assert.False(_fs.File.Exists(@"C:\out\a.txt"));
        }
    }
}
