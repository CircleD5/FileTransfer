using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Text;

namespace FileTransfer2
{
    /// <summary>
    /// 取り消しで本番から外れたファイル（リリースの後に増えた・変わったもの）を見つけ、残す・消す。
    /// </summary>
    /// <remarks>
    /// <para>【置き場所】取り消しのときにエンジンが作る（FileTransferEngine.LeaveOrTidyRolledBack）。</para>
    /// <code>
    /// バックアップ先\
    ///   53e1705b0c4c.left_20261213093000\      … 外れたファイル。中は本番と同じ形（Logs\a.log）
    ///   53e1705b0c4c.left_20261213093000.txt   … 一覧（1行目 #target、2行目から add / modify と相対パス）
    ///   53e1705b0c4c.rolledback_日時\           … 取り消しの途中で落ちて残った、取り消す直前の本番のコピー（一覧はない）
    /// </code>
    /// <para>【残す先】LeftFilesDir\取り消した日時\53e1705b0c4c\Logs\a.log と、元の本番のパスを書いた 53e1705b0c4c.txt。</para>
    /// <para>【理由】置き場所と残す先を、どちらも「英数字12桁の下は本番と同じ形」にそろえ、組み替えをなくした。
    /// 元のパスの形（D\App\…）で置くと長さで置けないことがあり、置き方の分岐が増えるため。元の場所は一覧と .txt で分かる。</para>
    /// </remarks>
    public class LeftFiles
    {
        /// <summary>外れたファイルの置き場所の名前に付ける印（〇〇.left_日時）</summary>
        public const string FolderMark = ".left";
        /// <summary>取り消しの作業用の、取り消す直前の本番のコピーの名前に付ける印（〇〇.rolledback_日時）</summary>
        public const string RolledBackMark = ".rolledback";
        /// <summary>一覧の拡張子（置き場所のフォルダ名 + .txt）</summary>
        public const string ListSuffix = ".txt";
        /// <summary>一覧の1行目の印（#target、タブ、戻した本番のパス）</summary>
        public const string TargetMark = "#target";
        /// <summary>一覧の種類：増えた</summary>
        public const string Added = "add";
        /// <summary>一覧の種類：変わった</summary>
        public const string Changed = "modify";

        private readonly AppConfig _config;
        private readonly IFileSystem _fs;

        /// <summary>
        /// 設定とファイルシステムを受け取る（テストでは偽物のファイルシステムに差し替えられる）。
        /// </summary>
        public LeftFiles(AppConfig config, IFileSystem fileSystem)
        {
            _config = config;
            _fs = fileSystem;
        }

        /// <summary>
        /// 取り消し用の計画の行について、外れたファイルの置き場所を集める。
        /// </summary>
        /// <remarks>
        /// 同じ本番の置き場所が、別の計画の行からも見えることがある（取り消して、もう一度配置して、また取り消した）ので、
        /// 同じ置き場所は1回だけ返す。作りかけ（.tmp）と片付けの途中（.deleting）は返さない。
        /// </remarks>
        public List<LeftFolder> Find(IEnumerable<TransferTask> restoreTasks)
        {
            var result = new List<LeftFolder>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (TransferTask task in restoreTasks)
            {
                string target = FileTransferEngine.ToFullPath(task.Destination, _config);
                string root = FileTransferEngine.ToFullPath(task.Source, _config);
                if (!_fs.Directory.Exists(root)) continue;

                string name = FileTransferEngine.SnapshotName(target);
                IEnumerable<string> folders = _fs.Directory.GetDirectories(root, name + FolderMark + "_*")
                    .Concat(_fs.Directory.GetDirectories(root, name + RolledBackMark + "_*"))
                    .Where(dir => !dir.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !dir.EndsWith(".deleting", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(dir => dir, StringComparer.OrdinalIgnoreCase);
                foreach (string folder in folders)
                {
                    if (seen.Add(folder)) result.Add(new LeftFolder { Folder = folder, Target = target });
                }
            }
            return result;
        }

        /// <summary>
        /// 画面に出す一覧（1件に1つ。「種類: 元の場所」と「今の置き場所」の2行）。
        /// </summary>
        /// <remarks>
        /// 一覧（.txt）があれば、その種類（add / modify）を出す。
        /// なければ（取り消しの途中で落ちた）、中のファイルを全部 unknown として出す（要るかどうか分からないため）。
        /// </remarks>
        public List<string> Describe(LeftFolder left, Messages msg)
        {
            var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 相対パス → 種類
            string list = left.Folder + ListSuffix;
            if (_fs.File.Exists(list))
            {
                foreach (string line in _fs.File.ReadAllLines(list, Encoding.UTF8))
                {
                    string[] parts = line.Split('\t');
                    if (parts.Length == 2 && parts[0] != TargetMark) kinds[parts[1]] = parts[0];
                }
            }

            var result = new List<string>();
            foreach (string file in FilesIn(left))
            {
                string relative = RelativeOf(left, file);
                string kind;
                if (!kinds.TryGetValue(relative, out kind)) kind = msg.Transfer.LeftFileUnknown;
                else if (kind == Added) kind = msg.Transfer.LeftFileAdded;
                else kind = msg.Transfer.LeftFileChanged;
                result.Add(Messages.Format(msg.Ui.LeftFileLine, kind, _fs.Path.Combine(left.Target, relative), file));
            }
            return result;
        }

        /// <summary>
        /// 「残す」ときの移す先（LeftFilesDir\取り消した日時）。まだないフォルダを返す。
        /// </summary>
        /// <remarks>毎回新しいフォルダにするので、前に残したものとぶつからない（同じ秒なら連番を付ける）。</remarks>
        public string NewDestination(DateTime now)
        {
            string root = _config.GetFullPath(_config.LeftFilesDir);
            string stamp = now.ToString("yyyyMMdd_HHmmss");
            string path = _fs.Path.Combine(root, stamp);
            for (int counter = 2; _fs.Directory.Exists(path) || _fs.File.Exists(path); counter++)
                path = _fs.Path.Combine(root, stamp + "_" + counter);
            return path;
        }

        /// <summary>
        /// 外れたファイルを destination（NewDestination で作った、まだないフォルダ）へ移し、空になった置き場所と一覧を消す。移した数を返す。
        /// </summary>
        /// <remarks>
        /// <para>【置き方】destination\〇〇（本番のパスから作った英数字12桁）\相対パス。元の本番のパスは destination\〇〇.txt に書く。
        /// 同じ本番の置き場所が2つあるとき（取り消しの途中で落ちた分など）は、2つ目から 〇〇_2 のように分ける。</para>
        /// <para>【長さ】移す前に、全部のパスの長さを確かめる。1つでも長すぎれば、何も移さずに PathTooLongException を投げる
        /// （置き場所にそのまま残り、次に起動したときにまた聞く。止まっても、なくならない）。</para>
        /// <para>【途中で落ちたとき】移していないものは置き場所に残り、次に起動したときにまた聞く（新しい日時のフォルダへ移る）。</para>
        /// </remarks>
        public int Keep(IList<LeftFolder> folders, string destination, Messages msg)
        {
            // 1. 全部の移す先を決め、長さを確かめる
            var moves = new List<Tuple<string, string>>();             // 置き場所のファイル → 移す先
            var notes = new List<Tuple<string, string>>();             // 〇〇.txt → 元の本番のパス
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LeftFolder left in folders)
            {
                string name = FileTransferEngine.SnapshotName(left.Target);
                for (int counter = 2; !usedNames.Add(name); counter++) name = FileTransferEngine.SnapshotName(left.Target) + "_" + counter;
                string folder = _fs.Path.Combine(destination, name);
                notes.Add(Tuple.Create(folder + ListSuffix, left.Target));
                foreach (string file in FilesIn(left))
                    moves.Add(Tuple.Create(file, _fs.Path.Combine(folder, RelativeOf(left, file))));
            }
            foreach (Tuple<string, string> move in moves)
            {
                int over = Math.Max(move.Item2.Length - FileTransferEngine.MaxFilePathLength,
                                    _fs.Path.GetDirectoryName(move.Item2).Length - FileTransferEngine.MaxFolderPathLength);
                if (over > 0) throw new PathTooLongException(Messages.Format(msg.Profile.LeftFilesDestTooLong, over, move.Item2));
            }

            // 2. 元の場所を書いてから（途中で落ちても、移したものの元の場所が分かる）、移す
            _fs.Directory.CreateDirectory(destination);
            foreach (Tuple<string, string> note in notes)
                DurableFile.WriteAllLines(_fs, note.Item1, new[] { msg.Profile.LeftFilesNoteHeader, note.Item2 }, new UTF8Encoding(false));
            foreach (Tuple<string, string> move in moves)
            {
                _fs.Directory.CreateDirectory(_fs.Path.GetDirectoryName(move.Item2));
                DurableFile.Move(_fs, move.Item1, move.Item2); // 移す先は新しいフォルダなので、同じ名前はない。別のドライブへは、書き切ってから元を消す
            }

            // 3. 空になった置き場所と一覧を消す
            foreach (LeftFolder left in folders) DeleteFolder(left);
            return moves.Count;
        }

        /// <summary>
        /// 外れたファイルを、置き場所ごと消す。消した数を返す。
        /// </summary>
        public int Delete(IList<LeftFolder> folders)
        {
            int deleted = 0;
            foreach (LeftFolder left in folders)
            {
                deleted += FilesIn(left).Count;
                DeleteFolder(left);
            }
            return deleted;
        }

        /// <summary>
        /// 置き場所の中のファイル（中のフォルダのものも）。
        /// </summary>
        private List<string> FilesIn(LeftFolder left)
        {
            return _fs.Directory.GetFiles(left.Folder, "*", SearchOption.AllDirectories).ToList();
        }

        /// <summary>
        /// 置き場所の中のファイルの、本番の中での場所（Logs\a.log）。
        /// </summary>
        private static string RelativeOf(LeftFolder left, string file)
        {
            return file.Substring(left.Folder.Length).TrimStart('\\');
        }

        /// <summary>
        /// 完了した計画が指していた、配置のリリース番号のフォルダが空で残っていれば消す。
        /// </summary>
        /// <remarks>
        /// ふつうは、取り消し・外れたファイルの片付けの最後に消えている。その最後の1つの手前で落ちると、
        /// 空のフォルダだけが残り、片付けるものがもうないので、ここで消す（落ちる場所を全部試すテストで見つけた）。
        /// 利用者が決めたバックアップ先は消さない（FileTransferEngine.DeleteEmptyReleaseFolder）。
        /// </remarks>
        public void DeleteEmptyReleaseFolders(IEnumerable<TransferTask> restoreTasks)
        {
            foreach (TransferTask task in restoreTasks)
                FileTransferEngine.DeleteEmptyReleaseFolder(_fs, _config, FileTransferEngine.ToFullPath(task.Source, _config));
        }

        /// <summary>
        /// 置き場所（中のファイルも）と、その一覧を消す。
        /// </summary>
        /// <remarks>
        /// <para>読み取り専用のファイルも消せるよう、属性を戻してから消す（権限がないものは消せず、例外になる）。</para>
        /// <para>一覧は置き場所の前に消す。間で落ちても、残るのは置き場所なので、次に起動したときにまた聞いて片付く
        /// （一覧がないので、種類は「分からない」と出る）。逆の順番だと、置き場所のない一覧が残り、Find に出てこないので二度と片付かない
        /// （落ちる場所を全部試すテストで見つけた）。</para>
        /// <para>最後に、配置のリリース番号のフォルダが空になっていれば消す（FileTransferEngine.DeleteEmptyReleaseFolder）。</para>
        /// <para>取り消しの途中で落ちて残った、置き場所の作りかけ（〇〇.left_日時.tmp）も消す。
        /// 中身は 〇〇.rolledback_日時 にも丸ごとあり、そちらを残す・消すと決めた時点で要らなくなるため。</para>
        /// </remarks>
        private void DeleteFolder(LeftFolder left)
        {
            string list = left.Folder + ListSuffix;
            if (_fs.File.Exists(list)) _fs.File.Delete(list);
            if (_fs.File.Exists(list + DurableFile.TempSuffix)) _fs.File.Delete(list + DurableFile.TempSuffix); // 一覧の書きかけ（書いている途中で落ちた）
            DeleteTree(left.Folder);

            string root = _fs.Path.GetDirectoryName(left.Folder);
            string name = FileTransferEngine.SnapshotName(left.Target);
            foreach (string unfinished in _fs.Directory.GetDirectories(root, name + FolderMark + "_*.tmp")) DeleteTree(unfinished);

            // 取り消しで外れたファイルがあると、配置のリリース番号のフォルダは、ここで初めて空になる
            FileTransferEngine.DeleteEmptyReleaseFolder(_fs, _config, root);
        }

        /// <summary>
        /// フォルダを中身ごと消す（読み取り専用のファイルは、属性を戻してから）。
        /// </summary>
        private void DeleteTree(string folder)
        {
            foreach (string file in _fs.Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) _fs.File.SetAttributes(file, FileAttributes.Normal);
            _fs.Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// 取り消しで本番から外れたファイルの置き場所1つ（〇〇.left_日時、または取り消しの途中で落ちて残った 〇〇.rolledback_日時）。
    /// </summary>
    public class LeftFolder
    {
        /// <summary>置き場所のフォルダ</summary>
        public string Folder { get; set; }
        /// <summary>戻した本番のフォルダ（絶対パス）</summary>
        public string Target { get; set; }
    }
}
