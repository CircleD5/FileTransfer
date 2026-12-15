using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FileTransfer2
{
    /// <summary>
    /// 取り消し用の計画（RestorePlansDir\プロファイル名_日時.tsv）を作る・読む・並べる。
    /// </summary>
    /// <remarks>
    /// <para>【例】リリース用の計画から、逆の順番の取り消し用の計画を作る。</para>
    /// <code>
    /// リリース用                                              取り消し用（逆の順番）
    /// 1. バックアップ D:\BizAppData → D:\ReleaseBackup\v1.2.0   2. 取り消し BackupDir\v1.2.0 → D:\App
    /// 2. 配置 Release\v1.2.0\App → D:\App                      1. 取り消し D:\ReleaseBackup\v1.2.0 → D:\BizAppData
    /// </code>
    /// <para>【決まり】コピー・移動・削除は取り消せないので、1行でも混ざっていたら作らない
    /// （中途半端な取り消し用の計画があると、「完全に戻せる」と誤解されるため）。
    /// 画面ではタブを分けているので混ざらないが、ここでも確かめる（TSV を手で書いた場合など）。</para>
    /// </remarks>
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
        /// 実行する前に、これから実行する行から、取り消し用の計画を作る（design.md 2-1 の K4「先に記録する」）。
        /// 作らない（新しくバックアップを作る行がない、バックアップ・配置以外の行がある）ときは null。
        /// </summary>
        /// <remarks>
        /// <para>【入れる行】入力エラーのない行のうち、今まだバックアップがない行だけ（この実行がバックアップを作る行）。</para>
        /// <list type="bullet">
        /// <item>入力エラーの行と、戻し方が決まらない行（リリース番号がない、パスが読めない）は、実行しても何も変えずに失敗するので入れない</item>
        /// <item>すでにバックアップがある行（前の実行で配置した・バックアップした）は、そのバックアップを作った前の計画が持ち主。
        /// 新しい計画にも入れると、いちばん新しい計画として先に取り消され、間に挟まった別のリリースより先に戻ってしまう（順番が狂う）</item>
        /// <item>入れた行が、実行の途中で止まって何もしなかったとしても、取り消しはバックアップがない行では何もしないので、害はない</item>
        /// </list>
        /// <para>【理由】実行した後で作ると、実行と保存の間で落ちたとき、本番は変わったのに取り消し用の計画がない、が起こる。
        /// もう一度実行しても「変更なし」になり、作り直せない。先に作れば、どこで落ちても取り消せる。</para>
        /// </remarks>
        /// <param name="directoryExists">フォルダがあるか（テストでは偽物に差し替える）</param>
        public static List<TransferTask> CreateBeforeRun(IList<TransferTask> tasks, AppConfig config, Func<string, bool> directoryExists)
        {
            var result = new List<TransferTask>();
            // 後の行から順に戻す（Create と同じ）
            foreach (TransferTask task in Enumerable.Reverse(tasks))
            {
                if (task.Validate(config, PlanKind.Release) != null) continue;
                try
                {
                    List<TransferTask> restore = Create(new[] { task }, config);
                    if (restore == null) continue;
                    if (!directoryExists(SnapshotOf(restore[0], config))) result.Add(restore[0]);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                {
                    // パスとして読めない：その行は実行しても失敗するだけで、何も変えない
                }
            }
            if (result.Count == 0) return null;
            return result;
        }

        /// <summary>
        /// 実行する前に作る取り消し用の計画の保存先（例：プロファイル Release → RestorePlansDir\Release_20261013153000.tsv）。
        /// 実行するたびに別のファイルにする（前の実行の取り消し用を上書きしない）。
        /// </summary>
        /// <remarks>
        /// <para>【順番はアプリが振る】名前の日時は、今ある計画（existingPlanNames。プロファイルは問わない）のいちばん新しいものより、必ず後にする。
        /// 同じ秒に終わったときや、PC の時計を戻したときは、いちばん新しいものの1秒後にする（design.md 2-1 の K3）。</para>
        /// <para>【理由】取り消しは、名前の日時で新しい順に並べ、いちばん上から実行する（NewestFirst）。
        /// 時計の日時をそのまま使うと、別のプロファイルが同じ秒に終わったときは並びがプロファイル名の順になり、時計を戻したときは逆になる。</para>
        /// <para>そのため、名前の日時は実際に実行を始めた時刻と少しずれることがある。実際の時刻はログに残る。</para>
        /// </remarks>
        /// <param name="existingPlanNames">今ある取り消し用の計画の名前（拡張子なし）</param>
        public static string PathForNewPlan(string restorePlansDir, string profileName, DateTime now, IEnumerable<string> existingPlanNames)
        {
            const string format = "yyyyMMddHHmmss";
            string stamp = now.ToString(format);
            string newest = existingPlanNames.Select(TimestampOf).Where(s => s != "").OrderByDescending(s => s, StringComparer.Ordinal).FirstOrDefault();
            if (newest != null && string.CompareOrdinal(newest, stamp) >= 0)
                stamp = DateTime.ParseExact(newest, format, CultureInfo.InvariantCulture).AddSeconds(1).ToString(format);
            return Path.Combine(restorePlansDir, $"{profileName}_{stamp}.tsv");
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
        /// RestorePlansDir の計画を、取り消しの履歴に使う形に分ける（ファイルは消さない。消すのは呼び出し元）。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item>取り消すものが残っている計画：Pending（新しい順）。読み込めない計画（ファイルが開けない、中のパスが読めない）も、
        /// 消さずにここに入れる（理由は Errors）。壊れた計画があっても、起動と履歴づくりは止めない</item>
        /// <item>取り消すものは残っていないが、本番から外れたファイルの扱いを決めていない計画：LeftTasks に行を入れる（答える前にアプリが落ちた）</item>
        /// <item>何も残っていない計画（取り消し・確定が終わり、外れたファイルの扱いも決まった）：Completed</item>
        /// </list>
        /// </remarks>
        public static PlanSet Classify(string restorePlansDir, AppConfig config, LeftFiles leftFiles, Func<string, bool> directoryExists)
        {
            var set = new PlanSet();
            var pending = new List<string>();
            foreach (string path in Directory.GetFiles(restorePlansDir, "*.tsv"))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                List<TransferTask> tasks;
                bool hasAnythingToUndo;
                bool hasLeftFiles;
                try
                {
                    tasks = TaskFile.Load(path);
                    // アプリが作る計画は、1行以上あり、全部が正しい取り消しの行。そうでなければ中身が壊れている（0 で埋まった、など）。
                    // 完了として消すと、指していたバックアップを取り消す手がかりがなくなるので、読み込めない計画として残す
                    if (tasks.Count == 0 || tasks.Any(task => task.Validate(config, PlanKind.Restore) != null))
                        throw new InvalidDataException(config.Msg.Profile.RestorePlanBroken);
                    hasAnythingToUndo = HasAnythingToUndo(tasks, config, directoryExists);
                    hasLeftFiles = !hasAnythingToUndo && leftFiles.Find(tasks).Count > 0;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is InvalidDataException)
                {
                    // ArgumentException・NotSupportedException：中のパスが読めない（中身が壊れている）。PathTooLongException は IOException の仲間
                    set.Errors.Add(Path.GetFileName(path) + ": " + ex.Message);
                    set.Tasks[name] = new List<TransferTask>();
                    pending.Add(name);
                    continue;
                }

                if (hasAnythingToUndo)
                {
                    set.Tasks[name] = tasks;
                    pending.Add(name);
                }
                else if (hasLeftFiles) set.LeftTasks.AddRange(tasks);
                else
                {
                    set.Completed.Add(path);
                    set.CompletedTasks.AddRange(tasks);
                }
            }
            set.Pending = NewestFirst(pending);
            return set;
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

        /// <summary>1 KB のバイト数</summary>
        private const long KB = 1024;
        /// <summary>1 MB のバイト数</summary>
        private const long MB = KB * 1024;
        /// <summary>1 GB のバイト数</summary>
        private const long GB = MB * 1024;

        /// <summary>
        /// 大きさを、人が読みやすい形（KB・MB・GB）にする。
        /// </summary>
        public static string FormatSize(long bytes)
        {
            if (bytes >= GB) return $"{(double)bytes / GB:0.0} GB";
            if (bytes >= MB) return $"{(double)bytes / MB:0.0} MB";
            return $"{(double)bytes / KB:0.0} KB";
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
    /// RestorePlan.Classify の結果。
    /// </summary>
    public class PlanSet
    {
        /// <summary>取り消すものが残っている計画の名前（新しい順）</summary>
        public List<string> Pending { get; set; } = new List<string>();
        /// <summary>Pending の計画の中身（名前 → 行。読み込めなかった計画は空）</summary>
        public Dictionary<string, List<TransferTask>> Tasks { get; } = new Dictionary<string, List<TransferTask>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>本番から外れたファイルの扱いを決めていない計画の行</summary>
        public List<TransferTask> LeftTasks { get; } = new List<TransferTask>();
        /// <summary>完了した（何も残っていない）計画のファイル</summary>
        public List<string> Completed { get; } = new List<string>();
        /// <summary>Completed の計画の行（指していたリリース番号のフォルダが空で残っていれば、片付けるため）</summary>
        public List<TransferTask> CompletedTasks { get; } = new List<TransferTask>();
        /// <summary>読み込めなかった計画の理由</summary>
        public List<string> Errors { get; } = new List<string>();
    }
}
