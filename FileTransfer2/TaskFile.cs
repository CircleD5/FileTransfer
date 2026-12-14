using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Text;

namespace FileTransfer2
{
    /// <summary>
    /// 処理内容の TSV ファイル（プロファイル・自動実行の計画ファイル）を読み書きする。
    /// </summary>
    public static class TaskFile
    {
        /// <summary>
        /// TSV ファイルを読み、1行ずつ TransferTask にする（空行は飛ばす）。
        /// </summary>
        public static List<TransferTask> Load(string filePath)
        {
            return Load(new FileSystem(), filePath);
        }

        /// <summary>
        /// Load と同じ。ファイルは fileSystem で読む（テストで偽物に差し替えられるように）。
        /// </summary>
        public static List<TransferTask> Load(IFileSystem fileSystem, string filePath)
        {
            return fileSystem.File.ReadAllLines(filePath, Encoding.UTF8)
                       .Where(line => !string.IsNullOrWhiteSpace(line))
                       .Select(TransferTask.FromTsvLine)
                       .ToList();
        }

        /// <summary>
        /// TransferTask の一覧を、TSV ファイルに書く（UTF-8）。
        /// </summary>
        /// <remarks>
        /// <para>【書き方】いったん 〇〇.tsv.tmp に全部書いてから、正式な名前に変える（すでにあれば入れ替える）。</para>
        /// <para>【理由】そのまま書くと、書いている途中で落ちたとき、途中で切れたファイルが残る。
        /// 行の切れ目で切れると、行が少ない計画として黙って読めてしまう（取り消し用なら、一部しか戻らない）。
        /// 名前を変えるのは一瞬で終わるので、正式な名前のファイルは「前のまま」か「全部書けたもの」のどちらかになる。</para>
        /// <para>落ちて残った .tmp は、次に同じ名前で保存するときに上書きされる。*.tsv では拾われないので、計画として読まれることはない。</para>
        /// </remarks>
        public static void Save(string filePath, IEnumerable<TransferTask> tasks)
        {
            string tempPath = filePath + TempSuffix;
            File.WriteAllLines(tempPath, tasks.Select(task => task.ToTsvLine()), Encoding.UTF8);
            if (File.Exists(filePath))
            {
                File.Replace(tempPath, filePath, null);
            }
            else
            {
                File.Move(tempPath, filePath);
            }
        }

        /// <summary>
        /// 書いている途中のファイルに付ける印（〇〇.tsv.tmp）。
        /// </summary>
        public const string TempSuffix = ".tmp";
    }
}
