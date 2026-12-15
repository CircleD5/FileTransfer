using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace FileTransfer2
{
    public enum TransferAction { Unknown, Copy, Move, Delete, Deploy, Backup, Restore, Finalize }
    public enum TransferMode { Unknown, FolderAsIs, ExtractContents, DeleteAll, DeleteKeepParent, DeleteFilesOnly, DeployReplace, BackupCopy, RestoreReplace, FinalizeBackup }

    /// <summary>
    /// 「この行は実行できない」とエンジンが判断したときの例外。
    /// Message は messages.json の文言なので、そのまま画面に表示してよい。
    /// </summary>
    public class TransferException : Exception
    {
        /// <summary>
        /// 「実行できない」理由の文言を持つ例外を作る。
        /// </summary>
        public TransferException(string message) : base(message) { }
    }

    /// <summary>
    /// 1行分のファイル操作を行うクラス。
    /// ・コピー・移動・削除（テストデータの入れ替えなど、何度でも上書きする操作）
    /// ・配置・バックアップ・取り消し（リリース用。バックアップを残し、何度実行しても結果が同じになる操作）
    /// 失敗したらその場で例外を投げる。続けるか止めるかは呼び出し側が決める。
    /// 1度に1行だけを実行する前提（行ごとの状態をフィールドに持つため。画面側で同時に実行しないようにしている）。
    /// </summary>
    public class FileTransferEngine
    {
        private readonly Action<string> _logger;
        private readonly AppConfig _config;
        private readonly Messages _msg;
        private readonly IFileSystem _fs; // テストでは偽物のファイルシステムに差し替える

        // 今実行している行の状態。ProcessRow の最初で決め直す
        private int _lineNo;          // 行番号（ログの「n行目」に使う）
        private DateTime _rowTime;    // 行を始めた時刻（日付付与に使う。1行の中で日時がずれないように、1回だけ取る）
        private readonly HashSet<string> _avoided = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 避けた場所（ログを場所ごとに1回だけ出すため）

        /// <summary>
        /// ログの出力先・設定・ファイルシステムを受け取る。
        /// テストでは fileSystem に偽物（MockFileSystem）を渡し、本物のファイルに触れずに確かめる。
        /// </summary>
        public FileTransferEngine(Action<string> logger, AppConfig config, IFileSystem fileSystem)
        {
            // どれも必須。渡し忘れ（null）は、使う前にここで分かりやすいエラーにする
            if (logger == null) throw new ArgumentNullException(nameof(logger));
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (fileSystem == null) throw new ArgumentNullException(nameof(fileSystem));

            _logger = logger;
            _config = config;
            _msg = config.Msg;
            _fs = fileSystem;
        }

        /// <summary>
        /// 1行分の処理を実行する。失敗したら例外を投げる（TransferException の文言は、そのまま画面に出せる）。
        /// </summary>
        /// <remarks>
        /// <list type="number">
        /// <item>転送元・転送先を絶対パスにする</item>
        /// <item>転送元・転送先そのものが触らない場所（forbidden_paths.txt）なら、何もせずに終わる（ログには出る）</item>
        /// <item>転送元・転送先、またはその途中のフォルダがリンクなら止める（RejectLinkedPath）</item>
        /// <item>転送元があるかを確かめて、処理種別ごとの処理に振り分ける</item>
        /// </list>
        /// <para>中にある触らない場所とリンクのフォルダは、どの処理でもエラーにせず避ける。</para>
        /// </remarks>
        /// <returns>
        /// 何か変えたら true。何もしなかったら false（バックアップ済み・適用済み・取り消し済みのとき、
        /// 転送元・転送先そのものが触らない場所のとき）。画面では「変更なし」と表示する。
        /// </returns>
        public bool ProcessRow(TransferTask task, int lineNo)
        {
            _lineNo = lineNo;
            _rowTime = DateTime.Now;
            _avoided.Clear();
            TransferAction action = task.Action;
            TransferMode mode = task.Mode;
            string dest = task.Destination;

            string srcPath = ResolvePath(task.Source);
            if (IsAvoided(srcPath)) return false;
            RejectLinkedPath(srcPath);

            bool isFolder = _fs.Directory.Exists(srcPath);
            if (action == TransferAction.Restore && !isFolder && !_fs.File.Exists(srcPath))
            {
                // 取り消し：バックアップ先のフォルダごとない＝バックアップがない（取り消し済み・確定済みか、バックアップを取る前に止まった）
                _logger(Messages.Format(_msg.Transfer.RestoreAlreadyDone, lineNo, ResolvePath(dest)));
                return false;
            }
            if (action == TransferAction.Finalize && !isFolder && !_fs.File.Exists(srcPath))
            {
                // 確定：バックアップ先のフォルダごとない＝消すものがない
                _logger(Messages.Format(_msg.Transfer.FinalizeNothing, lineNo, ResolvePath(dest)));
                return false;
            }
            if (!isFolder && !_fs.File.Exists(srcPath))
                throw new TransferException(Messages.Format(_msg.Transfer.SourceNotFound, srcPath));

            if (action == TransferAction.Delete)
            {
                if (isFolder) DeleteFolder(srcPath, mode);
                else DeleteFileEvenIfReadOnly(srcPath);
                return true;
            }

            string destPath = ResolvePath(dest);
            if (IsAvoided(destPath)) return false;
            RejectLinkedPath(destPath);

            switch (action)
            {
                case TransferAction.Deploy:
                case TransferAction.Backup:
                case TransferAction.Restore:
                case TransferAction.Finalize:
                    // リリース用の処理は、フォルダ単位で扱う
                    if (!isFolder) throw new TransferException(_msg.Transfer.SourceMustBeFolder);
                    if (action == TransferAction.Deploy) return Deploy(srcPath, destPath);
                    if (action == TransferAction.Backup) return Backup(srcPath, destPath);
                    if (action == TransferAction.Finalize) return Finalize(srcPath, destPath);
                    return Restore(srcPath, destPath);
                case TransferAction.Copy:
                case TransferAction.Move:
                    if (isFolder) TransferFolder(action, srcPath, destPath, mode, task.AddDate);
                    else TransferFile(action, srcPath, destPath, task.AddDate);
                    return true;
                default:
                    // Unknown は実行する前の入力チェックで止まり、Delete は上で終わっている
                    throw new TransferException(_msg.Input.ActionInvalid);
            }
        }

        #region リリース（配置・バックアップ・取り消し）
        //
        // 3つとも「バックアップ先のフォルダ\対象フォルダのパスから作ったハッシュ（12文字）」にバックアップを置く（例：D:\App → 3f9c2e1b7d04）。
        // 同じパスからは必ず同じ名前になるので、配置やバックアップで作ったバックアップは、取り消しでそのまま戻せる。
        // 名前の長さが対象フォルダのパスの長さに関係なく一定なので、深いフォルダでもパスが長くなりすぎない。
        //
        //   バックアップ先\3f9c2e1b7d04\               … バックアップ（リリース前の状態）。一度作ったら上書きしない。取り消すと片付ける
        //   バックアップ先\3f9c2e1b7d04.path           … どのフォルダのバックアップか（元のパス。人が見るためと、名前がぶつかっていないかの確認用）。
        //                                               確定の後は残す（残る .done が、どの本番のものかを確かめるため）。取り消すと消す
        //   バックアップ先\3f9c2e1b7d04.done           … 配置の適用済みの印
        //   バックアップ先\3f9c2e1b7d04.deleting\      … 取り消しで役目を終えたバックアップ（片付けの途中。次に触ったときに消す）
        //   バックアップ先\3f9c2e1b7d04.release        … 配置で置いた新しい版のフォルダ（取り消すときに、新しい版のファイルを見分けるため）
        //   バックアップ先\3f9c2e1b7d04.rolledback_日時\ … 取り消す直前の本番のコピー（取り消しの間だけ。終わると片付ける）
        //   バックアップ先\3f9c2e1b7d04.left_日時\     … 取り消しで本番から外れたファイルと一覧 .txt（残すか消すかを決めるまで。LeftFiles）
        //   バックアップ先\3f9c2e1b7d04.lock           … 実行中だけある「使用中」の印（同じバックアップを同時に触らないため。閉じると消える）
        //
        // 取り消すと、この本番のものは何も残らない（外れたファイルは、残すか消すかを決めたときに片付く）。
        // 配置のリリース番号のフォルダ（BackupDir\リリース番号）も、空になったら消す（DeleteEmptyReleaseFolder）。
        //
        // 本番に手を付けるのは、必ずバックアップ（取り消しなら .rolledback）を作り終えてから。
        // どこで止まってもバックアップはそろっているので、原因を取り除いて再実行すれば、正しい状態にできる。
        // 触らない場所（forbidden_paths.txt）とリンクのフォルダは、3つとも、バックアップにも入れず、消しも置きもしない。
        //
        // 状態は3つだけ：A まだ（バックアップなし）・B バックアップだけ・C 配置済み（バックアップ＋適用済み）。
        // 取り消すと A に戻る（リリースの Ctrl+Z）ので、もう一度リリースすると、その時点の本番からバックアップを取り直す。
        // 状態と操作の関係は docs\design.md の3章「状態」を参照。

        /// <summary>
        /// 配置：本番フォルダをバックアップしてから、新しい版で入れ替える。適用済みで何もしなかったら false。
        /// </summary>
        /// <remarks>
        /// <para>【入力】転送元は「…\リリース番号\配置するフォルダ」（例：Release\v1.2.0\App。親フォルダ名がリリース番号）。
        /// バックアップは BackupDir\リリース番号 に置く。deploy_keep.txt に書いたものは入れ替えず、その場に残す。</para>
        /// <para>【手順】何度実行しても結果が同じになる（冪等）ように、次の順で行う。</para>
        /// <list type="number">
        /// <item>適用済みの印があれば何もしない</item>
        /// <item>本番フォルダをバックアップへコピーする（触らない場所は除く。すでにバックアップがあれば、旧版を守るため取り直さない）</item>
        /// <item>消す予定のファイルを開いてみて、使用中や権限がないものがないかを確かめる</item>
        /// <item>残すもの以外を消して、新しい版を置く（残すものの場所には置かない）</item>
        /// <item>印と履歴を書く（最後に適用済みの印）</item>
        /// </list>
        /// </remarks>
        private bool Deploy(string srcPath, string destPath)
        {
            string releaseId = ReleaseIdOf(srcPath);
            if (string.IsNullOrEmpty(releaseId))
                throw new TransferException(_msg.Transfer.DeployNoReleaseId);

            string backupDir = SnapshotPath(DeployBackupRoot(_config, releaseId), destPath);
            string doneMark = backupDir + DoneMarkSuffix;

            // バックアップ先（設定の BackupDir）も、リンクを通っていたら、下の重なりの確認ができないので止める
            RejectLinkedPath(backupDir);
            // 配置先をバックアップすると、その中にある転送元やバックアップ先まで一緒にバックアップされたり消えたりしてしまうため止める
            if (IsSamePath(srcPath, destPath) || IsInside(srcPath, destPath) || IsInside(destPath, srcPath) || IsInside(backupDir, destPath))
                throw new TransferException(_msg.Transfer.Conflict);

            _fs.Directory.CreateDirectory(_fs.Path.GetDirectoryName(backupDir));
            using (LockSnapshot(backupDir))
            {
                FinishDeleting(backupDir);

                // 別のフォルダのバックアップと名前がぶつかっていないか（ぶつかっていると、印も別のフォルダのものになるので、最初に確かめる）
                CheckAndRecordSource(backupDir, destPath);

                // 1. 適用済みなら何もしない（2回目以降の実行で、本番やその後のログなどを書き換えないため）
                if (_fs.File.Exists(doneMark))
                {
                    _logger(Messages.Format(_msg.Transfer.DeployAlreadyDone, _lineNo, releaseId, destPath));
                    return false;
                }

                // 残すもの：deploy_keep.txt のうち、この配置先の中にあるものだけを使う（配置先そのものや、外を指すものは無視）
                List<string> keeps = _config.DeployKeepPaths.Where(keep => IsInside(keep, destPath)).ToList();
                foreach (string keep in keeps)
                {
                    _logger(Messages.Format(_msg.Transfer.DeployKept, _lineNo, keep));
                }

                // 配置先の中の各パス（相対パス）を、バックアップするか・入れ替えるかで分ける
                Func<string, bool> isBackedUp = relative => !IsAvoided(_fs.Path.Combine(destPath, relative));
                Func<string, bool> isReplaced = relative =>
                {
                    string path = _fs.Path.Combine(destPath, relative);
                    return !IsAvoided(path) && !IsUnderAny(path, keeps);
                };

                // 今の本番（バックアップされる）と新しい版（あとで取り消すときに、戻す直前の状態としてバックアップされる）の両方を確かめる。
                // 配置のときに通っても、取り消しのときに長さで止まると切り戻せなくなるため、ここで止める
                CheckPathLength(backupDir, isBackedUp, destPath, srcPath);

                // 2. バックアップ（コピー。本番はまだ変えない）
                if (!_fs.Directory.Exists(backupDir))
                {
                    if (_fs.Directory.Exists(destPath))
                        CopyFolderSafely(destPath, backupDir + ".tmp", backupDir, isBackedUp);
                    else
                        _fs.Directory.CreateDirectory(backupDir); // 初めての配置：バックアップするものはないが、バックアップ済みの印として空のフォルダを作る
                    _logger(Messages.Format(_msg.Transfer.DeployBackedUp, _lineNo, backupDir));
                }

                // 新しい版を置くもの：入れ替えるものと、本番になかった残すもの（初めての配置など）。本番にあるかは、置く前に決めておく
                List<string> existingKeeps = keeps.Where(keep => _fs.Directory.Exists(keep) || _fs.File.Exists(keep)).ToList();
                Func<string, bool> isPlaced = relative =>
                {
                    string path = _fs.Path.Combine(destPath, relative);
                    return !IsAvoided(path) && !IsUnderAny(path, existingKeeps);
                };

                // 取り消すときに、新しい版のファイル（このリリースで置いたもの）を「本番から外れたファイル」と数えないよう、どこから置いたかを書いておく
                DurableFile.WriteAllText(_fs, backupDir + ReleaseMarkSuffix, srcPath, new UTF8Encoding(false));

                if (_fs.Directory.Exists(destPath))
                {
                    // 3. 消す予定のファイルが、使用中や権限がないために消せない、ということがないか（バックアップはできているので、止まっても本番は無事）
                    CheckCanModify(destPath, isReplaced);
                    // 4. 残すもの以外を消す。前回が途中で止まっていた場合も、ここで置きかけのものが消える
                    DeleteContents(destPath, isReplaced);
                }
                CopyFolder(srcPath, destPath, isPlaced);

                // 5. 履歴を書いてから、最後に適用済みの印を書く（これが配置の確定点）。
                //   履歴の後で落ちても、履歴が抜けることはない（再実行で同じ行が2回書かれることはある）
                string record = $"{_rowTime:yyyy/MM/dd HH:mm:ss}\t{releaseId}\t{srcPath}\t{destPath}\t{Environment.UserName}@{Environment.MachineName}";
                AppendDeployHistory(record);
                DurableFile.WriteAllText(_fs, doneMark, record, new UTF8Encoding(false));
                return true;
            }
        }

        /// <summary>
        /// バックアップ：フォルダの今の状態を、バックアップ先へまるごとコピーする（元のフォルダはそのまま残す）。
        /// すでにバックアップがあれば何もしない（2回実行しても、最初のバックアップ＝リリース前の状態を上書きしない）。そのときは false。
        /// </summary>
        /// <param name="backupRoot">バックアップ先のフォルダ（例：D:\ReleaseBackup\v1.2.0）</param>
        private bool Backup(string srcPath, string backupRoot)
        {
            // バックアップ先がバックアップするフォルダの中にあると、コピーが終わらなくなるため止める
            if (IsSamePath(backupRoot, srcPath) || IsInside(backupRoot, srcPath))
                throw new TransferException(_msg.Transfer.Conflict);

            string snapshot = SnapshotPath(backupRoot, srcPath);
            _fs.Directory.CreateDirectory(backupRoot);
            using (LockSnapshot(snapshot))
            {
                FinishDeleting(snapshot);
                CheckAndRecordSource(snapshot, srcPath);
                if (_fs.Directory.Exists(snapshot))
                {
                    _logger(Messages.Format(_msg.Transfer.BackupExists, _lineNo, snapshot));
                    return false;
                }

                // 触らない場所は、バックアップにも入れない
                Func<string, bool> isBackedUp = relative => !IsAvoided(_fs.Path.Combine(srcPath, relative));
                CheckPathLength(snapshot, isBackedUp, srcPath);
                CopyFolderSafely(srcPath, snapshot + ".tmp", snapshot, isBackedUp);
                _logger(Messages.Format(_msg.Transfer.BackupSaved, _lineNo, snapshot));
                return true;
            }
        }

        /// <summary>
        /// 取り消し：バックアップ（配置・バックアップで作ったもの）を元の場所へ戻し、バックアップを片付ける。取り消し済みで何もしなかったら false。
        /// </summary>
        /// <remarks>
        /// <para>リリースの Ctrl+Z。バックアップを取る前の状態（状態 A）に戻るので、もう一度リリースすると、バックアップを取り直す。</para>
        /// <para>【手順】</para>
        /// <list type="number">
        /// <item>バックアップがなければ何もしない（取り消し済み）</item>
        /// <item>今の本番を「〇〇.rolledback_日時」にコピーする（本番はまだ変えない）</item>
        /// <item>消す予定のファイルを開いてみて、使用中や権限がないものがないかを確かめる</item>
        /// <item>今の中身を消して、バックアップの中身をコピーして戻す</item>
        /// <item>適用済みの印を消す</item>
        /// <item>バックアップの名前を「〇〇.deleting」に変える（一瞬で終わる。ここが取り消しの確定点）</item>
        /// <item>「〇〇.deleting」を消す（途中で落ちても、残るのは片付けの途中のものだけ。次に触ったときに片付ける）</item>
        /// <item>本番から外れたファイルだけを残し、2 のコピーを片付ける（LeaveOrTidyRolledBack）</item>
        /// </list>
        /// </remarks>
        /// <param name="backupRoot">バックアップ先のフォルダ（バックアップの転送先、または配置なら BackupDir\リリース番号）</param>
        private bool RestoreSnapshot(string backupRoot, string targetPath)
        {
            // 戻す先の中にバックアップ先があると、今の状態をコピーするときにバックアップ先ごと動いてしまうため止める
            if (IsSamePath(backupRoot, targetPath) || IsInside(backupRoot, targetPath))
                throw new TransferException(_msg.Transfer.Conflict);

            string snapshot = SnapshotPath(backupRoot, targetPath);
            _fs.Directory.CreateDirectory(backupRoot);
            using (LockSnapshot(snapshot))
            {
                FinishDeleting(snapshot);

                // 1. バックアップがない：取り消し済み（6 の確定点を過ぎている）。前回が最後の片付けの前に落ちていたら、ここで片付ける
                if (!_fs.Directory.Exists(snapshot))
                {
                    TidyMarks(snapshot);
                    _logger(Messages.Format(_msg.Transfer.RestoreAlreadyDone, _lineNo, targetPath));
                    return false;
                }
                CheckAndRecordSource(snapshot, targetPath);

                // 触らない場所は、取り消す直前の状態のコピーにも入れず、消しも戻しもしない（今の forbidden_paths.txt で決める）
                Func<string, bool> isHandled = relative => !IsAvoided(_fs.Path.Combine(targetPath, relative));

                // 今の戻す先（リリース後に深いフォルダが増えていることがある）を、取り消す直前の状態としてコピーできるか
                CheckPathLength(snapshot, isHandled, targetPath);

                // 配置で置いた新しい版のフォルダ（配置の取り消しのとき。本番から外れたファイルを調べるときに、新しい版のファイルを除くため）
                string releasePath = null;
                if (_fs.File.Exists(snapshot + ReleaseMarkSuffix)) releasePath = _fs.File.ReadAllText(snapshot + ReleaseMarkSuffix).Trim();

                string rolledBack = null;
                if (_fs.Directory.Exists(targetPath))
                {
                    // 2. 〇〇.rolledback_日時（同じ秒に2回取り消しても名前がぶつからないよう、必要なら連番を付ける）
                    rolledBack = AppendDateToFolderName(snapshot + LeftFiles.RolledBackMark);
                    CopyFolderSafely(targetPath, snapshot + LeftFiles.RolledBackMark + TmpSuffix, rolledBack, isHandled);
                    _logger(Messages.Format(_msg.Transfer.RestoreRolledBack, _lineNo, rolledBack));

                    // 3. 消せないファイルがないか（.rolledback はできているので、止まっても本番は無事）
                    CheckCanModify(targetPath, isHandled);
                    // 4. 今の中身を消す
                    DeleteContents(targetPath, isHandled);
                }
                CopyFolder(snapshot, targetPath, isHandled);

                // 5〜7. 書く順番に意味がある。適用済みの印を先に消す（逆にすると、間で落ちたとき
                // 「バックアップはないのに適用済み」という状態になり、もう一度配置できなくなる）
                DeleteFileIfExists(snapshot + DoneMarkSuffix);
                _fs.Directory.Move(snapshot, snapshot + DeletingSuffix);
                FinishDeleting(snapshot);
                _logger(Messages.Format(_msg.Transfer.RestoreDone, _lineNo, targetPath));

                // 8. 取り消しで本番から外れたファイル
                if (rolledBack != null) LeaveOrTidyRolledBack(snapshot, rolledBack, targetPath, releasePath, isHandled);
                TidyMarks(snapshot);
                return true;
            }
        }

        /// <summary>
        /// 取り消し（RestoreSnapshot）をしてから、空になった配置のリリース番号のフォルダを消す。取り消し済みで何もしなかったら false。
        /// </summary>
        /// <remarks>使用中の印（〇〇.lock）はフォルダの中にあり、閉じるまで空にならないので、閉じた後のここで消す。</remarks>
        private bool Restore(string backupRoot, string targetPath)
        {
            bool restored = RestoreSnapshot(backupRoot, targetPath);
            DeleteEmptyReleaseFolder(_fs, _config, backupRoot);
            return restored;
        }

        /// <summary>
        /// 取り消し・確定の最後に、もう要らない印と書きかけを片付ける（前回がその手前で落ちていても、ここで片付く）。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>書きかけの印（〇〇.path.tmp など。DurableFile の途中で落ちた）：いつでも消す</item>
        /// <item>バックアップがなくなったら（状態 A・D）：〇〇.release（配置の取り消しにだけ使う）と、作りかけのバックアップ（〇〇.tmp）を消す</item>
        /// <item>適用済みの印もなければ（状態 A）：〇〇.path も消す。この本番のものは何も残らない。
        /// 確定済み（状態 D）では .path を残す（理由は CheckAndRecordSource）</item>
        /// </list>
        /// </remarks>
        private void TidyMarks(string snapshot)
        {
            foreach (string mark in new[] { SourcePathSuffix, DoneMarkSuffix, ReleaseMarkSuffix })
                DeleteFileIfExists(snapshot + mark + DurableFile.TempSuffix);
            if (_fs.Directory.Exists(snapshot)) return;

            DeleteFileIfExists(snapshot + ReleaseMarkSuffix);
            string unfinished = snapshot + DurableFile.TempSuffix;
            if (_fs.Directory.Exists(unfinished))
            {
                DeleteContents(unfinished, relative => true);
                _fs.Directory.Delete(unfinished, recursive: false);
            }
            if (!_fs.File.Exists(snapshot + DoneMarkSuffix)) DeleteFileIfExists(snapshot + SourcePathSuffix);
        }

        /// <summary>
        /// 取り消した後、取り消す直前の本番のコピー（rolledBack）と戻した後の本番を比べ、本番から外れたファイルだけを置き場所に残す。
        /// </summary>
        /// <remarks>
        /// <para>【外れたファイル】</para>
        /// <list type="bullet">
        /// <item>add：取り消す直前にはあったが、戻した後の本番にはない（リリースの後に増えたログや業務データなど）</item>
        /// <item>modify：どちらにもあるが、中身が違う（戻した後の本番は、リリース前の中身）</item>
        /// <item>数えないもの：触らない場所、空のフォルダ、配置で置いた新しい版のファイル（releasePath の同じ場所に同じ中身があるもの）</item>
        /// </list>
        /// <para>【手順】</para>
        /// <list type="number">
        /// <item>外れたファイルがなければ、rolledBack を片付けて終わり</item>
        /// <item>外れたファイルだけを「〇〇.left_日時.tmp」に、本番と同じ形でコピーする</item>
        /// <item>名前を「〇〇.left_日時」に変える（ここで確定）</item>
        /// <item>一覧「〇〇.left_日時.txt」を書く（LeftFiles の形式）</item>
        /// <item>rolledBack を片付ける</item>
        /// </list>
        /// <para>【理由】</para>
        /// <list type="bullet">
        /// <item>新しい版のファイルを数えないのは、リリースそのもので、取り消せば要らなくなるから（数えると、取り消すたびに新しい版のファイルが全部並ぶ）。
        /// 新しい版のフォルダが消えた・中身が変わったときは見分けられないので、数える（なくすより、聞く方を選ぶ）</item>
        /// <item>コピーしてから名前を変えるので、どこで落ちても、外れたファイルは rolledBack か置き場所のどちらかに丸ごと残る</item>
        /// <item>3 と 4 の間で落ちると、一覧のない置き場所が残る。中身は全部 unknown として聞くので、なくならない</item>
        /// <item>置き場所のパスは rolledBack より短い（名前の印が短い）ので、取り消しの事前チェックを通っていれば、長さで止まらない</item>
        /// </list>
        /// </remarks>
        private void LeaveOrTidyRolledBack(string snapshot, string rolledBack, string targetPath, string releasePath, Func<string, bool> isHandled)
        {
            var lines = new List<string>(); // 種類 \t 相対パス
            foreach (string file in _fs.Directory.GetFiles(rolledBack, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(rolledBack.Length).TrimStart('\\');
                if (!isHandled(relative)) continue;
                if (releasePath != null)
                {
                    string released = _fs.Path.Combine(releasePath, relative);
                    if (_fs.File.Exists(released) && HasSameContent(file, released)) continue; // 新しい版のファイル
                }
                string current = _fs.Path.Combine(targetPath, relative);
                if (!_fs.File.Exists(current))
                    lines.Add(LeftFiles.Added + "\t" + relative);
                else if (!HasSameContent(file, current))
                    lines.Add(LeftFiles.Changed + "\t" + relative);
            }

            // 1. 外れたファイルがない
            if (lines.Count == 0)
            {
                _fs.Directory.Move(rolledBack, rolledBack + DeletingSuffix);
                FinishDeleting(snapshot);
                _logger(Messages.Format(_msg.Transfer.RestoreNoLeftFiles, _lineNo));
                return;
            }

            // 2. .tmp にコピーする（前回の作りかけがあれば、消してから。同じ秒に2回取り消しても名前がぶつからないよう、必要なら連番を付ける）
            string left = AppendDateToFolderName(snapshot + LeftFiles.FolderMark);
            string tmp = left + TmpSuffix;
            if (_fs.Directory.Exists(tmp))
            {
                DeleteContents(tmp, relative => true);
                _fs.Directory.Delete(tmp, recursive: false);
            }
            foreach (string line in lines)
            {
                string relative = line.Split('\t')[1];
                string to = _fs.Path.Combine(tmp, relative);
                _fs.Directory.CreateDirectory(_fs.Path.GetDirectoryName(to));
                _fs.File.Copy(_fs.Path.Combine(rolledBack, relative), to, overwrite: true);
                DurableFile.Flush(_fs, to); // 5 で rolledBack を消すと、これが唯一のコピーになる
            }
            // 3. 名前を変えて確定する
            _fs.Directory.Move(tmp, left);
            // 4. 一覧
            var listLines = new List<string> { LeftFiles.TargetMark + "\t" + targetPath };
            listLines.AddRange(lines);
            DurableFile.WriteAllLines(_fs, left + LeftFiles.ListSuffix, listLines, new UTF8Encoding(false));
            // 5. 本番を丸ごとコピーしたものは、もう要らない
            _fs.Directory.Move(rolledBack, rolledBack + DeletingSuffix);
            FinishDeleting(snapshot);

            _logger(Messages.Format(_msg.Transfer.RestoreLeftFiles, _lineNo, lines.Count, left));
            foreach (string line in lines.Take(LeftFilesLogLimit))
            {
                string[] parts = line.Split('\t');
                string kind;
                if (parts[0] == LeftFiles.Added) kind = _msg.Transfer.LeftFileAdded;
                else kind = _msg.Transfer.LeftFileChanged;
                _logger(Messages.Format(_msg.Transfer.RestoreLeftFile, kind, _fs.Path.Combine(targetPath, parts[1])));
            }
            if (lines.Count > LeftFilesLogLimit)
                _logger(Messages.Format(_msg.Transfer.RestoreLeftMore, lines.Count - LeftFilesLogLimit, left + LeftFiles.ListSuffix));
        }

        /// <summary>
        /// 2つのファイルの中身が同じか（大きさが違えば違う。同じなら、先頭から比べる）。
        /// </summary>
        private bool HasSameContent(string path1, string path2)
        {
            if (_fs.FileInfo.New(path1).Length != _fs.FileInfo.New(path2).Length) return false;
            using (Stream stream1 = _fs.File.OpenRead(path1))
            using (Stream stream2 = _fs.File.OpenRead(path2))
            {
                var buffer1 = new byte[81920];
                var buffer2 = new byte[81920];
                while (true)
                {
                    int read1 = stream1.Read(buffer1, 0, buffer1.Length);
                    if (read1 == 0) return true;
                    int read2 = 0;
                    while (read2 < read1)
                    {
                        int read = stream2.Read(buffer2, read2, read1 - read2);
                        if (read == 0) return false;
                        read2 += read;
                    }
                    for (int i = 0; i < read1; i++)
                    {
                        if (buffer1[i] != buffer2[i]) return false;
                    }
                }
            }
        }

        private const string TmpSuffix = ".tmp";
        /// <summary>ログに1つずつ出すのは、ここまで（残りは件数と一覧のファイルを出す）</summary>
        private const int LeftFilesLogLimit = 20;

        /// <summary>
        /// 確定：リリースを「もう取り消さない」と決め、バックアップを消す（容量を空けるため）。消すものがなくて何もしなかったら false。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>バックアップは「〇〇.deleting」に名前を変えてから消す（名前の変更が確定点。消す途中で落ちても、中身の欠けたバックアップは残らない）</item>
        /// <item>本番と、本番から外れたファイル（〇〇.left_日時）には触らない（外れたファイルは、取り消しのときに残すか消すかを聞いている）</item>
        /// <item>配置の適用済みの印（.done）は残す（状態 D：確定済み）。印まで消すと、同じリリースをもう一度実行したときに、本番がもう一度入れ替わるため</item>
        /// <item>確定した後の取り消しは、バックアップがないので何もしない</item>
        /// </list>
        /// </remarks>
        /// <param name="backupRoot">バックアップ先のフォルダ（取り消し用の計画の転送元と同じ）</param>
        /// <param name="targetPath">バックアップした本番のフォルダ（取り消し用の計画の転送先と同じ）</param>
        private bool Finalize(string backupRoot, string targetPath)
        {
            string snapshot = SnapshotPath(backupRoot, targetPath);
            using (LockSnapshot(snapshot))
            {
                FinishDeleting(snapshot);
                if (!_fs.Directory.Exists(snapshot))
                {
                    TidyMarks(snapshot);
                    _logger(Messages.Format(_msg.Transfer.FinalizeNothing, _lineNo, targetPath));
                    return false;
                }
                CheckAndRecordSource(snapshot, targetPath);

                _fs.Directory.Move(snapshot, snapshot + DeletingSuffix);
                _logger(Messages.Format(_msg.Transfer.FinalizeDeleted, _lineNo, snapshot));
                FinishDeleting(snapshot);
                TidyMarks(snapshot);
                return true;
            }
        }

        /// <summary>
        /// 片付けの途中（〇〇.deleting、〇〇.rolledback_日時.deleting）が残っていれば、消す。どれも確定点（名前の変更）を過ぎているので、もう要らないもの。
        /// 取り消し・確定の最後に呼ぶほか、前回が片付けの途中で落ちた場合に備えて、配置・バックアップ・取り消し・確定の最初にも呼ぶ。
        /// </summary>
        private void FinishDeleting(string snapshot)
        {
            string parent = _fs.Path.GetDirectoryName(snapshot);
            if (!_fs.Directory.Exists(parent)) return;

            foreach (string deleting in _fs.Directory.GetDirectories(parent, _fs.Path.GetFileName(snapshot) + "*" + DeletingSuffix))
            {
                DeleteContents(deleting, relative => true);
                _fs.Directory.Delete(deleting, recursive: false);
            }
        }

        private const string DoneMarkSuffix = ".done";
        private const string ReleaseMarkSuffix = ".release"; // 配置で置いた新しい版のフォルダ（取り消すときに、新しい版のファイルを見分けるため）
        private const string DeletingSuffix = ".deleting";
        private const string SourcePathSuffix = ".path";
        private const string LockSuffix = ".lock";

        // Windows のパスの長さの上限（長いパスを有効にしていない、ふつうの設定の場合）
        public const int MaxFilePathLength = 259;   // ファイル
        public const int MaxFolderPathLength = 247; // フォルダ（中に短い名前のファイルを置ける余地を残す決まり）
        // バックアップの名前に付く、いちばん長いもの（取り消しのときの「〇〇.rolledback_日時_連番」。連番は2桁まで見込む）
        private const string LongestSuffix = ".rolledback_yyyyMMddHHmmss_99";
        public const string DeployHistoryFile = "deploy_history.log";

        /// <summary>
        /// 配置の転送元（…\リリース番号\配置するフォルダ）から、リリース番号（親フォルダの名前）を取り出す。
        /// </summary>
        public static string ReleaseIdOf(string sourceFullPath)
        {
            string parent = Path.GetDirectoryName(sourceFullPath.TrimEnd('\\'));
            if (parent == null) return ""; // ドライブ直下（C:\ など）には親フォルダがない
            return Path.GetFileName(parent);
        }

        /// <summary>
        /// 配置のバックアップ先のフォルダ（BackupDir\リリース番号）。取り消し用の計画を作るときにも使う。
        /// </summary>
        public static string DeployBackupRoot(AppConfig config, string releaseId)
        {
            return Path.Combine(ToFullPath(config.BackupDir, config), releaseId);
        }

        /// <summary>
        /// 配置のリリース番号のフォルダ（BackupDir\リリース番号）が空なら消す。取り消しの後と、外れたファイルを片付けた後に呼ぶ。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>アプリが作ったフォルダ（親が BackupDir）だけ。「バックアップ」の行の転送先は利用者が決めたフォルダなので、空でも消さない</item>
        /// <item>中身ごとではなく、空のフォルダだけを消す。調べた後にほかの実行が中に作っても、Windows が消すのを断るので、ほかのものは消えない（そのときは残す）</item>
        /// <item>ほかの PC の配置が「フォルダを作った直後、使用中の印を作る前」なら、あちらが本番に触る前にエラーで止まる。もう一度実行すれば通る</item>
        /// </list>
        /// </remarks>
        public static void DeleteEmptyReleaseFolder(IFileSystem fs, AppConfig config, string backupRoot)
        {
            string parent = fs.Path.GetDirectoryName(backupRoot.TrimEnd('\\'));
            if (parent == null || !IsSamePath(parent, ToFullPath(config.BackupDir, config))) return;
            if (!fs.Directory.Exists(backupRoot) || fs.Directory.EnumerateFileSystemEntries(backupRoot).Any()) return;
            try
            {
                fs.Directory.Delete(backupRoot, recursive: false);
            }
            catch (IOException)
            {
                // 調べた後に、ほかの実行が中に作った。空ではないので残す
            }
        }

        /// <summary>
        /// バックアップ先のフォルダの中で、対象フォルダのバックアップを置く場所。
        /// </summary>
        private string SnapshotPath(string backupRoot, string targetPath)
        {
            return _fs.Path.Combine(backupRoot, SnapshotName(targetPath));
        }

        /// <summary>
        /// 対象フォルダのパスから、バックアップの名前（SHA-256 の先頭12文字）を作る。
        /// 同じパスからは必ず同じ名前になる（大文字・小文字と、末尾の \ の違いは同じパスとみなす）。
        /// </summary>
        public static string SnapshotName(string targetFullPath)
        {
            string normalized = targetFullPath.TrimEnd('\\').ToUpperInvariant();
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                return BitConverter.ToString(hash).Replace("-", "").Substring(0, 12).ToLowerInvariant();
            }
        }

        /// <summary>
        /// 同じバックアップを、2つの実行（2台の PC から同じ共有フォルダへ、アプリを2つ起動、など）が同時に触らないように、
        /// 実行している間だけ「〇〇.lock」を、ほかから開けない形で開いておく。ほかの実行が開いていれば止める。
        /// 閉じると消える（DeleteOnClose）。アプリが落ちても Windows が閉じるので、「使用中」のまま残ることはない。
        /// </summary>
        private IDisposable LockSnapshot(string snapshot)
        {
            string lockFile = snapshot + LockSuffix;
            try
            {
                return _fs.FileStream.New(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                throw new TransferException(Messages.Format(_msg.Transfer.SnapshotInUse, snapshot));
            }
        }

        /// <summary>
        /// バックアップの隣に「〇〇.path」を書き、どのフォルダのバックアップかを残す。
        /// すでにあって別のフォルダが書かれていたら、名前がぶつかっているので止める（別のフォルダのバックアップで上書き・取り消しないため）。
        /// </summary>
        /// <remarks>
        /// <para>【いつ消すか】.done もバックアップもない（状態 A）ときだけ消す（取り消しの最後。TidyMarks）。
        /// 確定の後は .done だけが残る（状態 D）ので、.path は残す。消すと、同じ名前になった別の本番に同じリリースを配置したとき、
        /// ぶつかりに気づかず、他人の .done を見て「適用済み」と何もしないで終わってしまう（配置で .done より先にここを確かめるのはこのため）。</para>
        /// </remarks>
        private void CheckAndRecordSource(string snapshot, string targetPath)
        {
            string pathFile = snapshot + SourcePathSuffix;
            if (!_fs.File.Exists(pathFile))
            {
                DurableFile.WriteAllText(_fs, pathFile, targetPath, new UTF8Encoding(false));
                return;
            }

            string recorded = _fs.File.ReadAllText(pathFile).Trim();
            if (!IsSamePath(recorded, targetPath))
                throw new TransferException(Messages.Format(_msg.Transfer.SnapshotNameConflict, pathFile, recorded, targetPath));
        }

        /// <summary>
        /// バックアップや取り消しで作るパスが、Windows のパスの長さの上限に収まるかを、作り始める前に確かめる。
        /// folders の中身を、バックアップの名前でいちばん長くなるもの（〇〇.rolledback_日時_連番）の下に置いたとして計算する。
        /// 上限を超えるものがあれば、いちばん長いパスと、何文字超えるかを書いて止める。
        /// </summary>
        /// <param name="snapshot">バックアップのフォルダ（バックアップ先\ハッシュ）</param>
        /// <param name="include">バックアップされるものか（相対パスを受け取る）。触らない場所は計算に入れない</param>
        /// <param name="folders">バックアップされるフォルダ（ないものは飛ばす。初めての配置など）</param>
        private void CheckPathLength(string snapshot, Func<string, bool> include, params string[] folders)
        {
            string longestRoot = snapshot + LongestSuffix;

            // 作ることになるパスと、それぞれの上限（バックアップのフォルダ自体も含める）
            var planned = new List<(string Path, int Limit)> { (longestRoot, MaxFolderPathLength) };
            foreach (string folder in folders)
            {
                if (!_fs.Directory.Exists(folder)) continue;
                FolderTree tree = Walk(folder);
                foreach (string dir in tree.Dirs)
                {
                    string relative = GetRelativePath(folder, dir);
                    if (include(relative)) planned.Add((longestRoot + "\\" + relative, MaxFolderPathLength));
                }
                foreach (string file in tree.Files)
                {
                    string relative = GetRelativePath(folder, file);
                    if (include(relative)) planned.Add((longestRoot + "\\" + relative, MaxFilePathLength));
                }
            }

            // いちばん上限を超えているもの（超えていなければ、いちばん余裕がないもの）
            var worst = planned.OrderByDescending(p => p.Path.Length - p.Limit).First();
            int over = worst.Path.Length - worst.Limit;
            if (over > 0)
                throw new TransferException(Messages.Format(_msg.Transfer.PathTooLong, worst.Limit, over, worst.Path));
        }

        /// <summary>
        /// 配置の履歴を Logs\deploy_history.log に1行追記する。日付ごとのログと違い、古くなっても消さない。
        /// </summary>
        private void AppendDeployHistory(string record)
        {
            string logDir = ResolvePath(_config.LogDir);
            _fs.Directory.CreateDirectory(logDir);
            _fs.File.AppendAllText(_fs.Path.Combine(logDir, DeployHistoryFile), record + Environment.NewLine);
        }

        /// <summary>
        /// from の中身（include が true のもの）を、いったん tempDir にコピーし、最後までコピーできてから to という名前に変える。
        /// 途中で止まっても正式な名前のフォルダはできていないので、再実行したときに「バックアップ済み」と誤解することがない。
        /// 再実行したときに前回の tempDir が残っていれば、消してからコピーし直す。
        /// </summary>
        private void CopyFolderSafely(string from, string tempDir, string to, Func<string, bool> include)
        {
            if (_fs.Directory.Exists(tempDir))
            {
                // 前回のコピーが途中で止まっていた（中身はこのアプリが作ったものなので、全部消してよい）
                DeleteContents(tempDir, relative => true);
                _fs.Directory.Delete(tempDir, recursive: false);
            }
            CopyFolder(from, tempDir, include);
            _fs.Directory.Move(tempDir, to); // 同じフォルダの中なので名前の変更だけで済む（一瞬で終わり、途中の状態がない）
        }

        /// <summary>
        /// 消す予定のファイル（remove が true のもの）を、実際に消す前にすべて開いてみる。中身も更新日時も変えない。
        /// ほかのプログラムが使用中のものや、書き換える権限がないものがあれば、どのファイルか・なぜかを書いて止める。
        /// （開けるかどうかは、アクセス権を読んで判断するより、実際に開いてみる方が簡単で正確）
        /// </summary>
        private void CheckCanModify(string folder, Func<string, bool> remove)
        {
            foreach (string file in Walk(folder).Files)
            {
                if (!remove(GetRelativePath(folder, file))) continue;

                // 読み取り専用のファイルは、消すときに属性を外すので、ほかのプログラムが使っていないかだけを確かめる
                FileAccess access = FileAccess.ReadWrite;
                if (_fs.File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)) access = FileAccess.Read;
                try
                {
                    using (_fs.File.Open(file, FileMode.Open, access, FileShare.None)) { }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new TransferException(Messages.Format(_msg.Transfer.CannotModify, file, ex.Message));
                }
            }
        }

        /// <summary>
        /// ファイルがあれば消す（なければ何もしない）。
        /// </summary>
        private void DeleteFileIfExists(string path)
        {
            if (_fs.File.Exists(path)) _fs.File.Delete(path);
        }

        #endregion

        #region フォルダをたどる・コピーする・消す（全処理で共通）

        /// <summary>
        /// フォルダの下にあるフォルダとファイルの一覧（どちらもフルパス）。
        /// </summary>
        private class FolderTree
        {
            /// <summary>下の階層まで含めたフォルダ</summary>
            public List<string> Dirs { get; } = new List<string>();
            /// <summary>下の階層まで含めたファイル</summary>
            public List<string> Files { get; } = new List<string>();
        }

        /// <summary>
        /// folder の下にあるフォルダとファイルを、下の階層まで集める。フォルダをたどる処理は、すべてここを通す。
        /// リンクのフォルダ（ジャンクション・シンボリックリンク）の中には入らない。触らない場所と同じく避けて、ログに出す。
        /// （.NET Framework の GetFiles(AllDirectories) はリンクの先までたどるので、使うと、対象の外のファイルを
        ///   消したりコピーしたりしてしまう。リンクが輪になっていると、終わらなくなる）
        /// </summary>
        private FolderTree Walk(string folder)
        {
            var tree = new FolderTree();
            var pending = new Stack<string>();
            pending.Push(folder);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                foreach (string dir in _fs.Directory.GetDirectories(current))
                {
                    if (IsLink(_fs, dir))
                    {
                        if (_avoided.Add(dir)) _logger(Messages.Format(_msg.Transfer.LinkAvoided, _lineNo, dir));
                        continue;
                    }
                    tree.Dirs.Add(dir);
                    pending.Push(dir);
                }
                tree.Files.AddRange(_fs.Directory.GetFiles(current));
            }
            return tree;
        }

        /// <summary>
        /// フォルダが、リンク（ジャンクション・シンボリックリンクなど、別の場所を指すもの）か。
        /// </summary>
        private static bool IsLink(IFileSystem fileSystem, string dir)
        {
            return (fileSystem.File.GetAttributes(dir) & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
        }

        /// <summary>
        /// from の中身のうち、include が true のもの（相対パスで判断する）を、to へコピーする（同じ名前のファイルは上書き）。
        /// </summary>
        /// <remarks>
        /// 配置・バックアップ・取り消しだけで使う。コピーしたファイルは1つずつディスクまで書き切る（DurableFile。K5）。
        /// コピーの後には、必ず「元を消す」か「確定の印を書く」が続くため（バックアップ・取り消す直前の状態は唯一のコピーになり、
        /// 置いた新しい版・戻した旧版は、印やバックアップの片付けがその中身を保証する）。
        /// </remarks>
        private void CopyFolder(string from, string to, Func<string, bool> include)
        {
            _fs.Directory.CreateDirectory(to);
            FolderTree tree = Walk(from);
            foreach (string dir in tree.Dirs)
            {
                string relative = GetRelativePath(from, dir);
                if (include(relative)) _fs.Directory.CreateDirectory(_fs.Path.Combine(to, relative));
            }
            foreach (string file in tree.Files)
            {
                string relative = GetRelativePath(from, file);
                if (!include(relative)) continue;
                string destFile = _fs.Path.Combine(to, relative);
                // 含めないフォルダの中に、含めるものがある場合に備えて、親フォルダを作っておく
                _fs.Directory.CreateDirectory(_fs.Path.GetDirectoryName(destFile));
                _fs.File.Copy(file, destFile, overwrite: true);
                DurableFile.Flush(_fs, destFile);
            }
        }

        /// <summary>
        /// folder の中身のうち、remove が true のもの（相対パスで判断する）を消す。folder 自体は残す。
        /// フォルダは、中が空になったものだけを消す（残すものや触らない場所が入っているフォルダは消さない）。
        /// </summary>
        private void DeleteContents(string folder, Func<string, bool> remove)
        {
            FolderTree tree = Walk(folder);
            foreach (string file in tree.Files)
            {
                if (remove(GetRelativePath(folder, file))) DeleteFileEvenIfReadOnly(file);
            }
            // 深いフォルダから順に消す（親より先に子を空にするため）
            foreach (string dir in tree.Dirs.OrderByDescending(dir => dir.Length))
            {
                bool isEmpty = !_fs.Directory.EnumerateFileSystemEntries(dir).Any();
                if (isEmpty && remove(GetRelativePath(folder, dir))) _fs.Directory.Delete(dir, recursive: false);
            }
        }

        /// <summary>
        /// folder の中の空のフォルダを深い順に消し、最後に folder 自体も空なら消す。触らない場所は消さない。
        /// </summary>
        private void DeleteEmptyFolders(string folder)
        {
            foreach (string dir in Walk(folder).Dirs.OrderByDescending(dir => dir.Length))
            {
                if (!IsAvoided(dir) && !_fs.Directory.EnumerateFileSystemEntries(dir).Any()) _fs.Directory.Delete(dir, recursive: false);
            }
            if (!_fs.Directory.EnumerateFileSystemEntries(folder).Any()) _fs.Directory.Delete(folder, recursive: false);
        }

        /// <summary>
        /// ファイルを消す。読み取り専用の印が付いていれば、外してから消す。
        /// </summary>
        /// <remarks>
        /// 外すのは「読み取り専用」の印だけ。消す権限（アクセス権）がなければ消せず、UnauthorizedAccessException になる
        /// （配置と取り消しでは、本番を変える前に CheckCanModify で確かめているので、本番の途中では止まらない）。
        /// </remarks>
        private void DeleteFileEvenIfReadOnly(string filePath)
        {
            var attrs = _fs.File.GetAttributes(filePath);
            if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                _fs.File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
            _fs.File.Delete(filePath);
        }

        #endregion

        #region コピー・移動

        /// <summary>
        /// ファイル1つをコピー・移動する。転送先の書き方（フォルダか、ファイル名か）の解釈は DetermineDestFilePath で決める。
        /// </summary>
        private void TransferFile(TransferAction action, string srcPath, string destPath, bool addDate)
        {
            string destFile = DetermineDestFilePath(srcPath, destPath, addDate);

            // 同じファイルに移動すると「上書きのための削除」で元ファイルが消えてしまうため止める
            if (IsSamePath(srcPath, destFile))
                throw new TransferException(_msg.Transfer.SamePath);
            if (IsAvoided(destFile)) return;

            if (_fs.File.Exists(destFile))
                _logger(Messages.Format(_msg.Transfer.Overwrite, _lineNo, _fs.Path.GetFileName(destFile)));

            CopyOrMoveFile(action, srcPath, destFile);
        }

        /// <summary>
        /// フォルダをコピー・移動する。
        /// 「フォルダごと転送」なら転送先の中にフォルダを作り、「親フォルダを含めずに転送」なら中身だけを転送先に入れる。
        /// 移動のときは、最後に空になった転送元のフォルダを消す。
        /// </summary>
        private void TransferFolder(TransferAction action, string srcPath, string destPath, TransferMode mode, bool addDate)
        {
            string targetDir;
            if (mode == TransferMode.ExtractContents)
            {
                targetDir = destPath;
            }
            else
            {
                targetDir = _fs.Path.Combine(destPath, _fs.Path.GetFileName(srcPath.TrimEnd('\\')));
                if (addDate)
                {
                    targetDir = AppendDateToFolderName(targetDir);
                    _logger(Messages.Format(_msg.Transfer.FolderDate, _lineNo, _fs.Path.GetFileName(targetDir)));
                }
            }

            // 自分自身の中へコピーすると終わらなくなるため止める
            if (IsSamePath(targetDir, srcPath) || IsInside(targetDir, srcPath))
                throw new TransferException(_msg.Transfer.Conflict);
            if (IsAvoided(targetDir)) return;

            // 「親フォルダを含めずに転送」のときだけ、日付はファイル名に付ける
            bool addDateToFiles = mode == TransferMode.ExtractContents && addDate;

            _fs.Directory.CreateDirectory(targetDir);
            FolderTree tree = Walk(srcPath);
            foreach (string dir in tree.Dirs)
            {
                string targetSubDir = _fs.Path.Combine(targetDir, GetRelativePath(srcPath, dir));
                // 触らない場所は、転送元・転送先のどちらにあっても飛ばす
                if (IsAvoided(dir) || IsAvoided(targetSubDir)) continue;
                _fs.Directory.CreateDirectory(targetSubDir);
            }

            foreach (string file in tree.Files)
            {
                string targetFile = _fs.Path.Combine(targetDir, GetRelativePath(srcPath, file));
                if (IsAvoided(file) || IsAvoided(targetFile)) continue;

                if (addDateToFiles)
                    targetFile = AppendDateToFileName(targetFile);
                else if (_fs.File.Exists(targetFile))
                    _logger(Messages.Format(_msg.Transfer.Overwrite, _lineNo, _fs.Path.GetFileName(targetFile)));

                // 触らない場所の中のフォルダを飛ばしたときに備えて、親フォルダを作っておく
                _fs.Directory.CreateDirectory(_fs.Path.GetDirectoryName(targetFile));
                CopyOrMoveFile(action, file, targetFile);
            }

            // 移動の場合、空になった転送元のフォルダを消す。
            // 触らない場所やリンクのために残ったものがあれば、そのフォルダ（と転送元のフォルダ）は残る
            if (action == TransferAction.Move) DeleteEmptyFolders(srcPath);
        }

        /// <summary>
        /// ファイル1つをコピーまたは移動する。転送先に同じ名前があれば上書きする（移動は、先に転送先を消してから移す）。
        /// </summary>
        private void CopyOrMoveFile(TransferAction action, string from, string to)
        {
            if (action == TransferAction.Copy)
            {
                _fs.File.Copy(from, to, overwrite: true);
            }
            else
            {
                if (_fs.File.Exists(to)) _fs.File.Delete(to);
                DurableFile.Move(_fs, from, to); // 別のドライブへは、書き切ってから元を消す（F1）
            }
        }

        /// <summary>
        /// ファイルの転送先のパスを決める。
        /// 転送先が既存のフォルダか \ で終わるなら、その中の同じ名前。それ以外は、転送先そのものをファイル名として使う。
        /// 日付付与なら、名前に日時を付ける。
        /// </summary>
        private string DetermineDestFilePath(string srcFile, string destPath, bool addDate)
        {
            string targetPath;
            // 転送先が既存のフォルダ、または \ で終わっていれば「フォルダの中へ」入れる
            if (_fs.Directory.Exists(destPath) || destPath.EndsWith("\\"))
            {
                _fs.Directory.CreateDirectory(destPath);
                targetPath = _fs.Path.Combine(destPath, _fs.Path.GetFileName(srcFile));
            }
            else
            {
                // それ以外は「このファイル名で保存」とみなす
                string parentDir = _fs.Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parentDir)) _fs.Directory.CreateDirectory(parentDir);
                targetPath = destPath;
            }
            if (addDate) return AppendDateToFileName(targetPath);
            return targetPath;
        }

        #endregion

        #region 削除

        /// <summary>
        /// フォルダを、モード（丸ごと削除・親フォルダのみ残す・ファイルのみ削除）に合わせて消す。
        /// 触らない場所とリンクのフォルダは残す（それが入っているフォルダも、空にならないので残る）。
        /// </summary>
        private void DeleteFolder(string folderPath, TransferMode mode)
        {
            Func<string, bool> isDeleted = relative => !IsAvoided(_fs.Path.Combine(folderPath, relative));
            switch (mode)
            {
                case TransferMode.DeleteAll:
                    DeleteContents(folderPath, isDeleted);
                    if (!_fs.Directory.EnumerateFileSystemEntries(folderPath).Any()) _fs.Directory.Delete(folderPath, recursive: false);
                    break;
                case TransferMode.DeleteKeepParent:
                    DeleteContents(folderPath, isDeleted);
                    break;
                case TransferMode.DeleteFilesOnly:
                    foreach (string file in Walk(folderPath).Files)
                    {
                        if (isDeleted(GetRelativePath(folderPath, file))) DeleteFileEvenIfReadOnly(file);
                    }
                    break;
                default:
                    throw new TransferException(_msg.Input.ModeInvalid);
            }
        }

        #endregion

        #region パスの扱い

        /// <summary>
        /// 入力されたパス（前後の " や相対パスも可）を、絶対パスにそろえる。相対パスはアプリ（exe）のフォルダ基準。
        /// パスの解釈は、ここ1か所で決める（取り消し用の計画を作るときも同じ解釈にするため）。
        /// </summary>
        public static string ToFullPath(string path, AppConfig config)
        {
            return Path.GetFullPath(config.GetFullPath(path.Trim().Trim('"')));
        }

        /// <summary>
        /// 入力されたパスを絶対パスにする。空なら止める。
        /// </summary>
        private string ResolvePath(string path)
        {
            if (path == null || path.Trim().Trim('"').Length == 0)
                throw new TransferException(_msg.Transfer.PathEmpty);
            return ToFullPath(path, _config);
        }

        /// <summary>
        /// path か、その途中のフォルダがリンク（ジャンクション・シンボリックリンク）なら、TransferException で止める。
        /// </summary>
        private void RejectLinkedPath(string path)
        {
            string link = FindLinkedFolder(_fs, path);
            if (link != null) throw new TransferException(Messages.Format(_msg.Transfer.PathThroughLink, link));
        }

        /// <summary>
        /// path か、その途中のフォルダのうち、最初に見つかったリンク（ジャンクション・シンボリックリンク）のフォルダを返す。なければ null。
        /// リンクかどうかの判定はここ1か所で決める（行の転送元・転送先と、起動時の設定のパスで同じ判定にするため）。
        /// </summary>
        /// <remarks>
        /// <para>【理由】触らない場所や重なりの判定は、パスの文字で比べる。リンクを通したパス（例：C:\link が C:\Windows を指す）は、
        /// 文字では別の場所に見えるので、判定をすり抜けてしまう。リンク先を調べて実際のパスに直すことは、.NET Framework では
        /// Windows の API を直接呼ぶ必要があり、偽物のファイルシステムで確かめられないので、リンクを通したパスは受け付けない。</para>
        /// <para>【調べるもの】フォルダだけ。まだないフォルダは調べない（リンクではありえないため）。
        /// 同じ印（ReparsePoint）の付くマウントポイントとクラウド同期のフォルダも、リンクとして扱う。</para>
        /// <para>【調べないもの】ファイルのリンク（同じ印が、ファイルサーバーの重複除去や階層化のファイルにも付くため）。
        /// UNC パスと割り当てたドライブ文字・subst のドライブは、同じ場所でも別のパスとして扱う。</para>
        /// </remarks>
        public static string FindLinkedFolder(IFileSystem fileSystem, string path)
        {
            for (string current = path; current != null; current = fileSystem.Path.GetDirectoryName(current))
            {
                if (fileSystem.Directory.Exists(current) && IsLink(fileSystem, current))
                    return current.TrimEnd('\\');
            }
            return null;
        }

        /// <summary>
        /// path が触らない場所（forbidden_paths.txt に書いた場所か、その中）なら true。どの処理でも、true のものには触らない。
        /// 今の行で初めて当たった触らない場所は、ログに1行出す（ファイルごとに出すと、ログがとても長くなるため）。
        /// </summary>
        private bool IsAvoided(string path)
        {
            foreach (string forbidden in _config.ForbiddenPaths)
            {
                if (IsSamePath(path, forbidden) || IsInside(path, forbidden))
                {
                    if (_avoided.Add(forbidden)) _logger(Messages.Format(_msg.Transfer.Avoided, _lineNo, forbidden));
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// path が folders のどれかか、その中にあれば true。
        /// </summary>
        private static bool IsUnderAny(string path, IEnumerable<string> folders)
        {
            return folders.Any(folder => IsSamePath(path, folder) || IsInside(path, folder));
        }

        /// <summary>
        /// 2つのパスが同じ場所を指しているか（大文字・小文字と、末尾の \ は区別しない）。
        /// </summary>
        private static bool IsSamePath(string a, string b)
        {
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// path が folder の中（下の階層）にあるか。folder 自身は含まない。
        /// </summary>
        private static bool IsInside(string path, string folder)
        {
            return path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// root から見た相対パスを返す（例：root が C:\A、fullPath が C:\A\B\c.txt なら B\c.txt）。
        /// </summary>
        private static string GetRelativePath(string root, string fullPath)
        {
            return fullPath.Substring(root.TrimEnd('\\').Length).TrimStart('\\');
        }

        /// <summary>
        /// ファイル名の後ろに、行を始めた日時を付けたパスを返す（例：a.txt → a_20261011153000.txt）。
        /// 同じ名前がすでにあれば _1、_2 … と連番を付ける。
        /// </summary>
        private string AppendDateToFileName(string filePath)
        {
            string dir = _fs.Path.GetDirectoryName(filePath);
            if (dir == null) dir = ""; // ドライブ直下などで親フォルダがないとき
            string name = _fs.Path.GetFileNameWithoutExtension(filePath);
            string ext = _fs.Path.GetExtension(filePath);
            string dateStr = _rowTime.ToString("yyyyMMddHHmmss");
            string newPath = _fs.Path.Combine(dir, $"{name}_{dateStr}{ext}");
            int counter = 1;
            while (_fs.File.Exists(newPath))
            {
                newPath = _fs.Path.Combine(dir, $"{name}_{dateStr}_{counter}{ext}");
                counter++;
            }
            return newPath;
        }

        /// <summary>
        /// フォルダ名の後ろに、行を始めた日時を付けたパスを返す（例：Data → Data_20261011153000）。
        /// 同じ名前がすでにあれば _1、_2 … と連番を付ける。
        /// </summary>
        private string AppendDateToFolderName(string dirPath)
        {
            string parent = _fs.Path.GetDirectoryName(dirPath);
            if (parent == null) parent = ""; // ドライブ直下などで親フォルダがないとき
            string name = _fs.Path.GetFileName(dirPath);
            string dateStr = _rowTime.ToString("yyyyMMddHHmmss");
            string newPath = _fs.Path.Combine(parent, $"{name}_{dateStr}");
            int counter = 1;
            while (_fs.Directory.Exists(newPath))
            {
                newPath = _fs.Path.Combine(parent, $"{name}_{dateStr}_{counter}");
                counter++;
            }
            return newPath;
        }

        #endregion
    }
}
