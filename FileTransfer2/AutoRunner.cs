using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Threading.Tasks;

namespace FileTransfer2
{
    /// <summary>
    /// 自動処理：Plan フォルダの計画ファイル（TSV）を1つずつ実行し、成功なら Done、失敗なら Error フォルダへ移す。
    /// </summary>
    /// <remarks>
    /// <para>計画ファイルはファイル操作の計画として扱う（配置・バックアップ・取り消しの行は入力エラーになる。リリースを自動で実行すると、事故のもとになるため）。</para>
    /// <para>画面の部品は持たない。いつ動かすか（タイマー）と、チェックの入り切りは画面（MainForm）が受け持つ。
    /// ファイルは IFileSystem で触るので、偽物のファイルシステムでテストできる。</para>
    /// </remarks>
    public class AutoRunner
    {
        private readonly AppConfig _config;
        private readonly Messages _msg;
        private readonly PlanRunner _runner;
        private readonly IFileSystem _fs;
        private readonly Action<string> _log;

        /// <summary>
        /// 設定・実行役・ファイルシステム・ログの出力先を受け取る。実行役は画面と同じもの（1度に1つの実行しか動かさないため）。
        /// </summary>
        public AutoRunner(AppConfig config, PlanRunner runner, IFileSystem fileSystem, Action<string> log)
        {
            _config = config;
            _msg = config.Msg;
            _runner = runner;
            _fs = fileSystem;
            _log = log;
        }

        /// <summary>
        /// Plan フォルダの計画ファイルを、keepGoing が true の間、1つずつ実行する。自動処理を続けてよければ true、止めるべきなら false。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>ほかのプログラムが書き込み中のファイルは、次の機会に回す</item>
        /// <item>画面から実行中なら、何もせずに次の機会に回す</item>
        /// <item>中止された計画は、最後まで終わっていないので Error へ移す（Plan に残すと、次の機会にまた実行されてしまう）</item>
        /// </list>
        /// <para>【止めるとき】中止が押されたとき（ほかの計画ファイルも実行しない）と、計画ファイルを Plan から移せなかったとき
        /// （残ったままだと、同じ計画を何度も実行してしまう）。</para>
        /// </remarks>
        public async Task<bool> RunPendingAsync(Func<bool> keepGoing)
        {
            if (_runner.IsRunning) return true; // 手動で実行中なら、次の機会に回す

            try
            {
                foreach (string planPath in _fs.Directory.GetFiles(_config.GetFullPath(_config.AutoRunPlanDir), "*.tsv"))
                {
                    if (!keepGoing()) break;

                    string fileName = _fs.Path.GetFileName(planPath);
                    if (IsFileLocked(planPath))
                    {
                        _log(Messages.Format(_msg.AutoRun.SkipLock, fileName));
                        continue;
                    }

                    _log(Messages.Format(_msg.AutoRun.Detect, fileName));
                    RunResult result = await RunPlanFileAsync(planPath);
                    // 画面からの実行の最中だった（このファイルは始めていない）なら、次の機会に回す
                    if (result == RunResult.NotStarted) break;

                    if (!MovePlanFile(planPath, result == RunResult.Succeeded)) return false;
                    if (result == RunResult.Stopped) return false;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log(Messages.Format(_msg.AutoRun.Error, ex.Message));
            }
            return true;
        }

        /// <summary>
        /// 計画ファイル1つを読み込んで、ファイル操作の計画として実行する。読み込めなかったときは Failed。
        /// </summary>
        private async Task<RunResult> RunPlanFileAsync(string planPath)
        {
            List<TransferTask> tasks;
            try
            {
                tasks = TaskFile.Load(_fs, planPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log(Messages.Format(_msg.AutoRun.Error, ex.Message));
                return RunResult.Failed;
            }
            // 自動処理は一覧を使わないので、行の状態は画面に出さない
            return await _runner.RunAsync(tasks, PlanKind.FileOperation, 1, null, new List<RowOutcome>());
        }

        /// <summary>
        /// 実行し終えた計画ファイルを、成功なら Done、失敗なら Error フォルダへ移す。どちらにも移せなかったら false。
        /// </summary>
        /// <remarks>Done へ移せなかったときは、Error へ移す（Plan に残さないため）。</remarks>
        private bool MovePlanFile(string planPath, bool succeeded)
        {
            string fileName = _fs.Path.GetFileName(planPath);

            if (succeeded && TryMoveFile(planPath, _config.AutoRunDoneDir))
            {
                _log(Messages.Format(_msg.AutoRun.Done, fileName));
                return true;
            }
            if (TryMoveFile(planPath, _config.AutoRunErrorDir))
            {
                _log(Messages.Format(_msg.AutoRun.Failed, fileName));
                return true;
            }
            _log(Messages.Format(_msg.AutoRun.Stopped, fileName));
            return false;
        }

        /// <summary>
        /// ファイルを指定フォルダへ移す。同じ名前があれば日時（さらに同じなら連番）を付ける。成功したら true。
        /// </summary>
        /// <remarks>例：plan.tsv → plan_日時.tsv → plan_日時_1.tsv → plan_日時_2.tsv …</remarks>
        private bool TryMoveFile(string filePath, string destDirSetting)
        {
            try
            {
                string destDir = _config.GetFullPath(destDirSetting);
                string name = _fs.Path.GetFileNameWithoutExtension(filePath);
                string ext = _fs.Path.GetExtension(filePath);
                string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
                string destPath = _fs.Path.Combine(destDir, name + ext);
                for (int counter = 0; _fs.File.Exists(destPath); counter++)
                {
                    if (counter == 0) destPath = _fs.Path.Combine(destDir, $"{name}_{stamp}{ext}");
                    else destPath = _fs.Path.Combine(destDir, $"{name}_{stamp}_{counter}{ext}");
                }
                _fs.File.Move(filePath, destPath);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log(Messages.Format(_msg.AutoRun.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// ほかのプログラムがファイルを開いている（まだ書き込み中の）かどうか。開けなければ書き込み中とみなす。
        /// </summary>
        private bool IsFileLocked(string filePath)
        {
            try
            {
                using (_fs.File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.None)) { return false; }
            }
            catch (IOException)
            {
                return true;
            }
        }
    }
}
