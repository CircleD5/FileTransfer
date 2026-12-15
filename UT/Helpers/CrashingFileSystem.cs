using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UT
{
    /// <summary>
    /// 決めた回数目の「ディスクを変える操作」の直前で落ちる（電源が切れる）ファイルシステム。落ちる場所を全部試すテスト用。
    /// </summary>
    /// <remarks>
    /// <para>【数える操作】ファイルの書き込み・コピー・移動・名前の変更・削除・属性の変更、フォルダの作成・削除・移動、書き込みで開くこと。
    /// 読むだけの操作は数えない（落ちても、ディスクは何も変わらないため）。</para>
    /// <para>【落ち方】数えた操作の「直前」で SimulatedCrash を投げる。その操作も、それより後の操作も行われない。
    /// 1つ1つの操作は、全部行われるか、全く行われないかのどちらか（名前の変更は一瞬で、書いたものは書き切っている、という前提。
    /// design.md 5-1）。SimulatedCrash は IOException の仲間ではないので、アプリの catch では捕まらない。</para>
    /// <para>【使い方】CrashAt = k にして操作し、落ちたら CrashAt = null にして「再起動」（エンジンを作り直す）し、回復させて確かめる。
    /// k = 1, 2, 3, … と、落ちなくなるまで繰り返すと、そのモデルの中で落ちる場所を全部試したことになる。</para>
    /// </remarks>
    public class CrashingFileSystem : IFileSystem
    {
        private readonly MockFileSystem _inner;
        private readonly CrashFile _file;
        private readonly CrashDirectory _directory;
        private readonly CrashStreamFactory _fileStream;

        /// <summary>何回目の操作の直前で落ちるか（1 から数える）。null なら落ちない。</summary>
        public int? CrashAt { get; set; }

        /// <summary>今までに数えた操作の数</summary>
        public int Steps { get; private set; }

        /// <summary>CrashAt で落ちたか</summary>
        public bool Crashed { get; private set; }

        /// <summary>
        /// inner を包む。最初は落ちない。
        /// </summary>
        public CrashingFileSystem(MockFileSystem inner)
        {
            _inner = inner;
            _file = new CrashFile(inner, this);
            _directory = new CrashDirectory(inner, _file, this);
            _fileStream = new CrashStreamFactory(inner, this);
        }

        /// <summary>
        /// ディスクを変える操作の直前に呼ぶ。CrashAt 回目なら落ちる。
        /// </summary>
        private void Step()
        {
            if (Crashed) throw new SimulatedCrash(); // 落ちた後は何もできない（念のため）
            Steps++;
            if (CrashAt.HasValue && Steps == CrashAt.Value)
            {
                Crashed = true;
                throw new SimulatedCrash();
            }
        }

        /// <summary>
        /// 落ちた後、「再起動」して落ちない状態に戻す（数え直す）。
        /// </summary>
        public void Restart()
        {
            CrashAt = null;
            Crashed = false;
            Steps = 0;
        }

        public IFile File => _file;
        public IDirectory Directory => _directory;
        public IFileInfoFactory FileInfo => _inner.FileInfo;
        public IFileStreamFactory FileStream => _fileStream;
        public IPath Path => _inner.Path;
        public IDirectoryInfoFactory DirectoryInfo => _inner.DirectoryInfo;
        public IDriveInfoFactory DriveInfo => _inner.DriveInfo;
        public IFileSystemWatcherFactory FileSystemWatcher => _inner.FileSystemWatcher;
        public IFileVersionInfoFactory FileVersionInfo => _inner.FileVersionInfo;

        /// <summary>落ちた（電源が切れた）ことを表す。アプリのどの catch にも捕まらない。</summary>
        public class SimulatedCrash : Exception
        {
            public SimulatedCrash() : base("ここで落ちた（テスト）") { }
        }

        /// <summary>ファイルを変える操作の前に Step を呼ぶ MockFile</summary>
        private class CrashFile : MockFile
        {
            private readonly CrashingFileSystem _owner;

            public CrashFile(MockFileSystem inner, CrashingFileSystem owner) : base(inner) { _owner = owner; }

            public override void AppendAllLines(string path, IEnumerable<string> contents) { _owner.Step(); base.AppendAllLines(path, contents); }
            public override void AppendAllLines(string path, IEnumerable<string> contents, Encoding encoding) { _owner.Step(); base.AppendAllLines(path, contents, encoding); }
            public override void AppendAllText(string path, string contents) { _owner.Step(); base.AppendAllText(path, contents); }
            public override void AppendAllText(string path, string contents, Encoding encoding) { _owner.Step(); base.AppendAllText(path, contents, encoding); }
            public override void Copy(string sourceFileName, string destFileName) { _owner.Step(); base.Copy(sourceFileName, destFileName); }
            public override void Copy(string sourceFileName, string destFileName, bool overwrite) { _owner.Step(); base.Copy(sourceFileName, destFileName, overwrite); }
            public override void Delete(string path) { _owner.Step(); base.Delete(path); }
            public override void Move(string sourceFileName, string destFileName) { _owner.Step(); base.Move(sourceFileName, destFileName); }
            public override void Replace(string sourceFileName, string destinationFileName, string destinationBackupFileName) { _owner.Step(); base.Replace(sourceFileName, destinationFileName, destinationBackupFileName); }
            public override void Replace(string sourceFileName, string destinationFileName, string destinationBackupFileName, bool ignoreMetadataErrors) { _owner.Step(); base.Replace(sourceFileName, destinationFileName, destinationBackupFileName, ignoreMetadataErrors); }
            public override void SetAttributes(string path, FileAttributes fileAttributes) { _owner.Step(); base.SetAttributes(path, fileAttributes); }
            public override void WriteAllBytes(string path, byte[] bytes) { _owner.Step(); base.WriteAllBytes(path, bytes); }
            public override void WriteAllLines(string path, IEnumerable<string> contents) { _owner.Step(); base.WriteAllLines(path, contents); }
            public override void WriteAllLines(string path, IEnumerable<string> contents, Encoding encoding) { _owner.Step(); base.WriteAllLines(path, contents, encoding); }
            public override void WriteAllLines(string path, string[] contents) { _owner.Step(); base.WriteAllLines(path, contents); }
            public override void WriteAllLines(string path, string[] contents, Encoding encoding) { _owner.Step(); base.WriteAllLines(path, contents, encoding); }
            public override void WriteAllText(string path, string contents) { _owner.Step(); base.WriteAllText(path, contents); }
            public override void WriteAllText(string path, string contents, Encoding encoding) { _owner.Step(); base.WriteAllText(path, contents, encoding); }
        }

        /// <summary>フォルダを変える操作の前に Step を呼ぶ MockDirectory</summary>
        private class CrashDirectory : MockDirectory
        {
            private readonly CrashingFileSystem _owner;

            public CrashDirectory(MockFileSystem inner, FileBase file, CrashingFileSystem owner) : base(inner, file, inner.Directory.GetCurrentDirectory()) { _owner = owner; }

            public override IDirectoryInfo CreateDirectory(string path) { _owner.Step(); return base.CreateDirectory(path); }
            public override void Delete(string path) { _owner.Step(); base.Delete(path); }
            public override void Delete(string path, bool recursive) { _owner.Step(); base.Delete(path, recursive); }
            public override void Move(string sourceDirName, string destDirName) { _owner.Step(); base.Move(sourceDirName, destDirName); }
        }

        /// <summary>書き込みで開く前に Step を呼ぶ FileStream の工場（MockFileStreamFactory は差し替えられないので、包む）</summary>
        private class CrashStreamFactory : IFileStreamFactory
        {
            private readonly MockFileSystem _inner;
            private readonly CrashingFileSystem _owner;

            public CrashStreamFactory(MockFileSystem inner, CrashingFileSystem owner) { _inner = inner; _owner = owner; }

            /// <summary>ディスクを変えうる開き方なら Step を呼ぶ</summary>
            private void StepIfWrite(FileMode mode, FileAccess access)
            {
                if (mode != FileMode.Open || (access & FileAccess.Write) == FileAccess.Write) _owner.Step();
            }

            public IFileSystem FileSystem => _owner;
            public FileSystemStream New(SafeFileHandle handle, FileAccess access) => _inner.FileStream.New(handle, access);
            public FileSystemStream New(SafeFileHandle handle, FileAccess access, int bufferSize) => _inner.FileStream.New(handle, access, bufferSize);
            public FileSystemStream New(SafeFileHandle handle, FileAccess access, int bufferSize, bool isAsync) => _inner.FileStream.New(handle, access, bufferSize, isAsync);
            public FileSystemStream New(string path, FileMode mode) { StepIfWrite(mode, FileAccess.ReadWrite); return _inner.FileStream.New(path, mode); }
            public FileSystemStream New(string path, FileMode mode, FileAccess access) { StepIfWrite(mode, access); return _inner.FileStream.New(path, mode, access); }
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share) { StepIfWrite(mode, access); return _inner.FileStream.New(path, mode, access, share); }
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize) { StepIfWrite(mode, access); return _inner.FileStream.New(path, mode, access, share, bufferSize); }
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, bool useAsync) { StepIfWrite(mode, access); return _inner.FileStream.New(path, mode, access, share, bufferSize, useAsync); }
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, FileOptions options) { StepIfWrite(mode, access); return _inner.FileStream.New(path, mode, access, share, bufferSize, options); }
            public FileSystemStream Wrap(FileStream fileStream) => _inner.FileStream.Wrap(fileStream);
        }
    }
}
