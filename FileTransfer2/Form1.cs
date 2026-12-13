using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using log4net;

namespace FileTransfer2
{
    /// <summary>
    /// アプリの画面。「ファイル操作」と「リリース」をタブで分け、それぞれの計画の編集と実行は PlanEditor に任せる。
    /// この画面が持つのは、タブをまたぐもの（中止・進み具合・ログ・閉じるときの確認）と、
    /// ファイル操作の自動処理、リリースの「取り消す」（取り消し用の計画の作成と実行）。
    /// 実行はすべて、アプリに1つの実行役（PlanRunner）を通す（2つの実行が同時に動かないように）。
    /// </summary>
    public partial class Form1 : Form
    {
        /// <summary>ログファイルへの書き込み（log4net）</summary>
        private static readonly ILog Logger = LogManager.GetLogger(typeof(Form1));

        private readonly AppConfig _config;
        private readonly Messages _msg;   // 画面やログに出す文言（_config.Msg の短縮）
        private readonly PlanRunner _runner;
        private Timer _autoRunTimer;

        private List<string> _pendingPlans = new List<string>();              // まだ取り消していない計画の名前（新しい順）
        private List<TransferTask> _leftTasks = new List<TransferTask>();     // 取り消し済みで、本番から外れたファイルの扱いを決めていない計画の行（履歴には出さない）
        private string _newestPlan = "";                                     // いちばん新しい取り消し用の計画の名前（なければ ""。次に取り消すもの）
        private List<TransferTask> _newestTasks = new List<TransferTask>(); // その中身

        /// <summary>
        /// 画面を作る。実行役と2つのタブの一覧を準備し、自動処理・古いログの整理・取り消し用の計画の一覧を用意して、
        /// DefaultProfile が設定されていれば「ファイル操作」タブに読み込む。
        /// </summary>
        public Form1(AppConfig config)
        {
            InitializeComponent();

            _config = config;
            _msg = config.Msg;
            _runner = new PlanRunner(_config, new FileTransferEngine(WriteLog, _config, new FileSystem()), WriteLog);
            _runner.RunningChanged += runner_RunningChanged;
            _runner.ProgressChanged += text => lblProgress.Text = text;

            ApplyTexts();
            editorFileOperation.Setup(PlanKind.FileOperation, _config, _runner, _config.GetFullPath(_config.FileOperationProfilesDir), WriteLog);
            editorRelease.Setup(PlanKind.Release, _config, _runner, _config.GetFullPath(_config.ReleaseProfilesDir), WriteLog);
            SetupRestoreGrid();

            btnStop.Click += btnStop_Click;
            chkAutoRun.CheckedChanged += chkAutoRun_CheckedChanged;
            editorFileOperation.StateChanged += editor_StateChanged;
            editorRelease.StateChanged += editor_StateChanged;
            editorRelease.Executed += SaveExecutedRestorePlan;
            tabMain.SelectedIndexChanged += editor_StateChanged;
            btnRestore.Click += btnRestore_Click;
            btnFinalize.Click += btnFinalize_Click;
            // 前回、本番から外れたファイルの扱いを決める前にアプリが落ちていたら、画面が出たところで聞く
            Shown += (sender, e) => AskLeftFiles();
            FormClosing += Form1_FormClosing;

            InitializeAutoRun();
            DeleteOldLogs();
            RefreshRestoreHistory();
            UpdateTitle();
            editorFileOperation.LoadDefaultProfile(_config.DefaultProfile);
        }

        #region 画面の準備

        /// <summary>
        /// ボタンなどの文字を messages.json の文言にする（Designer に書いた文字は、画面を作るときの仮のもの）。
        /// </summary>
        private void ApplyTexts()
        {
            btnStop.Text = _msg.Ui.BtnStop;
            chkAutoRun.Text = _msg.Ui.ChkAutoRun;
            tabFileOperation.Text = _msg.Ui.TabFileOperation;
            tabRelease.Text = _msg.Ui.TabRelease;
            lblRestore.Text = _msg.Ui.RestoreLabel;
            btnRestore.Text = _msg.Ui.BtnRestore;
            btnFinalize.Text = _msg.Ui.BtnFinalize;
        }

        /// <summary>
        /// 取り消しの履歴（見るだけ）の列を作る。1行が、取り消し用の計画の1行（戻す先1つ）。
        /// </summary>
        private void SetupRestoreGrid()
        {
            dgvRestore.AutoGenerateColumns = false;
            dgvRestore.Columns.Clear();
            dgvRestore.Columns.Add(new DataGridViewTextBoxColumn { Name = "TimeColumn", HeaderText = _msg.Column.ExecutedAt, Width = 140 });
            dgvRestore.Columns.Add(new DataGridViewTextBoxColumn { Name = "ProfileColumn", HeaderText = _msg.Column.Profile, Width = 160 });
            dgvRestore.Columns.Add(new DataGridViewTextBoxColumn { Name = "TargetColumn", HeaderText = _msg.Column.RestoreTarget, Width = 400, ToolTipText = _msg.DestHints[TransferAction.Restore] });
            dgvRestore.Columns.Add(new DataGridViewTextBoxColumn { Name = "BackupColumn", HeaderText = _msg.Column.BackupLocation, Width = 400, ToolTipText = _msg.SourceHints[TransferAction.Restore] });
            dgvRestore.Columns.Add(new DataGridViewTextBoxColumn { Name = "StatusColumn", HeaderText = _msg.Column.Status, Width = 120 });
        }

        #endregion

        #region ログ

        /// <summary>
        /// 予期しない例外をログに出す（画面の処理中に起きた例外を、Program から受け取る）。
        /// </summary>
        public void LogGlobalError(Exception ex)
        {
            WriteLog(_msg.Error.GlobalAlert);
            WriteLog(Messages.Format(_msg.Error.GlobalDetail, ex.Message));
            // 原因を調べられるよう、ログファイルには例外の詳細（どこで起きたか）も残す
            Logger.Error(_msg.Error.GlobalAlert, ex);
        }

        /// <summary>
        /// 画面のログ欄と、日付ごとのログファイル（log4net）の両方に書く。別スレッドから呼ばれても大丈夫。
        /// ログファイルの出力先や書式は settings.config の &lt;log4net&gt; で決まる。
        /// ログファイルに書けなくても log4net は例外を出さないので、本来の処理は止まらない。
        /// </summary>
        private void WriteLog(string message)
        {
            if (txtLog.InvokeRequired)
            {
                txtLog.Invoke(new Action(() => WriteLog(message)));
                return;
            }
            txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\r\n");
            Logger.Info(message);
        }

        /// <summary>
        /// 保存期間を過ぎた日付ごとのログを消す（起動時に1回）。
        /// </summary>
        private void DeleteOldLogs()
        {
            try
            {
                int deleted = LogFiles.DeleteOld(_config.GetFullPath(_config.LogDir), _config.LogRetentionDays, DateTime.Today);
                if (deleted > 0) WriteLog(Messages.Format(_msg.Run.LogsDeleted, _config.LogRetentionDays, deleted));
            }
            catch (Exception ex)
            {
                // 古いログが消せなくても、アプリは使えるので止めない
                WriteLog(Messages.Format(_msg.Run.LogsDeleteFailed, ex.Message));
            }
        }

        #endregion

        #region 画面の状態

        /// <summary>
        /// 一覧の未保存の状態や、表示しているタブが変わったら、タイトルを変える。
        /// </summary>
        private void editor_StateChanged(object sender, EventArgs e)
        {
            UpdateTitle();
        }

        /// <summary>
        /// タイトルに、表示しているタブで開いているプロファイル名と、未保存の印を出す。
        /// </summary>
        private void UpdateTitle()
        {
            PlanEditor editor = editorFileOperation;
            if (tabMain.SelectedTab == tabRelease) editor = editorRelease;

            string profileName = editor.CurrentProfile == "" ? _msg.Ui.ProfileUnselected : editor.CurrentProfile;
            string dirtyMark = editor.IsDirty ? _msg.Ui.DirtyMark : "";
            Text = Messages.Format(_msg.Ui.TitleFormat, profileName, dirtyMark);
        }

        /// <summary>
        /// 実行が始まった・終わったとき：「中止」は実行中だけ押せる。自動処理と「取り消す」は、実行中は操作できない。
        /// （一覧の部品は、それぞれが同じ知らせを受けて操作できなくなる）
        /// </summary>
        private void runner_RunningChanged(object sender, EventArgs e)
        {
            bool isRunning = _runner.IsRunning;
            btnStop.Enabled = isRunning;
            chkAutoRun.Enabled = !isRunning;
            UpdateRestoreButton();
        }

        /// <summary>
        /// 「中止」：今の行が終わったら止める（行の途中では止めない。止めた後の状態は、失敗で止まったときと同じ）。
        /// 何度押しても同じ。実行が終わった直後に押された場合も、何もしない。
        /// </summary>
        private void btnStop_Click(object sender, EventArgs e)
        {
            // 受け付けたことが分かるように、もう押せなくする
            if (_runner.RequestStop()) btnStop.Enabled = false;
        }

        /// <summary>
        /// アプリを閉じようとしたとき：実行中なら閉じさせない。次の場合は確認し、「いいえ」なら閉じない。
        ///   ・どちらかのタブに未保存の変更がある
        ///   ・まだ確定していないリリース（取り消しの履歴の「次に取り消す」「取り消し待ち」）がある
        ///     確定し忘れて、バックアップが容量を使い続けないように知らせる。作業を途中でやめることもあるので、閉じるのは止めない
        ///     （閉じてもバックアップと履歴は残り、次に起動したときに、取り消すことも確定することもできる）
        /// </summary>
        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_runner.IsRunning)
            {
                MessageBox.Show(_msg.Ui.RunningCannotClose, _msg.Ui.RunningTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                e.Cancel = true;
                return;
            }
            if (editorFileOperation.IsDirty || editorRelease.IsDirty)
            {
                if (MessageBox.Show(_msg.Profile.UnsavedWarn, _msg.Profile.UnsavedTitle,
                                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
            if (_pendingPlans.Count > 0)
            {
                if (MessageBox.Show(Messages.Format(_msg.Ui.PendingOnClose, _pendingPlans.Count), _msg.Ui.PendingOnCloseTitle,
                                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    e.Cancel = true;
                }
            }
        }

        #endregion

        #region 取り消す（取り消し用の計画）

        /// <summary>
        /// リリースを実行したら、実際に実行した行から取り消し用の計画を作る（RestorePlansDir\プロファイル名_日時.tsv。上書きしない）。
        /// 一覧から・個別実行のどちらで実行しても作る。実行した後でプロファイルを編集しても、実行した内容を戻せるように。
        /// 作らないとき：何も変えなかった（全部「変更なし」、入力エラーで止まった）。
        /// </summary>
        /// <param name="baseName">取り消し用の計画の名前の元（プロファイル名）</param>
        /// <param name="outcomes">実行した行の結果（tasks の先頭から、実行した行の数だけ）</param>
        private void SaveExecutedRestorePlan(string baseName, IList<TransferTask> tasks, List<RowOutcome> outcomes)
        {
            // 何も変えなかった実行なら、戻すものはない（同じ計画をもう一度実行しただけ、など）
            if (!outcomes.Any(outcome => outcome == RowOutcome.Changed || outcome == RowOutcome.Failed)) return;

            // 戻すもの：実行した行。「変更なし」の行も含める（前の実行で変えたものも、この1つの取り消し用でまとめて戻せるように）
            var executed = new List<TransferTask>();
            for (int i = 0; i < outcomes.Count; i++)
            {
                if (outcomes[i] != RowOutcome.InputError) executed.Add(tasks[i]);
            }

            List<TransferTask> restoreTasks = RestorePlan.CreateFromExecuted(executed, _config, Directory.Exists);
            if (restoreTasks == null) return;

            string restorePath = RestorePlan.PathForExecuted(_config.GetFullPath(_config.RestorePlansDir), baseName, DateTime.Now);
            try
            {
                TaskFile.Save(restorePath, restoreTasks);
            }
            catch (Exception ex)
            {
                WriteLog(Messages.Format(_msg.Profile.RestorePlanSaveError, ex.Message));
                return;
            }
            WriteLog(Messages.Format(_msg.Profile.ExecutedRestorePlanSaved, Path.GetFileName(restorePath)));
            RefreshRestoreHistory();
        }

        /// <summary>
        /// 取り消しの履歴を作り直す（新しいものが上）。履歴に出すのは、まだ取り消していない計画だけ。
        ///   ・いちばん上の計画の行は「次に取り消す」（色付き）。それより古いものは「取り消し待ち」
        ///   ・取り消すものが残っていない計画（全部取り消した・確定した）は、出さない
        ///     - 本番から外れたファイルの扱いを決めていれば、完了なので、ここで消す（何をしたかはログに残っている）
        ///     - 決めていなければ（答える前にアプリが落ちた）、消さずに覚えておき、AskLeftFiles で聞く
        /// 「取り消す」で実行するのは、いつもいちばん上の計画だけ（Ctrl+Z と同じく、新しいものから順に取り消す）。
        /// 「すべて確定」で使うので、まだ取り消していない計画の名前を、新しい順に覚えておく。
        /// </summary>
        private void RefreshRestoreHistory()
        {
            string dir = _config.GetFullPath(_config.RestorePlansDir);

            var pending = new List<string>();
            _leftTasks = new List<TransferTask>();
            foreach (string path in Directory.GetFiles(dir, "*.tsv"))
            {
                List<TransferTask> tasks;
                try
                {
                    tasks = TaskFile.Load(path);
                }
                catch (Exception ex)
                {
                    // 読み込めない計画は消さずに、取り消し待ちとして出す（読み込めない理由はログに出る）
                    WriteLog(Messages.Format(_msg.Profile.LoadFailed, ex.Message));
                    pending.Add(Path.GetFileNameWithoutExtension(path));
                    continue;
                }
                if (RestorePlan.HasAnythingToUndo(tasks, _config, Directory.Exists)) pending.Add(Path.GetFileNameWithoutExtension(path));
                else if (RestorePlan.LeftFoldersOf(tasks, _config).Count > 0) _leftTasks.AddRange(tasks);
                else DeleteCompletedPlan(path);
            }

            _pendingPlans = RestorePlan.NewestFirst(pending);
            _newestPlan = "";
            _newestTasks = new List<TransferTask>();
            dgvRestore.Rows.Clear();
            foreach (string name in _pendingPlans)
            {
                bool isNewest = _newestPlan == "";
                List<TransferTask> tasks = LoadRestorePlan(Path.Combine(dir, name + ".tsv"));
                if (isNewest)
                {
                    _newestPlan = name;
                    _newestTasks = tasks;
                }
                AddHistoryRows(name, tasks, isNewest ? _msg.Status.UndoNext : _msg.Status.UndoWaiting, isNewest ? Color.LightYellow : Color.Empty);
            }
            dgvRestore.ClearSelection();
            UpdateRestoreButton();
        }

        /// <summary>
        /// 完了した計画（何も残っていない）を消す。消せなければログで知らせる（次に履歴を作り直すときに、また消してみる）。
        /// </summary>
        private void DeleteCompletedPlan(string planPath)
        {
            try
            {
                File.Delete(planPath);
            }
            catch (Exception ex)
            {
                WriteLog(Messages.Format(_msg.Profile.RestorePlanMoveError, ex.Message));
                return;
            }
            WriteLog(Messages.Format(_msg.Profile.RestorePlanCompleted, Path.GetFileNameWithoutExtension(planPath)));
        }

        /// <summary>
        /// 履歴に、1つの計画の行を足す。
        /// </summary>
        private void AddHistoryRows(string planName, List<TransferTask> tasks, string status, Color back)
        {
            string profile;
            string time;
            RestorePlan.SplitName(planName, out profile, out time);
            foreach (TransferTask task in tasks)
            {
                int index = dgvRestore.Rows.Add(time, profile, task.Destination, task.Source, status);
                // 見るだけの一覧なので、行を選んでも色を変えない（青くなると「次に取り消す」の色が隠れるため）
                DataGridViewCellStyle style = dgvRestore.Rows[index].DefaultCellStyle;
                style.BackColor = back.IsEmpty ? dgvRestore.DefaultCellStyle.BackColor : back;
                style.ForeColor = dgvRestore.DefaultCellStyle.ForeColor;
                style.SelectionBackColor = style.BackColor;
                style.SelectionForeColor = style.ForeColor;
            }
        }

        /// <summary>
        /// 取り消し用の計画を読み込む。読み込めなければログで知らせ、空の一覧を返す。
        /// </summary>
        private List<TransferTask> LoadRestorePlan(string path)
        {
            try
            {
                return TaskFile.Load(path);
            }
            catch (Exception ex)
            {
                WriteLog(Messages.Format(_msg.Profile.LoadFailed, ex.Message));
                return new List<TransferTask>();
            }
        }

        /// <summary>
        /// 「いちばん新しいリリースを取り消す」「すべて確定」は、まだ取り消していない計画があって、実行中でないときだけ押せる。
        /// </summary>
        private void UpdateRestoreButton()
        {
            btnRestore.Enabled = !_runner.IsRunning && _newestTasks.Count > 0;
            btnFinalize.Enabled = !_runner.IsRunning && _pendingPlans.Count > 0;
        }

        /// <summary>
        /// 「いちばん新しいリリースを取り消す」：確認してから、いちばん新しい取り消し用の計画を実行する。
        /// 何度実行しても同じ結果になる（取り消し済みの行は「変更なし」）。取り消しからは、取り消し用の計画は作らない。
        /// 全部取り消せたら履歴を作り直し、本番から外れたファイル（リリースの後に増えた・変わったもの）があれば、残すか消すかを聞く。
        /// 途中で止まったら作り直さず、行のステータス（完了・エラー）で、どこまで進んだかが分かるようにする（もう一度押せば、残りを取り消す）。
        /// </summary>
        private async void btnRestore_Click(object sender, EventArgs e)
        {
            if (_runner.IsRunning || _newestTasks.Count == 0) return;

            string profile;
            string time;
            RestorePlan.SplitName(_newestPlan, out profile, out time);
            // 自分で選ばずに押すボタンなので、何を取り消すか（いつの・どのプロファイルの・どこを戻すか）を確認に出す
            string targets = string.Join("\n", _newestTasks.Select(task => "・" + task.Destination));
            if (MessageBox.Show(Messages.Format(_msg.Ui.RestoreConfirm, time, profile, targets), _msg.Ui.RestoreConfirmTitle,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            // いちばん新しい計画の行は、履歴のいちばん上から並んでいる
            RunResult result = await _runner.RunAsync(_newestTasks, PlanKind.Restore, 1,
                                   (index, status) => dgvRestore.Rows[index].Cells["StatusColumn"].Value = status, new List<RowOutcome>());
            if (result != RunResult.Succeeded) return;
            RefreshRestoreHistory();
            AskLeftFiles();
        }

        /// <summary>
        /// 本番から外れたファイル（取り消しで、リリースの後に増えた・変わったもの）を、残すか消すかを聞いて、そのとおりにする。
        ///   ・残す：決まった場所（LeftFilesDir\取り消した日時）へ、元のパスの形で移す。移したものは、アプリはもう管理しない
        ///   ・消す：元に戻せないことを確認してから消す（「いいえ」なら、また聞く）
        /// 「あとで決める」は置かない（迷ったら「残す」で、何もなくならない）。答える前にアプリが落ちたときは、次に起動したときに聞く。
        /// 終わったら履歴を作り直す（何も残っていない計画は、完了として消える）。
        /// 取り消しが終わった後に聞く（本番を戻している途中では止めない）。
        /// </summary>
        private void AskLeftFiles()
        {
            if (_runner.IsRunning || _leftTasks.Count == 0) return;

            List<LeftFolder> folders;
            var lines = new List<string>(); // 1件に1つ（画面では2行）
            try
            {
                folders = RestorePlan.LeftFoldersOf(_leftTasks, _config);
                foreach (LeftFolder left in folders) lines.AddRange(RestorePlan.LeftFileLinesOf(left.Folder, left.Task, _config, _msg));
            }
            catch (Exception ex)
            {
                WriteLog(Messages.Format(_msg.Profile.LeftFilesError, ex.Message));
                return;
            }
            if (folders.Count == 0) return;

            string destination = RestorePlan.NewLeftFilesDestination(_config, DateTime.Now);
            try
            {
                while (true)
                {
                    LeftFilesChoice choice;
                    using (var dialog = new LeftFilesDialog(_msg, lines, destination))
                    {
                        dialog.ShowDialog(this);
                        choice = dialog.Choice;
                    }

                    if (choice == LeftFilesChoice.Keep)
                    {
                        int moved = RestorePlan.MoveLeftFiles(folders, destination, _msg);
                        WriteLog(Messages.Format(_msg.Profile.LeftFilesKept, moved, destination));
                        break;
                    }
                    if (MessageBox.Show(Messages.Format(_msg.Ui.LeftFilesDeleteConfirm, lines.Count), _msg.Ui.LeftFilesTitle,
                                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    {
                        int deleted = RestorePlan.DeleteLeftFiles(folders);
                        WriteLog(Messages.Format(_msg.Profile.LeftFilesDeleted, deleted));
                        break;
                    }
                    // 「いいえ」なら、残すか消すかを、もう一度聞く
                }
            }
            catch (Exception ex)
            {
                // 途中まで移した・消したものはそのまま。残りは、次に起動したときに聞く（そのときに続きからできる）
                WriteLog(Messages.Format(_msg.Profile.LeftFilesError, ex.Message));
                MessageBox.Show(Messages.Format(_msg.Profile.LeftFilesError, ex.Message), _msg.Ui.LeftFilesTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            RefreshRestoreHistory();
        }

        /// <summary>
        /// 「すべて確定（バックアップを消す）」：まだ取り消していない全部のリリースを「もう取り消さない」と決め、バックアップを消す（容量を空けるため）。
        /// 確認に、件数・消す容量・元に戻せないことを出す（最初は「いいえ」が選ばれている）。
        /// 一部だけ確定することはしない（新しいものだけ確定すると、古い方を取り消したときに、確定した版が戻ってくるため）。
        /// 本番から外れたファイルには触らない（それは取り消しのときに、残すか消すかを聞いている）。
        /// 終わったら、確定した計画を片付ける（失敗で止まっても、済んだ計画は片付ける）。
        /// 全部終わったら履歴を作り直す。途中で止まったら作り直さず、行のステータスを残す（もう一度押せば、残りを確定する）。
        /// </summary>
        private async void btnFinalize_Click(object sender, EventArgs e)
        {
            if (_runner.IsRunning || _pendingPlans.Count == 0) return;

            string dir = _config.GetFullPath(_config.RestorePlansDir);
            // 確定する行（履歴の上から順。同じバックアップは1回だけ）。rowsOf は、その行が履歴の何行目か（ステータスを出すため）
            var restoreTasks = new List<TransferTask>();
            var rowsOf = new List<List<int>>();
            var keys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int historyRow = 0;
            foreach (string name in _pendingPlans)
            {
                foreach (TransferTask task in LoadRestorePlan(Path.Combine(dir, name + ".tsv")))
                {
                    string key = RestorePlan.BackupFolderOf(task, _config);
                    if (!keys.ContainsKey(key))
                    {
                        keys[key] = restoreTasks.Count;
                        restoreTasks.Add(task);
                        rowsOf.Add(new List<int>());
                    }
                    rowsOf[keys[key]].Add(historyRow);
                    historyRow++;
                }
            }

            long backupSize = 0;
            foreach (TransferTask task in restoreTasks) backupSize += RestorePlan.FolderSize(RestorePlan.BackupFolderOf(task, _config));
            if (MessageBox.Show(Messages.Format(_msg.Ui.FinalizeConfirm, _pendingPlans.Count, RestorePlan.FormatSize(backupSize)), _msg.Ui.FinalizeTitle,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            List<TransferTask> finalizeTasks = restoreTasks.Select(task => RestorePlan.FinalizeTaskOf(task)).ToList();
            RunResult result = await _runner.RunAsync(finalizeTasks, PlanKind.Finalize, 1,
                (index, status) =>
                {
                    foreach (int row in rowsOf[index]) dgvRestore.Rows[row].Cells["StatusColumn"].Value = status;
                },
                new List<RowOutcome>());

            // 全部確定できたら、履歴を作り直す（確定した計画は、完了として消える）。
            // 途中で止まったら作り直さず、行のステータスを残す（確定できた計画は、次に履歴を作り直すときに消える）
            if (result == RunResult.Succeeded) RefreshRestoreHistory();
        }

        #endregion

        #region 自動処理（AutoRun。ファイル操作だけ）

        /// <summary>
        /// 自動処理のタイマーを準備する（「自動処理」にチェックが入るまでは動かさない）。
        /// </summary>
        private void InitializeAutoRun()
        {
            _autoRunTimer = new Timer { Interval = _config.AutoRunIntervalMs };
            _autoRunTimer.Tick += AutoRunTimer_Tick;
            WriteLog(_msg.AutoRun.Ready);
        }

        /// <summary>
        /// 「自動処理」のチェックに合わせて、タイマーを動かす・止める。
        /// </summary>
        private void chkAutoRun_CheckedChanged(object sender, EventArgs e)
        {
            if (chkAutoRun.Checked)
            {
                _autoRunTimer.Start();
                WriteLog(Messages.Format(_msg.AutoRun.Start, _config.AutoRunPlanDir, _config.AutoRunIntervalMs));
            }
            else
            {
                _autoRunTimer.Stop();
                WriteLog(_msg.AutoRun.Stop);
            }
        }

        /// <summary>
        /// Plan フォルダの計画ファイル（TSV）を1つずつ実行する。計画ファイルはファイル操作の計画として扱う
        /// （配置・バックアップ・取り消しの行は入力エラーになる。リリースを自動で実行すると、事故のもとになるため）。
        /// 一覧（グリッド）は使わないので、画面で編集中の内容には影響しない。
        /// </summary>
        private async void AutoRunTimer_Tick(object sender, EventArgs e)
        {
            if (_runner.IsRunning) return; // 手動で実行中なら、次の機会に回す

            _autoRunTimer.Stop();
            try
            {
                foreach (string planPath in Directory.GetFiles(_config.GetFullPath(_config.AutoRunPlanDir), "*.tsv"))
                {
                    if (!chkAutoRun.Checked) break;

                    if (IsFileLocked(planPath))
                    {
                        WriteLog(Messages.Format(_msg.AutoRun.SkipLock, Path.GetFileName(planPath)));
                        continue;
                    }

                    WriteLog(Messages.Format(_msg.AutoRun.Detect, Path.GetFileName(planPath)));
                    RunResult result = await RunPlanFileAsync(planPath);
                    // 画面からの実行の最中だった（このファイルは始めていない）なら、次の機会に回す
                    if (result == RunResult.NotStarted) break;

                    // 中止した計画は、最後まで終わっていないので Error へ移す（Plan に残すと、次の機会にまた実行されてしまう）
                    MovePlanFile(planPath, result == RunResult.Succeeded);
                    if (result == RunResult.Stopped)
                    {
                        // 中止が押されたら、ほかの計画ファイルも実行せず、自動処理を止める（チェックを外す）
                        chkAutoRun.Checked = false;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog(Messages.Format(_msg.AutoRun.Error, ex.Message));
            }
            finally
            {
                if (chkAutoRun.Checked) _autoRunTimer.Start();
            }
        }

        /// <summary>
        /// 自動処理：計画ファイル1つを読み込んで、ファイル操作の計画として実行する。読み込めなかったときは Failed。
        /// </summary>
        private async Task<RunResult> RunPlanFileAsync(string planPath)
        {
            List<TransferTask> tasks;
            try
            {
                tasks = TaskFile.Load(planPath);
            }
            catch (Exception ex)
            {
                WriteLog(Messages.Format(_msg.AutoRun.Error, ex.Message));
                return RunResult.Failed;
            }
            // 自動処理は一覧を使わないので、行の状態は画面に出さない
            return await _runner.RunAsync(tasks, PlanKind.FileOperation, 1, null, new List<RowOutcome>());
        }

        /// <summary>
        /// 実行し終えた計画ファイルを、成功なら Done、失敗なら Error フォルダへ移す。
        /// </summary>
        private void MovePlanFile(string planPath, bool succeeded)
        {
            string fileName = Path.GetFileName(planPath);

            if (succeeded && TryMoveFile(planPath, _config.AutoRunDoneDir))
            {
                WriteLog(Messages.Format(_msg.AutoRun.Done, fileName));
                return;
            }
            if (TryMoveFile(planPath, _config.AutoRunErrorDir))
            {
                WriteLog(Messages.Format(_msg.AutoRun.Failed, fileName));
                return;
            }

            // Plan フォルダに残ったままだと同じ計画を何度も実行してしまうため、自動処理を止める
            WriteLog(Messages.Format(_msg.AutoRun.Stopped, fileName));
            chkAutoRun.Checked = false;
        }

        /// <summary>
        /// ファイルを指定フォルダへ移す。同じ名前があれば日時（さらに同じなら連番）を付ける。成功したら true。
        /// </summary>
        private bool TryMoveFile(string filePath, string destDirSetting)
        {
            try
            {
                string destDir = _config.GetFullPath(destDirSetting);
                string name = Path.GetFileNameWithoutExtension(filePath);
                string ext = Path.GetExtension(filePath);
                string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
                string destPath = Path.Combine(destDir, name + ext);
                for (int counter = 0; File.Exists(destPath); counter++)
                {
                    // plan.tsv → plan_日時.tsv → plan_日時_1.tsv → plan_日時_2.tsv …
                    if (counter == 0) destPath = Path.Combine(destDir, $"{name}_{stamp}{ext}");
                    else destPath = Path.Combine(destDir, $"{name}_{stamp}_{counter}{ext}");
                }
                File.Move(filePath, destPath);
                return true;
            }
            catch (Exception ex)
            {
                WriteLog(Messages.Format(_msg.AutoRun.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// ほかのプログラムがファイルを開いている（まだ書き込み中の）かどうか。開けなければ書き込み中とみなす。
        /// </summary>
        private bool IsFileLocked(string filePath)
        {
            try { using (File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.None)) { return false; } }
            catch (IOException) { return true; }
        }

        #endregion
    }
}
