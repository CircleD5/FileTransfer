using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Threading.Tasks;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 実行役（PlanRunner）のテスト。画面を使わずに、実行の流れ（1度に1つ・中止・計画の種類）を確かめる。
    /// 「実行中」の瞬間に何かするため、ログを受け取る処理の中で、2つ目の実行や中止を頼む。
    /// </summary>
    public class PlanRunnerTests : IDisposable
    {
        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;
        private readonly MockFileSystem _fs = new MockFileSystem();
        private readonly List<string> _logs = new List<string>();
        private readonly PlanRunner _runner;
        private Action<string> _onLog = message => { }; // ログが出たときに、テストがしたいこと

        public PlanRunnerTests()
        {
            _config = _configFiles.LoadConfig();
            Action<string> log = message =>
            {
                _logs.Add(message);
                _onLog(message);
            };
            _runner = new PlanRunner(_config, new FileTransferEngine(log, _config, _fs), log);
        }

        public void Dispose() => _configFiles.Dispose();

        /// <summary>
        /// C:\in\{i}.txt を作り、C:\out\ へコピーする行を count 行作る。
        /// </summary>
        private List<TransferTask> CopyRows(int count)
        {
            var tasks = new List<TransferTask>();
            for (int i = 1; i <= count; i++)
            {
                _fs.AddFile($@"C:\in\{i}.txt", new MockFileData("test"));
                tasks.Add(new TransferTask { Action = TransferAction.Copy, Source = $@"C:\in\{i}.txt", Destination = @"C:\out\", Mode = TransferMode.FolderAsIs });
            }
            return tasks;
        }

        [Fact]
        public async Task 全部成功すると_Succeededで_各行の結果が入る()
        {
            var outcomes = new List<RowOutcome>();

            RunResult result = await _runner.RunAsync(CopyRows(2), PlanKind.FileOperation, 1, null, outcomes);

            Assert.Equal(RunResult.Succeeded, result);
            Assert.Equal(new[] { RowOutcome.Changed, RowOutcome.Changed }, outcomes);
            Assert.True(_fs.FileExists(@"C:\out\2.txt"));
            Assert.False(_runner.IsRunning);
        }

        [Fact]
        public async Task 実行中に頼まれた実行は_始めずにNotStartedを返す()
        {
            RunResult? second = null;
            _onLog = message =>
            {
                // 1つ目の実行が始まった瞬間に、2つ目を頼む
                if (message == _config.Msg.Run.RunStart && second == null)
                    second = _runner.RunAsync(CopyRows(1), PlanKind.FileOperation, 1, null, new List<RowOutcome>()).Result;
            };

            RunResult first = await _runner.RunAsync(CopyRows(2), PlanKind.FileOperation, 1, null, new List<RowOutcome>());

            Assert.Equal(RunResult.NotStarted, second);
            Assert.Equal(RunResult.Succeeded, first);
            Assert.Single(_logs.FindAll(message => message == _config.Msg.Run.RunStart));
        }

        [Fact]
        public async Task 中止_今の行が終わったら止まり_残りは実行しない_2回頼んでも1回だけ受け付ける()
        {
            bool[] accepted = new bool[2];
            _onLog = message =>
            {
                // 1行目が終わった瞬間に、中止を2回頼む
                if (message == Messages.Format(_config.Msg.Run.RowSuccess, 1))
                {
                    accepted[0] = _runner.RequestStop();
                    accepted[1] = _runner.RequestStop();
                }
            };
            var outcomes = new List<RowOutcome>();
            var statuses = new string[3];

            RunResult result = await _runner.RunAsync(CopyRows(3), PlanKind.FileOperation, 1, (i, status) => statuses[i] = status, outcomes);

            Assert.Equal(RunResult.Stopped, result);
            Assert.Equal(new[] { true, false }, accepted);
            Assert.Single(outcomes);
            Assert.Equal(new[] { _config.Msg.Status.Done, _config.Msg.Status.Unexec, _config.Msg.Status.Unexec }, statuses);
            Assert.False(_fs.FileExists(@"C:\out\2.txt"));
            Assert.False(_runner.RequestStop()); // 終わった後は受け付けない
        }

        [Fact]
        public async Task 計画の種類に合わない行は_入力エラーで止まり_何も変えない()
        {
            _fs.AddFile(@"C:\Release\v1\App\App.exe", new MockFileData("new"));
            _fs.AddFile(@"D:\App\App.exe", new MockFileData("old"));
            var deploy = new TransferTask { Action = TransferAction.Deploy, Source = @"C:\Release\v1\App", Destination = @"D:\App", Mode = TransferMode.DeployReplace };
            var outcomes = new List<RowOutcome>();

            RunResult result = await _runner.RunAsync(new List<TransferTask> { deploy }, PlanKind.FileOperation, 1, null, outcomes);

            Assert.Equal(RunResult.Failed, result);
            Assert.Equal(new[] { RowOutcome.InputError }, outcomes);
            Assert.Equal("old", _fs.File.ReadAllText(@"D:\App\App.exe"));
            Assert.Contains(Messages.Format(_config.Msg.Run.InputError, 1, Messages.Format(_config.Msg.Input.ActionNotAllowed, _config.Msg.Actions[TransferAction.Deploy])), _logs);
        }

        [Fact]
        public async Task 実行の始まりと終わりを知らせ_終わったら進み具合を消す()
        {
            var running = new List<bool>();
            var progress = new List<string>();
            _runner.RunningChanged += (sender, e) => running.Add(_runner.IsRunning);
            _runner.ProgressChanged += text => progress.Add(text);

            await _runner.RunAsync(CopyRows(2), PlanKind.FileOperation, 1, null, new List<RowOutcome>());

            Assert.Equal(new[] { true, false }, running);
            Assert.Equal(new[] { Messages.Format(_config.Msg.Ui.ProgressFormat, 1, 2), Messages.Format(_config.Msg.Ui.ProgressFormat, 2, 2), "" }, progress);
        }
    }
}
