using System.IO;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;

namespace UT
{
    /// <summary>
    /// 決めたところで失敗を起こすファイルシステム（障害を起こしてみるテスト用）。
    /// ・決めた回数だけファイルをコピーしたら、それ以降のコピーを「ディスクの空き容量が足りない」で失敗させる
    ///   （MockFileSystem は空き容量を数えないので、コピーの回数で容量不足を再現する）
    /// ・名前が決めた終わり方のファイル（.done など）への書き込みを失敗させる
    /// 途中で止まったときに、取り返しのつかない状態や、ありえない状態にならないかを確かめるのに使う。
    /// 中身は MockFileSystem をそのまま使い、ファイルのコピーと書き込みだけを差し替える。
    /// </summary>
    public class DiskFullFileSystem : IFileSystem
    {
        private readonly MockFileSystem _inner;
        private readonly CountingFile _file;

        /// <summary>
        /// inner を包む。最初は容量に余裕がある（コピーは失敗しない）。
        /// </summary>
        public DiskFullFileSystem(MockFileSystem inner)
        {
            _inner = inner;
            _file = new CountingFile(inner);
        }

        /// <summary>
        /// これから count 回コピーしたら、その後のコピーを失敗させる（0 なら次のコピーから失敗する）。
        /// </summary>
        public void FailAfterCopies(int count) => _file.RemainingCopies = count;

        /// <summary>容量を空けた状態に戻す（コピーも書き込みも失敗しなくなる）。</summary>
        public void FreeUp()
        {
            _file.RemainingCopies = int.MaxValue;
            _file.FailingWriteSuffix = null;
        }

        /// <summary>
        /// 名前が suffix で終わるファイルへの書き込みを失敗させる（直接書くときと、〇〇.tmp から名前を変えて書き上げるとき）。
        /// 印（.done など）を書く直前で落ちたときに、ありえない状態にならないかを確かめる用。
        /// </summary>
        public void FailWritesTo(string suffix) => _file.FailingWriteSuffix = suffix;

        public IFile File => _file;
        public IDirectory Directory => _inner.Directory;
        public IFileInfoFactory FileInfo => _inner.FileInfo;
        public IFileStreamFactory FileStream => _inner.FileStream;
        public IPath Path => _inner.Path;
        public IDirectoryInfoFactory DirectoryInfo => _inner.DirectoryInfo;
        public IDriveInfoFactory DriveInfo => _inner.DriveInfo;
        public IFileSystemWatcherFactory FileSystemWatcher => _inner.FileSystemWatcher;
        public IFileVersionInfoFactory FileVersionInfo => _inner.FileVersionInfo;

        /// <summary>
        /// コピーの回数を数え、残りが 0 になったら IOException を投げる MockFile。
        /// </summary>
        private class CountingFile : MockFile
        {
            /// <summary>あと何回コピーできるか</summary>
            public int RemainingCopies { get; set; } = int.MaxValue;
            /// <summary>書き込みを失敗させるファイル名の終わり（null なら失敗させない）</summary>
            public string FailingWriteSuffix { get; set; }

            public override void WriteAllText(string path, string contents)
            {
                if (FailingWriteSuffix != null && path.EndsWith(FailingWriteSuffix)) throw new IOException("書き込みに失敗しました（テスト）。");
                base.WriteAllText(path, contents);
            }

            public override void Move(string sourceFileName, string destFileName)
            {
                // DurableFile は 〇〇.tmp に書いてから名前を変えるので、名前を変えるところが「書き込み」にあたる
                if (FailingWriteSuffix != null && destFileName.EndsWith(FailingWriteSuffix)) throw new IOException("書き込みに失敗しました（テスト）。");
                base.Move(sourceFileName, destFileName);
            }

            public override void Replace(string sourceFileName, string destinationFileName, string destinationBackupFileName)
            {
                if (FailingWriteSuffix != null && destinationFileName.EndsWith(FailingWriteSuffix)) throw new IOException("書き込みに失敗しました（テスト）。");
                base.Replace(sourceFileName, destinationFileName, destinationBackupFileName);
            }

            public CountingFile(IMockFileDataAccessor accessor) : base(accessor) { }

            public override void Copy(string sourceFileName, string destFileName) => Copy(sourceFileName, destFileName, false);

            public override void Copy(string sourceFileName, string destFileName, bool overwrite)
            {
                if (RemainingCopies <= 0) throw new IOException("ディスクの空き容量が不足しています。");
                RemainingCopies--;
                base.Copy(sourceFileName, destFileName, overwrite);
            }
        }
    }
}
