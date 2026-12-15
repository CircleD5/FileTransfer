using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using Xunit;
using Xunit.Abstractions;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 落ちる場所を全部試すテスト（design.md 5-1）。
    /// 配置・取り消し・確定・移動の途中の、ディスクを変える操作の1つ1つの直前で落として、
    /// どこで落ちても「何もなくならず、再実行か取り消しで正しい状態にできる」ことを確かめる（R1・R2・F1）。
    /// </summary>
    /// <remarks>
    /// 前提（公理）は CrashingFileSystem のとおり：1つの操作は全部行われるか全く行われないか。名前の変更は一瞬で、書いたものは書き切っている。
    /// 書き切ることは DurableFile が受け持つ（偽物のファイルシステムでは確かめられないので、ここでは前提として置く）。
    /// </remarks>
    public class CrashPointTests : IDisposable
    {
        private const string Release = @"C:\Release\v1.2.0\App";   // 新しい版（リリース番号 v1.2.0）
        private const string Target = @"D:\App";                   // 本番

        /// <summary>本番の、配置の前の中身（相対パス → 中身）</summary>
        private static readonly Dictionary<string, string> OldVersion = new Dictionary<string, string>
        {
            { "App.exe", "old exe" },
            { "old.dll", "新版にはないファイル" },
            { "settings.config", "本番の設定" },   // 残すもの
            { @"Logs\a.log", "過去のログ" },        // 残すもの
        };

        /// <summary>配置した後の本番の中身（残すものは本番のまま、新版にないものは消える）</summary>
        private static readonly Dictionary<string, string> NewVersion = new Dictionary<string, string>
        {
            { "App.exe", "new exe" },
            { @"bin\lib.dll", "新版のライブラリ" },
            { "settings.config", "本番の設定" },
            { @"Logs\a.log", "過去のログ" },
        };

        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;
        private readonly ITestOutputHelper _output;

        public CrashPointTests(ITestOutputHelper output)
        {
            _output = output;
            _configFiles.WriteDeployKeep(Target + @"\settings.config", Target + @"\Logs");
            _config = _configFiles.LoadConfig();
        }

        public void Dispose() => _configFiles.Dispose();

        /// <summary>配置のバックアップ先のリリース番号のフォルダ</summary>
        private string ReleaseRoot => FileTransferEngine.DeployBackupRoot(_config, "v1.2.0");
        private string Snapshot => Path.Combine(ReleaseRoot, FileTransferEngine.SnapshotName(Target));

        private TransferTask DeployTask => new TransferTask { Action = TransferAction.Deploy, Source = Release, Destination = Target, Mode = TransferMode.DeployReplace };
        private TransferTask UndoTask => new TransferTask { Action = TransferAction.Restore, Source = ReleaseRoot, Destination = Target, Mode = TransferMode.RestoreReplace };
        private TransferTask FinalizeTask => new TransferTask { Action = TransferAction.Finalize, Source = ReleaseRoot, Destination = Target, Mode = TransferMode.FinalizeBackup };

        /// <summary>毎回、同じ状態のディスクから始める</summary>
        private static MockFileSystem NewDisk()
        {
            var files = new Dictionary<string, MockFileData>
            {
                { $@"{Release}\App.exe", new MockFileData("new exe") },
                { $@"{Release}\bin\lib.dll", new MockFileData("新版のライブラリ") },
                { $@"{Release}\settings.config", new MockFileData("初期設定") },
            };
            foreach (KeyValuePair<string, string> file in OldVersion) files.Add(Path.Combine(Target, file.Key), new MockFileData(file.Value));
            return new MockFileSystem(files);
        }

        /// <summary>1行を実行する（毎回エンジンを作る＝アプリを起動し直したのと同じ）</summary>
        private bool Run(IFileSystem fs, TransferTask task) => new FileTransferEngine(_ => { }, _config, fs).ProcessRow(task, 1);

        /// <summary>フォルダの中のファイル（相対パス → 中身）。ないフォルダは空</summary>
        private static Dictionary<string, string> Contents(IFileSystem fs, string folder)
        {
            if (!fs.Directory.Exists(folder)) return new Dictionary<string, string>();
            return fs.Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                     .ToDictionary(file => file.Substring(folder.Length + 1), file => fs.File.ReadAllText(file), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 落ちる場所を全部試す。毎回新しいディスクで、prepare（落ちない）→ act（k 回目の操作の直前で落ちる）→ 再起動 → check の順に行う。
        /// 落ちる場所がなくなったら（act が最後まで終わったら）、試した場所の数を返す。
        /// </summary>
        private int ForEachCrashPoint(Action<IFileSystem> prepare, Action<IFileSystem> act, Action<IFileSystem, int> check)
        {
            for (int k = 1; k < 100000; k++)
            {
                var fs = new CrashingFileSystem(NewDisk());
                prepare(fs);
                fs.Restart();
                fs.CrashAt = k;
                try
                {
                    act(fs);
                }
                catch (CrashingFileSystem.SimulatedCrash)
                {
                    // ここで落ちた
                }
                if (!fs.Crashed)
                {
                    _output.WriteLine($"落ちる場所を {k - 1} か所試した");
                    Assert.True(k - 1 > 5, "落ちる場所が少なすぎる（数え方が壊れている）");
                    return k - 1;
                }

                fs.Restart();
                check(fs, k);
            }
            throw new InvalidOperationException("落ちる場所が多すぎます");
        }

        [Fact]
        public void 配置の途中のどこで落ちても_旧版はなくならず_取り消せば配置の前に戻る()
        {
            ForEachCrashPoint(fs => { }, fs => Run(fs, DeployTask), (fs, k) =>
            {
                // なくならない：旧版のファイルは、本番かバックアップのどちらかに、そのままある
                Dictionary<string, string> target = Contents(fs, Target);
                Dictionary<string, string> backup = Contents(fs, Snapshot);
                foreach (KeyValuePair<string, string> file in OldVersion)
                {
                    string inTarget;
                    string inBackup;
                    bool found = (target.TryGetValue(file.Key, out inTarget) && inTarget == file.Value)
                              || (backup.TryGetValue(file.Key, out inBackup) && inBackup == file.Value);
                    Assert.True(found, $"{k} 回目で落ちたとき、{file.Key} がなくなった");
                }
                // ありえない状態がない：適用済みの印があれば、配置は終わっている
                if (fs.File.Exists(Snapshot + ".done")) Assert.Equal(NewVersion, Contents(fs, Target));

                // 取り消すと、配置の前に戻り、バックアップ先には何も残らない
                Run(fs, UndoTask);
                Assert.Equal(OldVersion, Contents(fs, Target));
                Assert.Empty(new LeftFiles(_config, fs).Find(new[] { UndoTask }));
                AssertNothingLeft(fs, $"{k} 回目で落ちたとき、取り消した後にバックアップ先に残ったものがある");
            });
        }

        [Fact]
        public void 配置の途中のどこで落ちても_もう一度配置すれば終わり_その後取り消せば配置の前に戻る()
        {
            ForEachCrashPoint(fs => { }, fs => Run(fs, DeployTask), (fs, k) =>
            {
                Run(fs, DeployTask);
                Assert.Equal(NewVersion, Contents(fs, Target));
                Assert.True(fs.File.Exists(Snapshot + ".done"));

                Run(fs, UndoTask);
                Assert.Equal(OldVersion, Contents(fs, Target));
                AssertNothingLeft(fs, $"{k} 回目で落ちたとき、取り消した後にバックアップ先に残ったものがある");
            });
        }

        [Fact]
        public void 取り消しの途中のどこで落ちても_もう一度取り消せば配置の前に戻り_リリースの後に増えたファイルはなくならない()
        {
            Action<IFileSystem> prepare = fs =>
            {
                Run(fs, DeployTask);
                fs.File.WriteAllText($@"{Target}\Logs\after.log", "リリースの後のログ");
            };
            ForEachCrashPoint(prepare, fs => Run(fs, UndoTask), (fs, k) =>
            {
                Run(fs, UndoTask);
                Assert.Equal(OldVersion, Contents(fs, Target));

                // リリースの後に増えたログは、外れたファイルの置き場所のどれかに、そのままある
                var leftFiles = new LeftFiles(_config, fs);
                List<LeftFolder> found = leftFiles.Find(new[] { UndoTask });
                Assert.Contains(found, left => Contents(fs, left.Folder).Any(file => file.Key == @"Logs\after.log" && file.Value == "リリースの後のログ"));

                // 外れたファイルを片付けると、バックアップ先には何も残らない
                leftFiles.Delete(found);
                AssertNothingLeft(fs, $"{k} 回目で落ちたとき、片付けた後にバックアップ先に残ったものがある");
            });
        }

        [Fact]
        public void 確定の途中のどこで落ちても_もう一度確定すれば終わり_本番は新しい版のままで_再配置しても入れ替わらない()
        {
            ForEachCrashPoint(fs => Run(fs, DeployTask), fs => Run(fs, FinalizeTask), (fs, k) =>
            {
                Assert.Equal(NewVersion, Contents(fs, Target)); // 確定は本番に触らない

                Run(fs, FinalizeTask);
                Assert.False(fs.Directory.Exists(Snapshot));
                Assert.True(fs.File.Exists(Snapshot + ".done"));
                Assert.True(fs.File.Exists(Snapshot + ".path"));   // 確定済みの印が、どの本番のものかを確かめるため
                string[] left = fs.Directory.GetFileSystemEntries(ReleaseRoot).Select(Path.GetFileName).OrderBy(name => name).ToArray();
                Assert.Equal(new[] { Path.GetFileName(Snapshot) + ".done", Path.GetFileName(Snapshot) + ".path" }, left); // ほかには何も残らない
                Assert.False(Run(fs, DeployTask));                 // もう一度配置しても、入れ替えない
                Assert.Equal(NewVersion, Contents(fs, Target));
            });
        }

        [Fact]
        public void 別のドライブへの移動の途中のどこで落ちても_ファイルはなくならず_もう一度移動すれば全部移る()
        {
            var files = new Dictionary<string, string> { { "a.txt", "A" }, { @"sub\b.txt", "B" }, { @"sub\c.txt", "C" } };
            var move = new TransferTask { Action = TransferAction.Move, Source = @"C:\in", Destination = @"E:\out", Mode = TransferMode.FolderAsIs };
            Action<IFileSystem> prepare = fs =>
            {
                foreach (KeyValuePair<string, string> file in files) fs.File.WriteAllText(Path.Combine(@"C:\in", file.Key), file.Value);
            };
            // 本番などは使わないので、NewDisk のファイルはそのまま置いておく
            prepare = WithFolder(prepare, @"C:\in\sub");

            ForEachCrashPoint(prepare, fs => Run(fs, move), (fs, k) =>
            {
                // なくならない：どのファイルも、移す前か移した先のどちらかに、そのままある（F1）
                Dictionary<string, string> before = Contents(fs, @"C:\in");
                Dictionary<string, string> after = Contents(fs, @"E:\out\in");
                foreach (KeyValuePair<string, string> file in files)
                {
                    string value;
                    bool found = (before.TryGetValue(file.Key, out value) && value == file.Value)
                              || (after.TryGetValue(file.Key, out value) && value == file.Value);
                    Assert.True(found, $"{k} 回目で落ちたとき、{file.Key} がなくなった");
                }

                // もう一度移動すれば、全部移る（移す前のフォルダが残っていれば）
                if (fs.Directory.Exists(@"C:\in")) Run(fs, move);
                Assert.Equal(files, Contents(fs, @"E:\out\in"));
            });
        }

        /// <summary>バックアップ先のリリース番号のフォルダが残っていない（残っていれば、中身を書いて失敗する）</summary>
        private void AssertNothingLeft(IFileSystem fs, string message)
        {
            if (!fs.Directory.Exists(ReleaseRoot)) return;
            string[] left = fs.Directory.GetFileSystemEntries(ReleaseRoot, "*", SearchOption.AllDirectories).Select(path => path.Substring(ReleaseRoot.Length + 1)).ToArray();
            Assert.Fail(message + ": " + string.Join(", ", left));
        }

        /// <summary>prepare の前に、フォルダを作っておく</summary>
        private static Action<IFileSystem> WithFolder(Action<IFileSystem> prepare, string folder)
        {
            return fs =>
            {
                fs.Directory.CreateDirectory(folder);
                prepare(fs);
            };
        }
    }
}
