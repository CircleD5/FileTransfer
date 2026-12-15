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
    public partial class MainForm : Form
    {
        /// <summary>ログファイルへの書き込み（log4net）</summary>
        private static readonly ILog Logger = LogManager.GetLogger(typeof(MainForm));

        private readonly AppConfig _config;
        private readonly Messages _msg;   // 画面やログに出す文言（_config.Msg の短縮）
        private readonly PlanRunner _runner;
        private readonly LeftFiles _leftFiles; // 取り消しで本番から外れたファイル
        private readonly AutoRunner _autoRunner; // 自動処理（Plan フォルダの計画ファイルを実行する）
        private Timer _autoRunTimer;

        // 取り消しの履歴（RefreshRestoreHistory で作り直す）
        private List<string> _pendingPlans = new List<string>();                  // まだ取り消していない計画の名前（新しい順）
        private Dictionary<string, List<TransferTask>> _planTasks = new Dictionary<string, List<TransferTask>>(); // その中身
        private List<TransferTask> _leftTasks = new List<TransferTask>();         // 本番から外れたファイルの扱いを決めていない計画の行（履歴には出さない）

        /// <summary>次に取り消す計画の名前（なければ ""）</summary>
        private string NewestPlan => _pendingPlans.Count > 0 ? _pendingPlans[0] : "";
        /// <summary>次に取り消す計画の行（なければ空）</summary>
        private List<TransferTask> NewestTasks => _pendingPlans.Count > 0 ? _planTasks[_pendingPlans[0]] : new List<TransferTask>();

        /// <summary>
        /// 画面を作る。実行役と2つのタブの一覧を準備し、自動処理・古いログの整理・取り消し用の計画の一覧を用意して、
        /// DefaultProfile が設定されていれば「ファイル操作」タブに読み込む。
        /// </summary>
        public MainForm(AppConfig config)
        {
            InitializeComponent();

            _config = config;
            _msg = config.Msg;
            var fileSystem = new FileSystem();
            _runner = new PlanRunner(_config, new FileTransferEngine(WriteLog, _config, fileSystem), WriteLog);
            _leftFiles = new LeftFiles(_config, fileSystem);
            _autoRunner = new AutoRunner(_config, _runner, fileSystem, WriteLog);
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
            editorRelease.BeforeRun = SaveRestorePlanBeforeRun;
            editorRelease.Executed += OnReleaseExecuted;
            tabMain.SelectedIndexChanged += editor_StateChanged;
            btnRestore.Click += btnRestore_Click;
            btnFinalize.Click += btnFinalize_Click;
            // 前回、本番から外れたファイルの扱いを決める前にアプリが落ちていたら、画面が出たところで聞く
            Shown += (sender, e) => AskLeftFiles();
            FormClosing += MainForm_FormClosing;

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
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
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
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>どちらかのタブに未保存の変更がある</item>
        /// <item>まだ確定していないリリース（取り消しの履歴の「次に取り消す」「取り消し待ち」）がある</item>
        /// </list>
        /// <para>【理由】確定し忘れて、バックアップが容量を使い続けないように知らせる。作業を途中でやめることもあるので、閉じるのは止めない
        /// （閉じてもバックアップと履歴は残り、次に起動したときに、取り消すことも確定することもできる）。</para>
        /// </remarks>
        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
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

        /// <summary>今の実行の前に作った取り消し用の計画のパスと行（作らなかったら null）。実行が終わったときに、使わなかったかを見る</summary>
        private string _newPlanPath;
        private List<TransferTask> _newPlanTasks;

        /// <summary>
        /// リリースを実行する前に、これから実行する行から取り消し用の計画を作る（RestorePlansDir\プロファイル名_日時.tsv。上書きしない）。
        /// 保存できなかったら、本番に触る前に止める（false を返す）。
        /// </summary>
        /// <remarks>
        /// <para>先に作るのは、どこで落ちても取り消せるようにするため（design.md 2-1 の K4「先に記録する」。入れる行は RestorePlan.CreateBeforeRun）。</para>
        /// <para>一覧から・個別実行のどちらでも作る。実行した後でプロファイルを編集しても、実行した内容を戻せる。</para>
        /// </remarks>
        /// <param name="baseName">取り消し用の計画の名前の元（プロファイル名）</param>
        private bool SaveRestorePlanBeforeRun(string baseName, IList<TransferTask> tasks)
        {
            _newPlanPath = null;
            _newPlanTasks = RestorePlan.CreateBeforeRun(tasks, _config, Directory.Exists);
            if (_newPlanTasks == null) return true; // 新しくバックアップを作る行がない（もう一度実行しただけ、など）

            string restorePlansDir = _config.GetFullPath(_config.RestorePlansDir);
            string restorePath;
            try
            {
                IEnumerable<string> existing = Directory.GetFiles(restorePlansDir, "*.tsv").Select(Path.GetFileNameWithoutExtension);
                restorePath = RestorePlan.PathForNewPlan(restorePlansDir, baseName, DateTime.Now, existing);
                TaskFile.Save(restorePath, _newPlanTasks);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                string message = Messages.Format(_msg.Profile.RestorePlanSaveError, ex.Message);
                WriteLog(message);
                MessageBox.Show(message, _msg.Profile.SaveErrorTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            _newPlanPath = restorePath;
            WriteLog(Messages.Format(_msg.Profile.RestorePlanSaved, Path.GetFileName(restorePath)));
            return true;
        }

        /// <summary>
        /// リリースの実行が終わったら、先に作った計画が使われなかった（バックアップを1つも作らなかった）なら消し、取り消しの履歴を作り直す。
        /// </summary>
        /// <remarks>消せなくても、履歴を作り直すときに「完了した計画」として消える（何も指していないため）。</remarks>
        private void OnReleaseExecuted()
        {
            if (_newPlanPath != null && !RestorePlan.HasAnythingToUndo(_newPlanTasks, _config, Directory.Exists))
            {
                try
                {
                    File.Delete(_newPlanPath);
                    WriteLog(Messages.Format(_msg.Profile.RestorePlanUnused, Path.GetFileNameWithoutExtension(_newPlanPath)));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    WriteLog(Messages.Format(_msg.Profile.RestorePlanMoveError, ex.Message));
                }
            }
            _newPlanPath = null;
            _newPlanTasks = null;
            RefreshRestoreHistory();
        }

        /// <summary>
        /// 取り消しの履歴を作り直す（新しいものが上）。完了した計画は、ここで消す。
        /// </summary>
        /// <remarks>
        /// <para>履歴に出すのは、まだ取り消していない計画だけ。いちばん上の計画の行は「次に取り消す」（色付き）、それより古いものは「取り消し待ち」。</para>
        /// <para>「取り消す」で実行するのは、いつもいちばん上の計画だけ（Ctrl+Z と同じく、新しいものから順に取り消す）。</para>
        /// <para>分け方は RestorePlan.Classify。何をいつしたかはログに残っているので、完了した計画のファイルは残さない。</para>
        /// </remarks>
        private void RefreshRestoreHistory()
        {
            PlanSet plans = RestorePlan.Classify(_config.GetFullPath(_config.RestorePlansDir), _config, _leftFiles, Directory.Exists);
            foreach (string error in plans.Errors) WriteLog(Messages.Format(_msg.Profile.RestorePlanLoadFailed, error));
            foreach (string path in plans.Completed) DeleteCompletedPlan(path);
            _leftFiles.DeleteEmptyReleaseFolders(plans.CompletedTasks);

            _pendingPlans = plans.Pending;
            _planTasks = plans.Tasks;
            _leftTasks = plans.LeftTasks;
            dgvRestore.Rows.Clear();
            for (int i = 0; i < _pendingPlans.Count; i++)
            {
                bool isNewest = i == 0;
                AddHistoryRows(_pendingPlans[i], _planTasks[_pendingPlans[i]], isNewest ? _msg.Status.UndoNext : _msg.Status.UndoWaiting, isNewest ? Color.LightYellow : Color.Empty);
            }
            dgvRestore.ClearSelection();
            UpdateRestoreButton();
        }

        /// <summary>
        /// 完了した計画を消す。消せなければログで知らせる（次に履歴を作り直すときに、また消してみる）。
        /// </summary>
        private void DeleteCompletedPlan(string planPath)
        {
            try
            {
                File.Delete(planPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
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
        /// 「いちばん新しいリリースを取り消す」「すべて確定」は、まだ取り消していない計画があって、実行中でないときだけ押せる。
        /// </summary>
        private void UpdateRestoreButton()
        {
            btnRestore.Enabled = !_runner.IsRunning && NewestTasks.Count > 0;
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
            if (_runner.IsRunning || NewestTasks.Count == 0) return;

            string profile;
            string time;
            RestorePlan.SplitName(NewestPlan, out profile, out time);
            // 自分で選ばずに押すボタンなので、何を取り消すか（いつの・どのプロファイルの・どこを戻すか）を確認に出す
            string targets = string.Join("\n", NewestTasks.Select(task => "・" + task.Destination));
            if (MessageBox.Show(Messages.Format(_msg.Ui.RestoreConfirm, time, profile, targets), _msg.Ui.RestoreConfirmTitle,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            // いちばん新しい計画の行は、履歴のいちばん上から並んでいる
            RunResult result = await _runner.RunAsync(NewestTasks, PlanKind.Restore, 1,
                                   (index, status) => dgvRestore.Rows[index].Cells["StatusColumn"].Value = status, new List<RowOutcome>());
            if (result != RunResult.Succeeded) return;
            RefreshRestoreHistory();
            AskLeftFiles();
        }

        /// <summary>
        /// 本番から外れたファイル（取り消しで、リリースの後に増えた・変わったもの）を、残すか消すかを聞いて、そのとおりにする。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>残す：LeftFilesDir\取り消した日時 へ移す（LeftFiles.Keep）。移したものは、アプリはもう管理しない</item>
        /// <item>消す：元に戻せないことを確認してから消す。「いいえ」なら、また聞く</item>
        /// </list>
        /// <para>取り消しが全部終わった後と、起動したとき（答える前にアプリが落ちていた）に呼ぶ。本番を戻している途中では止めない。</para>
        /// <para>「あとで決める」は置かない。迷ったら「残す」で、何もなくならないため。</para>
        /// <para>ファイルの読み書きで失敗したら、知らせて終わる（移していない・消していないものは置き場所に残り、次に起動したときにまた聞く）。</para>
        /// </remarks>
        private void AskLeftFiles()
        {
            if (_runner.IsRunning || _leftTasks.Count == 0) return;

            try
            {
                List<LeftFolder> folders = _leftFiles.Find(_leftTasks);
                if (folders.Count == 0) return;
                var lines = new List<string>(); // 1件に1つ（画面では2行）
                foreach (LeftFolder left in folders) lines.AddRange(_leftFiles.Describe(left, _msg));
                string destination = _leftFiles.NewDestination(DateTime.Now);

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
                        int moved = _leftFiles.Keep(folders, destination, _msg);
                        WriteLog(Messages.Format(_msg.Profile.LeftFilesKept, moved, destination));
                        break;
                    }
                    if (MessageBox.Show(Messages.Format(_msg.Ui.LeftFilesDeleteConfirm, lines.Count), _msg.Ui.LeftFilesTitle,
                                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    {
                        int deleted = _leftFiles.Delete(folders);
                        WriteLog(Messages.Format(_msg.Profile.LeftFilesDeleted, deleted));
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // PathTooLongException も IOException の仲間
                WriteLog(Messages.Format(_msg.Profile.LeftFilesError, ex.Message));
                MessageBox.Show(Messages.Format(_msg.Profile.LeftFilesError, ex.Message), _msg.Ui.LeftFilesTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            RefreshRestoreHistory();
        }

        /// <summary>
        /// 「すべて確定（バックアップを消す）」：まだ取り消していない全部のリリースを「もう取り消さない」と決め、バックアップを消す。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>確認に、件数・消す容量・元に戻せないことを出す（最初は「いいえ」が選ばれている）</item>
        /// <item>本番から外れたファイルには触らない（取り消しのときに、残すか消すかを聞いている）</item>
        /// <item>全部終わったら履歴を作り直す（確定した計画は完了として消える）。途中で止まったら作り直さず、行のステータスを残す
        /// （もう一度押せば、残りを確定する。確定できた計画は、次に履歴を作り直すときに消える）</item>
        /// </list>
        /// <para>【理由】一部だけ確定することはしない。新しいものだけ確定すると、古い方を取り消したときに、確定した版が戻ってくるため。</para>
        /// </remarks>
        private async void btnFinalize_Click(object sender, EventArgs e)
        {
            if (_runner.IsRunning || _pendingPlans.Count == 0) return;

            // 確定する行（履歴の上から順。同じバックアップは1回だけ）。rowsOf は、その行が履歴の何行目か（ステータスを出すため）
            var restoreTasks = new List<TransferTask>();
            var rowsOf = new List<List<int>>();
            var keys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int historyRow = 0;
            foreach (string name in _pendingPlans)
            {
                foreach (TransferTask task in _planTasks[name])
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
        /// タイマーが来たら、Plan フォルダの計画ファイルを実行する（AutoRunner）。止めるべきなら、チェックを外す。
        /// </summary>
        /// <remarks>
        /// 想定外の例外（プログラムの誤り）でも、チェックを外して止まったことを画面に出す（finally）。
        /// 例外そのものは、Program.cs の全体の受け皿がログに残す。
        /// </remarks>
        private async void AutoRunTimer_Tick(object sender, EventArgs e)
        {
            _autoRunTimer.Stop();
            bool keepOn = false;
            try
            {
                keepOn = await _autoRunner.RunPendingAsync(() => chkAutoRun.Checked);
            }
            finally
            {
                if (!keepOn) chkAutoRun.Checked = false;
                if (chkAutoRun.Checked) _autoRunTimer.Start();
            }
        }

        #endregion
    }
}
