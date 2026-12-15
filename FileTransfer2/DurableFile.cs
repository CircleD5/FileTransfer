using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Text;

namespace FileTransfer2
{
    /// <summary>
    /// ファイルを「ディスクまで書き切って」書く・移す（design.md 2-1 の K5「書き切ってから消す」）。
    /// </summary>
    /// <remarks>
    /// <para>【なぜ】Windows は、書いたファイルの中身をしばらくメモリに置いてから、あとでディスクへ書く。
    /// 名前の変更（NTFS の記録）は守られるが、中身は守られないので、その間に電源が切れると
    /// 「名前も大きさも正しいのに、中身が 0 で埋まった」ファイルが残ることがある。
    /// そのまま元を消したり、確定の印を書いたりすると、唯一のコピーや記録が失われる。</para>
    /// <para>【どう使うか】消す・確定する前に、その代わりになるもの（記録・バックアップ・移した先）をここで書き切る。
    /// 代わりのあるもの（ログ・配置の履歴など、人が読むだけのもの）には使わない。</para>
    /// <para>【DB との対応】コミットの前にログを fsync するのと同じ（Windows では FlushFileBuffers）。</para>
    /// </remarks>
    public static class DurableFile
    {
        /// <summary>書いている途中のファイルに付ける印（〇〇.tmp）。落ちて残っても、次に同じ名前で書くときに上書きされる。</summary>
        public const string TempSuffix = ".tmp";

        /// <summary>
        /// 文字列を書く。「〇〇.tmp に書く → 書き切る → 正式な名前に変える」の順なので、
        /// 正式な名前のファイルは、いつ落ちても「前のまま」か「全部書けたもの」のどちらか。
        /// </summary>
        public static void WriteAllText(IFileSystem fs, string path, string text, Encoding encoding)
        {
            string tempPath = path + TempSuffix;
            byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
            using (FileSystemStream stream = fs.FileStream.New(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (fs.File.Exists(path))
            {
                fs.File.Replace(tempPath, path, null);
            }
            else
            {
                fs.File.Move(tempPath, path);
            }
        }

        /// <summary>
        /// 行を書く（各行の後に改行）。書き方は WriteAllText と同じ。
        /// </summary>
        public static void WriteAllLines(IFileSystem fs, string path, IEnumerable<string> lines, Encoding encoding)
        {
            WriteAllText(fs, path, string.Concat(lines.Select(line => line + Environment.NewLine)), encoding);
        }

        /// <summary>
        /// 書き終わったファイル（コピーした先など）を、ディスクまで書き切る。中身も更新日時も変えない。
        /// </summary>
        /// <remarks>書き切るには書き込みで開く必要があるので、読み取り専用の印は、その間だけ外す。</remarks>
        public static void Flush(IFileSystem fs, string path)
        {
            FileAttributes attributes = fs.File.GetAttributes(path);
            bool isReadOnly = (attributes & FileAttributes.ReadOnly) == FileAttributes.ReadOnly;
            if (isReadOnly) fs.File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            try
            {
                using (FileSystemStream stream = fs.FileStream.New(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    stream.Flush(true);
                }
            }
            finally
            {
                if (isReadOnly) fs.File.SetAttributes(path, attributes);
            }
        }

        /// <summary>
        /// ファイルを移す（移す先に同じ名前のファイルがないこと）。
        /// 同じドライブなら名前の変更だけ。別のドライブなら「コピー → 書き切る → 元を消す」の順にする。
        /// </summary>
        /// <remarks>
        /// <para>File.Move は、別のドライブへは中でコピーして元を消すが、コピーを書き切る前に元を消す。
        /// その間に電源が切れると、元も移した先もなくなることがある（F1「転送元を失わない」が破れる）。</para>
        /// <para>同じドライブかどうかは、パスの先頭（C:\ や \\サーバー\共有）で見る。同じ場所を別の書き方で指している
        /// （subst・ネットワークドライブの割り当てなど）ときは別のドライブとみなすので、遅くなるが安全側。</para>
        /// </remarks>
        public static void Move(IFileSystem fs, string from, string to)
        {
            string fromRoot = fs.Path.GetPathRoot(fs.Path.GetFullPath(from));
            string toRoot = fs.Path.GetPathRoot(fs.Path.GetFullPath(to));
            if (string.Equals(fromRoot, toRoot, StringComparison.OrdinalIgnoreCase))
            {
                fs.File.Move(from, to);
                return;
            }

            fs.File.Copy(from, to, overwrite: false);
            Flush(fs, to);
            FileAttributes attributes = fs.File.GetAttributes(from);
            if ((attributes & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                fs.File.SetAttributes(from, attributes & ~FileAttributes.ReadOnly);
            fs.File.Delete(from);
        }
    }
}
