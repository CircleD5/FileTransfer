using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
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
        /// 実行中の計画ファイルに付ける印（〇〇.tsv.running）。落ちたときは、この名前のまま Plan に残る。
        /// </summary>
        public const string RunningSuffix = ".running";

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
        /// <item>名前順に実行する（大文字小文字は区別しない、文字コード順。10_ は 2_ より前なので、番号は 01_ のように桁をそろえる）</item>
        /// <item>中止された計画は、最後まで終わっていないので Error へ移す（Plan に残すと、次の機会にまた実行されてしまう）</item>
        /// <item>実行する前に、名前を 〇〇.tsv.running に変える。実行中にアプリが落ちても、*.tsv では拾われないので、次の機会に最初からやり直さない</item>
        /// </list>
        /// <para>【止めるとき】計画が失敗したとき・中止が押されたとき（どちらも Error へ移し、残りの計画ファイルは実行しない）、計画ファイルを Plan から移せなかったとき
        /// （残ったままだと、同じ計画を何度も実行してしまう）、前に落ちた同じ名前の 〇〇.tsv.running が残っているとき（人が中身を確かめるまで待つ）。</para>
        /// </remarks>
        public async Task<bool> RunPendingAsync(Func<bool> keepGoing)
        {
            if (_runner.IsRunning) return true; // 手動で実行中なら、次の機会に回す

            try
            {
                // 名前順に実行する（置いた順ではない。ファイルの日時はコピーなどで変わるので使わない。順番が大事なら、置く側が 01_〇〇.tsv のように名前を付ける）
                string[] planPaths = _fs.Directory.GetFiles(_config.GetFullPath(_config.AutoRunPlanDir), "*.tsv");
                foreach (string planPath in planPaths.OrderBy(path => _fs.Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
                {
                    if (!keepGoing()) break;

                    string fileName = _fs.Path.GetFileName(planPath);
                    if (IsFileLocked(planPath))
                    {
                        _log(Messages.Format(_msg.AutoRun.SkipLock, fileName));
                        continue;
                    }

                    string runningPath = planPath + RunningSuffix;
                    if (_fs.File.Exists(runningPath))
                    {
                        _log(Messages.Format(_msg.AutoRun.LeftRunning, fileName + RunningSuffix));
                        return false;
                    }

                    _log(Messages.Format(_msg.AutoRun.Detect, fileName));
                    _fs.File.Move(planPath, runningPath);
                    RunResult result = await RunPlanFileAsync(runningPath);
                    // 画面からの実行の最中だった（このファイルは始めていない）なら、名前を戻して次の機会に回す
                    if (result == RunResult.NotStarted)
                    {
                        _fs.File.Move(runningPath, planPath);
                        break;
                    }

                    // 失敗・中止なら、残りの計画は実行しない（名前順に、前の計画が終わっている前提で並べることがあるため。計画の中で、失敗した行の後を実行しないのと同じ）
                    bool moved = MovePlanFile(runningPath, fileName, result == RunResult.Succeeded);
                    if (!moved || result != RunResult.Succeeded) return false;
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
        /// 実行中の印を付けた計画ファイル（runningPath）を、元の名前（fileName）に戻して、成功なら Done、失敗なら Error フォルダへ移す。
        /// どちらにも移せなかったら false。
        /// </summary>
        /// <remarks>Done へ移せなかったときは、Error へ移す（Plan に残さないため）。移せなければ、.running のまま Plan に残る。</remarks>
        private bool MovePlanFile(string runningPath, string fileName, bool succeeded)
        {
            if (succeeded && TryMoveFile(runningPath, fileName, _config.AutoRunDoneDir))
            {
                _log(Messages.Format(_msg.AutoRun.Done, fileName));
                return true;
            }
            if (TryMoveFile(runningPath, fileName, _config.AutoRunErrorDir))
            {
                _log(Messages.Format(_msg.AutoRun.Failed, fileName));
                return true;
            }
            _log(Messages.Format(_msg.AutoRun.Stopped, fileName));
            return false;
        }

        /// <summary>
        /// ファイル（filePath）を指定フォルダへ、fileName という名前で移す。同じ名前があれば日時（さらに同じなら連番）を付ける。成功したら true。
        /// </summary>
        /// <remarks>例：plan.tsv → plan_日時.tsv → plan_日時_1.tsv → plan_日時_2.tsv …</remarks>
        private bool TryMoveFile(string filePath, string fileName, string destDirSetting)
        {
            try
            {
                string destDir = _config.GetFullPath(destDirSetting);
                string name = _fs.Path.GetFileNameWithoutExtension(fileName);
                string ext = _fs.Path.GetExtension(fileName);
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
