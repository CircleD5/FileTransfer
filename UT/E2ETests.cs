using System;
using System.IO;
using System.Linq;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// アプリを起動して、画面から実行した結果（ファイルがどうなったか）を確かめるテスト。
    /// 画面の操作は AppDriver にまとめてあり、ここには「何を確かめたいか」だけを書く。
    /// </summary>
    [Collection("UI Tests")]
    public class E2ETests : IDisposable
    {
        private readonly AppDriver _app = new AppDriver();

        public void Dispose() => _app.Dispose();

        /// <summary>作業フォルダにファイルを作り、そのパスを返す。</summary>
        private string CreateFile(string relativePath, string content = "test")
        {
            string path = WorkPath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }

        private string WorkPath(string relativePath) => Path.Combine(_app.WorkDir, relativePath);

        #region 一覧からの実行

        [Fact]
        public void ファイルコピー_転送先にコピーされる()
        {
            string src = CreateFile(@"in\copy.txt");

            _app.SetRow(0, TransferAction.Copy, src, WorkPath(@"out\"));
            _app.ExecuteAll();

            Assert.Equal(_app.Msg.Status.Done, _app.GetStatus(0));
            Assert.True(File.Exists(WorkPath(@"out\copy.txt")));
            Assert.True(File.Exists(src));
            // どこからどこへ実行したかが分かる
            Assert.Contains(Messages.Format(_app.Msg.Run.RowStartToDest, 1, _app.Msg.Actions[TransferAction.Copy], src, WorkPath(@"out\")), _app.Log);
            // 誰がどの PC で実行したかが、画面とログファイルの両方に残る
            string executor = Messages.Format(_app.Msg.Run.Executor, Environment.UserName, Environment.MachineName);
            Assert.Contains(executor, _app.ScreenLog); // 画面のログ欄
            Assert.Contains(executor, _app.Log);       // ログファイル
        }

        [Fact]
        public void ファイル移動_転送先へ移動し元ファイルは消える()
        {
            string src = CreateFile(@"in\move.txt");

            _app.SetRow(0, TransferAction.Move, src, WorkPath(@"out\"));
            _app.ExecuteAll();

            Assert.Equal(_app.Msg.Status.Done, _app.GetStatus(0));
            Assert.True(File.Exists(WorkPath(@"out\move.txt")));
            Assert.False(File.Exists(src));
        }

        [Fact]
        public void ファイル削除_削除される()
        {
            string src = CreateFile(@"in\delete.txt");

            _app.SetRow(0, TransferAction.Delete, src);
            _app.ExecuteAll();

            Assert.Equal(_app.Msg.Status.Done, _app.GetStatus(0));
            Assert.False(File.Exists(src));
        }

        [Fact]
        public void 失敗した行で止まり_後続の行は実行されない()
        {
            string src = CreateFile(@"in\next.txt");

            _app.SetRow(0, TransferAction.Copy, WorkPath(@"in\not_exist.txt"), WorkPath(@"out\"));
            _app.SetRow(1, TransferAction.Copy, src, WorkPath(@"out\"));
            _app.ExecuteAll();

            Assert.Equal(_app.Msg.Status.Err, _app.GetStatus(0));
            Assert.Equal(_app.Msg.Status.Unexec, _app.GetStatus(1));
            Assert.False(File.Exists(WorkPath(@"out\next.txt")));
        }

        [Fact]
        public void 個別実行_その行だけ実行される()
        {
            string src1 = CreateFile(@"in\first.txt");
            string src2 = CreateFile(@"in\second.txt");

            _app.SetRow(0, TransferAction.Copy, src1, WorkPath(@"out\"));
            _app.SetRow(1, TransferAction.Copy, src2, WorkPath(@"out\"));
            _app.ExecuteRow(1);

            Assert.Equal(_app.Msg.Status.Done, _app.GetStatus(1));
            Assert.True(File.Exists(WorkPath(@"out\second.txt")));
            Assert.False(File.Exists(WorkPath(@"out\first.txt")));
        }

        [Fact]
        public void 配置_2回実行しても旧版のバックアップが守られる()
        {
            _app.UseTab(PlanKind.Release);
            string release = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "new"));
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));

            _app.SetRow(0, TransferAction.Deploy, release, target);
            _app.ExecuteAll();
            _app.ExecuteAll(); // 誤って2回実行した

            Assert.Equal(_app.Msg.Status.NoChange, _app.GetStatus(0)); // 2回目は何もしていないことが分かる
            Assert.Single(RestorePlanFiles());                         // 取り消し用は、何か変えた1回目の分だけ
            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "App.exe")));
            string backup = Path.Combine(_app.Config.BackupDir, "v1.0.0", FileTransferEngine.SnapshotName(target));
            Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "App.exe")));
            Assert.Contains(Messages.Format(_app.Msg.Transfer.DeployAlreadyDone, 1, "v1.0.0", target), _app.Log);
        }

        /// <summary>リリースを実行したときに自動で作られた取り消し用の計画</summary>
        private string[] RestorePlanFiles() => Directory.GetFiles(_app.Config.RestorePlansDir, "*.tsv");

        [Fact]
        public void リリースと取り消し_実行すると取り消し用が自動で作られ_プロファイルを直した後でも取り消せる()
        {
            _app.UseTab(PlanKind.Release);
            string data = Path.GetDirectoryName(CreateFile(@"BizAppData\data.txt", "リリース前"));
            string backupRoot = WorkPath(@"ReleaseBackup\v1.0.0");
            string release = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "new"));
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));

            // リリース用の計画：業務データをバックアップ → アプリを配置
            _app.SetRow(0, TransferAction.Backup, data, backupRoot);
            _app.SetRow(1, TransferAction.Deploy, release, target);
            _app.SaveAs(Path.Combine(_app.Config.ReleaseProfilesDir, "Release.tsv"));
            Assert.Empty(RestorePlanFiles()); // 保存しただけでは作られない

            // リリースすると、実行した内容から取り消し用が作られる。その後、業務データが変わった
            _app.ExecuteAll();
            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "App.exe")));
            string restoreFile = Assert.Single(RestorePlanFiles());
            Assert.StartsWith("Release_", Path.GetFileName(restoreFile));
            Assert.Contains(Messages.Format(_app.Msg.Profile.ExecutedRestorePlanSaved, Path.GetFileName(restoreFile)), _app.Log);
            File.WriteAllText(Path.Combine(data, "data.txt"), "リリース後");

            // 実行した後で、プロファイルを誤って編集して保存してしまった
            _app.SetText(1, _app.Msg.Column.Target, WorkPath(@"Other\App"));
            _app.Save();

            // 取り消し用の計画は、プロファイルの一覧には出ない（編集できない）。下の「取り消しの履歴」に出る
            string restoreName = Path.GetFileNameWithoutExtension(restoreFile);
            Assert.DoesNotContain(restoreName, _app.ProfileNames);
            Assert.Equal(2, _app.HistoryRowCount);
            // 実行した逆の順番で戻す。列は「戻す先」「バックアップ先」
            Assert.Equal(target, _app.GetHistoryText(0, _app.Msg.Column.RestoreTarget));
            Assert.Equal(data, _app.GetHistoryText(1, _app.Msg.Column.RestoreTarget));
            Assert.Equal(backupRoot, _app.GetHistoryText(1, _app.Msg.Column.BackupLocation));
            Assert.Equal("Release", _app.GetHistoryText(0, _app.Msg.Column.Profile));
            Assert.Equal(_app.Msg.Status.UndoNext, _app.GetHistoryStatus(0));

            // 確認で「いいえ」なら、何もしない
            _app.Restore(yes: false);
            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "App.exe")));

            // 取り消すと、実行した内容（元の配置先）が、リリース前に戻る
            _app.Restore();

            Assert.Equal("old", File.ReadAllText(Path.Combine(target, "App.exe")));
            Assert.Equal("リリース前", File.ReadAllText(Path.Combine(data, "data.txt")));

            // リリースの後に書き換わった業務データは、本番から外れたファイルとして、残すか消すかを聞かれる。
            // 新しい版のファイル（App.exe）は、リリースそのものなので聞かれない
            string text = _app.AnswerLeftFiles();
            Assert.Contains(Path.Combine(data, "data.txt"), text);
            Assert.DoesNotContain("App.exe", text);

            // 残すと、決まった場所（LeftFilesDir\取り消した日時\本番ごとの英数字12桁）に、本番と同じ形で移る。本番はリリース前のまま
            string kept = Directory.GetDirectories(_app.Config.LeftFilesDir).Single();
            Assert.Contains(kept, text);                                                 // 移す先は、画面に出ている
            string id = FileTransferEngine.SnapshotName(data);
            Assert.Equal("リリース後", File.ReadAllText(Path.Combine(kept, id, "data.txt")));
            Assert.Equal(data, File.ReadAllLines(Path.Combine(kept, id + LeftFiles.ListSuffix))[1]); // 元の本番の場所
            Assert.Equal("リリース前", File.ReadAllText(Path.Combine(data, "data.txt")));
            Assert.Empty(Directory.GetDirectories(backupRoot, "*.left_*"));

            // 何も残っていないので、取り消し用の計画は完了として消え、履歴にも出ない（取り消しからは、取り消し用は作られない）
            Assert.Empty(Directory.GetFiles(_app.Config.RestorePlansDir, "*.tsv", SearchOption.AllDirectories));
            Assert.Equal(0, _app.HistoryRowCount);
            Assert.False(_app.IsRestoreEnabled);
        }

        [Fact]
        public void 取り消しは_新しいリリースから順に行われる()
        {
            _app.UseTab(PlanKind.Release);
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));
            string release1 = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "v1"));
            string release2 = Path.GetDirectoryName(CreateFile(@"Release\v2.0.0\App\App.exe", "v2"));

            // 2回リリースする（取り消し用の計画が2つできる。名前の日時が同じにならないよう、間を空ける）
            _app.SetRow(0, TransferAction.Deploy, release1, target);
            _app.ExecuteRow(0);
            System.Threading.Thread.Sleep(1100);
            _app.SetRow(1, TransferAction.Deploy, release2, target);
            _app.ExecuteRow(1);

            // 新しい方が上で「次に取り消す」、古い方は「取り消し待ち」
            Assert.Equal(new[] { _app.Msg.Status.UndoNext, _app.Msg.Status.UndoWaiting }, _app.HistoryStatuses);

            // 1回目の取り消しは v2.0.0、2回目は v1.0.0 を取り消す
            // （リリースの後に増えたデータはないので、本番から外れたファイルについては聞かれない）
            _app.Restore();
            Assert.Equal("v1", File.ReadAllText(Path.Combine(target, "App.exe")));
            Assert.Equal(new[] { _app.Msg.Status.UndoNext }, _app.HistoryStatuses);

            _app.Restore();
            Assert.Equal("old", File.ReadAllText(Path.Combine(target, "App.exe")));
            Assert.Equal(0, _app.HistoryRowCount);
            Assert.Empty(Directory.GetFiles(_app.Config.RestorePlansDir, "*.tsv", SearchOption.AllDirectories));
            Assert.False(_app.IsRestoreEnabled);
        }

        [Fact]
        public void 配置が2行あり_1行ずつ個別実行しても_新しい方から1行ずつ取り消せる()
        {
            _app.UseTab(PlanKind.Release);
            string app = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "app old"));
            string web = Path.GetDirectoryName(CreateFile(@"Prod\Web\index.html", "web old"));
            string appRelease = Path.GetDirectoryName(CreateFile(@"Release\v1.2.0\App\App.exe", "app new"));
            string webRelease = Path.GetDirectoryName(CreateFile(@"Release\v1.2.0\Web\index.html", "web new"));
            _app.SetRow(0, TransferAction.Deploy, appRelease, app);
            _app.SetRow(1, TransferAction.Deploy, webRelease, web);

            // 1行ずつ個別実行する（取り消し用の計画が、行ごとに1つずつできる）
            _app.ExecuteRow(0);
            System.Threading.Thread.Sleep(1100); // 計画の名前の日時が同じにならないよう、間を空ける
            _app.ExecuteRow(1);
            Assert.Equal("app new", File.ReadAllText(Path.Combine(app, "App.exe")));
            Assert.Equal("web new", File.ReadAllText(Path.Combine(web, "index.html")));
            Assert.Equal(new[] { _app.Msg.Status.UndoNext, _app.Msg.Status.UndoWaiting }, _app.HistoryStatuses);

            // 1回目は、後で実行した Web だけを戻す
            _app.Restore();
            Assert.Equal("app new", File.ReadAllText(Path.Combine(app, "App.exe")));
            Assert.Equal("web old", File.ReadAllText(Path.Combine(web, "index.html")));

            // 2回目で App も戻る
            _app.Restore();
            Assert.Equal("app old", File.ReadAllText(Path.Combine(app, "App.exe")));
            Assert.Equal(0, _app.HistoryRowCount);
            Assert.Empty(Directory.GetFiles(_app.Config.RestorePlansDir, "*.tsv", SearchOption.AllDirectories));
        }

        [Fact]
        public void 取り消しで本番から外れたファイルは_消すこともでき_確認でいいえならもう一度聞かれる()
        {
            _app.UseTab(PlanKind.Release);
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));
            string release = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "new"));
            _app.SetRow(0, TransferAction.Deploy, release, target);
            _app.ExecuteRow(0);
            // リリースの後に業務データが増えた
            File.WriteAllText(Path.Combine(target, "order.csv"), "リリース後の注文");

            _app.Restore();
            Assert.False(File.Exists(Path.Combine(target, "order.csv")));            // 取り消しで本番から外れた
            Assert.Contains(_app.Msg.Transfer.LeftFileAdded, _app.Log);               // ログで知らせる

            // 消す：確認で「いいえ」なら消さず、残すか消すかを、もう一度聞かれる
            string text = _app.AnswerLeftFiles(delete: true, confirmDelete: false);
            Assert.Contains(Path.Combine(target, "order.csv"), text);
            Assert.DoesNotContain("App.exe", text);                                  // 新しい版のファイルは聞かれない
            Assert.Single(Directory.GetFiles(_app.Config.BackupDir, "order.csv", SearchOption.AllDirectories));

            // 「はい」なら消え、取り消し用の計画も完了として消える
            _app.AnswerLeftFiles(delete: true);
            Assert.Empty(Directory.GetFiles(_app.Config.BackupDir, "order.csv", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_app.Config.BackupDir, "*" + LeftFiles.ListSuffix, SearchOption.AllDirectories));
            Assert.False(Directory.Exists(_app.Config.LeftFilesDir));                // 残していない
            Assert.Empty(Directory.GetFiles(_app.Config.RestorePlansDir, "*.tsv", SearchOption.AllDirectories));
            Assert.Equal(0, _app.HistoryRowCount);
        }

        [Fact]
        public void すべて確定_バックアップが消えて取り消せなくなり_本番はそのまま()
        {
            _app.UseTab(PlanKind.Release);
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));
            string release1 = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "v1"));
            string release2 = Path.GetDirectoryName(CreateFile(@"Release\v2.0.0\App\App.exe", "v2"));
            _app.SetRow(0, TransferAction.Deploy, release1, target);
            _app.ExecuteRow(0);
            System.Threading.Thread.Sleep(1100);
            _app.SetRow(1, TransferAction.Deploy, release2, target);
            _app.ExecuteRow(1);
            string backup1 = Path.Combine(_app.Config.BackupDir, "v1.0.0", FileTransferEngine.SnapshotName(target));
            string backup2 = Path.Combine(_app.Config.BackupDir, "v2.0.0", FileTransferEngine.SnapshotName(target));
            Assert.True(_app.IsFinalizeEnabled);

            // 確認に、件数が出る。「いいえ」なら何もしない
            string message = _app.Finalize(yes: false);
            Assert.Contains("2 件", message);
            Assert.True(Directory.Exists(backup1));

            // 確定すると、2つのリリースのバックアップが消え、取り消し用の計画も完了として消える
            _app.Finalize();

            Assert.False(Directory.Exists(backup1));
            Assert.False(Directory.Exists(backup2));
            Assert.True(File.Exists(backup2 + ".done"));                               // 適用済みの印は残る
            Assert.Equal("v2", File.ReadAllText(Path.Combine(target, "App.exe")));    // 本番はそのまま
            Assert.Empty(Directory.GetFiles(_app.Config.RestorePlansDir, "*.tsv", SearchOption.AllDirectories));
            Assert.Equal(0, _app.HistoryRowCount);
            Assert.False(_app.IsRestoreEnabled);
            Assert.False(_app.IsFinalizeEnabled);

            // 同じリリースをもう一度実行しても、本番は入れ替わらない（変更なし）
            _app.ExecuteRow(0);
            Assert.Equal(_app.Msg.Status.NoChange, _app.GetStatus(0));
            Assert.Equal("v2", File.ReadAllText(Path.Combine(target, "App.exe")));
        }

        [Fact]
        public void 閉じるとき_確定していないリリースがあれば確認し_いいえなら閉じない()
        {
            _app.UseTab(PlanKind.Release);
            string release = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "new"));
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));
            _app.SetRow(0, TransferAction.Deploy, release, target);
            _app.SaveAs(Path.Combine(_app.Config.ReleaseProfilesDir, "Release.tsv")); // 未保存の確認は出ないようにしておく
            _app.ExecuteRow(0);

            // 「いいえ」なら閉じない（確定したり、取り消したりできる）
            _app.RequestClose();
            string text = _app.AnswerCloseDialog(yes: false);
            Assert.Contains(Messages.Format(_app.Msg.Ui.PendingOnClose, 1).Split('\n')[0], text);
            Assert.False(_app.HasExited);

            // 「はい」なら閉じる（途中でやめることもあるので、禁止はしない）。バックアップと履歴は残る
            _app.RequestClose();
            _app.AnswerCloseDialog(yes: true);
            Assert.True(Directory.Exists(Path.Combine(_app.Config.BackupDir, "v1.0.0", FileTransferEngine.SnapshotName(target))));
            Assert.Single(RestorePlanFiles());
        }

        [Fact]
        public void 閉じるとき_確定していないリリースがなければ確認せずに閉じる()
        {
            _app.RequestClose();

            _app.WaitUntil(() => _app.HasExited, "アプリが終了しませんでした。");
        }

        [Fact]
        public void 個別実行で配置しても_取り消し用が自動で作られる()
        {
            _app.UseTab(PlanKind.Release);
            string release = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "new"));
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));
            _app.SetRow(0, TransferAction.Deploy, release, target);

            _app.ExecuteRow(0);

            string restoreFile = Assert.Single(RestorePlanFiles());
            // プロファイルを開いていないので「未保存」という名前になる
            Assert.StartsWith(_app.Msg.Profile.UnsavedProfileName + "_", Path.GetFileName(restoreFile));
            // 取り消しの履歴に、すぐ出る
            Assert.Equal(_app.Msg.Status.UndoNext, _app.GetHistoryStatus(0));
        }

        #endregion

        #region プロファイル

        [Fact]
        public void プロファイル_保存して読み込むと入力内容が戻る()
        {
            string src = WorkPath(@"in\profile.txt");
            string profilePath = Path.Combine(_app.Config.FileOperationProfilesDir, "E2ETest.tsv");

            _app.SetRow(0, TransferAction.Move, src, WorkPath(@"out\"), TransferMode.ExtractContents);
            _app.SaveAs(profilePath);
            Assert.True(File.Exists(profilePath));

            // 一度「未選択」に戻して一覧を空にしてから、保存したプロファイルを読み込む
            _app.LoadProfile(_app.Msg.Ui.ProfileUnselected);
            Assert.Equal(0, _app.RowCount);
            _app.LoadProfile("E2ETest");

            Assert.Equal(_app.Msg.Actions[TransferAction.Move], _app.GetText(0, _app.Msg.Column.Action));
            Assert.Equal(src, _app.GetText(0, _app.Msg.Column.Source));
            Assert.Equal(_app.Msg.Modes[TransferMode.ExtractContents], _app.GetText(0, _app.Msg.Column.Mode));
        }

        #endregion

        #region 自動処理

        /// <summary>Plan フォルダに計画ファイルを置き、そのファイル名を返す。</summary>
        private string CreatePlan(params TransferTask[] tasks)
        {
            string fileName = "plan.tsv";
            TaskFile.Save(Path.Combine(_app.Config.AutoRunPlanDir, fileName), tasks);
            return fileName;
        }

        [Fact]
        public void 自動処理_成功した計画ファイルはDoneへ移る()
        {
            string src = CreateFile(@"in\auto.txt");
            string plan = CreatePlan(new TransferTask { Action = TransferAction.Copy, Source = src, Destination = WorkPath(@"out\"), Mode = TransferMode.FolderAsIs });

            _app.SetAutoRun(true);

            _app.WaitUntil(() => File.Exists(Path.Combine(_app.Config.AutoRunDoneDir, plan)), "計画ファイルが Done フォルダへ移りませんでした。");
            Assert.True(File.Exists(WorkPath(@"out\auto.txt")));
        }

        [Fact]
        public void 自動処理_ファイルがロックされていると失敗し_計画ファイルはErrorへバックアップされる()
        {
            string src = CreateFile(@"in\lock.txt");
            string plan = CreatePlan(new TransferTask { Action = TransferAction.Copy, Source = src, Destination = WorkPath(@"out\"), Mode = TransferMode.FolderAsIs });

            // テスト側でファイルを排他ロックしておく
            using (File.Open(src, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                _app.SetAutoRun(true);

                _app.WaitUntil(() => File.Exists(Path.Combine(_app.Config.AutoRunErrorDir, plan)), "計画ファイルが Error フォルダへバックアップされませんでした。");
            }

            // Plan に残っていると何度も実行されてしまう
            Assert.False(File.Exists(Path.Combine(_app.Config.AutoRunPlanDir, plan)));
            Assert.False(File.Exists(WorkPath(@"out\lock.txt")));
        }

        [Fact]
        public void 自動処理_リリースの行がある計画は実行せず_計画ファイルはErrorへ移る()
        {
            string release = Path.GetDirectoryName(CreateFile(@"Release\v1.0.0\App\App.exe", "new"));
            string target = Path.GetDirectoryName(CreateFile(@"Prod\App\App.exe", "old"));
            string plan = CreatePlan(new TransferTask { Action = TransferAction.Deploy, Source = release, Destination = target, Mode = TransferMode.DeployReplace });

            _app.SetAutoRun(true);

            _app.WaitUntil(() => File.Exists(Path.Combine(_app.Config.AutoRunErrorDir, plan)), "計画ファイルが Error フォルダへ移りませんでした。");
            Assert.Contains(Messages.Format(_app.Msg.Input.ActionNotAllowed, _app.Msg.Actions[TransferAction.Deploy]), _app.Log);
            Assert.Equal("old", File.ReadAllText(Path.Combine(target, "App.exe")));
            Assert.Empty(RestorePlanFiles());
        }

        #endregion
    }
}
