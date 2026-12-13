using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileTransfer2
{
    /// <summary>
    /// リリース用の計画（バックアップ・配置だけでできたもの）から、取り消すための計画（取り消し）を作る。
    ///
    ///   リリース用                                      取り消し用（逆の順番）
    ///   1. バックアップ D:\BizAppData → D:\ReleaseBackup\v1.2.0     2. 取り消し BackupDir\v1.2.0 → D:\App
    ///   2. 配置 Release\v1.2.0\App → D:\App                 1. 取り消し D:\ReleaseBackup\v1.2.0 → D:\BizAppData
    ///
    /// コピー・移動・削除は取り消せないので、1行でも混ざっていたら作らない
    /// （中途半端な取り消し用の計画があると、「完全に戻せる」と誤解されるため）。
    /// 画面ではタブを分けているので混ざらないが、ここでも確かめておく（TSV を手で書いた場合など）。
    /// </summary>
    public static class RestorePlan
    {
        /// <summary>
        /// 取り消し用の計画を作る。作れない（バックアップ・配置以外の行や入力エラーがある、行がない）ときは null。
        /// </summary>
        public static List<TransferTask> Create(IList<TransferTask> tasks, AppConfig config)
        {
            if (tasks.Count == 0) return null;

            var restoreTasks = new List<TransferTask>();
            // 後の行から順に戻す（同じフォルダを複数の行で扱っていても、正しい順番で元に戻るように）
            foreach (TransferTask task in Enumerable.Reverse(tasks))
            {
                bool canRestore = (task.Action == TransferAction.Backup || task.Action == TransferAction.Deploy) && task.Validate(config, PlanKind.Release) == null;
                if (!canRestore) return null;

                if (task.Action == TransferAction.Backup)
                {
                    // バックアップ：転送先（バックアップ先）から、転送元へ戻す
                    restoreTasks.Add(NewRestore(task.Destination, task.Source));
                }
                else
                {
                    // 配置：BackupDir\リリース番号 から、配置先へ戻す
                    string releaseId = FileTransferEngine.ReleaseIdOf(ToFullPath(task.Source, config));
                    if (string.IsNullOrEmpty(releaseId)) return null;
                    restoreTasks.Add(NewRestore(FileTransferEngine.DeployBackupRoot(config, releaseId), task.Destination));
                }
            }
            return restoreTasks;
        }

        /// <summary>
        /// 実際に実行した行から、取り消し用の計画を作る（実行した後でプロファイルを編集しても、実行した内容を戻せるように）。
        /// 戻す元のバックアップがない行は入れない（バックアップのコピーの途中で止まった行など。本番は変わっていないので戻す必要がなく、
        /// 入れておくと、取り消しのときにその行のエラーで止まって、ほかの行を戻せなくなるため）。
        /// 作れない（バックアップ・配置以外の行がある、戻すものがない）ときは null。
        /// </summary>
        /// <param name="executedTasks">実行した行（入力エラーで実行しなかった行と、未実行の行は含めない）</param>
        /// <param name="directoryExists">フォルダがあるか（テストでは偽物に差し替える）</param>
        public static List<TransferTask> CreateFromExecuted(IList<TransferTask> executedTasks, AppConfig config, Func<string, bool> directoryExists)
        {
            List<TransferTask> restoreTasks = Create(executedTasks, config);
            if (restoreTasks == null) return null;

            List<TransferTask> withBackup = restoreTasks.Where(task => directoryExists(SnapshotOf(task, config))).ToList();
            if (withBackup.Count == 0) return null;
            return withBackup;
        }

        /// <summary>
        /// 実行した内容から作る取り消し用の計画の保存先（例：プロファイル Release → RestorePlansDir\Release_20261013153000.tsv）。
        /// 実行するたびに別のファイルにする（前の実行の取り消し用を上書きしない）。
        /// </summary>
        public static string PathForExecuted(string restorePlansDir, string profileName, DateTime now)
        {
            return Path.Combine(restorePlansDir, $"{profileName}_{now:yyyyMMddHHmmss}.tsv");
        }

        /// <summary>
        /// 取り消すものが、まだ残っているか（どれかの行のバックアップが、まだあるか）。
        /// 取り消しが終わるとバックアップは片付けられるので、全部なくなった計画は使い終わったもの（本番から外れたファイルの扱いが決まっていれば、完了として消す）。
        /// 途中で失敗した計画は、残りの行のバックアップがあるので true（もう一度実行すれば、残りを取り消す）。
        /// </summary>
        /// <param name="directoryExists">フォルダがあるか（テストでは偽物に差し替える）</param>
        public static bool HasAnythingToUndo(IList<TransferTask> restoreTasks, AppConfig config, Func<string, bool> directoryExists)
        {
            return restoreTasks.Any(task => directoryExists(SnapshotOf(task, config)));
        }

        /// <summary>
        /// 取り消し用の計画を、新しい順に並べる。名前の末尾の日時（〇〇_yyyyMMddHHmmss）で決める
        /// （ファイルの更新日時は、コピーなどで変わることがあるため使わない）。日時の付いていない名前は最後に回す。
        /// </summary>
        public static List<string> NewestFirst(IEnumerable<string> planNames)
        {
            return planNames.OrderByDescending(TimestampOf).ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// 計画の名前（プロファイル名_yyyyMMddHHmmss）を、プロファイル名と、表示用の日時（yyyy/MM/dd HH:mm:ss）に分ける。
        /// 日時が付いていない名前は、名前をそのままプロファイル名にし、日時は "" にする。
        /// </summary>
        public static void SplitName(string planName, out string profile, out string time)
        {
            string stamp = TimestampOf(planName);
            if (stamp == "")
            {
                profile = planName;
                time = "";
                return;
            }
            profile = planName.Substring(0, planName.Length - stamp.Length - 1);
            time = $"{stamp.Substring(0, 4)}/{stamp.Substring(4, 2)}/{stamp.Substring(6, 2)} {stamp.Substring(8, 2)}:{stamp.Substring(10, 2)}:{stamp.Substring(12, 2)}";
        }

        /// <summary>
        /// 計画の名前の末尾の日時（14桁）。付いていなければ ""（いちばん古い扱い）。
        /// </summary>
        private static string TimestampOf(string planName)
        {
            int index = planName.LastIndexOf('_');
            if (index < 0) return "";
            string stamp = planName.Substring(index + 1);
            if (stamp.Length != 14 || !stamp.All(char.IsDigit)) return "";
            return stamp;
        }

        /// <summary>
        /// 取り消し用の計画の1行から、確定（バックアップを消す）の行を作る。転送元・転送先は取り消しと同じ。
        /// </summary>
        public static TransferTask FinalizeTaskOf(TransferTask restoreTask)
        {
            return new TransferTask { Action = TransferAction.Finalize, Source = restoreTask.Source, Destination = restoreTask.Destination, Mode = TransferMode.FinalizeBackup };
        }

        /// <summary>
        /// 取り消し用の計画の1行が使う、バックアップのフォルダ。
        /// 確定の確認で、消す容量を出すのに使う。
        /// </summary>
        public static string BackupFolderOf(TransferTask restoreTask, AppConfig config)
        {
            return SnapshotOf(restoreTask, config);
        }

        /// <summary>
        /// 取り消し用の計画の1行について、取り消しで本番から外れたファイルの置き場所。なければ空。
        ///   ・〇〇.left_日時：取り消しのときに、外れたファイルだけを元のパスの形で置いたもの（作りかけの .tmp も、中身があるので含める）
        ///   ・〇〇.rolledback_日時：取り消しの途中で落ちて残った、取り消す直前の本番のコピー（中に要るものがあるかもしれないので、同じように聞く）
        /// 外れたファイルがあるときだけ残っている（なければ、取り消しの最後に片付けている）。
        /// </summary>
        public static List<string> RolledBackFoldersOf(TransferTask restoreTask, AppConfig config)
        {
            string snapshot = SnapshotOf(restoreTask, config);
            string root = Path.GetDirectoryName(snapshot);
            if (!Directory.Exists(root)) return new List<string>();
            string name = Path.GetFileName(snapshot);
            return Directory.GetDirectories(root, name + FileTransferEngine.LeftFolderMark + "_*")
                            .Concat(Directory.GetDirectories(root, name + ".rolledback_*"))
                            .Where(dir => !dir.EndsWith(".deleting", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(dir => dir, StringComparer.OrdinalIgnoreCase)
                            .ToList();
        }

        /// <summary>
        /// 取り消しで本番から外れたファイルの一覧（残すか消すかを聞く画面に出す1行ずつ）。
        /// 取り消しのときに作った一覧（〇〇.left_日時.txt）を読む。一覧がなければ（取り消しの途中で落ちたなど）、
        /// フォルダの中のファイルを全部「unknown（確かめていない）」として出す（要るかどうか分からないため）。
        /// </summary>
        public static List<string> LeftFileLinesOf(string rolledBackFolder, TransferTask restoreTask, AppConfig config, Messages msg)
        {
            string target = ToFullPath(restoreTask.Destination, config);
            var result = new List<string>();
            string listPath = rolledBackFolder + FileTransferEngine.LeftFilesSuffix;
            if (File.Exists(listPath))
            {
                // 1行目 #base：置き場所の中で、元のパスを付けた部分（D\App など。付けていなければ空）
                string baseFolder = "";
                foreach (string line in File.ReadAllLines(listPath))
                {
                    string[] parts = line.Split('\t');
                    if (parts.Length != 2) continue;
                    if (parts[0] == FileTransferEngine.LeftFilesBaseMark)
                    {
                        baseFolder = parts[1];
                        continue;
                    }
                    string kind;
                    if (parts[0] == FileTransferEngine.LeftFileAdded) kind = msg.Transfer.LeftFileAdded;
                    else kind = msg.Transfer.LeftFileChanged;
                    result.Add(Messages.Format(msg.Ui.LeftFileLine, kind, Path.Combine(target, parts[1]), Path.Combine(rolledBackFolder, baseFolder, parts[1])));
                }
                return result;
            }
            foreach (string file in Directory.GetFiles(rolledBackFolder, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(rolledBackFolder.Length).TrimStart('\\');
                // 〇〇.left_日時 の中は、元のパスの形（D\App\…）になっているので、元の場所を出すときは外す
                string prefix = FileTransferEngine.OriginalPathFolder(target) + "\\";
                if (relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) relative = relative.Substring(prefix.Length);
                result.Add(Messages.Format(msg.Ui.LeftFileLine, msg.Transfer.LeftFileUnknown, Path.Combine(target, relative), file));
            }
            return result;
        }

        /// <summary>
        /// 取り消し用の計画の行について、取り消しで本番から外れたファイルの置き場所を集める（置き場所ごとに1つ）。
        /// 同じリリース・同じ本番の行が、別の計画にもあることがある（取り消して、もう一度配置して、また取り消した）ので、同じ置き場所は1回だけ。
        /// </summary>
        public static List<LeftFolder> LeftFoldersOf(IEnumerable<TransferTask> restoreTasks, AppConfig config)
        {
            var result = new List<LeftFolder>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (TransferTask task in restoreTasks)
            {
                foreach (string folder in RolledBackFoldersOf(task, config))
                {
                    if (seen.Add(folder)) result.Add(new LeftFolder { Folder = folder, Task = task, Target = ToFullPath(task.Destination, config) });
                }
            }
            return result;
        }

        /// <summary>
        /// 置き場所の中のファイルと、残す先での相対パス（元のパスの形：D\App\Logs\a.log）の組。
        /// 〇〇.left_日時 の中は、ふつうはもう元のパスの形になっている。なっていないもの（長すぎて付けなかった、途中で落ちて残った 〇〇.rolledback_日時）は、ここで付ける。
        /// </summary>
        public static List<Tuple<string, string>> LeftFilesIn(LeftFolder left)
        {
            string prefix = FileTransferEngine.OriginalPathFolder(left.Target);
            var result = new List<Tuple<string, string>>();
            foreach (string file in Directory.GetFiles(left.Folder, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(left.Folder.Length).TrimStart('\\');
                if (!relative.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase)) relative = Path.Combine(prefix, relative);
                result.Add(Tuple.Create(file, relative));
            }
            return result;
        }

        /// <summary>
        /// 本番から外れたファイルを「残す」ときの移す先（LeftFilesDir\取り消した日時。まだないフォルダ）。
        /// 新しいフォルダにするので、前に残したものとぶつからない（同じ秒なら連番を付ける）。
        /// </summary>
        public static string NewLeftFilesDestination(AppConfig config, DateTime now)
        {
            string root = config.GetFullPath(config.LeftFilesDir);
            string path = Path.Combine(root, now.ToString("yyyyMMdd_HHmmss"));
            for (int counter = 2; Directory.Exists(path) || File.Exists(path); counter++)
                path = Path.Combine(root, now.ToString("yyyyMMdd_HHmmss") + "_" + counter);
            return path;
        }

        /// <summary>
        /// 本番から外れたファイルを、残す先（destination。NewLeftFilesDestination で作った、まだないフォルダ）に移し、
        /// 空になった置き場所と一覧を消す。移した数を返す。
        /// 置く場所は、ふつうは元のパスの形（destination\D\App\Logs\a.log）。パスが長すぎて置けない本番の分は、
        /// destination\〇〇（バックアップと同じ英数字12桁）\Logs\a.log に置き、元の場所を destination\〇〇.txt に書く
        /// （それでも長すぎるファイルは、〇〇\連番_ファイル名 にする）。止まったり、なくなったりするより、置き方を変える方を選ぶ。
        /// 移す前に、全部のファイルの置き場所を決めておく。残す先そのものが長すぎて置けないときは、何も移さずに例外を投げる。
        /// 置き場所を書いた一覧は、移す前に書く（途中で落ちても、移したものの元の場所が分かる。移していないものは、次に起動したときにまた聞く）。
        /// </summary>
        public static int MoveLeftFiles(IEnumerable<LeftFolder> folders, string destination, Messages msg)
        {
            // 残す先そのものが長すぎないか（いちばん短い置き方 destination\〇〇\連番.拡張子 でも置けないなら、何もしない）
            string shortest = Path.Combine(destination, new string('x', 12), "99999_x.xxxxxxxxxx");
            if (!FitsPathLength(shortest))
                throw new PathTooLongException(Messages.Format(msg.Profile.LeftFilesDestTooLong, destination));

            var moves = new List<Tuple<string, string>>();               // 置き場所のファイル → 移す先
            var notes = new Dictionary<string, List<string>>();          // 元の場所を書く一覧 → 行（置いた場所\t元の場所）
            var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LeftFolder left in folders)
            {
                string prefix = FileTransferEngine.OriginalPathFolder(left.Target);
                string id = FileTransferEngine.SnapshotName(left.Target);
                List<Tuple<string, string>> files = LeftFilesIn(left);
                // この本番の分が、どれも元のパスの形で置けるか（置けないものが1つでもあれば、この本番の分は全部 〇〇\… に置く。分かれると探しにくいため）
                bool asOriginal = files.All(file => FitsPathLength(Path.Combine(destination, file.Item2)) && !planned.Contains(Path.Combine(destination, file.Item2)));
                foreach (Tuple<string, string> file in files)
                {
                    string to = Path.Combine(destination, file.Item2);
                    if (!asOriginal)
                    {
                        string relative = file.Item2.Substring(prefix.Length).TrimStart('\\'); // 本番の中での場所（Logs\a.log）
                        to = Path.Combine(destination, id, relative);
                        if (!FitsPathLength(to) || planned.Contains(to))
                            to = Path.Combine(destination, id, (moves.Count + 1) + "_" + Path.GetFileName(relative));
                        if (!FitsPathLength(to))
                            to = Path.Combine(destination, id, (moves.Count + 1) + ShortExtension(relative));
                        string note = Path.Combine(destination, id + ".txt");
                        if (!notes.ContainsKey(note)) notes[note] = new List<string>();
                        notes[note].Add(to.Substring(destination.Length + 1) + "\t" + Path.Combine(left.Target, relative));
                    }
                    planned.Add(to);
                    moves.Add(Tuple.Create(file.Item1, to));
                }
            }

            Directory.CreateDirectory(destination);
            foreach (KeyValuePair<string, List<string>> note in notes)
            {
                var noteLines = new List<string> { msg.Profile.LeftFilesNoteHeader };
                noteLines.AddRange(note.Value);
                File.WriteAllLines(note.Key, noteLines, new System.Text.UTF8Encoding(false));
            }
            foreach (Tuple<string, string> move in moves)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(move.Item2));
                File.Move(move.Item1, move.Item2);
            }
            foreach (LeftFolder left in folders) DeleteLeftFolder(left);
            return moves.Count;
        }

        /// <summary>
        /// パスの長さが、.NET Framework で扱える長さに収まるか（ファイルは 259 文字、入れるフォルダは 247 文字まで）。
        /// </summary>
        private static bool FitsPathLength(string filePath)
        {
            return filePath.Length <= FileTransferEngine.MaxFilePathLength && Path.GetDirectoryName(filePath).Length <= FileTransferEngine.MaxFolderPathLength;
        }

        /// <summary>
        /// 拡張子（短いものだけ。長すぎる拡張子は付けない）。
        /// </summary>
        private static string ShortExtension(string path)
        {
            string extension = Path.GetExtension(path);
            return extension.Length <= 11 ? extension : "";
        }

        /// <summary>
        /// 本番から外れたファイルを、置き場所ごと消す。消した数を返す。
        /// </summary>
        public static int DeleteLeftFiles(IEnumerable<LeftFolder> folders)
        {
            int deleted = 0;
            foreach (LeftFolder left in folders)
            {
                deleted += Directory.GetFiles(left.Folder, "*", SearchOption.AllDirectories).Length;
                DeleteLeftFolder(left);
            }
            return deleted;
        }

        /// <summary>
        /// 置き場所（中のファイルも）と、その一覧を消す。読み取り専用のファイルも消せるよう、属性を戻してから消す。
        /// 一覧は、置き場所を消した後に消す（間で落ちても、残るのは一覧だけ。次の確定で消える）。
        /// </summary>
        private static void DeleteLeftFolder(LeftFolder left)
        {
            foreach (string file in Directory.GetFiles(left.Folder, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(left.Folder, true);
            string list = left.Folder + FileTransferEngine.LeftFilesSuffix;
            if (File.Exists(list)) File.Delete(list);
        }

        /// <summary>
        /// フォルダの中のファイルの大きさの合計（バイト）。ないフォルダは 0。
        /// リンク（ジャンクションなど）の中には入らない（バックアップはリンクを避けて作っているので、ふつうは入っていない。念のため）。
        /// </summary>
        public static long FolderSize(string path)
        {
            var dir = new DirectoryInfo(path);
            if (!dir.Exists) return 0;

            long total = 0;
            foreach (FileInfo file in dir.GetFiles()) total += file.Length;
            foreach (DirectoryInfo child in dir.GetDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                total += FolderSize(child.FullName);
            }
            return total;
        }

        /// <summary>
        /// 大きさを、人が読みやすい形（KB・MB・GB）にする。
        /// </summary>
        public static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return $"{bytes / 1024.0 / 1024 / 1024:0.0} GB";
            if (bytes >= 1024L * 1024) return $"{bytes / 1024.0 / 1024:0.0} MB";
            return $"{bytes / 1024.0:0.0} KB";
        }

        /// <summary>
        /// 取り消しの行が戻す元にするバックアップのフォルダ（バックアップ先\対象フォルダのパスから作った名前）。エンジンと同じ場所を指す。
        /// </summary>
        private static string SnapshotOf(TransferTask restoreTask, AppConfig config)
        {
            string target = ToFullPath(restoreTask.Destination, config);
            return Path.Combine(ToFullPath(restoreTask.Source, config), FileTransferEngine.SnapshotName(target));
        }

        /// <summary>
        /// 取り消しの行を1つ作る。
        /// </summary>
        private static TransferTask NewRestore(string backupRoot, string target)
        {
            return new TransferTask { Action = TransferAction.Restore, Source = backupRoot, Destination = target, Mode = TransferMode.RestoreReplace };
        }

        /// <summary>
        /// 入力されたパスを絶対パスにする。解釈はエンジンと同じもの（FileTransferEngine.ToFullPath）を使う。
        /// </summary>
        private static string ToFullPath(string path, AppConfig config)
        {
            return FileTransferEngine.ToFullPath(path, config);
        }
    }

    /// <summary>
    /// 取り消しで本番から外れたファイルの置き場所1つ（〇〇.left_日時、または取り消しの途中で落ちて残った 〇〇.rolledback_日時）。
    /// </summary>
    public class LeftFolder
    {
        /// <summary>置き場所のフォルダ</summary>
        public string Folder { get; set; }
        /// <summary>取り消した行（取り消し用の計画の行）</summary>
        public TransferTask Task { get; set; }
        /// <summary>戻した本番のフォルダ（絶対パス）</summary>
        public string Target { get; set; }
    }
}
