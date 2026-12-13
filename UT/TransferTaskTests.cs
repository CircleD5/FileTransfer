using System;
using System.Linq;
using Xunit;
using FileTransfer2;

namespace UT
{
    public class TransferTaskTests : IDisposable
    {
        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;

        public TransferTaskTests()
        {
            _config = _configFiles.LoadConfig();
        }

        public void Dispose() => _configFiles.Dispose();

        #region TSV の読み書き

        [Fact]
        public void TSV_書き出して読み戻すと同じ内容になる()
        {
            var task = new TransferTask
            {
                Action = TransferAction.Move,
                Source = @"""C:\src""",
                Destination = @"D:\dest",
                Mode = TransferMode.ExtractContents,
                AddDate = true,
            };

            string line = task.ToTsvLine();
            var loaded = TransferTask.FromTsvLine(line);

            Assert.Equal("Move\t\"C:\\src\"\tD:\\dest\tExtractContents\tTrue", line);
            Assert.Equal(task.Action, loaded.Action);
            Assert.Equal(task.Source, loaded.Source);
            Assert.Equal(task.Destination, loaded.Destination);
            Assert.Equal(task.Mode, loaded.Mode);
            Assert.Equal(task.AddDate, loaded.AddDate);
        }

        [Theory]
        [InlineData("コピー\tC:\\a\tD:\\b\tフォルダごと転送\tFalse")] // 旧形式（日本語名）
        [InlineData("1\tC:\\a\tD:\\b\t1\tFalse")]                    // 数字
        [InlineData("copy\tC:\\a\tD:\\b\tfolderasis\tFalse")]          // 大文字小文字違い
        public void TSV_知らない名前の場合_Unknownになる(string line)
        {
            var task = TransferTask.FromTsvLine(line);

            Assert.Equal(TransferAction.Unknown, task.Action);
            Assert.Equal(TransferMode.Unknown, task.Mode);
        }

        [Fact]
        public void TSV_列が足りない場合_空欄として読む()
        {
            var task = TransferTask.FromTsvLine("Delete\tC:\\a");

            Assert.Equal(TransferAction.Delete, task.Action);
            Assert.Equal("", task.Destination);
            Assert.Equal(TransferMode.Unknown, task.Mode);
            Assert.False(task.AddDate);
        }

        #endregion

        #region 入力チェック

        [Fact]
        public void 入力チェック_正しい内容ならnull()
        {
            Assert.Null(NewTask(TransferAction.Copy, @"C:\a", @"D:\b", TransferMode.FolderAsIs).Validate(_config, PlanKind.FileOperation));
            Assert.Null(NewTask(TransferAction.Delete, @"C:\a", "", TransferMode.DeleteAll).Validate(_config, PlanKind.FileOperation));
        }

        [Fact]
        public void 入力チェック_処理種別が不明ならエラー()
        {
            Assert.NotNull(NewTask(TransferAction.Unknown, @"C:\a", @"D:\b", TransferMode.FolderAsIs).Validate(_config, PlanKind.FileOperation));
        }

        [Fact]
        public void 入力チェック_転送元が空ならエラー()
        {
            Assert.NotNull(NewTask(TransferAction.Copy, " ", @"D:\b", TransferMode.FolderAsIs).Validate(_config, PlanKind.FileOperation));
        }

        [Fact]
        public void 入力チェック_コピーと移動で転送先が空ならエラー()
        {
            Assert.NotNull(NewTask(TransferAction.Copy, @"C:\a", "", TransferMode.FolderAsIs).Validate(_config, PlanKind.FileOperation));
            Assert.NotNull(NewTask(TransferAction.Move, @"C:\a", "", TransferMode.FolderAsIs).Validate(_config, PlanKind.FileOperation));
        }

        [Fact]
        public void 入力チェック_処理種別に合わないモードならエラー()
        {
            Assert.NotNull(NewTask(TransferAction.Delete, @"C:\a", "", TransferMode.FolderAsIs).Validate(_config, PlanKind.FileOperation));
            Assert.NotNull(NewTask(TransferAction.Copy, @"C:\a", @"D:\b", TransferMode.DeleteAll).Validate(_config, PlanKind.FileOperation));
            Assert.NotNull(NewTask(TransferAction.Copy, @"C:\a", @"D:\b", TransferMode.Unknown).Validate(_config, PlanKind.FileOperation));
        }

        [Fact]
        public void 入力チェック_配置()
        {
            Assert.Null(NewTask(TransferAction.Deploy, @"C:\Release\v1\App", @"D:\App", TransferMode.DeployReplace).Validate(_config, PlanKind.Release));
            Assert.NotNull(NewTask(TransferAction.Deploy, @"C:\Release\v1\App", "", TransferMode.DeployReplace).Validate(_config, PlanKind.Release));
            Assert.NotNull(NewTask(TransferAction.Deploy, @"C:\Release\v1\App", @"D:\App", TransferMode.FolderAsIs).Validate(_config, PlanKind.Release));

            var withDate = NewTask(TransferAction.Deploy, @"C:\Release\v1\App", @"D:\App", TransferMode.DeployReplace);
            withDate.AddDate = true;
            Assert.Equal(_config.Msg.Input.DateNotAllowed, withDate.Validate(_config, PlanKind.Release));
        }

        [Fact]
        public void 入力チェック_ほかの種類の計画の処理種別ならエラー()
        {
            // ファイル操作の計画に配置、リリースの計画にコピー・取り消し、取り消し用の計画にバックアップは入れられない（混ぜると戻せない計画になる）
            var deploy = NewTask(TransferAction.Deploy, @"C:\Release\v1\App", @"D:\App", TransferMode.DeployReplace);
            Assert.Equal(Messages.Format(_config.Msg.Input.ActionNotAllowed, _config.Msg.Actions[TransferAction.Deploy]), deploy.Validate(_config, PlanKind.FileOperation));
            Assert.NotNull(NewTask(TransferAction.Copy, @"C:\a", @"D:\b", TransferMode.FolderAsIs).Validate(_config, PlanKind.Release));
            Assert.NotNull(NewTask(TransferAction.Restore, @"C:\Backup", @"D:\App", TransferMode.RestoreReplace).Validate(_config, PlanKind.Release));
            Assert.NotNull(NewTask(TransferAction.Backup, @"D:\Data", @"D:\Backup", TransferMode.BackupCopy).Validate(_config, PlanKind.Restore));
            Assert.Null(NewTask(TransferAction.Restore, @"C:\Backup", @"D:\App", TransferMode.RestoreReplace).Validate(_config, PlanKind.Restore));
        }

        [Fact]
        public void 計画の種類ごとの処理種別_重ならず_全部の処理種別がどれかに入っている()
        {
            var all = new[] { PlanKind.FileOperation, PlanKind.Release, PlanKind.Restore, PlanKind.Finalize }.SelectMany(TransferTask.ActionsFor).ToList();

            Assert.Equal(all.Count, all.Distinct().Count());
            Assert.Equal(Enum.GetValues(typeof(TransferAction)).Cast<TransferAction>().Where(a => a != TransferAction.Unknown).OrderBy(a => a), all.OrderBy(a => a));
        }

        private static TransferTask NewTask(TransferAction action, string src, string dest, TransferMode mode)
        {
            return new TransferTask { Action = action, Source = src, Destination = dest, Mode = mode };
        }

        [Fact]
        public void 入力チェック_リリースの抜けは_リリースのタブの列名で知らせる()
        {
            InputMessages input = _config.Msg.Input;
            TransferTask Row(TransferAction action, string src, string dest) => new TransferTask { Action = action, Source = src, Destination = dest, Mode = TransferTask.ModesFor(action)[0] };

            Assert.Equal(input.NewVersionEmpty, Row(TransferAction.Deploy, "", @"D:\App").Validate(_config, PlanKind.Release));
            Assert.Equal(input.TargetEmpty, Row(TransferAction.Deploy, @"C:\Release\v1\App", "").Validate(_config, PlanKind.Release));
            Assert.Equal(input.TargetEmpty, Row(TransferAction.Backup, "", @"D:\BK").Validate(_config, PlanKind.Release));
            Assert.Equal(input.BackupLocationEmpty, Row(TransferAction.Backup, @"D:\Data", "").Validate(_config, PlanKind.Release));
            Assert.Equal(input.SourceEmpty, Row(TransferAction.Copy, "", @"D:\out").Validate(_config, PlanKind.FileOperation));
        }

        #endregion
    }
}
