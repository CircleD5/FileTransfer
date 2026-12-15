using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FileTransfer2
{
    /// <summary>
    /// 計画を編集して実行する部品（ボタン・プロファイルの選択・一覧）。「ファイル操作」と「リリース」のタブで1つずつ使う。
    /// 計画の種類（PlanKind）ごとに、選べる処理種別とプロファイルの置き場所が決まる。
    /// ほかの種類のプロファイルは一覧に出ないので、ファイル操作とリリースが1つの計画に混ざることはない。
    /// 実行は、アプリに1つの実行役（PlanRunner）に頼む（ほかのタブや自動処理と同時には動かない）。
    /// </summary>
    public partial class PlanEditor : UserControl
    {
        private PlanKind _kind;
        private AppConfig _config;
        private Messages _msg;
        private PlanRunner _runner;
        private Action<string> _log;
        private string _profilesDir;

        private bool _isDirty = false;     // 未保存の変更があるか
        private bool _isLoading = false;   // 一覧を読み込み中か（読み込みによる変更は「未保存」にしない）
        private bool _isFillingAuto = false; // 配置の行のバックアップ先（自動）を書き入れている最中か（「未保存」にしない）
        private string _currentProfile = ""; // 開いているプロファイル名（"" は未選択）
        private bool _isSelectingByCode = false; // プログラムがコンボの選択を変えている最中か（そのときは読み込まない）
        private string _pendingProfile = null;   // 未保存の確認の帯で「破棄して読み込む」を押したときに読み込むプロファイル

        // 処理種別のプルダウンの表示名（この計画の種類で使えるものだけ）
        private Dictionary<TransferAction, string> _actionNames;

        /// <summary>未保存の変更があるか</summary>
        public bool IsDirty => _isDirty;

        /// <summary>開いているプロファイル名（"" は未選択）</summary>
        public string CurrentProfile => _currentProfile;

        /// <summary>未保存の状態や、開いているプロファイルが変わったとき（画面のタイトルを変えるため）</summary>
        public event EventHandler StateChanged;

        /// <summary>
        /// 実行する前に呼ぶ（null なら呼ばない）。引数は、記録に使う名前（プロファイル名）と、これから実行する計画。
        /// false を返したら実行しない。リリースのタブでは、ここで取り消し用の計画を先に作る（作れなければ実行しない）。
        /// </summary>
        public Func<string, IList<TransferTask>, bool> BeforeRun { get; set; }

        /// <summary>
        /// 実行が終わったとき（失敗・中止で止まった場合も）。リリースのタブでは、取り消しの履歴を作り直す。
        /// </summary>
        public event Action Executed;

        /// <summary>
        /// 部品を作る（中身は Setup で準備する。Visual Studio の画面デザイナーが引数なしで作るため）。
        /// </summary>
        public PlanEditor()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 計画の種類・設定・実行役を受け取り、文言・一覧の列・イベントを準備して、プロファイルの一覧を作る。
        /// </summary>
        /// <param name="profilesDir">この種類のプロファイルの置き場所（絶対パス）</param>
        /// <param name="log">ログの出力先</param>
        public void Setup(PlanKind kind, AppConfig config, PlanRunner runner, string profilesDir, Action<string> log)
        {
            _kind = kind;
            _config = config;
            _msg = config.Msg;
            _runner = runner;
            _profilesDir = profilesDir;
            _log = log;

            btnExecuteAll.Text = _msg.Ui.BtnExecuteAll;
            btnSave.Text = _msg.Ui.BtnSave;
            btnSaveAs.Text = _msg.Ui.BtnSaveAs;
            btnDiscardAndLoad.Text = _msg.Ui.BtnDiscardAndLoad;
            btnCancelLoad.Text = _msg.Ui.BtnCancelLoad;
            _actionNames = TransferTask.ActionsFor(kind).ToDictionary(a => a, a => _msg.Actions[a]);
            SetupDataGridView();

            btnExecuteAll.Click += btnExecuteAll_Click;
            btnSave.Click += btnSave_Click;
            btnSaveAs.Click += btnSaveAs_Click;
            cmbProfiles.SelectedIndexChanged += cmbProfiles_SelectedIndexChanged;
            cmbProfiles.MouseWheel += cmbProfiles_MouseWheel;
            btnDiscardAndLoad.Click += btnDiscardAndLoad_Click;
            btnCancelLoad.Click += btnCancelLoad_Click;

            dgvTasks.CellContentClick += dgvTasks_CellContentClick;
            dgvTasks.DefaultValuesNeeded += dgvTasks_DefaultValuesNeeded;
            dgvTasks.CurrentCellDirtyStateChanged += dgvTasks_CurrentCellDirtyStateChanged;
            dgvTasks.CellValueChanged += dgvTasks_CellValueChanged;
            dgvTasks.RowsRemoved += dgvTasks_RowsRemoved;
            dgvTasks.DataError += dgvTasks_DataError;

            _runner.RunningChanged += runner_RunningChanged;

            RefreshProfileList();
            SetDirty(false);
        }

        #region 画面の準備

        /// <summary>
        /// 一覧（DataGridView）の列を作る。列の見出しは messages.json から取る。
        /// </summary>
        /// <remarks>
        /// <para>【リリースのタブ】モード（処理種別ごとに1つしかない）と日付付与（使えない）の列は出さず、列を役割の名前にして、バックアップ先の列を足す。</para>
        /// <list type="bullet">
        /// <item>配置：新しい版（SourceColumn）→ 対象＝本番のフォルダ（DestColumn）。バックアップ先（BackupColumn）は自動（BackupDir\リリース番号）で、表示するだけ</item>
        /// <item>バックアップ：対象 → バックアップ先。新しい版は使わない</item>
        /// </list>
        /// <para>【理由】1つの列に1つの意味だけを持たせるため。保存するファイル（TSV）の形は変えず、画面と TransferTask の間で付け替える（ReadTask・LoadRows）。</para>
        /// </remarks>
        private void SetupDataGridView()
        {
            dgvTasks.AutoGenerateColumns = false;
            dgvTasks.Columns.Clear();

            var colAction = new DataGridViewComboBoxColumn { Name = "ActionColumn", HeaderText = _msg.Column.Action, Width = 80 };
            colAction.DataSource = new BindingSource(_actionNames, null);
            colAction.DisplayMember = "Value"; colAction.ValueMember = "Key";
            dgvTasks.Columns.Add(colAction);

            bool isFileOperation = _kind == PlanKind.FileOperation;
            string sourceHeader = _msg.Column.Source;
            string destHeader = _msg.Column.Dest;
            if (!isFileOperation)
            {
                sourceHeader = _msg.Column.NewVersion;
                destHeader = _msg.Column.Target;
            }
            int pathWidth = isFileOperation ? 250 : 220;
            dgvTasks.Columns.Add(new DataGridViewTextBoxColumn { Name = "SourceColumn", HeaderText = sourceHeader, Width = pathWidth });
            dgvTasks.Columns.Add(NewButtonColumn("SourceBrowseColumn", _msg.Column.Browse, "…", 40));
            dgvTasks.Columns.Add(new DataGridViewTextBoxColumn { Name = "DestColumn", HeaderText = destHeader, Width = pathWidth });
            dgvTasks.Columns.Add(NewButtonColumn("DestBrowseColumn", _msg.Column.Browse, "…", 40));
            var colBackup = new DataGridViewTextBoxColumn { Name = "BackupColumn", HeaderText = _msg.Column.BackupLocation, Width = pathWidth, Visible = !isFileOperation };
            dgvTasks.Columns.Add(colBackup);
            var colBackupBrowse = NewButtonColumn("BackupBrowseColumn", _msg.Column.Browse, "…", 40);
            colBackupBrowse.Visible = !isFileOperation;
            dgvTasks.Columns.Add(colBackupBrowse);

            var colMode = new DataGridViewComboBoxColumn { Name = "ModeColumn", HeaderText = _msg.Column.Mode, Width = 150, Visible = isFileOperation };
            colMode.DisplayMember = "Value"; colMode.ValueMember = "Key";
            dgvTasks.Columns.Add(colMode);

            dgvTasks.Columns.Add(new DataGridViewCheckBoxColumn { Name = "DateColumn", HeaderText = _msg.Column.Date, Width = 70, Visible = isFileOperation });
            dgvTasks.Columns.Add(new DataGridViewTextBoxColumn { Name = "StatusColumn", HeaderText = _msg.Column.Status, Width = 100, ReadOnly = true });

            dgvTasks.Columns.Add(NewButtonColumn("UpColumn", _msg.Column.Up, "▲", 30));
            dgvTasks.Columns.Add(NewButtonColumn("DownColumn", _msg.Column.Down, "▼", 30));
            dgvTasks.Columns.Add(NewButtonColumn("ExecColumn", _msg.Column.Exec, "▶", 60));
            dgvTasks.Columns.Add(NewButtonColumn("DelColumn", _msg.Column.Delete, "×", 40));
        }

        /// <summary>
        /// ボタンの列を1つ作る（…・▲・▼・▶・× の列）。
        /// </summary>
        private DataGridViewButtonColumn NewButtonColumn(string name, string headerText, string buttonText, int width)
        {
            return new DataGridViewButtonColumn { Name = name, HeaderText = headerText, Text = buttonText, UseColumnTextForButtonValue = true, Width = width };
        }

        #endregion

        #region 一覧（グリッド）の操作

        /// <summary>
        /// 一覧の新規入力用の行に入力し始めたとき、初期値を入れる。
        /// </summary>
        private void dgvTasks_DefaultValuesNeeded(object sender, DataGridViewRowEventArgs e)
        {
            SetDefaultValues(e.Row);
        }

        /// <summary>
        /// 行に初期値（処理種別はこの計画の種類の最初のもの、日付付与なし、ステータスは待機中）を入れる。
        /// </summary>
        private void SetDefaultValues(DataGridViewRow row)
        {
            TransferAction first = TransferTask.ActionsFor(_kind)[0];
            row.Cells["ActionColumn"].Value = first;
            row.Cells["DateColumn"].Value = false;
            row.Cells["StatusColumn"].Value = _msg.Status.Wait;
            UpdateRowState(row, first);
        }

        /// <summary>
        /// セルを編集している途中に呼ばれる。プルダウンだけは、選んだ時点で値を確定させる。
        /// </summary>
        private void dgvTasks_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            // プルダウンは選んだ時点で確定させる（確定しないと CellValueChanged が来ない）
            if (dgvTasks.IsCurrentCellDirty && dgvTasks.CurrentCell is DataGridViewComboBoxCell)
                dgvTasks.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }

        /// <summary>
        /// セルの値が変わったとき：処理種別なら行の状態（モードの選択肢・入力できるセル）を切り替え、
        /// ステータス以外の変更なら「未保存」にする。
        /// </summary>
        private void dgvTasks_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;

            string colName = dgvTasks.Columns[e.ColumnIndex].Name;

            // 処理種別が変更された場合は、転送先やモードのUI状態を更新
            if (colName == "ActionColumn" && dgvTasks.Rows[e.RowIndex].Cells["ActionColumn"].Value is TransferAction action)
            {
                UpdateRowState(dgvTasks.Rows[e.RowIndex], action);
            }
            // 配置の新しい版が変わったら、自動のバックアップ先も変わる
            if (colName == "SourceColumn") FillAutoBackup(dgvTasks.Rows[e.RowIndex]);

            // ステータス列はプログラムが書き換えるだけなので「未保存」にしない。自動のバックアップ先も同じ
            if (!_isLoading && !_isFillingAuto && colName != "StatusColumn")
            {
                SetDirty(true);
            }
        }

        /// <summary>
        /// 行が消されたら「未保存」にする（プロファイルの読み込みで消したときを除く）。
        /// </summary>
        private void dgvTasks_RowsRemoved(object sender, DataGridViewRowsRemovedEventArgs e)
        {
            if (!_isLoading) SetDirty(true);
        }

        /// <summary>
        /// 処理種別に合わせて、モードの選択肢・入力できるセル・セルの説明（マウスを置くと出る）を切り替える。
        /// </summary>
        private void UpdateRowState(DataGridViewRow row, TransferAction action)
        {
            var modeCell = (DataGridViewComboBoxCell)row.Cells["ModeColumn"];
            var modeNames = TransferTask.ModesFor(action).ToDictionary(m => m, m => _msg.Modes[m]);
            modeCell.DataSource = new BindingSource(modeNames, null);
            if (!(modeCell.Value is TransferMode mode) || !modeNames.ContainsKey(mode))
                modeCell.Value = modeNames.Keys.First();

            // 使わないセルは入力できないようにして灰色にする（値も消す）
            bool usesDest = action != TransferAction.Delete;
            bool usesDate = action == TransferAction.Copy || action == TransferAction.Move;
            SetCellEnabled(row.Cells["DestColumn"], usesDest, "");
            SetCellEnabled(row.Cells["DateColumn"], usesDate, false);
            SetCellEnabled(modeCell, modeNames.Count > 1, null); // 選択肢が1つしかなければ選ぶ必要がない

            if (_kind == PlanKind.Release)
            {
                UpdateReleaseRowState(row, action);
                return;
            }

            // 処理種別によって転送元・転送先の意味が変わる（例：移動の転送先は「移動先」）ので、説明を出す
            // （処理種別が Unknown のときは説明がないので、空にする）
            if (_msg.SourceHints.ContainsKey(action))
            {
                row.Cells["SourceColumn"].ToolTipText = _msg.SourceHints[action];
                row.Cells["DestColumn"].ToolTipText = _msg.DestHints[action];
            }
            else
            {
                row.Cells["SourceColumn"].ToolTipText = "";
                row.Cells["DestColumn"].ToolTipText = "";
            }
        }

        /// <summary>
        /// リリースの行：処理種別に合わせて、使う列（新しい版・バックアップ先）と説明を切り替える。対象の列は、どちらでも使う。
        ///   配置：新しい版を入力。バックアップ先は自動（灰色で表示だけ）
        ///   バックアップ：新しい版は使わない（灰色）。バックアップ先を入力
        /// 処理種別を変えたら、使わなくなった列と、自動だったバックアップ先は空にする（前の処理種別の値が残って紛れないように）。
        /// </summary>
        private void UpdateReleaseRowState(DataGridViewRow row, TransferAction action)
        {
            bool isDeploy = action == TransferAction.Deploy;
            DataGridViewCell backupCell = row.Cells["BackupColumn"];
            if (!_isLoading && backupCell.ReadOnly) ClearAutoBackup(row); // 配置から変えた：自動の値を消す

            SetCellEnabled(row.Cells["SourceColumn"], isDeploy, "");
            SetCellEnabled(backupCell, !isDeploy, null);
            FillAutoBackup(row);

            row.Cells["SourceColumn"].ToolTipText = isDeploy ? _msg.SourceHints[TransferAction.Deploy] : "";
            row.Cells["DestColumn"].ToolTipText = isDeploy ? _msg.DestHints[TransferAction.Deploy] : _msg.SourceHints[TransferAction.Backup];
            backupCell.ToolTipText = isDeploy ? _msg.Ui.DeployBackupAuto : _msg.DestHints[TransferAction.Backup];
        }

        /// <summary>
        /// 配置の行なら、バックアップ先の列に、自動で決まる場所（BackupDir\リリース番号）を表示する。
        /// 新しい版からリリース番号が取れなければ空にする（実行すると入力エラーで知らせる）。表示するだけで、保存はしない。
        /// </summary>
        private void FillAutoBackup(DataGridViewRow row)
        {
            if (_kind != PlanKind.Release) return;
            if (!(row.Cells["ActionColumn"].Value is TransferAction action) || action != TransferAction.Deploy) return;

            string backup = "";
            object source = row.Cells["SourceColumn"].Value;
            if (source != null && !string.IsNullOrWhiteSpace(source.ToString()))
            {
                try
                {
                    string releaseId = FileTransferEngine.ReleaseIdOf(FileTransferEngine.ToFullPath(source.ToString(), _config));
                    if (!string.IsNullOrEmpty(releaseId)) backup = FileTransferEngine.DeployBackupRoot(_config, releaseId);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                {
                    // パスとして読めない（使えない文字があるなど）：空のままにする。実行すると入力エラーで知らせる
                }
            }
            SetAutoBackup(row, backup);
        }

        /// <summary>
        /// 自動のバックアップ先を空にする（配置から別の処理種別に変えたとき）。
        /// </summary>
        private void ClearAutoBackup(DataGridViewRow row)
        {
            SetAutoBackup(row, "");
        }

        /// <summary>
        /// バックアップ先の列に、自動の値を書く（「未保存」にはしない）。
        /// </summary>
        private void SetAutoBackup(DataGridViewRow row, string value)
        {
            _isFillingAuto = true;
            try
            {
                row.Cells["BackupColumn"].Value = value;
            }
            finally
            {
                _isFillingAuto = false;
            }
        }

        /// <summary>
        /// セルを入力できる状態・できない状態（灰色）にする。できない状態にするとき、clearValue が null でなければ値をそれにする。
        /// </summary>
        private static void SetCellEnabled(DataGridViewCell cell, bool enabled, object clearValue)
        {
            if (!enabled && clearValue != null) cell.Value = clearValue;
            cell.ReadOnly = !enabled;
            cell.Style.BackColor = enabled ? Color.White : Color.LightGray;

            // プルダウンは、背景色を変えても▼付きのボタンとして描かれ、選べるように見えてしまう。
            // 入力できないときは▼を消して、普通の文字として表示する
            if (cell is DataGridViewComboBoxCell combo)
            {
                combo.DisplayStyle = enabled
                    ? DataGridViewComboBoxDisplayStyle.DropDownButton
                    : DataGridViewComboBoxDisplayStyle.Nothing;
            }
        }

        // 一覧にない値（TSV の不正な値や、ほかの種類の計画の処理種別）は空欄で表示し、実行時に入力エラーとして止める
        private void dgvTasks_DataError(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; }

        /// <summary>
        /// 一覧の中のボタン（…・▲・▼・▶・×）が押されたときの処理。
        /// </summary>
        private async void dgvTasks_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            string colName = dgvTasks.Columns[e.ColumnIndex].Name;

            // 参照ボタンは、まだ何も入力していない新しい行でも使えるようにする
            if (colName == "SourceBrowseColumn") { BrowseFolder(e.RowIndex, "SourceColumn"); return; }
            if (colName == "DestBrowseColumn") { BrowseFolder(e.RowIndex, "DestColumn"); return; }
            if (colName == "BackupBrowseColumn") { BrowseFolder(e.RowIndex, "BackupColumn"); return; }

            if (dgvTasks.Rows[e.RowIndex].IsNewRow) return;

            if (colName == "DelColumn")
            {
                dgvTasks.Rows.RemoveAt(e.RowIndex);
                SetDirty(true);
            }
            else if (colName == "UpColumn" || colName == "DownColumn")
            {
                dgvTasks.EndEdit();
                if (colName == "UpColumn") MoveRow(e.RowIndex, -1); // ▲：1つ上へ
                else MoveRow(e.RowIndex, 1);                         // ▼：1つ下へ
                SetDirty(true);
            }
            else if (colName == "ExecColumn")
            {
                await ExecuteRowAsync(dgvTasks.Rows[e.RowIndex]);
            }
        }

        /// <summary>
        /// 「…」ボタン：フォルダを選ぶ画面を開き、選んだフォルダをセルに入れる。
        /// 新規入力用の行なら、行を足してから入れる。削除の行の転送先のように入力できないセルでは何もしない。
        /// </summary>
        private void BrowseFolder(int rowIndex, string targetColumn)
        {
            DataGridViewRow row = dgvTasks.Rows[rowIndex];
            if (row.Cells[targetColumn].ReadOnly) return; // 削除の行の転送先など

            using (var dialog = new FolderBrowserDialog { Description = _msg.Ui.FolderDialogDesc })
            {
                // 今セルに入っているフォルダがあれば、選ぶ画面をそこから開く（空のセルなら何もしない）
                object value = row.Cells[targetColumn].Value;
                if (value != null)
                {
                    string current = value.ToString().Trim('"');
                    if (Directory.Exists(current)) dialog.SelectedPath = current;
                }

                if (dialog.ShowDialog() != DialogResult.OK) return;

                if (row.IsNewRow)
                {
                    row = dgvTasks.Rows[dgvTasks.Rows.Add()];
                    SetDefaultValues(row);
                }
                row.Cells[targetColumn].Value = dialog.SelectedPath;
            }
        }

        /// <summary>
        /// 行を1つ上（direction が -1）または下（+1）へ動かす。端の行や、新規入力用の行とは入れ替えない。
        /// </summary>
        private void MoveRow(int rowIndex, int direction)
        {
            int targetIndex = rowIndex + direction;
            int lastIndex = dgvTasks.Rows.Count - 2; // 一番下は新規入力用の行なので除く
            if (targetIndex < 0 || targetIndex > lastIndex) return;

            DataGridViewRow row = dgvTasks.Rows[rowIndex];
            dgvTasks.Rows.RemoveAt(rowIndex);
            dgvTasks.Rows.Insert(targetIndex, row);
            dgvTasks.ClearSelection();
            dgvTasks.CurrentCell = dgvTasks.Rows[targetIndex].Cells[0];
            dgvTasks.Rows[targetIndex].Selected = true;
        }

        /// <summary>
        /// 編集中のセルの値を確定させる（保存や実行の前に呼ぶ）。
        /// </summary>
        private void CommitGridEdit()
        {
            if (dgvTasks.IsCurrentCellDirty) dgvTasks.CommitEdit(DataGridViewDataErrorContexts.Commit);
            dgvTasks.EndEdit();
        }

        /// <summary>
        /// 一覧の1行を TransferTask にする。
        /// </summary>
        private TransferTask ReadTask(DataGridViewRow row)
        {
            var task = new TransferTask();

            // 一覧にない値（TSV の不正な値など）は Unknown として扱う（実行すると入力エラーになる）
            object action = row.Cells["ActionColumn"].Value;
            if (action is TransferAction) task.Action = (TransferAction)action;
            else task.Action = TransferAction.Unknown;

            object mode = row.Cells["ModeColumn"].Value;
            if (mode is TransferMode) task.Mode = (TransferMode)mode;
            else task.Mode = TransferMode.Unknown;

            // 空のセル（値が null）は "" として扱う
            object source = row.Cells["SourceColumn"].Value;
            if (source != null) task.Source = source.ToString();
            else task.Source = "";

            object dest = row.Cells["DestColumn"].Value;
            if (dest != null) task.Destination = dest.ToString();
            else task.Destination = "";

            // 日付付与のセルが空なら「付けない」
            object addDate = row.Cells["DateColumn"].Value;
            if (addDate != null) task.AddDate = Convert.ToBoolean(addDate);
            else task.AddDate = false;

            // リリースのバックアップの行：対象 → 転送元、バックアップ先 → 転送先（SetupDataGridView の説明を参照）
            if (_kind == PlanKind.Release && task.Action == TransferAction.Backup)
            {
                task.Source = task.Destination;
                object backup = row.Cells["BackupColumn"].Value;
                if (backup != null) task.Destination = backup.ToString();
                else task.Destination = "";
            }

            return task;
        }

        /// <summary>
        /// 一覧の行のうち、一番下の新規入力用の行を除いたものを返す。
        /// </summary>
        private List<DataGridViewRow> GetTaskRows()
        {
            return dgvTasks.Rows.Cast<DataGridViewRow>().Where(row => !row.IsNewRow).ToList();
        }

        /// <summary>
        /// TransferTask の一覧を、画面の一覧に入れ直す。読み込みによる変更は「未保存」にしない。
        /// </summary>
        private void LoadRows(List<TransferTask> tasks)
        {
            _isLoading = true;
            try
            {
                dgvTasks.Rows.Clear();
                foreach (TransferTask task in tasks)
                {
                    DataGridViewRow row = dgvTasks.Rows[dgvTasks.Rows.Add()];
                    row.Cells["ActionColumn"].Value = task.Action;
                    if (_kind == PlanKind.Release && task.Action == TransferAction.Backup)
                    {
                        // リリースのバックアップの行：転送元 → 対象、転送先 → バックアップ先（ReadTask の逆）
                        row.Cells["DestColumn"].Value = task.Source;
                        row.Cells["BackupColumn"].Value = task.Destination;
                    }
                    else
                    {
                        row.Cells["SourceColumn"].Value = task.Source;
                        row.Cells["DestColumn"].Value = task.Destination;
                    }
                    UpdateRowState(row, task.Action);
                    row.Cells["ModeColumn"].Value = task.Mode;
                    row.Cells["DateColumn"].Value = task.AddDate;
                    row.Cells["StatusColumn"].Value = _msg.Status.Wait;
                }
            }
            finally
            {
                _isLoading = false;
            }
        }

        /// <summary>
        /// 行のステータス列に文字を入れる。
        /// </summary>
        private void SetStatus(DataGridViewRow row, string status)
        {
            row.Cells["StatusColumn"].Value = status;
        }

        #endregion

        #region 画面の状態

        /// <summary>
        /// 未保存かどうかを記録し、画面（タイトル）に知らせる。未保存でなくなったら、確認の帯も消す。
        /// </summary>
        private void SetDirty(bool isDirty)
        {
            _isDirty = isDirty;
            if (!isDirty) HideUnsavedBar(); // 保存や読み込みで失う変更がなくなったら、確認の帯も消す
            if (StateChanged != null) StateChanged(this, EventArgs.Empty);
        }

        /// <summary>
        /// 実行役の実行が始まった・終わったとき：実行中は、一覧・ボタン・プロファイル切替を操作できなくする
        /// （ほかのタブや自動処理の実行中も同じ）。
        /// </summary>
        private void runner_RunningChanged(object sender, EventArgs e)
        {
            bool enabled = !_runner.IsRunning;
            dgvTasks.Enabled = enabled;
            btnExecuteAll.Enabled = enabled;
            btnSave.Enabled = enabled;
            btnSaveAs.Enabled = enabled;
            cmbProfiles.Enabled = enabled;
            pnlUnsaved.Enabled = enabled;
        }

        #endregion

        #region プロファイル

        /// <summary>
        /// プロファイル名から、TSV ファイルのパスを作る。
        /// </summary>
        private string GetProfilePath(string profileName)
        {
            return Path.Combine(_profilesDir, $"{profileName}.tsv");
        }

        /// <summary>
        /// プロファイルの置き場所の中身でコンボの一覧を作り直し、今開いているプロファイルを選んだ状態にする。
        /// </summary>
        private void RefreshProfileList()
        {
            // 作り直しの途中でも選択変更のイベントが起きるので、その間は読み込みをしない
            _isSelectingByCode = true;
            try
            {
                cmbProfiles.Items.Clear();
                cmbProfiles.Items.Add(_msg.Ui.ProfileUnselected);
                foreach (string file in Directory.GetFiles(_profilesDir, "*.tsv"))
                    cmbProfiles.Items.Add(Path.GetFileNameWithoutExtension(file));
            }
            finally
            {
                _isSelectingByCode = false;
            }
            SelectProfileInCombo(_currentProfile);
        }

        /// <summary>
        /// コンボで指定した名前を選ぶだけ（読み込みはしない）。""（未選択）や一覧にない名前なら「未選択」を選ぶ。
        /// </summary>
        private void SelectProfileInCombo(string profileName)
        {
            _isSelectingByCode = true;
            try { cmbProfiles.SelectedIndex = Math.Max(0, cmbProfiles.Items.IndexOf(profileName)); }
            finally { _isSelectingByCode = false; }
        }

        /// <summary>
        /// コンボでプロファイルを選んだら、すぐ読み込む。
        /// 未保存の変更があるときは、選択を元に戻して一覧の上に確認の帯を出す（変更が勝手に消えないように）。
        /// 確認を別ウィンドウ（メッセージボックス）にしないのは、矢印キーで選び直すたびに何度も答える必要が出ないようにするため。
        /// </summary>
        private void cmbProfiles_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isSelectingByCode) return;

            // 一覧の先頭は「未選択」。未選択は "" として扱う
            string selected = "";
            if (cmbProfiles.SelectedIndex > 0) selected = cmbProfiles.SelectedItem.ToString();

            if (_isDirty)
            {
                SelectProfileInCombo(_currentProfile);
                ShowUnsavedBar(selected);
                return;
            }
            LoadProfile(selected);
        }

        /// <summary>
        /// コンボの上でホイールを回しても選択を変えない（一覧をスクロールするつもりで、プロファイルが切り替わる事故を防ぐ）。
        /// </summary>
        private void cmbProfiles_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
        }

        /// <summary>
        /// 未保存の確認の帯を出す。「破棄して読み込む」で読み込むプロファイルを覚えておく。
        /// </summary>
        private void ShowUnsavedBar(string profileToLoad)
        {
            _pendingProfile = profileToLoad;
            string name = profileToLoad == "" ? _msg.Ui.ProfileUnselected : profileToLoad;
            lblUnsaved.Text = Messages.Format(_msg.Ui.UnsavedBar, name);
            pnlUnsaved.Visible = true;
        }

        /// <summary>
        /// 未保存の確認の帯を隠す。
        /// </summary>
        private void HideUnsavedBar()
        {
            pnlUnsaved.Visible = false;
            _pendingProfile = null;
        }

        /// <summary>
        /// 確認の帯の「破棄して読み込む」：変更を捨てて、選ぼうとしたプロファイルを読み込む。
        /// </summary>
        private void btnDiscardAndLoad_Click(object sender, EventArgs e)
        {
            string profileToLoad = _pendingProfile;
            HideUnsavedBar();
            if (profileToLoad != null) LoadProfile(profileToLoad);
        }

        /// <summary>
        /// 確認の帯の「キャンセル」：帯を消すだけ（一覧も変更もそのまま）。
        /// </summary>
        private void btnCancelLoad_Click(object sender, EventArgs e)
        {
            HideUnsavedBar();
        }

        /// <summary>
        /// 起動時に、指定したプロファイルを読み込む（読み込むだけで、実行はしない）。"" なら何もしない。
        /// 見つからなくてもアプリは使えるので、起動は止めずにログで知らせる。
        /// </summary>
        public void LoadDefaultProfile(string name)
        {
            if (name == "") return;

            if (!cmbProfiles.Items.Contains(name))
            {
                _log(Messages.Format(_msg.Profile.DefaultNotFound, name));
                return;
            }
            LoadProfile(name);
        }

        /// <summary>
        /// プロファイルを一覧に読み込む。""（未選択）なら一覧を空にする（新しく作り始めるとき用）。
        /// </summary>
        private void LoadProfile(string profileName)
        {
            try
            {
                if (profileName == "")
                {
                    // 「未選択」は一覧を空にする（新しく作り始めるとき用）
                    LoadRows(new List<TransferTask>());
                    _log(_msg.Profile.Cleared);
                }
                else
                {
                    LoadRows(TaskFile.Load(GetProfilePath(profileName)));
                    _log(Messages.Format(_msg.Profile.Loaded, profileName));
                }
                _currentProfile = profileName;
                SetDirty(false);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log(Messages.Format(_msg.Profile.LoadFailed, ex.Message));
            }
            // 読み込めなかったときも、コンボは今開いているプロファイルに合わせる
            SelectProfileInCombo(_currentProfile);
        }

        /// <summary>
        /// 「上書き保存」：確認してから、今開いているプロファイルに保存する。未選択なら「名前を付けて保存」と同じ。
        /// </summary>
        private void btnSave_Click(object sender, EventArgs e)
        {
            // まだプロファイルを開いていなければ「名前を付けて保存」と同じ動きにする
            if (_currentProfile == "")
            {
                SaveAs();
                return;
            }

            if (MessageBox.Show(Messages.Format(_msg.Profile.OverwriteConfirm, _currentProfile), _msg.Profile.OverwriteTitle,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            if (SaveProfile(GetProfilePath(_currentProfile))) SetDirty(false);
        }

        /// <summary>
        /// 「名前を付けて保存」ボタン。
        /// </summary>
        private void btnSaveAs_Click(object sender, EventArgs e)
        {
            SaveAs();
        }

        /// <summary>
        /// 保存ダイアログで名前を決めて保存し、コンボをそのプロファイルに合わせる。
        /// </summary>
        private void SaveAs()
        {
            using (var dialog = new SaveFileDialog
            {
                Filter = _msg.Ui.SaveDialogFilter,
                Title = _msg.Ui.SaveDialogTitle,
                InitialDirectory = _profilesDir,
                DefaultExt = "tsv",
            })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                if (!SaveProfile(dialog.FileName)) return;

                // プロファイルの置き場所の外に保存した場合は、コンボには出ないので「未選択」扱いになる
                string savedName = Path.GetFileNameWithoutExtension(dialog.FileName);
                if (cmbProfiles.Items.Contains(savedName)) _currentProfile = savedName;
                else _currentProfile = "";
                SelectProfileInCombo(_currentProfile);
                SetDirty(false);
            }
        }

        /// <summary>
        /// 一覧の内容をファイルに保存する。保存できたら true。
        /// </summary>
        private bool SaveProfile(string filePath)
        {
            CommitGridEdit();
            try
            {
                TaskFile.Save(filePath, GetTaskRows().Select(ReadTask));
                _log(Messages.Format(_msg.Profile.SaveSuccess, Path.GetFileName(filePath)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                string message = Messages.Format(_msg.Profile.SaveError, ex.Message);
                _log(message);
                MessageBox.Show(message, _msg.Profile.SaveErrorTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            RefreshProfileList();
            return true;
        }

        #endregion

        #region 実行

        /// <summary>
        /// 「すべて実行」：一覧の行を上から順に実行する。
        /// </summary>
        private async void btnExecuteAll_Click(object sender, EventArgs e)
        {
            // ボタンは実行中は押せないが、2回続けて押したときのクリックが残っていた場合などに備えて、実行中なら何もしない
            if (_runner.IsRunning) return;

            CommitGridEdit();
            List<DataGridViewRow> rows = GetTaskRows();
            foreach (DataGridViewRow row in rows) SetStatus(row, _msg.Status.Wait);
            List<TransferTask> tasks = rows.Select(ReadTask).ToList();
            if (!RaiseBeforeRun(tasks))
            {
                foreach (DataGridViewRow row in rows) SetStatus(row, _msg.Status.Unexec);
                return;
            }

            await _runner.RunAsync(tasks, _kind, 1, (index, status) => SetStatus(rows[index], status), new List<RowOutcome>());
            if (Executed != null) Executed();
        }

        /// <summary>
        /// 一覧の1行だけを実行する（行の「個別実行」ボタン）。
        /// </summary>
        private async Task ExecuteRowAsync(DataGridViewRow row)
        {
            // 実行中は一覧を操作できないが、念のため、実行中なら何もしない（2つの実行が同時に動かないように）
            if (_runner.IsRunning) return;

            CommitGridEdit();
            var tasks = new List<TransferTask> { ReadTask(row) };
            if (!RaiseBeforeRun(tasks))
            {
                SetStatus(row, _msg.Status.Unexec);
                return;
            }

            await _runner.RunAsync(tasks, _kind, row.Index + 1, (index, status) => SetStatus(row, status), new List<RowOutcome>());
            if (Executed != null) Executed();
        }

        /// <summary>
        /// 実行する前に BeforeRun を呼ぶ。実行してよければ true。記録に使う名前は、開いているプロファイル名（開いていなければ「未保存」）。
        /// </summary>
        private bool RaiseBeforeRun(List<TransferTask> tasks)
        {
            if (BeforeRun == null) return true;

            string name = _currentProfile;
            if (name == "") name = _msg.Profile.UnsavedProfileName;
            return BeforeRun(name, tasks);
        }

        #endregion
    }
}
