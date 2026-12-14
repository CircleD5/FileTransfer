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
        public async Task 成功した計画はDoneへ_失敗した計画はErrorへ移る()
        {
            AddPlan("ok.tsv", Copy(@"C:\in\a.txt"));
            AddPlan("ng.tsv", Copy(@"C:\in\none.txt"));

            Assert.True(await _autoRunner.RunPendingAsync(() => true));

            Assert.True(_fs.File.Exists(@"C:\out\a.txt"));
            Assert.True(_fs.File.Exists(Path.Combine(_doneDir, "ok.tsv")));
            Assert.True(_fs.File.Exists(Path.Combine(_errorDir, "ng.tsv")));
            Assert.Empty(_fs.Directory.GetFiles(_planDir));
        }

        [Fact]
        public async Task リリースの行は自動では実行せず_Errorへ移る()
        {
            _fs.AddDirectory(@"C:\Release\v1.0.0\App");
            AddPlan("release.tsv", new TransferTask { Action = TransferAction.Deploy, Source = @"C:\Release\v1.0.0\App", Destination = @"C:\App", Mode = TransferMode.DeployReplace });

            Assert.True(await _autoRunner.RunPendingAsync(() => true));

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
        public async Task どこへも移せなければ_計画はPlanに残り_自動処理を止めるよう返す()
        {
            _fs.Directory.Delete(_doneDir);
            _fs.Directory.Delete(_errorDir);
            AddPlan("ok.tsv", Copy(@"C:\in\a.txt"));

            Assert.False(await _autoRunner.RunPendingAsync(() => true));

            Assert.True(_fs.File.Exists(Path.Combine(_planDir, "ok.tsv")));
            Assert.Contains(Messages.Format(_config.Msg.AutoRun.Stopped, "ok.tsv"), _logs);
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
