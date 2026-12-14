using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using log4net;

namespace FileTransfer2
{
    /// <summary>
    /// 実行の結果。
    /// </summary>
    public enum RunResult
    {
        /// <summary>全部成功した</summary>
        Succeeded,
        /// <summary>入力エラーか失敗があり、そこで止めた</summary>
        Failed,
        /// <summary>「中止」が押されたので、次の行に進む前に止めた</summary>
        Stopped,
        /// <summary>ほかの実行の最中だったので、始めなかった（何も変えていない）</summary>
        NotStarted,
    }

    /// <summary>
    /// 1行の実行の結果。
    /// </summary>
    public enum RowOutcome
    {
        /// <summary>何か変えた（画面では「完了」）</summary>
        Changed,
        /// <summary>何もしなかった（バックアップ済み・適用済み・取り消し済みなど。画面では「変更なし」）</summary>
        Unchanged,
        /// <summary>入力エラーで、実行しなかった（何も変えていない）</summary>
        InputError,
        /// <summary>実行したが失敗した（途中まで変えたかもしれない）</summary>
        Failed,
    }

    /// <summary>
    /// 計画（行の並び）を上から順に実行する「実行役」。アプリに1つだけ作り、どのタブ・自動処理からの実行もここを通す。
    /// ・1度に1つの実行しか動かさない（実行中に頼まれた実行は、始めずに断る）
    /// ・入力エラーや失敗があれば、そこで止める
    /// ・「中止」は、行と行の間でだけ確かめる（行の途中という中途半端な状態を作らない）
    /// 画面の部品は持たず、状態が変わったことをイベントで知らせる（画面は、それを見てボタンなどを切り替える）。
    /// </summary>
    public class PlanRunner
    {
        private static readonly ILog Logger = LogManager.GetLogger(typeof(PlanRunner));

        private readonly AppConfig _config;
        private readonly Messages _msg;
        private readonly FileTransferEngine _engine;
        private readonly Action<string> _log;
        private bool _isStopRequested = false;

        /// <summary>実行中か</summary>
        public bool IsRunning { get; private set; }

        /// <summary>実行を始めたとき・終わったとき（画面は、実行中は操作できなくする）</summary>
        public event EventHandler RunningChanged;

        /// <summary>進み具合が変わったとき（「実行中：n / 全件」。終わったら ""）</summary>
        public event Action<string> ProgressChanged;

        /// <summary>
        /// 実行役を作る。log はログの出力先（画面のログ欄とログファイル）。
        /// </summary>
        public PlanRunner(AppConfig config, FileTransferEngine engine, Action<string> log)
        {
            _config = config;
            _msg = config.Msg;
            _engine = engine;
            _log = log;
        }

        /// <summary>
        /// 「中止」を受け付ける。今の行が終わったら止める。受け付けたら true
        /// （実行していないとき・もう受け付けているときは何もせず false。何度押しても同じ）。
        /// </summary>
        public bool RequestStop()
        {
            if (!IsRunning || _isStopRequested) return false;

            _isStopRequested = true;
            _log(_msg.Run.StopRequested);
            return true;
        }

        /// <summary>
        /// 計画を上から順に実行する。すでに実行中なら何もせず NotStarted を返す（2つの実行が同時に動かないように）。
        /// </summary>
        /// <param name="kind">計画の種類（ほかの種類の処理種別の行は、入力エラーにする）</param>
        /// <param name="firstLineNo">1件目の行番号（ログの「n行目」に使う）</param>
        /// <param name="setStatus">各行の状態（処理中・完了など）を受け取る処理。画面に出さないなら null。</param>
        /// <param name="outcomes">実行した行の結果を、上から順に入れる（取り消し用の計画を作るときに使う）</param>
        public async Task<RunResult> RunAsync(IList<TransferTask> tasks, PlanKind kind, int firstLineNo, Action<int, string> setStatus, List<RowOutcome> outcomes)
        {
            if (IsRunning) return RunResult.NotStarted;

            SetRunning(true);
            try
            {
                return await RunRowsAsync(tasks, kind, firstLineNo, setStatus, outcomes);
            }
            finally
            {
                SetRunning(false);
            }
        }

        /// <summary>
        /// 実行中かどうかを切り替えて知らせる。始めるたびに「中止」の受付を元に戻し、終わったら進み具合の表示を消す。
        /// </summary>
        private void SetRunning(bool isRunning)
        {
            IsRunning = isRunning;
            _isStopRequested = false;
            if (!isRunning) ReportProgress("");
            if (RunningChanged != null) RunningChanged(this, EventArgs.Empty);
        }

        /// <summary>
        /// 進み具合を知らせる。
        /// </summary>
        private void ReportProgress(string text)
        {
            if (ProgressChanged != null) ProgressChanged(text);
        }

        /// <summary>
        /// 行を上から順に実行する（RunAsync の中身）。
        /// </summary>
        private async Task<RunResult> RunRowsAsync(IList<TransferTask> tasks, PlanKind kind, int firstLineNo, Action<int, string> setStatus, List<RowOutcome> outcomes)
        {
            _log(_msg.Run.RunStart);
            _log(Messages.Format(_msg.Run.Executor, Environment.UserName, Environment.MachineName));

            // setStatus が null のとき（自動処理）は、行の状態を画面に出さない
            bool showStatus = setStatus != null;

            RunResult result = RunResult.Succeeded;
            for (int i = 0; i < tasks.Count; i++)
            {
                if (_isStopRequested)
                {
                    // 中止：ここから後の行は「未実行」にして止める（前の行は最後まで終わっている）
                    if (showStatus)
                    {
                        for (int j = i; j < tasks.Count; j++) setStatus(j, _msg.Status.Unexec);
                    }
                    _log(Messages.Format(_msg.Run.Stopped, firstLineNo + i));
                    result = RunResult.Stopped;
                    break;
                }

                ReportProgress(Messages.Format(_msg.Ui.ProgressFormat, i + 1, tasks.Count));
                if (showStatus) setStatus(i, _msg.Status.Proc);

                RowOutcome outcome = await RunTaskAsync(tasks[i], kind, firstLineNo + i);
                outcomes.Add(outcome);
                bool succeeded = outcome == RowOutcome.Changed || outcome == RowOutcome.Unchanged;

                if (showStatus)
                {
                    if (outcome == RowOutcome.Changed) setStatus(i, _msg.Status.Done);
                    else if (outcome == RowOutcome.Unchanged) setStatus(i, _msg.Status.NoChange);
                    else setStatus(i, _msg.Status.Err);
                }

                if (!succeeded)
                {
                    // 失敗したら、残りの行は「未実行」にして止める
                    if (showStatus)
                    {
                        for (int j = i + 1; j < tasks.Count; j++) setStatus(j, _msg.Status.Unexec);
                    }
                    _log(_msg.Run.RowAbort);
                    result = RunResult.Failed;
                    break;
                }
                if (_config.RowDelayMs > 0 && i < tasks.Count - 1) await Task.Delay(_config.RowDelayMs);
            }

            _log(_msg.Run.RunEnd);
            return result;
        }

        /// <summary>
        /// 処理1件を実行する。失敗の内容はログに出す。
        /// </summary>
        private async Task<RowOutcome> RunTaskAsync(TransferTask task, PlanKind kind, int lineNo)
        {
            string inputError = task.Validate(_config, kind);
            if (inputError != null)
            {
                _log(Messages.Format(_msg.Run.InputError, lineNo, inputError));
                return RowOutcome.InputError;
            }

            string actionName = _msg.Actions[task.Action];
            if (task.Action == TransferAction.Delete)
            {
                // 削除は転送先を使わないので、転送元だけ出す
                _log(Messages.Format(_msg.Run.RowStart, lineNo, actionName, task.Source));
            }
            else
            {
                // それ以外は「転送元 → 転送先」の形で出す（取り消しなどで、どこへ戻すのかが分かるように）
                _log(Messages.Format(_msg.Run.RowStartToDest, lineNo, actionName, task.Source, task.Destination));
            }
            try
            {
                // ファイル操作は時間がかかることがあるので、画面が固まらないよう別スレッドで行う
                bool changed = await Task.Run(() => _engine.ProcessRow(task.Action, task.Source, task.Destination, task.Mode, task.AddDate, lineNo));
                _log(Messages.Format(_msg.Run.RowSuccess, lineNo));
                if (changed) return RowOutcome.Changed;
                return RowOutcome.Unchanged;
            }
            catch (Exception ex)
            {
                // 1行の実行の境目なので、何の例外でもその行の失敗にして、計画を止める（ファイル操作の失敗は種類が多く、どれでも同じ扱いにするため）。
                // 想定していない例外（プログラムの誤り）も、ここで止まるので本番を変え続けることはない。詳しい内容はログファイルに残す
                Logger.Error(ex.Message, ex);
                _log(Messages.Format(_msg.Run.RowFailed, lineNo, ex.Message));
                return RowOutcome.Failed;
            }
        }
    }
}
